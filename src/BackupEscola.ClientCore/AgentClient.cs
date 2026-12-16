using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Protocol;

namespace BackupEscola.ClientCore;

public sealed class AgentStatus
{
    public bool Connected { get; init; }
    public string Connection { get; init; } = "";
    public string Operation { get; init; } = "";
    public string Detail { get; init; } = "";
    /// <summary>0–100 ou -1 (indeterminado).</summary>
    public double Percent { get; init; } = -1;
}

/// <summary>
/// Agente do notebook: encontra o servidor, conecta, informa os dados do equipamento e executa
/// os comandos recebidos (varredura, envio de arquivos, listagem de pastas, restauração).
/// Nunca inicia um backup por conta própria.
/// </summary>
public sealed class AgentClient
{
    private readonly IClientEnvironment _env;
    private readonly int _discoveryPort;
    private readonly int _defaultTcpPort;
    private readonly object _lock = new();
    private readonly Dictionary<long, int> _abortGen = new();
    private readonly Dictionary<long, CancellationTokenSource> _scanCts = new();
    private CancellationTokenSource? _sessionCts;
    private string? _manualServer;
    private RestoreSession? _restore;
    private string _connText = "";
    private bool _connected;
    private string _operation = "Aguardando";
    private string _detail = "";
    private double _percent = -1;
    private long _lastActivityTicks = DateTime.UtcNow.Ticks;
    private bool _shadowInUse;

    public AgentClient(IClientEnvironment env, string? manualServer = null,
        int discoveryPort = ProtocolInfo.DefaultDiscoveryPort, int defaultTcpPort = ProtocolInfo.DefaultTcpPort)
    {
        _env = env;
        _manualServer = string.IsNullOrWhiteSpace(manualServer) ? null : manualServer.Trim();
        _discoveryPort = discoveryPort;
        _defaultTcpPort = defaultTcpPort;
    }

    public event Action<AgentStatus>? StatusChanged;
    public event Action<string>? Log;

    /// <summary>IP (ou IP:porta) informado manualmente. Null = descoberta automática.</summary>
    public string? ManualServer
    {
        get { lock (_lock) return _manualServer; }
        set
        {
            lock (_lock) _manualServer = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            Reconnect();
        }
    }

    public bool IsConnected => _connected;

