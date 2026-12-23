using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMCP.Tests.Tools;

/// <summary>
/// Same drift guard as for the AIXML reference, plus one content check that matters: the DQMH
/// note exists mainly to record findings that are easy to get wrong, so if those statements
/// vanish the document has lost its point.
/// </summary>
public class DqmhKnowledgeTests
{
    [Fact]
    public void EmbeddedDqmhNoteIsByteIdenticalToTheFileInDocs()
    {
        var onDisk = FindRepoFile("docs/dqmh-patterns.md");
        Assert.NotNull(onDisk);

        Assert.Equal(
            File.ReadAllText(onDisk!).Replace("\r\n", "\n"),
            KnowledgeTools.Load("dqmh-patterns.md").Replace("\r\n", "\n"));
    }

    [Fact]
    public void NoArgumentReturnsASectionList()
    {
        var result = KnowledgeTools.DqmhReference();

        Assert.Contains("Sections (pass one as `section`)", result);
        Assert.True(result.Length < 2000, $"section list is too big ({result.Length} chars)");
    }

    [Fact]
    public void AllReturnsTheWholeDocument() =>
        Assert.Equal(KnowledgeTools.Load("dqmh-patterns.md"), KnowledgeTools.DqmhReference("all"));

    [Fact]
    public void ResourceAccessorMatchesTheTool() =>
        Assert.Equal(KnowledgeTools.Load("dqmh-patterns.md"), KnowledgeTools.DqmhReferenceResource());

    [Theory]
    // the load-bearing findings: losing any of these makes the note misleading
    [InlineData("Main.vi")]                 // two-loop core
    [InlineData("Obtain Broadcast Events")] // the fixed module API
    [InlineData("UserEvent")]               // the typed event contract
    [InlineData("Unsupported SubVI")]       // why a module cannot be generated
    [InlineData("lvlibp")]                  // packed libraries are readable
    public void KeyFindingsArePresent(string needle) =>
        Assert.Contains(needle, KnowledgeTools.Load("dqmh-patterns.md"));

    /// <summary>
    /// SHA-256 of the lowercased customer, product and module tokens this repo must never
    /// contain. They are hashed on purpose: a plain denylist would make THIS file the one
    /// place where the customer and their products are named together — the guard would be
    /// the leak. Hashes still fail the build on a real leak, and a failure prints the
    /// offending token, which by then is in the document anyway.
    ///
    /// To extend: hash the lowercased token with SHA-256 and add it here.
    /// </summary>
    private static readonly HashSet<string> ForbiddenTokenHashes =
    [
        "aa7e5b234e1d55967bf0a316395a2eab6cb3370332c0f251f0e44a5afb84fc68",
        "15e389361ec9345a955d2d1832275a7885b20c663ab535cffd134174cdec9dc1",
        "0e9dbf302dc48c67dfb50487c3e7473b1f5cdb0cd4e57d1bac600d3043cc38e8",
        "3aecd5bfd5c9a1afad2768b60682b97110c79a959203bb91a5487d0633ff8e71",
        "980a0b90bc158a429b9233476b5f4fb751f145871bcfddb9d54d40079a3edf63",
        "5050945cdfa28646d140e7765f89567ad52f8f3585c37effbab5ad575da8d012",
        "3be7a505483c0050243c5cbad4700da13925aa4137a55e9e33efd8bc4d05850f",
        "62b0f1b617cae30dc776251b674fc4b7a5b6fd31647e4c297f6af72214e3831e",
        "0c873ecbd3c57a0116ca9190d67c9d72bc0154efc4f81cca5d11c62181846184",
        "27301716ef81140f720afd91224766d14e49fd37854a3a5ad1b9d270f4dd9634",
    ];

