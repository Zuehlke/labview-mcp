// LabViewNameOrderTests.cs - the order LabVIEW keeps a library's or class's items in.
// The pairs are LabVIEW's own: read from the .lvlib/.lvclass files LabVIEW 2026 ships in vi.lib
// (2026-12-14, docs/library-creation.md §8c), where a case-insensitive ordinal order puts them
// the other way round.
using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

public sealed class LabViewNameOrderTests
{
    [Theory]
    [InlineData("Assert 8-bit.vim", "Assert 16-bit.vim")]          // NI_Bit Manipulation.lvlib
    [InlineData("Get I8.vi", "Get I16.vi")]                        // JSONtext.lvlib
    [InlineData("Async Write Ref I32.vi", "Async Write Ref I64.vi")]
    [InlineData("Integer Log2.vim", "Integer Log10.vim")]
    [InlineData("XNodeError.ctl", "XNodeError3.ctl")]
    [InlineData("SHA-224.vi", "SHA3-224.vi")]
    [InlineData("_Helper.vi", "Alpha.vi")]                         // lowercased: '_' below every letter
    [InlineData("alpha.vi", "Beta.vi")]
    [InlineData("Run 1.vi", "Run 01.vi")]
    public void LabVIEW_puts_the_first_before_the_second(string first, string second)
    {
        Assert.True(LabViewNameOrder.Instance.Compare(first, second) < 0);
        Assert.True(LabViewNameOrder.Instance.Compare(second, first) > 0);
    }

    [Fact]
    public void A_case_insensitive_ordinal_order_gets_those_pairs_wrong()
    {
        // what OwnerXmlEdit used until 2026-12-14
        Assert.True(StringComparer.OrdinalIgnoreCase.Compare("Get I8.vi", "Get I16.vi") > 0);
        Assert.True(StringComparer.OrdinalIgnoreCase.Compare("_Helper.vi", "Alpha.vi") > 0);
    }

    [Fact]
    public void AddItems_puts_files_after_folders_and_in_LabVIEWs_order()
    {
        const string lib = "<?xml version='1.0' encoding='UTF-8'?>\r\n<Library LVVersion=\"26008000\">\r\n" +
                           "\t<Item Name=\"Friends List\" Type=\"Friends List\">\r\n" +
                           "\t\t<Item Name=\"Other.lvlib\" Type=\"Friended Library\" URL=\"../Other.lvlib\"/>\r\n\t</Item>\r\n" +
                           "\t<Item Name=\"Zeta\" Type=\"Folder\"/>\r\n" +
                           "\t<Item Name=\"Get I16.vi\" Type=\"VI\" URL=\"../Get I16.vi\"/>\r\n</Library>";
        var text = OwnerXmlEdit.AddItems(lib, [("Get I8.vi", "../Get I8.vi"), ("Alpha.vi", "../Alpha.vi")], null);
        var names = Names(text);
        Assert.Equal(["Friends List", "Other.lvlib", "Zeta", "Alpha.vi", "Get I8.vi", "Get I16.vi"], names);

        var moved = OwnerXmlEdit.MoveToFolder(text, "Beta", ["Alpha.vi"]);
        Assert.Equal(["Friends List", "Other.lvlib", "Beta", "Alpha.vi", "Zeta", "Get I8.vi", "Get I16.vi"], Names(moved));
    }

    [Fact]
    public void Under_SortType_3_a_new_item_goes_last()
    {
        const string lib = "<?xml version='1.0' encoding='UTF-8'?>\r\n<Library LVVersion=\"26008000\">\r\n" +
                           "\t<Property Name=\"NI.SortType\" Type=\"Int\">3</Property>\r\n" +
                           "\t<Item Name=\"Zeta.vi\" Type=\"VI\" URL=\"../Zeta.vi\"/>\r\n" +
                           "\t<Item Name=\"Beta.vi\" Type=\"VI\" URL=\"../Beta.vi\"/>\r\n</Library>";
        var text = OwnerXmlEdit.AddItems(lib, [("Alpha.vi", "../Alpha.vi")], null);
        Assert.Equal(["Zeta.vi", "Beta.vi", "Alpha.vi"], Names(text));
    }

    private static string[] Names(string xml) =>
        [.. System.Text.RegularExpressions.Regex.Matches(xml, "<Item Name=\"([^\"]*)\"").Select(m => m.Groups[1].Value)];
}
