using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Protocol;
using Microsoft.Win32;

namespace BackupEscola.ClientCore;

[SupportedOSPlatform("windows")]
public sealed class WindowsEnvironment : IClientEnvironment
{
    private const string DownloadsGuid = "{374DE290-123F-4565-9164-39C4925E467B}";
    private readonly ShadowCopyManager _shadow = new();
    private readonly object _usersLock = new();
    private List<UserProfileInfo>? _usersCache;
    private DateTime _usersCacheTime;
    private readonly Action<string>? _log;

    public WindowsEnvironment(Action<string>? log = null) => _log = log;

    public static string ClientVersion =>
        typeof(WindowsEnvironment).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public MachineInfo CollectInfo()
    {
        var info = new MachineInfo
        {
            ComputerName = Environment.MachineName,
            OsVersion = Environment.OSVersion.Version.ToString(),
            ClientVersion = ClientVersion,
            IsAdmin = IsAdministrator(),
            IpAddresses = Discovery.GetLocalIPv4Addresses(),
        };

        TryWmi("SELECT Manufacturer, Model, UserName FROM Win32_ComputerSystem", mo =>
        {
            info.Manufacturer = Str(mo["Manufacturer"]);
            info.Model = Str(mo["Model"]);
            string user = Str(mo["UserName"]);
            if (user.Length > 0) info.CurrentUser = user;
        });
        TryWmi("SELECT SerialNumber FROM Win32_BIOS", mo => info.SerialNumber = Str(mo["SerialNumber"]));
        TryWmi("SELECT Caption, Version FROM Win32_OperatingSystem", mo =>
        {
            info.OsName = Str(mo["Caption"]);
            info.OsVersion = Str(mo["Version"]);
        });

        if (string.IsNullOrEmpty(info.Manufacturer) || string.IsNullOrEmpty(info.Model))
        {
            using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            if (string.IsNullOrEmpty(info.Manufacturer)) info.Manufacturer = Str(bios?.GetValue("SystemManufacturer"));
            if (string.IsNullOrEmpty(info.Model)) info.Model = Str(bios?.GetValue("SystemProductName"));
        }
        if (string.IsNullOrEmpty(info.OsName))
        {
            using var cv = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string name = Str(cv?.GetValue("ProductName"));
            if (Environment.OSVersion.Version.Build >= 22000) name = name.Replace("Windows 10", "Windows 11");
            info.OsName = name;
        }
        if (string.IsNullOrEmpty(info.CurrentUser)) info.CurrentUser = Environment.UserName;

        string machineGuid = "";
        try
        {
            using var crypto = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            machineGuid = Str(crypto?.GetValue("MachineGuid"));
        }
        catch
        {
        }
        info.MachineId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{machineGuid}|{info.SerialNumber}|{info.ComputerName}".ToUpperInvariant())))[..24];

        info.Users = GetUsers(includePublic: true, forceRefresh: true);
        string current = info.CurrentUser.Contains('\\') ? info.CurrentUser[(info.CurrentUser.LastIndexOf('\\') + 1)..] : info.CurrentUser;
        foreach (var u in info.Users)
            u.IsCurrent = !u.IsPublic && string.Equals(Path.GetFileName(u.ProfilePath), current, StringComparison.OrdinalIgnoreCase);
        info.Disks = GetDisks();
        foreach (var (proc, name) in new[] { ("chrome", "Google Chrome"), ("msedge", "Microsoft Edge"), ("firefox", "Mozilla Firefox") })
            if (IsProcessRunning(proc)) info.RunningBrowsers.Add(name);
        return info;
    }

    public List<UserProfileInfo> GetUsers(bool includePublic) => GetUsers(includePublic, forceRefresh: false);

    private List<UserProfileInfo> GetUsers(bool includePublic, bool forceRefresh)
    {
        List<UserProfileInfo> all;
        lock (_usersLock)
        {
            if (forceRefresh || _usersCache == null || DateTime.UtcNow - _usersCacheTime > TimeSpan.FromMinutes(2))
            {
                _usersCache = LoadUsers();
                _usersCacheTime = DateTime.UtcNow;
            }
            all = _usersCache;
        }
        return includePublic ? all.ToList() : all.Where(u => !u.IsPublic).ToList();
    }

