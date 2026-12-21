using System.Buffers.Binary;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_set_vi_icon on LabVIEW's route: compose the helper, run it over ActiveX, then judge the
/// outcome from the filesystem. Two things therefore need pinning that a thin wrapper would not:
/// what actually reaches LabVIEW, and the verdict logic - `verified`, a read-back file written
/// during the call, is the contract. LabVIEW is the test's stand-in (PyLabviewStandIn) since NI's
/// service was removed (2026-12-21); the file route has its own tests (ViIconFileRouteTests).
/// </summary>
public sealed class IconToolsTests : IDisposable
{
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();

    /// <summary>The helper's panel as the reader would list it: the three paths it is given.</summary>
    public IconToolsTests() => _lv.Panel =
    [
        new AixmlComposer.PanelItem("VI Path", "path", false),
        new AixmlComposer.PanelItem("Icon File Path", "path", false),
        new AixmlComposer.PanelItem("Read Back Path", "path", false),
    ];

    private static IconTools Tool() => new(PyLabviewStandIn.NoService());

    /// <summary>The run writes the read-back file, as the helper does as its last act.</summary>
    private void RunWritesReadBack() => _lv.OnRun = (_, inputs, names) =>
    {
        var readBack = (string)inputs.Single(i => i.Name == "Read Back Path").Text;
        File.Copy(WritePng("icon-written.png"), readBack, overwrite: true);
        return new LabViewCom.RunResult(1, true, true, false, 1, [], []);
    };

    private readonly string _dir = Directory.CreateTempSubdirectory("lvai-icon-tests").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string At(string name) => Path.Combine(_dir, name);

    private string WriteVi(string name = "Target.vi")
    {
        var path = At(name);
        File.WriteAllText(path, "not really a VI, but a real file");
        return path;
    }

    /// <summary>
    /// A 24-byte file that is a valid-enough PNG for the header reader: signature plus the
    /// start of IHDR. Writing a real image would need an imaging dependency the server does
    /// not have - and does not need, since only width and height are ever read.
    /// </summary>
    private string WritePng(string name, int width = 32, int height = 32)
    {
        var path = At(name);
        var bytes = new byte[24];
        ReadOnlySpan<byte> header = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
                                     0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52];
        header.CopyTo(bytes);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>The shipped helper, located in the repository rather than next to the exe.</summary>
    private static string ShippedHelperAixml() =>
        Res.FindRepoFile($"scripts/{IconTools.HelperAixmlFileName}")
        ?? throw new InvalidOperationException(
            $"scripts/{IconTools.HelperAixmlFileName} is missing from the repository.");

    /// <summary>
    /// Stand in for the read-back PNG the helper writes as its last act, planted BEFORE the call - what the tool must then decide is whether
    /// it is fresh enough to count as evidence.
    /// </summary>
    private string PlantReadBack(string name = "readback.png", TimeSpan? age = null)
    {
        var path = WritePng(name);
        if (age is { } old) File.SetLastWriteTimeUtc(path, DateTime.UtcNow - old);
        return path;
    }

    [Fact]
    public async Task Passes_the_three_paths_the_helper_expects()
    {
        var vi = WriteVi();
        var icon = WritePng("icon.png");

        await Tool().SetViIconAsync(vi, icon, At("readback.png"), At("helper.vi"), ShippedHelperAixml(), route: "labview");

        var (helper, inputs, _) = Assert.Single(_lv.RunCalls);
        Assert.EndsWith(Path.ChangeExtension(IconTools.HelperAixmlFileName, ".vi"), helper);
        Assert.Equal(vi, inputs.Single(i => i.Name == "VI Path").Text);
        Assert.Equal(icon, inputs.Single(i => i.Name == "Icon File Path").Text);
        Assert.Equal(At("readback.png"), inputs.Single(i => i.Name == "Read Back Path").Text);
    }

    [Fact]
    public async Task A_fresh_read_back_file_is_what_makes_the_run_verified()
    {
        RunWritesReadBack();

        var result = await Tool().SetViIconAsync(
            WriteVi(), WritePng("icon.png"), At("readback.png"), At("helper.vi"), ShippedHelperAixml(), route: "labview");

        Assert.True(Res.Bool(result, "verified"));           // the contract...
        Assert.True(Res.Bool(result, "ok"));                 // ...and the answer says so
        Assert.Equal("ActiveX", Res.Str(result, "via"));
        Assert.Equal("32x32", Res.Str(result, "readBackSize"));
        Assert.True(Res.IsNull(result, "run"));
    }

