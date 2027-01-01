using System.Buffers.Binary;
using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Support;

/// <summary>
/// The tag an EXE of LabVIEW 2025 needs in a class's private data control (issue #333): the time the type was last
/// applied. LabVIEW's own controls hold the class TypeDef's Flag1 there; ours hold 0, because with the Flag1 and without
/// LabVIEW's other tags the EXE still ended (v4.3.0, the reporter's measurement). Every file route that writes the control writes it.
/// </summary>
internal static class ClassStamp
{
    /// <summary>As our file routes write it: the tag is there, 0, and so never the type's Flag1.</summary>
    public static void AssertNotApplied(string lvclass)
    {
        Assert.Equal(0u, Applied(Control(lvclass)));
        Assert.NotEqual(0u, Flag1(Control(lvclass)));
    }

    /// <summary>As LabVIEW writes it.</summary>
    public static void AssertInStep(string lvclass) => Assert.Equal(Flag1(Control(lvclass)), Applied(Control(lvclass)));

    private static byte[] Control(string lvclass) =>
        LvClass.Unwrap(ClassGeneology.PrivateData.Match(File.ReadAllText(lvclass)).Groups[2].Value);

    private static uint Flag1(byte[] control)
    {
        var typedef = Assert.Single(ClassGeneology.ConsolidatedTypes(control), IsClassTypeDef);
        return BinaryPrimitives.ReadUInt32BigEndian(typedef.AsSpan(4));
    }

    /// <summary>A TypeDef whose names end in the class and its private data control, whatever the class was called when it was written.</summary>
    private static bool IsClassTypeDef(byte[] td)
    {
        if (td[3] != 0xF1) return false;
        var names = new List<string>();
        var at = 12;
        for (var i = BinaryPrimitives.ReadUInt32BigEndian(td.AsSpan(8)); i > 0; i--, at += 1 + td[at])
            names.Add(System.Text.Encoding.Latin1.GetString(td, at + 1, td[at]));
        return names.Count > 1 && names[^2].EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase)
            && names[^1].EndsWith(".ctl", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The tag's value, null without the tag: its name, a length, then a flattened variant of 25 bytes with a U32 at 17.</summary>
    public static uint? Applied(byte[] control)
    {
        var name = "LVClassPrivateDataLastAppliedTimestamp"u8;
        var at = control.AsSpan().IndexOf(name);
        if (at < 0) return null;
        var length = BinaryPrimitives.ReadUInt32BigEndian(control.AsSpan(at + name.Length));
        Assert.Equal(25u, length);
        return BinaryPrimitives.ReadUInt32BigEndian(control.AsSpan(at + name.Length + 4 + 17));
    }
}
