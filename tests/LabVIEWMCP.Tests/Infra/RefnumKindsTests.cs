using System.Text.Json;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The BARE refnum kinds - TCP and UDP connections, the TLS configuration ... - are data since
/// 2026-12-10 (scripts/aixml-pylabview/parts/refnum-kinds.json): one composer and reader path
/// for all of them instead of a special case per family, and a kind's wire composed only once
/// learn_refnum_kind.py measured it. A user reported the TLS functions unsupported: the
/// TLS configuration is RefType 36, past the end of pylabview's REFNUM_TYPE, so it was neither
/// admitted on a wire nor writable - written inline, LabVIEW refused the type
/// (`ConstructEltTD(): type code 108 is invalid`). The composer tests SKIP where the bundled
/// interpreter is missing, as the other composer tests do.
/// </summary>
public sealed class RefnumKindsTests
{
    private static JsonElement[] Kinds()
    {
        var path = RepoTree.Path("scripts", "aixml-pylabview", "parts", "refnum-kinds.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetProperty("kinds").EnumerateArray().Select(k => k.Clone()).ToArray();
    }

    /// <summary>
    /// A kind admitted on a wire names the suite test that measured it, and the test exists with
    /// an expect.json entry - the registry and the evidence cannot drift apart.
    /// </summary>
    [Fact]
    public void Every_measured_kind_names_a_suite_test_that_exists()
    {
        var tests = RepoTree.Path("experiments", "aixml-without-grpc", "tests");
        using var expect = JsonDocument.Parse(File.ReadAllText(Path.Combine(tests, "expect.json")));
        var names = expect.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        var kinds = Kinds();
        Assert.Equal(kinds.Length, kinds.Select(k => k.GetProperty("literal").GetString()).Distinct().Count());
        Assert.Equal(kinds.Length, kinds.Select(k => k.GetProperty("refType").GetString()).Distinct().Count());
        foreach (var k in kinds)
        {
            foreach (var field in new[] { "wire", "type" })
            {
                if (!k.TryGetProperty(field, out var t) || t.ValueKind != JsonValueKind.String) continue;
                var id = t.GetString()!;
                var test = names.SingleOrDefault(n => n.StartsWith(id + "_", StringComparison.Ordinal));
                Assert.True(test is not null, $"{k.GetProperty("literal")}: {field} {id} has no expect.json entry");
                Assert.True(File.Exists(Path.Combine(tests, test + ".xml")), $"{test}.xml is missing");
            }
            if (k.TryGetProperty("wire", out var w) && w.ValueKind == JsonValueKind.String)
                Assert.False(string.IsNullOrWhiteSpace(k.GetProperty("evidence").GetString()));
        }
        Assert.Contains(kinds, k => k.GetProperty("literal").GetString() == "TLSNetworkConfig"
                                    && k.GetProperty("refType").GetString() == "36");
    }

    private const string TlsProbe = """
        <VI _name="TLS Refnum Probe.vi" description="A TLS configuration as control, indicator and constant, and a comment that starts with a NUL.">
          <Control _name="config in" conIdx="0" connection="recommended" outputs="value:4201.v" type="ref{TLSNetworkConfig}" uid="4201" uid_parent="root" value=""/>
          <Constant _name="no config" outputs="value:4203.v" type="ref{TLSNetworkConfig}" uid="4203" uid_parent="root" value=""/>
          <Indicator _name="config out" conIdx="2" connection="recommended" inputs="value:4201.v" type="ref{TLSNetworkConfig}" uid="4211" uid_parent="root" value=""/>
          <Node _name="Close TLS Configuration" uid="4220" uid_parent="root" inputs="TLS configuration:4203.v,error in (no error):" outputs="error out:"/>
          <FreeLabel comment="\00Starts with a NUL, as a comment of NI's TLS example does" uid="4230" uid_parent="root"/>
        </VI>
        """;

    /// <summary>
    /// ref{TLSNetworkConfig} composes on a control, an indicator and a constant into Close TLS
    /// Configuration, and reads back as itself. Measured in LabVIEW 2026 (suite t242, t243, both
    /// as 2026 and 2025 files): executable, New -> Make Immutable -> Close with error 0; NI's
    /// Connect to TLS Server.vi read and composed again loads executable, and its TLS Client and
    /// Server example, composed again, ran a TLS handshake over localhost with the data back.
    /// The comment: that second example has one starting with a NUL, which the composer wrote
    /// raw into the heap XML and the rebuild died on until the same day.
    /// </summary>
    [Fact]
    public async Task Tls_configuration_refnum_composes_and_reads_back()
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null || PyLabview.Locate() is null) return;
        var dir = Path.Combine(Path.GetTempPath(), "tlsref-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var xml = Path.Combine(dir, "probe.xml");
            var vi = Path.Combine(dir, "TLS Refnum Probe.vi");
            await File.WriteAllTextAsync(xml, TlsProbe);
            var composed = await AixmlComposer.ComposeAsync(setup, xml, vi, [], 300, default);
            Assert.True(composed.Written, composed.Message);

            var back = Path.Combine(dir, "back.xml");
            var read = await AixmlComposer.ReadAsync(setup, vi, back, 300, default);
            Assert.True(File.Exists(back), read.Message);
            var root = XElement.Load(back);
            var types = root.Descendants()
                .Where(e => e.Attribute("_name") is not null && e.Attribute("type") is not null)
                .ToDictionary(e => (string)e.Attribute("_name")!, e => (string)e.Attribute("type")!);
            Assert.Equal("ref{TLSNetworkConfig}", types["config in"]);
            Assert.Equal("ref{TLSNetworkConfig}", types["config out"]);
            Assert.Equal("ref{TLSNetworkConfig}", types["no config"]);
            Assert.Contains(root.Descendants("FreeLabel"),
                            l => ((string?)l.Attribute("comment"))?.StartsWith("\\00Starts with a NUL") == true);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }
}
