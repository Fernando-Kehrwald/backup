using BackupEscola.Shared.Model;
using BackupEscola.Shared.Util;

namespace BackupEscola.ServerCore;

public enum JobType
{
    Backup = 0,
    Restore = 1,
}

public enum JobStatus
{
    WaitingConnection = 0,
    Scanning = 1,
    Analyzed = 2,
    Queued = 3,
    Transferring = 4,
    Verifying = 5,
    Completed = 6,
    CompletedWithIssues = 7,
    Paused = 8,
    Interrupted = 9,
    Cancelled = 10,
    Failed = 11,
    WaitingSpace = 12,
}

public enum FileStatus
{
    Pending = 0,
    Done = 1,
    Failed = 2,
    Skipped = 3,
    Unchanged = 4,
}

/// <summary>Tipo visual do estado (cores no painel).</summary>
public enum StatusKind
{
    Neutral,
    Connected,
    Active,
    Queued,
    Success,
    Warning,
    Error,
    Paused,
    Offline,
}

public static class StatusText
{
    public static string Of(JobStatus s) => s switch
    {
        JobStatus.WaitingConnection => "Aguardando conexão",
        JobStatus.Scanning => "Analisando",
        JobStatus.Analyzed => "Analisado",
        JobStatus.Queued => "Na fila",
        JobStatus.Transferring => "Transferindo",
        JobStatus.Verifying => "Verificando",
        JobStatus.Completed => "Concluído",
        JobStatus.CompletedWithIssues => "Concluído com pendências",
        JobStatus.Paused => "Pausado",
        JobStatus.Interrupted => "Interrompido",
        JobStatus.Cancelled => "Cancelado",
        JobStatus.Failed => "Falhou",
        JobStatus.WaitingSpace => "Sem espaço no servidor",
        _ => s.ToString(),
    };

    public static StatusKind KindOf(JobStatus s) => s switch
    {
        JobStatus.Scanning or JobStatus.Transferring or JobStatus.Verifying => StatusKind.Active,
        JobStatus.Queued or JobStatus.WaitingConnection => StatusKind.Queued,
        JobStatus.Analyzed => StatusKind.Connected,
        JobStatus.Completed => StatusKind.Success,
        JobStatus.CompletedWithIssues => StatusKind.Warning,
        JobStatus.Paused or JobStatus.Interrupted => StatusKind.Paused,
        JobStatus.Failed or JobStatus.WaitingSpace or JobStatus.Cancelled => StatusKind.Error,
        _ => StatusKind.Neutral,
    };

    public static bool IsTerminal(JobStatus s) =>
        s is JobStatus.Completed or JobStatus.CompletedWithIssues or JobStatus.Cancelled or JobStatus.Failed;

    public static bool IsActive(JobStatus s) =>
        s is JobStatus.Scanning or JobStatus.Transferring or JobStatus.Verifying;

    public static string Of(FileStatus s) => s switch
    {
        FileStatus.Pending => "Pendente",
        FileStatus.Done => "Transferido",
        FileStatus.Failed => "Erro",
        FileStatus.Skipped => "Ignorado",
        FileStatus.Unchanged => "Inalterado",
        _ => s.ToString(),
    };

    public static string Of(BackupMode m) => m switch
    {
        BackupMode.Rapido => "Rápido",
        BackupMode.Completo => "Completo",
        BackupMode.Personalizado => "Personalizado",
        BackupMode.Incremental => "Incremental",
        _ => m.ToString(),
    };

    public static string Of(FileErrorKind k) => k switch
    {
        FileErrorKind.NotFound => "Não encontrado",
        FileErrorKind.Locked => "Bloqueado (em uso)",
        FileErrorKind.AccessDenied => "Acesso negado",
        FileErrorKind.CloudOnly => "Somente na nuvem",
        FileErrorKind.IoError => "Erro de leitura",
        FileErrorKind.Aborted => "Interrompido",
        FileErrorKind.HashMismatch => "Corrompido (hash divergente)",
        FileErrorKind.DestinationError => "Erro no destino",
        FileErrorKind.TooLargeForDestination => "Grande demais para o destino (FAT32)",
        _ => k.ToString(),
    };

    public static bool IsRetryable(FileErrorKind k) =>
        k is FileErrorKind.Locked or FileErrorKind.IoError or FileErrorKind.HashMismatch or FileErrorKind.DestinationError;
}

/// <summary>Configurações do servidor (salvas no SQLite).</summary>
public sealed class ServerSettings
{
    public string DestinationRoot { get; set; } = "";
    public int MaxConcurrent { get; set; } = 5;
    public double GlobalLimitMBps { get; set; }
    public double DefaultMachineLimitMBps { get; set; }
    /// <summary>Tokens: {responsavel} {computador} {usuario} {patrimonio} {serie} {setor} {data}</summary>
    public string FolderPattern { get; set; } = "{responsavel} - {computador}";
    public BackupMode DefaultMode { get; set; } = BackupMode.Completo;
    public List<string> Extensions { get; set; } = Defaults.AllExtensions();
    public List<string> ExtraExtensions { get; set; } = new();
    public List<string> ExcludedDirNames { get; set; } = Defaults.ExcludedDirNames();
    public List<string> ExcludedFilePatterns { get; set; } = Defaults.ExcludedFilePatterns();
    public bool Browsers { get; set; } = true;
    public bool BrowserHistory { get; set; }
    public bool IncludePublic { get; set; } = true;
    public bool UseShadowCopy { get; set; } = true;
    public bool VerifyReread { get; set; }
    public int MaxAttempts { get; set; } = 3;
    public bool AutoResume { get; set; } = true;
    public int TcpPort { get; set; } = Shared.Protocol.ProtocolInfo.DefaultTcpPort;
    public int DiscoveryPort { get; set; } = Shared.Protocol.ProtocolInfo.DefaultDiscoveryPort;
    public double MinFreeSpaceGB { get; set; } = 2;
    public string ServerName { get; set; } = Environment.MachineName;
}

