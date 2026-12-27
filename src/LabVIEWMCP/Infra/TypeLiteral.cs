using System.Text.RegularExpressions;

namespace LabVIEWMcp.Infra;

/// <summary>
/// Whether an AIXML type literal can be READ, asked without composing anything: the shape of
/// `aixml2vi.py`'s type grammar (split_field, type_tree), not its fine print. What passes here can still be
/// refused by the composer (a refnum class it does not know); what is refused here is refused there.
///
/// WHY: ATM run 47 (2026-12-26) had `string[]` in its contract. lvai_check_build_contract said `ok`, and two
/// typedefs and every stub using it failed afterwards as `unreadable type 'string[].Left Menu'`.
/// </summary>
internal static partial class TypeLiteral
{
    /// <summary>What is wrong and, when it can be said, the literal to write instead.</summary>
    internal sealed record Problem(string Message, string? Fix);

    /// <summary>The composer's SCALARS, held against the script by TypeLiteralTests.</summary>
    internal static readonly IReadOnlySet<string> Scalars = new HashSet<string>(StringComparer.Ordinal)
    {
        "double", "single", "extended", "complexsingle", "complexdouble", "complexextended",
        "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64",
        "bool", "string", "path", "variant", "timestamp",
        "doublewaveform", "singlewaveform", "extendedwaveform",
        "complexsinglewaveform", "complexdoublewaveform", "complexextendedwaveform",
        "int8waveform", "int16waveform", "int32waveform", "int64waveform",
        "uint8waveform", "uint16waveform", "uint32waveform", "uint64waveform",
    };

    /// <summary>Words that are types only in the composer's other branches.</summary>
    private static readonly IReadOnlySet<string> Others = new HashSet<string>(StringComparer.Ordinal)
    {
        "cluster", "array", "map", "set", "ref", "function", "fixed", "tag", "picture", "dynamicdata",
    };

    private static readonly IReadOnlyDictionary<string, string> Meant =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["dbl"] = "double", ["float"] = "double", ["float64"] = "double", ["sgl"] = "single", ["float32"] = "single",
            ["boolean"] = "bool", ["str"] = "string", ["int"] = "int32", ["i8"] = "int8", ["i16"] = "int16",
            ["i32"] = "int32", ["i64"] = "int64", ["u8"] = "uint8", ["u16"] = "uint16", ["u32"] = "uint32",
            ["u64"] = "uint64", ["enum"] = "uint16{First,Second}", ["error"] = "cluster{bool.status,int32.code,string.source}",
        };

    /// <summary>
    /// The first thing in <paramref name="type"/> the composer could not read, or null. `@Name` counts as
    /// readable: the contract resolves it. <paramref name="knownWords"/> false asks about the shape only.
    /// </summary>
    internal static Problem? Check(string type, bool knownWords = true)
    {
        try { ReadType(type.Trim(), knownWords); return null; }
        catch (Unreadable e) { return e.Problem; }
    }

    private sealed class Unreadable(string message, string? fix) : Exception(message)
    {
        internal Problem Problem { get; } = new(message, fix);
    }

    /// <summary>A whole type, no label behind it.</summary>
    private static void ReadType(string text, bool known)
    {
        var end = ReadHead(text, known);
        if (end < text.Length) throw Trailing(text, end);
    }

    /// <summary>`type.label` or `type`, as a cluster's elements and an array's element are written.</summary>
    private static void ReadField(string text, bool known)
    {
        text = text.Trim();
        var end = ReadHead(text, known);
        if (end < text.Length && text[end] != '.') throw Trailing(text, end);
    }

    private static Unreadable Trailing(string text, int end) =>
        text[end] == '['
            ? new($"'{text}' is no AIXML type: an array is written array{{{text[..end]}}}, not {text[..end]}[]",
                  $"array{{{text[..end]}}}")
            : new($"'{text}' cannot be read as a type from '{text[end..]}' on", null);

    /// <summary>The position after the type at the start of <paramref name="text"/>.</summary>
    private static int ReadHead(string text, bool known)
    {
        if (text.StartsWith('@'))
        {
            var stop = text.IndexOfAny(['.', ',', '{', '}', '[', ']']);
            return stop < 0 ? text.Length : stop;
        }
        var word = Word().Match(text);
        if (!word.Success)
            throw new Unreadable(text.Length == 0 ? "an element without a type" : $"'{text}' does not start with a type", null);
        var name = word.Value;
        var at = name.Length;
        if (known && !Scalars.Contains(name) && !Others.Contains(name))
        {
            var meant = Meant.GetValueOrDefault(name);
            throw new Unreadable($"'{name}' is no AIXML type" + (meant is null ? "" : $"; it is written {meant}"), meant);
        }
        if (name == "array" && Dimensions().Match(text[at..]) is { Success: true } n) at += n.Length;

        var groups = new List<string>();
        while (groups.Count < (name == "ref" ? 2 : 1) && at < text.Length && text[at] == '{')
        {
            var close = Closing(text, at);
            if (close < 0) throw new Unreadable($"'{text}' has a '{{' that is never closed", null);
            groups.Add(text[(at + 1)..close]);
            at = close + 1;
        }
        switch (name)
        {
            case "cluster" or "array" or "map" or "set" or "ref" when groups.Count == 0:
                throw new Unreadable($"'{text}' says nothing about what the {name} holds",
                                     name == "ref" ? "ref{...}" : $"{name}{{...}}");
            case "cluster":
                foreach (var item in SplitTop(groups[0])) ReadField(item, known);
                break;
            case "array" or "map" or "set":
                var items = SplitTop(groups[0]);
                var wanted = name == "map" ? 2 : 1;
                if (items.Count != wanted)
                    throw new Unreadable($"'{name}{{{groups[0]}}}' holds {items.Count} types, not {wanted}",
                                         name == "array" ? $"array{{cluster{{{groups[0]}}}}}" : null);
                foreach (var item in items) ReadField(item, known);
                break;
            case "ref" when groups.Count == 2 && groups[0] is "Queue" or "Notifier" or "UserEvent" or "DataLog" or "DataValue":
                if (groups.Count == 2) ReadField(groups[1], known);
                break;
        }
        return at;
    }

    private static int Closing(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return i;
        }
        return -1;
    }

    /// <summary>Split at the commas outside braces and brackets, as split_top does.</summary>
    private static List<string> SplitTop(string text)
    {
        var parts = new List<string>();
        int depth = 0, from = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '{' or '[') depth++;
            else if (text[i] is '}' or ']') depth--;
            else if (text[i] == ',' && depth == 0) { parts.Add(text[from..i]); from = i + 1; }
        }
        parts.Add(text[from..]);
        return parts;
    }

    [GeneratedRegex(@"^[A-Za-z0-9_]+")] private static partial Regex Word();
    [GeneratedRegex(@"^\.\d+(?=\{)")] private static partial Regex Dimensions();
}
