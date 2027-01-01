using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMCP.Tests.Tools;

/// <summary>
/// The VI Server catalogue is the one embedded resource that must never be served whole: the
/// two TSVs are 400 kB together, so every test here is really about the same promise - a query
/// returns ROWS, the cap is honest about what it dropped, and the bytes still match docs/.
/// </summary>
public class ViServerKnowledgeTests
{
    [Theory]
    [InlineData("vi-server-reference.md", "docs/vi-server-reference.md")]
    [InlineData("vi-server-methods.tsv", "docs/vi-server-methods.tsv")]
    [InlineData("vi-server-properties.tsv", "docs/vi-server-properties.tsv")]
    [InlineData("lvlib-lvclass-structure.md", "docs/lvlib-lvclass-structure.md")]
    // Not documents but assets: a binary-only install must be able to hand out the agent and
    // the working rules, because neither is reachable through a tool.
    [InlineData("labview-doc-generator.md", ".claude/agents/labview-doc-generator.md")]
    [InlineData("labview-vi-generator.md", ".claude/agents/labview-vi-generator.md")]
    [InlineData("labview-vi-editor.md", ".claude/agents/labview-vi-editor.md")]
    [InlineData("CLAUDE.md", "CLAUDE.md")]
    public void EmbeddedResourceIsByteIdenticalToTheFileInDocs(string resource, string relative)
    {
        var onDisk = Res.FindRepoFile(relative);
        Assert.NotNull(onDisk);

        var expected = File.ReadAllText(onDisk!).Replace("\r\n", "\n");
        var embedded = KnowledgeTools.Load(resource).Replace("\r\n", "\n");

        Assert.Equal(expected, embedded);
    }

    [Fact]
    public void CataloguesCarryTheExpectedHeaderAndBulk()
    {
        var methods = KnowledgeTools.Load("vi-server-methods.tsv");
        var properties = KnowledgeTools.Load("vi-server-properties.tsv");

        Assert.StartsWith("class\tmethod\tparameters\treturns", methods);
        Assert.StartsWith("class\tproperty\taccess", properties);
        Assert.True(methods.Length > 100_000, $"methods look truncated ({methods.Length} chars)");
        Assert.True(properties.Length > 100_000, $"properties look truncated ({properties.Length} chars)");
    }

    [Fact]
    public void WithoutArgumentsItGuidesInsteadOfDumpingTheCatalogue()
    {
        var text = KnowledgeTools.ViServerReference();

        Assert.Contains("Classes:", text);
        Assert.Contains("{LV.VI}", text);
        // The whole point: the caller must not receive 400 kB of rows.
        Assert.True(text.Length < 20_000, $"no-argument answer is too large ({text.Length} chars)");
    }

    [Fact]
    public void TheMethodThatUnlockedIconAndConnectorPaneIsFindable()
    {
        var text = KnowledgeTools.ViServerReference(query: "To HTML", cls: "LV.VI");

        Assert.Contains("Print VI To HTML", text);
        Assert.Contains("Image Directory", text);   // its terminal names come with it
    }

    [Fact]
    public void ExactClassWinsOverClassesThatMerelyContainTheText()
    {
        // {LV.VIRefnum} sorts before {LV.VI} because '}' sorts after every letter. A substring
        // filter plus the row cap would return only the near-misses.
        var text = KnowledgeTools.ViServerReference(cls: "LV.VI", kind: "methods");

        Assert.Contains("{LV.VI}\t", text);
        Assert.DoesNotContain("{LV.VIRefnum}", text);
    }

    [Fact]
    public void ClassFilterAcceptsBracedAndBareAndWrongCase()
    {
        foreach (var cls in new[] { "{LV.VI}", "LV.VI", "lv.vi" })
        {
            var text = KnowledgeTools.ViServerReference(query: "Print VI To HTML", cls: cls);
            Assert.Contains("Print VI To HTML", text);
        }
    }

    /// <summary>
    /// Several names in one call, for the same reason the AIXML reference takes a list: a VI that
    /// drives VI Server needs four or five properties, and asking for them one at a time is four
    /// or five round trips whose answers overlap.
    /// </summary>
    [Fact]
    public void QueryTakesSeveralNamesAtOnce()
    {
        var text = KnowledgeTools.ViServerReference(query: "Print VI To HTML,Callees", cls: "LV.VI");

        Assert.Contains("Print VI To HTML", text);
        Assert.Contains("Callees", text);
    }

