using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The caches on a station with several LabVIEW versions, the follow-up to issue #178 (2026-12-07):
/// helper VIs live in one folder PER INSTALLATION and a DQMH wrapper is stamped with the Delacor
/// VIs it calls; reader exports and panel lists carry the LabVIEW in use in their key; the palette
/// and example indexes carry a stamp of the folders they read, under ONE file per installation.
/// </summary>
public sealed class PerInstallationCacheTests
{
    // ---------------------------------------------------------------- the installation's name

    [Fact]
    public void Two_installations_have_two_cache_keys_and_one_installation_one()
    {
        var lv2015 = LabViewContext.Build(@"C:\NoSuch\LabVIEW 2015\LabVIEW.exe", null, null, "test");
        var lv2026 = LabViewContext.Build(@"C:\NoSuch\LabVIEW 2026\LabVIEW.exe", null, null, "test");
        var again = LabViewContext.Build(@"C:\NoSuch\LabVIEW 2015\LabVIEW.exe", null, null, "test");

        Assert.NotEqual(lv2015.CacheKey, lv2026.CacheKey);
        Assert.Equal(lv2015.CacheKey, again.CacheKey);
        Assert.StartsWith("15.", lv2015.CacheKey);
        Assert.StartsWith("26.", lv2026.CacheKey);
        Assert.DoesNotContain(Path.GetInvalidFileNameChars(), lv2026.CacheKey);
        Assert.Equal("none", LabViewContext.Build(null, null, null, "none").CacheKey);
    }

    // ---------------------------------------------------------------- helpers

    [Fact]
    public void Helpers_are_composed_into_the_folder_of_the_LabVIEW_in_use()
    {
        var folder = ComposedHelpers.Folder;
        Assert.Equal(ComposedHelpers.Root, Path.GetDirectoryName(folder));
        Assert.StartsWith(LabViewContext.Current().CacheKey + "-", Path.GetFileName(folder));
    }

    [Fact]
    public void A_DQMH_update_restamps_the_wrapper_and_no_dependency_keeps_the_old_stamp()
    {
        using var tree = new TempTree("helper-deps");
        var delacor = tree.Write(@"project\Delacor\DQMH\Script New Module.vi", "7.1");
        var before = ComposedHelpers.DependencyStamp([delacor]);

        Assert.Equal("", ComposedHelpers.DependencyStamp(null));
        Assert.Equal("", ComposedHelpers.DependencyStamp([]));
        Assert.Equal(before, ComposedHelpers.DependencyStamp([delacor]));

        File.WriteAllText(delacor, "7.2 - a new pane");
        File.SetLastWriteTimeUtc(delacor, DateTime.UtcNow.AddMinutes(1));
        Assert.NotEqual(before, ComposedHelpers.DependencyStamp([delacor]));

        File.Delete(delacor);
        Assert.NotEqual(before, ComposedHelpers.DependencyStamp([delacor]));
    }

    // ---------------------------------------------------------------- reader exports

    [Fact]
    public void A_reader_export_is_keyed_by_the_LabVIEW_in_use()
    {
        if (AixmlExportStore.ReaderStamp() is not { } stamp) return;   // no composer here
        using var tree = new TempTree("reader-key");
        var vi = tree.Write("A.vi", "x");

        var key = AixmlExportStore.KeyFor(vi, AixmlBackend.PyLabview)!;

        Assert.StartsWith($"pylabview@{stamp}|lv@{LabViewContext.Current().CacheKey}|", key);
        Assert.EndsWith(AixmlExportStore.KeyFor(vi, AixmlBackend.Grpc)!, key);
    }

    // ---------------------------------------------------------------- indexes

    [Fact]
    public void A_toolkit_install_moves_the_tree_stamp()
    {
        using var tree = new TempTree("tree-stamp");
        Directory.CreateDirectory(tree.PathOf(@"menus\Categories"));
        var before = AddonTree.TreeStamp([tree.PathOf("menus")]);
        Assert.Equal(before, AddonTree.TreeStamp([tree.PathOf("menus")]));

        Directory.CreateDirectory(tree.PathOf(@"menus\Categories\DQMH"));
        Directory.SetLastWriteTimeUtc(tree.PathOf(@"menus\Categories"), DateTime.UtcNow.AddMinutes(1));

        Assert.NotEqual(before, AddonTree.TreeStamp([tree.PathOf("menus")]));
        Assert.NotEqual(before, AddonTree.TreeStamp([tree.PathOf("menus"), tree.PathOf("no-such")]));
    }

    [Fact]
    public void One_installation_keeps_one_index_file_and_a_new_tree_stamp_is_a_miss()
    {
        var installation = $@"C:\LV-{Guid.NewGuid():N}|sel1|loc";
        var old = installation + AddonTree.TreeStampMarker + "AAAA";
        var updated = installation + AddonTree.TreeStampMarker + "BBBB";
        Assert.Equal(installation, AddonTree.FileKey(old));

        var palette = new PaletteIndex.Result(@"C:\LV", @"C:\LV\menus", 1, [], [], []);
        Assert.True(PaletteIndexStore.Save(old, palette));
        Assert.Equal(PaletteIndexStore.PathFor(old), PaletteIndexStore.PathFor(updated));
        Assert.NotNull(PaletteIndexStore.TryLoad(old));
        Assert.Null(PaletteIndexStore.TryLoad(updated));
        Assert.Null(PaletteIndexStore.BuiltUtc(updated));

        Assert.True(PaletteIndexStore.Save(updated, palette));
        Assert.NotNull(PaletteIndexStore.TryLoad(updated));
        Assert.Null(PaletteIndexStore.TryLoad(old));
        File.Delete(PaletteIndexStore.PathFor(updated));
    }
}