    [Fact]
    public async Task A_stale_read_back_file_is_not_mistaken_for_success()
    {
        // The dangerous case: a leftover file from an earlier run would otherwise "prove"
        // that an icon was applied when nothing happened at all.
        var stale = PlantReadBack(age: TimeSpan.FromHours(1));

        var result = await Tool().SetViIconAsync(
            WriteVi(), WritePng("icon.png"), stale, At("helper.vi"), ShippedHelperAixml(), route: "labview");

        Assert.False(Res.Bool(result, "verified"));
        Assert.Contains("NOT applied", Warnings(result));
    }

    [Fact]
    public async Task A_missing_read_back_file_is_reported_as_unverified()
    {
        var result = await Tool().SetViIconAsync(
            WriteVi(), WritePng("icon.png"), At("never-written.png"), At("helper.vi"),
            ShippedHelperAixml(), route: "labview");

        Assert.False(Res.Bool(result, "verified"));
        Assert.False(Res.Bool(result, "ok"));                // control: unverified is not ok
        Assert.Equal(0, Res.Long(result, "readBackBytes"));
        Assert.False(Res.IsNull(result, "run"));             // the helper's own answer, to read why
    }

    [Fact]
    public async Task A_missing_vi_fails_before_labview_is_touched()
    {
        var result = await Tool().SetViIconAsync(
            At("no-such.vi"), WritePng("icon.png"), At("r.png"), At("helper.vi"),
            ShippedHelperAixml(), route: "labview");

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal("FileNotFoundException", Res.Str(result, "errorKind"));
        Assert.Equal(0, _lv.Runs);
        Assert.Equal(0, _lv.Composes);
    }

    [Fact]
    public async Task A_missing_icon_image_fails_before_labview_is_touched()
    {
        var result = await Tool().SetViIconAsync(
            WriteVi(), At("no-such.png"), At("r.png"), At("helper.vi"), ShippedHelperAixml(), route: "labview");

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal(0, _lv.Runs);
    }

    [Fact]
    public async Task A_missing_helper_aixml_says_which_file_it_wanted()
    {
        var result = await Tool().SetViIconAsync(
            WriteVi(), WritePng("icon.png"), At("r.png"), At("helper.vi"), At("gone.xml"), route: "labview");

        Assert.False(Res.Bool(result, "ok"));
        Assert.Contains("gone.xml", Res.Str(result, "error"));
        Assert.Equal(0, _lv.Composes);
    }

    [Fact]
    public async Task A_helper_the_composer_refuses_runs_nothing()
    {
        _lv.OnCompose = (_, _) => PyLabviewStandIn.Refused("UNSUPPORTED: node X");

        var result = await Tool().SetViIconAsync(
            WriteVi(), WritePng("icon.png"), At("r.png"), At("helper.vi"), ShippedHelperAixml(), route: "labview");

        Assert.Equal("helperNotComposable", Res.Str(result, "errorKind"));
        Assert.Equal(0, _lv.Runs);
    }

    [Fact]
    public async Task The_read_back_directory_is_created_because_labview_will_not()
    {
        // LabVIEW's file write fails with Error 7 rather than creating a directory.
        var nested = At(@"deep\deeper\readback.png");

        await Tool().SetViIconAsync(
            WriteVi(), WritePng("icon.png"), nested, At(@"helpers\helper.vi"), ShippedHelperAixml(), route: "labview");

        Assert.True(Directory.Exists(Path.GetDirectoryName(nested)));
    }

    [Fact]
    public async Task Reports_the_vi_size_before_and_after_so_a_resave_is_visible()
    {
        var vi = WriteVi();
        _lv.OnRun = (_, _, _) =>
        {
            File.AppendAllText(vi, " - saved with an icon");
            return new LabViewCom.RunResult(1, true, true, false, 1, [], []);
        };
        var before = new FileInfo(vi).Length;

        var result = await Tool().SetViIconAsync(
            vi, WritePng("icon.png"), PlantReadBack(), At("helper.vi"), ShippedHelperAixml(), route: "labview");

        Assert.Equal(before, Res.Long(result, "viBytesBefore"));
        Assert.Equal(new FileInfo(vi).Length, Res.Long(result, "viBytesAfter"));
        Assert.True(Res.Bool(result, "viResaved"));
    }

