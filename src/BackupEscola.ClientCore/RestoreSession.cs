using BackupEscola.Shared.Model;
using BackupEscola.Shared.Protocol;
using BackupEscola.Shared.Util;

namespace BackupEscola.ClientCore;

/// <summary>
/// Restauração no notebook novo: converte caminhos lógicos do backup em caminhos reais
/// (pastas conhecidas do novo usuário), aplica a política de conflitos e grava os arquivos.
/// </summary>
public sealed class RestoreSession : IDisposable
{
    private readonly IClientEnvironment _env;
    private readonly Action<string>? _log;
    private readonly Dictionary<string, UserProfileInfo> _users;
    private readonly Dictionary<long, Prepared> _prepared = new();
    private FileReceiver? _current;
    private long _failedFileId = -1;

    private sealed record Prepared(string Target, long Size, long MTime);

    public long JobId { get; }
    public RestoreOptions Options { get; }
    public long FilesWritten { get; private set; }
    public long BytesWritten { get; private set; }
    public string? CurrentFile => _current?.FinalPath;

    public RestoreSession(long jobId, RestoreOptions options, IClientEnvironment env, Action<string>? log)
    {
        JobId = jobId;
        Options = options;
        _env = env;
        _log = log;
        _users = env.GetUsers(includePublic: true).ToDictionary(u => u.IsPublic ? FolderNames.PublicUser : u.Name, StringComparer.OrdinalIgnoreCase);
    }

    public RestorePreparedMsg Prepare(RestorePrepareMsg msg)
    {
        var reply = new RestorePreparedMsg { JobId = msg.JobId, BatchId = msg.BatchId };
        foreach (var item in msg.Items)
        {
            var d = new RestoreDecision { Id = item.Id };
            try
            {
                string? target = MapTarget(item.Logical);
                if (target == null)
                {
                    d.Reason = "Sem destino associado (usuário não mapeado).";
                }
                else
                {
                    DecideWrite(item, target, d);
                }
            }
            catch (Exception ex)
            {
                d.Write = false;
                d.Reason = "Erro: " + ex.Message;
            }
            if (d.Write && d.Target != null) _prepared[item.Id] = new Prepared(d.Target, item.Size, item.MTime);
            reply.Decisions.Add(d);
        }
        return reply;
    }

    private void DecideWrite(RestoreItem item, string target, RestoreDecision d)
    {
        if (File.Exists(target))
        {
            var fi = new FileInfo(target);
            bool identical = fi.Length == item.Size && Math.Abs(fi.LastWriteTimeUtc.Ticks - item.MTime) < TimeSpan.TicksPerSecond * 2;
            if (identical)
            {
                d.Reason = "Já existe um arquivo idêntico no destino.";
                return;
            }
            switch (Options.Conflict)
            {
                case ConflictPolicy.Skip:
                    d.Reason = "Já existe no destino (ignorado).";
                    return;
                case ConflictPolicy.ReplaceIfNewer:
                    if (item.MTime <= fi.LastWriteTimeUtc.Ticks)
                    {
                        d.Reason = "O arquivo do destino é mais recente (mantido).";
                        return;
                    }
                    break;
                case ConflictPolicy.KeepBoth:
                    target = PathUtil.UniqueName(target);
                    break;
                case ConflictPolicy.Replace:
                    break;
            }
        }
        d.Write = true;
        d.Target = target;
        string partial = target + FileReceiver.PartialExtension;
        if (File.Exists(partial))
        {
            long len = new FileInfo(partial).Length;
            d.Offset = len <= item.Size ? len : 0;
        }
    }

