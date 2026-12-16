using System.Collections.Concurrent;
using BackupEscola.Shared.Protocol;

namespace BackupEscola.ServerCore;

/// <summary>Sessão de um notebook conectado: laço de recepção, envio de comandos e pedidos de listagem de pastas.</summary>
public sealed class ClientSession
{
    private readonly JobManager _mgr;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<DirListingMsg>> _dirRequests = new();
    private long _nextRequest;
    private int _closed;

    public ClientSession(FramedConnection conn, JobManager mgr)
    {
        Conn = conn;
        _mgr = mgr;
    }

    public FramedConnection Conn { get; }
    public MachineState? Machine { get; private set; }
    public bool IsClosed => Volatile.Read(ref _closed) != 0 || Conn.IsDisposed;
    public string RemoteIp => Conn.RemoteEndPoint?.Address.ToString() ?? "";

    public async Task RunAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            // A primeira mensagem deve ser Hello (em até 30 s).
            using var helloCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            helloCts.CancelAfter(TimeSpan.FromSeconds(30));
            HelloMsg hello;
            using (var first = await Conn.ReceiveAsync(helloCts.Token).ConfigureAwait(false))
            {
                if (first.Type != FrameType.Json || first.ParseMessage() is not HelloMsg h) return;
                hello = h;
            }
            if (hello.ProtocolVersion != ProtocolInfo.Version)
            {
                await Conn.SendAsync(new WelcomeMsg { Accepted = false, Reason = $"Versão do cliente incompatível (protocolo {hello.ProtocolVersion}; servidor usa {ProtocolInfo.Version})." }).ConfigureAwait(false);
                return;
            }
            if (string.IsNullOrWhiteSpace(hello.Info.MachineId)) hello.Info.MachineId = hello.Info.ComputerName;

            Machine = _mgr.RegisterSession(this, hello.Info);
            await Conn.SendAsync(new WelcomeMsg { ServerName = _mgr.Settings.ServerName, ServerVersion = typeof(ClientSession).Assembly.GetName().Version?.ToString(3) ?? "" }).ConfigureAwait(false);
            _mgr.AfterWelcome(this);

            var ping = Task.Run(() => PingLoopAsync(cts.Token), cts.Token);
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    using var frame = await Conn.ReceiveAsync(cts.Token).ConfigureAwait(false);
                    if (frame.Type == FrameType.Chunk)
                    {
                        await _mgr.RouteChunkAsync(this, frame).ConfigureAwait(false);
                        continue;
                    }
                    var msg = frame.ParseMessage();
                    switch (msg)
                    {
                        case PongMsg:
                            break;
                        case DirListingMsg dl:
                            if (_dirRequests.TryRemove(dl.RequestId, out var tcs)) tcs.TrySetResult(dl);
                            break;
                        default:
                            await _mgr.RouteMessageAsync(this, msg).ConfigureAwait(false);
                            break;
                    }
                }
            }
            finally
            {
                cts.Cancel();
                try { await ping.ConfigureAwait(false); } catch { }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or System.Net.Sockets.SocketException or ObjectDisposedException or InvalidDataException or System.Text.Json.JsonException)
        {
            if (Machine != null) _mgr.LogInfo($"{Machine.ComputerName}: conexão encerrada ({ex.Message}).");
        }
        finally
        {
            Close();
            foreach (var t in _dirRequests.Values) t.TrySetCanceled();
            _dirRequests.Clear();
            if (Machine != null) _mgr.SessionClosed(this);
        }
    }

    private async Task PingLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(ProtocolInfo.PingInterval, ct).ConfigureAwait(false);
                if (DateTime.UtcNow - Conn.LastReceiveUtc > ProtocolInfo.DeadTimeout)
                {
                    _mgr.LogInfo($"{Machine?.ComputerName}: sem resposta há {ProtocolInfo.DeadTimeout.TotalSeconds:0} s; conexão encerrada.");
                    Close();
                    return;
                }
                await SendAsync(new PingMsg { Ticks = DateTime.UtcNow.Ticks }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Envia uma mensagem; em caso de falha de rede, encerra a sessão.</summary>
    public async Task<bool> SendAsync(Message msg, bool flush = true)
    {
        if (IsClosed) return false;
        try
        {
            await Conn.SendAsync(msg, flush).ConfigureAwait(false);
            return true;
        }
        catch
        {
            Close();
            return false;
        }
    }

    public async Task<DirListingMsg> ListDirAsync(string path, TimeSpan timeout)
    {
        long id = Interlocked.Increment(ref _nextRequest);
        var tcs = new TaskCompletionSource<DirListingMsg>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dirRequests[id] = tcs;
        if (!await SendAsync(new ListDirMsg { RequestId = id, Path = path }).ConfigureAwait(false))
        {
            _dirRequests.TryRemove(id, out _);
            return new DirListingMsg { Path = path, Error = "Notebook desconectado." };
        }
        var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout)).ConfigureAwait(false);
        if (done != tcs.Task)
        {
            _dirRequests.TryRemove(id, out _);
            return new DirListingMsg { Path = path, Error = "O notebook não respondeu a tempo." };
        }
        return await tcs.Task.ConfigureAwait(false);
    }

    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        Conn.Dispose();
    }
}
