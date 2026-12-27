using System.Security.Cryptography;
using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>An Express VI's configuration is a VI inside its caller (block VINS). A copy that called the
/// template instead ran unconfigured: 1 instead of 93.98 dB, in silence (2026-12-24).</summary>
public class ComposerExpressInstanceTests
{
    [Fact]
    public async Task An_express_VI_keeps_the_instance_that_holds_its_configuration()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-express-");
        async Task<PyLabview.Run> Run(string script, params string[] args) =>
            await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, script), args, 300, default);

        // the instance: any VI whose name is an Express VI's
        var inner = tree.PathOf("inner.xml");
        File.WriteAllText(inner, """
            <VI _name="Ex_Inst_Probe.vi" description="Instance.">
              <Control _name="a" type="double" value="0" uid="4201" uid_parent="root" conIdx="11" connection="recommended" outputs="value:4201.v"/>
              <Indicator _name="b" type="double" value="0" uid="4202" uid_parent="root" conIdx="3" connection="recommended" inputs="value:4201.v"/>
            </VI>
            """);
        var instance = tree.PathOf("Ex_Inst_Probe.vi");
        var run = await Run("aixml2vi.py", inner, instance);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var id = Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(instance)))[..16].ToLowerInvariant();
        // Python looks at TMPDIR first, which .NET does not know: a shell that sets it splits the two
        var temp = new[] { "TMPDIR", "TEMP", "TMP" }.Select(Environment.GetEnvironmentVariable).FirstOrDefault(Directory.Exists) ?? Path.GetTempPath();
        var cached = Path.Combine(temp, "LabVIEWMCP", "expressinst", id + ".vi");
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);

        string Caller(string from) => $"""
            <VI _name="Caller.vi" description="Caller.">
              <Call uid="4301" uid_parent="root" target="Ex_Inst_Probe.vi" inputs="a:" outputs="b:4301.b"/>
              <Indicator _name="out" type="double" value="0" uid="4302" uid_parent="root" inputs="value:4301.b"/>
            </VI>
            <?lvmcp express uid="4301" id="{id}" from="{from}"?>
            """;
        try
        {
            File.Copy(instance, cached, true);
            var xml = tree.PathOf("caller.xml");
            File.WriteAllText(xml, Caller("C:\\nowhere\\x.vi"));
            var first = tree.PathOf("first.vi");
            run = await Run("aixml2vi.py", xml, first);
            Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);

            // read back, the call names the same configuration, and the file that holds it now
            var back = tree.PathOf("back.xml");
            run = await Run("vi2aixml.py", first, back);
            Assert.True(run.ExitCode == 0, run.StdErr);
            var text = File.ReadAllText(back);
            Assert.Contains("target=\"Ex_Inst_Probe.vi\"", text);
            Assert.Matches($"<[?]lvmcp express uid=\"4301\" id=\"{id}\" from=\"{Regex.Escape(first)}\"[?]>", text);

            // the second edit takes it out of that file, over which it is written
            File.Delete(cached);
            run = await Run("aixml2vi.py", back, first);
            Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);

            File.Delete(cached);
            File.WriteAllText(xml, Caller("C:\\nowhere\\x.vi"));
            run = await Run("aixml2vi.py", xml, tree.PathOf("lost.vi"));
            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains("the configuration of Express VI Ex_Inst_Probe.vi is stored in", run.StdErr + run.StdOut);
        }
        finally { File.Delete(cached); }
    }
}
