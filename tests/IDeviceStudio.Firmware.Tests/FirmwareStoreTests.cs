using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using IDeviceStudio.Core.Firmware;
using IDeviceStudio.Firmware.Downloads;

namespace IDeviceStudio.Firmware.Tests;

public sealed class FirmwareStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ids-fwtest-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _content = RandomNumberGenerator.GetBytes(300_000);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public async Task Downloads_verifies_and_renames()
    {
        var server = new FakeServer(_content);
        var store = Store(server);
        var firmware = Firmware();

        var path = await store.DownloadAsync(firmware, null, TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(_dir, "iPhone_4.7_P3_16.7.16_20H392_Restore.ipsw"), path);
        Assert.Equal(_content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(path + ".part"));
        Assert.True(store.GetState(firmware).IsDownloaded);
    }

    [Fact]
    public async Task Resumes_after_the_connection_drops()
    {
        var server = new FakeServer(_content) { CutAfter = 100_000 };
        var store = Store(server);

        var path = await store.DownloadAsync(Firmware(), null, TestContext.Current.CancellationToken);

        Assert.Equal(_content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal([null, 100_000L], server.RangeStarts);
    }

    [Fact]
    public async Task Resumes_a_part_from_an_earlier_run()
    {
        Directory.CreateDirectory(_dir);
        var firmware = Firmware();
        var store = Store(new FakeServer(_content));
        await File.WriteAllBytesAsync(store.PathFor(firmware) + ".part", _content[..1234], TestContext.Current.CancellationToken);
        Assert.Equal(1234, store.GetState(firmware).PartialBytes);

        var server = new FakeServer(_content);
        await Store(server).DownloadAsync(firmware, null, TestContext.Current.CancellationToken);

        Assert.Equal([1234L], server.RangeStarts);
    }

    [Fact]
    public async Task Server_without_ranges_starts_over()
    {
        Directory.CreateDirectory(_dir);
        var firmware = Firmware();
        var server = new FakeServer(_content) { IgnoreRanges = true };
        var store = Store(server);
        await File.WriteAllBytesAsync(store.PathFor(firmware) + ".part", new byte[5000], TestContext.Current.CancellationToken);

        var path = await store.DownloadAsync(firmware, null, TestContext.Current.CancellationToken);

        Assert.Equal(_content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Checksum_mismatch_deletes_the_file()
    {
        var corrupted = (byte[])_content.Clone();
        corrupted[42] ^= 0xFF;
        var store = Store(new FakeServer(corrupted));
        var firmware = Firmware();

        await Assert.ThrowsAsync<FirmwareIntegrityException>(() => store.DownloadAsync(firmware, null, TestContext.Current.CancellationToken));

        Assert.Equal(new FirmwareFileState(null, 0), store.GetState(firmware));
    }

    [Fact]
    public async Task Sha1_is_used_when_sha256_is_missing()
    {
#pragma warning disable CA5350 // ipsw.me lists only SHA-1 for old builds
        var firmware = Firmware() with { Sha256 = null, Sha1 = Convert.ToHexStringLower(SHA1.HashData(_content)) };
#pragma warning restore CA5350
        var path = await Store(new FakeServer(_content)).DownloadAsync(firmware, null, TestContext.Current.CancellationToken);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Http_without_checksum_is_refused()
    {
        var firmware = Firmware() with { Url = new Uri("http://appldnld.apple.com/x/iPhone_Restore.ipsw"), Sha256 = null, Sha1 = null };
        var server = new FakeServer(_content);
        await Assert.ThrowsAsync<FirmwareIntegrityException>(() => Store(server).DownloadAsync(firmware, null, TestContext.Current.CancellationToken));
        Assert.Empty(server.RangeStarts);
    }

    [Fact]
    public async Task Not_found_is_not_retried()
    {
        var server = new FakeServer(_content) { Status = HttpStatusCode.NotFound };
        await Assert.ThrowsAsync<HttpRequestException>(() => Store(server).DownloadAsync(Firmware(), null, TestContext.Current.CancellationToken));
        Assert.Single(server.RangeStarts);
    }

    [Fact]
    public async Task Reports_download_then_verify()
    {
        var reports = new List<DownloadProgress>();
        await Store(new FakeServer(_content)).DownloadAsync(Firmware(), new SyncProgress(reports.Add), TestContext.Current.CancellationToken);
        Assert.Equal(new DownloadProgress(DownloadPhase.Downloading, _content.Length, _content.Length), reports.Last(r => r.Phase == DownloadPhase.Downloading));
        Assert.Equal(new DownloadProgress(DownloadPhase.Verifying, _content.Length, _content.Length), reports[^1]);
    }

    [Fact]
    public void Unusual_url_falls_back_to_a_built_name()
    {
        var store = Store(new FakeServer(_content));
        var path = store.PathFor(Firmware() with { Url = new Uri("https://updates.cdn-apple.com/download") });
        Assert.Equal("iPhone10_1_16.7.16_20H392_Restore.ipsw", Path.GetFileName(path));
    }

    private FirmwareStore Store(FakeServer server)
        => new(new HttpClient(server), () => _dir, TimeSpan.FromSeconds(5), _ => TimeSpan.Zero);

    private FirmwareVersion Firmware() => new()
    {
        ProductType = "iPhone10,1",
        Version = "16.7.16",
        BuildId = "20H392",
        Url = new Uri("https://updates.cdn-apple.com/2026/iPhone_4.7_P3_16.7.16_20H392_Restore.ipsw"),
        Size = _content.Length,
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(_content)),
    };

    private sealed class SyncProgress(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }

    /// <summary>Serves one file with range support; can end the first response early.</summary>
    private sealed class FakeServer(byte[] content) : HttpMessageHandler
    {
        public List<long?> RangeStarts { get; } = [];

        public int? CutAfter { get; set; }

        public bool IgnoreRanges { get; set; }

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var from = request.Headers.Range?.Ranges.First().From;
            RangeStarts.Add(from);
            if (Status != HttpStatusCode.OK)
            {
                return Task.FromResult(new HttpResponseMessage(Status));
            }

            var start = IgnoreRanges ? 0 : (int)(from ?? 0);
            var end = content.Length;
            if (CutAfter is { } cut && RangeStarts.Count == 1)
            {
                end = cut;
            }

            var response = new HttpResponseMessage(start > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content, start, end - start),
            };
            if (start > 0)
            {
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, content.Length - 1, content.Length);
            }

            return Task.FromResult(response);
        }
    }
}
