using System.Text;
using IDeviceStudio.Core.Diagnostics;

namespace IDeviceStudio.Core.Tests;

public sealed class SyslogParserTests
{
    // Shapes as seen on iPad mini 5 (iOS 26.7.2); device name replaced.
    private const string Kernel = "Nov 21 10:40:41 iPad kernel()[0] <Notice>: wlan0:com.apple.p2p.awdl0: allowed:1\n\0";
    private const string WithLibrary = "Nov 21 10:40:42 iPad biomesyncd(libxpc.dylib)[311] <Error>: failed\n\0";
    private const string MultiLine = "Nov 21 10:40:43 iPad dasd[120] <Notice>: Policies: [\n\t{name: Charger Plugged In Policy}\n ], Decision: MNP}\n\0";

    private static List<SyslogEntry> Parse(string text, int chunk = int.MaxValue)
    {
        var parser = new SyslogParser(2026);
        var output = new List<SyslogEntry>();
        var bytes = Encoding.UTF8.GetBytes(text);
        for (var i = 0; i < bytes.Length; i += chunk)
        {
            parser.Feed(bytes.AsSpan(i, Math.Min(chunk, bytes.Length - i)), output);
        }

        parser.Flush(output);
        return output;
    }

    [Fact]
    public void Parses_header_fields()
    {
        var entry = Assert.Single(Parse(WithLibrary));
        Assert.Equal("biomesyncd", entry.Process);
        Assert.Equal("libxpc.dylib", entry.Library);
        Assert.Equal(311, entry.Pid);
        Assert.Equal(SyslogLevel.Error, entry.Level);
        Assert.True(entry.IsError);
        Assert.Equal("failed", entry.Message);
        Assert.Equal("10:40:42", entry.TimeText);
        Assert.Equal(new DateTime(2026, 11, 21, 10, 40, 42), entry.Time);
        Assert.Equal("Nov 21 10:40:42 iPad biomesyncd(libxpc.dylib)[311] <Error>: failed", entry.Raw);
    }

    [Fact]
    public void Empty_library_parentheses_mean_none()
    {
        var entry = Assert.Single(Parse(Kernel));
        Assert.Equal("kernel", entry.Process);
        Assert.Null(entry.Library);
        Assert.Equal(0, entry.Pid);
        Assert.Equal(SyslogLevel.Notice, entry.Level);
    }

    [Fact]
    public void Continuation_lines_belong_to_the_entry()
    {
        var entries = Parse(MultiLine + Kernel);
        Assert.Equal(2, entries.Count);
        Assert.Equal("Policies: [\n\t{name: Charger Plugged In Policy}\n ], Decision: MNP}", entries[0].Message);
        Assert.Equal("Policies: [", entries[0].Summary);
        Assert.EndsWith("Decision: MNP}", entries[0].Raw, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(64)]
    public void Chunk_boundaries_do_not_matter(int chunk)
    {
        var entries = Parse(Kernel + MultiLine + WithLibrary, chunk);
        Assert.Equal(["kernel", "dasd", "biomesyncd"], entries.Select(e => e.Process));
    }

    [Fact]
    public void Without_nul_separators_the_next_header_starts_an_entry()
    {
        var entries = Parse(Kernel.Replace("\0", "", StringComparison.Ordinal) + MultiLine.Replace("\0", "", StringComparison.Ordinal));
        Assert.Equal(2, entries.Count);
        Assert.Contains("Decision", entries[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Device_name_with_spaces()
    {
        var entry = Assert.Single(Parse("Nov  2 08:00:01 iPhone von Max SpringBoard(FrontBoard)[60] <Warning>: hi\n\0"));
        Assert.Equal("SpringBoard", entry.Process);
        Assert.Equal("FrontBoard", entry.Library);
        Assert.True(entry.IsWarning);
        Assert.Equal(new DateTime(2026, 11, 2, 8, 0, 1), entry.Time);
    }

    [Fact]
    public void Vis_encoding_is_decoded_to_utf8()
    {
        var entry = Assert.Single(Parse(@"Nov 21 10:40:44 iPad x[1] <Notice>: Gr\M-C\M-<\M-C\M^_e C:\134path tab\^I." + "\n\0"));
        Assert.Equal("Grüße C:\\path tab\t.", entry.Message);
    }

    [Fact]
    public void Leading_fragment_without_header_is_kept_as_text()
    {
        var entries = Parse("tail of an older entry\n\0" + Kernel);
        Assert.Equal(2, entries.Count);
        Assert.Equal(SyslogLevel.Unknown, entries[0].Level);
        Assert.Equal("tail of an older entry", entries[0].Message);
    }

    [Fact]
    public void Matches_process_library_and_message_case_insensitively()
    {
        var entry = Assert.Single(Parse(WithLibrary));
        Assert.True(entry.Matches("BIOME"));
        Assert.True(entry.Matches("libxpc"));
        Assert.True(entry.Matches("fail"));
        Assert.False(entry.Matches("kernel"));
    }

    [Fact]
    public void Process_detail_matches_the_raw_header()
    {
        var full = new SyslogEntry(null, "", "locationd", "CoreLocation", 63, SyslogLevel.Notice, "m", "r");
        var bare = new SyslogEntry(null, "", "kernel", null, null, SyslogLevel.Notice, "m", "r");

        Assert.Equal("locationd(CoreLocation)[63]", full.ProcessDetail);
        Assert.Equal("kernel", bare.ProcessDetail);
    }
}
