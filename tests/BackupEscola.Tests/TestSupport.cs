using System.Security.Cryptography;
using BackupEscola.ClientCore;
using BackupEscola.ServerCore;
using BackupEscola.Shared.Model;

namespace BackupEscola.Tests;

/// <summary>Ambiente de notebook simulado em pastas temporárias (permite testar o cliente fora do Windows).</summary>
public sealed class FakeEnvironment : IClientEnvironment
{
    public FakeEnvironment(string root, string machineId, string computerName)
    {
        Root = root;
        MachineId = machineId;
        ComputerName = computerName;
        UsersDir = Path.Combine(root, "Users");
        DriveRoot = Path.Combine(root, "C");
        Directory.CreateDirectory(UsersDir);
        Directory.CreateDirectory(DriveRoot);
    }

    public string Root { get; }
    public string MachineId { get; }
    public string ComputerName { get; }
    public string UsersDir { get; }
    public string DriveRoot { get; }
    public List<UserProfileInfo> Users { get; } = new();

    public UserProfileInfo AddUser(string name, bool isCurrent = true, string? redirectDocumentsTo = null)
    {
        string profile = Path.Combine(UsersDir, name);
        var u = new UserProfileInfo { Name = name, ProfilePath = profile, IsCurrent = isCurrent };
        foreach (var (kf, dir) in new[]
        {
            (KnownFolder.Desktop, "Desktop"), (KnownFolder.Documents, "Documents"), (KnownFolder.Downloads, "Downloads"),
            (KnownFolder.Pictures, "Pictures"), (KnownFolder.Videos, "Videos"), (KnownFolder.Music, "Music"),
        })
        {
            string p = kf == KnownFolder.Documents && redirectDocumentsTo != null ? redirectDocumentsTo : Path.Combine(profile, dir);
            Directory.CreateDirectory(p);
            u.KnownFolders[kf] = p;
        }
        Users.Add(u);
        return u;
    }

    public MachineInfo CollectInfo() => new()
    {
        MachineId = MachineId,
        ComputerName = ComputerName,
        CurrentUser = "ESCOLA\\" + (Users.FirstOrDefault(u => u.IsCurrent)?.Name ?? ""),
        Manufacturer = "Fabricante Teste",
        Model = "Modelo X",
        SerialNumber = "SN-" + MachineId,
        OsName = "Windows 11 Pro (simulado)",
        OsVersion = "10.0.22631",
        Users = Users,
        Disks = new List<DiskInfo> { new() { Name = "C:\\", Label = "Sistema", Format = "NTFS", DriveType = "Fixo", TotalBytes = 256L << 30, FreeBytes = 100L << 30 } },
    };

    public List<UserProfileInfo> GetUsers(bool includePublic) => Users.Where(u => includePublic || !u.IsPublic).ToList();
    public List<DiskInfo> GetDisks() => CollectInfo().Disks;
    public List<string> GetFixedDriveRoots() => new() { DriveRoot };
    public List<string> GetSystemExcludedPaths() => new() { UsersDir };
    public string GetLocalAppData(UserProfileInfo user) => Path.Combine(user.ProfilePath, "AppData", "Local");
    public string GetRoamingAppData(UserProfileInfo user) => Path.Combine(user.ProfilePath, "AppData", "Roaming");
    public bool IsProcessRunning(string processName) => false;
    public string? GetShadowCopyPath(string originalPath) => null;
    public void ReleaseShadowCopies() { }
    public void KeepAwake(bool busy) { }
}

public static class TestUtil
{
    /// <summary>Lê um relatório, esperando o servidor terminar de gravá-lo (é gerado logo após o status final).</summary>
    public static string ReadReport(string path)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (File.Exists(path)) return File.ReadAllText(path);
            }
            catch (IOException) when (sw.Elapsed < TimeSpan.FromSeconds(10)) { }
            if (sw.Elapsed > TimeSpan.FromSeconds(10)) return File.ReadAllText(path);
            Thread.Sleep(100);
        }
    }

    public static string NewTempDir(string prefix)
    {
        string p = Path.Combine(Path.GetTempPath(), "bkesc_tests", prefix + "_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(p);
        return p;
    }

    public static void WriteFile(string path, string content, DateTime? mtime = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        if (mtime.HasValue) File.SetLastWriteTimeUtc(path, mtime.Value);
    }

    public static void WriteRandom(string path, int size, int seed)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        File.WriteAllBytes(path, data);
    }

    public static string Sha(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    public static async Task WaitUntil(Func<bool> condition, TimeSpan timeout, string what)
    {
        var end = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < end)
        {
            if (condition()) return;
            await Task.Delay(50);
        }
        throw new TimeoutException("Tempo esgotado aguardando: " + what);
    }
}

/// <summary>Servidor real (JobManager + TCP em porta efêmera) para testes ponta a ponta.</summary>
public sealed class TestServer : IAsyncDisposable
{
    public TestServer(string? dbPath = null, string? dest = null, int maxConcurrent = 5)
    {
        Dir = TestUtil.NewTempDir("server");
        DbPath = dbPath ?? Path.Combine(Dir, "servidor.db");
        Db = new Database(DbPath);
        Manager = new JobManager(Db);
        var s = Manager.Settings;
        s.DestinationRoot = dest ?? Path.Combine(Dir, "BACKUPS_ESCOLA");
        s.MaxConcurrent = maxConcurrent;
        s.TcpPort = 0;
        s.DiscoveryPort = 0;
        s.MinFreeSpaceGB = 0;
        s.VerifyReread = true;
        Manager.SaveSettings(s);
        Manager.StartListening();
    }

    public string Dir { get; }
    public string DbPath { get; }
    public Database Db { get; }
    public JobManager Manager { get; }
    public string Address => $"127.0.0.1:{Manager.ListeningPort}";

    public async Task<MachineState> WaitForMachine(string machineId)
    {
        await TestUtil.WaitUntil(() => Manager.GetMachine(machineId)?.Connected == true, TimeSpan.FromSeconds(20), "conexão do notebook " + machineId);
        return Manager.GetMachine(machineId)!;
    }

    public async Task<JobBase> WaitForJobEnd(string machineId, int seconds = 60)
    {
        await TestUtil.WaitUntil(() =>
        {
            var j = Manager.GetMachine(machineId)?.CurrentJob;
            return j != null && StatusText.IsTerminal(j.Status);
        }, TimeSpan.FromSeconds(seconds), "término do trabalho");
        return Manager.GetMachine(machineId)!.CurrentJob!;
    }

    public async ValueTask DisposeAsync()
    {
        await Manager.DisposeAsync();
        Db.Dispose();
    }
}

public sealed class TestClient : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _run;

    public TestClient(FakeEnvironment env, string server)
    {
        Env = env;
        Agent = new AgentClient(env, server);
        _run = Task.Run(() => Agent.RunAsync(_cts.Token));
    }

    public FakeEnvironment Env { get; }
    public AgentClient Agent { get; }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { await _run; } catch { }
        _cts.Dispose();
    }
}