    /// <summary>Converte "Maria/Documentos/x.docx" no caminho real do notebook novo.</summary>
    public string? MapTarget(string logical)
    {
        var parts = PathUtil.NormalizeLogical(logical).Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        UserProfileInfo? primary = FindUser(Options.PrimaryUser) ?? _users.Values.FirstOrDefault(u => u.IsCurrent && !u.IsPublic) ?? _users.Values.FirstOrDefault(u => !u.IsPublic);

        if (parts[0].Equals(FolderNames.OtherFiles, StringComparison.OrdinalIgnoreCase))
        {
            if (parts.Length < 3) return null;
            string driveLabel = parts[1];
            string rest = Combine(parts.Skip(2));
            if (Options.OtherFiles == OtherFilesRestoreMode.OriginalPath && driveLabel.StartsWith("Disco ") && driveLabel.Length == 7 && OperatingSystem.IsWindows())
            {
                string drive = driveLabel[6] + @":\";
                if (_env.GetFixedDriveRoots().Any(d => d.Equals(drive, StringComparison.OrdinalIgnoreCase)))
                    return Path.Combine(drive, rest);
            }
            if (primary == null) return null;
            return Path.Combine(DocumentsOf(primary), FolderNames.RestoredOtherFiles, driveLabel, rest);
        }

        string backupUser = parts[0];
        UserProfileInfo? user = null;
        if (Options.UserMap.TryGetValue(backupUser, out var mapped))
        {
            if (string.IsNullOrEmpty(mapped)) return null; // usuário marcado para não restaurar
            user = FindUser(mapped);
        }
        else if (backupUser.Equals(FolderNames.PublicUser, StringComparison.OrdinalIgnoreCase))
        {
            user = FindUser(FolderNames.PublicUser);
        }

        if (user == null)
        {
            if (primary == null) return null;
            return Path.Combine(DocumentsOf(primary), FolderNames.RestoredOtherFiles, backupUser, Combine(parts.Skip(1)));
        }

        string second = parts[1];
        if (parts.Length == 2) return Path.Combine(user.ProfilePath, second);
        string tail = Combine(parts.Skip(2));
        var kf = FolderNames.FromBackupName(second);
        if (kf != null)
        {
            string baseDir = user.KnownFolders.TryGetValue(kf.Value, out var p) ? p : Path.Combine(user.ProfilePath, DefaultFolderName(kf.Value));
            return Path.Combine(baseDir, tail);
        }
        if (second.Equals(FolderNames.Browsers, StringComparison.OrdinalIgnoreCase))
            return Path.Combine(DocumentsOf(user), FolderNames.RestoredBrowsers, tail);
        return Path.Combine(user.ProfilePath, second, tail);
    }

    private UserProfileInfo? FindUser(string? name) =>
        string.IsNullOrEmpty(name) ? null : _users.GetValueOrDefault(name);

    private static string DocumentsOf(UserProfileInfo u) =>
        u.KnownFolders.TryGetValue(KnownFolder.Documents, out var d) ? d : Path.Combine(u.ProfilePath, "Documents");

    private static string DefaultFolderName(KnownFolder kf) => kf switch
    {
        KnownFolder.Desktop => "Desktop",
        KnownFolder.Documents => "Documents",
        KnownFolder.Downloads => "Downloads",
        KnownFolder.Pictures => "Pictures",
        KnownFolder.Videos => "Videos",
        KnownFolder.Music => "Music",
        KnownFolder.Favorites => "Favorites",
        _ => "OneDrive",
    };

    private static string Combine(IEnumerable<string> parts) => Path.Combine(parts.ToArray());

    // ---------- recepção dos dados ----------

    /// <summary>Retorna uma mensagem de erro para enviar ao servidor, ou null.</summary>
    public RestoreFileResultMsg? OnBegin(FileBeginMsg msg)
    {
        DisposeCurrent();
        _failedFileId = -1;
        if (!_prepared.TryGetValue(msg.FileId, out var p))
        {
            _failedFileId = msg.FileId;
            return Fail(msg.FileId, "Arquivo não preparado.", null);
        }
        try
        {
            _current = FileReceiver.Open(msg.JobId, msg.FileId, p.Target, msg.Offset, msg.Size, msg.MTime, msg.CTime);
            return null;
        }
        catch (Exception ex)
        {
            _failedFileId = msg.FileId;
            return Fail(msg.FileId, ex.Message, p.Target);
        }
    }

    public async Task<RestoreFileResultMsg?> OnChunkAsync(long fileId, ReadOnlyMemory<byte> data)
    {
        if (fileId == _failedFileId || _current == null || _current.FileId != fileId) return null;
        try
        {
            await _current.WriteAsync(data).ConfigureAwait(false);
            BytesWritten += data.Length;
            return null;
        }
        catch (Exception ex)
        {
            string target = _current.FinalPath;
            DisposeCurrent();
            _failedFileId = fileId;
            return Fail(fileId, IsDiskFull(ex) ? "Sem espaço no disco do notebook." : ex.Message, target);
        }
    }

