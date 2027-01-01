using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_vi_terminals and lvai_convert_vi_to_aixml on the pylabview backend, given a VI INSIDE an
/// .llb CONTAINER FILE (2026-10-15). Both answered FileNotFoundException / an empty read before:
/// the server checked File.Exists, which is false for every member of a container, and vi2aixml.py
/// read only real files. The reader now materializes the member through resolve.py - the
/// container extracted once into the llb cache - and reads that.
///
/// The VIs are real installed files, so each test SKIPS where its .llb is not installed or the
/// bundled interpreter is missing, as PylabviewLlbContainerTests does. The reader is the real one
/// (no stand-in): NI's service, which these tests once checked was never asked, is gone (2026-12-21).
/// </summary>
public sealed class PylabviewLlbMemberReadTests
{
    private static readonly string DaqmxClearTask =
        Path.Combine(InstalledLabView.Addons, @"nidaqmx\1\vi.lib\DAQmx\configure\task.llb\DAQmx Clear Task.vi");

    private static string? EasyXmlEscape() =>
        Directory.Exists(InstalledLabView.Ni)
            ? Directory.EnumerateDirectories(InstalledLabView.Ni, "LabVIEW 20*")
                .Select(d => Path.Combine(d, "vi.lib", "addons", "_JKI Toolkits", "EasyXML", "JKI_EasyXML.llb"))
                .Where(File.Exists)
                .Select(llb => Path.Combine(llb, "Escape-Unescape String for XML__JKI EasyXML.vi"))
                .FirstOrDefault()
            : null;

    private static bool Ready(string? member) =>
        member is not null && AixmlComposer.Locate(out _) is not null && LlbPath.Split(member) is not null;

    [Fact]
    public async Task Terminals_of_a_DAQmx_VI_inside_task_llb_are_read()
    {
        if (!Ready(DaqmxClearTask)) return;

        var result = await new InspectTools().ViTerminalsAsync(DaqmxClearTask);

        Assert.Contains("task in", result);
        Assert.Contains("error out", result);
        Assert.Contains(@"target=""DAQmx Clear Task.vi""", result);
        Assert.Contains("vi2aixml.py", result);
    }

    /// <summary>The same VI by its NAME alone, found through the .llb container as a Call finds it.</summary>
    [Fact]
    public async Task Terminals_of_a_DAQmx_VI_are_read_by_its_name()
    {
        if (!Ready(DaqmxClearTask)) return;

        var result = await new InspectTools().ViTerminalsAsync("DAQmx Clear Task.vi");

        Assert.StartsWith("File: ", result);
        Assert.Contains(@"task.llb\DAQmx Clear Task.vi", result);
        Assert.Contains("task in", result);
    }

    /// <summary>
    /// The lookup the Boiler's test agent made by shell (2027-01-01), a library member by its bare name, and a
    /// name with a word missing.
    /// </summary>
    [Theory]
    [InlineData("Search and Replace Pattern.vi", "Search and Replace Pattern.vi", "regular expression (&quot;&quot;):")]
    [InlineData("FFT.vi", "NI_AALPro.lvlib:FFT.vi", "instance=")]
    public async Task An_installed_VI_is_found_by_the_name_the_palette_prints(string name, string target, string terminal)
    {
        if (EasyXmlEscape() is null || AixmlComposer.Locate(out _) is null) return;

        var result = await new InspectTools().ViTerminalsAsync(name);

        Assert.Contains($"Call target: {target}", result);
        Assert.Contains(terminal, result);
    }

    [Fact]
    public async Task A_name_with_a_word_missing_answers_the_names_like_it()
    {
        if (EasyXmlEscape() is null || AixmlComposer.Locate(out _) is null) return;

        var result = await new InspectTools().ViTerminalsAsync("Search and Replace");

        Assert.Equal("viNameNotFound", Res.Str(result, "errorKind"));
        Assert.Contains("Search and Replace Pattern.vi", result);
    }

    [Fact]
    public async Task Terminals_of_a_JKI_EasyXML_VI_inside_its_llb_are_read()
    {
        var member = EasyXmlEscape();
        if (!Ready(member)) return;

        var result = await new InspectTools().ViTerminalsAsync(member!);

        Assert.Contains("Action (Escape)", result);
        Assert.Contains("String out", result);
    }

    [Fact]
    public async Task Convert_reads_a_member_under_its_own_name()
    {
        if (!Ready(DaqmxClearTask)) return;
        using var dir = new TempTree("lvai-llb-member");
        var output = dir.PathOf("clear-task.xml");

        var result = await new AixmlTools().ConvertViToAixmlAsync(
            DaqmxClearTask, output, maxContentChars: 0);

        Assert.Equal(0, Res.Int(result, "errorCode"));
        Assert.Contains(@"_name=""DAQmx Clear Task.vi""", File.ReadAllText(output));
    }

    /// <summary>A member name the container does not hold is refused naming the container.</summary>
    [Fact]
    public async Task A_member_the_llb_does_not_hold_is_refused_by_name()
    {
        if (!Ready(DaqmxClearTask)) return;
        var absent = Path.Combine(Path.GetDirectoryName(DaqmxClearTask)!, "No Such Member 7f3k.vi");

        var result = await new InspectTools().ViTerminalsAsync(absent);

        Assert.Equal("exportFailed", Res.Str(result, "errorKind"));
        Assert.Contains("holds no member", Res.Str(result, "error"));
    }
}
