using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace BackupEscola.Shared.Protocol;

/// <summary>Descoberta automática do servidor por UDP broadcast.</summary>
public static class Discovery
{
    public sealed record ServerAnnouncement(IPEndPoint Endpoint, string ServerName);

    /// <summary>Responde às solicitações de descoberta até o cancelamento (executado no servidor).</summary>
    public static async Task RunResponderAsync(int discoveryPort, int tcpPort, string serverName, CancellationToken ct, Action<string>? log = null)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, discoveryPort));
        udp.EnableBroadcast = true;
        byte[] response = Encoding.UTF8.GetBytes($"{ProtocolInfo.DiscoveryResponsePrefix}|{tcpPort}|{serverName}");
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try
            {
                r = await udp.ReceiveAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException ex)
            {
                log?.Invoke("Descoberta: " + ex.Message);
                continue;
            }

            string text = Encoding.UTF8.GetString(r.Buffer);
            if (text != ProtocolInfo.DiscoveryRequest) continue;
            try
            {
                await udp.SendAsync(response, r.RemoteEndPoint, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log?.Invoke("Descoberta: " + ex.Message);
            }
        }
    }

    /// <summary>Envia broadcast em todas as interfaces e aguarda a primeira resposta.</summary>
    public static async Task<ServerAnnouncement?> FindServerAsync(int discoveryPort, TimeSpan timeout, CancellationToken ct)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.EnableBroadcast = true;
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
        byte[] req = Encoding.UTF8.GetBytes(ProtocolInfo.DiscoveryRequest);

        foreach (var target in GetBroadcastAddresses())
        {
            try
            {
                await udp.SendAsync(req, new IPEndPoint(target, discoveryPort), ct).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                // interface sem rota; ignora
            }
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            while (true)
            {
                var r = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                string text = Encoding.UTF8.GetString(r.Buffer);
                var parts = text.Split('|');
                if (parts.Length >= 2 && parts[0] == ProtocolInfo.DiscoveryResponsePrefix && int.TryParse(parts[1], out int port))
                {
                    return new ServerAnnouncement(new IPEndPoint(r.RemoteEndPoint.Address, port), parts.Length > 2 ? parts[2] : "");
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public static IEnumerable<IPAddress> GetBroadcastAddresses()
    {
        var set = new HashSet<IPAddress> { IPAddress.Broadcast, IPAddress.Loopback };
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                    byte[] ip = ua.Address.GetAddressBytes();
                    byte[] mask = ua.IPv4Mask.GetAddressBytes();
                    if (mask.All(b => b == 0)) continue;
                    var bc = new byte[4];
                    for (int i = 0; i < 4; i++) bc[i] = (byte)(ip[i] | ~mask[i]);
                    set.Add(new IPAddress(bc));
                }
            }
        }
        catch
        {
            // sem acesso às interfaces; usa apenas 255.255.255.255
        }
        return set;
    }

    public static List<string> GetLocalIPv4Addresses()
    {
        var list = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        list.Add(ua.Address.ToString());
                }
            }
        }
        catch
        {
        }
        return list.Distinct().ToList();
    }
}
