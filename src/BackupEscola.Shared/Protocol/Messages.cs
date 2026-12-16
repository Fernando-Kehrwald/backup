using System.Text.Json;
using System.Text.Json.Serialization;
using BackupEscola.Shared.Model;

namespace BackupEscola.Shared.Protocol;

public static class ProtocolInfo
{
    public const int Version = 1;
    public const int DefaultTcpPort = 45800;
    public const int DefaultDiscoveryPort = 45801;
    public const string DiscoveryRequest = "BACKUPESCOLA/DISCOVER/1";
    public const string DiscoveryResponsePrefix = "BACKUPESCOLA/SERVER/1";
    public const int ChunkSize = 1024 * 1024;
    public const int MaxFrameSize = 16 * 1024 * 1024;
    public const int ScanBatchSize = 2000;
    public static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DeadTimeout = TimeSpan.FromSeconds(45);
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            AllowOutOfOrderMetadataProperties = true,
            WriteIndented = false,
        };
        o.Converters.Add(new JsonStringEnumConverter());
        return o;
    }

    public static readonly JsonSerializerOptions Indented = new(Options) { WriteIndented = true };
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$t")]
[JsonDerivedType(typeof(HelloMsg), "Hello")]
[JsonDerivedType(typeof(WelcomeMsg), "Welcome")]
[JsonDerivedType(typeof(PingMsg), "Ping")]
[JsonDerivedType(typeof(PongMsg), "Pong")]
[JsonDerivedType(typeof(InfoUpdateMsg), "InfoUpdate")]
[JsonDerivedType(typeof(RefreshInfoMsg), "RefreshInfo")]
[JsonDerivedType(typeof(ListDirMsg), "ListDir")]
[JsonDerivedType(typeof(DirListingMsg), "DirListing")]
[JsonDerivedType(typeof(StartScanMsg), "StartScan")]
[JsonDerivedType(typeof(ScanProgressMsg), "ScanProgress")]
[JsonDerivedType(typeof(ScanBatchMsg), "ScanBatch")]
[JsonDerivedType(typeof(ScanDoneMsg), "ScanDone")]
[JsonDerivedType(typeof(ScanFailedMsg), "ScanFailed")]
[JsonDerivedType(typeof(SendFilesMsg), "SendFiles")]
[JsonDerivedType(typeof(FileBeginMsg), "FileBegin")]
[JsonDerivedType(typeof(FileEndMsg), "FileEnd")]
[JsonDerivedType(typeof(FileErrorMsg), "FileError")]
[JsonDerivedType(typeof(BatchDoneMsg), "BatchDone")]
[JsonDerivedType(typeof(BatchAbortedMsg), "BatchAborted")]
[JsonDerivedType(typeof(AbortJobMsg), "AbortJob")]
[JsonDerivedType(typeof(RestoreBeginMsg), "RestoreBegin")]
[JsonDerivedType(typeof(RestorePrepareMsg), "RestorePrepare")]
[JsonDerivedType(typeof(RestorePreparedMsg), "RestorePrepared")]
[JsonDerivedType(typeof(RestoreFileResultMsg), "RestoreFileResult")]
[JsonDerivedType(typeof(RestoreEndMsg), "RestoreEnd")]
[JsonDerivedType(typeof(RestoreCompletedMsg), "RestoreCompleted")]
[JsonDerivedType(typeof(ClientStatusMsg), "ClientStatus")]
public abstract class Message
{
}

public sealed class HelloMsg : Message
{
    public int ProtocolVersion { get; set; } = ProtocolInfo.Version;
    public MachineInfo Info { get; set; } = new();
}

public sealed class WelcomeMsg : Message
{
    public string ServerName { get; set; } = "";
    public string ServerVersion { get; set; } = "";
    public bool Accepted { get; set; } = true;
    public string? Reason { get; set; }
}

public sealed class PingMsg : Message { public long Ticks { get; set; } }
public sealed class PongMsg : Message { public long Ticks { get; set; } }

public sealed class RefreshInfoMsg : Message { }
public sealed class InfoUpdateMsg : Message { public MachineInfo Info { get; set; } = new(); }

