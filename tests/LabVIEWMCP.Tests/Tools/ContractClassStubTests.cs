using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_generate_contract_stubs on a CLASS MEMBER, on a copy of the real Pump class
/// (Fixtures/add-to-class/before): the stub is composed as the member and listed in the class.
/// Until 2026-12-08 such a VI was skipped ("a library or class member as a stub is not measured")
/// and its callers waited in waves. That the caller's link holds when the real method replaces the
/// stub - static and dynamic - was measured in LabVIEW the same day (docs/build-contract.md §9f).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ContractClassStubTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("classstub").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task A_class_member_is_stubbed_as_the_member_and_listed_in_its_class()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var source = RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "add-to-class", "before", "Pump", "Pump.lvclass");
        Directory.CreateDirectory(Path.Combine(_dir, "Pump"));
        var cls = Path.Combine(_dir, "Pump", "Pump.lvclass");
        File.Copy(source, cls);

        const string err = BuildContract.ErrorClusterType;
        var contract = Path.Combine(_dir, "build-contract.json");
        await File.WriteAllTextAsync(contract, $$"""
            { "root": "{{_dir.Replace("\\", "\\\\")}}", "panePattern": 4833, "vis": [
              { "path": "Pump\\Get Rate.vi", "owner": "Pump.lvclass", "builder": "pump",
                "inputs":  [ { "name": "Pump in", "type": "ref{UDClassInst}", "conIdx": 11, "connection": "dynamic" },
                             { "name": "error in", "type": "{{err}}", "conIdx": 8, "connection": "required" } ],
                "outputs": [ { "name": "Pump out", "type": "ref{UDClassInst}", "conIdx": 3, "connection": "dynamic" },
                             { "name": "Rate", "type": "double", "conIdx": 2, "connection": "recommended" },
                             { "name": "error out", "type": "{{err}}", "conIdx": 0, "connection": "recommended" } ] },
              { "path": "Use Rate.vi", "builder": "main", "calls": ["Pump.lvclass:Get Rate.vi"],
                "inputs":  [ { "name": "error in", "type": "{{err}}", "conIdx": 11, "connection": "required" } ],
                "outputs": [ { "name": "Rate", "type": "double", "conIdx": 4, "connection": "recommended" },
                             { "name": "error out", "type": "{{err}}", "conIdx": 15, "connection": "recommended" } ] } ] }
            """);
        await using var server = await LvaiTestServer.StartAsync();

        var answer = await new BuildContractTools(server.Connection).GenerateContractStubsAsync(contract);

        Assert.True(Res.Bool(answer, "ok"), answer);
        Assert.Contains("\"classMembership\"", answer);
        Assert.Contains("\"listed\"", answer);
        Assert.True(File.Exists(Path.Combine(_dir, "Pump", "Get Rate.vi")), answer);
        Assert.Contains("URL=\"../Get Rate.vi\"", await File.ReadAllTextAsync(cls));
        Assert.Equal(["Pump.lvclass", ], ViFile.Owners(Path.Combine(_dir, "Pump", "Get Rate.vi")));
    }

    /// <summary>
    /// The real Lab.lvlib of the 2026-12-08 measurement (C:\Temp\StubLib, docs/build-contract.md §9g)
    /// with Pump.lvclass inside it, both before their members existed: a member of the EXISTING library
    /// is composed loose and joins the library in the files; a member of the class inside it is
    /// composed with the whole chain and listed in the class.
    /// </summary>
    [Fact]
    public async Task Members_of_an_existing_library_and_of_a_class_inside_it_are_stubbed_as_members()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var fixture = RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "contract-stub-lib", "Lib");
        Directory.CreateDirectory(Path.Combine(_dir, "Lib", "Pump"));
        var lib = Path.Combine(_dir, "Lib", "Lab.lvlib");
        var cls = Path.Combine(_dir, "Lib", "Pump", "Pump.lvclass");
        File.Copy(Path.Combine(fixture, "Lab.lvlib"), lib);
        File.Copy(Path.Combine(fixture, "Pump", "Pump.lvclass"), cls);

        const string err = BuildContract.ErrorClusterType;
        var contract = Path.Combine(_dir, "build-contract.json");
        await File.WriteAllTextAsync(contract, $$"""
            { "root": "{{_dir.Replace("\\", "\\\\")}}", "panePattern": 4833, "vis": [
              { "path": "Lib\\Pump\\Get Rate.vi", "owner": "Lab.lvlib:Pump.lvclass", "builder": "pump",
                "inputs":  [ { "name": "Pump in", "type": "ref{UDClassInst}", "conIdx": 11, "connection": "dynamic" },
                             { "name": "error in", "type": "{{err}}", "conIdx": 8, "connection": "required" } ],
                "outputs": [ { "name": "Pump out", "type": "ref{UDClassInst}", "conIdx": 3, "connection": "dynamic" },
                             { "name": "Rate", "type": "double", "conIdx": 2, "connection": "recommended" },
                             { "name": "error out", "type": "{{err}}", "conIdx": 0, "connection": "recommended" } ] },
              { "path": "Lib\\Scale Rate.vi", "owner": "Lab.lvlib", "builder": "scale",
                "inputs":  [ { "name": "Rate", "type": "double", "conIdx": 0, "connection": "required" },
                             { "name": "error in", "type": "{{err}}", "conIdx": 11, "connection": "required" } ],
                "outputs": [ { "name": "Scaled", "type": "double", "conIdx": 4, "connection": "recommended" },
                             { "name": "error out", "type": "{{err}}", "conIdx": 15, "connection": "recommended" } ] },
              { "path": "Use Lab.vi", "builder": "main",
                "calls": ["Lab.lvlib:Pump.lvclass:Get Rate.vi", "Lab.lvlib:Scale Rate.vi"],
                "inputs":  [ { "name": "error in", "type": "{{err}}", "conIdx": 11, "connection": "required" } ],
                "outputs": [ { "name": "Scaled", "type": "double", "conIdx": 4, "connection": "recommended" },
                             { "name": "error out", "type": "{{err}}", "conIdx": 15, "connection": "recommended" } ] } ] }
            """);
        await using var server = await LvaiTestServer.StartAsync();

        var answer = await new BuildContractTools(server.Connection).GenerateContractStubsAsync(contract);

        Assert.True(Res.Bool(answer, "ok"), answer);
        Assert.Contains("\"classMembership\"", answer);
        Assert.Contains("\"libraryMembership\"", answer);
        var member = Path.Combine(_dir, "Lib", "Scale Rate.vi");
        var method = Path.Combine(_dir, "Lib", "Pump", "Get Rate.vi");
        Assert.Contains("URL=\"../Scale Rate.vi\"", await File.ReadAllTextAsync(lib));
        Assert.Contains("URL=\"../Get Rate.vi\"", await File.ReadAllTextAsync(cls));
        Assert.Equal(["Lab.lvlib", ], ViFile.Owners(member));
        Assert.Equal(["Lab.lvlib", "Pump.lvclass", ], ViFile.Owners(method));
    }
}
