using System.Text.Json;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Protocol;
using BackupEscola.Shared.Util;

namespace BackupEscola.ServerCore;

public sealed class JobSummary
{
    public Dictionary<string, long[]> Categories { get; set; } = new();
    public Dictionary<string, string> UserFolders { get; set; } = new();
    public ScanStats Stats { get; set; } = new();
    public List<string> Notes { get; set; } = new();
    public long ShadowCopyFiles { get; set; }
}

/// <summary>Base comum de backup e restauração: estado, contadores, histórico e cálculo de progresso.</summary>
public abstract class JobBase
{
    protected readonly object Sync = new();
    private readonly LinkedList<LogEntry> _log = new();
    private DateTime? _runStart;

    protected JobBase(JobManager mgr, MachineState machine, JobRow row)
    {
        Mgr = mgr;
        Machine = machine;
        Row = row;
        try
        {
            Summary = row.SummaryJson != null ? JsonSerializer.Deserialize<JobSummary>(row.SummaryJson, Json.Options) ?? new() : new();
        }
        catch
        {
            Summary = new JobSummary();
        }
        foreach (var e in mgr.Db.GetLog(row.JobId, 300)) _log.AddLast(e);
    }

    protected JobManager Mgr { get; }
    protected Database Db => Mgr.Db;
    public MachineState Machine { get; }
    public JobRow Row { get; }
    public JobSummary Summary { get; protected set; }
    public SpeedMeter Speed { get; } = new();

    public long Id => Row.JobId;
    public JobType Type => Row.Type;
    public JobStatus Status => Row.Status;

    public long TotalFiles;
    public long TotalBytes;
    public long DoneFiles;
    public long DoneBytes;
    public long FailedFiles;
    public long FailedBytes;
    public long SkippedFiles;
    public long SkippedBytes;
    public long UnchangedFiles;
    public long UnchangedBytes;
    public long CurrentFileBytes;
    public long TransferredBytes;
    public string CurrentFile { get; protected set; } = "";

    public TimeSpan Elapsed
    {
        get
        {
            var t = TimeSpan.FromSeconds(Row.ElapsedSeconds);
            var rs = _runStart;
            if (rs.HasValue) t += DateTime.UtcNow - rs.Value;
            return t;
        }
    }

    public long ProcessedBytes => DoneBytes + SkippedBytes + UnchangedBytes + FailedBytes + Math.Max(0, Interlocked.Read(ref CurrentFileBytes));
    public long ProcessedFiles => DoneFiles + SkippedFiles + UnchangedFiles + FailedFiles;

    public double Percent
    {
        get
        {
            if (Status is JobStatus.Completed or JobStatus.CompletedWithIssues) return 100;
            if (Status is JobStatus.Scanning or JobStatus.WaitingConnection) return -1;
            if (TotalBytes > 0) return Math.Min(100, ProcessedBytes * 100.0 / TotalBytes);
            if (TotalFiles > 0) return Math.Min(100, ProcessedFiles * 100.0 / TotalFiles);
            return Row.ScanComplete ? 100 : -1;
        }
    }

    public TimeSpan? Eta
    {
        get
        {
            if (Status != JobStatus.Transferring) return null;
            double sp = Speed.Current;
            if (sp < 1024) return null;
            long remaining = Math.Max(0, TotalBytes - ProcessedBytes);
            return TimeSpan.FromSeconds(Math.Min(remaining / sp, TimeSpan.FromDays(30).TotalSeconds));
        }
    }

    public IReadOnlyList<LogEntry> GetLog()
    {
        lock (_log) return _log.ToList();
    }

    public void Log(string message, int level = 0)
    {
        var e = new LogEntry(DateTime.UtcNow, level, message);
        lock (_log)
        {
            _log.AddLast(e);
            while (_log.Count > 300) _log.RemoveFirst();
        }
        try { Db.AddLog(Id, level, message); } catch { }
        Mgr.LogInfo($"{Machine.ComputerName}: {message}");
    }

