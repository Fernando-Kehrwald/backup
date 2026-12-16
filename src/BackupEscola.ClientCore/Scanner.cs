using System.Diagnostics;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Protocol;
using BackupEscola.Shared.Util;

namespace BackupEscola.ClientCore;

/// <summary>
/// Varredura dos arquivos conforme o plano: pastas conhecidas (inclusive redirecionadas), perfis completos,
/// pastas extras, navegadores e varredura complementar dos discos. Evita duplicados e ignora arquivos de sistema.
/// </summary>
public sealed class Scanner
{
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    private readonly IClientEnvironment _env;
    private readonly BackupPlan _plan;
    private readonly Func<List<ScanEntry>, Task> _onBatch;
    private readonly Action<long, long, string>? _onProgress;
    private readonly CancellationToken _ct;

    private readonly HashSet<string> _seen;
    private readonly HashSet<string> _excludedPaths;
    private readonly HashSet<string> _excludedDirNames;
    private readonly List<string> _excludedFilePatterns;
    private readonly HashSet<string> _extensions;
    private readonly HashSet<string> _systemRootDirs = new(Defaults.SystemRootDirs, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ComplementarySkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "site-packages", "__pycache__", ".git", ".svn", ".vs", "bin", "obj", "Cache", "Caches", "Temp", "tmp", "Logs",
    };
    private readonly StringComparer _pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly ScanDoneMsg _result = new();
    private List<ScanEntry> _batch = new();
    private long _nextId = 1;
    private readonly Stopwatch _progressWatch = Stopwatch.StartNew();

    private static readonly EnumerationOptions EnumOptions = new()
    {
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    private sealed record Root(string Path, string Logical, bool AllFiles, bool IsDriveRoot, bool Complementary, HashSet<string>? SkipDirs = null);

    public Scanner(IClientEnvironment env, BackupPlan plan, Func<List<ScanEntry>, Task> onBatch, Action<long, long, string>? onProgress, CancellationToken ct)
    {
        _env = env;
        _plan = plan;
        _onBatch = onBatch;
        _onProgress = onProgress;
        _ct = ct;
        _seen = new HashSet<string>(_pathComparer);
        _excludedPaths = new HashSet<string>(plan.ExcludedPaths.Select(PathUtil.NormalizeDir), _pathComparer);
        _excludedDirNames = new HashSet<string>(plan.ExcludedDirNames.Count > 0 ? plan.ExcludedDirNames : Defaults.ExcludedDirNames(), StringComparer.OrdinalIgnoreCase);
        _excludedFilePatterns = plan.ExcludedFilePatterns.Count > 0 ? plan.ExcludedFilePatterns : Defaults.ExcludedFilePatterns();
        _extensions = new HashSet<string>((plan.Extensions.Count > 0 ? plan.Extensions : Defaults.AllExtensions()).Select(e => e.Trim().TrimStart('.').ToLowerInvariant()), StringComparer.OrdinalIgnoreCase);
    }

    public async Task<ScanDoneMsg> RunAsync(long jobId)
    {
        _result.JobId = jobId;
        bool quick = _plan.Mode == BackupMode.Rapido;
        bool wholeProfile = !quick && _plan.WholeProfile;

        var users = _env.GetUsers(includePublic: _plan.IncludePublic);
        if (_plan.Users.Count > 0)
            users = users.Where(u => u.IsPublic ? _plan.IncludePublic : _plan.Users.Contains(u.Name, StringComparer.OrdinalIgnoreCase)).ToList();

        var roots = new List<Root>();
        var browserFiles = new List<(string Path, string Rel)>();
        var backupNames = new Dictionary<UserProfileInfo, string>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { FolderNames.OtherFiles };

        foreach (var u in users)
        {
            string name = u.IsPublic ? FolderNames.PublicUser : PathUtil.SanitizeName(u.Name);
            string unique = name;
            for (int i = 2; usedNames.Contains(unique); i++) unique = $"{name} ({i})";
            usedNames.Add(unique);
            backupNames[u] = unique;
            _result.UserFolders[unique] = u.ProfilePath;

            var knownPaths = new HashSet<string>(_pathComparer);
            foreach (var kv in u.KnownFolders) knownPaths.Add(PathUtil.NormalizeDir(kv.Value));
            foreach (var od in u.ExtraOneDriveFolders) knownPaths.Add(PathUtil.NormalizeDir(od));

            foreach (var kf in _plan.KnownFolders.Distinct())
            {
                if (!u.KnownFolders.TryGetValue(kf, out var path) || !Directory.Exists(path)) continue;
                roots.Add(new Root(path, $"{unique}/{FolderNames.Get(kf)}", AllFiles: true, IsDriveRoot: false, Complementary: false, SkipDirs: OtherKnown(knownPaths, path)));
                if (kf == KnownFolder.OneDrive)
                {
                    foreach (var extra in u.ExtraOneDriveFolders.Where(Directory.Exists))
                        roots.Add(new Root(extra, $"{unique}/{PathUtil.SanitizeName(Path.GetFileName(extra))}", true, false, false, OtherKnown(knownPaths, extra)));
                }
            }

            if (wholeProfile && Directory.Exists(u.ProfilePath))
            {
                // As pastas conhecidas já foram incluídas (ou foram desmarcadas pelo técnico): não percorrer de novo.
                roots.Add(new Root(u.ProfilePath, unique, true, false, false, knownPaths));
            }

            if (_plan.Browsers && !u.IsPublic)
            {
                try
                {
                    BrowserBackup.Collect(_env, u, unique, _plan.BrowserHistory, browserFiles, _result.GeneratedFiles, _result.Issues);
                }
                catch (Exception ex)
                {
                    _result.Issues.Add(new ScanIssue { Kind = IssueKind.Error, Path = u.ProfilePath, Message = "Navegadores: " + ex.Message });
                }
            }
        }

        foreach (var extra in _plan.ExtraFolders.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            if (!Directory.Exists(extra))
            {
                _result.Issues.Add(new ScanIssue { Kind = IssueKind.Error, Path = extra, Message = "Pasta selecionada não encontrada." });
                continue;
            }
            roots.Add(new Root(extra, LogicalForExtra(extra, users, backupNames), true, false, false));
        }

        // Varredura com todos os arquivos primeiro, para que caminhos "bonitos" tenham prioridade na eliminação de duplicados.
        foreach (var root in roots)
            await WalkAsync(root).ConfigureAwait(false);

        foreach (var (path, rel) in browserFiles)
        {
            _ct.ThrowIfCancellationRequested();
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists) await AddFileAsync(fi, rel).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _result.Issues.Add(new ScanIssue { Kind = IssueKind.Error, Path = path, Message = ex.Message });
            }
        }