    /// <summary>
    /// Occurrences that are ordinary technical English, not the customer's name. One of the
    /// forbidden tokens is a common word on its own — it is hashed because the product name
    /// is two words and either half alone must trip the guard — so the benign uses have to
    /// be named here rather than by weakening the denylist.
    ///
    /// Keyed by document and token, so the same word appearing in a NEW document still fails.
    /// Add an entry only after reading the surrounding sentence and confirming it is generic.
    /// </summary>
    private static readonly HashSet<(string Document, string Token)> BenignOccurrences =
    [
        // "89 50 4E 47 magic" - the PNG file signature, in the icon section.
        ("vi-server-reference.md", "magic"),

        // LabVIEW's own built-in end-of-line constant, listed beside TAB, CRTN and 0STR in
        // the FixedConst table. Measured from NI's export corpus - it is the literal _name a
        // generated <FixedConst> must carry, so it cannot be paraphrased away without making
        // the reference unusable. Narrow on purpose: this document and this token only.
        ("aixml-reference.md", "eol"),

        // The same constant in the composer's FIXED table (AIXML name -> the bDFixed `cnst`
        // code), which reached the scripts scan when the composer moved to
        // scripts/aixml-pylabview on 2026-10-12. It is the _name a <FixedConst> carries, so it
        // cannot be renamed. Narrow on purpose: this file and this token only.
        ("aixml2vi.py", "eol"),

        // NI's own App Builder provider resource\Framework\Providers\Builds\AppBuilder\
        // AB_Is_Not_EOL_Device.vi - "end of life" device - named as the PROVENANCE of one
        // harvested invoke part and its property row, since the parts ship (2026-10-12). It is
        // NI's file name, so it cannot be renamed. Narrow on purpose: these two files only.
        // LabVIEW's own terminal names `convert eol (F)` of Read File and Write File, copied from
        // resource\labview.rsc (block DNm#) by learn_primitives.py on 2026-12-10 - the name the
        // composer must write, so it cannot be renamed. Narrow on purpose: this file and token only.
        ("terminal-names-labview.tsv", "eol"),

        ("invoke__LV_TargetItem__Get Tag.xml", "eol"),
        ("vi-server-props.json", "eol"),

        // The GdevCon7 talk shows a TestStand sequence tree whose main sequence is named after
        // the end-of-line test it runs - "EOL" there is the industry's standard term for that
        // test stage, not the customer's product. Released by the author on 2026-09-21 after
        // reading the slide. Narrow on purpose: this document and this token only, and the
        // payload stripping above means it covers the ONE authored occurrence rather than the
        // seventeen the minified bundle and the base64 screenshots used to manufacture.
        ("MCP_Presentation.html", "eol"),
    ];

    [Theory]
    // Every embedded document, not just the two derived from the customer application:
    // a leak can be pasted into any of them, and the guard is worthless where it does not run.
    [InlineData("dqmh-patterns.md")]
    [InlineData("aixml-reference.md")]
    [InlineData("lvproj-structure.md")]
    [InlineData("lvlib-lvclass-structure.md")]
    [InlineData("vi-server-reference.md")]
    [InlineData("vi-server-methods.tsv")]
    [InlineData("vi-server-properties.tsv")]
    [InlineData("connector-pane-patterns.tsv")]
    [InlineData("labview-doc-generator.md")]
    [InlineData("labview-vi-generator.md")]
    [InlineData("labview-vi-editor.md")]
    [InlineData("CLAUDE.md")]
    public void NoCustomerOrProductIdentifiersLeakedIntoTheNotes(string document)
    {
        // Both notes were derived from a customer application. They must carry framework
        // vocabulary only - never the names of that project, its products or its modules.
        // Split on anything that is not a letter or digit, so a compound like
        // "Prefix_SomeName" decomposes into the atomic tokens the hashes cover.
        var text = KnowledgeTools.Load(document);

        foreach (var token in Regex.Split(text, "[^A-Za-z0-9]+"))
        {
            if (token.Length < 3) continue;

            var hash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(token.ToLowerInvariant()))).ToLowerInvariant();

