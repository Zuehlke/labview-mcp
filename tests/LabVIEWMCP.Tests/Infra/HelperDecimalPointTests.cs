using System.Xml.Linq;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Every shipped helper that turns TEXT into a number reads a decimal POINT, whatever the
/// station's region setting (issue #236, checked for all routes on 2026-12-14). The server sends
/// values as invariant text ("3.5"); Fract/Exp String To Number with `use system decimal point (T)`
/// unwired reads them with the WINDOWS separator, so on a decimal-comma station (de-DE, fr-FR)
/// "3.5" would be read as 3 - in lvai_run_vi_and_read_values with runForMs, lvai_running_vi's
/// set/signal and lvai_set_constant's LabVIEW route. Twelve such nodes in four helpers had it
/// unwired. Skeletons are left out: they are user code, whose files may be written in the
/// station's own format.
/// </summary>
public sealed class HelperDecimalPointTests
{
    private const string Term = "use system decimal point (T)";

    private static List<string> HelperNames() =>
        Directory.GetFiles(RepoTree.Path("scripts"), "*.xml", SearchOption.TopDirectoryOnly)
            .Where(f => File.ReadAllText(f).Contains("Fract/Exp String To Number", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)!)
            .ToList();

    public static TheoryData<string> Helpers => new(HelperNames());

    [Theory]
    [MemberData(nameof(Helpers))]
    public void Every_text_to_number_conversion_reads_a_decimal_point(string helper)
    {
        var vi = XDocument.Load(RepoTree.Path("scripts", helper)).Root!;
        var constants = vi.Descendants("Constant").ToDictionary(c => c.Attribute("uid")!.Value);
        var nodes = vi.Descendants("Node").Where(n => n.Attribute("_name")?.Value == "Fract/Exp String To Number").ToList();
        Assert.NotEmpty(nodes);
        foreach (var n in nodes)
        {
            var input = (n.Attribute("inputs")?.Value ?? "").Split(',')
                .FirstOrDefault(p => p.StartsWith(Term + ":", StringComparison.Ordinal));
            Assert.True(input is not null && input.Length > Term.Length + 1,
                $"{helper}: Fract/Exp String To Number uid={n.Attribute("uid")!.Value} leaves `{Term}` unwired");
            var source = input![(Term.Length + 1)..].Split('.')[0];
            Assert.True(constants.TryGetValue(source, out var c) && c.Attribute("value")?.Value == "false",
                $"{helper}: uid={n.Attribute("uid")!.Value} wires `{Term}` to {source}, not a FALSE constant");
        }
    }

    [Fact]
    public void The_four_helpers_the_tools_use_are_covered()
    {
        var covered = HelperNames().ToHashSet();
        // xUnit's Superset(expectedSubset, actual): every one of the four is among the covered
        Assert.Superset(new HashSet<string>
        {
            "lvai_run_for_ms.xml", "lvai_signal_running.xml", "lvbd_set_constant.xml", "lvai_run_and_read_typed.xml",
        }, covered);
    }
}
