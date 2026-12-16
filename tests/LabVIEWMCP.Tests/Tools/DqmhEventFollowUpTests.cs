using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// The two steps every DQMH event tool takes after Delacor's scripting (2026-12-16): the 7.x tester
/// frame of a broadcast is finished, and the module's VIs that link a changed event cluster are saved.
/// Run live on DQMH 7.1.2 the same day (docs/dqmh-scripting.md section 10).
/// </summary>
public class DqmhEventFollowUpTests
{
    private static List<DqmhTools.Argument> Args(params (string Name, string Type)[] args) =>
        [.. args.Select(a => new DqmhTools.Argument(a.Name, a.Type))];

    [Theory]
    [InlineData("double", "%g")]
    [InlineData("int32", "%d")]
    [InlineData("uint8", "%d")]
    [InlineData("string", "%s")]
    public void The_first_number_or_text_goes_into_the_status(string type, string code)
    {
        var (field, format) = DqmhHeadless.TesterBroadcastText("Level Logged", Args(("Ok", "bool"), ("Peak", type), ("Count", "int32")));
        Assert.Equal("Peak", field);
        Assert.Equal($"Level Logged - Peak: {code}", format);
    }

    [Fact]
    public void Without_one_the_events_time_stamp_does()
    {
        Assert.Equal(("Time", "Alarm - received at %d ms"), DqmhHeadless.TesterBroadcastText("Alarm", []));
        // an enum's AIXML type begins with uint16: it is not a number here
        Assert.Equal("Time", DqmhHeadless.TesterBroadcastText("Alarm", Args(("Mode", "uint16{Off,On}"), ("Data", "array{double}"))).Field);
    }

    [Fact]
    public void A_percent_sign_in_a_name_is_no_format_code() =>
        Assert.Equal("Range 100%% Seen - Low %%: %g",
            DqmhHeadless.TesterBroadcastText("Range 100% Seen", Args(("Low %", "double"))).Format);

    /// <summary>The selector's leading bracket was taken for XML on the way in, and nothing ran
    /// (the first live run): the value carries none, the helper adds them.</summary>
    [Fact]
    public void The_user_event_is_sent_without_brackets_and_the_helper_adds_them()
    {
        Assert.Equal("Heater Broadcast Events.Alarm", DqmhHeadless.TesterUserEvent("Heater", "Alarm"));
        var doc = XDocument.Load(RepoTree.Path("scripts", DqmhHeadless.TesterBroadcastHelper + ".xml"));
        var constants = doc.Descendants("Constant").Select(c => (string?)c.Attribute("value")).ToList();
        Assert.Contains(" <", constants);
        Assert.Contains(">: User Event ", constants);
    }

    /// <summary>The caller sends these names; a renamed control would leave its default in silence.</summary>
    [Fact]
    public void The_helper_has_the_controls_and_indicators_the_tool_uses()
    {
        var doc = XDocument.Load(RepoTree.Path("scripts", DqmhHeadless.TesterBroadcastHelper + ".xml"));
        var controls = doc.Descendants("Control").Select(c => (string?)c.Attribute("_name")).ToHashSet();
        foreach (var name in new[] { "Tester VI Path", "User Event", "Placeholder", "New Format", "Field", "Delete Text Pattern" })
            Assert.Contains(name, controls);
        var indicators = doc.Descendants("Indicator").Select(c => (string?)c.Attribute("_name")).ToHashSet();
        foreach (var name in new[] { "Frame Index", "Constant Index", "Connected", "Texts Deleted" })
            Assert.Contains(name, indicators);
    }

    /// <summary>Uses.vi binds Mode.ctl, Plain.vi has the same enum without the link.</summary>
    [Fact]
    public void Only_an_unwritten_caller_of_a_changed_typedef_is_stale()
    {
        var root = Directory.CreateTempSubdirectory("typedef-callers").FullName;
        try
        {
            foreach (var file in Directory.EnumerateFiles(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "typedef-callers")))
                File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
            var project = Path.Combine(root, "P.lvproj");
            File.WriteAllText(project, """
                <?xml version='1.0' encoding='UTF-8'?>
                <Project Type="Project" LVVersion="26008000"><Item Name="My Computer" Type="My Computer">
                <Item Name="Mode.ctl" Type="VI" URL="../Mode.ctl"/><Item Name="Uses.vi" Type="VI" URL="../Uses.vi"/>
                <Item Name="Plain.vi" Type="VI" URL="../Plain.vi"/></Item></Project>
                """);
            string ctl = Path.Combine(root, "Mode.ctl"), uses = Path.Combine(root, "Uses.vi");
            Assert.Equal([uses], DqmhHeadless.StaleTypedefCallers(project, root, [], [ctl]));
            // written by the scripting itself: nothing to save again
            Assert.Empty(DqmhHeadless.StaleTypedefCallers(project, root, [], [ctl, uses]));
            // no typedef changed, or it is a new one
            Assert.Empty(DqmhHeadless.StaleTypedefCallers(project, root, [ctl], []));
            // another module's folder is not this call's
            Assert.Empty(DqmhHeadless.StaleTypedefCallers(project, Path.Combine(root, "Other"), [], [ctl]));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void A_batch_entry_names_the_two_steps_only_where_they_failed()
    {
        static JsonObject Answer(bool wired, string notSaved) => JsonNode.Parse(
            $$$"""{"ok":true,"testerBroadcastFrame":{"ran":true,"wired":{{{(wired ? "true" : "false")}}}},"typedefCallers":{"saved":["a"],"notSaved":[{{{notSaved}}}]}}""")!.AsObject();
        var fine = DqmhBatch.CompactEvent("A", Answer(true, ""));
        Assert.Null(fine["testerBroadcastFrame"]);
        Assert.Null(fine["typedefCallersNotSaved"]);
        var failed = DqmhBatch.CompactEvent("A", Answer(false, "\"b\""));
        Assert.NotNull(failed["testerBroadcastFrame"]);
        Assert.Equal("b", failed["typedefCallersNotSaved"]!.AsArray().Single()!.GetValue<string>());
    }
}
