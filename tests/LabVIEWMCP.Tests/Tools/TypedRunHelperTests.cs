using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// The helper-error code lvai_run_vi_and_read_values reports from the timed helper's flattened
/// error cluster (`RunTools.HelperErrorCode`). The typed untimed helper these tests once read as well,
/// `scripts\lvai_run_and_read_typed.xml`, served NI's RunVIAsTopLevel route and was deleted with it
/// on 2026-12-21; the ActiveX run sets the controls itself.
/// </summary>
public sealed class TypedRunHelperTests
{
    [Fact]
    public void NoErrorXmlMeansNoCode()
    {
        Assert.Null(RunTools.HelperErrorCode(null));
        Assert.Null(RunTools.HelperErrorCode(""));
    }

    /// <summary>A clean helper run reports 0 — present, and not a failure.</summary>
    [Fact]
    public void CleanHelperErrorClusterIsZero()
    {
        Assert.Equal(0, RunTools.HelperErrorCode(Cluster(status: 0, code: 0, source: "")));
    }

    /// <summary>
    /// The measured shape, verbatim from a real refusal: a name that matched no control.
    /// </summary>
    [Fact]
    public void UnknownControlNameReportsElevenFiftyFive()
    {
        var xml = Cluster(1, 1055, "Property Node in lvai_run_and_read_typed.vi");
        Assert.Equal(1055, RunTools.HelperErrorCode(xml));
    }

    /// <summary>A negative code survives the parse; LabVIEW uses plenty of them.</summary>
    [Fact]
    public void NegativeCodesParse()
    {
        Assert.Equal(-2628, RunTools.HelperErrorCode(Cluster(1, -2628, "somewhere")));
    }

    /// <summary>Text that carries no code at all yields null rather than a misleading zero.</summary>
    [Fact]
    public void UnparseableErrorXmlYieldsNull()
    {
        Assert.Null(RunTools.HelperErrorCode("<Cluster><Name>error out</Name></Cluster>"));
        Assert.Null(RunTools.HelperErrorCode("not xml at all"));
    }

    private static string Cluster(int status, int code, string source) =>
        "<Cluster>\r\n<Name>error out</Name>\r\n<NumElts>3</NumElts>\r\n" +
        $"<Boolean>\r\n<Name>status</Name>\r\n<Val>{status}</Val>\r\n</Boolean>\r\n" +
        $"<I32>\r\n<Name>code</Name>\r\n<Val>{code}</Val>\r\n</I32>\r\n" +
        $"<String>\r\n<Name>source</Name>\r\n<Val>{source}</Val>\r\n</String>\r\n</Cluster>\r\n";
}
