// LabViewNameOrder.cs - the order LabVIEW keeps a library's or class's items in.
//
// Measured 2026-12-14 on the .lvlib and .lvclass files LabVIEW 2026 ships in vi.lib (1,382
// containers with no NI.SortType 3): folders before files on all of them, and where a plain
// case-insensitive order and this one disagree (6 containers: `Assert 8-bit.vim` before
// `Assert 16-bit.vim`, `Get I8.vi` before `Get I16.vi`), LabVIEW's file follows this one on all
// six. Character by character, LOWERCASED - so `_` sorts before every letter, where an
// upper-casing compare puts it after them - and a run of digits compared as one number.
// docs/library-creation.md §8c.
namespace LabVIEWMcp.Infra;

internal sealed class LabViewNameOrder : IComparer<string>
{
    internal static readonly LabViewNameOrder Instance = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                var ei = i; while (ei < x.Length && char.IsAsciiDigit(x[ei])) ei++;
                var ej = j; while (ej < y.Length && char.IsAsciiDigit(y[ej])) ej++;
                var byNumber = CompareDigits(x.AsSpan(i, ei - i), y.AsSpan(j, ej - j));
                if (byNumber != 0) return byNumber;
                i = ei;
                j = ej;
                continue;
            }
            var a = char.ToLowerInvariant(x[i]);
            var b = char.ToLowerInvariant(y[j]);
            if (a != b) return a < b ? -1 : 1;
            i++;
            j++;
        }
        var rest = (x.Length - i).CompareTo(y.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(x, y);
    }

    /// <summary>Two digit runs by value, of any length; equal values by run length (`1` before `01`).</summary>
    private static int CompareDigits(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        var ta = a.TrimStart('0');
        var tb = b.TrimStart('0');
        if (ta.Length != tb.Length) return ta.Length < tb.Length ? -1 : 1;
        var byValue = ta.SequenceCompareTo(tb);
        if (byValue != 0) return byValue < 0 ? -1 : 1;
        return a.Length.CompareTo(b.Length);
    }
}