    /// <summary>Overlapping names must not print the same row twice.</summary>
    [Fact]
    public void OverlappingNamesAreDeDuplicated()
    {
        var text = KnowledgeTools.ViServerReference(query: "Print VI To HTML,Print VI To",
                                                   cls: "LV.VI", kind: "methods");

        var rows = text.Split('\n').Count(l => l.Contains("Print VI To HTML", StringComparison.Ordinal));
        Assert.Equal(1, rows);
    }

    [Fact]
    public void QueryMatchesTheNameColumnRatherThanParameters()
    {
        // "Image Directory" is a PARAMETER of Print VI To HTML, never a method name. Matching
        // whole lines would return that row and mislead the caller into wiring a method that
        // does not exist, so the correct answer is that nothing matched.
        var text = KnowledgeTools.ViServerReference(query: "Image Directory", kind: "methods");

        Assert.Contains("Nothing matched", text);
    }

    [Fact]
    public void PropertiesForTheCallGraphAreThere()
    {
        var text = KnowledgeTools.ViServerReference(query: "Callees", kind: "properties");

        Assert.Contains("Callees' Names", text);
        Assert.Contains("{LV.VI}", text);
    }

    [Fact]
    public void KindSelectsOneCatalogue()
    {
        var methodsOnly = KnowledgeTools.ViServerReference(cls: "LV.VI", kind: "methods");
        var propertiesOnly = KnowledgeTools.ViServerReference(cls: "LV.VI", kind: "properties");

        Assert.Contains("METHODS", methodsOnly);
        Assert.DoesNotContain("PROPERTIES", methodsOnly);
        Assert.Contains("PROPERTIES", propertiesOnly);
        Assert.DoesNotContain("METHODS", propertiesOnly);
    }

    /// <summary>
    /// The project and library classes were absent from the harvest; since 2026-10-12 they have
    /// rows read off the shipped helpers and lvserver.rsc, each carrying where it came from.
    /// </summary>
    [Fact]
    public void TheProjectAndLibraryClassesAreFindableAndSayWhereTheirRowsCameFrom()
    {
        var move = KnowledgeTools.ViServerReference(query: "Move", cls: "LV.ProjectItem", kind: "methods");
        Assert.Contains("New Parent", move);
        Assert.Contains("field run", move);

        var description = KnowledgeTools.ViServerReference(query: "Description", cls: "LV.LVClassLibrary");
        Assert.Contains("{LV.LVClassLibrary}\tDescription\twrite", description);

        var active = KnowledgeTools.ViServerReference(query: "Active Project", cls: "LV.Application");
        Assert.Contains("Project:Active Project", active);
    }

    /// <summary>
    /// A row added without a harvest MUST say so, and only those rows may - an empty source field
    /// on a hand-added row would read as "the collector export", which it is not.
    /// </summary>
    [Fact]
    public void EveryRowWithASourceBelongsToTheHandAddedClasses()
    {
        string[] added = ["{LV.Project}", "{LV.ProjectItem}", "{LV.Library}", "{LV.LVClassLibrary}",
                          "{LV.Application}", "{LV.VI}",   // these two: harvested, plus single hand-added rows
                          // inherited from their parent class, 2026-11-20 (every row has a source)
                          "{LV.XYGraph}", "{LV.DigitalGraph}", "{LV.MixedSignalGraph}",
                          // Use Default if Unwired: access `none`, the route in its source (issue #237)
                          "{LV.Tunnel}"];
        foreach (var (resource, width) in new[] { ("vi-server-methods.tsv", 5), ("vi-server-properties.tsv", 4) })
        {
            var lines = KnowledgeTools.Load(resource).Replace("\r\n", "\n").Split('\n');
            Assert.EndsWith("\tsource", lines[0]);
            foreach (var line in lines.Skip(1).Where(l => l.Length > 0))
            {
                var fields = line.Split('\t');
                if (added.Take(4).Contains(fields[0]))
                    Assert.True(fields.Length == width && fields[^1].Length > 0, $"no source: {line}");
                if (fields.Length == width)
                    Assert.Contains(fields[0], added);
            }
        }
    }

