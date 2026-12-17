using System.Collections.Concurrent;
using System.Text.Json;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Protocol;
using BackupEscola.Shared.Util;

namespace BackupEscola.ServerCore;

/// <summary>
/// Restauração de um backup em um notebook (novo): o servidor lista os arquivos selecionados, o cliente decide o
/// destino/conflito de cada um (RestorePrepare), o servidor envia os dados e o cliente confirma com o SHA-256.
/// </summary>
public sealed class RestoreJob : JobBase
{
    private const int BatchSize = 300;

    private readonly ConcurrentDictionary<long, string> _sentSha = new();
    private readonly ConcurrentDictionary<long, long> _awaiting = new();
    private TaskCompletionSource<RestorePreparedMsg>? _preparedTcs;
    private TaskCompletionSource<RestoreCompletedMsg>? _completedTcs;
    private CancellationTokenSource? _runCts;
    private long _batchSeq;

    public RestoreRequest Request { get; }

    public RestoreJob(JobManager mgr, MachineState machine, JobRow row) : base(mgr, machine, row)
    {
        Request = (row.RestoreJson != null ? JsonSerializer.Deserialize<RestoreRequest>(row.RestoreJson, Json.Options) : null) ?? new RestoreRequest();
        if (row.ScanComplete) RecountFromDb();
    }

