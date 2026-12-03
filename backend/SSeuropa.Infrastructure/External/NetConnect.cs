using System.Net;
using System.Net.Sockets;

namespace SSeuropa.Infrastructure.External;

/// <summary>
/// Opens outgoing TCP connections IPv4 first, with a short timeout per address.
///
/// Why: smtp.hostinger.com and the browser push services (fcm.googleapis.com, …) also publish IPv6
/// addresses. .NET tries a host's addresses one after another, IPv6 usually first; on a server whose IPv6
/// route is broken each attempt hangs until the operating system gives up (tens of seconds), so email and
/// pop-ups silently time out. Trying IPv4 first, and never waiting long on one address, avoids that.
/// </summary>
public static class NetConnect
{
    public static readonly TimeSpan PerAddressTimeout = TimeSpan.FromSeconds(8);

    public static async Task<Socket> ConnectAsync(string host, int port, CancellationToken ct)
    {
        var addresses = IPAddress.TryParse(host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, ct);
        if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);

        var ordered = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork)
            .Concat(addresses.Where(a => a.AddressFamily == AddressFamily.InterNetworkV6))
            .ToList();

        Exception? last = null;
        foreach (var address in ordered)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(PerAddressTimeout);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), attempt.Token);
                return socket;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                socket.Dispose();
                last = ex is OperationCanceledException
                    ? new TimeoutException($"Connecting to {host} ({address}) port {port} timed out.")
                    : ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw last ?? new SocketException((int)SocketError.HostUnreachable);
    }

    /// <summary>HttpClient handler that connects with <see cref="ConnectAsync"/> (IPv4 first).</summary>
    public static SocketsHttpHandler CreateHttpHandler() => new()
    {
        ConnectTimeout = TimeSpan.FromSeconds(20),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectCallback = async (context, ct) =>
        {
            var socket = await ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        },
    };
}
