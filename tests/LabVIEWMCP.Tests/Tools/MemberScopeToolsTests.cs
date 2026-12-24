// MemberScopeToolsTests.cs - lvai_set_member_scope's file route: the lines LabVIEW's Set Source
// Scope writes (measured 2026-12-24), the refusals, and nothing written on any of them.
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Infra;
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
}
