using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The Execution-page table. The fixture is the LVSR record of a real generated VI (Scale By Two.vi,
/// pylv_extract, 2026-11-11), cut to the elements the table touches plus a DECOY outside LVSR -
/// `Priority` and `Unknown` occur elsewhere in a bundle, and a file-wide replace would hit them.
/// </summary>
public sealed class ViExecutionSettingsTests
{
    private const string Bundle = """
        <?xml version="1.0" encoding="utf-8"?>
        <RSRC>
          <LVSR>
            <Section Index="0" Name="Scale By Two.vi" Format="inline">
              <Execution State="1" Priority="1" PrefExecSyst="-1" IsReentrant="0" PooledReentrancy="0" HasSetBP="0" RunOnOpen="0" IsSubroutine="0" SaveParallel="0" />
              <Execution2 InlinableDiagram="1" SourceOnly="1" InlineIfPossible="0" ShouldInline="0" ClearIndMask="0" DefaultErrorHandling="0" />
              <Instrument Type="Standard" DebugCapable="1" InStBit13="0" />
              <Flags0C AutoHndlMenus="1" />
              <Flags12 WndFloatUnk1="0" WndBit2="1" WndCanClose="1" WndCanResize="1" WndCanMinimize="1" WndTransparent="0" WndFloatUnk9="0" />
              <Unknown Flags10="3" InlineStg="1" Field8C="4294967295" />
            </Section>
          </LVSR>
          <OTHR><Section><Unknown InlineStg="7" Priority="9" /></Section></OTHR>
        </RSRC>
        """;

    private static string Apply(ViExecutionSettings.Request r)
    {
        var plan = ViExecutionSettings.Resolve(r);
        Assert.Empty(plan.Problems);
        var (text, _, notFound) = ViExecutionSettings.PatchText(Bundle, plan.Fields);
        Assert.Empty(notFound);
        return text;
    }

    [Fact]
    public void The_unpatched_record_reads_as_LabVIEWs_defaults()
    {
        var s = ViExecutionSettings.Read(Bundle);
        Assert.Equal("none", (string?)s["reentrancy"]);
        Assert.Equal("normal", (string?)s["priority"]);
        Assert.Equal("same as caller", (string?)s["executionSystem"]);
        Assert.True((bool?)s["allowDebugging"]);
        Assert.False((bool?)s["inline"]);
        Assert.True((bool?)s["autoHandleMenus"]);
    }

    [Fact]
    public void Inline_implies_what_LabVIEW_requires_and_touches_nothing_outside_LVSR()
    {
        var plan = ViExecutionSettings.Resolve(new(Inline: true));
        Assert.Equal(2, plan.Implied.Count);
        var text = Apply(new(Inline: true));
        var s = ViExecutionSettings.Read(text);
        Assert.True((bool?)s["inline"]);
        Assert.False((bool?)s["allowDebugging"]);
        Assert.Equal("preallocated", (string?)s["reentrancy"]);
        Assert.Contains("""<Unknown InlineStg="7" Priority="9" />""", text);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(null, "shared")]
    [InlineData(null, "none")]
    public void Inline_with_a_contradiction_is_refused(bool? debug, string? reentrancy)
    {
        var plan = ViExecutionSettings.Resolve(new(Inline: true, AllowDebugging: debug, Reentrancy: reentrancy));
        Assert.NotEmpty(plan.Problems);
        Assert.Empty(plan.Fields);
    }

    [Fact]
    public void Shared_reentrancy_is_both_bits()
    {
        var s = ViExecutionSettings.Read(Apply(new(Reentrancy: "shared")));
        Assert.Equal("shared", (string?)s["reentrancy"]);
    }

    [Theory]
    [InlineData("background", 0)]
    [InlineData("normal", 1)]
    [InlineData("Time Critical", 4)]
    [InlineData("subroutine", 5)]
    public void Priority_names_map_to_the_measured_file_values(string name, int file)
    {
        Assert.Equal(file, ViExecutionSettings.PriorityFileValue(name));
        Assert.Equal(ViExecutionSettings.PriorityNames[file], ViExecutionSettings.PriorityName(file + 1));
    }

    [Fact]
    public void Subroutine_sets_the_subroutine_bit_too()
    {
        var text = Apply(new(Priority: "subroutine"));
        Assert.Contains("""Priority="5" """, text);
        Assert.Contains("""IsSubroutine="1" """, text);
    }

    [Theory]
    [InlineData("same as caller", -1, 7)]
    [InlineData("user interface", 0, 1)]
    [InlineData("instrument I/O", 2, 3)]
    [InlineData("instrument io", 2, 3)]
    [InlineData("other 2", 5, 6)]
    public void Execution_systems_map_to_file_and_COM_values(string name, int file, int com)
    {
        Assert.Equal(file, ViExecutionSettings.ExecutionSystemFileValue(name));
        Assert.Equal(ViExecutionSettings.ExecutionSystemName(com),
                     file < 0 ? "same as caller" : ViExecutionSettings.ExecutionSystemNames[file]);
    }

    [Fact]
    public void The_four_settings_COM_cannot_reach_are_written_to_their_measured_fields()
    {
        var text = Apply(new(AutomaticErrorHandling: true, ClearIndicators: true, AutoHandleMenus: false,
                             SuspendWhenCalled: true, RunWhenOpened: true));
        var s = ViExecutionSettings.Read(text);
        Assert.True((bool?)s["automaticErrorHandling"]);
        Assert.True((bool?)s["clearIndicators"]);
        Assert.False((bool?)s["autoHandleMenus"]);
        Assert.True((bool?)s["suspendWhenCalled"]);
        Assert.True((bool?)s["runWhenOpened"]);
        Assert.Contains("""HasSetBP="1" """, text);
        Assert.Contains("""InStBit13="0" """, text);
    }

    [Fact]
    public void Unknown_names_are_refused_by_name()
    {
        var plan = ViExecutionSettings.Resolve(new(Priority: "urgent", ExecutionSystem: "gpu", Reentrancy: "pooled"));
        Assert.Equal(3, plan.Problems.Count);
    }

    /// <summary>
    /// Window behavior, Flags12 (measured 2026-11-29, request point 14 of 2026-11-28): WndBit0 modal,
    /// WndFloatUnk1 floating/auto-hide, plus WndBit10 floating. pylabview writes no attribute for
    /// an unnamed bit that is 0 - the fixture's record is MA Target.vi's as pylv_extract wrote it - so
    /// the patch ADDS WndBit0 and WndBit10 rather than reporting them missing.
    /// </summary>
    [Theory]
    [InlineData("modal", "modal", "1", "0", "0")]
    [InlineData("Floating", "floating", "0", "1", "1")]
    [InlineData("floating auto hide", "floating/auto-hide", "0", "1", "0")]
    [InlineData("default", "default", "0", "0", "0")]
    public void Window_behavior_sets_the_measured_Flags12_bits(string asked, string reads, string bit0, string float1, string bit10)
    {
        Assert.Equal("default", (string?)ViExecutionSettings.Read(Bundle)["windowBehavior"]);
        var text = Apply(new(WindowBehavior: asked));
        var flags12 = System.Text.RegularExpressions.Regex.Match(text, "<Flags12 [^>]*>").Value;
        Assert.Contains($"WndBit0=\"{bit0}\"", flags12);
        Assert.Contains($"WndFloatUnk1=\"{float1}\"", flags12);
        Assert.Contains($"WndBit10=\"{bit10}\"", flags12);
        Assert.EndsWith(" />", flags12);
        Assert.Equal(reads, (string?)ViExecutionSettings.Read(text)["windowBehavior"]);
        Assert.Single(ViExecutionSettings.Resolve(new(WindowBehavior: "dialog")).Problems);
    }

    /// <summary>
    /// A VI LabVIEW saved itself marks reentrancy with SaveParallel, not IsReentrant: the two
    /// Execution records are pylv_extract's of VIs LabVIEW 2026 saved for 2023 (Fixtures\reader\
    /// reentrancy), which LabVIEW reads over COM as preallocated and as shared clones. Reading
    /// IsReentrant alone called both "none" (a user report, 2026-12-20).
    /// </summary>
    [Theory]
    [InlineData("""IsReentrant="0" CloseAfterCall="0" PooledReentrancy="0" LoadFP="0" SaveParallel="1" """, "preallocated")]
    [InlineData("""IsReentrant="0" CloseAfterCall="0" PooledReentrancy="1" LoadFP="0" SaveParallel="1" """, "shared")]
    public void A_VI_LabVIEW_saved_reentrant_reads_reentrant(string bits, string reads)
    {
        var record = Bundle.Replace("""IsReentrant="0" PooledReentrancy="0" HasSetBP="0" RunOnOpen="0" IsSubroutine="0" SaveParallel="0" """,
                                    bits + """HasSetBP="0" RunOnOpen="0" IsSubroutine="0" """);
        Assert.NotEqual(Bundle, record);
        Assert.Equal(reads, (string?)ViExecutionSettings.Read(record)["reentrancy"]);
    }

    [Fact]
    public void Non_reentrant_clears_the_bit_LabVIEW_saved_reentrancy_in()
    {
        var saved = Bundle.Replace("""IsReentrant="0" PooledReentrancy="0" """, """IsReentrant="0" PooledReentrancy="1" """)
                          .Replace("""SaveParallel="0" """, """SaveParallel="1" """);
        Assert.Equal("shared", (string?)ViExecutionSettings.Read(saved)["reentrancy"]);
        var plan = ViExecutionSettings.Resolve(new(Reentrancy: "none"));
        var (text, _, notFound) = ViExecutionSettings.PatchText(saved, plan.Fields);
        Assert.Empty(notFound);
        Assert.Contains("""SaveParallel="0" """, text);
        Assert.Equal("none", (string?)ViExecutionSettings.Read(text)["reentrancy"]);
    }

    [Fact]
    public void A_record_without_the_field_is_reported_not_half_patched()
    {
        var plan = ViExecutionSettings.Resolve(new(ClearIndicators: true));
        var (_, set, notFound) = ViExecutionSettings.PatchText(Bundle.Replace(" ClearIndMask=\"0\"", ""), plan.Fields);
        Assert.Empty(set);
        Assert.Equal(["Execution2.ClearIndMask"], notFound);
    }
}
