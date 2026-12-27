using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>ATM run 47 (2026-12-26): `string[]` passed the contract's plan and failed two typedefs and every stub.</summary>
public class TypeLiteralTests
{
    /// <summary>The C# list is a copy of the composer's; a scalar added there alone would be refused by the plan.</summary>
    [Fact]
    public void The_scalars_are_the_composers()
    {
        var script = File.ReadAllText(Path.Combine(RepoTree.Root, "scripts", "aixml-pylabview", "aixml2vi.py"));
        var body = Regex.Match(script, @"(?ms)^SCALARS = \{(.*?)^\}").Groups[1].Value;
        var theirs = Regex.Matches(body, "\"(\\w+)\":").Select(m => m.Groups[1].Value).Where(w => w != "waveform")
            // the waveforms come from a comprehension: ("int8", "Int8") -> int8waveform
            .Concat(Regex.Matches(body, "\\(\"([a-z0-9]+)\", \"\\w+\"\\)").Select(m => m.Groups[1].Value + "waveform")).ToHashSet();
        Assert.True(theirs.Count > 20, body);
        Assert.Equal(theirs.Order(), TypeLiteral.Scalars.Order());
    }

    [Theory]
    [InlineData("string")]
    [InlineData("array{string}")]
    [InlineData("array.2{double}")]
    [InlineData("cluster{bool.status,int32.code,string.source}")]
    [InlineData("array{cluster{string.Name,array{double}.Trend,uint16{Red,Dark Blue}.Colour}}")]
    [InlineData("uint16{Off,On}")]
    [InlineData("@State")]
    [InlineData("cluster{@Range.range,int32.n}")]
    [InlineData("ref{Queue}{cluster{string.cmd,variant.data}}")]
    [InlineData("ref{UDClassInst}")]
    [InlineData("map{string,int32}")]
    [InlineData("picture")]
    public void A_readable_type_passes(string type) => Assert.Null(TypeLiteral.Check(type));

    [Theory]
    [InlineData("string[]", "array{string}")]
    [InlineData("cluster{string[].Left Menu,int32.n}", "array{string}")]
    [InlineData("dbl", "double")]
    [InlineData("cluster{boolean.On}", "bool")]
    [InlineData("array{string,double}", "array{cluster{string,double}}")]
    [InlineData("cluster", "cluster{...}")]
    [InlineData("cluster{string.a", null)]
    [InlineData("widget", null)]
    [InlineData("cluster{string.a,}", null)]
    public void An_unreadable_one_says_what_to_write(string type, string? fix)
    {
        var problem = TypeLiteral.Check(type);
        Assert.NotNull(problem);
        Assert.Equal(fix, problem!.Fix);
    }

    [Fact]
    public void The_shape_alone_can_be_asked_for() => Assert.Null(TypeLiteral.Check("widget", knownWords: false));
}
