using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Protocol;
using BackupEscola.Shared.Util;

namespace BackupEscola.ServerCore;

/// <summary>
/// Backup de um notebook: varredura → fila → transferência (modelo "pull", até 2 lotes em andamento)
/// → novas tentativas automáticas → verificação → relatórios.
/// </summary>
public sealed class BackupJob : JobBase
{
    private const int BatchMaxFiles = 400;
    private const long BatchMaxBytes = 256L * 1024 * 1024;
    private const int MaxOutstandingBatches = 2;

    private sealed record InFlight(PendingFile File, string Final);

    private readonly Dictionary<long, InFlight> _inflight = new();
    private long _cursor;
    private int _outstanding;
    private long _batchSeq;
    private int _pass = 1;
    private bool _fat32;

    // estado acessado apenas pelo laço de recepção da sessão
    private FileReceiver? _receiver;
    private long _ignoreFileId = -1;

    private HashSet<string>? _scanRels;
    private long _scanFiles;
    private long _scanBytes;
    private string _scanPath = "";

    public BackupPlan Plan { get; private set; }

    public BackupJob(JobManager mgr, MachineState machine, JobRow row) : base(mgr, machine, row)
    {
        Plan = (row.PlanJson != null ? JsonSerializer.Deserialize<BackupPlan>(row.PlanJson, Json.Options) : null) ?? new BackupPlan();
        if (row.ScanComplete) RecountFromDb();
    }

    public long ScanFiles => Interlocked.Read(ref _scanFiles);
    public long ScanBytes => Interlocked.Read(ref _scanBytes);

    // ----------------------------------------------------------------- varredura

    public void StartScan()
    {
        lock (Sync)
        {
            Db.DeleteJobFiles(Id);
            TotalFiles = TotalBytes = DoneFiles = DoneBytes = FailedFiles = FailedBytes = SkippedFiles = SkippedBytes = UnchangedFiles = UnchangedBytes = 0;
            _scanFiles = _scanBytes = 0;
            _scanRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Summary = new JobSummary();
            Row.ScanComplete = false;
            if (!Machine.Connected)
            {
                SetStatus(JobStatus.WaitingConnection);
                return;
            }
            SetStatus(JobStatus.Scanning);
            _ = Machine.Session!.SendAsync(new StartScanMsg { JobId = Id, Plan = Plan });
        }
        Log($"Análise iniciada (modo {StatusText.Of(Plan.Mode)}).");
    }

    /// <summary>Transforma uma análise já concluída em backup (sem nova varredura).</summary>
    public void PromoteFromAnalysis()
    {
        lock (Sync)
        {
            if (Status != JobStatus.Analyzed) return;
            Row.ScanOnly = false;
            Machine.QueuedAt = DateTime.UtcNow;
            SetStatus(JobStatus.Queued);
        }
        Log("Backup colocado na fila (usando a análise já realizada).");
    }

    /// <summary>Backup pedido enquanto a análise ainda roda: ao terminar a varredura, segue direto para a cópia.</summary>
    public bool ContinueAfterAnalysis()
    {
        lock (Sync)
        {
            if (Status != JobStatus.Scanning || !Row.ScanOnly) return false;
            Row.ScanOnly = false;
            SaveRow();
        }
        Log("O backup começará automaticamente quando a análise terminar.");
        return true;
    }

