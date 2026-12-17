using System.Collections.Concurrent;
using System.Text.Json;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Protocol;
using BackupEscola.Shared.Util;

namespace BackupEscola.ServerCore;

/// <summary>
/// Núcleo do servidor: conhece todos os notebooks, mantém os trabalhos, aplica a fila
/// (limite de transferências simultâneas e prioridades), monitora o espaço livre e atende os comandos do painel.
/// </summary>
public sealed class JobManager : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, MachineState> _machines = new();
    private readonly ConcurrentDictionary<long, JobBase> _jobs = new();
    private readonly Timer _timer;
    private readonly object _schedLock = new();
    private readonly ConcurrentQueue<string> _globalLog = new();
    private BackupServer? _server;
    private DateTime _lastSpaceCheck = DateTime.MinValue;
    private DateTime _lastStatusPush = DateTime.MinValue;
    private long _freeSpace = -1;
    private long _totalSpace = -1;
    private int _ticking;
    private int _generalReportPending;

    public JobManager(Database db)
    {
        Db = db;
        Settings = db.LoadSettings();
        ApplyLimits();

        foreach (var m in db.LoadMachines())
        {
            var ms = new MachineState(m.MachineId)
            {
                Identity = m.Identity,
                CustomPlan = m.CustomPlan,
                Info = m.Info ?? new MachineInfo { MachineId = m.MachineId, ComputerName = m.ComputerName },
                LastSeen = m.LastSeen ?? DateTime.MinValue,
            };
            ms.Ip = ms.Info.IpAddresses.FirstOrDefault() ?? "";
            ms.Limiter.BytesPerSecond = ToBps(ms.Identity.SpeedLimitMBps > 0 ? ms.Identity.SpeedLimitMBps : Settings.DefaultMachineLimitMBps);
            _machines[m.MachineId] = ms;
        }
        foreach (var row in db.GetLatestJobs())
        {
            if (!_machines.TryGetValue(row.MachineId, out var ms)) continue;
            var job = CreateJobObject(ms, row);
            ms.CurrentJob = job;
            _jobs[row.JobId] = job;
            job.OnServerRestart();
        }
        _timer = new Timer(_ => Tick(), null, 500, 500);
    }

    public Database Db { get; }
    public ServerSettings Settings { get; private set; }
    public RateLimiter GlobalLimiter { get; } = new();
    public SpeedMeter GlobalSpeed { get; } = new();
    public string? ServerStartError => _server?.StartError;
    public int ListeningPort => _server?.Port ?? 0;

    /// <summary>Disparado (em thread de fundo) quando algo relevante muda.</summary>
    public event Action? Changed;
    public event Action<string>? LogAdded;

    public void NotifyChanged() => Changed?.Invoke();

    public void LogInfo(string message)
    {
        string line = $"{DateTime.Now:HH:mm:ss}  {message}";
        _globalLog.Enqueue(line);
        while (_globalLog.Count > 1000) _globalLog.TryDequeue(out _);
        LogAdded?.Invoke(line);
    }

    public IReadOnlyList<string> GetGlobalLog() => _globalLog.ToList();

    public void StartListening()
    {
        _server = new BackupServer(this);
        _server.Start(Settings.TcpPort, Settings.DiscoveryPort);
    }

    private static long ToBps(double mbps) => mbps <= 0 ? 0 : (long)(mbps * 1024 * 1024);

    private void ApplyLimits()
    {
        GlobalLimiter.BytesPerSecond = ToBps(Settings.GlobalLimitMBps);
        foreach (var m in _machines.Values)
            m.Limiter.BytesPerSecond = ToBps(m.Identity.SpeedLimitMBps > 0 ? m.Identity.SpeedLimitMBps : Settings.DefaultMachineLimitMBps);
    }

    public void SaveSettings(ServerSettings s)
    {
        Settings = s;
        Db.SaveSettings(s);
        ApplyLimits();
        _lastSpaceCheck = DateTime.MinValue;
        NotifyChanged();
    }

    private JobBase CreateJobObject(MachineState ms, JobRow row) =>
        row.Type == JobType.Restore ? new RestoreJob(this, ms, row) : new BackupJob(this, ms, row);

    // =============================================================== sessões

    internal MachineState RegisterSession(ClientSession session, MachineInfo info)
    {
        var ms = _machines.GetOrAdd(info.MachineId, id => new MachineState(id));
        ClientSession? old;
        lock (ms)
        {
            old = ms.Session;
            ms.Session = session;
            ms.Info = info;
            ms.Ip = session.RemoteIp;
            ms.LastSeen = DateTime.UtcNow;
        }
        if (old != null && old != session)
        {
            old.Close();
        }
        if (ms.Limiter.BytesPerSecond == 0)
            ms.Limiter.BytesPerSecond = ToBps(ms.Identity.SpeedLimitMBps > 0 ? ms.Identity.SpeedLimitMBps : Settings.DefaultMachineLimitMBps);
        Db.UpsertMachine(ms.MachineId, info.ComputerName, ms.Identity, ms.CustomPlan, info);
        LogInfo($"{info.ComputerName} conectado ({session.RemoteIp}) — usuário {info.CurrentUser}.");
        NotifyChanged();
        return ms;
    }

    internal void AfterWelcome(ClientSession session)
    {
        var ms = session.Machine!;
        var job = ms.CurrentJob;
        if (job != null)
        {
            if (job.Status == JobStatus.Interrupted || job.Status == JobStatus.WaitingConnection)
                job.OnConnected();
            _ = session.SendAsync(job.BuildClientStatus());
        }
    }

    internal void SessionClosed(ClientSession session)
    {
        var ms = session.Machine;
        if (ms == null) return;
        bool wasCurrent;
        lock (ms)
        {
            wasCurrent = ms.Session == session;
            if (wasCurrent)
            {
                ms.Session = null;
                ms.LastSeen = DateTime.UtcNow;
            }
        }
        if (!wasCurrent) return;
        ms.CurrentJob?.OnDisconnected();
        LogInfo($"{ms.ComputerName} desconectado.");
        NotifyChanged();
    }

    internal async Task RouteMessageAsync(ClientSession session, Message msg)
    {
        var ms = session.Machine!;
        if (msg is InfoUpdateMsg iu)
        {
            iu.Info.MachineId = ms.MachineId;
            ms.Info = iu.Info;
            Db.UpsertMachine(ms.MachineId, iu.Info.ComputerName, ms.Identity, ms.CustomPlan, iu.Info);
            NotifyChanged();
            return;
        }
        long jobId = msg switch
        {
            ScanProgressMsg m => m.JobId,
            ScanBatchMsg m => m.JobId,
            ScanDoneMsg m => m.JobId,
            ScanFailedMsg m => m.JobId,
            FileBeginMsg m => m.JobId,
            FileEndMsg m => m.JobId,
            FileErrorMsg m => m.JobId,
            BatchDoneMsg m => m.JobId,
            BatchAbortedMsg m => m.JobId,
            RestorePreparedMsg m => m.JobId,
            RestoreFileResultMsg m => m.JobId,
            RestoreCompletedMsg m => m.JobId,
            _ => -1,
        };
        if (jobId < 0) return;
        if (_jobs.TryGetValue(jobId, out var job) && job.Machine == ms)
        {
            try
            {
                await job.HandleMessageAsync(msg).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                job.Log("Erro interno ao processar mensagem: " + ex.Message, 2);
            }
        }
    }

    internal Task RouteChunkAsync(ClientSession session, Frame frame)
    {
        if (_jobs.TryGetValue(frame.ChunkJobId, out var job) && job.Machine == session.Machine)
            return job.HandleChunkAsync(frame);
        return Task.CompletedTask;
    }

    // =============================================================== agendador

    private void Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) != 0) return;
        try
        {
            GlobalSpeed.Sample();
            foreach (var j in _jobs.Values) j.Tick();
            CheckSpace();
            Schedule();
            if (DateTime.UtcNow - _lastStatusPush > TimeSpan.FromSeconds(1))
            {
                _lastStatusPush = DateTime.UtcNow;
                foreach (var m in _machines.Values)
                {
                    var job = m.CurrentJob;
                    if (m.Session != null && job != null && (StatusText.IsActive(job.Status) || job.Status == JobStatus.Queued))
                        _ = m.Session.SendAsync(job.BuildClientStatus());
                }
                NotifyChanged();
            }
        }
        catch (Exception ex)
        {
            LogInfo("Erro no agendador: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    private void CheckSpace()
    {
        if (DateTime.UtcNow - _lastSpaceCheck < TimeSpan.FromSeconds(3)) return;
        _lastSpaceCheck = DateTime.UtcNow;
        if (string.IsNullOrWhiteSpace(Settings.DestinationRoot))
        {
            _freeSpace = _totalSpace = -1;
            return;
        }
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(Settings.DestinationRoot));
            var di = new DriveInfo(root!);
            _freeSpace = di.AvailableFreeSpace;
            _totalSpace = di.TotalSize;
        }
        catch
        {
            _freeSpace = _totalSpace = -1;
        }
        long min = (long)(Settings.MinFreeSpaceGB * 1024 * 1024 * 1024);
        if (_freeSpace >= 0 && _freeSpace < min)
        {
            foreach (var j in _jobs.Values.Where(j => j.Status == JobStatus.Transferring && j.Type == JobType.Backup))
                j.PauseForSpace();
        }
    }

    internal void OnDiskFull()
    {
        _lastSpaceCheck = DateTime.MinValue;
        LogInfo("Disco de destino cheio! Libere espaço ou escolha outro destino; os backups continuarão automaticamente.");
        foreach (var j in _jobs.Values.Where(j => j.Status == JobStatus.Transferring && j.Type == JobType.Backup))
            j.PauseForSpace();
    }

    private void Schedule()
    {
        lock (_schedLock)
        {
            long min = (long)(Settings.MinFreeSpaceGB * 1024 * 1024 * 1024);
            bool destOk = !string.IsNullOrWhiteSpace(Settings.DestinationRoot);
            int active = _jobs.Values.Count(j => j.Status == JobStatus.Transferring);
            var candidates = _machines.Values
                .Where(m => m.Connected && m.CurrentJob != null && (m.CurrentJob.Status == JobStatus.Queued || m.CurrentJob.Status == JobStatus.WaitingSpace))
                .OrderByDescending(m => m.Identity.Priority)
                .ThenBy(m => m.QueuedAt)
                .ToList();
            foreach (var m in candidates)
            {
                if (active >= Math.Max(1, Settings.MaxConcurrent)) break;
                var job = m.CurrentJob!;
                if (job.Type == JobType.Backup)
                {
                    if (!destOk) continue;
                    long remaining = Math.Max(0, job.TotalBytes - job.ProcessedBytes);
                    if (_freeSpace >= 0 && _freeSpace - remaining < min && _freeSpace < min + 512L * 1024 * 1024)
                    {
                        if (job.Status != JobStatus.WaitingSpace) job.PauseForSpaceQueued();
                        continue;
                    }
                }
                job.BeginTransfer();
                if (job.Status == JobStatus.Transferring) active++;
            }
        }
    }

    // =============================================================== comandos do painel

    public IReadOnlyCollection<MachineState> Machines => _machines.Values.ToList();

    public MachineState? GetMachine(string id) => _machines.GetValueOrDefault(id);

    public JobBase? GetJob(long id)
    {
        if (_jobs.TryGetValue(id, out var j)) return j;
        var row = Db.GetJob(id);
        if (row == null || !_machines.TryGetValue(row.MachineId, out var ms)) return null;
        var job = CreateJobObject(ms, row);
        _jobs.TryAdd(id, job);
        return _jobs[id];
    }

    public BackupPlan BuildPlan(MachineState m, BackupOptions o)
    {
        var plan = new BackupPlan
        {
            Mode = o.Mode,
            Extensions = Settings.Extensions.Concat(Settings.ExtraExtensions).Concat(o.ExtraExtensions)
                .Select(e => e.Trim().TrimStart('.').ToLowerInvariant()).Where(e => e.Length > 0).Distinct().ToList(),
            ExcludedDirNames = Settings.ExcludedDirNames.ToList(),
            ExcludedFilePatterns = Settings.ExcludedFilePatterns.ToList(),
            Browsers = o.Browsers,
            BrowserHistory = o.BrowserHistory,
            IncludePublic = o.IncludePublic,
            UseShadowCopy = Settings.UseShadowCopy,
            Users = o.Users.ToList(),
            ScanDrives = o.ScanDrives.ToList(),
        };
        if (o.UseIndividualConfig && m.CustomPlan != null && o.Mode != BackupMode.Incremental)
        {
            var c = m.CustomPlan;
            plan.Mode = BackupMode.Personalizado;
            plan.Users = c.Users.ToList();
            plan.IncludePublic = c.IncludePublic;
            plan.KnownFolders = c.KnownFolders.ToList();
            plan.WholeProfile = c.WholeProfile;
            plan.ExtraFolders = c.ExtraFolders.ToList();
            plan.ExcludedPaths = c.ExcludedPaths.ToList();
            plan.ComplementaryScan = c.ComplementaryScan;
            plan.ScanDrives = c.ScanDrives.ToList();
            plan.Browsers = c.Browsers;
            plan.BrowserHistory = c.BrowserHistory;
            if (c.Extensions.Count > 0) plan.Extensions = plan.Extensions.Concat(c.Extensions).Distinct().ToList();
            return plan;
        }
        switch (o.Mode)
        {
            case BackupMode.Rapido:
                plan.WholeProfile = false;
                plan.ComplementaryScan = false;
                break;
            case BackupMode.Completo:
                plan.WholeProfile = true;
                plan.ComplementaryScan = true;
                plan.KnownFolders = Enum.GetValues<KnownFolder>().ToList();
                break;
            case BackupMode.Personalizado:
                plan.WholeProfile = o.WholeProfile;
                plan.ComplementaryScan = o.ComplementaryScan;
                plan.KnownFolders = o.KnownFolders.ToList();
                break;
        }
        return plan;
    }

    /// <summary>Inicia backup (ou só análise) nos notebooks indicados. Retorna mensagens para o técnico.</summary>
    public List<string> StartBackup(IEnumerable<string> machineIds, BackupOptions options, bool scanOnly)
    {
        var messages = new List<string>();
        if (!scanOnly && string.IsNullOrWhiteSpace(Settings.DestinationRoot))
        {
            messages.Add("Selecione a pasta de destino dos backups antes de iniciar.");
            return messages;
        }
        foreach (var id in machineIds)
        {
            if (!_machines.TryGetValue(id, out var m)) continue;
            var cur = m.CurrentJob;
            if (cur != null && !StatusText.IsTerminal(cur.Status))
            {
                bool sameMode = cur.Row.Mode == BuildPlan(m, options).Mode;
                if (cur is BackupJob bj && cur.Status == JobStatus.Analyzed && !scanOnly && options.Mode != BackupMode.Incremental && sameMode)
                {
                    bj.PromoteFromAnalysis();
                    continue;
                }
                if (cur is BackupJob sj && cur.Status == JobStatus.Scanning && cur.Row.ScanOnly && !scanOnly && sameMode && sj.ContinueAfterAnalysis())
                {
                    messages.Add($"{m.ComputerName}: a análise ainda está em andamento — o backup começará automaticamente quando ela terminar.");
                    continue;
                }
                if (cur.Status is JobStatus.Paused or JobStatus.Interrupted or JobStatus.WaitingSpace && !scanOnly)
                {
                    cur.Resume();
                    messages.Add($"{m.ComputerName}: havia uma operação incompleta — retomada do ponto em que parou (cancele-a para começar outra).");
                    continue;
                }
                if (cur.Status == JobStatus.Analyzed)
                {
                    // análise feita com outro modo (ou nova análise): descarta e faz uma nova varredura
                    cur.Cancel();
                }
                else if (cur.Status != JobStatus.Failed)
                {
                    messages.Add($"{m.ComputerName}: já existe uma operação em andamento ({cur.StatusLabel}). Aguarde terminar ou clique em Cancelar.");
                    continue;
                }
            }
            if (!m.Connected)
            {
                messages.Add($"{m.ComputerName}: desconectado — a operação começará quando ele se conectar.");
            }

            var row = new JobRow
            {
                MachineId = m.MachineId,
                Type = JobType.Backup,
                Status = JobStatus.WaitingConnection,
                Created = DateTime.UtcNow,
                ScanOnly = scanOnly,
            };
            BackupPlan plan;
            if (options.Mode == BackupMode.Incremental)
            {
                var baseJob = Db.GetJobs(JobType.Backup, m.MachineId)
                    .FirstOrDefault(j => j.Status is JobStatus.Completed or JobStatus.CompletedWithIssues && !string.IsNullOrEmpty(j.DestFolder) && Directory.Exists(j.DestFolder));
                if (baseJob == null)
                {
                    messages.Add($"{m.ComputerName}: nenhum backup anterior encontrado — será feito um backup completo.");
                    plan = BuildPlan(m, new BackupOptions { Mode = BackupMode.Completo, UseIndividualConfig = options.UseIndividualConfig, Browsers = options.Browsers, BrowserHistory = options.BrowserHistory, IncludePublic = options.IncludePublic });
                }
                else
                {
                    plan = (baseJob.PlanJson != null ? JsonSerializer.Deserialize<BackupPlan>(baseJob.PlanJson, Json.Options) : null) ?? BuildPlan(m, options);
                    plan.Mode = BackupMode.Incremental;
                    row.BaseJobId = baseJob.JobId;
                    row.DestFolder = baseJob.DestFolder;
                }
            }
            else
            {
                plan = BuildPlan(m, options);
            }
            row.Mode = plan.Mode;
            row.PlanJson = JsonSerializer.Serialize(plan, Json.Options);
            Db.InsertJob(row);
            var job = new BackupJob(this, m, row);
            _jobs[row.JobId] = job;
            m.CurrentJob = job;
            job.StartScan();
        }
        NotifyChanged();
        return messages;
    }

    public List<string> ApplyToJobs(IEnumerable<string> machineIds, Func<JobBase, bool> action, string verb)
    {
        var messages = new List<string>();
        foreach (var id in machineIds)
        {
            if (!_machines.TryGetValue(id, out var m)) continue;
            var job = m.CurrentJob;
            if (job == null || !action(job)) messages.Add($"{m.ComputerName}: nada para {verb}.");
        }
        NotifyChanged();
        return messages;
    }

    public List<string> Pause(IEnumerable<string> ids) => ApplyToJobs(ids, j => j.Pause(), "pausar");
    public List<string> Resume(IEnumerable<string> ids) => ApplyToJobs(ids, j => j.Resume(), "retomar");
    public List<string> Cancel(IEnumerable<string> ids) => ApplyToJobs(ids, j => j.Cancel(), "cancelar");
    public List<string> RetryErrors(IEnumerable<string> ids) => ApplyToJobs(ids, j => j.RetryErrors(), "repetir");

    public void SetPriority(IEnumerable<string> ids, int priority)
    {
        foreach (var id in ids)
        {
            if (!_machines.TryGetValue(id, out var m)) continue;
            m.Identity.Priority = priority;
            Db.UpsertMachine(m.MachineId, m.ComputerName, m.Identity, m.CustomPlan, null);
        }
        NotifyChanged();
    }

    public void UpdateIdentity(string machineId, MachineIdentity identity)
    {
        if (!_machines.TryGetValue(machineId, out var m)) return;
        m.Identity = identity;
        m.Limiter.BytesPerSecond = ToBps(identity.SpeedLimitMBps > 0 ? identity.SpeedLimitMBps : Settings.DefaultMachineLimitMBps);
        Db.UpsertMachine(m.MachineId, m.ComputerName, m.Identity, m.CustomPlan, null);
        NotifyChanged();
    }

    public void SetCustomPlan(string machineId, BackupPlan? plan)
    {
        if (!_machines.TryGetValue(machineId, out var m)) return;
        m.CustomPlan = plan;
        Db.UpsertMachine(m.MachineId, m.ComputerName, m.Identity, m.CustomPlan, null);
        NotifyChanged();
    }

    /// <summary>Remove da lista um notebook desconectado (os backups e o histórico são mantidos).</summary>
    public bool RemoveMachine(string machineId)
    {
        if (!_machines.TryGetValue(machineId, out var m) || m.Connected) return false;
        if (m.CurrentJob != null && StatusText.IsActive(m.CurrentJob.Status)) return false;
        _machines.TryRemove(machineId, out _);
        Db.DeleteMachine(machineId);
        NotifyChanged();
        return true;
    }

    public void RefreshInfo(IEnumerable<string> ids)
    {
        foreach (var id in ids)
            if (_machines.TryGetValue(id, out var m) && m.Session != null)
                _ = m.Session.SendAsync(new RefreshInfoMsg());
    }

    public async Task<DirListingMsg> ListDirAsync(string machineId, string path)
    {
        if (!_machines.TryGetValue(machineId, out var m) || m.Session == null)
            return new DirListingMsg { Path = path, Error = "Notebook desconectado." };
        return await m.Session.ListDirAsync(path, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
    }

    public List<string> StartRestore(string targetMachineId, RestoreRequest request)
    {
        var messages = new List<string>();
        if (!_machines.TryGetValue(targetMachineId, out var m))
        {
            messages.Add("Notebook não encontrado.");
            return messages;
        }
        if (!Directory.Exists(request.SourceFolder))
        {
            messages.Add("A pasta do backup não existe: " + request.SourceFolder);
            return messages;
        }
        var cur = m.CurrentJob;
        if (cur != null && !StatusText.IsTerminal(cur.Status) && cur.Status != JobStatus.Analyzed)
        {
            messages.Add($"{m.ComputerName}: já existe uma operação em andamento ({cur.StatusLabel}). Cancele-a antes de restaurar.");
            return messages;
        }
        var row = new JobRow
        {
            MachineId = m.MachineId,
            Type = JobType.Restore,
            Mode = BackupMode.Personalizado,
            Status = JobStatus.Scanning,
            Created = DateTime.UtcNow,
            DestFolder = request.SourceFolder,
            BaseJobId = request.SourceJobId,
            RestoreJson = JsonSerializer.Serialize(request, Json.Options),
        };
        Db.InsertJob(row);
        var job = new RestoreJob(this, m, row);
        _jobs[row.JobId] = job;
        m.CurrentJob = job;
        job.Prepare();
        NotifyChanged();
        return messages;
    }

    public List<BackupEntry> ListBackups()
    {
        var list = new List<BackupEntry>();
        foreach (var j in Db.GetJobs(JobType.Backup))
        {
            if (string.IsNullOrEmpty(j.DestFolder) || j.ScanOnly) continue;
            if (j.Status is not (JobStatus.Completed or JobStatus.CompletedWithIssues or JobStatus.Cancelled or JobStatus.Paused or JobStatus.Interrupted)) continue;
            if (!Directory.Exists(j.DestFolder)) continue;
            _machines.TryGetValue(j.MachineId, out var m);
            if (j.Mode == BackupMode.Incremental && list.Any(e => e.Folder.Equals(j.DestFolder, StringComparison.OrdinalIgnoreCase))) continue;
            var counts = Db.GetStatusCounts(j.JobId);
            list.Add(new BackupEntry
            {
                JobId = j.JobId,
                MachineId = j.MachineId,
                ComputerName = m?.ComputerName ?? j.MachineId,
                Responsible = m?.Identity.Responsible ?? "",
                Created = j.Created,
                Folder = j.DestFolder,
                Mode = StatusText.Of(j.Mode),
                Status = StatusText.Of(j.Status),
                Files = counts.Where(c => c.Status is FileStatus.Done or FileStatus.Unchanged).Sum(c => c.Count),
                Bytes = counts.Where(c => c.Status is FileStatus.Done or FileStatus.Unchanged).Sum(c => c.Bytes),
            });
        }
        return list;
    }

    /// <summary>Pastas de usuário existentes em uma pasta de backup.</summary>
    public static List<string> GetBackupUserFolders(string backupFolder)
    {
        try
        {
            return Directory.GetDirectories(backupFolder)
                .Select(Path.GetFileName)
                .Where(n => n != null && !FolderNames.IsReservedTopLevel(n))
                .Select(n => n!)
                .OrderBy(n => n)
                .ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    // =============================================================== painel

    public (List<MachineRow> Rows, DashboardStats Stats) GetSnapshot()
    {
        var rows = new List<MachineRow>();
        int connected = 0, running = 0, queued = 0, completed = 0, issues = 0;
        long files = 0, bytes = 0;
        foreach (var m in _machines.Values.OrderBy(x => x.ComputerName, StringComparer.CurrentCultureIgnoreCase))
        {
            var job = m.CurrentJob;
            bool conn = m.Connected;
            if (conn) connected++;
            string status;
            StatusKind kind;
            if (job == null)
            {
                status = conn ? "Conectado" : "Desconectado";
                kind = conn ? StatusKind.Connected : StatusKind.Offline;
            }
            else
            {
                status = job.StatusLabel;
                kind = StatusText.KindOf(job.Status);
                if (!conn && job.Status is JobStatus.Interrupted or JobStatus.WaitingConnection)
                {
                    status = "Desconectado";
                    kind = StatusKind.Offline;
                }
                if (job.Type == JobType.Restore)
                    status = job.Status switch
                    {
                        JobStatus.Completed => "Restaurado",
                        JobStatus.CompletedWithIssues => "Restaurado c/ pendências",
                        JobStatus.Transferring => "Restaurando",
                        _ when status == "Desconectado" => status,
                        _ => "Restauração: " + status.ToLowerInvariant(),
                    };
                switch (job.Status)
                {
                    case JobStatus.Transferring or JobStatus.Scanning or JobStatus.Verifying: running++; break;
                    case JobStatus.Queued or JobStatus.WaitingSpace: queued++; break;
                    case JobStatus.Completed: completed++; break;
                    case JobStatus.CompletedWithIssues or JobStatus.Failed: issues++; break;
                }
                if (job.Type == JobType.Backup)
                {
                    files += job.DoneFiles;
                    bytes += job.DoneBytes;
                }
            }
            long total = job == null ? -1 : job is BackupJob bj && job.Status == JobStatus.Scanning ? bj.ScanBytes : job.TotalBytes;
            rows.Add(new MachineRow(
                m.MachineId,
                m.ComputerName,
                m.Identity.Responsible,
                m.CurrentUserShort,
                m.Ip,
                m.Identity.Patrimony,
                m.Identity.Sector,
                total,
                job?.Percent ?? -1,
                job != null && StatusText.IsActive(job.Status) ? job.Speed.Current : 0,
                job?.Eta,
                status,
                kind,
                m.Identity.Priority,
                conn,
                job?.Type == JobType.Restore ? "Restauração" : job != null ? "Backup" : "",
                job?.Id));
        }
        var stats = new DashboardStats(connected, running, queued, completed, issues, files, bytes, GlobalSpeed.Current, _freeSpace, _totalSpace, Settings.DestinationRoot);
        return (rows, stats);
    }

    public JobDetails? GetDetails(string machineId)
    {
        if (!_machines.TryGetValue(machineId, out var m) || m.CurrentJob == null) return null;
        var j = m.CurrentJob;
        var problems = Db.IterateFiles(j.Id, FileStatus.Failed, 300)
            .Select(f => new FileProblem(f.Rel, f.Kind.HasValue ? StatusText.Of(f.Kind.Value) : "Erro", f.Error ?? "", f.Size)).ToList();
        var selected = new List<string>();
        if (j is BackupJob bj)
        {
            var p = bj.Plan;
            selected.Add($"Modo: {StatusText.Of(p.Mode)}");
            selected.Add("Usuários: " + (p.Users.Count == 0 ? "todos" : string.Join(", ", p.Users)) + (p.IncludePublic ? " + Público" : ""));
            selected.Add("Pastas: " + string.Join(", ", p.KnownFolders.Select(FolderNames.Get)) + (p.WholeProfile && p.Mode != BackupMode.Rapido ? " + perfil completo" : ""));
            foreach (var e in p.ExtraFolders) selected.Add("Pasta extra: " + e);
            foreach (var e in p.ExcludedPaths) selected.Add("Excluída: " + e);
            if (p.ComplementaryScan && p.Mode != BackupMode.Rapido)
                selected.Add("Varredura complementar: " + (p.ScanDrives.Count == 0 ? "todos os discos fixos" : string.Join(", ", p.ScanDrives)));
            if (p.Browsers) selected.Add("Navegadores: favoritos, configurações e extensões" + (p.BrowserHistory ? " + histórico" : ""));
        }
        else if (j is RestoreJob rj)
        {
            selected.Add("Origem: " + rj.Request.SourceFolder);
            foreach (var kv in rj.Request.Options.UserMap) selected.Add($"Usuário {kv.Key} → {(string.IsNullOrEmpty(kv.Value) ? "(não restaurar)" : kv.Value)}");
            selected.Add("Conflitos: " + rj.Request.Options.Conflict switch
            {
                ConflictPolicy.KeepBoth => "manter ambos",
                ConflictPolicy.Replace => "substituir",
                ConflictPolicy.Skip => "ignorar",
                _ => "substituir somente se mais recente",
            });
            if (rj.Request.SelectedPaths.Count > 0) selected.AddRange(rj.Request.SelectedPaths.Select(s => "Selecionado: " + s));
        }
        var cats = j.Summary.Categories.ToDictionary(kv => kv.Key, kv => (kv.Value[0], kv.Value[1]));
        string? report = j.ReportPath;
        if (report == null && j.Row.DestFolder != null && j.Type == JobType.Backup)
        {
            string p = Path.Combine(j.Row.DestFolder, FolderNames.ReportHtml);
            if (File.Exists(p)) report = p;
        }
        return new JobDetails
        {
            JobId = j.Id,
            Type = j.Type,
            ModeText = j.Type == JobType.Restore ? "Restauração" : StatusText.Of(j.Row.Mode),
            StatusText = j.StatusLabel,
            DestFolder = j.Row.DestFolder ?? "",
            CurrentFile = j.CurrentFile,
            TotalFiles = j is BackupJob b2 && j.Status == JobStatus.Scanning ? b2.ScanFiles : j.TotalFiles,
            TotalBytes = j is BackupJob b3 && j.Status == JobStatus.Scanning ? b3.ScanBytes : j.TotalBytes,
            DoneFiles = j.DoneFiles,
            DoneBytes = j.DoneBytes,
            FailedFiles = j.FailedFiles,
            SkippedFiles = j.SkippedFiles,
            UnchangedFiles = j.UnchangedFiles,
            RemainingFiles = Math.Max(0, j.TotalFiles - j.ProcessedFiles),
            ProcessedBytes = j.ProcessedBytes,
            Speed = j.Speed.Current,
            Elapsed = j.Elapsed,
            Eta = j.Eta,
            SelectedFolders = selected,
            Problems = problems,
            Log = j.GetLog().ToList(),
            Categories = cats,
            CloudOnly = j.Summary.Stats.CloudOnly,
            ReportPath = report,
        };
    }

    public string? GetReportPath(string machineId)
    {
        var d = GetDetails(machineId);
        if (d?.ReportPath != null && File.Exists(d.ReportPath)) return d.ReportPath;
        var j = GetMachine(machineId)?.CurrentJob;
        if (j is BackupJob bj && j.Row.ScanComplete && !string.IsNullOrEmpty(j.Row.DestFolder) && Directory.Exists(j.Row.DestFolder))
        {
            bj.WriteReports();
            return bj.ReportPath;
        }
        return null;
    }

    public void UpdateGeneralReport()
    {
        if (string.IsNullOrWhiteSpace(Settings.DestinationRoot)) return;
        if (Interlocked.Exchange(ref _generalReportPending, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(1000).ConfigureAwait(false);
            Interlocked.Exchange(ref _generalReportPending, 0);
            try
            {
                ReportGenerator.WriteGeneralReport(this);
            }
            catch (Exception ex)
            {
                LogInfo("Falha ao gerar o relatório geral: " + ex.Message);
            }
        });
    }

    public string? WriteGeneralReportNow()
    {
        if (string.IsNullOrWhiteSpace(Settings.DestinationRoot)) return null;
        return ReportGenerator.WriteGeneralReport(this);
    }

    public async ValueTask DisposeAsync()
    {
        await _timer.DisposeAsync().ConfigureAwait(false);
        if (_server != null) await _server.DisposeAsync().ConfigureAwait(false);
        foreach (var m in _machines.Values) m.Session?.Close();
        Db.FlushUpdates();
    }
}