    public RestoreFileResultMsg? OnEnd(FileEndMsg msg)
    {
        if (msg.FileId == _failedFileId)
        {
            _failedFileId = -1;
            return null; // erro já informado
        }
        if (_current == null || _current.FileId != msg.FileId) return Fail(msg.FileId, "Dados recebidos fora de ordem.", null);
        var cur = _current;
        _current = null;
        string target = cur.FinalPath;
        try
        {
            string sha = cur.Close();
            if (!sha.Equals(msg.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(cur.PartialPath);
                return Fail(msg.FileId, "Hash SHA-256 divergente (arquivo corrompido na transferência).", target);
            }
            cur.Commit(target, overwrite: true);
            FilesWritten++;
            _prepared.Remove(msg.FileId);
            return new RestoreFileResultMsg { JobId = msg.JobId, FileId = msg.FileId, Ok = true, Sha256 = sha, Target = target };
        }
        catch (Exception ex)
        {
            return Fail(msg.FileId, ex.Message, target);
        }
    }

    public void OnError(FileErrorMsg msg)
    {
        if (_current != null && _current.FileId == msg.FileId) DisposeCurrent();
    }

    private RestoreFileResultMsg Fail(long fileId, string error, string? target)
    {
        _log?.Invoke($"Restauração: {target ?? fileId.ToString()}: {error}");
        return new RestoreFileResultMsg { JobId = JobId, FileId = fileId, Ok = false, Error = error, Target = target };
    }

    private static bool IsDiskFull(Exception ex) => ex is IOException io && (io.HResult & 0xFFFF) is 0x70 or 0x27;

    private static void TryDelete(string p)
    {
        try { File.Delete(p); } catch { }
    }

    private void DisposeCurrent()
    {
        _current?.Dispose();
        _current = null;
    }

    /// <summary>Pós-processamento: aplica favoritos do Chrome/Edge quando o navegador está fechado.</summary>
    public List<string> Finish()
    {
        DisposeCurrent();
        var notes = new List<string>();
        if (!Options.ApplyBookmarks) return notes;
        foreach (var kv in Options.UserMap)
        {
            if (string.IsNullOrEmpty(kv.Value)) continue;
            var user = FindUser(kv.Value);
            if (user == null || user.IsPublic) continue;
            string restored = Path.Combine(DocumentsOf(user), FolderNames.RestoredBrowsers);
            foreach (var (browser, process, userData) in new[]
            {
                ("Chrome", "chrome", Path.Combine(_env.GetLocalAppData(user), "Google", "Chrome", "User Data")),
                ("Edge", "msedge", Path.Combine(_env.GetLocalAppData(user), "Microsoft", "Edge", "User Data")),
            })
            {
                string src = Path.Combine(restored, browser, "Default", "Bookmarks");
                if (!File.Exists(src)) continue;
                if (_env.IsProcessRunning(process))
                {
                    notes.Add($"{browser} aberto em {user.Name}: favoritos não aplicados automaticamente. Importe o arquivo \"Favoritos para importar.html\" em {Path.Combine(restored, browser)}.");
                    continue;
                }
                bool installed = Directory.Exists(userData) || Directory.Exists(Path.GetDirectoryName(userData)!);
                if (!installed)
                {
                    notes.Add($"{browser} não encontrado em {user.Name}: os favoritos ficaram em {Path.Combine(restored, browser)}.");
                    continue;
                }
                try
                {
                    string dstDir = Path.Combine(userData, "Default");
                    Directory.CreateDirectory(dstDir);
                    string dst = Path.Combine(dstDir, "Bookmarks");
                    if (File.Exists(dst))
                    {
                        string bak = dst + ".antes-da-restauracao";
                        File.Copy(dst, bak, overwrite: true);
                    }
                    File.Copy(src, dst, overwrite: true);
                    TryDelete(Path.Combine(dstDir, "Bookmarks.bak"));
                    notes.Add($"Favoritos do {browser} aplicados para {user.Name} (o arquivo anterior foi guardado como Bookmarks.antes-da-restauracao).");
                }
                catch (Exception ex)
                {
                    notes.Add($"Não foi possível aplicar os favoritos do {browser} para {user.Name}: {ex.Message}");
                }
            }
        }
        return notes;
    }

    public void Dispose() => DisposeCurrent();
}