public sealed class ListDirMsg : Message
{
    public long RequestId { get; set; }
    /// <summary>Caminho a listar. Vazio = raiz virtual (perfis de usuários e discos).</summary>
    public string Path { get; set; } = "";
}

public sealed class DirListingMsg : Message
{
    public long RequestId { get; set; }
    public string Path { get; set; } = "";
    public List<DirEntry> Entries { get; set; } = new();
    public string? Error { get; set; }
}

public sealed class StartScanMsg : Message
{
    public long JobId { get; set; }
    public BackupPlan Plan { get; set; } = new();
}

public sealed class ScanProgressMsg : Message
{
    public long JobId { get; set; }
    public long Files { get; set; }
    public long Bytes { get; set; }
    public string CurrentPath { get; set; } = "";
}

public sealed class ScanBatchMsg : Message
{
    public long JobId { get; set; }
    public List<ScanEntry> Entries { get; set; } = new();
}

public sealed class ScanDoneMsg : Message
{
    public long JobId { get; set; }
    public ScanStats Stats { get; set; } = new();
    public List<ScanIssue> Issues { get; set; } = new();
    public List<GeneratedFile> GeneratedFiles { get; set; } = new();
    /// <summary>Pasta de usuário no backup → caminho original do perfil.</summary>
    public Dictionary<string, string> UserFolders { get; set; } = new();
}

public sealed class ScanFailedMsg : Message
{
    public long JobId { get; set; }
    public string Error { get; set; } = "";
}

public sealed class SendFilesMsg : Message
{
    public long JobId { get; set; }
    public long BatchId { get; set; }
    public List<FileRequest> Items { get; set; } = new();
}

public sealed class FileBeginMsg : Message
{
    public long JobId { get; set; }
    public long FileId { get; set; }
    public long Size { get; set; }
    public long MTime { get; set; }
    public long CTime { get; set; }
    public long Offset { get; set; }
}

public sealed class FileEndMsg : Message
{
    public long JobId { get; set; }
    public long FileId { get; set; }
    public string Sha256 { get; set; } = "";
    public long TotalBytes { get; set; }
    /// <summary>Lido a partir de uma cópia de sombra (arquivo estava em uso).</summary>
    public bool FromShadowCopy { get; set; }
}

public sealed class FileErrorMsg : Message
{
    public long JobId { get; set; }
    public long FileId { get; set; }
    public FileErrorKind Kind { get; set; }
    public string Error { get; set; } = "";
}

public sealed class BatchDoneMsg : Message
{
    public long JobId { get; set; }
    public long BatchId { get; set; }
}

public sealed class BatchAbortedMsg : Message
{
    public long JobId { get; set; }
}

public sealed class AbortJobMsg : Message
{
    public long JobId { get; set; }
    public string Reason { get; set; } = "";
}

public sealed class RestoreBeginMsg : Message
{
    public long JobId { get; set; }
    public RestoreOptions Options { get; set; } = new();
}

public sealed class RestorePrepareMsg : Message
{
    public long JobId { get; set; }
    public long BatchId { get; set; }
    public List<RestoreItem> Items { get; set; } = new();
}

public sealed class RestorePreparedMsg : Message
{
    public long JobId { get; set; }
    public long BatchId { get; set; }
    public List<RestoreDecision> Decisions { get; set; } = new();
}

public sealed class RestoreFileResultMsg : Message
{
    public long JobId { get; set; }
    public long FileId { get; set; }
    public bool Ok { get; set; }
    public string? Sha256 { get; set; }
    public string? Error { get; set; }
    public string? Target { get; set; }
}

public sealed class RestoreEndMsg : Message
{
    public long JobId { get; set; }
}

public sealed class RestoreCompletedMsg : Message
{
    public long JobId { get; set; }
    public List<string> Notes { get; set; } = new();
}

public sealed class ClientStatusMsg : Message
{
    public string Operation { get; set; } = "";
    public string Detail { get; set; } = "";
    /// <summary>0–100, ou -1 para indeterminado.</summary>
    public double Percent { get; set; } = -1;
}