/// <summary>Dados editáveis pelo técnico (permanecem salvos após a desconexão).</summary>
public sealed class MachineIdentity
{
    public string Responsible { get; set; } = "";
    public string Patrimony { get; set; } = "";
    public string Sector { get; set; } = "";
    public string Notes { get; set; } = "";
    public string CustomFolder { get; set; } = "";
    /// <summary>Maior = mais prioritário (−1 baixa, 0 normal, 1 alta).</summary>
    public int Priority { get; set; }
    public double SpeedLimitMBps { get; set; }
}

/// <summary>Opções escolhidas ao iniciar um backup.</summary>
public sealed class BackupOptions
{
    public BackupMode Mode { get; set; } = BackupMode.Completo;
    /// <summary>Usa a configuração individual (Selecionar pastas) de cada computador, quando existir.</summary>
    public bool UseIndividualConfig { get; set; } = true;
    public bool Browsers { get; set; } = true;
    public bool BrowserHistory { get; set; }
    public bool IncludePublic { get; set; } = true;
    public bool WholeProfile { get; set; } = true;
    public bool ComplementaryScan { get; set; } = true;
    public List<KnownFolder> KnownFolders { get; set; } = Enum.GetValues<KnownFolder>().ToList();
    public List<string> ExtraExtensions { get; set; } = new();
    public List<string> Users { get; set; } = new();
    public List<string> ScanDrives { get; set; } = new();
}

public sealed class RestoreRequest
{
    public string SourceFolder { get; set; } = "";
    public long? SourceJobId { get; set; }
    /// <summary>Prefixos lógicos selecionados (ex.: "Maria/Documentos"). Vazio = tudo.</summary>
    public List<string> SelectedPaths { get; set; } = new();
    /// <summary>Caminhos relativos (com '/') excluídos da restauração, dentro dos selecionados.</summary>
    public List<string> ExcludedPaths { get; set; } = new();
    public RestoreOptions Options { get; set; } = new();
}

public sealed record MachineRow(
    string MachineId,
    string ComputerName,
    string Responsible,
    string User,
    string Ip,
    string Patrimony,
    string Sector,
    long TotalBytes,
    double Percent,
    double Speed,
    TimeSpan? Eta,
    string StatusText,
    StatusKind Kind,
    int Priority,
    bool Connected,
    string Operation,
    long? JobId);

public sealed record DashboardStats(
    int Connected,
    int Running,
    int Queued,
    int Completed,
    int WithIssues,
    long FilesTransferred,
    long BytesTransferred,
    double Speed,
    long FreeSpace,
    long TotalSpace,
    string DestinationRoot);

public sealed record LogEntry(DateTime Time, int Level, string Message);

public sealed record FileProblem(string Path, string Status, string Error, long Size);

public sealed class JobDetails
{
    public long JobId { get; init; }
    public JobType Type { get; init; }
    public string ModeText { get; init; } = "";
    public string StatusText { get; init; } = "";
    public string DestFolder { get; init; } = "";
    public string CurrentFile { get; init; } = "";
    public long TotalFiles { get; init; }
    public long TotalBytes { get; init; }
    public long DoneFiles { get; init; }
    public long DoneBytes { get; init; }
    public long FailedFiles { get; init; }
    public long SkippedFiles { get; init; }
    public long UnchangedFiles { get; init; }
    public long RemainingFiles { get; init; }
    public long ProcessedBytes { get; init; }
    public double Speed { get; init; }
    public TimeSpan Elapsed { get; init; }
    public TimeSpan? Eta { get; init; }
    public List<string> SelectedFolders { get; init; } = new();
    public List<FileProblem> Problems { get; init; } = new();
    public List<LogEntry> Log { get; init; } = new();
    public Dictionary<string, (long Count, long Bytes)> Categories { get; init; } = new();
    public long CloudOnly { get; init; }
    public string? ReportPath { get; init; }
}

public sealed class BackupEntry
{
    public long JobId { get; init; }
    public string MachineId { get; init; } = "";
    public string ComputerName { get; init; } = "";
    public string Responsible { get; init; } = "";
    public DateTime Created { get; init; }
    public string Folder { get; init; } = "";
    public string Mode { get; init; } = "";
    public string Status { get; init; } = "";
    public long Files { get; init; }
    public long Bytes { get; init; }
    public override string ToString() => $"{Responsible} - {ComputerName} — {Fmt.DateTime(Created)} ({Status})";
}