    private void OnScanBatch(ScanBatchMsg m)
    {
        lock (Sync)
        {
            if (Status != JobStatus.Scanning) return;
            _scanRels ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in m.Entries)
            {
                e.Rel = UniqueRel(PathUtil.NormalizeLogical(e.Rel));
                string cat = Defaults.CategoryOf(e.Rel);
                if (!Summary.Categories.TryGetValue(cat, out var arr)) Summary.Categories[cat] = arr = new long[2];
                arr[0]++;
                arr[1] += e.Size;
                TotalFiles++;
                TotalBytes += e.Size;
            }
            Db.InsertFiles(Id, m.Entries);
        }
    }

    private string UniqueRel(string rel)
    {
        if (rel.Length == 0) rel = "sem_nome";
        if (_scanRels!.Add(rel)) return rel;
        string dir = rel.Contains('/') ? rel[..rel.LastIndexOf('/')] + "/" : "";
        string file = rel[dir.Length..];
        string ext = Path.GetExtension(file);
        string stem = file[..^ext.Length];
        for (int i = 2; ; i++)
        {
            string candidate = $"{dir}{stem} ({i}){ext}";
            if (_scanRels.Add(candidate)) return candidate;
        }
    }

    private void OnScanDone(ScanDoneMsg m)
    {
        bool scanOnly;
        lock (Sync)
        {
            if (Status != JobStatus.Scanning) return;
            Db.InsertIssues(Id, m.Issues);
            Db.InsertGenerated(Id, m.GeneratedFiles);
            Summary.UserFolders = m.UserFolders;
            Summary.Stats = m.Stats;
            _scanRels = null;
            Row.ScanComplete = true;
            if (Plan.Mode == BackupMode.Incremental && Row.BaseJobId.HasValue)
            {
                int n = Db.MarkUnchanged(Id, Row.BaseJobId.Value);
                Summary.Notes.Add($"Incremental: {n:N0} arquivos inalterados desde o backup anterior não foram copiados novamente.");
            }
            RecountFromDb();
            scanOnly = Row.ScanOnly;
            if (scanOnly)
            {
                SetStatus(JobStatus.Analyzed);
            }
            else
            {
                Machine.QueuedAt = DateTime.UtcNow;
                SetStatus(JobStatus.Queued);
            }
        }
        Log($"Análise concluída: {Fmt.Number(m.Stats.Files)} arquivos ({Fmt.Bytes(m.Stats.Bytes)}). " +
            $"Somente na nuvem: {m.Stats.CloudOnly}; inacessíveis: {m.Stats.Inaccessible}; duplicados evitados: {m.Stats.Duplicates}.");
        if (UnchangedFiles > 0) Log($"{Fmt.Number(UnchangedFiles)} arquivos inalterados desde o último backup.");
        foreach (var issue in m.Issues.Where(i => i.Kind == IssueKind.BrowserOpen))
            Log(issue.Message, 1);
        if (!scanOnly) Log("Aguardando vaga na fila de transferências.");
    }

    // ----------------------------------------------------------------- transferência

    public override void BeginTransfer()
    {
        lock (Sync)
        {
            if (Status is not (JobStatus.Queued or JobStatus.WaitingSpace) || !Machine.Connected) return;
            try
            {
                if (string.IsNullOrEmpty(Row.DestFolder))
                {
                    string folderName = StorageNaming.MachineFolderName(Mgr.Settings.FolderPattern, Machine, DateTime.Now);
                    Row.DestFolder = StorageNaming.CreateJobFolder(Mgr.Settings.DestinationRoot, folderName, DateTime.Now);
                }
                else
                {
                    Directory.CreateDirectory(Row.DestFolder);
                }
                WriteInfoAndGenerated();
            }
            catch (Exception ex)
            {
                Row.Error = "Não foi possível criar a pasta de destino: " + ex.Message;
                SetStatus(JobStatus.Failed);
                Log(Row.Error, 2);
                return;
            }
            try
            {
                string? root = Path.GetPathRoot(Path.GetFullPath(Row.DestFolder!));
                _fat32 = root != null && new DriveInfo(root).DriveFormat.StartsWith("FAT", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                _fat32 = false;
            }
            Row.Started ??= DateTime.UtcNow;
            _cursor = 0;
            _outstanding = 0;
            _pass = 1;
            _inflight.Clear();
            Speed.Reset();
            SetStatus(JobStatus.Transferring);
        }
        Log($"Transferência iniciada → {Row.DestFolder}");
        if (_fat32) Log("Atenção: o destino usa FAT32 — arquivos maiores que 4 GB não poderão ser gravados.", 1);
        _ = RequestMoreAsync();
        _ = RequestMoreAsync();
    }

    private void WriteInfoAndGenerated()
    {
        var info = new
        {
            Sistema = "Backup Escola",
            JobId = Id,
            Criado = Row.Created,
            Modo = StatusText.Of(Plan.Mode),
            Responsavel = Machine.Identity.Responsible,
            Patrimonio = Machine.Identity.Patrimony,
            Setor = Machine.Identity.Sector,
            Observacoes = Machine.Identity.Notes,
            Equipamento = Machine.Info,
            PastasDeUsuario = Summary.UserFolders,
            Plano = Plan,
        };
        File.WriteAllText(Path.Combine(Row.DestFolder!, FolderNames.InfoFile), JsonSerializer.Serialize(info, Json.Indented), new UTF8Encoding(true));
        foreach (var g in Db.GetGenerated(Id))
        {
            try
            {
                string p = PathUtil.SafeCombine(Row.DestFolder!, g.Rel);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, g.Content, new UTF8Encoding(true));
            }
            catch (Exception ex)
            {
                Log($"Não foi possível gravar {g.Rel}: {ex.Message}", 1);
            }
        }
    }

    private async Task RequestMoreAsync()
    {
        while (true)
        {
            SendFilesMsg? msg = null;
            bool passComplete = false;
            bool retry = false;
            lock (Sync)
            {
                if (Status != JobStatus.Transferring || _outstanding >= MaxOutstandingBatches) return;
                var rows = Db.GetPendingFiles(Id, _cursor, BatchMaxFiles);
                if (rows.Count == 0)
                {
                    passComplete = _outstanding == 0;
                }
                else
                {
                    var items = new List<FileRequest>();
                    long budget = 0;
                    foreach (var r in rows)
                    {
                        _cursor = r.Id;
                        if (_fat32 && r.Size > uint.MaxValue)
                        {
                            FailFileLocked(r.Id, r.Size, FileErrorKind.TooLargeForDestination, "Arquivo maior que 4 GB e o destino usa FAT32.", countAttempt: true);
                            continue;
                        }
                        string final;
                        try
                        {
                            final = PathUtil.SafeCombine(Row.DestFolder!, r.Rel);
                        }
                        catch (Exception ex)
                        {
                            FailFileLocked(r.Id, r.Size, FileErrorKind.DestinationError, ex.Message, countAttempt: true);
                            continue;
                        }
                        long offset = 0;
                        try
                        {
                            var partial = new FileInfo(final + FileReceiver.PartialExtension);
                            if (partial.Exists && partial.Length > 0 && partial.Length <= r.Size) offset = partial.Length;
                        }
                        catch
                        {
                        }
                        _inflight[r.Id] = new InFlight(r, final);
                        items.Add(new FileRequest { Id = r.Id, Path = r.Src, Offset = offset });
                        budget += r.Size - offset;
                        if (budget >= BatchMaxBytes) break;
                    }
                    if (items.Count > 0)
                    {
                        _outstanding++;
                        msg = new SendFilesMsg { JobId = Id, BatchId = ++_batchSeq, Items = items };
                    }
                    else
                    {
                        retry = true; // todos falharam localmente; buscar o próximo lote
                    }
                }
            }

            if (passComplete)
            {
                OnPassComplete();
                return;
            }
            if (msg != null)
            {
                var session = Machine.Session;
                if (session == null || !await session.SendAsync(msg).ConfigureAwait(false))
                {
                    lock (Sync) _outstanding = Math.Max(0, _outstanding - 1);
                    return;
                }
                return;
            }
            if (!retry) return;
        }
    }

    private void OnPassComplete()
    {
        int n;
        lock (Sync)
        {
            if (Status != JobStatus.Transferring) return;
            n = _pass < Mgr.Settings.MaxAttempts ? Db.ResetFailed(Id, retryableOnly: true, Mgr.Settings.MaxAttempts, resetAttempts: false) : 0;
            if (n > 0)
            {
                _pass++;
                _cursor = 0;
                RecountFromDb();
            }
        }
        if (n > 0)
        {
            Log($"Nova tentativa automática de {n} arquivo(s) com erro (tentativa {_pass} de {Mgr.Settings.MaxAttempts}).", 1);
            _ = Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ =>
            {
                _ = RequestMoreAsync();
                _ = RequestMoreAsync();
            });
            return;
        }
        BeginVerify();
    }

    // ----------------------------------------------------------------- recepção

    public override async Task HandleMessageAsync(Message msg)
    {
        switch (msg)
        {
            case ScanProgressMsg p:
                Interlocked.Exchange(ref _scanFiles, p.Files);
                Interlocked.Exchange(ref _scanBytes, p.Bytes);
                _scanPath = p.CurrentPath;
                CurrentFile = p.CurrentPath;
                break;
            case ScanBatchMsg b:
                OnScanBatch(b);
                break;
            case ScanDoneMsg d:
                OnScanDone(d);
                break;
            case ScanFailedMsg f:
                lock (Sync)
                {
                    if (Status != JobStatus.Scanning) return;
                    Row.Error = "Falha na análise: " + f.Error;
                    SetStatus(JobStatus.Failed);
                }
                Log(Row.Error!, 2);
                break;
            case FileBeginMsg fb:
                OnFileBegin(fb);
                break;
            case FileEndMsg fe:
                OnFileEnd(fe);
                break;
            case FileErrorMsg fer:
                OnFileError(fer);
                break;
            case BatchDoneMsg:
                lock (Sync) _outstanding = Math.Max(0, _outstanding - 1);
                await RequestMoreAsync().ConfigureAwait(false);
                break;
            case BatchAbortedMsg:
                lock (Sync)
                {
                    _outstanding = 0;
                    _inflight.Clear();
                }
                break;
        }
    }

    private void OnFileBegin(FileBeginMsg m)
    {
        _receiver?.Dispose();
        _receiver = null;
        _ignoreFileId = -1;
        InFlight? inf;
        lock (Sync) _inflight.TryGetValue(m.FileId, out inf);
        if (inf == null)
        {
            _ignoreFileId = m.FileId;
            return;
        }
        if (_fat32 && m.Size > uint.MaxValue)
        {
            _ignoreFileId = m.FileId;
            FailFile(m.FileId, FileErrorKind.TooLargeForDestination, "Arquivo maior que 4 GB e o destino usa FAT32.");
            return;
        }
        try
        {
            _receiver = FileReceiver.Open(Id, m.FileId, inf.Final, m.Offset, m.Size, m.MTime, m.CTime);
            CurrentFile = inf.File.Rel;
            Interlocked.Exchange(ref CurrentFileBytes, m.Offset);
        }
        catch (Exception ex)
        {
            _ignoreFileId = m.FileId;
            FailFile(m.FileId, FileErrorKind.DestinationError, "Erro ao gravar no servidor: " + ex.Message);
            if (IsDiskFull(ex)) Mgr.OnDiskFull();
        }
    }

    public override async Task HandleChunkAsync(Frame frame)
    {
        long fileId = frame.ChunkFileId;
        var r = _receiver;
        if (fileId == _ignoreFileId || r == null || r.FileId != fileId) return;
        int n = frame.ChunkData.Length;
        if (Status == JobStatus.Transferring)
        {
            // após pausar/cancelar, os dados que ainda estavam nos buffers TCP são drenados sem limite
            await Machine.Limiter.WaitAsync(n).ConfigureAwait(false);
            await Mgr.GlobalLimiter.WaitAsync(n).ConfigureAwait(false);
        }
        try
        {
            await r.WriteAsync(frame.ChunkData).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            r.Dispose();
            _receiver = null;
            _ignoreFileId = fileId;
            FailFile(fileId, FileErrorKind.DestinationError, IsDiskFull(ex) ? "Sem espaço no disco do servidor." : "Erro ao gravar no servidor: " + ex.Message);
            if (IsDiskFull(ex)) Mgr.OnDiskFull();
            return;
        }
        Speed.Add(n);
        Mgr.GlobalSpeed.Add(n);
        Interlocked.Add(ref TransferredBytes, n);
        Interlocked.Exchange(ref CurrentFileBytes, r.Written);
    }

    private void OnFileEnd(FileEndMsg m)
    {
        if (m.FileId == _ignoreFileId)
        {
            _ignoreFileId = -1;
            return;
        }
        var r = _receiver;
        _receiver = null;
        if (r == null || r.FileId != m.FileId) return;
        Interlocked.Exchange(ref CurrentFileBytes, 0);
        string sha;
        try
        {
            sha = r.Close();
        }
        catch (Exception ex)
        {
            FailFile(m.FileId, FileErrorKind.DestinationError, "Erro ao finalizar gravação: " + ex.Message);
            if (IsDiskFull(ex)) Mgr.OnDiskFull();
            return;
        }
        if (r.Written != m.TotalBytes || !sha.Equals(m.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(r.PartialPath); } catch { }
            FailFile(m.FileId, FileErrorKind.HashMismatch, "Hash SHA-256 divergente (dados corrompidos na transferência).");
            return;
        }
        try
        {
            r.Commit();
        }
        catch (Exception ex)
        {
            FailFile(m.FileId, FileErrorKind.DestinationError, "Erro ao renomear no servidor: " + ex.Message);
            return;
        }
        lock (Sync)
        {
            long oldSize = _inflight.TryGetValue(m.FileId, out var inf) ? inf.File.Size : r.Written;
            _inflight.Remove(m.FileId);
            if (oldSize != r.Written) Interlocked.Add(ref TotalBytes, r.Written - oldSize);
            if (m.FromShadowCopy) Summary.ShadowCopyFiles++;
        }
        CountDone(r.Written);
        Db.EnqueueUpdate(new FileUpdate(Id, m.FileId, FileStatus.Done, 0, sha, null, null, r.Written, r.MTime, null));
    }

    private void OnFileError(FileErrorMsg m)
    {
        if (_receiver != null && _receiver.FileId == m.FileId)
        {
            _receiver.Dispose();
            _receiver = null;
            Interlocked.Exchange(ref CurrentFileBytes, 0);
        }
        if (m.Kind == FileErrorKind.Aborted)
        {
            lock (Sync) _inflight.Remove(m.FileId);
            return;
        }
        FailFile(m.FileId, m.Kind, m.Error);
    }

    private void FailFile(long fileId, FileErrorKind kind, string error)
    {
        lock (Sync)
        {
            long size = _inflight.TryGetValue(fileId, out var inf) ? inf.File.Size : 0;
            FailFileLocked(fileId, size, kind, error, countAttempt: true);
        }
    }

    private void FailFileLocked(long fileId, long size, FileErrorKind kind, string error, bool countAttempt)
    {
        _inflight.Remove(fileId);
        CountFailed(size);
        Db.EnqueueUpdate(new FileUpdate(Id, fileId, FileStatus.Failed, countAttempt ? 1 : 0, null, error, kind, null, null, null));
    }

    // ----------------------------------------------------------------- verificação

    private void BeginVerify()
    {
        lock (Sync)
        {
            if (Status != JobStatus.Transferring) return;
            CurrentFile = "";
            SetStatus(JobStatus.Verifying);
        }
        Log("Verificando os arquivos recebidos...");
        _ = Task.Run(VerifyAndFinish);
    }

    private void VerifyAndFinish()
    {
        try
        {
            Db.FlushUpdates();
            int problems = 0;
            bool reread = Mgr.Settings.VerifyReread;
            foreach (var f in Db.IterateFiles(Id, FileStatus.Done))
            {
                if (Status != JobStatus.Verifying) return;
                string path = PathUtil.SafeCombine(Row.DestFolder!, f.Rel);
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length != f.Size)
                {
                    Db.SetFileStatusNow(Id, f.Id, FileStatus.Failed, "Arquivo ausente ou com tamanho diferente no servidor.", FileErrorKind.DestinationError);
                    problems++;
                    continue;
                }
                if (reread && f.Sha != null)
                {
                    CurrentFile = f.Rel;
                    string sha;
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan))
                        sha = Convert.ToHexString(SHA256.HashData(fs));
                    if (!sha.Equals(f.Sha, StringComparison.OrdinalIgnoreCase))
                    {
                        Db.SetFileStatusNow(Id, f.Id, FileStatus.Failed, "Arquivo corrompido no disco do servidor (SHA-256 diferente).", FileErrorKind.HashMismatch);
                        problems++;
                    }
                }
            }
            foreach (var f in Db.IterateFiles(Id, FileStatus.Unchanged))
            {
                if (Status != JobStatus.Verifying) return;
                string path = PathUtil.SafeCombine(Row.DestFolder!, f.Rel);
                if (!File.Exists(path))
                {
                    Db.SetFileStatusNow(Id, f.Id, FileStatus.Failed, "Arquivo do backup anterior não encontrado no servidor (use Repetir arquivos com erro).", FileErrorKind.DestinationError);
                    problems++;
                }
            }
            if (problems > 0) Log($"Verificação encontrou {problems} arquivo(s) com problema no destino.", 1);
            DeletePartials(Row.DestFolder);
            Finish();
        }
        catch (Exception ex)
        {
            Log("Erro na verificação: " + ex.Message, 2);
            Finish();
        }
    }

    private void Finish()
    {
        lock (Sync)
        {
            if (Status != JobStatus.Verifying) return;
            RecountFromDb();
            CurrentFile = "";
            Row.Finished = DateTime.UtcNow;
            SetStatus(FailedFiles > 0 ? JobStatus.CompletedWithIssues : JobStatus.Completed);
        }
        Log($"Backup {StatusLabel.ToLowerInvariant()}: {Fmt.Number(DoneFiles)} transferidos, {Fmt.Number(UnchangedFiles)} inalterados, " +
            $"{Fmt.Number(FailedFiles)} com erro — {Fmt.Bytes(DoneBytes)} em {Fmt.DurationLong(Elapsed)}.", FailedFiles > 0 ? 1 : 0);
        WriteReports();
        _ = Machine.Session?.SendAsync(BuildClientStatus());
    }

    public void WriteReports()
    {
        if (string.IsNullOrEmpty(Row.DestFolder) || !Directory.Exists(Row.DestFolder)) return;
        try
        {
            ReportPath = ReportGenerator.WriteBackupReport(Mgr, this);
        }
        catch (Exception ex)
        {
            Log("Falha ao gerar o relatório: " + ex.Message, 2);
        }
        Mgr.UpdateGeneralReport();
    }

    // ----------------------------------------------------------------- comandos

    public override bool Pause()
    {
        lock (Sync)
        {
            switch (Status)
            {
                case JobStatus.Transferring:
                case JobStatus.Scanning:
                    _ = Machine.Session?.SendAsync(new AbortJobMsg { JobId = Id, Reason = "Pausado pelo técnico" });
                    if (Status == JobStatus.Scanning) Row.ScanComplete = false;
                    break;
                case JobStatus.Queued:
                case JobStatus.WaitingConnection:
                case JobStatus.WaitingSpace:
                case JobStatus.Interrupted:
                    break;
                default:
                    return false;
            }
            SetStatus(JobStatus.Paused);
        }
        Log("Pausado pelo técnico.");
        _ = Machine.Session?.SendAsync(BuildClientStatus());
        return true;
    }

    public override bool Resume()
    {
        bool rescan;
        lock (Sync)
        {
            if (Status is not (JobStatus.Paused or JobStatus.Interrupted or JobStatus.WaitingSpace or JobStatus.Failed)) return false;
            rescan = !Row.ScanComplete;
            if (!rescan)
            {
                Row.Error = null;
                Machine.QueuedAt = DateTime.UtcNow;
                SetStatus(JobStatus.Queued);
            }
        }
        if (rescan) StartScan();
        else Log("Retomado — aguardando vaga na fila.");
        return true;
    }

    public override bool Cancel()
    {
        lock (Sync)
        {
            if (StatusText.IsTerminal(Status)) return false;
            if (Status is JobStatus.Transferring or JobStatus.Scanning)
                _ = Machine.Session?.SendAsync(new AbortJobMsg { JobId = Id, Reason = "Cancelado pelo técnico" });
            SetStatus(JobStatus.Cancelled);
        }
        Log("Cancelado pelo técnico. Os arquivos já recebidos foram mantidos no servidor.", 1);
        _ = Task.Run(() =>
        {
            Thread.Sleep(1500); // aguarda o cliente parar de enviar
            DeletePartials(Row.DestFolder);
            if (Row.ScanComplete)
            {
                RecountFromDb();
                WriteReports();
            }
        });
        _ = Machine.Session?.SendAsync(BuildClientStatus());
        return true;
    }

    public override bool RetryErrors()
    {
        int n;
        lock (Sync)
        {
            if (!Row.ScanComplete || Status is not (JobStatus.Completed or JobStatus.CompletedWithIssues or JobStatus.Cancelled or JobStatus.Paused or JobStatus.Interrupted))
                return false;
            n = Db.ResetFailed(Id, retryableOnly: false, Mgr.Settings.MaxAttempts, resetAttempts: true);
            if (n == 0) return false;
            RecountFromDb();
            Row.Finished = null;
            Machine.QueuedAt = DateTime.UtcNow;
            SetStatus(JobStatus.Queued);
        }
        Log($"{n} arquivo(s) com erro serão transferidos novamente.");
        return true;
    }

    public override void OnDisconnected()
    {
        _receiver?.Dispose();
        _receiver = null;
        Interlocked.Exchange(ref CurrentFileBytes, 0);
        bool changed = false;
        lock (Sync)
        {
            _inflight.Clear();
            _outstanding = 0;
            if (Status == JobStatus.Transferring)
            {
                SetStatus(JobStatus.Interrupted);
                changed = true;
            }
            else if (Status == JobStatus.Scanning)
            {
                Row.ScanComplete = false;
                SetStatus(JobStatus.Interrupted);
                changed = true;
            }
        }
        if (changed) Log("Notebook desconectado — a operação continuará do ponto em que parou quando ele reconectar.", 1);
    }

    public override void OnConnected()
    {
        JobStatus s;
        lock (Sync) s = Status;
        if (s == JobStatus.WaitingConnection) StartScan();
        else if (s == JobStatus.Interrupted && Mgr.Settings.AutoResume)
        {
            Log("Notebook reconectado — retomando automaticamente.");
            Resume();
        }
    }

    public override void OnServerRestart()
    {
        lock (Sync)
        {
            switch (Status)
            {
                case JobStatus.Transferring:
                case JobStatus.Queued:
                case JobStatus.WaitingSpace:
                    Row.Status = JobStatus.Interrupted;
                    SaveRow();
                    break;
                case JobStatus.Scanning:
                    Row.ScanComplete = false;
                    Row.Status = JobStatus.Interrupted;
                    SaveRow();
                    break;
                case JobStatus.Verifying:
                    Row.Status = JobStatus.Transferring;
                    break;
            }
        }
        if (Status == JobStatus.Transferring) BeginVerify(); // a verificação não depende do notebook
        if (Status == JobStatus.Interrupted) Log("Operação interrompida (servidor reiniciado). Será retomada quando o notebook reconectar.", 1);
    }

    public override ClientStatusMsg BuildClientStatus()
    {
        return Status switch
        {
            JobStatus.Scanning => new ClientStatusMsg { Operation = "Analisando arquivos", Detail = $"{Fmt.Number(ScanFiles)} arquivos encontrados ({Fmt.Bytes(ScanBytes)})" },
            JobStatus.Analyzed => new ClientStatusMsg { Operation = "Análise concluída", Detail = $"{Fmt.Number(TotalFiles)} arquivos ({Fmt.Bytes(TotalBytes)}). Aguardando o técnico iniciar o backup." },
            JobStatus.Queued => new ClientStatusMsg { Operation = "Na fila do servidor", Detail = "Aguardando vaga para transferir (limite de transferências simultâneas).", Percent = Percent },
            JobStatus.Transferring => new ClientStatusMsg
            {
                Operation = "Enviando arquivos ao servidor",
                Detail = $"{Fmt.Number(ProcessedFiles)} de {Fmt.Number(TotalFiles)} arquivos — {Fmt.Bytes(ProcessedBytes)} de {Fmt.Bytes(TotalBytes)} — {Fmt.Speed(Speed.Current)}" +
                         (Eta.HasValue ? $" — restam {Fmt.Duration(Eta.Value)}" : ""),
                Percent = Percent,
            },
            JobStatus.Verifying => new ClientStatusMsg { Operation = "Servidor verificando os arquivos", Detail = "Quase pronto...", Percent = 100 },
            JobStatus.Completed => new ClientStatusMsg { Operation = "Backup concluído", Detail = $"{Fmt.Number(DoneFiles + UnchangedFiles)} arquivos salvos no servidor. Este notebook pode ser desligado.", Percent = 100 },
            JobStatus.CompletedWithIssues => new ClientStatusMsg { Operation = "Backup concluído com pendências", Detail = $"{Fmt.Number(FailedFiles)} arquivo(s) com erro — verifique o relatório no servidor.", Percent = 100 },
            JobStatus.Paused => new ClientStatusMsg { Operation = "Backup pausado pelo técnico", Detail = "", Percent = Percent },
            JobStatus.Cancelled => new ClientStatusMsg { Operation = "Backup cancelado", Detail = "" },
            JobStatus.WaitingSpace => new ClientStatusMsg { Operation = "Aguardando espaço no servidor", Detail = "", Percent = Percent },
            JobStatus.Failed => new ClientStatusMsg { Operation = "Falha no backup", Detail = Row.Error ?? "" },
            _ => new ClientStatusMsg { Operation = "Aguardando comandos do servidor", Detail = "" },
        };
    }
}
