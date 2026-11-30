using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Timestamp literals (request of 2026-11-28, point 7: "the tools cannot author a Timestamp
/// constant (a test would pass with empty values)"; the run tool "cannot set a Timestamp").
/// One literal for the composer, the reader and the run tool: ISO 8601 - an offset or Z, none
/// read as UTC - or LabVIEW seconds since 1904. MEASURED 2026-11-29 on LabVIEW 2026: five
/// composed timestamps (ISO, seconds, +01:00, a control default, a cluster element) read back
/// exactly through To Double Precision Float; run inputs in both forms landed exactly, +02:00 in
/// summer time included, and outputs came back as ISO UTC.
/// </summary>
public sealed class TimestampLiteralTests
{
    [Theory]
    [InlineData("2026-11-29T12:34:56.5Z", 3878800496.5)]
    [InlineData("2026-11-29T13:34:56.5+01:00", 3878800496.5)]
    [InlineData("2026-11-29T12:34:56.5", 3878800496.5)]
    [InlineData("3847000000.25", 3847000000.25)]
    [InlineData("1904-01-02T00:00:00Z", 86400)]
    public void A_literal_is_LabVIEW_seconds_since_1904(string literal, double seconds)
    {
        var t = ComValues.Timestamp(literal);
        Assert.NotNull(t);
        Assert.Equal(seconds, (t!.Value - ComValues.LabviewEpoch).TotalSeconds, 6);
    }

    [Theory]
    [InlineData("yesterday")]
    [InlineData("")]
    [InlineData("12:00")]
    public void Anything_else_is_no_timestamp(string text) => Assert.Null(ComValues.Timestamp(text));

    /// <summary>COM hands a timestamp over as a LOCAL DATE; it is answered as ISO UTC, which the
    /// run tool takes back as an input. It read `01/01/2000 01:00:00` until 2026-11-29.</summary>
    [Fact]
    public void A_COM_date_is_answered_as_ISO_UTC_and_taken_back()
    {
        var local = new DateTime(2000, 1, 1, 1, 0, 0, DateTimeKind.Unspecified);
        var expected = DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime();
        var text = ComValues.Format(local);
        Assert.EndsWith("Z", text);
        Assert.Equal(expected, ComValues.Timestamp(text));
        Assert.IsType<DateTime>(ComValues.FromText(text, "timestamp", out var problem));
        Assert.Null(problem);
        Assert.Null(ComValues.FromText("gestern", "timestamp", out problem));
        Assert.Contains("ISO 8601", problem);
    }

    /// <summary>The composer writes the 16 flattened bytes - int64 seconds, uint64 fraction - and
    /// the reader writes them back as the same literal.</summary>
    [Fact]
    public async Task The_composer_and_the_reader_agree_on_the_bytes()
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null) return;
        var dir = Directory.CreateTempSubdirectory("ts").FullName;
        try
        {
            var script = Path.Combine(dir, "probe.py");
            await File.WriteAllTextAsync(script, $$"""
                import sys
                sys.path.insert(0, r"{{setup.ComposerDirectory}}")
                import aixml2vi, vi2aixml
                for lit in ("2026-11-29T12:34:56.5Z", "3847000000.25", "", "1904-01-02T00:00:00Z"):
                    h = aixml2vi.timestamp_hex(lit)
                    print(lit, h, vi2aixml.timestamp_text(bytes.fromhex(h)))
                """);
            var run = await PyLabview.RunAsync(setup.Bundle, script, [], 120, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
            var rows = run.StdOut.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            // 3878800496.5 s = 0xE731CC70 whole, 0x8000000000000000 fraction
            Assert.Contains("2026-11-29T12:34:56.5Z 00000000E731CC708000000000000000 2026-11-29T12:34:56.5Z", rows);
            Assert.Contains("3847000000.25 00000000E54C8FC04000000000000000 2025-11-26T11:06:40.25Z", rows);
            Assert.Contains("1904-01-02T00:00:00Z 00000000000151800000000000000000 1904-01-02T00:00:00Z", rows);
            Assert.Contains(rows, r => r.Trim() == "00000000000000000000000000000000");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
