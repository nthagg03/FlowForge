using System.Net;
using System.Net.Sockets;

namespace FlowForge.Services.ExecutionEngine;

public sealed class SsrfBlockedException : Exception
{
    public SsrfBlockedException()
        : base(SsrfProtection.BlockedMessage)
    {
    }
}

public static class SsrfProtection
{
    public const string BlockedMessage = "Target address is not allowed.";

    public static async ValueTask<Stream> ConnectCallbackAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host.Trim('[', ']');
        var port = context.DnsEndPoint.Port;

        IPAddress[] addresses;
        if (IPAddress.TryParse(host, out var literalIp))
        {
            addresses = [literalIp];
        }
        else
        {
            addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
        }

        if (addresses.Length == 0)
        {
            throw new HttpRequestException("Could not resolve target host.");
        }

        var allowedAddresses = addresses.Where(ip => !IsBlockedAddress(ip)).ToArray();
        if (allowedAddresses.Length == 0)
        {
            throw new SsrfBlockedException();
        }

        foreach (var address in allowedAddresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };

            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw new HttpRequestException("Failed to connect to target host.");
    }

    public static bool IsBlockedAddress(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv4MappedToIPv6)
            {
                return IsBlockedAddress(address.MapToIPv4());
            }

            if (IPAddress.IsLoopback(address) ||
                address.Equals(IPAddress.IPv6Any) ||
                address.IsIPv6LinkLocal ||
                address.IsIPv6Multicast ||
                address.IsIPv6SiteLocal)
            {
                return true;
            }

            var v6Bytes = address.GetAddressBytes();
            // IPv6 Unique Local Address (fc00::/7)
            if ((v6Bytes[0] & 0xFE) == 0xFC)
            {
                return true;
            }

            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();

            return bytes[0] switch
            {
                0 => true,                                            // 0.0.0.0/8 (unspecified / current network)
                10 => true,                                           // 10.0.0.0/8 (private)
                100 when (bytes[1] & 0xC0) == 64 => true,             // 100.64.0.0/10 (CGNAT)
                127 => true,                                          // 127.0.0.0/8 (loopback)
                169 when bytes[1] == 254 => true,                     // 169.254.0.0/16 (link-local & cloud metadata)
                172 when (bytes[1] & 0xF0) == 16 => true,             // 172.16.0.0/12 (private)
                192 when bytes[1] == 168 => true,                     // 192.168.0.0/16 (private)
                >= 224 => true,                                       // 224.0.0.0/4 (multicast) & 240.0.0.0/4 (reserved/broadcast)
                _ => false
            };
        }

        // Fail closed for any unexpected address family.
        return true;
    }

    public static bool IsSsrfBlockedException(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SsrfBlockedException)
            {
                return true;
            }
        }

        return false;
    }
}
