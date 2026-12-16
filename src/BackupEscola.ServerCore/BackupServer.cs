using System.Net;
using System.Net.Sockets;
using BackupEscola.Shared.Protocol;

namespace BackupEscola.ServerCore;

/// <summary>Escuta TCP (conexões dos notebooks) e responde à descoberta UDP.</summary>
public sealed class BackupServer : IAsyncDisposable
{
    private readonly JobManager _mgr;
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;
    private Task? _acceptTask;
    private Task? _discoveryTask;

    public BackupServer(JobManager mgr) => _mgr = mgr;

    public int Port { get; private set; }
    public string? StartError { get; private set; }

    public void Start(int tcpPort, int discoveryPort)
    {
        try
        {
            _listener = new TcpListener(IPAddress.Any, tcpPort);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, false);
            _listener.Start(100);
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        }
        catch (SocketException ex)
        {
            StartError = $"Não foi possível abrir a porta TCP {tcpPort}: {ex.Message}. Outro Servidor.exe já está aberto?";
            _mgr.LogInfo(StartError);
            return;
        }
        _acceptTask = Task.Run(AcceptLoopAsync);
        _discoveryTask = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    await Discovery.RunResponderAsync(discoveryPort, Port, _mgr.Settings.ServerName, _cts.Token, _mgr.LogInfo).ConfigureAwait(false);
                }
                catch (Exception ex) when (!_cts.IsCancellationRequested)
                {
                    _mgr.LogInfo($"Descoberta automática indisponível (porta UDP {discoveryPort}): {ex.Message}. Os notebooks podem informar o IP manualmente.");
                    try { await Task.Delay(TimeSpan.FromSeconds(30), _cts.Token).ConfigureAwait(false); } catch { }
                }
            }
        });
        _mgr.LogInfo($"Servidor aguardando conexões na porta TCP {Port} (descoberta UDP {discoveryPort}).");
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            Socket s;
            try
            {
                s = await _listener!.AcceptSocketAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _mgr.LogInfo("Falha ao aceitar conexão: " + ex.Message);
                continue;
            }
            var session = new ClientSession(new FramedConnection(s), _mgr);
            _ = Task.Run(() => session.RunAsync(_cts.Token));
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener?.Stop(); } catch { }
        if (_acceptTask != null) try { await _acceptTask.ConfigureAwait(false); } catch { }
        if (_discoveryTask != null) try { await _discoveryTask.ConfigureAwait(false); } catch { }
        _cts.Dispose();
    }
}
