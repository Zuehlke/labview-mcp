using LabVIEWMcp.Layout;

namespace LabVIEWMcp.Tests.Support;

/// <summary>
/// Every diagram dump under Fixtures/layout with its plan AS SHIPPED, planned once for all tests that go
/// through all of them. Read only: a test that changes a model or a switch of <see cref="DiagramLayout"/>
/// plans for itself. Three such tests planned the 73 dumps four times over, and with the search of
/// 2026-12-22 that was ten minutes of the suite (docs/diagram-layout.md 8z).
/// </summary>
internal static class LayoutFixtures
{
    public static string Folder => RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout");

    private static readonly Lazy<IReadOnlyList<(string Name, DiagramModel Model, LayoutPlan Plan)>> Planned = new(() =>
        Directory.GetFiles(Folder, "*.txt").OrderBy(f => f).Select(f =>
        {
            var model = DiagramModel.Parse(File.ReadAllLines(f));
            return (Path.GetFileName(f), model, DiagramLayout.Plan(model));
        }).ToList());

    public static IReadOnlyList<(string Name, DiagramModel Model, LayoutPlan Plan)> All => Planned.Value;
}