    /// <summary>
    /// "Plot Name" is a row of {LV.Plot}; on a graph's node it is written `Plot.Plot Name`. The
    /// plot-names probe of 2026-11-20 found that spelling only in NI's export cache - this lookup
    /// answered nothing for the graph.
    /// </summary>
    [Fact]
    public void A_sub_objects_property_is_answered_with_the_dotted_field_on_its_owner()
    {
        var text = KnowledgeTools.ViServerReference(query: "Plot Name", cls: "LV.WaveformGraph");
        Assert.Contains("NESTED PROPERTIES", text);
        Assert.Contains("{LV.WaveformGraph}\tPlot.Plot Name\tvia {LV.Plot}", text);
        Assert.Contains("Active Plot", text);   // the selector that comes first

        // two levels: a scale's name label, measured reading back "Volts"
        var label = KnowledgeTools.ViServerReference(query: "Name Label.Text", cls: "LV.WaveformGraph");
        Assert.Contains("Y Scale.Name Label.Text", label);
    }

    [Fact]
    public void The_XY_graph_answers_through_its_parents_rows()
    {
        var text = KnowledgeTools.ViServerReference(query: "Active Plot,Plot Color", cls: "LV.XYGraph");
        Assert.Contains("{LV.XYGraph}\tActive Plot", text);
        Assert.Contains("inherited from {LV.WaveformGraph}", text);
        Assert.Contains("{LV.XYGraph}\tPlot.Plot Color", text);
    }

    [Fact]
    public void A_class_without_a_query_lists_no_nested_rows()
    {
        var text = KnowledgeTools.ViServerReference(cls: "LV.WaveformGraph", kind: "properties", limit: 400);
        Assert.DoesNotContain("NESTED PROPERTIES", text);
    }

    [Fact]
    public void TruncationIsReportedRatherThanSilent()
    {
        // {LV.VI} has 77 methods; asking for 5 must say so.
        var text = KnowledgeTools.ViServerReference(cls: "LV.VI", kind: "methods", limit: 5);

        Assert.Contains("more method rows match", text);
    }

    [Fact]
    public void LimitIsClampedRatherThanTrusted()
    {
        foreach (var limit in new[] { 0, -7, 10_000 })
        {
            var text = KnowledgeTools.ViServerReference(cls: "LV.VI", kind: "methods", limit: limit);
            Assert.Contains("{LV.VI}", text);
        }
    }

    [Fact]
    public void NoMatchExplainsTheTwoSpellingsInsteadOfReturningNothing()
    {
        var text = KnowledgeTools.ViServerReference(query: "definitely no such method");

        Assert.Contains("Nothing matched", text);
        Assert.Contains("Print.VI To Printer", text);   // the dotted/space spelling hint
        Assert.Contains("Classes:", text);
    }

    [Fact]
    public void LvlibReferenceServesSectionsAndTheScopeRule()
    {
        var toc = KnowledgeTools.LvlibReference();
        Assert.NotEmpty(toc);

        var all = KnowledgeTools.LvlibReference("all");
        Assert.Contains("NI.LibItem.Scope", all);
        Assert.Contains("NI.ClassItem.MethodScope", all);
    }

    [Fact]
    public void ScriptsDirectoryIsEitherAbsentOrARealDirectory()
    {
        // The test project does not copy scripts/, so null is the expected answer here; what
        // must never happen is a path that is reported and does not exist.
        var path = StatusTools.ScriptsDirectory();
        if (path is not null) Assert.True(Directory.Exists(path), $"reported but missing: {path}");
    }

    [Fact]
    public void ClaudeAssetsDirectoryIsEitherAbsentOrARealDirectory()
    {
        var path = StatusTools.ClaudeAssetsDirectory();
        if (path is not null) Assert.True(Directory.Exists(path), $"reported but missing: {path}");
    }