    protected void SetStatus(JobStatus s)
    {
        var old = Row.Status;
        bool wasActive = StatusText.IsActive(old);
        bool isActive = StatusText.IsActive(s);
        if (wasActive && !isActive && _runStart.HasValue)
        {
            Row.ElapsedSeconds += (DateTime.UtcNow - _runStart.Value).TotalSeconds;
            _runStart = null;
        }
        if (isActive && !_runStart.HasValue) _runStart = DateTime.UtcNow;
        Row.Status = s;
        if (StatusText.IsTerminal(s)) Row.Finished ??= DateTime.UtcNow;
        SaveRow();
        Mgr.NotifyChanged();
    }

    protected void SaveRow()
    {
        try
        {
            Row.SummaryJson = JsonSerializer.Serialize(Summary, Json.Options);
            Db.UpdateJob(Row);
        }
        catch (Exception ex)
        {
            Mgr.LogInfo("Falha ao salvar o trabalho: " + ex.Message);
        }
    }

    public void RecountFromDb()
    {
        var counts = Db.GetStatusCounts(Id);
        long tf = 0, tb = 0;
        DoneFiles = DoneBytes = FailedFiles = FailedBytes = SkippedFiles = SkippedBytes = UnchangedFiles = UnchangedBytes = 0;
        foreach (var c in counts)
        {
            tf += c.Count;
            tb += c.Bytes;
            switch (c.Status)
            {
                case FileStatus.Done: DoneFiles = c.Count; DoneBytes = c.Bytes; break;
                case FileStatus.Failed: FailedFiles = c.Count; FailedBytes = c.Bytes; break;
                case FileStatus.Skipped: SkippedFiles = c.Count; SkippedBytes = c.Bytes; break;
                case FileStatus.Unchanged: UnchangedFiles = c.Count; UnchangedBytes = c.Bytes; break;
            }
        }
        TotalFiles = tf;
        TotalBytes = tb;
    }

    protected void CountDone(long size)
    {
        Interlocked.Increment(ref DoneFiles);
        Interlocked.Add(ref DoneBytes, size);
    }

    protected void CountFailed(long size)
    {
        Interlocked.Increment(ref FailedFiles);
        Interlocked.Add(ref FailedBytes, size);
    }

    protected void CountSkipped(long size)
    {
        Interlocked.Increment(ref SkippedFiles);
        Interlocked.Add(ref SkippedBytes, size);
    }

    protected static bool IsDiskFull(Exception ex) => ex is IOException && (ex.HResult & 0xFFFF) is 0x70 or 0x27;

    protected static void DeletePartials(string? folder)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, "*" + FileReceiver.PartialExtension, SearchOption.AllDirectories))
            {
                try { File.Delete(f); } catch { }
            }
        }
        catch
        {
        }
    }

    public string? ReportPath { get; protected set; }

    public abstract Task HandleMessageAsync(Message msg);
    public abstract Task HandleChunkAsync(Frame frame);
    /// <summary>Chamado pelo agendador quando o trabalho ganha uma vaga de transferência.</summary>
    public abstract void BeginTransfer();
    public abstract bool Pause();
    public abstract bool Resume();
    public abstract bool Cancel();
    public abstract bool RetryErrors();
    public abstract void OnDisconnected();
    public abstract void OnConnected();
    public abstract void OnServerRestart();
    public abstract ClientStatusMsg BuildClientStatus();

    public virtual void Tick()
    {
        Speed.Sample();
    }

    /// <summary>Pausa por falta de espaço no servidor.</summary>
    public virtual void PauseForSpace()
    {
        lock (Sync)
        {
            if (Status != JobStatus.Transferring) return;
            _ = Machine.Session?.SendAsync(new AbortJobMsg { JobId = Id, Reason = "Sem espaço no servidor" });
            SetStatus(JobStatus.WaitingSpace);
        }
        Log("Transferência pausada: espaço insuficiente no destino do servidor.", 2);
    }

    /// <summary>Mantém na fila, aguardando espaço livre no destino.</summary>
    public void PauseForSpaceQueued()
    {
        lock (Sync)
        {
            if (Status != JobStatus.Queued) return;
            SetStatus(JobStatus.WaitingSpace);
        }
        Log("Aguardando espaço livre no destino do servidor.", 1);
    }

    public string StatusLabel => StatusText.Of(Status);
}
