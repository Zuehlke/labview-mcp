using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// `Decimate 1D Array` behind a node that answers a SUB-ARRAY (Reverse 1D Array, Array Subset) was
/// refused as `needs an array wired into array`; a sub-array is that array to it (2026-12-24).
/// </summary>
public sealed class ComposerDecimateSubArrayTests
{
    [Fact]
    public async Task Decimate_takes_a_reversed_array()
    {
        const string doc = """
            <VI _name="Probe.vi" description="x">
              <Constant _name="a" type="array{int32}" uid="4201" uid_parent="root" value="[1,2,3,4]" outputs="value:4201.v" />
              <Node _name="Reverse 1D Array" uid="4202" uid_parent="root" inputs="array:4201.v" outputs="reversed array:4202.v" />
              <Node _name="Decimate 1D Array" uid="4203" uid_parent="root" inputs="array:4202.v" outputs="elements at index 0:4203.a,elements at index 1:4203.b" />
              <Indicator _name="o" type="array{int32}" uid="4204" uid_parent="root" value="[]" inputs="value:4203.a" />
            </VI>
            """;
        var setup = AixmlComposer.Locate(out _);
        if (setup is null || PyLabview.Locate() is null) return;
        var dir = Directory.CreateTempSubdirectory("lvmcp-decimate-").FullName;
        try
        {
            var xml = Path.Combine(dir, "probe.xml");
            await File.WriteAllTextAsync(xml, doc);
            var result = await AixmlComposer.ComposeAsync(setup, xml, Path.Combine(dir, "Probe.vi"), [], 300, default);
            Assert.True(result.Written, result.Message);
        }
        finally { Directory.Delete(dir, true); }
    }
}
