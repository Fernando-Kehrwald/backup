using System.Collections.Concurrent;
using System.Text.Json;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Protocol;
using Microsoft.Data.Sqlite;

namespace BackupEscola.ServerCore;

public sealed class JobRow
{
    public long JobId { get; set; }
    public string MachineId { get; set; } = "";
    public JobType Type { get; set; }
    public BackupMode Mode { get; set; }
    public string? PlanJson { get; set; }
    public JobStatus Status { get; set; }
    public string? DestFolder { get; set; }
    public DateTime Created { get; set; }
    public DateTime? Started { get; set; }
    public DateTime? Finished { get; set; }
    public double ElapsedSeconds { get; set; }
    public bool ScanComplete { get; set; }
    public bool ScanOnly { get; set; }
    public long? BaseJobId { get; set; }
    public string? RestoreJson { get; set; }
    public string? SummaryJson { get; set; }
    public string? Error { get; set; }
}

public sealed record PendingFile(long Id, string Src, string Rel, long Size, long MTime, long CTime);

public sealed record FileRecord(long Id, string Src, string Rel, long Size, long MTime, FileStatus Status, int Attempts, string? Sha, string? Error, FileErrorKind? Kind, string? Target);

public readonly record struct FileUpdate(long JobId, long FileId, FileStatus Status, int AttemptsInc, string? Sha, string? Error, FileErrorKind? Kind, long? Size, long? MTime, string? Target);

public sealed record StatusCount(FileStatus Status, long Count, long Bytes);