            if (!ForbiddenTokenHashes.Contains(hash)) continue;
            Assert.True(BenignOccurrences.Contains((document, token.ToLowerInvariant())),
                $"{document} contains the forbidden identifier \"{token}\" - anonymise it, "
                + "or add it to BenignOccurrences if the sentence around it is generic "
                + "technical English rather than the customer's name.");
        }
    }

    /// <summary>
    /// The theory above can only reach documents an lvai_*_reference tool serves, because that is
    /// what KnowledgeTools.Load reads. Since 2026-08-23 the build also COPIES all of docs\ next to
    /// the exe, so files that are shipped but unserved - aixml-gap-census.md, aixml-node-gaps.tsv,
    /// lvai-internal-vis.tsv and the rest - now travel to other machines while sitting outside
    /// that guard. This walks the folder itself, so coverage follows what ships rather than what
    /// happens to be embedded, and a document added to docs\ is covered the moment it exists.
    /// </summary>
    [Fact]
    public void NoCustomerOrProductIdentifiersAnywhereInTheDocsFolder()
    {
        var anchor = Res.FindRepoFile("docs/aixml-reference.md");
        Assert.NotNull(anchor);
        var folder = Path.GetDirectoryName(anchor!)!;

        // Binary documents are skipped, exactly as the scripts\ guard below skips a .vi:
        // docs\ was text-only until the GdevCon7 material added .png and .mp4, and tokenising
        // a compressed image produces noise that cannot be reasoned about - one PNG's IDAT
        // stream happened to contain a forbidden token as three random bytes, which reads as
        // a leak and is not one. A picture CAN of course carry a customer name visually; this
        // guard never could see that, and skipping the file does not change what it covers.
        string[] textual = [".md", ".tsv", ".html", ".txt", ".json", ".csv", ".xml"];
        // announcements\ (posters, the GdevCon7 talk) moved out of docs\ on 2026-11-05 so it no
        // longer ships, but it is still published with the repository: walk it too.
        var announcements = Path.Combine(Path.GetDirectoryName(folder)!, "announcements");
        var files = new[] { folder, announcements }
            .Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "*", SearchOption.AllDirectories))
            .Where(f => textual.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .ToArray();
        Assert.True(files.Length >= 15, $"only {files.Length} text files found in {folder}");
        Assert.Contains(files, f => Path.GetFileName(f) == "MCP_Presentation.html");

        foreach (var (path, text) in ManyFiles.Read(files))
        {
            var name = Path.GetFileName(path);
            foreach (var token in Regex.Split(StripGeneratedPayloads(text),
                                              "[^A-Za-z0-9]+"))
            {
                if (token.Length < 3) continue;

                var hash = Convert.ToHexString(SHA256.HashData(
                    Encoding.UTF8.GetBytes(token.ToLowerInvariant()))).ToLowerInvariant();

                if (!ForbiddenTokenHashes.Contains(hash)) continue;
                Assert.True(BenignOccurrences.Contains((name, token.ToLowerInvariant())),
                    $"docs/{name} contains the forbidden identifier \"{token}\" - anonymise it, "
                    + "or add it to BenignOccurrences if the sentence around it is generic "
                    + "technical English rather than the customer's name.");
            }
        }
    }

    /// <summary>
    /// Removes the machine-generated payload of a self-contained HTML document - bundled
    /// &lt;script&gt; and &lt;style&gt;, and base64 data URIs - so only authored prose is
    /// tokenised. Same reasoning as skipping a .png: a minified bundle and a base64 screenshot
    /// are not text a reader can reason about, and tokenising them manufactures leaks.
    ///
    /// Measured on announcements/gdevcon7/MCP_Presentation.html (then docs/GdevCon7/), 7 090 619 characters: raw, it reports
    /// EOL 12x, eol 3x and datastore 2x. Stripped it is 63 620 characters and reports ONE
    /// occurrence, on the one line that really carries it. Allowlisting the raw hits instead
    /// would have made the guard blind to those two tokens in the document's actual prose.
    /// </summary>
    private static string StripGeneratedPayloads(string text) =>
        Regex.Replace(
            Regex.Replace(
                Regex.Replace(text, "<script\\b.*?</script>", " ",
                    RegexOptions.Singleline | RegexOptions.IgnoreCase),
                "<style\\b.*?</style>", " ",
                RegexOptions.Singleline | RegexOptions.IgnoreCase),
            "data:[a-z/+.-]+;base64,[A-Za-z0-9+/=]+", " ", RegexOptions.IgnoreCase);

    /// <summary>
    /// The same guard over scripts\ , which SHIPS next to the exe exactly as docs\ does and was
    /// outside every check until 2026-09-10. Found by asking the question rather than by a test:
    /// a customer library-qualified control name had reached a comment in scriptsixml_lint.py,
    /// where nothing would ever have looked at it. The docs walk above would not have helped -
    /// it is anchored on docs/aixml-reference.md and never leaves that folder.
    ///
    /// Binary helpers are skipped: a .vi is not text, and tokenising one produces noise that
    /// cannot be reasoned about.
    /// </summary>
    [Fact]
    public void NoCustomerOrProductIdentifiersAnywhereInTheScriptsFolder()
    {
        var anchor = Res.FindRepoFile("scripts/aixml_lint.py");
        Assert.NotNull(anchor);
        var folder = Path.GetDirectoryName(anchor!)!;

        string[] textual = [".py", ".xml", ".ps1", ".md", ".tsv", ".txt", ".json"];
        var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => textual.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .ToArray();
        Assert.True(files.Length >= 30, $"only {files.Length} text files found in {folder}");

        foreach (var (path, text) in ManyFiles.Read(files))
        {
            var name = Path.GetFileName(path);
            foreach (var token in Regex.Split(text, "[^A-Za-z0-9]+"))
            {
                if (token.Length < 3) continue;

                var hash = Convert.ToHexString(SHA256.HashData(
                    Encoding.UTF8.GetBytes(token.ToLowerInvariant()))).ToLowerInvariant();

                if (!ForbiddenTokenHashes.Contains(hash)) continue;
                Assert.True(BenignOccurrences.Contains((name, token.ToLowerInvariant())),
                    $"scripts/{name} contains the forbidden identifier \"{token}\" - anonymise "
                    + "it, or add it to BenignOccurrences if the sentence around it is generic "
                    + "technical English rather than the customer's name.");
            }
        }
    }

    [Fact]
    public void TheHashSetIsIntact()
    {
        // A truncated or corrupted list would pass every document silently.
        Assert.Equal(10, ForbiddenTokenHashes.Count);
        Assert.All(ForbiddenTokenHashes, h =>
            Assert.Matches("^[0-9a-f]{64}$", h));
    }

    [Fact]
    public void TheGuardMechanismActuallyCatchesALeak()
    {
        // Proves tokenising + hashing + matching works, using a made-up canary so that no
        // real identifier has to appear here. A guard that cannot fail is not a guard.
        const string canary = "zzzcanaryidentifier";
        var canaryHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(canary))).ToLowerInvariant();

        var document = $"Some prose mentioning MyLib_{canary}.lvlib in passing.";
        var caught = Regex.Split(document, "[^A-Za-z0-9]+")
            .Where(t => t.Length >= 3)
            .Select(t => Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(t.ToLowerInvariant()))).ToLowerInvariant())
            .Any(h => h == canaryHash);

        Assert.True(caught, "the underscore-splitting tokeniser missed an embedded identifier");
    }

    /// <summary>
    /// This used to assert "No section matched". That answer plus a heading list reads as "the
    /// content is not here", which was measured sending a caller off to re-derive a documented
    /// fact - so the AIXML tool started falling through to a term lookup instead, and every
    /// document tool now does the same. A term genuinely absent still says so, and still gets
    /// the heading list.
    /// </summary>
    [Fact]
    public void UnknownSectionExplainsItself()
    {
        var result = KnowledgeTools.DqmhReference("nope");

        Assert.Contains("Nothing in the DQMH reference mentions \"nope\"", result);
        Assert.Contains("Sections (pass one as `section`)", result);
    }

    /// <summary>A term that IS in the document is now shown rather than denied.</summary>
    [Fact]
    public void ASectionThatIsNotAHeadingFallsBackToATermLookup()
    {
        var result = KnowledgeTools.DqmhReference("Broadcast");

        Assert.DoesNotContain("Nothing in the DQMH reference mentions", result);
        Assert.Contains("Broadcast", result);
    }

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
