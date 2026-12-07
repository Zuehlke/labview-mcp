using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// G1 of the second branch acceptance (2026-12-07): `Instrument.lvclass:Name.vi`, an override of
/// the interface method `Nameable.lvclass:Name.vi`, was composed with its class output
/// `connection="recommended"` and loaded broken - "This VI does not match other VIs in the method;
/// connector pane terminal(s) are different". With `dynamic` it was executable. The document below
/// is the one that failed, with only that flag set back.
/// </summary>
public sealed class AixmlCheckClassOutputTests
{
    private const string Method = """
        <?xml version="1.0" encoding="UTF-8"?>
        <VI _name="Instrument.lvclass\3AName.vi" description="The instrument's Label.">
          <Control _name="Instrument in" conIdx="11" connection="dynamic" description="The instrument." outputs="value:4200.value" type="ref{UDClassInst}" class="Instrument.lvclass" uid="4200" uid_parent="root" value=""/>
          <Control _name="error in" conIdx="8" connection="required" description="Error from earlier code." outputs="value:4201.value" type="cluster{bool.status,int32.code,string.source}" uid="4201" uid_parent="root" value="[false,0,]"/>
          <FreeLabel comment="The Label field is the name" uid="4290" uid_parent="root"/>
          <Node _name="Unbundle By Name" fields="Label" inputs="input cluster:4200.value" outputs="Label:4210.Label" uid="4210" uid_parent="root"/>
          <Indicator _name="Instrument out" conIdx="3" connection="FLAG" description="The instrument." inputs="value:4200.value" type="ref{UDClassInst}" class="Instrument.lvclass" uid="4250" uid_parent="root" value=""/>
          <Indicator _name="Name" conIdx="2" connection="recommended" description="The Label." inputs="value:4210.Label" type="string" uid="4251" uid_parent="root" value=""/>
          <Indicator _name="error out" conIdx="0" connection="recommended" description="error in, passed through." inputs="value:4201.value" type="cluster{bool.status,int32.code,string.source}" uid="4299" uid_parent="root" value="[false,0,]"/>
        </VI>
        """;

    private static List<AixmlCheck.Finding> Findings(string xml) =>
        [.. AixmlCheck.Check(xml).Where(f => f.Code == AixmlCheck.ClassOutputNotDynamic)];

    [Fact]
    public void A_recommended_class_output_beside_a_dynamic_input_is_named()
    {
        var finding = Assert.Single(Findings(Method.Replace("FLAG", "recommended", StringComparison.Ordinal)));
        Assert.Equal(AixmlCheck.Severity.Warning, finding.Severity);
        Assert.Equal("4250", finding.Uid);
        Assert.Contains("Instrument out", finding.Message);
    }

    [Fact]
    public void A_dynamic_class_output_is_fine()
    {
        Assert.Empty(Findings(Method.Replace("FLAG", "dynamic", StringComparison.Ordinal)));
    }

    [Fact]
    public void An_output_of_another_class_is_not_this_methods_business()
    {
        var other = Method.Replace("FLAG", "recommended", StringComparison.Ordinal)
            .Replace("class=\"Instrument.lvclass\" uid=\"4250\"", "class=\"Probe.lvclass\" uid=\"4250\"", StringComparison.Ordinal);
        Assert.Empty(Findings(other));
    }

    [Fact]
    public void A_static_method_has_no_dispatch_input_and_no_finding()
    {
        var plain = Method.Replace("FLAG", "recommended", StringComparison.Ordinal)
            .Replace("conIdx=\"11\" connection=\"dynamic\"", "conIdx=\"11\" connection=\"required\"", StringComparison.Ordinal);
        Assert.Empty(Findings(plain));
    }

    [Fact]
    public void A_library_qualified_class_matches_its_bare_name()
    {
        var qualified = Method.Replace("FLAG", "recommended", StringComparison.Ordinal)
            .Replace("class=\"Instrument.lvclass\" uid=\"4250\"", "class=\"Lab.lvlib\\3AInstrument.lvclass\" uid=\"4250\"", StringComparison.Ordinal);
        Assert.Single(Findings(qualified));
    }
}
