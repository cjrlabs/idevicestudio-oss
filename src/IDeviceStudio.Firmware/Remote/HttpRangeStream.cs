using System.Net;
using System.Net.Http.Headers;

namespace IDeviceStudio.Firmware.Remote;

/// <summary>
/// Read-only, seekable view of a remote file through HTTP range requests, so a ZIP reader can pick
/// single entries (e.g. BuildManifest.plist) out of a multi-GB IPSW. Reads go through a small cache of
/// fixed-size blocks: the ZIP reader jumps between the end of the file and a few local headers.
/// </summary>
internal sealed class HttpRangeStream : Stream
{
    internal const int BlockSize = 64 * 1024;
    private const int MaxCachedBlocks = 64; // 4 MB

    private readonly HttpClient _http;
    private readonly Uri _uri;
    private readonly Dictionary<long, byte[]> _blocks = [];
    private readonly LinkedList<long> _lru = new();
    private long _position;

    private HttpRangeStream(HttpClient http, Uri uri, long length)
    {
        _http = http;
        _uri = uri;
        Length = length;
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length { get; }

    public override long Position
    {
        get => _position;
        set => _position = value is >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>Opens the remote file; fails if the server does not report a length or ignores ranges.</summary>
    public static async Task<HttpRangeStream> OpenAsync(HttpClient http, Uri uri, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, uri);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is not { } length || length <= 0)
        {
            throw new HttpRequestException($"No content length for {uri.Host}.");
        }

        if (!response.Headers.AcceptRanges.Contains("bytes"))
        {
            throw new HttpRequestException($"{uri.Host} does not support range requests.");
        }

        return new HttpRangeStream(http, uri, length);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var total = 0;
        while (buffer.Length > 0 && _position < Length)
        {
            var blockStart = _position / BlockSize * BlockSize;
            var block = await GetBlockAsync(blockStart, cancellationToken).ConfigureAwait(false);
            var offset = (int)(_position - blockStart);
            var count = Math.Min(buffer.Length, block.Length - offset);
            if (count <= 0)
            {
                break;
            }

            block.AsMemory(offset, count).CopyTo(buffer);
            buffer = buffer[count..];
            _position += count;
            total += count;
        }

        return total;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    // ZipArchive may still read synchronously in places; block on the async path (no UI thread here).
    public override int Read(byte[] buffer, int offset, int count)
        => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            _ => Length + offset,
        };
        return _position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private async ValueTask<byte[]> GetBlockAsync(long start, CancellationToken cancellationToken)
    {
        if (_blocks.TryGetValue(start, out var cached))
        {
            _lru.Remove(start);
            _lru.AddFirst(start);
            return cached;
        }

        var end = Math.Min(start + BlockSize, Length) - 1;
        using var request = new HttpRequestMessage(HttpMethod.Get, _uri);
        request.Headers.Range = new RangeHeaderValue(start, end);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.PartialContent)
        {
            // A 200 would be the whole IPSW: never read that.
            throw new HttpRequestException($"Range request answered with {(int)response.StatusCode}.");
        }

        var block = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (block.Length != end - start + 1)
        {
            throw new HttpRequestException("Range request returned an unexpected length.");
        }

        _blocks[start] = block;
        _lru.AddFirst(start);
        if (_lru.Count > MaxCachedBlocks)
        {
            _blocks.Remove(_lru.Last!.Value);
            _lru.RemoveLast();
        }

        return block;
    }
}
