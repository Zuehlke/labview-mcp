using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// <see cref="ClassTools.NextSliceStart"/> - where `lvai_create_accessors`' next slice starts. The
/// measured case (2026-12-06, docs/lvclass-creation.md §10i): Pump.lvclass with Gain, Mode, Rate,
/// Hersteller, Baujahr; accessors for Gain and Mode only, then a call with fromField 3 and fieldCount
/// 1 for the two new fields. The next slice used to start at the number of fields WITH accessors -
/// Gain, Mode, Hersteller = 3 - and NI's wizard built Hersteller again (`Read Hersteller 2.vi`; with
/// fieldCount 2 it was Baujahr). It starts after the fields the slice was given.
/// </summary>
public sealed class AccessorSliceStartTests
{
    [Fact]
    public void A_field_without_accessors_before_fromField_does_not_pull_the_next_slice_back()
    {
        // slice 1: Hersteller (index 3); on disk Gain, Mode -> Gain, Mode, Hersteller
        Assert.Equal(4, ClassTools.NextSliceStart(fromField: 3, fieldCount: 1, totalFields: 5, 2, 3));
        // slice 2: Baujahr (index 4) is the last field
        Assert.Null(ClassTools.NextSliceStart(fromField: 4, fieldCount: 1, totalFields: 5, 3, 4));
    }

    [Fact]
    public void A_slice_covering_the_rest_is_the_last()
    {
        Assert.Null(ClassTools.NextSliceStart(fromField: 3, fieldCount: 2, totalFields: 5, 2, 4));
    }

    [Fact]
    public void A_class_without_gaps_slices_as_before()
    {
        Assert.Equal(2, ClassTools.NextSliceStart(0, 2, 6, 0, 2));
        Assert.Equal(4, ClassTools.NextSliceStart(2, 2, 6, 2, 4));
        Assert.Null(ClassTools.NextSliceStart(4, 2, 6, 4, 6));
    }

    [Fact]
    public void A_slice_that_added_no_accessors_stops_the_loop()
    {
        Assert.Null(ClassTools.NextSliceStart(0, 1, 6, 2, 2));
    }
}