        if (_plan.ComplementaryScan && _plan.Mode != BackupMode.Rapido)
        {
            var systemExcluded = _env.GetSystemExcludedPaths().Select(PathUtil.NormalizeDir);
            foreach (var p in systemExcluded) _excludedPaths.Add(p);
            // perfis não selecionados também não devem ser varridos
            var drives = _plan.ScanDrives.Count > 0 ? _plan.ScanDrives : _env.GetFixedDriveRoots();
            foreach (var drive in drives)
            {
                if (!Directory.Exists(drive)) continue;
                string label = PathUtil.DriveLabel(drive);
                await WalkAsync(new Root(drive, $"{FolderNames.OtherFiles}/{label}", AllFiles: false, IsDriveRoot: true, Complementary: true)).ConfigureAwait(false);
            }
        }

        if (_batch.Count > 0)
        {
            await _onBatch(_batch).ConfigureAwait(false);
            _batch = new List<ScanEntry>();
        }
        _onProgress?.Invoke(_result.Stats.Files, _result.Stats.Bytes, "");
        return _result;
    }

    private HashSet<string> OtherKnown(HashSet<string> knownPaths, string self)
    {
        string me = PathUtil.NormalizeDir(self);
        var set = new HashSet<string>(knownPaths.Where(k => !_pathComparer.Equals(k, me)), _pathComparer);
        return set;
    }

    private static string LogicalForExtra(string path, List<UserProfileInfo> users, Dictionary<UserProfileInfo, string> names)
    {
        foreach (var u in users)
        {
            foreach (var kv in u.KnownFolders)
            {
                string? inside = PathUtil.RelativeIfInside(kv.Value, path);
                if (inside != null)
                    return Join($"{names[u]}/{FolderNames.Get(kv.Key)}", inside);
            }
            string? rel = PathUtil.RelativeIfInside(u.ProfilePath, path);
            if (rel != null) return Join(names[u], rel);
        }
        return Join($"{FolderNames.OtherFiles}/{PathUtil.DriveLabel(path)}", PathUtil.WithoutRoot(path));
    }

    private static string Join(string a, string b) => string.IsNullOrEmpty(b) ? a : a + "/" + b;

    private async Task WalkAsync(Root root)
    {
        if (_excludedPaths.Contains(PathUtil.NormalizeDir(root.Path))) return;
        var stack = new Stack<(string Dir, string Logical, int Depth)>();
        stack.Push((root.Path, root.Logical, 0));
        while (stack.Count > 0)
        {
            _ct.ThrowIfCancellationRequested();
            var (dir, logical, depth) = stack.Pop();
            _result.Stats.Directories++;

            List<FileSystemInfo> items;
            try
            {
                items = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", EnumOptions).ToList();
            }
            catch (UnauthorizedAccessException)
            {
                _result.Stats.Inaccessible++;
                AddIssue(IssueKind.AccessDenied, dir, "Pasta sem permissão de acesso.");
                continue;
            }
            catch (Exception ex) when (ex is IOException or System.Security.SecurityException)
            {
                _result.Stats.Inaccessible++;
                AddIssue(IssueKind.Error, dir, ex.Message);
                continue;
            }

            if (root.Complementary && depth > 0 && LooksLikeProgramFolder(items))
            {
                _result.Stats.Ignored++;
                continue;
            }

            var subdirs = new List<(string, string, int)>();
            foreach (var item in items)
            {
                if (item is DirectoryInfo d)
                {
                    if (IsLink(d)) continue;
                    if (_excludedDirNames.Contains(d.Name)) continue;
                    if (root.IsDriveRoot && depth == 0 && _systemRootDirs.Contains(d.Name)) continue;
                    if (root.Complementary && ComplementarySkipNames.Contains(d.Name)) continue;
                    string norm = PathUtil.NormalizeDir(d.FullName);
                    if (_excludedPaths.Contains(norm)) continue;
                    if (root.SkipDirs != null && root.SkipDirs.Contains(norm)) continue;
                    subdirs.Add((d.FullName, logical + "/" + d.Name, depth + 1));
                }
                else if (item is FileInfo f)
                {
                    FileAttributes attrs;
                    try { attrs = f.Attributes; } catch { continue; }
                    if ((attrs & (FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess)) != 0)
                    {
                        if (!root.AllFiles && !_extensions.Contains(Ext(f.Name))) continue;
                        if (!_seen.Add(f.FullName)) continue;
                        _result.Stats.CloudOnly++;
                        long size = 0;
                        try { size = f.Length; } catch { }
                        AddIssue(IssueKind.CloudOnly, f.FullName, "Disponível somente na nuvem (OneDrive) — não copiado.", size);
                        continue;
                    }
                    if ((attrs & FileAttributes.ReparsePoint) != 0 && IsLink(f)) continue;
                    if (IsExcludedFile(f.Name))
                    {
                        _result.Stats.Ignored++;
                        continue;
                    }
                    if (!root.AllFiles && !_extensions.Contains(Ext(f.Name))) continue;
                    if (_excludedPaths.Count > 0 && _excludedPaths.Contains(PathUtil.NormalizeDir(f.FullName))) continue;
                    await AddFileAsync(f, logical + "/" + f.Name).ConfigureAwait(false);
                }
            }
            for (int i = subdirs.Count - 1; i >= 0; i--) stack.Push(subdirs[i]);

            if (_progressWatch.ElapsedMilliseconds > 500)
            {
                _progressWatch.Restart();
                _onProgress?.Invoke(_result.Stats.Files, _result.Stats.Bytes, dir);
            }
        }
    }

    private async Task AddFileAsync(FileInfo f, string logical)
    {
        if (!_seen.Add(f.FullName))
        {
            _result.Stats.Duplicates++;
            return;
        }
        long size, mtime, ctime;
        try
        {
            size = f.Length;
            mtime = f.LastWriteTimeUtc.Ticks;
            ctime = f.CreationTimeUtc.Ticks;
        }
        catch (Exception ex)
        {
            AddIssue(IssueKind.Error, f.FullName, ex.Message);
            return;
        }
        _batch.Add(new ScanEntry { Id = _nextId++, Path = f.FullName, Rel = logical, Size = size, MTime = mtime, CTime = ctime });
        _result.Stats.Files++;
        _result.Stats.Bytes += size;
        if (_batch.Count >= ProtocolInfo.ScanBatchSize)
        {
            var b = _batch;
            _batch = new List<ScanEntry>(ProtocolInfo.ScanBatchSize);
            await _onBatch(b).ConfigureAwait(false);
        }
    }

    private void AddIssue(IssueKind kind, string path, string message, long size = 0)
    {
        // limita o volume de ocorrências enviadas (as contagens continuam corretas nas estatísticas)
        if (_result.Issues.Count < 20000)
            _result.Issues.Add(new ScanIssue { Kind = kind, Path = path, Message = message, Size = size });
    }

    private bool IsExcludedFile(string name)
    {
        foreach (var p in _excludedFilePatterns)
            if (PathUtil.WildcardMatch(name, p)) return true;
        return false;
    }

    private static string Ext(string name)
    {
        int i = name.LastIndexOf('.');
        return i < 0 ? "" : name[(i + 1)..].ToLowerInvariant();
    }

    private static bool IsLink(FileSystemInfo fsi)
    {
        try
        {
            if ((fsi.Attributes & FileAttributes.ReparsePoint) == 0) return false;
            // Junções e links simbólicos têm destino; marcadores do OneDrive (cloud) não.
            return fsi.LinkTarget != null;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>Heurística para não copiar programas instalados fora de "Arquivos de Programas" (ex.: C:\xampp).</summary>
    private static bool LooksLikeProgramFolder(List<FileSystemInfo> items)
    {
        int dll = 0;
        foreach (var i in items)
        {
            if (i is not FileInfo f) continue;
            string n = f.Name;
            if (n.StartsWith("unins", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && ++dll >= 3) return true;
            if (n.Equals("pyvenv.cfg", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
