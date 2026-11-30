using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A class method composed in one pass (`Root Actor.lvclass\3AAdd One.vi`) is listed in its class.
/// The fixtures are the real files of the measurement of 2026-11-29: the composed VI, whose LIBN
/// names Root Actor.lvclass, and the class as LabVIEW saved it before the method existed.
/// </summary>
public sealed class ClassMemberListingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "class-member-listing", Guid.NewGuid().ToString("N"));

    public ClassMemberListingTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static string Fixture(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "object-fields", name);

    [Fact]
    public void AComposedMethodIsListedOnceInTheClassItsLibnNames()
    {
        var classPath = Path.Combine(_dir, "Root Actor.lvclass");
        File.Copy(Fixture("Root Actor.unlisted.lvclass"), classPath);
        var vi = Path.Combine(_dir, "Add One.vi");
        File.Copy(Fixture("Add One.vi"), vi);

        var first = ClassMemberListing.Ensure(vi);
        Assert.Equal("listed", first!.Action);
        Assert.Contains("<Item Name=\"Add One.vi\" Type=\"VI\" URL=\"../Add One.vi\"/>", File.ReadAllText(classPath));
        Assert.Contains(LvClass.Read(classPath).Members, m => m.Name == "Add One.vi");

        Assert.Equal("alreadyListed", ClassMemberListing.Ensure(vi)!.Action);
    }

    [Fact]
    public void AMethodWhoseClassIsNotNearbyIsReportedNotGuessed()
    {
        var vi = Path.Combine(_dir, "Add One.vi");
        File.Copy(Fixture("Add One.vi"), vi);
        Assert.Equal("classNotFound", ClassMemberListing.Ensure(vi)!.Action);
    }

    [Theory]
    [InlineData(@"C:\c\Root Actor.lvclass", @"C:\c\Add One.vi", "../Add One.vi")]
    [InlineData(@"C:\c\Root Actor.lvclass", @"C:\c\Methods\Add One.vi", "../Methods/Add One.vi")]
    public void TheUrlIsRelativeToTheClassTakenAsAFolder(string cls, string vi, string want) =>
        Assert.Equal(want, ClassMemberListing.Url(cls, vi));
}