    [Fact]
    public void TheAgentTravelsWithTheBinaryAndNamesItsOwnTools()
    {
        // A binary-only install has no repository, so the agent has to come out of the assembly.
        var agent = KnowledgeTools.Load("labview-doc-generator.md");

        Assert.Contains("name: labview-doc-generator", agent);
        Assert.Contains("lvai_convert_vi_to_aixml", agent);
        Assert.Contains("scriptsDirectory", agent);   // it must not hardcode a repository path
    }

    [Fact]
    public void TheViGeneratorTravelsWithTheBinaryAndCarriesTheExpensiveRules()
    {
        var agent = KnowledgeTools.Load("labview-vi-generator.md");

        Assert.Contains("name: labview-vi-generator", agent);
        Assert.Contains("lvai_palette_index", agent);
        Assert.Contains("lvai_set_vi_icon", agent);
        // The three lessons that cost real work and that a rewrite must not drop: reuse before
        // rebuilding, the lvlib: qualifier, and the icon surviving a regeneration.
        Assert.Contains("palette reachability", agent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lvlib", agent);
        Assert.Contains("destroys the icon", agent);
    }

    [Fact]
    public void TheViEditorCarriesTheTwoGatesThatMakeItSafe()
    {
        var agent = KnowledgeTools.Load("labview-vi-editor.md");

        Assert.Contains("name: labview-vi-editor", agent);
        // Editing is a full regeneration, so the agent is only safe while it keeps both gates:
        // validate the PRISTINE export before touching anything, and save the icon before a
        // regeneration destroys it. A rewrite that drops either turns a working VI into a broken
        // one, or an iconless one.
        Assert.Contains("Unsupported SubVI", agent);
        Assert.Contains("lvdoc_get_icon.xml", agent);
        Assert.Contains("Error 42", agent);
    }

    [Fact]
    public void TheIconHelpersAreShippedAsScripts()
    {
        // Both are read by an agent at run time from pylv_status -> scriptsDirectory, so they
        // have to exist in scripts/ and be AIXML, not prose.
        foreach (var name in new[] { "lvdoc_set_icon.xml", "lvdoc_get_icon.xml" })
        {
            var path = Res.FindRepoFile($"scripts/{name}");
            Assert.True(path is not null, $"scripts/{name} is missing");

            var xml = File.ReadAllText(path!);
            Assert.StartsWith("<VI ", xml);
            Assert.Contains("VI Icon to File", xml);
        }
    }

    [Fact]
    public void TheWorkingRulesTravelWithTheBinary()
    {
        var rules = KnowledgeTools.Load("CLAUDE.md");

        Assert.Contains("lvai_palette_index", rules);
        Assert.Contains("A miss in the index is not proof", rules, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EveryEmbeddedResourceDeclaredInTheCsprojIsLoadable()
    {
        // build.ps1 verifies the bytes; this verifies the LogicalName actually resolves at run
        // time, which is what a tool call depends on.
        var csproj = Res.FindRepoFile("src/LabVIEWMCP/LabVIEWMCP.csproj");
        Assert.NotNull(csproj);

        var names = System.Text.RegularExpressions.Regex
            .Matches(File.ReadAllText(csproj!), "LogicalName=\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value)
            .ToList();

        Assert.True(names.Count >= 9, $"expected at least 9 embedded resources, found {names.Count}");
        foreach (var name in names)
            Assert.False(string.IsNullOrWhiteSpace(KnowledgeTools.Load(name)),
                         $"embedded resource '{name}' did not load");
    }

    [Theory]
    [InlineData("Reinitialize All To Default", "Default Vals.Reinit All")]
    [InlineData("Reinitialize To Default", "Reinit To Dflt")]
    [InlineData("Callees,Reinitialize All To Default", "Default Vals.Reinit All")]
    public void A_name_as_the_menus_write_it_finds_its_abbreviation(string query, string expected)
    {
        var text = KnowledgeTools.ViServerReference(query: query);
        Assert.Contains("the catalogue abbreviates", text);
        Assert.Contains(expected, text);
    }

    [Fact]
    public void A_name_of_several_that_found_nothing_is_said_to()
    {
        var text = KnowledgeTools.ViServerReference(query: "Callees,Zzyzx");
        Assert.Contains("NOTHING MATCHED 'Zzyzx'", text);
        Assert.DoesNotContain("'Callees'", text);
    }
}
