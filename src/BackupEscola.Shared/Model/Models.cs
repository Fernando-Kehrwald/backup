using System.Text.Json.Serialization;

namespace BackupEscola.Shared.Model;

/// <summary>Pastas conhecidas do Windows tratadas de forma especial.</summary>
public enum KnownFolder
{
    Desktop,
    Documents,
    Downloads,
    Pictures,
    Videos,
    Music,
    Favorites,
    OneDrive,
}

public enum BackupMode
{
    /// <summary>Copia as principais pastas pessoais dos usuários.</summary>
    Rapido,
    /// <summary>Perfis completos + varredura complementar dos discos.</summary>
    Completo,
    /// <summary>Usuários, pastas, discos e extensões escolhidos pelo técnico.</summary>
    Personalizado,
    /// <summary>Somente arquivos novos ou modificados desde o último backup (grava na mesma pasta).</summary>
    Incremental,
}

public enum ConflictPolicy
{
    KeepBoth,
    Replace,
    Skip,
    ReplaceIfNewer,
}

public enum OtherFilesRestoreMode
{
    /// <summary>Restaura no caminho original (ex.: C:\Material Escolar) se o disco existir.</summary>
    OriginalPath,
    /// <summary>Restaura em Documentos\Arquivos restaurados\Disco X do usuário principal.</summary>
    DocumentsFolder,
}

public enum IssueKind
{
    CloudOnly,
    AccessDenied,
    Error,
    BrowserOpen,
    Info,
    Ignored,
}

public enum FileErrorKind
{
    NotFound,
    Locked,
    AccessDenied,
    CloudOnly,
    IoError,
    Aborted,
    HashMismatch,
    DestinationError,
    TooLargeForDestination,
}

public sealed class DiskInfo
{
    public string Name { get; set; } = "";
    public string Label { get; set; } = "";
    public string Format { get; set; } = "";
    public string DriveType { get; set; } = "";
    public long TotalBytes { get; set; }
    public long FreeBytes { get; set; }
    [JsonIgnore] public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
}

public sealed class UserProfileInfo
{
    /// <summary>Nome da pasta do perfil (ex.: "Maria").</summary>
    public string Name { get; set; } = "";
    public string ProfilePath { get; set; } = "";
    public string? Sid { get; set; }
    public bool IsCurrent { get; set; }
    public bool IsPublic { get; set; }
    /// <summary>Caminho real de cada pasta conhecida (já resolvidos redirecionamentos).</summary>
    public Dictionary<KnownFolder, string> KnownFolders { get; set; } = new();
    /// <summary>Outras pastas do OneDrive (ex.: "OneDrive - Escola") além da principal.</summary>
    public List<string> ExtraOneDriveFolders { get; set; } = new();
}

public sealed class MachineInfo
{
    public string MachineId { get; set; } = "";
    public string ComputerName { get; set; } = "";
    public string CurrentUser { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string Model { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string OsName { get; set; } = "";
    public string OsVersion { get; set; } = "";
    public string ClientVersion { get; set; } = "";
    public bool IsAdmin { get; set; }
    public List<string> IpAddresses { get; set; } = new();
    public List<UserProfileInfo> Users { get; set; } = new();
    public List<DiskInfo> Disks { get; set; } = new();
    public List<string> RunningBrowsers { get; set; } = new();
}

/// <summary>Plano de backup enviado ao cliente para a varredura.</summary>
public sealed class BackupPlan
{
    public BackupMode Mode { get; set; } = BackupMode.Completo;
    /// <summary>Nomes de perfil a copiar. Vazio = todos.</summary>
    public List<string> Users { get; set; } = new();
    public bool IncludePublic { get; set; } = true;
    public List<KnownFolder> KnownFolders { get; set; } = Enum.GetValues<KnownFolder>().ToList();
    /// <summary>Copiar todo o conteúdo do perfil (exceto AppData e exclusões).</summary>
    public bool WholeProfile { get; set; } = true;
    public List<string> ExtraFolders { get; set; } = new();
    public List<string> ExcludedPaths { get; set; } = new();
    public bool ComplementaryScan { get; set; } = true;
    /// <summary>Discos para varredura complementar (ex.: "C:\"). Vazio = todos os discos fixos.</summary>
    public List<string> ScanDrives { get; set; } = new();
    /// <summary>Extensões (sem ponto, minúsculas) procuradas na varredura complementar.</summary>
    public List<string> Extensions { get; set; } = new();
    public List<string> ExcludedDirNames { get; set; } = new();
    public List<string> ExcludedFilePatterns { get; set; } = new();
    public bool Browsers { get; set; } = true;
    public bool BrowserHistory { get; set; }
    public bool UseShadowCopy { get; set; } = true;

    public BackupPlan Clone() => System.Text.Json.JsonSerializer.Deserialize<BackupPlan>(
        System.Text.Json.JsonSerializer.Serialize(this, Protocol.Json.Options), Protocol.Json.Options)!;
}

public sealed class RestoreOptions
{
    /// <summary>Pasta de usuário no backup → nome do perfil no notebook novo.</summary>
    public Dictionary<string, string> UserMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Perfil que recebe "Outros Arquivos" e itens não associados.</summary>
    public string PrimaryUser { get; set; } = "";
    public ConflictPolicy Conflict { get; set; } = ConflictPolicy.KeepBoth;
    public OtherFilesRestoreMode OtherFiles { get; set; } = OtherFilesRestoreMode.OriginalPath;
    public bool ApplyBookmarks { get; set; } = true;
}

public sealed class ScanEntry
{
    [JsonPropertyName("i")] public long Id { get; set; }
    [JsonPropertyName("p")] public string Path { get; set; } = "";
    [JsonPropertyName("r")] public string Rel { get; set; } = "";
    [JsonPropertyName("s")] public long Size { get; set; }
    [JsonPropertyName("m")] public long MTime { get; set; }
    [JsonPropertyName("c")] public long CTime { get; set; }
}

public sealed class ScanIssue
{
    public string Path { get; set; } = "";
    public IssueKind Kind { get; set; }
    public string Message { get; set; } = "";
    public long Size { get; set; }
}

public sealed class GeneratedFile
{
    public string Rel { get; set; } = "";
    public string Content { get; set; } = "";
}

public sealed class ScanStats
{
    public long Files { get; set; }
    public long Bytes { get; set; }
    public long Directories { get; set; }
    public long CloudOnly { get; set; }
    public long Inaccessible { get; set; }
    public long Duplicates { get; set; }
    public long Ignored { get; set; }
}

public sealed class DirEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public bool IsDir { get; set; }
    public long Size { get; set; }
    /// <summary>Rótulo extra (ex.: "Usuário", "Disco").</summary>
    public string? Tag { get; set; }
}

public sealed class FileRequest
{
    [JsonPropertyName("i")] public long Id { get; set; }
    [JsonPropertyName("p")] public string Path { get; set; } = "";
    [JsonPropertyName("o")] public long Offset { get; set; }
}

public sealed class RestoreItem
{
    [JsonPropertyName("i")] public long Id { get; set; }
    [JsonPropertyName("l")] public string Logical { get; set; } = "";
    [JsonPropertyName("s")] public long Size { get; set; }
    [JsonPropertyName("m")] public long MTime { get; set; }
}

public sealed class RestoreDecision
{
    [JsonPropertyName("i")] public long Id { get; set; }
    [JsonPropertyName("w")] public bool Write { get; set; }
    [JsonPropertyName("o")] public long Offset { get; set; }
    [JsonPropertyName("t")] public string? Target { get; set; }
    [JsonPropertyName("r")] public string? Reason { get; set; }
}
