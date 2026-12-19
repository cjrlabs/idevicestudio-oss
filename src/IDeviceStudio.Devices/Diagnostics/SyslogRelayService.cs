using System.Runtime.CompilerServices;
using System.Threading.Channels;
using IDeviceStudio.Core.Diagnostics;
using IDeviceStudio.Devices.Management;
using IDeviceStudio.Native;

namespace IDeviceStudio.Devices.Diagnostics;

/// <summary>Live device log via com.apple.syslog_relay, read on a dedicated thread.</summary>
public sealed class SyslogRelayService : ISyslogService
{
    /// <summary>Between UI batches; keeps a fast log from flooding the dispatcher.</summary>
    private static readonly TimeSpan BatchInterval = TimeSpan.FromMilliseconds(100);

    private const int MaxBatch = 2000;
    private const int QueueCapacity = 20_000;
    private const uint ReceiveTimeoutMs = 250;

    public async IAsyncEnumerable<IReadOnlyList<SyslogEntry>> StreamAsync(
        string udid,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);

        // Bounded + DropOldest: a log burst costs old entries, never memory or a stuck reader.
        var channel = Channel.CreateBounded<SyslogEntry>(new BoundedChannelOptions(QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true,
        });

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pump = Task.Factory.StartNew(
            () => Pump(udid, channel.Writer, stop.Token),
            stop.Token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        try
        {
            // WaitToReadAsync throws the pump's exception once the queue is drained.
            while (await channel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var batch = new List<SyslogEntry>();
                while (batch.Count < MaxBatch && channel.Reader.TryRead(out var entry))
                {
                    batch.Add(entry);
                }

                if (batch.Count > 0)
                {
                    yield return batch;
                }

                await Task.Delay(BatchInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            // Also runs when the consumer stops enumerating early.
            await stop.CancelAsync().ConfigureAwait(false);
            try
            {
                await pump.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
            }
        }
    }

    private static void Pump(string udid, ChannelWriter<SyslogEntry> writer, CancellationToken cancellationToken)
    {
        try
        {
            using var device = NativeDevice.Open(udid);
            SyslogRelayClient relay;

            // Lockdown errors (not paired, locked after a restart) pass through as LockdownException,
            // so ErrorClassifier can name the real cause.
            using (var lockdown = LockdownClient.Connect(device, LockdownProbe.Label))
            {
                relay = SyslogRelayClient.Start(device, lockdown);
            }

            using (relay)
            {
                var parser = new SyslogParser();
                var buffer = new byte[16 * 1024];
                var entries = new List<SyslogEntry>(256);
                while (!cancellationToken.IsCancellationRequested)
                {
                    var received = relay.Receive(buffer, ReceiveTimeoutMs);
                    if (received > 0)
                    {
                        parser.Feed(buffer.AsSpan(0, received), entries);
                    }
                    else
                    {
                        // Idle: release the entry in progress instead of waiting for the next one.
                        parser.Flush(entries);
                    }

                    foreach (var entry in entries)
                    {
                        _ = writer.TryWrite(entry);
                    }

                    entries.Clear();
                }
            }

            writer.TryComplete();
        }
        catch (Exception ex)
        {
            writer.TryComplete(cancellationToken.IsCancellationRequested ? null : ex);
        }
    }
}
