using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed record BranchProbeResult(string Status, long? Milliseconds);

internal interface ITrendyolGoBranchProbe
{
    Task<BranchProbeResult> CheckAsync(string host, int port, CancellationToken token);
}

internal sealed class TrendyolGoBranchProbe : ITrendyolGoBranchProbe
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public async Task<BranchProbeResult> CheckAsync(string host, int port, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(Timeout);
        var ct = deadline.Token;
        try
        {
            if (!IPAddress.TryParse(host, out var address))
            {
                if (Uri.CheckHostName(host) != UriHostNameType.Dns) return new("Invalid", null);
                var addresses = await Dns.GetHostAddressesAsync(host, ct);
                address = addresses.FirstOrDefault(IsPrivate);
            }
            if (address is null || !IsPrivate(address)) return new("Invalid", null);

            if (port == 0)
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(address, Timeout, cancellationToken: ct);
                return reply.Status switch
                {
                    IPStatus.Success => new("Ok", reply.RoundtripTime),
                    IPStatus.TimedOut => new("Timeout", null),
                    _ => new("Unreachable", null)
                };
            }

            using var socket = new TcpClient(address.AddressFamily);
            var watch = Stopwatch.StartNew();
            await socket.ConnectAsync(address, port, ct);
            return new("Ok", watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new("Timeout", null); }
        catch (SocketException ex)
        {
            return new(ex.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => "Refused",
                SocketError.TimedOut => "Timeout",
                SocketError.HostNotFound or SocketError.NoData => "DnsError",
                _ => "Unreachable"
            }, null);
        }
        catch (Exception ex) when (ex is PingException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            return new("Unavailable", null);
        }
    }

    internal static bool IsPrivate(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var bytes = ip.GetAddressBytes();
        if (bytes.Length == 16) return (bytes[0] & 0xfe) == 0xfc;
        return bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 ||
            bytes[0] == 192 && bytes[1] == 168;
    }
}