/// <summary>
/// Persistência em SQLite (modo WAL). Uma única conexão protegida por trava; atualizações de estado
/// dos arquivos são agrupadas e gravadas em transação a cada 300 ms.
/// </summary>
public sealed class Database : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly object _lock = new();
    private readonly ConcurrentQueue<FileUpdate> _updates = new();
    private readonly Timer _flushTimer;
    private bool _disposed;

    static Database()
    {
        SQLitePCL.Batteries_V2.Init();
    }

    public string Path { get; }

    public Database(string path)
    {
        Path = path;
        string? dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _conn = new SqliteConnection($"Data Source={path};Pooling=False");
        _conn.Open();
        Exec("PRAGMA journal_mode=WAL;");
        Exec("PRAGMA synchronous=NORMAL;");
        Exec("PRAGMA foreign_keys=OFF;");
        Exec("PRAGMA busy_timeout=5000;");
        CreateSchema();
        _flushTimer = new Timer(_ => SafeFlush(), null, 300, 300);
    }

    private void CreateSchema()
    {
        Exec("""
            CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE IF NOT EXISTS machines(
                machine_id TEXT PRIMARY KEY, computer_name TEXT, identity_json TEXT, custom_plan TEXT,
                info_json TEXT, first_seen TEXT, last_seen TEXT);
            CREATE TABLE IF NOT EXISTS jobs(
                job_id INTEGER PRIMARY KEY AUTOINCREMENT, machine_id TEXT, type INTEGER, mode INTEGER, plan_json TEXT,
                status INTEGER, dest_folder TEXT, created TEXT, started TEXT, finished TEXT, elapsed_seconds REAL DEFAULT 0,
                scan_complete INTEGER DEFAULT 0, scan_only INTEGER DEFAULT 0, base_job_id INTEGER, restore_json TEXT,
                summary_json TEXT, error TEXT);
            CREATE INDEX IF NOT EXISTS ix_jobs_machine ON jobs(machine_id);
            CREATE TABLE IF NOT EXISTS files(
                job_id INTEGER NOT NULL, file_id INTEGER NOT NULL, src TEXT, rel TEXT, size INTEGER, mtime INTEGER, ctime INTEGER,
                status INTEGER DEFAULT 0, attempts INTEGER DEFAULT 0, sha TEXT, error TEXT, error_kind INTEGER, target TEXT,
                PRIMARY KEY(job_id, file_id)) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS ix_files_rel ON files(job_id, rel);
            CREATE TABLE IF NOT EXISTS issues(job_id INTEGER, path TEXT, kind INTEGER, message TEXT, size INTEGER);
            CREATE INDEX IF NOT EXISTS ix_issues_job ON issues(job_id);
            CREATE TABLE IF NOT EXISTS generated(job_id INTEGER, rel TEXT, content TEXT);
            CREATE TABLE IF NOT EXISTS job_log(job_id INTEGER, ts TEXT, level INTEGER, message TEXT);
            CREATE INDEX IF NOT EXISTS ix_log_job ON job_log(job_id);
            """);
    }

    private void Exec(string sql)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    private static string D(DateTime dt) => dt.ToUniversalTime().ToString("o");
    private static DateTime? PD(object? o) => o is string s && DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d : null;

    // ---------------- configurações ----------------

    public ServerSettings LoadSettings()
    {
        string? json = GetSetting("settings");
        if (json == null) return new ServerSettings();
        try
        {
            return JsonSerializer.Deserialize<ServerSettings>(json, Json.Options) ?? new ServerSettings();
        }
        catch
        {
            return new ServerSettings();
        }
    }

    public void SaveSettings(ServerSettings s) => SetSetting("settings", JsonSerializer.Serialize(s, Json.Options));

    public string? GetSetting(string key)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key=$k";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetSetting(string key, string value)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.ExecuteNonQuery();
        }
    }

    // ---------------- máquinas ----------------

    public sealed record MachineRecord(string MachineId, string ComputerName, MachineIdentity Identity, BackupPlan? CustomPlan, MachineInfo? Info, DateTime? LastSeen);

    public List<MachineRecord> LoadMachines()
    {
        var list = new List<MachineRecord>();
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT machine_id, computer_name, identity_json, custom_plan, info_json, last_seen FROM machines";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new MachineRecord(
                    r.GetString(0),
                    r.IsDBNull(1) ? "" : r.GetString(1),
                    Deser<MachineIdentity>(r.IsDBNull(2) ? null : r.GetString(2)) ?? new MachineIdentity(),
                    Deser<BackupPlan>(r.IsDBNull(3) ? null : r.GetString(3)),
                    Deser<MachineInfo>(r.IsDBNull(4) ? null : r.GetString(4)),
                    PD(r.IsDBNull(5) ? null : r.GetString(5))));
            }
        }
        return list;
    }

    public void UpsertMachine(string machineId, string computerName, MachineIdentity identity, BackupPlan? customPlan, MachineInfo? info)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO machines(machine_id, computer_name, identity_json, custom_plan, info_json, first_seen, last_seen)
                VALUES($id,$cn,$ij,$cp,$info,$now,$now)
                ON CONFLICT(machine_id) DO UPDATE SET computer_name=excluded.computer_name, identity_json=excluded.identity_json,
                    custom_plan=excluded.custom_plan, info_json=COALESCE(excluded.info_json, machines.info_json), last_seen=excluded.last_seen
                """;
            cmd.Parameters.AddWithValue("$id", machineId);
            cmd.Parameters.AddWithValue("$cn", computerName);
            cmd.Parameters.AddWithValue("$ij", JsonSerializer.Serialize(identity, Json.Options));
            cmd.Parameters.AddWithValue("$cp", customPlan == null ? DBNull.Value : JsonSerializer.Serialize(customPlan, Json.Options));
            cmd.Parameters.AddWithValue("$info", info == null ? DBNull.Value : JsonSerializer.Serialize(info, Json.Options));
            cmd.Parameters.AddWithValue("$now", D(DateTime.UtcNow));
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteMachine(string machineId)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM machines WHERE machine_id=$id";
            cmd.Parameters.AddWithValue("$id", machineId);
            cmd.ExecuteNonQuery();
        }
    }

    private static T? Deser<T>(string? json) where T : class
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, Json.Options); } catch { return null; }
    }

    // ---------------- trabalhos ----------------

    public long InsertJob(JobRow j)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO jobs(machine_id, type, mode, plan_json, status, dest_folder, created, scan_complete, scan_only, base_job_id, restore_json, summary_json)
                VALUES($m,$t,$mode,$plan,$st,$dest,$cr,$sc,$so,$base,$rj,$sj);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$m", j.MachineId);
            cmd.Parameters.AddWithValue("$t", (int)j.Type);
            cmd.Parameters.AddWithValue("$mode", (int)j.Mode);
            cmd.Parameters.AddWithValue("$plan", (object?)j.PlanJson ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$st", (int)j.Status);
            cmd.Parameters.AddWithValue("$dest", (object?)j.DestFolder ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cr", D(j.Created));
            cmd.Parameters.AddWithValue("$sc", j.ScanComplete ? 1 : 0);
            cmd.Parameters.AddWithValue("$so", j.ScanOnly ? 1 : 0);
            cmd.Parameters.AddWithValue("$base", (object?)j.BaseJobId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$rj", (object?)j.RestoreJson ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sj", (object?)j.SummaryJson ?? DBNull.Value);
            j.JobId = (long)cmd.ExecuteScalar()!;
            return j.JobId;
        }
    }

    public void UpdateJob(JobRow j)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                UPDATE jobs SET mode=$mode, plan_json=$plan, status=$st, dest_folder=$dest, started=$sa, finished=$fi, elapsed_seconds=$el,
                    scan_complete=$sc, scan_only=$so, base_job_id=$base, restore_json=$rj, summary_json=$sj, error=$err
                WHERE job_id=$id
                """;
            cmd.Parameters.AddWithValue("$id", j.JobId);
            cmd.Parameters.AddWithValue("$mode", (int)j.Mode);
            cmd.Parameters.AddWithValue("$plan", (object?)j.PlanJson ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$st", (int)j.Status);
            cmd.Parameters.AddWithValue("$dest", (object?)j.DestFolder ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sa", j.Started.HasValue ? D(j.Started.Value) : DBNull.Value);
            cmd.Parameters.AddWithValue("$fi", j.Finished.HasValue ? D(j.Finished.Value) : DBNull.Value);
            cmd.Parameters.AddWithValue("$el", j.ElapsedSeconds);
            cmd.Parameters.AddWithValue("$sc", j.ScanComplete ? 1 : 0);
            cmd.Parameters.AddWithValue("$so", j.ScanOnly ? 1 : 0);
            cmd.Parameters.AddWithValue("$base", (object?)j.BaseJobId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$rj", (object?)j.RestoreJson ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sj", (object?)j.SummaryJson ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$err", (object?)j.Error ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    private const string JobColumns = "job_id, machine_id, type, mode, plan_json, status, dest_folder, created, started, finished, elapsed_seconds, scan_complete, scan_only, base_job_id, restore_json, summary_json, error";

    private static JobRow ReadJob(SqliteDataReader r) => new()
    {
        JobId = r.GetInt64(0),
        MachineId = r.GetString(1),
        Type = (JobType)r.GetInt32(2),
        Mode = (BackupMode)r.GetInt32(3),
        PlanJson = r.IsDBNull(4) ? null : r.GetString(4),
        Status = (JobStatus)r.GetInt32(5),
        DestFolder = r.IsDBNull(6) ? null : r.GetString(6),
        Created = PD(r.GetString(7)) ?? DateTime.UtcNow,
        Started = r.IsDBNull(8) ? null : PD(r.GetString(8)),
        Finished = r.IsDBNull(9) ? null : PD(r.GetString(9)),
        ElapsedSeconds = r.IsDBNull(10) ? 0 : r.GetDouble(10),
        ScanComplete = !r.IsDBNull(11) && r.GetInt32(11) != 0,
        ScanOnly = !r.IsDBNull(12) && r.GetInt32(12) != 0,
        BaseJobId = r.IsDBNull(13) ? null : r.GetInt64(13),
        RestoreJson = r.IsDBNull(14) ? null : r.GetString(14),
        SummaryJson = r.IsDBNull(15) ? null : r.GetString(15),
        Error = r.IsDBNull(16) ? null : r.GetString(16),
    };

    public JobRow? GetJob(long jobId)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"SELECT {JobColumns} FROM jobs WHERE job_id=$id";
            cmd.Parameters.AddWithValue("$id", jobId);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadJob(r) : null;
        }
    }

    /// <summary>Último trabalho de cada máquina.</summary>
    public List<JobRow> GetLatestJobs()
    {
        var list = new List<JobRow>();
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"SELECT {JobColumns} FROM jobs WHERE job_id IN (SELECT MAX(job_id) FROM jobs GROUP BY machine_id)";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(ReadJob(r));
        }
        return list;
    }

    public List<JobRow> GetJobs(JobType? type = null, string? machineId = null)
    {
        var list = new List<JobRow>();
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            var where = new List<string>();
            if (type.HasValue)
            {
                where.Add("type=$t");
                cmd.Parameters.AddWithValue("$t", (int)type.Value);
            }
            if (machineId != null)
            {
                where.Add("machine_id=$m");
                cmd.Parameters.AddWithValue("$m", machineId);
            }
            cmd.CommandText = $"SELECT {JobColumns} FROM jobs" + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") + " ORDER BY job_id DESC";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(ReadJob(r));
        }
        return list;
    }

    // ---------------- arquivos ----------------

    public void InsertFiles(long jobId, IEnumerable<ScanEntry> entries)
    {
        lock (_lock)
        {
            using var tx = _conn.BeginTransaction();
            using var cmd = _conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR IGNORE INTO files(job_id, file_id, src, rel, size, mtime, ctime) VALUES($j,$f,$s,$r,$sz,$m,$c)";
            var pj = cmd.Parameters.Add("$j", SqliteType.Integer);
            var pf = cmd.Parameters.Add("$f", SqliteType.Integer);
            var ps = cmd.Parameters.Add("$s", SqliteType.Text);
            var pr = cmd.Parameters.Add("$r", SqliteType.Text);
            var psz = cmd.Parameters.Add("$sz", SqliteType.Integer);
            var pm = cmd.Parameters.Add("$m", SqliteType.Integer);
            var pc = cmd.Parameters.Add("$c", SqliteType.Integer);
            cmd.Prepare();
            pj.Value = jobId;
            foreach (var e in entries)
            {
                pf.Value = e.Id;
                ps.Value = e.Path;
                pr.Value = e.Rel;
                psz.Value = e.Size;
                pm.Value = e.MTime;
                pc.Value = e.CTime;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void DeleteJobFiles(long jobId)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM files WHERE job_id=$j; DELETE FROM issues WHERE job_id=$j; DELETE FROM generated WHERE job_id=$j;";
            cmd.Parameters.AddWithValue("$j", jobId);
            cmd.ExecuteNonQuery();
        }
    }

    public void EnqueueUpdate(FileUpdate u) => _updates.Enqueue(u);

    private void SafeFlush()
    {
        try
        {
            FlushUpdates();
        }
        catch
        {
            // tentará novamente no próximo ciclo
        }
    }

    /// <summary>Grava imediatamente as atualizações pendentes.</summary>
    public void FlushUpdates()
    {
        if (_updates.IsEmpty || _disposed) return;
        lock (_lock)
        {
            if (_updates.IsEmpty) return;
            using var tx = _conn.BeginTransaction();
            using var cmd = _conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE files SET status=$st, attempts=attempts+$a, sha=COALESCE($sha, sha), error=$err, error_kind=$k,
                    size=COALESCE($sz, size), mtime=COALESCE($m, mtime), target=COALESCE($t, target)
                WHERE job_id=$j AND file_id=$f
                """;
            var pst = cmd.Parameters.Add("$st", SqliteType.Integer);
            var pa = cmd.Parameters.Add("$a", SqliteType.Integer);
            var psha = cmd.Parameters.Add("$sha", SqliteType.Text);
            var perr = cmd.Parameters.Add("$err", SqliteType.Text);
            var pk = cmd.Parameters.Add("$k", SqliteType.Integer);
            var psz = cmd.Parameters.Add("$sz", SqliteType.Integer);
            var pm = cmd.Parameters.Add("$m", SqliteType.Integer);
            var pt = cmd.Parameters.Add("$t", SqliteType.Text);
            var pj = cmd.Parameters.Add("$j", SqliteType.Integer);
            var pf = cmd.Parameters.Add("$f", SqliteType.Integer);
            cmd.Prepare();
            int n = 0;
            while (n < 20000 && _updates.TryDequeue(out var u))
            {
                pst.Value = (int)u.Status;
                pa.Value = u.AttemptsInc;
                psha.Value = (object?)u.Sha ?? DBNull.Value;
                perr.Value = (object?)u.Error ?? DBNull.Value;
                pk.Value = u.Kind.HasValue ? (int)u.Kind.Value : DBNull.Value;
                psz.Value = u.Size.HasValue ? u.Size.Value : DBNull.Value;
                pm.Value = u.MTime.HasValue ? u.MTime.Value : DBNull.Value;
                pt.Value = (object?)u.Target ?? DBNull.Value;
                pj.Value = u.JobId;
                pf.Value = u.FileId;
                cmd.ExecuteNonQuery();
                n++;
            }
            tx.Commit();
        }
        if (!_updates.IsEmpty) FlushUpdates();
    }

    public List<PendingFile> GetPendingFiles(long jobId, long afterId, int limit)
    {
        FlushUpdates();
        var list = new List<PendingFile>(limit);
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT file_id, src, rel, size, mtime, ctime FROM files WHERE job_id=$j AND file_id>$a AND status=0 ORDER BY file_id LIMIT $n";
            cmd.Parameters.AddWithValue("$j", jobId);
            cmd.Parameters.AddWithValue("$a", afterId);
            cmd.Parameters.AddWithValue("$n", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new PendingFile(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.IsDBNull(4) ? 0 : r.GetInt64(4), r.IsDBNull(5) ? 0 : r.GetInt64(5)));
        }
        return list;
    }

    public List<StatusCount> GetStatusCounts(long jobId)
    {
        FlushUpdates();
        var list = new List<StatusCount>();
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT status, COUNT(*), IFNULL(SUM(size),0) FROM files WHERE job_id=$j GROUP BY status";
            cmd.Parameters.AddWithValue("$j", jobId);
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new StatusCount((FileStatus)r.GetInt32(0), r.GetInt64(1), r.GetInt64(2)));
        }
        return list;
    }

    /// <summary>Volta para "pendente" os arquivos com erro. Se retryableOnly, só os tipos de erro que podem ter sucesso numa nova tentativa.</summary>
    public int ResetFailed(long jobId, bool retryableOnly, int maxAttempts, bool resetAttempts)
    {
        FlushUpdates();
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            string kinds = string.Join(",", Enum.GetValues<FileErrorKind>().Where(StatusText.IsRetryable).Select(k => (int)k));
            cmd.CommandText = "UPDATE files SET status=0, error=NULL, error_kind=NULL" + (resetAttempts ? ", attempts=0" : "") +
                              " WHERE job_id=$j AND status=2" + (retryableOnly ? $" AND (error_kind IS NULL OR error_kind IN ({kinds})) AND attempts<$max" : "");
            cmd.Parameters.AddWithValue("$j", jobId);
            cmd.Parameters.AddWithValue("$max", maxAttempts);
            return cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Incremental: marca como inalterados os arquivos iguais (caminho, tamanho e data) aos do backup anterior.</summary>
    public int MarkUnchanged(long jobId, long baseJobId)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                UPDATE files SET status=4 WHERE job_id=$j AND status=0 AND EXISTS (
                    SELECT 1 FROM files p WHERE p.job_id=$b AND p.rel=files.rel AND p.size=files.size AND p.mtime=files.mtime AND p.status IN (1,4))
                """;
            cmd.Parameters.AddWithValue("$j", jobId);
            cmd.Parameters.AddWithValue("$b", baseJobId);
            return cmd.ExecuteNonQuery();
        }
    }

    public IEnumerable<FileRecord> IterateFiles(long jobId, FileStatus? status = null, int limit = int.MaxValue)
    {
        FlushUpdates();
        long after = -1;
        int returned = 0;
        while (returned < limit)
        {
            var page = new List<FileRecord>();
            lock (_lock)
            {
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = "SELECT file_id, src, rel, size, mtime, status, attempts, sha, error, error_kind, target FROM files WHERE job_id=$j AND file_id>$a" +
                                  (status.HasValue ? " AND status=$s" : "") + " ORDER BY file_id LIMIT 2000";
                cmd.Parameters.AddWithValue("$j", jobId);
                cmd.Parameters.AddWithValue("$a", after);
                if (status.HasValue) cmd.Parameters.AddWithValue("$s", (int)status.Value);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    page.Add(new FileRecord(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.IsDBNull(4) ? 0 : r.GetInt64(4),
                        (FileStatus)r.GetInt32(5), r.GetInt32(6), r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8),
                        r.IsDBNull(9) ? null : (FileErrorKind)r.GetInt32(9), r.IsDBNull(10) ? null : r.GetString(10)));
                }
            }
            if (page.Count == 0) yield break;
            foreach (var f in page)
            {
                if (returned++ >= limit) yield break;
                yield return f;
            }
            after = page[^1].Id;
        }
    }

    public void SetFileStatusNow(long jobId, long fileId, FileStatus status, string? error, FileErrorKind? kind)
    {
        FlushUpdates();
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE files SET status=$s, error=$e, error_kind=$k WHERE job_id=$j AND file_id=$f";
            cmd.Parameters.AddWithValue("$s", (int)status);
            cmd.Parameters.AddWithValue("$e", (object?)error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$k", kind.HasValue ? (int)kind.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("$j", jobId);
            cmd.Parameters.AddWithValue("$f", fileId);
            cmd.ExecuteNonQuery();
        }
    }

    // ---------------- ocorrências, arquivos gerados e histórico ----------------

    public void InsertIssues(long jobId, IEnumerable<ScanIssue> issues)
    {
        lock (_lock)
        {
            using var tx = _conn.BeginTransaction();
            using var cmd = _conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO issues(job_id, path, kind, message, size) VALUES($j,$p,$k,$m,$s)";
            var pj = cmd.Parameters.Add("$j", SqliteType.Integer);
            var pp = cmd.Parameters.Add("$p", SqliteType.Text);
            var pk = cmd.Parameters.Add("$k", SqliteType.Integer);
            var pm = cmd.Parameters.Add("$m", SqliteType.Text);
            var ps = cmd.Parameters.Add("$s", SqliteType.Integer);
            pj.Value = jobId;
            foreach (var i in issues)
            {
                pp.Value = i.Path;
                pk.Value = (int)i.Kind;
                pm.Value = i.Message;
                ps.Value = i.Size;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public List<ScanIssue> GetIssues(long jobId, int limit = int.MaxValue)
    {
        var list = new List<ScanIssue>();
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT path, kind, message, size FROM issues WHERE job_id=$j LIMIT $n";
            cmd.Parameters.AddWithValue("$j", jobId);
            cmd.Parameters.AddWithValue("$n", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new ScanIssue { Path = r.GetString(0), Kind = (IssueKind)r.GetInt32(1), Message = r.GetString(2), Size = r.GetInt64(3) });
        }
        return list;
    }

    public void InsertGenerated(long jobId, IEnumerable<GeneratedFile> files)
    {
        lock (_lock)
        {
            using var tx = _conn.BeginTransaction();
            using var cmd = _conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO generated(job_id, rel, content) VALUES($j,$r,$c)";
            var pj = cmd.Parameters.Add("$j", SqliteType.Integer);
            var pr = cmd.Parameters.Add("$r", SqliteType.Text);
            var pc = cmd.Parameters.Add("$c", SqliteType.Text);
            pj.Value = jobId;
            foreach (var g in files)
            {
                pr.Value = g.Rel;
                pc.Value = g.Content;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public List<GeneratedFile> GetGenerated(long jobId)
    {
        var list = new List<GeneratedFile>();
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT rel, content FROM generated WHERE job_id=$j";
            cmd.Parameters.AddWithValue("$j", jobId);
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new GeneratedFile { Rel = r.GetString(0), Content = r.GetString(1) });
        }
        return list;
    }

    public void AddLog(long jobId, int level, string message)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "INSERT INTO job_log(job_id, ts, level, message) VALUES($j,$t,$l,$m)";
            cmd.Parameters.AddWithValue("$j", jobId);
            cmd.Parameters.AddWithValue("$t", D(DateTime.UtcNow));
            cmd.Parameters.AddWithValue("$l", level);
            cmd.Parameters.AddWithValue("$m", message);
            cmd.ExecuteNonQuery();
        }
    }

    public List<LogEntry> GetLog(long jobId, int limit = 500)
    {
        var list = new List<LogEntry>();
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT ts, level, message FROM (SELECT rowid, ts, level, message FROM job_log WHERE job_id=$j ORDER BY rowid DESC LIMIT $n) ORDER BY rowid";
            cmd.Parameters.AddWithValue("$j", jobId);
            cmd.Parameters.AddWithValue("$n", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new LogEntry(PD(r.GetString(0)) ?? DateTime.UtcNow, r.GetInt32(1), r.GetString(2)));
        }
        return list;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _flushTimer.Dispose();
        try { FlushUpdates(); } catch { }
        _disposed = true;
        lock (_lock)
        {
            _conn.Dispose();
        }
    }
}
