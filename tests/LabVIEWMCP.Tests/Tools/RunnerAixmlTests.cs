using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// The Caraya suite runner, generated instead of hand-authored.
///
/// WHY IT EXISTS. Measured 2026-08-30 over a three-class, five-suite cold build: authoring,
/// generating and debugging the runner took 186 s of wall clock against 6.1 s inside LabVIEW - a
/// fifth of the whole 920 s run, spent writing AIXML whose shape never varies. Only the file names
/// differ between runs.
///
/// The expected shape is not invented here: it was exported from a runner that had been built by
/// hand, run a five-suite report, and been proven able to fail.
/// </summary>
public sealed class RunnerAixmlTests
{
    private static string Runner(params string[] relative) =>
        TestTools.CarayaRunnerAixml(@"C:\temp\Suite\Run Suite Tests.vi", relative, "Suite-TestReport.xml");

    /// <summary>
    /// `Current VI's Path` -> `Strip Path` -> a `Build Path` for each test is what makes the folder
    /// movable. A runner holding absolute constants breaks the first time anyone copies it, and it
    /// breaks at run time with Error 7 rather than at edit time.
    /// </summary>
    [Fact]
    public void Every_path_is_built_from_the_runners_own_location()
    {
        var xml = Runner("Test One.vi", "Test Two.vi");

        Assert.Contains("<Node _name=\"Current VI's Path\"", xml, StringComparison.Ordinal);
        Assert.Contains($"<Node _name=\"Strip Path\" inputs=\"path:{TestTools.UidBase}.path\"", xml,
                        StringComparison.Ordinal);
        // One Build Path in the loop for the tests, one for the report, both from the stripped path.
        Assert.Equal(2, xml.Split("_name=\"Build Path\"").Length - 1);
        Assert.Equal(1 + 2, xml.Split($"{TestTools.UidBase + 10}.stripped path").Length - 1);
        Assert.DoesNotContain(@"C:\temp\Suite", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void The_test_names_become_the_wired_constants()
    {
        var xml = Runner("Test One.vi", "Sub\\Test Two.vi");

        Assert.Contains("value=\"[Test One.vi,Sub\\5CTest Two.vi]\"", xml, StringComparison.Ordinal);
        Assert.Contains("value=\"Suite-TestReport.xml\"", xml, StringComparison.Ordinal);
    }

    /// <summary>
    /// A TEST IN A SUBFOLDER USED TO BREAK THE WHOLE RUNNER, and the assertion above is what let
    /// it ship: it expected the raw separator, so the test agreed with the defect.
    ///
    /// Measured 2026-09-07 on two one-constant probes put through the real validator:
    /// <c>value="Bicycle\5CTest Bicycle.vi"</c> answers <c>errorCode 0</c> in 72 ms, while
    /// <c>value="Bicycle\Test Bicycle.vi"</c> answers <c>Error 42 ... "values in the input are not
    /// escaped correctly"</c> and names the string. In the field the whole runner was refused and
    /// nothing was written, on the first run that ever put test VIs in per-class subfolders -
    /// which the one-agent-one-output-directory rule requires, so this is the normal layout and
    /// not an exotic one.
    ///
    /// A flat folder cannot see the fault: the relative path is then a bare file name.
    /// </summary>
    [Fact]
    public void A_test_in_a_subfolder_escapes_its_separator()
    {
        var xml = Runner("Bicycle\\Test Bicycle.vi", "Offroad Bicycle\\Test Offroad.vi");

        Assert.Contains("value=\"[Bicycle\\5CTest Bicycle.vi,Offroad Bicycle\\5CTest Offroad.vi]\"", xml,
                        StringComparison.Ordinal);

        // The fault is a backslash that is NOT the start of an escape. Every one in the file must
        // now be followed by two hex digits.
        foreach (var (index, _) in xml.Select((c, i) => (i, c)).Where(p => p.c == '\\'))
            Assert.Matches("^[0-9A-F]{2}", xml[(index + 1)..Math.Min(index + 3, xml.Length)]);
    }

    /// <summary>Only the TESTS go into the array - the report path is a separate Build Path whose
    /// output feeds `Report Path` and the indicator, and putting it in the array would make Caraya
    /// try to run the report as a test.</summary>
    [Fact]
    public void The_array_holds_the_tests_and_not_the_report()
    {
        var xml = Runner("A.vi", "B.vi", "C.vi");

        Assert.Contains("value=\"[A.vi,B.vi,C.vi]\"", xml, StringComparison.Ordinal);
        Assert.Contains($"VI Refnums:{TestTools.UidBase + 75}.value", xml, StringComparison.Ordinal);
        Assert.Contains($"Report Path:{TestTools.UidBase + 299}.appended path", xml,
                        StringComparison.Ordinal);
    }

    /// <summary>TRUE opens Caraya's modal report dialog, and a modal dialog stops LabVIEW's whole
    /// gRPC service until a human dismisses it - which in an unattended run is nobody.</summary>
    [Fact]
    public void Interactive_is_false()
    {
        var xml = Runner("A.vi");

        Assert.Contains("_name=\"Interactive (T)\"", xml, StringComparison.Ordinal);
        Assert.Contains($"type=\"bool\" uid=\"{TestTools.UidBase + 50}\" uid_parent=\"root\" " +
                        "value=\"false\"", xml, StringComparison.Ordinal);
        Assert.Contains($"Interactive (T):{TestTools.UidBase + 50}.value", xml,
                        StringComparison.Ordinal);
    }

    /// <summary>A polymorphic call: `target` is the wrapper, `instance` picks the member. VI
    /// REFNUMS, NOT PATHS: the Array Path instance looks for the tests once per path, each time
    /// through the test's whole hierarchy on disk - 24.0 s against 1.9 s for 18 test VIs with the
    /// same 456 tests (measured 2027-01-01).</summary>
    [Fact]
    public void The_call_names_the_wrapper_and_the_vi_refnum_array_instance()
    {
        var xml = Runner("A.vi");

        Assert.Contains(@"target=""Caraya.lvlib\3ARun Tests.vi""", xml, StringComparison.Ordinal);
        Assert.Contains(@"instance=""Caraya.lvlib\3ARun Test (VIRefnum Array).vi""", xml,
                        StringComparison.Ordinal);
        // The unwired terminals are named too, which is the shape the export has.
        Assert.Contains("Inspect Recursively (T):,error in:", xml, StringComparison.Ordinal);
    }

    /// <summary>Caraya's VIRefnum Array instance drops a refnum that is not valid and says nothing, so
    /// a test file that is gone would be a green suite with one test less. Every open's error goes
    /// into the call, and the references are closed after it.</summary>
    [Fact]
    public void A_test_that_cannot_be_opened_stops_the_run()
    {
        var vi = System.Xml.Linq.XElement.Parse(Runner("A.vi", "B.vi"));
        System.Xml.Linq.XElement Node(string name) =>
            vi.Descendants("Node").Single(n => (string?)n.Attribute("_name") == name);
        System.Xml.Linq.XElement FedBy(string source) => vi.Descendants("Tunnel")
            .Single(t => (string?)t.Attribute("inputs") == "value:" + source);

        var open = (string?)Node("Open VI Reference").Attribute("uid");
        var errors = FedBy($"{open}.error out");
        Assert.Equal("index", (string?)errors.Attribute("mode"));
        var merge = Node("Merge Errors");
        Assert.Contains($"error in:{(string?)errors.Attribute("uid")}.value", (string?)merge.Attribute("inputs"));
        var call = vi.Element("Call")!;
        Assert.Contains($"error in:{(string?)merge.Attribute("uid")}.error out", (string?)call.Attribute("inputs"));

        // closed after the run: the close waits for the call's error out
        var closeLoop = Node("Close Reference").Parent;
        Assert.Same(closeLoop, FedBy($"{(string?)call.Attribute("uid")}.error out").Parent);
    }

    /// <summary>A suite of forty tests must not have a name constant's uid collide with a node's -
    /// the two blocks are spaced apart for exactly that reason. 100 and more: the blocks were a
    /// fixed 100 wide until 2026-11-29, and a field build's runner of more than 100 tests got the
    /// same uid on a name constant and a Build Path (4300+i against 4400+i).</summary>
    [Theory]
    [InlineData(40)]
    [InlineData(100)]
    [InlineData(150)]
    public void A_large_suite_does_not_collide_uids(int tests)
    {
        var many = Enumerable.Range(1, tests).Select(i => $"Test {i}.vi").ToArray();
        var xml = TestTools.CarayaRunnerAixml(@"C:\temp\Suite\Run.vi", many, "R.xml");

        var uids = System.Text.RegularExpressions.Regex.Matches(xml, "uid=\"(\\d+)\"")
            .Select(m => m.Groups[1].Value)
            .ToList();
        Assert.Equal(uids.Count, uids.Distinct().Count());
    }

    /// <summary>The paths are built in ONE For Loop over ONE names array, whatever the size: the
    /// Strip Path output fanned out to 150 Build Paths needed 577 wire joints, and the composer's fan
    /// table holds 255 (measured 2026-11-29).</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(150)]
    public void A_suite_of_any_size_builds_its_paths_in_a_loop(int tests)
    {
        var many = Enumerable.Range(1, tests).Select(i => $@"Tests\Test {i}, part.vi").ToArray();
        var xml = TestTools.CarayaRunnerAixml(@"C:\temp\Suite\Run.vi", many, "R.xml");

        Assert.Contains("_name=\"For Loop\"", xml, StringComparison.Ordinal);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(xml, "_name=\"Build Path\"").Count);
        Assert.DoesNotContain("Build Array", xml, StringComparison.Ordinal);
        // the comma inside a name is text, the backslash the AIXML escape
        Assert.Contains($@"Tests\5CTest {tests}\2C part.vi]", xml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"C:\temp\Suite\Run.vi", @"C:\temp\Suite\Test One.vi", "Test One.vi")]
    [InlineData(@"C:\temp\Suite\Run.vi", @"C:\temp\Suite\Tests\Test One.vi", @"Tests\Test One.vi")]
    public void A_test_under_the_runner_is_relative(string runner, string test, string want) =>
        Assert.Equal(want, TestTools.RelativeToRunner(runner, test));

    /// <summary>
    /// Refused rather than written as an absolute constant. `..\..\Other\Test.vi` generates happily
    /// and strands the suite the first time the folder is copied, which is a run-time Error 7 with
    /// nothing in the report to say which path it was.
    /// </summary>
    [Theory]
    [InlineData(@"C:\temp\Suite\Run.vi", @"C:\temp\Other\Test One.vi")]
    [InlineData(@"C:\temp\Suite\Run.vi", @"D:\Elsewhere\Test One.vi")]
    public void A_test_outside_the_runners_folder_has_no_relative_form(string runner, string test) =>
        Assert.Null(TestTools.RelativeToRunner(runner, test));
}