    /// <summary>Lista os arquivos do backup (no disco do servidor) e grava o manifesto.</summary>
    /// <summary>A regra mais específica (prefixo mais longo) vence entre seleção e exclusão.</summary>
    internal static bool IsSelected(string rel, List<string> selected, List<string> excluded)
    {
        static int Longest(string rel, List<string> prefixes)
        {
            int best = -1;
            foreach (var p in prefixes)
                if ((rel.Equals(p, StringComparison.OrdinalIgnoreCase) || rel.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase)) && p.Length > best)
                    best = p.Length;
            return best;
        }
        int sel = selected.Count == 0 ? 0 : Longest(rel, selected);
        if (sel < 0) return false;
        return Longest(rel, excluded) < sel;
    }

    public void Prepare()
    {
        lock (Sync) SetStatus(JobStatus.Scanning);
        Log($"Preparando restauração a partir de {Request.SourceFolder}");
        _ = Task.Run(() =>
        {
            try
            {
                Db.DeleteJobFiles(Id);
                var prefixes = Request.SelectedPaths.Select(p => PathUtil.NormalizeLogical(p)).Where(p => p.Length > 0).ToList();
                var excluded = Request.ExcludedPaths.Select(p => PathUtil.NormalizeLogical(p)).Where(p => p.Length > 0).ToList();
                var batch = new List<ScanEntry>();
                long id = 1;
                foreach (var full in Directory.EnumerateFiles(Request.SourceFolder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }))
                {
                    string rel = Path.GetRelativePath(Request.SourceFolder, full).Replace(Path.DirectorySeparatorChar, '/');
                    if (!rel.Contains('/') ) continue; // relatórios e arquivos de controle na raiz do backup
                    if (rel.EndsWith(FileReceiver.PartialExtension, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!IsSelected(rel, prefixes, excluded)) continue;
                    var fi = new FileInfo(full);
                    batch.Add(new ScanEntry { Id = id++, Path = full, Rel = rel, Size = fi.Length, MTime = fi.LastWriteTimeUtc.Ticks, CTime = fi.CreationTimeUtc.Ticks });
                    if (batch.Count >= 2000)
                    {
                        Db.InsertFiles(Id, batch);
                        batch.Clear();
                    }
                }
                if (batch.Count > 0) Db.InsertFiles(Id, batch);
                lock (Sync)
                {
                    if (Status != JobStatus.Scanning) return;
                    Row.ScanComplete = true;
                    RecountFromDb();
                    Machine.QueuedAt = DateTime.UtcNow;
                    SetStatus(Machine.Connected ? JobStatus.Queued : JobStatus.Interrupted);
                }
                Log($"{Fmt.Number(TotalFiles)} arquivos ({Fmt.Bytes(TotalBytes)}) selecionados para restauração.");
            }
            catch (Exception ex)
            {
                lock (Sync)
                {
                    Row.Error = ex.Message;
                    SetStatus(JobStatus.Failed);
                }
                Log("Falha ao preparar a restauração: " + ex.Message, 2);
            }
        });
    }

    public override void BeginTransfer()
    {
        CancellationTokenSource cts;
        lock (Sync)
        {
            if (Status is not (JobStatus.Queued or JobStatus.WaitingSpace) || !Machine.Connected) return;
            Row.Started ??= DateTime.UtcNow;
            _runCts?.Cancel();
            _runCts = cts = new CancellationTokenSource();
            _sentSha.Clear();
            _awaiting.Clear();
            Speed.Reset();
            SetStatus(JobStatus.Transferring);
        }
        Log($"Restauração iniciada em {Machine.ComputerName}.");
        _ = Task.Run(() => RunAsync(cts.Token));
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var session = Machine.Session;
        if (session == null) return;
        try
        {
            await session.SendAsync(new RestoreBeginMsg { JobId = Id, Options = Request.Options }).ConfigureAwait(false);
            long cursor = 0;
            while (!ct.IsCancellationRequested && Status == JobStatus.Transferring)
            {
                var rows = Db.GetPendingFiles(Id, cursor, BatchSize);
                if (rows.Count == 0) break;
                cursor = rows[^1].Id;

                var tcs = new TaskCompletionSource<RestorePreparedMsg>(TaskCreationOptions.RunContinuationsAsynchronously);
                _preparedTcs = tcs;
                long batchId = Interlocked.Increment(ref _batchSeq);
                await session.SendAsync(new RestorePrepareMsg
                {
                    JobId = Id,
                    BatchId = batchId,
                    Items = rows.Select(r => new RestoreItem { Id = r.Id, Logical = r.Rel, Size = r.Size, MTime = r.MTime }).ToList(),
                }).ConfigureAwait(false);
                var prepared = await WaitAsync(tcs.Task, TimeSpan.FromMinutes(5), ct).ConfigureAwait(false);
                if (prepared == null) throw new TimeoutException("O notebook não respondeu à preparação da restauração.");

                var byId = rows.ToDictionary(r => r.Id);
                foreach (var d in prepared.Decisions)
                {
                    if (ct.IsCancellationRequested || Status != JobStatus.Transferring || session.IsClosed) break;
                    if (!byId.TryGetValue(d.Id, out var file)) continue;
                    if (!d.Write)
                    {
                        CountSkipped(file.Size);
                        Db.EnqueueUpdate(new FileUpdate(Id, d.Id, FileStatus.Skipped, 0, null, d.Reason, null, null, null, d.Target));
                        continue;
                    }
                    await SendFileAsync(session, file, d, ct).ConfigureAwait(false);
                }
                await session.Conn.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }

            if (ct.IsCancellationRequested || Status != JobStatus.Transferring) return;

            // aguarda as confirmações restantes
            var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(2);
            while (!_awaiting.IsEmpty && DateTime.UtcNow < deadline && !ct.IsCancellationRequested && !session.IsClosed)
                await Task.Delay(200, ct).ConfigureAwait(false);
            foreach (var id in _awaiting.Keys.ToList())
            {
                if (_awaiting.TryRemove(id, out long size))
                {
                    CountFailed(size);
                    Db.EnqueueUpdate(new FileUpdate(Id, id, FileStatus.Failed, 1, null, "Sem confirmação do notebook.", FileErrorKind.IoError, null, null, null));
                }
            }
            if (session.IsClosed || ct.IsCancellationRequested) return;

            var ctcs = new TaskCompletionSource<RestoreCompletedMsg>(TaskCreationOptions.RunContinuationsAsynchronously);
            _completedTcs = ctcs;
            await session.SendAsync(new RestoreEndMsg { JobId = Id }).ConfigureAwait(false);
            var completed = await WaitAsync(ctcs.Task, TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
            if (completed != null)
            {
                lock (Sync) Summary.Notes.AddRange(completed.Notes);
                foreach (var n in completed.Notes) Log(n);
            }
            Finish();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log("Restauração interrompida: " + ex.Message, 2);
            lock (Sync)
            {
                if (Status == JobStatus.Transferring) SetStatus(JobStatus.Interrupted);
            }
        }
    }

    private async Task SendFileAsync(ClientSession session, PendingFile file, RestoreDecision d, CancellationToken ct)
    {
        CurrentFile = file.Rel;
        Interlocked.Exchange(ref CurrentFileBytes, d.Offset);
        _awaiting[file.Id] = file.Size;
        bool begun = false;
        try
        {
            var result = await FileSender.SendAsync(session.Conn, Id, file.Id, file.Src, d.Offset,
                async (n, token) =>
                {
                    begun = true;
                    await Machine.Limiter.WaitAsync(n, token).ConfigureAwait(false);
                    await Mgr.GlobalLimiter.WaitAsync(n, token).ConfigureAwait(false);
                },
                () => ct.IsCancellationRequested || Status != JobStatus.Transferring || session.IsClosed,
                n =>
                {
                    Speed.Add(n);
                    Mgr.GlobalSpeed.Add(n);
                    Interlocked.Add(ref TransferredBytes, n);
                    Interlocked.Add(ref CurrentFileBytes, n);
                }, false, ct).ConfigureAwait(false);
            if (result.Aborted)
            {
                _awaiting.TryRemove(file.Id, out _);
                await session.SendAsync(new FileErrorMsg { JobId = Id, FileId = file.Id, Kind = FileErrorKind.Aborted, Error = "Interrompido" }).ConfigureAwait(false);
                return;
            }
            _sentSha[file.Id] = result.Sha256;
        }
        catch (Exception ex) when (!session.IsClosed && ex is not OperationCanceledException)
        {
            _awaiting.TryRemove(file.Id, out _);
            if (begun) await session.SendAsync(new FileErrorMsg { JobId = Id, FileId = file.Id, Kind = FileErrorKind.IoError, Error = ex.Message }).ConfigureAwait(false);
            CountFailed(file.Size);
            Db.EnqueueUpdate(new FileUpdate(Id, file.Id, FileStatus.Failed, 1, null, "Erro ao ler o arquivo no servidor: " + ex.Message, FileErrorKind.IoError, null, null, null));
        }
        finally
        {
            Interlocked.Exchange(ref CurrentFileBytes, 0);
        }
    }

    private static async Task<T?> WaitAsync<T>(Task<T> task, TimeSpan timeout, CancellationToken ct) where T : class
    {
        var done = await Task.WhenAny(task, Task.Delay(timeout, ct)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return done == task ? await task.ConfigureAwait(false) : null;
    }

    public override Task HandleMessageAsync(Message msg)
    {
        switch (msg)
        {
            case RestorePreparedMsg p:
                _preparedTcs?.TrySetResult(p);
                break;
            case RestoreFileResultMsg r:
                OnResult(r);
                break;
            case RestoreCompletedMsg c:
                _completedTcs?.TrySetResult(c);
                break;
        }
        return Task.CompletedTask;
    }

    private void OnResult(RestoreFileResultMsg r)
    {
        _awaiting.TryRemove(r.FileId, out long size);
        _sentSha.TryRemove(r.FileId, out var sentSha);
        if (r.Ok && sentSha != null && string.Equals(sentSha, r.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            CountDone(size);
            Db.EnqueueUpdate(new FileUpdate(Id, r.FileId, FileStatus.Done, 0, r.Sha256, null, null, null, null, r.Target));
        }
        else
        {
            string err = r.Ok ? "Hash SHA-256 divergente." : r.Error ?? "Erro desconhecido no notebook.";
            CountFailed(size);
            Db.EnqueueUpdate(new FileUpdate(Id, r.FileId, FileStatus.Failed, 1, null, err, r.Ok ? FileErrorKind.HashMismatch : FileErrorKind.DestinationError, null, null, r.Target));
        }
    }

    public override Task HandleChunkAsync(Frame frame) => Task.CompletedTask; // a restauração não recebe dados

    private void Finish()
    {
        lock (Sync)
        {
            if (Status != JobStatus.Transferring) return;
            SetStatus(JobStatus.Verifying);
        }
        RecountFromDb();
        lock (Sync)
        {
            CurrentFile = "";
            Row.Finished = DateTime.UtcNow;
            SetStatus(FailedFiles > 0 ? JobStatus.CompletedWithIssues : JobStatus.Completed);
        }
        Log($"Restauração {(FailedFiles > 0 ? "concluída com pendências" : "concluída")}: {Fmt.Number(DoneFiles)} restaurados, {Fmt.Number(SkippedFiles)} ignorados, {Fmt.Number(FailedFiles)} com erro — {Fmt.Bytes(DoneBytes)} em {Fmt.DurationLong(Elapsed)}.",
            FailedFiles > 0 ? 1 : 0);
        WriteReports();
        _ = Machine.Session?.SendAsync(BuildClientStatus());
    }

    public void WriteReports()
    {
        try
        {
            ReportPath = ReportGenerator.WriteRestoreReport(Mgr, this);
        }
        catch (Exception ex)
        {
            Log("Falha ao gerar o relatório: " + ex.Message, 2);
        }
    }

    private void StopRun()
    {
        try { _runCts?.Cancel(); } catch { }
        _preparedTcs?.TrySetCanceled();
        _completedTcs?.TrySetCanceled();
    }

    public override bool Pause()
    {
        lock (Sync)
        {
            if (Status is not (JobStatus.Transferring or JobStatus.Queued or JobStatus.Interrupted or JobStatus.WaitingSpace)) return false;
            if (Status == JobStatus.Transferring) _ = Machine.Session?.SendAsync(new AbortJobMsg { JobId = Id, Reason = "Pausado pelo técnico" });
            StopRun();
            SetStatus(JobStatus.Paused);
        }
        Log("Restauração pausada pelo técnico.");
        return true;
    }

    public override bool Resume()
    {
        lock (Sync)
        {
            if (Status is not (JobStatus.Paused or JobStatus.Interrupted or JobStatus.WaitingSpace or JobStatus.Failed)) return false;
            if (!Row.ScanComplete)
            {
                Prepare();
                return true;
            }
            Machine.QueuedAt = DateTime.UtcNow;
            SetStatus(JobStatus.Queued);
        }
        Log("Restauração retomada — aguardando vaga.");
        return true;
    }

    public override bool Cancel()
    {
        lock (Sync)
        {
            if (StatusText.IsTerminal(Status)) return false;
            if (Status == JobStatus.Transferring) _ = Machine.Session?.SendAsync(new AbortJobMsg { JobId = Id, Reason = "Cancelado pelo técnico" });
            StopRun();
            SetStatus(JobStatus.Cancelled);
        }
        Log("Restauração cancelada pelo técnico.", 1);
        _ = Task.Run(() =>
        {
            RecountFromDb();
            WriteReports();
        });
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
        Log($"{n} arquivo(s) com erro serão restaurados novamente.");
        return true;
    }

    public override void OnDisconnected()
    {
        lock (Sync)
        {
            StopRun();
            if (Status == JobStatus.Transferring)
            {
                SetStatus(JobStatus.Interrupted);
            }
            else return;
        }
        foreach (var id in _awaiting.Keys.ToList()) _awaiting.TryRemove(id, out _);
        Log("Notebook desconectado — a restauração continuará quando ele reconectar.", 1);
    }

    public override void OnConnected()
    {
        if (Status == JobStatus.Interrupted && Mgr.Settings.AutoResume && Row.ScanComplete)
        {
            Log("Notebook reconectado — retomando a restauração.");
            Resume();
        }
    }

    public override void OnServerRestart()
    {
        lock (Sync)
        {
            if (Status is JobStatus.Transferring or JobStatus.Queued or JobStatus.Verifying or JobStatus.WaitingSpace)
            {
                Row.Status = JobStatus.Interrupted;
                SaveRow();
            }
            else if (Status == JobStatus.Scanning)
            {
                Row.ScanComplete = false;
                Row.Status = JobStatus.Interrupted;
                SaveRow();
            }
        }
    }

    public override ClientStatusMsg BuildClientStatus() => Status switch
    {
        JobStatus.Scanning => new ClientStatusMsg { Operation = "Preparando restauração", Detail = "O servidor está listando os arquivos do backup." },
        JobStatus.Queued => new ClientStatusMsg { Operation = "Restauração na fila do servidor", Detail = "Aguardando vaga." },
        JobStatus.Transferring => new ClientStatusMsg
        {
            Operation = "Recebendo arquivos do servidor",
            Detail = $"{Fmt.Number(ProcessedFiles)} de {Fmt.Number(TotalFiles)} arquivos — {Fmt.Bytes(ProcessedBytes)} de {Fmt.Bytes(TotalBytes)} — {Fmt.Speed(Speed.Current)}",
            Percent = Percent,
        },
        JobStatus.Completed => new ClientStatusMsg { Operation = "Restauração concluída", Detail = $"{Fmt.Number(DoneFiles)} arquivos restaurados.", Percent = 100 },
        JobStatus.CompletedWithIssues => new ClientStatusMsg { Operation = "Restauração concluída com pendências", Detail = $"{Fmt.Number(FailedFiles)} arquivo(s) com erro.", Percent = 100 },
        JobStatus.Paused => new ClientStatusMsg { Operation = "Restauração pausada", Detail = "" },
        JobStatus.Cancelled => new ClientStatusMsg { Operation = "Restauração cancelada", Detail = "" },
        _ => new ClientStatusMsg { Operation = "Aguardando comandos do servidor", Detail = "" },
    };
}
