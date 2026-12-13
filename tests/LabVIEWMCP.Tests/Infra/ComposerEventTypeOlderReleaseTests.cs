using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The event type enum, vi.lib's `lveventtype.ctl`, is written as the TARGET's (issue #212). The
/// parts carry LabVIEW 2026's list of 68 items; LabVIEW 2025 Q3's lacks `URL Change?`, and LabVIEW
/// 2025 reported an Event Structure GetHandledEvents/SetHandledEvents Invoke Node composed with the
/// 2026 list as `Bad linkage to method information`. aixml2vi.py's retarget_version now drops the
/// items a target does not have (drop_newer_event_types) from the consolidated types, so every
/// part that embeds the typedef is covered - the Invoke Nodes, the Event Data Node's `Type`, the
/// Event Structure, Flush Event Queue.
///
/// Read from the FILE: each probe composed for 25 and 26, extracted again with pylabview. Measured
/// in LabVIEW 2026 on 2026-12-13: the SetHandledEvents probe composed for 25 is broken only by its
/// unwired FrameIndex (as the reporter saw in LabVIEW 2025 with 2025 parts), the user-event
/// skeleton for 25 is executable. No LabVIEW 2025 is installed here. SKIPS where the bundled
/// interpreter or the composer is missing.
/// </summary>
public sealed class ComposerEventTypeOlderReleaseTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "evtype-" + Guid.NewGuid().ToString("n")[..8]);

    public ComposerEventTypeOlderReleaseTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    // the issue's minimal probe
    private const string SetHandledEvents = """
        <VI _name="m-SetHandledEvents.vi" description="one invoke node on an event structure reference">
          <Constant _name="es" outputs="value:4300.value" type="ref{LV.EventStructure}" uid="4300" uid_parent="root" value=""/>
          <Node _name="Invoke Node" target="SetHandledEvents" type="{LV.EventStructure}" inputs="reference:4300.value,error in (no error):,FrameIndex:,StaticAppVIEvents:,StaticControlEvents:,DynamicEvents:" outputs="reference out:,error out:4310.err" uid="4310" uid_parent="root"/>
          <Indicator _name="error out" inputs="value:4310.err" type="cluster{bool.status,int32.code,string.source}" uid="4320" uid_parent="root" value="[false,0,]"/>
        </VI>
        """;

    private static readonly string UserEventSkeleton =
        Path.Combine(RepoTree.Root, "scripts", "aixml-skeletons", "user-event-two-loops.xml");

    /// <summary>Compose for LabVIEW 20<paramref name="major"/>, extract the VI again, and answer
    /// the item lists of every `lveventtype.ctl` in its consolidated types.</summary>
    private async Task<List<List<string>>?> EventTypeListsAsync(string document, string name, int major)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        var xml = Path.Combine(_dir, $"{name}{major}.xml");
        var vi = Path.Combine(_dir, $"{name}{major}.vi");
        await File.WriteAllTextAsync(xml, document);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            ["--parts", setup.PartsDirectory, "--lv-version", major.ToString(System.Globalization.CultureInfo.InvariantCulture), xml, vi],
            300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);

        var back = Path.Combine(_dir, $"x-{name}{major}", "a.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(back)!);
        var extract = await PyLabview.RunAsync(setup.Bundle, setup.Bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", back], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);

        var vctp = System.Xml.Linq.XDocument.Load(back).Root!.Element("VCTP")!;
        return vctp.Descendants("TypeDesc")
            .Where(td => (string?)td.Attribute("Type") == "TypeDef"
                         && (string?)td.Element("Label")?.Attribute("Text") == "lveventtype.ctl")
            .Select(td => td.Descendants("EnumLabel").Select(e => e.Value).ToList())
            .ToList();
    }

    [Theory]
    [InlineData("set")]
    [InlineData("userevent")]
    public async Task The_event_type_enum_is_the_targets(string probe)
    {
        var document = probe == "set" ? SetHandledEvents : await File.ReadAllTextAsync(UserEventSkeleton);
        if (await EventTypeListsAsync(document, probe, 25) is not { } for25) return;
        var for26 = (await EventTypeListsAsync(document, probe, 26))!;

        Assert.NotEmpty(for25);
        Assert.Equal(for25.Count, for26.Count);
        for (var i = 0; i < for26.Count; i++)
        {
            Assert.Equal(68, for26[i].Count);
            Assert.Equal("URL Change?", for26[i][65]);
            Assert.Equal(67, for25[i].Count);
            Assert.DoesNotContain("URL Change?", for25[i]);
            // nothing else changes: the 2025 list is the 2026 one without that item
            Assert.Equal(for26[i].Where(l => l != "URL Change?"), for25[i]);
        }
    }
}