    // ---- drawing the icon here instead of making the caller produce a PNG ----
    // Measured motive: an agent drawing the bitmap through PowerShell and System.Drawing cost
    // 12.5 s of a 455 s generation, plus a whole extra tool call. See docs/aixml-reference.md.

    private static string Warnings(string result) =>
        string.Join(" ", Res.Arr(result, "warnings").Select(w => w!.GetValue<string>()));

    [Fact]
    public async Task Draws_the_icon_from_lines_and_sends_that_file_to_labview()
    {
        RunWritesReadBack();

        var result = await Tool().SetViIconAsync(
            WriteVi(), iconImagePath: null, readBackPath: At("readback.png"), helperViPath: At("helper.vi"),
            helperAixmlPath: ShippedHelperAixml(), line1: "DAQ", line2: "3AI", line3: "TDMS", route: "labview");

        var drawn = Res.Str(result, "iconImagePath")!;
        Assert.True(Res.Bool(result, "iconRendered"));
        Assert.True(File.Exists(drawn), $"no icon was written at '{drawn}'");
        // what reaches LabVIEW must be the file that was drawn, not a path only in the answer
        Assert.Equal(drawn, Assert.Single(_lv.RunCalls).Inputs.Single(i => i.Name == "Icon File Path").Text);
        Assert.Equal("", Warnings(result));   // a plain 5-char, 3-line icon warrants no warning
    }

    [Fact]
    public async Task A_supplied_file_wins_over_lines_and_says_so()
    {
        var icon = WritePng("icon.png");

        var result = await Tool().SetViIconAsync(
            WriteVi(), icon, At("readback.png"), At("helper.vi"), ShippedHelperAixml(),
            line1: "DAQ", route: "labview");

        Assert.False(Res.Bool(result, "iconRendered"));
        Assert.Equal(icon, Res.Str(result, "iconImagePath"));
        Assert.Contains("lines were ignored", Warnings(result));
    }

    [Fact]
    public async Task Refuses_to_run_with_neither_a_file_nor_a_line()
    {
        var result = await Tool().SetViIconAsync(
            WriteVi(), iconImagePath: null, readBackPath: At("readback.png"),
            helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml(), route: "labview");

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal("ArgumentException", Res.Str(result, "errorKind"));
        Assert.Equal(0, _lv.Runs);
    }

    [Fact]
    public async Task Warns_about_a_line_too_long_to_fit_but_still_applies_the_icon()
    {
        var result = await Tool().SetViIconAsync(
            WriteVi(), iconImagePath: null, readBackPath: At("readback.png"),
            helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml(),
            line1: "ACQUISITION", route: "labview");

        Assert.True(Res.Bool(result, "iconRendered"));
        Assert.Contains("Only the first 5", Warnings(result));
        Assert.Contains("'ACQUI'", Warnings(result));
        Assert.Equal(1, _lv.Runs);
    }

    [Fact]
    public async Task Warns_about_an_undrawable_character_and_about_a_bad_colour()
    {
        var result = await Tool().SetViIconAsync(
            WriteVi(), iconImagePath: null, readBackPath: At("readback.png"),
            helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml(),
            line1: "A_B", bannerColor: "octarine", route: "labview");

        var warnings = Warnings(result);
        Assert.Contains("cannot draw", warnings);
        Assert.Contains("'_'", warnings);
        Assert.Contains("not RRGGBB", warnings);
        Assert.Contains("006699", warnings);          // names the fallback it actually used
        Assert.True(Res.Bool(result, "iconRendered"));
    }

    [Fact]
    public async Task Says_what_labview_will_do_to_a_colour_outside_the_web_safe_cube()
    {
        var result = await Tool().SetViIconAsync(
            WriteVi(), iconImagePath: null, readBackPath: PlantReadBack(),
            helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml(),
            line1: "DAQ", bannerColor: "005A9C", route: "labview");   // real NI blue: not web-safe

        var warnings = Warnings(result);
        Assert.Contains("not web-safe", warnings);
        Assert.Contains("005A9C", warnings);
        Assert.Contains("006699", warnings);          // what it will read back as
        Assert.True(Res.Bool(result, "iconRendered"));
    }

    [Fact]
    public async Task The_default_colours_are_web_safe_so_nothing_is_warned_about()
    {
        RunWritesReadBack();

        var result = await Tool().SetViIconAsync(
            WriteVi(), iconImagePath: null, readBackPath: At("readback.png"),
            helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml(), line1: "DAQ", route: "labview");

        Assert.Equal("", Warnings(result));
    }
}