    private List<UserProfileInfo> LoadUsers()
    {
        var list = new List<UserProfileInfo>();
        using var pl = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        if (pl != null)
        {
            foreach (string sid in pl.GetSubKeyNames())
            {
                if (!(sid.StartsWith("S-1-5-21-") || sid.StartsWith("S-1-12-1-")) || sid.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                    continue;
                using var k = pl.OpenSubKey(sid);
                string path = Environment.ExpandEnvironmentVariables(Str(k?.GetValue("ProfileImagePath")));
                if (path.Length == 0 || !Directory.Exists(path)) continue;
                var u = new UserProfileInfo { Name = Path.GetFileName(path), ProfilePath = path, Sid = sid };
                try
                {
                    ResolveKnownFolders(u);
                }
                catch (Exception ex)
                {
                    _log?.Invoke($"Pastas de {u.Name}: {ex.Message}");
                    FillDefaults(u);
                }
                list.Add(u);
            }

            string pub = Environment.ExpandEnvironmentVariables(Str(pl.GetValue("Public")));
            if (pub.Length == 0) pub = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", "Users", "Public");
            if (Directory.Exists(pub))
            {
                var p = new UserProfileInfo { Name = "Public", ProfilePath = pub, IsPublic = true };
                foreach (var (kf, dir) in new[]
                {
                    (KnownFolder.Desktop, "Desktop"), (KnownFolder.Documents, "Documents"), (KnownFolder.Downloads, "Downloads"),
                    (KnownFolder.Pictures, "Pictures"), (KnownFolder.Videos, "Videos"), (KnownFolder.Music, "Music"),
                })
                {
                    string d = Path.Combine(pub, dir);
                    if (Directory.Exists(d)) p.KnownFolders[kf] = d;
                }
                list.Add(p);
            }
        }
        return list;
    }

    private static void FillDefaults(UserProfileInfo u)
    {
        var defaults = new Dictionary<KnownFolder, string>
        {
            [KnownFolder.Desktop] = "Desktop",
            [KnownFolder.Documents] = "Documents",
            [KnownFolder.Downloads] = "Downloads",
            [KnownFolder.Pictures] = "Pictures",
            [KnownFolder.Videos] = "Videos",
            [KnownFolder.Music] = "Music",
            [KnownFolder.Favorites] = "Favorites",
        };
        foreach (var kv in defaults)
        {
            if (u.KnownFolders.ContainsKey(kv.Key)) continue;
            string p = Path.Combine(u.ProfilePath, kv.Value);
            if (Directory.Exists(p)) u.KnownFolders[kv.Key] = p;
        }
        if (!u.KnownFolders.ContainsKey(KnownFolder.OneDrive))
        {
            try
            {
                var od = Directory.GetDirectories(u.ProfilePath, "OneDrive*").OrderBy(x => x.Length).ToList();
                if (od.Count > 0)
                {
                    u.KnownFolders[KnownFolder.OneDrive] = od[0];
                    foreach (var extra in od.Skip(1))
                        if (!u.ExtraOneDriveFolders.Contains(extra, StringComparer.OrdinalIgnoreCase)) u.ExtraOneDriveFolders.Add(extra);
                }
            }
            catch
            {
            }
        }
    }

    /// <summary>Lê "User Shell Folders" do registro do usuário (carregando o NTUSER.DAT se necessário).</summary>
    private void ResolveKnownFolders(UserProfileInfo u)
    {
        string? tempHive = null;
        RegistryKey? root = null;
        try
        {
            root = Registry.Users.OpenSubKey(u.Sid!);
            if (root == null && IsAdministrator())
            {
                string ntuser = Path.Combine(u.ProfilePath, "NTUSER.DAT");
                if (File.Exists(ntuser))
                {
                    string name = "BKESC_" + Math.Abs(u.Sid!.GetHashCode());
                    if (RunHidden("reg.exe", $"load \"HKU\\{name}\" \"{ntuser}\"") == 0)
                    {
                        tempHive = name;
                        root = Registry.Users.OpenSubKey(name);
                    }
                }
            }

            if (root != null)
            {
                var oneDrives = new List<string>();
                using (var accounts = root.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts"))
                {
                    if (accounts != null)
                    {
                        foreach (var acc in accounts.GetSubKeyNames())
                        {
                            using var a = accounts.OpenSubKey(acc);
                            string folder = Str(a?.GetValue("UserFolder"));
                            if (folder.Length > 0 && Directory.Exists(folder) && !oneDrives.Contains(folder, StringComparer.OrdinalIgnoreCase))
                                oneDrives.Add(folder);
                        }
                    }
                }
                using (var env = root.OpenSubKey("Environment"))
                {
                    string od = Str(env?.GetValue("OneDrive", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
                    od = Expand(od, u.ProfilePath, null);
                    if (od.Length > 0 && Directory.Exists(od) && !oneDrives.Contains(od, StringComparer.OrdinalIgnoreCase))
                        oneDrives.Insert(0, od);
                }
                if (oneDrives.Count > 0)
                {
                    u.KnownFolders[KnownFolder.OneDrive] = oneDrives[0];
                    u.ExtraOneDriveFolders.AddRange(oneDrives.Skip(1));
                }

                using var usf = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
                if (usf != null)
                {
                    var map = new (KnownFolder, string)[]
                    {
                        (KnownFolder.Desktop, "Desktop"), (KnownFolder.Documents, "Personal"), (KnownFolder.Downloads, DownloadsGuid),
                        (KnownFolder.Pictures, "My Pictures"), (KnownFolder.Videos, "My Video"), (KnownFolder.Music, "My Music"),
                        (KnownFolder.Favorites, "Favorites"),
                    };
                    string? oneDrive = u.KnownFolders.GetValueOrDefault(KnownFolder.OneDrive);
                    foreach (var (kf, valueName) in map)
                    {
                        string raw = Str(usf.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
                        string path = Expand(raw, u.ProfilePath, oneDrive);
                        if (path.Length > 0 && !path.Contains('%') && Directory.Exists(path)) u.KnownFolders[kf] = path;
                    }
                }
            }
        }
        finally
        {
            root?.Dispose();
            if (tempHive != null)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                RunHidden("reg.exe", $"unload \"HKU\\{tempHive}\"");
            }
        }
        FillDefaults(u);
    }

    private static string Expand(string raw, string profile, string? oneDrive)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        string s = raw.Replace("%USERPROFILE%", profile, StringComparison.OrdinalIgnoreCase);
        if (oneDrive != null) s = s.Replace("%OneDrive%", oneDrive, StringComparison.OrdinalIgnoreCase);
        if (s.Contains('%'))
        {
            s = s.Replace("%SystemDrive%", Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:", StringComparison.OrdinalIgnoreCase);
            s = s.Replace("%PUBLIC%", Environment.GetEnvironmentVariable("PUBLIC") ?? "", StringComparison.OrdinalIgnoreCase);
        }
        return s;
    }

    public List<DiskInfo> GetDisks()
    {
        var list = new List<DiskInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable)) continue;
                list.Add(new DiskInfo
                {
                    Name = d.Name,
                    Label = d.VolumeLabel,
                    Format = d.DriveFormat,
                    DriveType = d.DriveType == DriveType.Fixed ? "Fixo" : "Removível",
                    TotalBytes = d.TotalSize,
                    FreeBytes = d.AvailableFreeSpace,
                });
            }
            catch
            {
            }
        }
        return list;
    }

