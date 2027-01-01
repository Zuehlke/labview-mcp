using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMCP.Tests.Tools;

/// <summary>
/// The point of embedding the reference rather than duplicating it is that the served bytes
/// and the reviewable markdown cannot drift apart. The first test here is the one that
/// actually guards that promise.
/// </summary>
public class KnowledgeToolsTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void EmbeddedReferenceIsByteIdenticalToTheFileInDocs()
    {
        var onDisk = FindRepoFile("docs/aixml-reference.md");
        Assert.NotNull(onDisk);

        var expected = File.ReadAllText(onDisk!).Replace("\r\n", "\n");
        var embedded = KnowledgeTools.Load().Replace("\r\n", "\n");

        Assert.Equal(expected, embedded);
    }

    [Fact]
    public void EmbeddedResourceIsPresentAndSubstantial()
    {
        var text = KnowledgeTools.Load();
        Assert.Contains("AIXML", text);
        Assert.True(text.Length > 5000, $"reference looks truncated ({text.Length} chars)");
    }

    [Fact]
    public void SplitFindsEveryLevelTwoHeading()
    {
        var sections = KnowledgeTools.Split(KnowledgeTools.Load());
        var headings = sections.Select(s => s.Heading).ToList();

        Assert.True(headings.Count > 5, $"only {headings.Count} sections found");
        Assert.Contains(headings, h => h.Contains("core model", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(headings, h => h.Contains("Type grammar", StringComparison.OrdinalIgnoreCase));
        // every body must start with its own heading line
        foreach (var (heading, body) in sections.Where(s => s.Heading != "(preamble)"))
            Assert.StartsWith("## " + heading, body);
    }

    [Theory]
    [InlineData("wiring", "net")]
    [InlineData("nets", "net")]
    [InlineData("types", "cluster{")]
    [InlineData("escaping", "\\3A")]
    [InlineData("structures", "While Loop")]
    [InlineData("errors", "Unsupported SubVI")]
    [InlineData("workflow", "ValidateAIXML")]
    public void KeywordsResolveToTheRightSection(string keyword, string expectedContent)
    {
        var sections = KnowledgeTools.Split(KnowledgeTools.Load());
        var body = KnowledgeTools.Find(sections, keyword);

        Assert.NotNull(body);
        Assert.Contains(expectedContent, body!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SectionNumberResolves()
    {
        var sections = KnowledgeTools.Split(KnowledgeTools.Load());
        var body = KnowledgeTools.Find(sections, "5");

        Assert.NotNull(body);
        Assert.StartsWith("## 5.", body);
    }

    [Fact]
    public void NoArgumentReturnsEssentialsAndATableOfContents()
    {
        var result = KnowledgeTools.AixmlReference();

        // the traps that fail silently must be in the cheap default answer
        Assert.Contains("NETS, NOT POINTERS", result);
        Assert.Contains("LOOK UP TERMINAL NAMES", result);
        Assert.Contains("RESOLVES BY NAME", result);
        // said until 2026-12-31 that a call to the project's own VI is rejected
        Assert.DoesNotContain("SELF-CONTAINED", result, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Sections (pass one as `section`)", result);

        // the whole VIs to copy, as a path that can be read as it stands (ATM run 43)
        var index = System.Text.RegularExpressions.Regex.Match(result, @"Read (.+README\.md)").Groups[1].Value;
        Assert.True(File.Exists(index), result);
        Assert.Contains("clean-key-and-round.xml", File.ReadAllText(index));

        // ...but not the whole 19 KB document
        Assert.True(result.Length < 4000, $"default answer is too big ({result.Length} chars)");
    }

    /// <summary>Nodes the document has no row for, asked for in the cold builds of 2026-12-31.</summary>
    [Theory]
    [InlineData("Format Date/Time String", @"`time format string (%c)`, `seconds (now)`, `UTC format`; outputs: `date/time string`")]
    [InlineData("Number To Boolean Array", "`Boolean array`, `number`")]
    public void ANodeWithNoRowInTheDocumentIsAnsweredFromTheTables(string node, string terminals)
    {
        Assert.Contains(terminals, KnowledgeTools.AixmlReference(node: node));
        Assert.Contains(terminals, KnowledgeTools.AixmlReference(node: $"Select,{node}"));
    }

    [Fact]
    public void ANodeTheDocumentHasARowForIsNotAnsweredTwice() =>
        Assert.DoesNotContain("inputs in order:", KnowledgeTools.AixmlReference(node: "Generate User Event"));

    [Fact]
    public void AllReturnsTheWholeDocument() =>
        Assert.Equal(KnowledgeTools.Load(), KnowledgeTools.AixmlReference("all"));

    /// <summary>
    /// A term that is in neither a heading nor the text still has to explain itself and point
    /// somewhere. It now arrives via the lookup fallback, so the wording is the lookup's.
    /// </summary>
    [Fact]
    public void UnknownSectionExplainsItselfInsteadOfFailing()
    {
        var result = KnowledgeTools.AixmlReference("does-not-exist");

        Assert.Contains("Nothing in the AIXML reference mentions", result);
        Assert.Contains("Sections (pass one as `section`)", result);
    }

    [Fact]
    public void ResourceAccessorReturnsTheSameDocument() =>
        Assert.Equal(KnowledgeTools.Load(), KnowledgeTools.AixmlReferenceResource());

    // ---------- node lookup ----------

    private const string Doc = """
        # Title

        ## 8. Multi-terminal nodes

        Some prose about Build Waveform in a paragraph.

        | Node | Inputs | Outputs |
        |---|---|---|
        | `Build Waveform` | `waveform`, `t0`, `dt`, `Y` | `output waveform` |
        | `Index Array` | `array`, `index` | `element` |

        ### Indexing a 2D array

        ```xml
        <Node _name="Index Array" dimensions="2"
              inputs="array:1.a,index (row):2.b,disabled index (col):" />
        ```

        ## 9. Something else
        """;

    /// <summary>
    /// A table row without its header is unusable - `| `Build Waveform` | `waveform`, `t0` |`
    /// does not say which column is inputs and which is outputs.
    /// </summary>
    [Fact]
    public void ATableRowComesBackWithItsHeader()
    {
        var result = KnowledgeTools.Lookup(Doc, "Build Waveform", 40);

        Assert.Contains("| Node | Inputs | Outputs |", result);
        Assert.Contains("`output waveform`", result);
        // and NOT the unrelated row
        Assert.DoesNotContain("`Index Array` | `array`", result);
    }

    /// <summary>Half an XML snippet cannot be copied, so a fence comes back whole.</summary>
    [Fact]
    public void AHitInsideACodeBlockReturnsTheWholeBlock()
    {
        var result = KnowledgeTools.Lookup(Doc, "disabled index", 40);

        Assert.Contains("<Node _name=\"Index Array\" dimensions=\"2\"", result);
        Assert.Contains("disabled index (col)", result);
    }

    [Fact]
    public void EachPassageIsLabelledWithItsHeading()
    {
        Assert.Contains("[Indexing a 2D array]", KnowledgeTools.Lookup(Doc, "disabled index", 40));
        Assert.Contains("[8. Multi-terminal nodes]", KnowledgeTools.Lookup(Doc, "Build Waveform", 40));
    }

    [Fact]
    public void AMultiLineFenceHitCountsOnce()
    {
        // "Index Array" appears on one fence line and one table row: two passages, not four.
        var result = KnowledgeTools.Lookup(Doc, "Index Array", 40);

        Assert.StartsWith("2 passage(s)", result);
    }

    [Fact]
    public void AnUnknownTermSaysWhatToDoNext()
    {
        var result = KnowledgeTools.Lookup(Doc, "Nonexistent Node", 40);

        Assert.Contains("Nothing in the AIXML reference mentions", result);
        Assert.Contains("export a VI that already uses it", result);
    }

    /// <summary>
    /// The regression this whole feature exists for: a VI generator could not find a subsection
    /// added to section 8 the same day, because section 8 came back as tens of kB that the client
    /// spills into a one-line JSON file. It re-derived the fact by exporting a VI instead.
    ///
    /// THIS TEST USED TO COMPARE THE TWO LENGTHS - the node lookup had to be under a tenth of the
    /// section - and that assertion died with the thing it was measuring. Since 2026-09-07 an
    /// over-long section is answered with its subsection index instead of its body, so the
    /// section is now SMALLER than a node lookup and the ratio inverted. Keeping the ratio would
    /// have meant loosening it until it passed, which asserts nothing; what actually matters is
    /// that the node lookup lands on the content, and that neither answer floods.
    /// </summary>
    [Fact]
    public void TheRealDocumentAnswersANodeQueryWithoutReturningSectionEight()
    {
        var whole = KnowledgeTools.AixmlReference(section: "8");
        var focused = KnowledgeTools.AixmlReference(node: "disabled index");

        // The point of the node lookup: the exact row, from inside a section nobody fetched.
        Assert.Contains("disabled index (col)", focused);
        Assert.DoesNotContain("disabled index (col)", whole);

        // And neither route may return something the client has to spill to a file.
        Assert.True(focused.Length < 20_000, $"node lookup returned {focused.Length} chars");
        Assert.True(whole.Length < 20_000, $"section 8 returned {whole.Length} chars");
    }

    [Fact]
    public void ABigSectionSaysThatNodeLookupExists()
    {
        var result = KnowledgeTools.AixmlReference(section: "8");

        Assert.Contains("node='<name>'", result);
    }

    /// <summary>
    /// SECTION 8 COULD NOT BE READ AT ALL. Measured 2026-09-07: 89 521 characters, which overruns
    /// the client's tool-output limit, so the whole answer was spilled to a file - and a file
    /// holding one JSON string is not greppable, so it cost two extra `grep` calls to find one
    /// paragraph. It is also the section the document's own multi-terminal rule sends you to.
    ///
    /// The previous behaviour appended "call again with node= instead" to an answer that had
    /// already blown the limit, so the advice arrived inside the thing it was warning about.
    /// </summary>
    [Fact]
    public void AnOverLongSectionComesBackAsAnIndexRatherThanUnreadably()
    {
        var result = KnowledgeTools.AixmlReference(section: "8");

        Assert.True(result.Length < 20_000,
            $"section 8 still returns {result.Length} chars, which the client spills to a file");
        Assert.Contains("Subsections (pass one as `section`)", result);
        Assert.Contains("too large to return whole", result);
    }

    /// <summary>An index is only useful if every title in it actually resolves.</summary>
    [Fact]
    public void EverySubsectionTheIndexNamesCanBeFetched()
    {
        var index = KnowledgeTools.AixmlReference(section: "8");
        var titles = index.Split('\n')
            .SkipWhile(l => !l.StartsWith("Subsections", StringComparison.Ordinal))
            .Skip(1)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && l.EndsWith("kB)", StringComparison.Ordinal))
            .Select(l => l[..l.LastIndexOf("   (", StringComparison.Ordinal)].Trim())
            .ToList();

        Assert.True(titles.Count >= 3, $"the index named only {titles.Count} subsections");
        foreach (var title in titles)
            Assert.NotNull(KnowledgeTools.FindSubsection(KnowledgeTools.Load(), title));
    }

    /// <summary>
    /// The raw chunks stay reachable, and no content is lost between them - an index that hid
    /// half the section would be a worse failure than the one it replaced.
    /// </summary>
    [Fact]
    public void ThePagesCoverTheWholeSection()
    {
        var joined = new System.Text.StringBuilder();
        var pages = 0;
        for (var page = 1; page <= 20; page++)
        {
            var chunk = KnowledgeTools.AixmlReference(section: "8", page: page);
            Assert.StartsWith("[", chunk, StringComparison.Ordinal);
            Assert.True(chunk.Length < 21_000, $"chunk {page} is {chunk.Length} chars");

            joined.Append(chunk[(chunk.IndexOf(']') + 1)..]);
            pages = page;
            if (chunk.Contains($"chunk {page} of {page}]", StringComparison.Ordinal)) break;
        }

        Assert.True(pages > 1, "section 8 should need more than one chunk");

        // The terminal rows are what a caller comes to this section for; none may fall between
        // two chunks, which is why the cut is on a line boundary.
        var text = joined.ToString();
        Assert.Contains("| `Select` |", text, StringComparison.Ordinal);
        Assert.Contains("| `Build Path` |", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// `Split` cuts on `##` only, so a `###` subsection was invisible to section= even though the
    /// tool promises "part of a title" - measured on 'Polymorphic subVI calls'.
    /// </summary>
    [Fact]
    public void ASubsectionTitleResolvesToThatSubsection()
    {
        var body = KnowledgeTools.FindSubsection(KnowledgeTools.Load(), "Polymorphic subVI calls");

        Assert.NotNull(body);
        Assert.StartsWith("### ", body);
        Assert.Contains("instance", body!, StringComparison.OrdinalIgnoreCase);
        // stops at the next heading rather than running to the end of the document
        Assert.DoesNotContain("\n## ", body);
    }

    /// <summary>
    /// The label a lookup prints must be a label the tool accepts. Measured: a node lookup showed
    /// `[Reading a CSV: three things about `Read Delimited Spreadsheet` worth not re-deriving]`,
    /// and feeding exactly that back as section= answered "nothing mentions it".
    /// </summary>
    [Fact]
    public void AHeadingWithBackticksCanBeFedBackVerbatim()
    {
        const string doc = """
            ## 8. Nodes

            ### Reading a CSV: three things about `Read Delimited Spreadsheet` worth knowing

            body text here

            ## 9. Next
            """;

        Assert.NotNull(KnowledgeTools.FindSubsection(
            doc, "Reading a CSV: three things about `Read Delimited Spreadsheet` worth knowing"));
        // and without them, since a caller may well strip them
        Assert.NotNull(KnowledgeTools.FindSubsection(
            doc, "Reading a CSV: three things about Read Delimited Spreadsheet worth knowing"));
    }

    [Fact]
    public void SectionAcceptsASubsectionTitle()
    {
        var result = KnowledgeTools.AixmlReference(section: "Polymorphic subVI calls");

        Assert.DoesNotContain("No section matched", result);
        Assert.StartsWith("### ", result);
    }

    /// <summary>
    /// A term that exists but is not a heading used to answer "No section matched" plus a list of
    /// numbers, which reads as "not documented". Show the passages instead.
    /// </summary>
    [Fact]
    public void AnUnknownSectionFallsBackToLookingTheTermUp()
    {
        var result = KnowledgeTools.AixmlReference(section: "graph21703");

        Assert.DoesNotContain("No section matched", result);
        Assert.Contains("graph21703", result);
    }

    /// <summary>
    /// 'error in (no error)' hit 100 passages and filled a caller's context without answering it.
    /// A flooded lookup names the headings so the next call can be aimed.
    /// </summary>
    [Fact]
    public void AFloodedLookupOffersHeadingsInsteadOfEveryPassage()
    {
        var result = KnowledgeTools.AixmlReference(node: "error in (no error)");

        Assert.Contains("That term is everywhere", result);
        Assert.Contains("ask for one of them with section=", result);
        Assert.True(result.Length < 12_000, $"flooded answer is still {result.Length} chars");
    }

    // ---------- ranking ----------

    /// <summary>
    /// The measured failure: node='Select' returned 29 passages about `selector`, `selectin` and
    /// "selects", and the Select node's own terminal `s? t\3Af` was in none of the shown ones.
    /// The reference writes node names in backticks, so that beats a bare substring.
    /// </summary>
    [Theory]
    [InlineData("| `Select` | `s? t\\3Af` |", 5)]        // the row actually wanted - keyed ON it
    [InlineData("| a node | see `Select` |", 3)]         // mentions it, but is not about it
    [InlineData("a `Select node` in prose", 2)]
    [InlineData("the Select node picks one", 1)]         // whole word, no backticks
    [InlineData("CaseFrame carries `selector`", 0)]      // substring only - rank last
    [InlineData("`selectin` and `selectout`", 0)]
    public void BacktickedNamesOutrankSubstrings(string passage, int expected) =>
        Assert.Equal(expected, KnowledgeTools.Rank(passage, "Select"));

    /// <summary>
    /// RANK 3 WAS NOT ENOUGH, measured 2026-09-07. `node='Select'` answered "34 passages, that
    /// term is everywhere - showing 8" and the terminal row was among the eight but buried, since
    /// every other backticked mention scored the same 3. A row whose FIRST CELL is the term is
    /// about the term; prose merely uses it. So a leading cell outranks a mention.
    ///
    /// The exactness matters as much as the boost: a `Select (Array)` row must not answer a
    /// lookup for `Select`.
    /// </summary>
    [Theory]
    [InlineData("| `Select (Array)` | `x` |")]
    [InlineData("| `Selector` | `x` |")]
    public void ALeadingCellMustMatchTheTermExactly(string passage) =>
        Assert.True(KnowledgeTools.Rank(passage, "Select") < 5,
                    "a different node's row was promoted as if it were the term's own");

    /// <summary>The three-line passage a table hit produces - header, rule, row - must still be
    /// recognised, because that is the only shape a real lookup ever sees.</summary>
    [Fact]
    public void ATableHitIsRankedFromItsRowAndNotItsHeader()
    {
        var passage = "[8. Multi-terminal nodes]\n| Node | inputs | outputs |\n|---|---|---|\n"
                    + "| `Select` | `t`, `s`, `f` | `s? t\\3Af` |";

        Assert.Equal(5, KnowledgeTools.Rank(passage, "Select"));
    }

    [Fact]
    public void TheTerminalRowLeadsAFloodedLookup()
    {
        var result = KnowledgeTools.AixmlReference(node: "Select");

        // Not just "before `selector`" - the row must be the FIRST passage of the answer, which
        // is what makes an 8-of-34 sample usable.
        var row = result.IndexOf("| `Select` |", StringComparison.Ordinal);
        Assert.True(row >= 0, "the Select node's own terminal row is missing entirely");

        var otherBacktick = result.IndexOf("`Select`", StringComparison.Ordinal);
        Assert.True(otherBacktick >= row - 2,
            "some other `Select` passage is still printed before the terminal row");
    }

    [Fact]
    public void AFloodedLookupShowsTheExactMatchFirst()
    {
        var result = KnowledgeTools.AixmlReference(node: "Select");

        // `Select` in backticks must appear before the `selector` attribute rows it used to bury
        var exact = result.IndexOf("`Select`", StringComparison.Ordinal);
        var selector = result.IndexOf("`selector`", StringComparison.Ordinal);
        Assert.True(exact >= 0, "the Select node's own row is missing entirely");
        Assert.True(selector < 0 || exact < selector,
            "`selector` passages still come before the `Select` node itself");
    }

    /// <summary>
    /// Issue #106: the lookup for In Range and Coerce returned only its terminal row, so nothing
    /// said that a node without includeLow/includeHigh excludes BOTH limits.
    /// </summary>
    [Fact]
    public void InRangeAndCoerceLookupNamesItsIncludeModes()
    {
        var result = KnowledgeTools.AixmlReference(node: "In Range and Coerce");

        Assert.Contains("includeLow=\"true\"", result);
        Assert.Contains("includeHigh=\"true\"", result);
        Assert.Contains("both-excluded mode", result);
    }

    [Fact]
    public void NodeTakesPrecedenceOverSection()
    {
        var result = KnowledgeTools.AixmlReference(section: "5", node: "Build Waveform");

        Assert.StartsWith("", result);
        Assert.Contains("passage(s) in the AIXML reference mention", result);
    }

    // ---------- batched lookup ----------

    /// <summary>
    /// The reason batching exists. Generating one VI took 18 single-term lookups, and because a
    /// term is matched by substring the same text came back repeatedly - the 2D-indexing code
    /// block answered `Index Array`, `disabled index` and `Array Subset` alike. A batch prints
    /// each passage once.
    /// </summary>
    [Fact]
    public void APassageSharedByTwoTermsIsPrintedOnce()
    {
        var result = KnowledgeTools.LookupMany(Doc, ["Index Array", "disabled index"], 40);

        Assert.Equal(1, Occurrences(result, "disabled index (col)"));
    }

    [Fact]
    public void EveryTermGetsItsOwnBlock()
    {
        var result = KnowledgeTools.LookupMany(Doc, ["Build Waveform", "Index Array"], 40);

        Assert.Contains("── Build Waveform ──", result);
        Assert.Contains("── Index Array ──", result);
        Assert.Contains("2 terms looked up", result);
    }

    /// <summary>
    /// Silence would read as "not documented", which is the exact failure the whole tool exists
    /// to prevent. A term whose passages all appeared earlier has to say so.
    /// </summary>
    [Fact]
    public void ATermWhoseHitsWereAllShownSaysSoInsteadOfLookingLikeAMiss()
    {
        var result = KnowledgeTools.LookupMany(Doc, ["disabled index", "index (row)"], 40);

        Assert.Contains("already shown above", result);
        Assert.DoesNotContain("Nothing in the AIXML reference mentions \"index (row)\"", result);
    }

    [Fact]
    public void AMissInsideABatchIsStillReportedAsAMiss()
    {
        var result = KnowledgeTools.LookupMany(Doc, ["Build Waveform", "Nonexistent Node"], 40);

        Assert.Contains("`output waveform`", result);
        Assert.Contains("Nothing in the AIXML reference mentions \"Nonexistent Node\"", result);
    }

    /// <summary>
    /// One term must behave exactly as it did before batching existed - no batch header, no
    /// term rule - or every existing caller's output changes for nothing.
    /// </summary>
    [Fact]
    public void ASingleTermAnswerIsUnchangedByBatching()
    {
        var direct = KnowledgeTools.Lookup(Doc, "Build Waveform", 40);
        var viaMany = KnowledgeTools.LookupMany(Doc, ["Build Waveform"], 40);

        Assert.Equal(direct, viaMany);
        Assert.DoesNotContain("terms looked up", direct);
        Assert.DoesNotContain("──", direct);
    }

    [Fact]
    public void DuplicateAndBlankTermsCollapse()
    {
        var result = KnowledgeTools.LookupMany(Doc, ["Build Waveform", "build waveform", "  "], 40);

        // one distinct term left, so the single-term format applies
        Assert.DoesNotContain("terms looked up", result);
    }

    [Theory]
    [InlineData("Select,Index Array,Not", 3)]
    [InlineData("Select, Index Array , Not ", 3)]
    [InlineData("Select\nIndex Array\nNot", 3)]
    [InlineData("Build Waveform", 1)]
    [InlineData(",,Select,,", 1)]
    public void ParseTermsSplitsOnCommasAndNewlines(string raw, int expected) =>
        Assert.Equal(expected, KnowledgeTools.ParseTerms(raw).Count);

    /// <summary>
    /// A comma is unambiguously a separator here: node and terminal names in these documents
    /// carry none - AIXML's `\2C` escape exists precisely because a raw comma separates entries.
    /// </summary>
    [Fact]
    public void NodeAcceptsACommaSeparatedListAgainstTheRealDocument()
    {
        var result = KnowledgeTools.AixmlReference(node: "Build Waveform,String To Path,Subtract");

        Assert.Contains("3 terms looked up", result);
        Assert.Contains("── String To Path ──", result);
        Assert.Contains("`x-y`", result);
    }

    /// <summary>
    /// The real payoff, on the real document and on the real workload: these are the exact 18
    /// terms one VI generation looked up one at a time. One batched call must cost materially
    /// less text, because the shared passages and the repeated table headers are printed once.
    /// The measurement is printed so the number in the docs can be re-checked rather than
    /// trusted.
    /// </summary>
    [Fact]
    public void ABatchIsSmallerThanTheSameTermsAskedSeparately()
    {
        string[] terms = [
            "Build Waveform", "Index Array", "Array Size", "disabled index", "Unbundle By Name",
            "Select", "String To Path", "waveform", "Empty String", "Greater?", "Subtract",
            ".and.", ".not. x", "Match Pattern", "Array Subset", "Read Delimited Spreadsheet",
            "Time Stamp", "Not An Error"];

        var separately = terms.Sum(t => KnowledgeTools.AixmlReference(node: t).Length);
        var batched = KnowledgeTools.AixmlReference(node: string.Join(',', terms)).Length;

        output.WriteLine($"{terms.Length} terms");
        output.WriteLine($"  one at a time : {separately,7} chars over {terms.Length} round trips");
        output.WriteLine($"  one batch     : {batched,7} chars over 1 round trip");
        output.WriteLine($"  saved         : {separately - batched,7} chars " +
                         $"({100.0 - 100.0 * batched / separately:F1}%)");

        Assert.True(batched < separately,
            $"batched {batched} chars is not smaller than {separately} asked one at a time");
    }

    /// <summary>
    /// Cheaper is worthless if it stops answering. The per-term budget in a batch is small, so
    /// this pins the actual facts that run needed: the terminal names it would otherwise have
    /// guessed. Every string here is one a guess got wrong or nearly wrong.
    /// </summary>
    [Fact]
    public void ALargeBatchStillCarriesEveryTerminalNameItWasAskedFor()
    {
        var result = KnowledgeTools.AixmlReference(node:
            "Build Waveform,Index Array,Array Size,Unbundle By Name,Select,String To Path," +
            "Empty String,Greater?,Subtract,.and.,.not. x,Array Subset,Time Stamp");

        Assert.Contains("output waveform", result);      // Build Waveform
        Assert.Contains("size(s)", result);              // Array Size, not 'size'
        Assert.Contains("s? t\\3Af", result);            // Select, with the escaped colon
        Assert.Contains("x > y?", result);               // Greater?, with the spaces
        Assert.Contains("x-y", result);                  // Subtract, without them
        Assert.Contains("x .and. y?", result);           // And
        Assert.Contains(".not. x?", result);             // Not
        Assert.Contains("empty?", result);               // Empty String/Path?
        Assert.Contains("subarray", result);             // Array Subset
        Assert.Contains("To Time Stamp", result);        // the coercion Build Waveform's t0 needs
    }

    // ---------- context around a hit (issue #74) ----------

    private const string ContextDoc = """
        # Title

        ## 7. Structures

        ### For Loop

        **`maxin` wires `N`. `count` does not - it names the loop's `i` net.**

        NI's own export settles it:

        ```xml
        <Structure _name="For Loop" count="427.value" maxin="1426.value"/>
        ```

        `maxin` takes the net of an int32 constant, while `count` holds the structure's own uid.

        What `count` is not:

        | what was written | answer |
        |---|---|
        | `count="5"` | `For Loop: N is not wired` |
        | `count="137.value"` | same, plus `undirected tunnel` twice |
        | `mode="index"` tunnel | `errorCode 0` |

        A long paragraph about tunnels, line one.
        line two of it.
        line three of it.
        line four of it.
        line five mentions Shift Register here.
        line six of it.
        line seven of it.
        line eight of it.
        line nine of it.
        line ten of it.
        line eleven of it.
        line twelve of it.

        ## 8. Next
        """;

    /// <summary>
    /// THE ISSUE ITSELF. `node='For Loop'` returned NI's export with no sentence around it, and
    /// `count="427.value"` read as "wire the count here". The sentence after the block is the one
    /// that says `count` is the loop's own uid.
    /// </summary>
    [Fact]
    public void ACodeBlockComesWithItsIntroductionAndItsExplanation()
    {
        var result = KnowledgeTools.Lookup(ContextDoc, "_name=\"For Loop\"", 40);

        Assert.Contains("NI's own export settles it:", result);
        Assert.Contains("count=\"427.value\"", result);
        Assert.Contains("`count` holds the structure's own uid", result);
    }

    /// <summary>A table brings the sentence that says what the table is a list OF.</summary>
    [Fact]
    public void ATableRowComesWithTheSentenceIntroducingTheTable()
    {
        var result = KnowledgeTools.Lookup(ContextDoc, "N is not wired", 40);

        Assert.Contains("What `count` is not:", result);
        Assert.Contains("| what was written | answer |", result);
    }

    /// <summary>
    /// `| count="137.value" | same, plus ... |` never names the For Loop error it repeats, so a
    /// lookup that matched lines literally left it out - and the reporter concluded the table
    /// did not cover a `count` net at all.
    /// </summary>
    [Fact]
    public void ASameRowArrivesWithTheRowItRefersTo()
    {
        var byAntecedent = KnowledgeTools.Lookup(ContextDoc, "N is not wired", 40);
        Assert.Contains("`count=\"137.value\"`", byAntecedent);

        // and the other way round: a hit on the "same" row shows what "same" means
        var bySameRow = KnowledgeTools.Lookup(ContextDoc, "undirected tunnel", 40);
        Assert.Contains("`For Loop: N is not wired`", bySameRow);

        // an unrelated row of the same table stays out
        Assert.DoesNotContain("`errorCode 0`", byAntecedent);
    }

    /// <summary>
    /// A heading that IS the term opens the section about it, and its lead paragraph is where the
    /// rule lives. It must come back, and come back FIRST.
    /// </summary>
    [Fact]
    public void AHeadingThatIsTheTermBringsItsLeadAndRanksFirst()
    {
        var result = KnowledgeTools.Lookup(ContextDoc, "For Loop", 40);

        var lead = result.IndexOf("`maxin` wires `N`", StringComparison.Ordinal);
        Assert.True(lead >= 0, "the section's lead paragraph is missing");
        Assert.True(lead < result.IndexOf("<Structure", StringComparison.Ordinal),
            "the code example still comes before the rule that explains it");
    }

    /// <summary>
    /// A table under the term's own heading is about the term in every row, including the rows
    /// that never name it - `mode="index"` tunnel → `errorCode 0` is the working answer.
    /// </summary>
    [Fact]
    public void ATableInTheTermsOwnSectionComesBackWhole()
    {
        var result = KnowledgeTools.Lookup(ContextDoc, "For Loop", 40);

        Assert.Contains("`count=\"5\"`", result);
        Assert.Contains("`count=\"137.value\"`", result);
        Assert.Contains("`errorCode 0`", result);
    }

    /// <summary>
    /// A paragraph of the term's own section that names it without backticks must not lose to a
    /// backticked mention elsewhere - measured: a 5-term batch dropped the For Loop section's
    /// last-value tunnel rule behind `For Loop` mentions in other sections.
    /// </summary>
    [Fact]
    public void ThePassagesOfTheTermsOwnSectionOutrankMentionsElsewhere()
    {
        const string doc = """
            ## 1. Elsewhere

            A list naming `Probe` in passing.

            ## 2. Structures

            ### Probe

            A lead.

            ```xml
            <Structure/>
            ```

            What the block means.

            An Out tunnel of a Probe without mode carries the last value.

            ## 3. More

            Another `Probe` mention.
            """;

        var result = KnowledgeTools.Lookup(doc, "Probe", 40);

        var rule = result.IndexOf("carries the last value", StringComparison.Ordinal);
        Assert.True(rule >= 0, "the own-section paragraph is missing");
        Assert.True(rule < result.IndexOf("in passing", StringComparison.Ordinal),
            "a mention elsewhere still outranks the section about the term");
        Assert.True(rule < result.IndexOf("Another `Probe`", StringComparison.Ordinal));
    }

    /// <summary>The acceptance build's batch, against the real document.</summary>
    [Fact]
    public void TheRealForLoopRulesSurviveABatch()
    {
        var result = KnowledgeTools.AixmlReference(
            node: "For Loop,Increment,To Double Precision Float,Merge Errors,Unbundle By Name");

        Assert.Contains("**`maxin` wires `N`. `count` does not", result);
        Assert.Contains("WITHOUT `mode` the tunnel carries the LAST value", result);
        Assert.Contains("zero times", result);
        Assert.Contains("`count=\"\"` plus one `mode=\"index\"` input tunnel", result);
        // the Out tunnel's spelling, not only its rule
        Assert.Contains("mode=\"index\" outputs=\"value:<net outside>\"", result);
    }

    /// <summary>
    /// A section whose title BEGINS with the term is that term's section, and its code blocks come
    /// back even though they never write the term - `<ShiftReg>` is not "Shift registers".
    /// </summary>
    [Fact]
    public void ASectionTitledWithTheTermAndMoreReturnsItsBlocks()
    {
        const string doc = """
            ## 1. Structures

            ### Probe pairs - `<Pair>`, and why they matter

            A probe pair is a child of the loop.

            ```xml
            <Pair uid="1"/>
            ```

            | | |
            |---|---|
            | `<Left>` | the read side |

            ### Probes and more

            Unrelated to the term "Probe pairs".

            ```xml
            <Other/>
            ```
            """;

        var result = KnowledgeTools.Lookup(doc, "Probe pairs", 40);

        Assert.Contains("<Pair uid=\"1\"/>", result);
        Assert.Contains("| `<Left>` | the read side |", result);
        Assert.DoesNotContain("<Other/>", result);
    }

    /// <summary>The second acceptance build's batch: the shift register spelling without section=.</summary>
    [Fact]
    public void TheRealShiftRegisterSpellingSurvivesABatch()
    {
        var result = KnowledgeTools.AixmlReference(
            node: "For Loop,Shift registers,Tunnel,To Double Precision Float,Merge Errors");

        Assert.Contains("<ShiftReg uid=", result);
        Assert.Contains("| `<Right>` |", result);
    }

    /// <summary>The SINGULAR a reader types reaches the plural section - `Shift register`.</summary>
    [Fact]
    public void TheSingularTermReachesThePluralSection()
    {
        var result = KnowledgeTools.AixmlReference(
            node: "For Loop,Shift register,class constant,To Double Precision Float,Merge Errors,Tunnel,last value,indexing");

        // the element spelling, which is what the cold build had to fetch with section=
        Assert.Contains("<ShiftReg uid=", result);
        Assert.Contains("<Right inputs=", result);
    }

    /// <summary>The class-constant seed's spelling comes back from a batch, not only its rule.</summary>
    [Fact]
    public void TheRealClassConstantSeedSpellingSurvivesABatch()
    {
        var result = KnowledgeTools.AixmlReference(
            node: "For Loop,Shift registers,class constant,To Double Precision Float,Tunnel");

        // the class constant is authored directly since NI's converter went (2026-12-21)
        Assert.Contains("type=\"ref{UDClassInst}\" class=", result);
    }

    /// <summary>The longer For Loop lead must still carry the maxin rule whole, not cut mid-way.</summary>
    [Fact]
    public void TheForLoopLeadCarriesTheSummaryAndTheMaxinRuleWhole()
    {
        var result = KnowledgeTools.AixmlReference(node: "For Loop");

        Assert.Contains("**In short, each rule measured below:**", result);
        Assert.Contains("listed and never tried.", result);
    }

    /// <summary>
    /// The document is hard-wrapped, so a prose hit used to be one wrapped line - half a
    /// sentence. A long paragraph comes back as a window around the hit, marked as cut.
    /// </summary>
    [Fact]
    public void AProseHitReturnsItsParagraphWindowedWhenLong()
    {
        var result = KnowledgeTools.Lookup(ContextDoc, "Shift Register", 40);

        Assert.Contains("line four of it.", result);
        Assert.Contains("line six of it.", result);
        Assert.Contains("…", result);
        Assert.DoesNotContain("line one", result);
        Assert.DoesNotContain("line twelve of it.", result);
    }

    /// <summary>Measured on `node='For Loop'`: two hits four lines apart printed three lines twice.</summary>
    [Fact]
    public void TwoWindowsInOneParagraphDoNotOverlap()
    {
        const string doc = """
            ## 1. Prose

            line one names Probe.
            line two.
            line three.
            line four.
            line five.
            line six names Probe.
            line seven.
            line eight.
            """;

        var result = KnowledgeTools.Lookup(doc, "Probe", 40);

        // first window: lines one to five; the second used to clamp back to four to eight
        Assert.Equal(1, Occurrences(result, "line four."));
        Assert.Contains("line six names Probe.", result);
        Assert.Contains("line eight.", result);
    }

    [Fact]
    public void ContextIsNotPrintedTwiceAsItsOwnPassage()
    {
        // The explanation paragraph mentions `count`; it arrives with the code block, and must not
        // then be printed a second time as a prose hit of its own. Same for the table's lead-in.
        var result = KnowledgeTools.Lookup(ContextDoc, "count", 40);

        Assert.Equal(1, Occurrences(result, "`count` holds the structure's own uid"));
        Assert.Equal(1, Occurrences(result, "What `count` is not:"));
    }

    /// <summary>Issue #74 against the real document: everything the reporter needed is there.</summary>
    [Fact]
    public void TheRealForLoopLookupCarriesTheMaxinRule()
    {
        var result = KnowledgeTools.AixmlReference(node: "For Loop");

        Assert.Contains("**`maxin` wires `N`. `count` does not", result);
        Assert.Contains("which is the `i` terminal's net", result);
        Assert.Contains("`count=\"137.value\"`", result);
        Assert.Contains("What `count` is not", result);
        Assert.True(result.Length < 20_000, $"For Loop lookup returned {result.Length} chars");
    }

    /// <summary>
    /// Context costs characters, and an answer past the client's limit is spilled to a file
    /// nobody can grep. The 18-term workload of the batching measurement must stay inline, as a
    /// batch and term by term.
    /// </summary>
    [Fact]
    public void LookupsWithContextStayInsideTheInlineLimit()
    {
        string[] terms = [
            "Build Waveform", "Index Array", "Array Size", "disabled index", "Unbundle By Name",
            "Select", "String To Path", "waveform", "Empty String", "Greater?", "Subtract",
            ".and.", ".not. x", "Match Pattern", "Array Subset", "Read Delimited Spreadsheet",
            "Time Stamp", "Not An Error", "For Loop", "While Loop", "error in (no error)"];

        foreach (var t in terms)
        {
            var single = KnowledgeTools.AixmlReference(node: t);
            output.WriteLine($"{single.Length,7}  {t}");
            Assert.True(single.Length < 20_000, $"'{t}' returned {single.Length} chars");
        }

        var batched = KnowledgeTools.AixmlReference(node: string.Join(',', terms));
        output.WriteLine($"{batched.Length,7}  (batch of {terms.Length})");
        Assert.True(batched.Length < 20_000, $"the batch returned {batched.Length} chars");
    }

    // ---------- caching ----------

    /// <summary>
    /// Every document is an embedded resource, so it cannot change while the process lives -
    /// which makes reference equality the right assertion, and no invalidation the right design.
    /// Before this, every reference call re-read its resource out of the assembly and re-split it.
    /// </summary>
    [Fact]
    public void TheEmbeddedDocumentIsReadOncePerProcess() =>
        Assert.Same(KnowledgeTools.Load(), KnowledgeTools.Load());

    [Fact]
    public void SectionsAreSplitOncePerProcess() =>
        Assert.Same(KnowledgeTools.Sections("aixml-reference.md"),
                    KnowledgeTools.Sections("aixml-reference.md"));

    private static int Occurrences(string haystack, string needle)
    {
        var count = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0;
             i = haystack.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    /// <summary>
    /// Locate a repo-relative file. Anchored on this source file's compile-time path rather
    /// than the output directory, because the build output is not always inside the repo -
    /// a redirected OutDir (used when a running MCP server locks bin/) would otherwise make
    /// this test fail for a reason that has nothing to do with the code.
    /// </summary>
    private static string? FindRepoFile(
        string relative, [System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
    {
        foreach (var anchor in new[] { Path.GetDirectoryName(sourceFile), AppContext.BaseDirectory })
        {
            var directory = string.IsNullOrEmpty(anchor) ? null : new DirectoryInfo(anchor);
            while (directory is not null)
            {
                var candidate = Path.Combine(
                    directory.FullName, relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(candidate)) return candidate;
                directory = directory.Parent;
            }
        }
        return null;
    }
}
