using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// pylv_route's check A composes the VI's own export again. That export lies in OUR scratch
/// folder, which the composer's near-the-caller search skips, so a Call of a sibling or project
/// subVI did not resolve and the route answered "pylabview" for a VI lvai_generate_vi rebuilds -
/// found in the review of the gRPC removal, 2026-12-21. The check names the VI's folder and its
/// project's folders.
/// </summary>
public class PylvRouteTests
{
    [Fact]
    public async Task Check_a_searches_the_vis_folder_and_its_project()
    {
        using var dir = new TempTree("lvai-route");
        var vi = dir.Write(@"src\Caller.vi", "not really a VI, but a real file");
        dir.Write("App.lvproj", "<Project/>");
        var lv = PyLabviewStandIn.Use();
        lv.ReadXml = """<VI _name="Caller.vi" description="d."><Call target="Sibling.vi" uid="4200"/></VI>""";
        string[]? searched = null;
        lv.OnCompose = (_, _) =>
        {
            searched = AixmlComposer.ExtraSearch.Value;
            return PyLabviewStandIn.Written();
        };

        await new PyLabviewTools().RouteAsync(vi);

        Assert.NotNull(searched);
        Assert.Contains(Path.GetDirectoryName(Path.GetFullPath(vi))!, searched!, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(Path.GetFullPath(dir.Root).TrimEnd('\\'), searched!.Select(s => s.TrimEnd('\\')),
                        StringComparer.OrdinalIgnoreCase);
        Assert.Null(AixmlComposer.ExtraSearch.Value);   // restored after the check
    }
}