    public List<string> GetFixedDriveRoots() =>
        DriveInfo.GetDrives().Where(d =>
        {
            try { return d.IsReady && d.DriveType == DriveType.Fixed; } catch { return false; }
        }).Select(d => d.Name).ToList();

    public List<string> GetSystemExcludedPaths()
    {
        var list = new List<string>();
        void Add(string? p)
        {
            if (!string.IsNullOrWhiteSpace(p)) list.Add(p);
        }
        Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        Add(Path.GetTempPath());
        // perfis de usuário (inclusive em outros discos): tratados pela seleção de usuários
        foreach (var u in GetUsers(includePublic: true)) Add(u.ProfilePath);
        try
        {
            using var pl = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
            Add(Environment.ExpandEnvironmentVariables(Str(pl?.GetValue("ProfilesDirectory"))));
        }
        catch
        {
        }
        // a própria pasta do Cliente.exe (pendrive)
        Add(AppContext.BaseDirectory);
        return list;
    }

    public string GetLocalAppData(UserProfileInfo user) => Path.Combine(user.ProfilePath, "AppData", "Local");
    public string GetRoamingAppData(UserProfileInfo user) => Path.Combine(user.ProfilePath, "AppData", "Roaming");

    public bool IsProcessRunning(string processName)
    {
        try
        {
            var procs = Process.GetProcessesByName(processName);
            bool any = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            return any;
        }
        catch
        {
            return false;
        }
    }

    public string? GetShadowCopyPath(string originalPath) => IsAdministrator() ? _shadow.GetShadowPath(originalPath, _log) : null;

    public void ReleaseShadowCopies() => _shadow.ReleaseAll(_log);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;

    public void KeepAwake(bool busy)
    {
        try
        {
            SetThreadExecutionState(busy ? EsContinuous | EsSystemRequired : EsContinuous);
        }
        catch
        {
        }
    }

    public static bool IsAdministrator()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static int RunHidden(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p == null) return -1;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            if (!p.WaitForExit(15000))
            {
                try { p.Kill(); } catch { }
                return -1;
            }
            return p.ExitCode;
        }
        catch
        {
            return -1;
        }
    }

    private void TryWmi(string query, Action<ManagementBaseObject> action)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(query);
            using var results = searcher.Get();
            foreach (var mo in results)
            {
                using (mo)
                {
                    action(mo);
                }
                break;
            }
        }
        catch (Exception ex)
        {
            _log?.Invoke("WMI: " + ex.Message);
        }
    }

    private static string Str(object? o) => (o?.ToString() ?? "").Trim();
}
