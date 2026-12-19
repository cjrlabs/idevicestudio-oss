using System.Net;
using System.Net.Sockets;

namespace IDeviceStudio.Core.Net;

/// <summary>
/// Connects like browsers and curl do (RFC 8305): attempts on IPv6 and IPv4 start 250 ms apart and the
/// first connection wins. SocketsHttpHandler tries addresses one after another, so a broken IPv6 route
/// costs the full OS connect timeout (~21 s) before IPv4 is tried.
/// </summary>
public static class HappyEyeballs
{
    private static readonly TimeSpan s_stagger = TimeSpan.FromMilliseconds(250);

    /// <summary>A handler using <see cref="ConnectAsync"/>; connections are recycled every 5 minutes (DNS changes).</summary>
    public static SocketsHttpHandler CreateHandler() => new()
    {
        ConnectCallback = ConnectAsync,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var host = context.DnsEndPoint;
        var addresses = Interleave(await Dns.GetHostAddressesAsync(host.Host, cancellationToken).ConfigureAwait(false));
        if (addresses.Count == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        using var race = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new List<Task<Socket>>();
        Exception? lastError = null;
        var next = 0;
        while (next < addresses.Count || pending.Count > 0)
        {
            var startNext = next < addresses.Count;
            if (startNext)
            {
                pending.Add(ConnectOneAsync(addresses[next++], host.Port, race.Token));
            }

            // Wait for an attempt to finish, or for the stagger delay before the next address starts.
            var waitFor = new List<Task>(pending);
            if (next < addresses.Count)
            {
                waitFor.Add(Task.Delay(s_stagger, race.Token));
            }

            var done = await Task.WhenAny(waitFor).ConfigureAwait(false);
            if (done is not Task<Socket> attempt)
            {
                continue;
            }

            pending.Remove(attempt);
            if (attempt.IsCompletedSuccessfully)
            {
                await race.CancelAsync().ConfigureAwait(false);
                foreach (var loser in pending)
                {
                    _ = loser.ContinueWith(static t => t.Result.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
                }

                return new NetworkStream(attempt.Result, ownsSocket: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            lastError = attempt.Exception?.InnerException ?? lastError;
        }

        throw lastError ?? new SocketException((int)SocketError.HostUnreachable);
    }

    /// <summary>Alternates address families, keeping the resolver's preferred family first.</summary>
    internal static List<IPAddress> Interleave(IPAddress[] addresses)
    {
        if (addresses.Length == 0)
        {
            return [];
        }

        var first = addresses[0].AddressFamily;
        var preferred = new Queue<IPAddress>(addresses.Where(a => a.AddressFamily == first));
        var other = new Queue<IPAddress>(addresses.Where(a => a.AddressFamily != first));
        var result = new List<IPAddress>(addresses.Length);
        while (preferred.Count > 0 || other.Count > 0)
        {
            if (preferred.Count > 0)
            {
                result.Add(preferred.Dequeue());
            }

            if (other.Count > 0)
            {
                result.Add(other.Dequeue());
            }
        }

        return result;
    }

    private static async Task<Socket> ConnectOneAsync(IPAddress address, int port, CancellationToken cancellationToken)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