    /// <summary>Encerra a sessão atual e força uma nova conexão.</summary>
    public void Reconnect()
    {
        try { _sessionCts?.Cancel(); } catch { }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        int failures = 0;
        while (!ct.IsCancellationRequested)
        {
            using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _sessionCts = sessionCts;
            try
            {
                IPEndPoint? ep = await ResolveServerAsync(sessionCts.Token).ConfigureAwait(false);
                if (ep == null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), sessionCts.Token).ConfigureAwait(false);
                    continue;
                }
                SetConnection(false, $"Conectando a {ep}...");
                using var conn = await FramedConnection.ConnectAsync(ep, TimeSpan.FromSeconds(6), sessionCts.Token).ConfigureAwait(false);
                failures = 0;
                await RunSessionAsync(conn, ep, sessionCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                // reconexão solicitada
            }
            catch (Exception ex)
            {
                failures++;
                if (_connected) LogMsg("Conexão perdida: " + Friendly(ex));
                SetConnection(false, "Sem conexão: " + Friendly(ex));
            }
            finally
            {
                CleanupSession();
            }

            if (ct.IsCancellationRequested) break;
            SetConnection(false, "Reconectando...");
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(2 + failures, 8)), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
        SetConnection(false, "Encerrado");
    }

    private async Task<IPEndPoint?> ResolveServerAsync(CancellationToken ct)
    {
        string? manual = ManualServer;
        if (manual != null)
        {
            string host = manual;
            int port = _defaultTcpPort;
            int colon = manual.LastIndexOf(':');
            if (colon > 0 && int.TryParse(manual[(colon + 1)..], out int p))
            {
                host = manual[..colon];
                port = p;
            }
            if (IPAddress.TryParse(host, out var ip)) return new IPEndPoint(ip, port);
            SetConnection(false, $"Resolvendo {host}...");
            var addrs = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
            var v4 = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addrs.FirstOrDefault();
            return v4 == null ? null : new IPEndPoint(v4, port);
        }
        SetConnection(false, "Procurando o servidor na rede local...");
        var ann = await Discovery.FindServerAsync(_discoveryPort, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
        return ann?.Endpoint;
    }

    private async Task RunSessionAsync(FramedConnection conn, IPEndPoint ep, CancellationToken ct)
    {
        SetConnection(false, $"Conectado a {ep}, enviando identificação...");
        MachineInfo info = await Task.Run(() => _env.CollectInfo(), ct).ConfigureAwait(false);
        await conn.SendAsync(new HelloMsg { Info = info }, ct: ct).ConfigureAwait(false);

        var channel = Channel.CreateUnbounded<(SendFilesMsg Msg, int Gen)>(new UnboundedChannelOptions { SingleReader = true });
        var senderTask = Task.Run(() => SenderLoopAsync(conn, channel.Reader, ct), ct);
        var watchdog = Task.Run(() => WatchdogAsync(conn, ct), ct);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                using var frame = await conn.ReceiveAsync(ct).ConfigureAwait(false);
                if (frame.Type == FrameType.Chunk)
                {
                    if (_restore != null)
                    {
                        var err = await _restore.OnChunkAsync(frame.ChunkFileId, frame.ChunkData).ConfigureAwait(false);
                        if (err != null) await conn.SendAsync(err, ct: ct).ConfigureAwait(false);
                    }
                    Touch();
                    continue;
                }

                var msg = frame.ParseMessage();
                await HandleMessageAsync(conn, msg, channel.Writer, info, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            channel.Writer.TryComplete();
            try { conn.Dispose(); } catch { }
            try { await senderTask.ConfigureAwait(false); } catch { }
            try { await watchdog.ConfigureAwait(false); } catch { }
        }
    }

    private async Task HandleMessageAsync(FramedConnection conn, Message msg, ChannelWriter<(SendFilesMsg, int)> sendQueue, MachineInfo info, CancellationToken ct)
    {
        switch (msg)
        {
            case WelcomeMsg w:
                if (!w.Accepted)
                {
                    SetConnection(false, "Recusado pelo servidor: " + w.Reason);
                    await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                    throw new OperationCanceledException();
                }
                SetConnection(true, $"Conectado ao servidor {w.ServerName} ({conn.RemoteEndPoint})");
                SetOperation("Aguardando comandos do servidor", "O técnico pode deixar este notebook — tudo é controlado pelo servidor.", -1);
                break;

            case PingMsg p:
                await conn.SendAsync(new PongMsg { Ticks = p.Ticks }, ct: ct).ConfigureAwait(false);
                break;

            case RefreshInfoMsg:
                _ = Task.Run(async () =>
                {
                    var newInfo = _env.CollectInfo();
                    await conn.SendAsync(new InfoUpdateMsg { Info = newInfo }, ct: ct).ConfigureAwait(false);
                }, ct);
                break;

            case ListDirMsg l:
                _ = Task.Run(async () =>
                {
                    var reply = ListDirectory(l);
                    await conn.SendAsync(reply, ct: ct).ConfigureAwait(false);
                }, ct);
                break;

            case StartScanMsg s:
                StartScan(conn, s, ct);
                break;

            case SendFilesMsg sf:
                int gen;
                lock (_lock) gen = _abortGen.GetValueOrDefault(sf.JobId);
                await sendQueue.WriteAsync((sf, gen), ct).ConfigureAwait(false);
                break;

            case AbortJobMsg a:
                lock (_lock)
                {
                    _abortGen[a.JobId] = _abortGen.GetValueOrDefault(a.JobId) + 1;
                    if (_scanCts.Remove(a.JobId, out var cts)) cts.Cancel();
                }
                if (_restore != null && _restore.JobId == a.JobId)
                {
                    _restore.Dispose();
                    _restore = null;
                }
                SetOperation("Operação interrompida pelo servidor", a.Reason, -1);
                _env.KeepAwake(false);
                break;

            case ClientStatusMsg cs:
                SetOperation(cs.Operation, cs.Detail, cs.Percent);
                break;

            case RestoreBeginMsg rb:
                _restore?.Dispose();
                _restore = new RestoreSession(rb.JobId, rb.Options, _env, LogMsg);
                _env.KeepAwake(true);
                SetOperation("Restaurando arquivos", "", -1);
                break;

            case RestorePrepareMsg rp:
                if (_restore == null || _restore.JobId != rp.JobId)
                {
                    await conn.SendAsync(new RestorePreparedMsg
                    {
                        JobId = rp.JobId,
                        BatchId = rp.BatchId,
                        Decisions = rp.Items.Select(i => new RestoreDecision { Id = i.Id, Reason = "Restauração não iniciada." }).ToList(),
                    }, ct: ct).ConfigureAwait(false);
                    break;
                }
                var prepared = await Task.Run(() => _restore.Prepare(rp), ct).ConfigureAwait(false);
                await conn.SendAsync(prepared, ct: ct).ConfigureAwait(false);
                break;

            case FileBeginMsg fb when _restore != null:
                var r1 = _restore.OnBegin(fb);
                if (r1 != null) await conn.SendAsync(r1, ct: ct).ConfigureAwait(false);
                else SetOperation("Restaurando arquivos", _restore.CurrentFile ?? "", -2);
                break;

            case FileEndMsg fe when _restore != null:
                var r2 = _restore.OnEnd(fe);
                if (r2 != null) await conn.SendAsync(r2, ct: ct).ConfigureAwait(false);
                break;

            case FileErrorMsg fer when _restore != null:
                _restore.OnError(fer);
                break;

            case RestoreEndMsg re:
                var notes = _restore?.Finish() ?? new List<string>();
                _restore = null;
                await conn.SendAsync(new RestoreCompletedMsg { JobId = re.JobId, Notes = notes }, ct: ct).ConfigureAwait(false);
                foreach (var n in notes) LogMsg(n);
                SetOperation("Restauração concluída", "Aguardando novos comandos do servidor.", 100);
                _env.KeepAwake(false);
                break;
        }
    }

    private void StartScan(FramedConnection conn, StartScanMsg s, CancellationToken sessionCt)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(sessionCt);
        lock (_lock)
        {
            if (_scanCts.Remove(s.JobId, out var old)) old.Cancel();
            _scanCts[s.JobId] = cts;
        }
        _ = Task.Run(async () =>
        {
            _env.KeepAwake(true);
            SetOperation("Analisando arquivos", "Localizando pastas dos usuários...", -1);
            try
            {
                var scanner = new Scanner(_env, s.Plan,
                    batch => conn.SendAsync(new ScanBatchMsg { JobId = s.JobId, Entries = batch }, flush: false, cts.Token),
                    (files, bytes, path) =>
                    {
                        SetOperation("Analisando arquivos", $"{files:N0} arquivos encontrados — {path}", -1);
                        _ = conn.SendAsync(new ScanProgressMsg { JobId = s.JobId, Files = files, Bytes = bytes, CurrentPath = path }, ct: cts.Token);
                    },
                    cts.Token);
                var done = await Task.Run(() => scanner.RunAsync(s.JobId), cts.Token).ConfigureAwait(false);
                await conn.SendAsync(done, ct: cts.Token).ConfigureAwait(false);
                SetOperation("Análise concluída", $"{done.Stats.Files:N0} arquivos. Aguardando o servidor iniciar a transferência.", -1);
            }
            catch (OperationCanceledException)
            {
                // abortado
            }
            catch (Exception ex)
            {
                LogMsg("Falha na análise: " + ex.Message);
                try
                {
                    await conn.SendAsync(new ScanFailedMsg { JobId = s.JobId, Error = ex.Message }, ct: sessionCt).ConfigureAwait(false);
                }
                catch
                {
                }
            }
            finally
            {
                lock (_lock)
                {
                    if (_scanCts.TryGetValue(s.JobId, out var cur) && cur == cts) _scanCts.Remove(s.JobId);
                }
                cts.Dispose();
            }
        }, sessionCt);
    }

    private async Task SenderLoopAsync(FramedConnection conn, ChannelReader<(SendFilesMsg Msg, int Gen)> reader, CancellationToken ct)
    {
        try
        {
            await foreach (var (req, gen) in reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                _env.KeepAwake(true);
                bool aborted = false;
                foreach (var item in req.Items)
                {
                    if (CurrentGen(req.JobId) != gen)
                    {
                        aborted = true;
                        break;
                    }
                    Touch();
                    SetOperation("Enviando arquivos ao servidor", item.Path, -2);
                    try
                    {
                        var result = await SendOneAsync(conn, req.JobId, item, gen, ct).ConfigureAwait(false);
                        if (result.Aborted)
                        {
                            await conn.SendAsync(new FileErrorMsg { JobId = req.JobId, FileId = item.Id, Kind = FileErrorKind.Aborted, Error = "Interrompido" }, flush: false, ct).ConfigureAwait(false);
                            aborted = true;
                            break;
                        }
                    }
                    catch (Exception ex) when (!IsConnectionFailure(ex, conn, ct))
                    {
                        var (kind, text) = Classify(ex);
                        await conn.SendAsync(new FileErrorMsg { JobId = req.JobId, FileId = item.Id, Kind = kind, Error = text }, flush: false, ct).ConfigureAwait(false);
                    }
                }
                if (aborted) await conn.SendAsync(new BatchAbortedMsg { JobId = req.JobId }, ct: ct).ConfigureAwait(false);
                else await conn.SendAsync(new BatchDoneMsg { JobId = req.JobId, BatchId = req.BatchId }, ct: ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            LogMsg("Envio interrompido: " + Friendly(ex));
            try { conn.Dispose(); } catch { }
        }
    }

    private async Task<SendResult> SendOneAsync(FramedConnection conn, long jobId, FileRequest item, int gen, CancellationToken ct)
    {
        var fi = new FileInfo(item.Path);
        if (!fi.Exists) throw new FileNotFoundException("Arquivo não encontrado (foi removido ou renomeado).", item.Path);
        const FileAttributes cloud = FileAttributes.Offline | (FileAttributes)0x00040000 | (FileAttributes)0x00400000;
        if ((fi.Attributes & cloud) != 0) throw new CloudOnlyException();

        Func<bool> abort = () => CurrentGen(jobId) != gen || ct.IsCancellationRequested;
        try
        {
            return await FileSender.SendAsync(conn, jobId, item.Id, item.Path, item.Offset, null, abort, null, false, ct).ConfigureAwait(false);
        }
        catch (IOException ex) when (IsLockViolation(ex) && !conn.IsDisposed)
        {
            string? shadow = await Task.Run(() => _env.GetShadowCopyPath(item.Path), ct).ConfigureAwait(false);
            if (shadow == null || !File.Exists(shadow))
                throw new IOException("Arquivo em uso por outro programa (feche o programa e use \"Repetir arquivos com erro\").", ex);
            _shadowInUse = true;
            return await FileSender.SendAsync(conn, jobId, item.Id, shadow, item.Offset, null, abort, null, true, ct).ConfigureAwait(false);
        }
    }

    private sealed class CloudOnlyException() : IOException("Arquivo disponível somente na nuvem (OneDrive).");

    private async Task WatchdogAsync(FramedConnection conn, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                if (DateTime.UtcNow - conn.LastReceiveUtc > ProtocolInfo.DeadTimeout)
                {
                    LogMsg("Servidor não responde; reconectando.");
                    conn.Dispose();
                    return;
                }
                if (_shadowInUse && DateTime.UtcNow - new DateTime(Interlocked.Read(ref _lastActivityTicks), DateTimeKind.Utc) > TimeSpan.FromSeconds(90))
                {
                    _shadowInUse = false;
                    _env.ReleaseShadowCopies();
                    _env.KeepAwake(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private DirListingMsg ListDirectory(ListDirMsg l)
    {
        var reply = new DirListingMsg { RequestId = l.RequestId, Path = l.Path };
        try
        {
            if (string.IsNullOrEmpty(l.Path))
            {
                foreach (var u in _env.GetUsers(includePublic: true))
                    reply.Entries.Add(new DirEntry { Name = u.IsPublic ? "Público (todos os usuários)" : u.Name, Path = u.ProfilePath, IsDir = true, Tag = "Usuário" });
                foreach (var d in _env.GetDisks())
                    reply.Entries.Add(new DirEntry
                    {
                        Name = $"{d.Name} {d.Label}".Trim(),
                        Path = d.Name,
                        IsDir = true,
                        Tag = "Disco",
                        Size = d.UsedBytes,
                    });
                return reply;
            }

            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
            foreach (var d in new DirectoryInfo(l.Path).EnumerateDirectories("*", opts).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Take(5000))
            {
                try
                {
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0 && d.LinkTarget != null) continue;
                }
                catch
                {
                    continue;
                }
                reply.Entries.Add(new DirEntry { Name = d.Name, Path = d.FullName, IsDir = true });
            }
        }
        catch (Exception ex)
        {
            reply.Error = ex.Message;
        }
        return reply;
    }

    private int CurrentGen(long jobId)
    {
        lock (_lock) return _abortGen.GetValueOrDefault(jobId);
    }

    private void Touch() => Interlocked.Exchange(ref _lastActivityTicks, DateTime.UtcNow.Ticks);

    private void CleanupSession()
    {
        _connected = false;
        lock (_lock)
        {
            foreach (var c in _scanCts.Values)
            {
                try { c.Cancel(); } catch { }
            }
            _scanCts.Clear();
        }
        _restore?.Dispose();
        _restore = null;
        if (_shadowInUse)
        {
            _shadowInUse = false;
            _env.ReleaseShadowCopies();
        }
        _env.KeepAwake(false);
    }

    private static bool IsConnectionFailure(Exception ex, FramedConnection conn, CancellationToken ct) =>
        ct.IsCancellationRequested || conn.IsDisposed || ex is OperationCanceledException or ObjectDisposedException ||
        ex is SocketException || ex.InnerException is SocketException;

    private static bool IsLockViolation(IOException ex)
    {
        int code = ex.HResult & 0xFFFF;
        return code == 32 || code == 33; // ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION
    }

    public static (FileErrorKind, string) Classify(Exception ex) => ex switch
    {
        CloudOnlyException => (FileErrorKind.CloudOnly, ex.Message),
        FileNotFoundException or DirectoryNotFoundException => (FileErrorKind.NotFound, "Arquivo não encontrado (removido ou renomeado)."),
        UnauthorizedAccessException => (FileErrorKind.AccessDenied, "Acesso negado. Execute o Cliente como administrador."),
        IOException io when IsLockViolation(io) || io.InnerException is IOException inner && IsLockViolation(inner) =>
            (FileErrorKind.Locked, "Arquivo em uso por outro programa (feche o programa e use \"Repetir arquivos com erro\")."),
        IOException io when (io.HResult & 0xFFFF) is 0x17C or 0x186 or 0x187 or 0x188 => (FileErrorKind.CloudOnly, "Arquivo do OneDrive indisponível offline."),
        _ => (FileErrorKind.IoError, ex.Message),
    };

    private static string Friendly(Exception ex) => ex switch
    {
        SocketException se when se.SocketErrorCode == SocketError.ConnectionRefused => "servidor recusou a conexão (o Servidor.exe está aberto?)",
        SocketException se when se.SocketErrorCode == SocketError.TimedOut => "tempo esgotado (verifique o firewall)",
        SocketException se => se.Message,
        EndOfStreamException => "o servidor encerrou a conexão",
        IOException { InnerException: SocketException se } => se.Message,
        _ => ex.Message,
    };

    private void SetConnection(bool connected, string text)
    {
        _connected = connected;
        _connText = text;
        Raise();
    }

    private void SetOperation(string op, string detail, double percent)
    {
        _operation = op;
        _detail = detail;
        if (percent != -2) _percent = percent;
        Raise();
    }

    private void Raise() =>
        StatusChanged?.Invoke(new AgentStatus { Connected = _connected, Connection = _connText, Operation = _operation, Detail = _detail, Percent = _percent });

    private void LogMsg(string m) => Log?.Invoke(m);
}
