// MemberScopeToolsTests.cs - lvai_set_member_scope's file route: the lines LabVIEW's Set Source
// Scope writes (measured 2026-12-24), the refusals, and nothing written on any of them.
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class MemberScopeToolsTests : IDisposable
{
    private const string Class = """
        <?xml version='1.0' encoding='UTF-8'?>
        <LVClass LVVersion="26008000">
        	<Property Name="NI.Lib.Version" Type="Str">1.0.0.0</Property>
        	<Item Name="S.ctl" Type="Class Private Data" URL="S.ctl">
        		<Property Name="NI.LibItem.Scope" Type="Int">2</Property>
        	</Item>
        	<Item Name="Bare.vi" Type="VI" URL="../Bare.vi"/>
        	<Item Name="Inner" Type="Folder">
        		<Item Name="Full.vi" Type="VI" URL="../Full.vi">
        			<Property Name="NI.ClassItem.MethodScope" Type="UInt">1</Property>
        			<Property Name="NI.ClassItem.State" Type="Int">1082130944</Property>
        		</Item>
        	</Item>
        </LVClass>

        """;

    private readonly string _dir = Directory.CreateTempSubdirectory("memberscope").FullName;
    private readonly string _class;

    public MemberScopeToolsTests()
    {
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase));
        OwnerMemoryGuard.ActiveProjectOverride = () => Task.FromResult<string?>(null);
        _class = Path.Combine(_dir, "S.lvclass");
        File.WriteAllText(_class, Class.Replace("\r\n", "\n").Replace("\n", "\r\n"));
    }

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        OwnerMemoryGuard.ActiveProjectOverride = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private async Task<JsonObject> Set(string names, string scope, string? owner = null, string? route = null) =>
        (JsonObject)JsonNode.Parse(await new MemberScopeTools().SetMemberScopeAsync(owner ?? _class, names, scope, route: route))!;

    [Fact]
    public async Task Private_writes_both_properties_in_name_order_and_public_takes_the_file_back()
    {
        var answer = await Set("""["Bare.vi","full.vi"]""", "private");
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        var text = File.ReadAllText(_class);
        Assert.Contains("\t<Item Name=\"Bare.vi\" Type=\"VI\" URL=\"../Bare.vi\">\r\n" +
                        "\t\t<Property Name=\"NI.ClassItem.MethodScope\" Type=\"UInt\">2</Property>\r\n" +
                        "\t\t<Property Name=\"NI.LibItem.Scope\" Type=\"Int\">2</Property>\r\n\t</Item>\r\n", text);
        Assert.Contains("\t\t\t<Property Name=\"NI.ClassItem.MethodScope\" Type=\"UInt\">2</Property>\r\n" +
                        "\t\t\t<Property Name=\"NI.ClassItem.State\" Type=\"Int\">1082130944</Property>\r\n" +
                        "\t\t\t<Property Name=\"NI.LibItem.Scope\" Type=\"Int\">2</Property>\r\n\t\t</Item>\r\n", text);

        Assert.True((await Set("""["Full.vi"]""", "public"))["ok"]!.GetValue<bool>());
        var back = OwnerXmlEdit.SetScope(File.ReadAllText(_class), ["Bare.vi"], 1, classMembers: true);
        Assert.DoesNotContain("NI.LibItem.Scope", back[back.IndexOf("Bare.vi", StringComparison.Ordinal)..]);
        Assert.Contains("1082130944", back);
    }

    [Fact]
    public async Task A_scope_already_there_writes_nothing()
    {
        await Set("""["Bare.vi"]""", "protected");
        var before = File.GetLastWriteTimeUtc(_class);
        var answer = await Set("""["Bare.vi"]""", "Protected");
        Assert.Equal("Bare.vi", answer["alreadySet"]![0]!.GetValue<string>());
        Assert.Equal(before, File.GetLastWriteTimeUtc(_class));
    }

    [Theory]
    [InlineData("""["Nope.vi"]""", "private", "itemNotInOwner")]
    [InlineData("""["S.ctl"]""", "public", "itemTypeNotSupported")]
    [InlineData("""["Bare.vi","bare.vi"]""", "private", "badArguments")]
    [InlineData("""["Bare.vi"]""", "secret", "badArguments")]
    [InlineData("""[]""", "private", "badArguments")]
    public async Task Refusals_write_nothing(string names, string scope, string kind)
    {
        var before = File.ReadAllBytes(_class);
        Assert.Equal(kind, (await Set(names, scope))["errorKind"]!.GetValue<string>());
        Assert.Equal(before, File.ReadAllBytes(_class));
    }

    [Fact]
    public async Task A_library_member_gets_the_library_scope_alone_and_never_protected()
    {
        var lib = Path.Combine(_dir, "L.lvlib");
        File.WriteAllText(lib, "<?xml version='1.0' encoding='UTF-8'?>\r\n<Library LVVersion=\"26008000\">\r\n" +
                               "\t<Item Name=\"A.vi\" Type=\"VI\" URL=\"../A.vi\"/>\r\n</Library>\r\n");
        Assert.Equal("badArguments", (await Set("""["A.vi"]""", "protected", lib))["errorKind"]!.GetValue<string>());
        Assert.True((await Set("""["A.vi"]""", "private", lib))["ok"]!.GetValue<bool>());
        Assert.DoesNotContain("MethodScope", File.ReadAllText(lib));
        Assert.Equal(2, OwnerXmlEdit.Scopes(File.ReadAllText(lib))["A.vi"]);
    }

    [Fact]
    public async Task A_held_owner_is_refused_on_route_file()
    {
        var member = Path.Combine(_dir, "Bare.vi");
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase) { [member] = ("main", false) });
        var before = File.ReadAllBytes(_class);
        Assert.Equal("ownerInMemory", (await Set("""["Bare.vi"]""", "private", route: "file"))["errorKind"]!.GetValue<string>());
        Assert.Equal(before, File.ReadAllBytes(_class));
    }

    [Fact]
    public void A_refresh_moves_the_time_and_nothing_else()
    {
        var vi = Path.Combine(_dir, "Caller.vi");
        File.WriteAllText(vi, "RSRC");
        foreach (var age in new[] { 0, 3600 })
        {
            var was = DateTime.UtcNow.AddSeconds(-age);
            File.SetLastWriteTimeUtc(vi, was);
            Assert.True(StaleLoads.Refresh(vi));
            Assert.True(File.GetLastWriteTimeUtc(vi) - was > StaleLoads.Window);
        }
        Assert.Equal("RSRC", File.ReadAllText(vi));
        Assert.False(StaleLoads.Refresh(Path.Combine(_dir, "none", "X.vi")));
    }

    [Fact]
    public void A_real_class_keeps_every_other_byte()
    {
        var before = OwnerXmlEdit.Load(OwnerHousekeepingTests.Fixture("Customer.lvclass")).Content;
        var once = OwnerXmlEdit.SetScope(before, ["Submit Order.vi"], 3, classMembers: true);
        Assert.Equal(3, OwnerXmlEdit.Scopes(once)["Submit Order.vi"]);
        Assert.Equal(before, OwnerXmlEdit.SetScope(once, ["Submit Order.vi"], 1, classMembers: true));
    }

    // ---- the friends list (ATM run 45: it was edited by hand)

    private async Task<JsonObject> Befriend(string? add, string? remove = null, string names = "[]", string scope = "community") =>
        (JsonObject)JsonNode.Parse(await new MemberScopeTools().SetMemberScopeAsync(_class, names, scope, friends: add, removeFriends: remove))!;

    private static string List(params string[] items) => new JsonArray([.. items.Select(i => (JsonNode)i!)]).ToJsonString();

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public async Task Friends_are_the_first_item_in_the_order_given_and_the_list_goes_with_the_last()
    {
        var before = File.ReadAllText(_class);
        var library = Write(@"Tests\Z & Co.lvlib", "<Library LVVersion=\"26008000\">\n</Library>\n");
        var member = Write(@"Tests\A.lvclass", "<LVClass LVVersion=\"26008000\">\n\t<Property Name=\"NI.Lib.ContainingLib\" Type=\"Str\">Z.lvlib</Property>\n</LVClass>\n");
        var answer = await Befriend(List(library, member));
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal(["Z & Co.lvlib", "Z.lvlib:A.lvclass"], answer["friends"]!.AsArray().Select(f => f!.GetValue<string>()));
        var text = File.ReadAllText(_class);
        Assert.Contains("1.0.0.0</Property>\r\n\t<Item Name=\"Friends List\" Type=\"Friends List\">\r\n" +
            "\t\t<Item Name=\"Z &amp; Co.lvlib\" Type=\"Friended Library\" URL=\"../Tests/Z &amp; Co.lvlib\"/>\r\n" +
            "\t\t<Item Name=\"Z.lvlib:A.lvclass\" Type=\"Friended Library\" URL=\"../Tests/A.lvclass\"/>\r\n" +
            "\t</Item>\r\n\t<Item Name=\"S.ctl\"", text);

        // asked for again nothing is written; one goes by its name, the last by its path
        Assert.Contains("nothing was written", (await Befriend(List(member)))["note"]!.GetValue<string>());
        Assert.Equal(text, File.ReadAllText(_class));
        Assert.True((await Befriend(null, List("Z.lvlib:A.lvclass")))["ok"]!.GetValue<bool>());
        Assert.True((await Befriend(null, List(library)))["ok"]!.GetValue<bool>());
        Assert.Equal(before, File.ReadAllText(_class));
    }

    [Fact]
    public async Task A_friend_that_joined_a_library_takes_its_old_entrys_place()
    {
        var member = Write(@"A\A.lvclass", "<LVClass LVVersion=\"26008000\">\n</LVClass>\n");
        Assert.True((await Befriend(List(member)))["ok"]!.GetValue<bool>());
        File.WriteAllText(member, "<LVClass LVVersion=\"26008000\">\n\t<Property Name=\"NI.Lib.ContainingLib\" Type=\"Str\">Z.lvlib</Property>\n</LVClass>\n");
        var answer = await Befriend(List(member));
        Assert.Equal("Z.lvlib:A.lvclass", Assert.Single(answer["friends"]!.AsArray())!.GetValue<string>());
    }

    [Fact]
    public async Task Community_with_no_friend_says_so()
    {
        var alone = await Befriend(null, names: """["Bare.vi"]""");
        Assert.True(alone["ok"]!.GetValue<bool>(), alone.ToJsonString());
        Assert.NotNull(alone["friendsMissing"]);
        var library = Write("T.lvlib", "<Library LVVersion=\"26008000\">\n</Library>\n");
        Assert.Null((await Befriend(List(library), names: """["Full.vi"]"""))["friendsMissing"]);
    }

    [Fact]
    public async Task A_friend_that_cannot_be_one_is_refused_and_nothing_is_written()
    {
        var before = File.ReadAllText(_class);
        Assert.Equal("badArguments", (string?)(await Befriend("""["T.lvlib"]"""))["errorKind"]);
        Assert.Equal("badArguments", (string?)(await Befriend(List(Path.Combine(_dir, "X.ctl"))))["errorKind"]);
        Assert.Equal("badArguments", (string?)(await Befriend(List(_class)))["errorKind"]);
        Assert.Equal("friendMissing", (string?)(await Befriend(List(Path.Combine(_dir, "No.lvlib"))))["errorKind"]);
        Assert.Equal("notAFriend", (string?)(await Befriend(null, """["No.lvlib"]"""))["errorKind"]);
        Assert.Equal(before, File.ReadAllText(_class));
    }

    /// <summary>A dynamic dispatch call links the CLASS's file and names the method (C7.vi, saved by LabVIEW).</summary>
    [Fact]
    public void A_dynamic_dispatch_caller_is_seen_by_the_two_names_of_its_link()
    {
        var caller = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "class-routes", "base", "C7.vi");
        Assert.True(ViFile.LinksMember(caller, "Dev.lvclass", "Compute.vi"));
        Assert.False(ViFile.LinksMember(caller, "Dev.lvclass", "Compute"));
        Assert.False(ViFile.LinksMember(caller, "ev.lvclass", "Compute.vi"));
    }

    /// <summary>LabVIEW: "Dynamic dispatch VIs cannot be in community scope" - friends' calls break too.</summary>
    [Theory]
    [InlineData("private", "dynamicCannotBePrivate")]
    [InlineData("community", "dynamicCannotBeCommunity")]
    public async Task A_dynamic_dispatch_method_is_refused_where_LabVIEW_breaks_it(string scope, string kind)
    {
        if (PyLabview.Locate() is null) return;
        var from = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "class-routes", "base", "Dev");
        foreach (var name in new[] { "Dev.lvclass", "Compute.vi", "Stat.vi" }) File.Copy(Path.Combine(from, name), Path.Combine(_dir, name));
        var owner = Path.Combine(_dir, "Dev.lvclass");
        var before = File.ReadAllBytes(owner);
        Assert.Equal(kind, (string?)(await Set("""["Compute.vi"]""", scope, owner))["errorKind"]);
        Assert.Equal(before, File.ReadAllBytes(owner));
        var still = await Set("""["Stat.vi"]""", scope, owner);
        Assert.True(still["ok"]!.GetValue<bool>(), still.ToJsonString());
    }
}
