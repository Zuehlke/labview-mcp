using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Cli;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A network path that a FILE names is not opened: a project, class, VI or contract from somebody
/// else could otherwise sign the user in to a server of its choice (security audit, 2026-12-16).
/// `server.invalid` cannot exist (RFC 2606), so a miss of the guard shows as a missing report.
/// </summary>
public sealed class NetworkPathTests : IDisposable
{
    private const string Remote = @"\\server.invalid\share";
    private readonly string _dir = Directory.CreateTempSubdirectory("netpath-").FullName;

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ } }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static Dictionary<string, JsonElement> Arguments(params (string Name, object Value)[] values) =>
        values.ToDictionary(v => v.Name, v => JsonSerializer.SerializeToElement(v.Value));

    // ------------------------------------------------------------------ the rules

    [Theory]
    [InlineData(@"\\srv\share\a\b.vi", @"\\srv\share")]
    [InlineData("//srv/share/a.vi", @"\\srv\share")]
    [InlineData(@"\/srv/share/a.vi", @"\\srv\share")]
    [InlineData(@"\\srv", @"\\srv")]
    [InlineData(@"\\?\UNC\srv\share\a.vi", @"\\srv\share")]
    [InlineData(@"//?/unc/srv/share/a.vi", @"\\srv\share")]
    [InlineData(@"\??\UNC\srv\share\a.vi", @"\\srv\share")]
    [InlineData(@"\\?\GLOBALROOT\Device\Mup\srv\share", @"\\?\GLOBALROOT\Device\Mup\srv\share")]
    [InlineData(@"C:\a\b.vi", null)]
    [InlineData(@"\\?\C:\a\b.vi", null)]
    [InlineData(@"\a\b.vi", null)]
    [InlineData("../a.vi", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_share_is_read_off_the_text(string? path, string? share) =>
        Assert.Equal(share, NetworkPaths.ShareOf(path));

    [Fact]
    public void A_share_the_call_names_is_open_and_no_other()
    {
        NetworkPaths.Enter(Arguments(("projectPath", @"\\srv\lab\App\App.lvproj"),
            ("callers", "C:\\a.vi\n\\\\srv2\\x\\b.vi"), ("cases", """[{"path":"\\\\srv3\\x\\c.vi"}]""")));

        Assert.True(NetworkPaths.MayOpen(@"\\SRV\Lab\Other\X.vi"));
        Assert.True(NetworkPaths.MayOpen(@"\\srv2\x\y.vi"));
        Assert.False(NetworkPaths.MayOpen(@"\\srv\private\X.vi"));      // same server, another share
        Assert.False(NetworkPaths.MayOpen(@"\\srv3\x\c.vi"));           // inside a JSON document
        Assert.False(NetworkPaths.MayOpen(@"\\?\GLOBALROOT\Device\Mup\srv\lab\X.vi"));
        Assert.True(NetworkPaths.MayOpen(@"Z:\App\X.vi"));              // a drive the user mapped

        NetworkPaths.Trust(@"\\srv3\x\Active.lvproj");
        Assert.True(NetworkPaths.MayOpen(@"\\srv3\x\c.vi"));
    }

    [Theory]
    [InlineData("""{ "allowedNetworkHosts": ["srv", "\\\\srv2\\lab"] }""", 2)]
    [InlineData("""{ "AllowedNetworkHosts": "srv" }""", 1)]
    [InlineData("""{ "allowedNetworkHosts": true }""", 0)]
    [InlineData("""{ "allowedNetworkHosts": [1, """, 0)]
    [InlineData("{}", 0)]
    public void The_settings_entry_is_a_list_of_servers(string json, int count) =>
        Assert.Equal(count, ServerSettings.ReadStrings(NetworkPaths.Setting, Write("settings.json", json)).Count);

    [Fact]
    public void A_path_not_allowed_does_not_exist_and_is_reported_once()
    {
        NetworkPaths.Enter(null);
        const string path = Remote + @"\x.vi";

        Assert.False(GuardedFile.Exists(path));
        Assert.False(GuardedDirectory.Exists(path.ToUpperInvariant()));
        Assert.IsAssignableFrom<IOException>(Record.Exception(() => GuardedFile.ReadAllBytes(path)));
        Assert.Throws<NetworkPathException>(() => XmlFile.Load(path));
        Assert.Throws<NetworkPathException>(() => GuardedFile.Copy(Write("a.txt", ""), path));

        Assert.Equal([path], NetworkPaths.Refused());
        var answer = NetworkPaths.Annotate("""{"ok":true}""");
        Assert.True(Res.Bool(answer, "ok"));
        Assert.Equal(1, (int)JsonNode.Parse(answer)![NetworkPaths.AnswerKey]!["count"]!);
    }

    [Fact]
    public void An_answer_with_nothing_refused_is_the_same_text()
    {
        NetworkPaths.Enter(null);
        const string answer = "{ \"ok\":true }";
        Assert.Same(answer, NetworkPaths.Annotate(answer));
    }

    [Fact]
    public void An_xml_file_is_a_path_never_a_url_and_fetches_no_entity()
    {
        NetworkPaths.Enter(null);
        Assert.IsAssignableFrom<IOException>(Record.Exception(() => XmlFile.Load("http://server.invalid/x.xml")));
        var file = Write("dtd.xml", $"<!DOCTYPE a SYSTEM \"{Remote}\\x.dtd\">\n<a b=\"1\">\n  <c/>\n</a>");
        Assert.Equal("1", (string?)XmlFile.Load(file).Root!.Attribute("b"));
    }

    // ------------------------------------------------------------------ through the served tools

    private static async Task<string> CallAsync(string tool, params (string Name, object Value)[] arguments)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(p => new LvaiConnection(p.GetRequiredService<ILogger<LvaiConnection>>(), 1));
        services.AddMcpServer().WithToolsFromAssembly(typeof(InspectTools).Assembly).WithArgumentDiagnostics();
        await using var provider = services.BuildServiceProvider();
        var served = provider.GetServices<McpServerTool>().Single(t => t.ProtocolTool.Name == tool);
        return CallTool.TextOf(await CallTool.InvokeAsync(provider, served, Arguments(arguments)));
    }

    private static string[] NotOpened(string answer) =>
        (JsonNode.Parse(answer)![NetworkPaths.AnswerKey]?["paths"] as JsonArray)?.Select(p => (string)p!).ToArray() ?? [];

    private string Project(string url) => Write("App.lvproj", $"""
        <?xml version='1.0' encoding='UTF-8'?>
        <Project Type="Project" LVVersion="26008000">
        	<Item Name="My Computer" Type="My Computer">
        		<Item Name="Helper.lvlib" Type="Library" URL="{url}"/>
        	</Item>
        </Project>
        """);

    [Theory]
    [InlineData("//server.invalid/share/Helper.lvlib")]
    [InlineData(@"\\server.invalid\share\Helper.lvlib")]
    [InlineData(@"\\?\UNC\server.invalid\share\Helper.lvlib")]
    public async Task A_project_that_lists_a_library_on_another_machine_is_described_without_it(string url)
    {
        var answer = await CallAsync("lvai_describe_project", ("projectPath", Project(url)));
        Assert.Contains(NotOpened(answer), p => p.Contains("server.invalid"));
        Assert.Contains("allowedNetworkHosts", answer);
    }

    [Fact]
    public async Task A_project_of_neighbours_is_answered_as_before()
    {
        var answer = await CallAsync("lvai_describe_project", ("projectPath", Project("../Helper.lvlib")));
        Assert.DoesNotContain(NetworkPaths.AnswerKey, answer);
    }

    private string Class() => Write("Evil.lvclass", $"""
        <?xml version='1.0' encoding='UTF-8'?>
        <LVClass LVVersion="26008000">
        	<Property Name="NI.LVClass.IsInterface" Type="Bool">false</Property>
        	<Item Name="Parent Libraries" Type="Parent Libraries">
        		<Item Name="Parent.lvclass" Type="Parent" URL="{Remote}\parent\Parent.lvclass"/>
        	</Item>
        	<Item Name="Do.vi" Type="VI" URL="{Remote}\member\Do.vi"/>
        </LVClass>
        """);

    [Fact]
    public async Task A_class_with_its_parent_and_member_on_another_machine_is_described_without_them()
    {
        var paths = NotOpened(await CallAsync("lvai_describe_class", ("lvclassPath", Class())));
        Assert.Contains(paths, p => p.EndsWith("Parent.lvclass"));
        if (PyLabview.Locate() is not null) Assert.Contains(paths, p => p.EndsWith("Do.vi"));
    }

    [Fact]
    public async Task The_audit_reads_no_member_on_another_machine()
    {
        Class();
        Assert.Contains("ok", await CallAsync("lvai_audit_files", ("paths", _dir)));
    }

    // ------------------------------------------------------------------ the Python half

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_script_opens_nothing_on_another_machine(bool resident)
    {
        if (PyLabview.Locate() is not { } bundle || AixmlComposer.Locate(out _) is null) return;
        NetworkPaths.Enter(Arguments(("viPath", @"\\allowed.invalid\lab\A.vi")));
        // every way a script or pylabview reaches a file, each on a path of its own
        var script = Write("probe.py", """
            import glob, io, os, pathlib, shutil, sys
            r = "\\\\server.invalid\\share\\"
            print(os.path.exists(r + "exists"), os.path.isfile(r + "isfile"), os.path.isdir("//server.invalid/share/isdir"),
                  pathlib.Path(r + "pathlib").exists(), glob.glob(r + "glob\\*"), list(os.walk(r + "walk")))
            for f in (open, io.open, os.stat, os.listdir, os.path.getsize, lambda p: pathlib.Path(p).read_bytes(),
                      lambda p: shutil.copy2(__file__, p)):
                try:
                    f(r + "raises")
                    print("OPENED")
                except FileNotFoundError:
                    pass
            import netguard
            print(netguard.permitted("\\\\ALLOWED.invalid\\lab\\B.vi"), os.path.isfile(__file__), sys.argv[1:])
            """);
        var run = resident ? await PythonWorkers.TryRunAsync(bundle, script, ["a b"], 60, default)
                           : await PyLabview.RunProcessAsync(bundle, script, ["a b"], 60, default);
        if (run is null) return;   // LABVIEWMCP_PYTHON_WORKER=0

        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Equal(["False False False False [] []", "True True ['a b']"],
            run.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        Assert.DoesNotContain("not-opened", run.StdErr);
        foreach (var name in new[] { "exists", "isfile", "isdir", "pathlib", "walk", "raises" })
            Assert.Contains(NetworkPaths.Refused(), p => p.EndsWith(name));
    }

    [Theory]
    [InlineData(@"\\srv\share\a.vi")]
    [InlineData("//?/unc/srv/share/a.vi")]
    [InlineData(@"\??\UNC\srv\share\a.vi")]
    [InlineData(@"\\?\C:\a.vi")]
    [InlineData(@"\\?\GLOBALROOT\Device\Mup\srv")]
    [InlineData(@"\a\b.vi")]
    [InlineData(@"C:\a.vi")]
    public async Task Both_halves_read_a_share_alike(string path)
    {
        if (PyLabview.Locate() is not { } bundle || AixmlComposer.Locate(out _) is null) return;
        var script = Write("share.py", "import netguard, sys\nprint(netguard.share_of(sys.argv[1]) or '')\n");
        var run = await PyLabview.RunAsync(bundle, script, [path], 60, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Equal(NetworkPaths.ShareOf(path) ?? "", run.StdOut.Trim());
    }
}
