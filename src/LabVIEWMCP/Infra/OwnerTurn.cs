using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LabVIEWMcp.Infra;

/// <summary>
/// ONE WRITER AT A TIME for a .lvclass, .lvlib or .lvproj: every edit of one is read, change, write,
/// and two that overlap each keep only their own change.
///
/// MEASURED 2026-12-24, calls sent at once to one server: four lvai_set_class_interfaces on one class
/// all answered `ok: true` and the class listed the LAST interface alone; eight lvai_create_class into
/// one project left one class unlisted, with "The process cannot access the file". The file routes made
/// it likely - through LabVIEW the same calls had queued for the one instance.
///
/// Two sizes of turn:
/// - a call that edits the owner named in its arguments (<see cref="Editing"/>) has it for the whole
///   call, because its plan, its verification and its way back all rest on what it read first. Taken
///   in <see cref="DiagnosingTool"/> BEFORE the call's place in <see cref="ParallelCalls"/>: a call
///   waiting here is not running, so a project change made by the holder does not wait for it;
/// - a .lvproj edit, and the listing of a composed method in its class, has it for that edit
///   (<see cref="Hold"/>). A call that has the file already passes.
///
/// A turn is an open file handle in <see cref="SharedState.Folder"/>, so it holds between the processes
/// of the command line and between two servers too, and Windows lets go of it when a process dies.
/// </summary>
internal static class OwnerTurn
{
    /// <summary>The longest wait of a whole call. LateCalls answers the client long before.</summary>
    internal static TimeSpan MaxWait { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The longest wait for one edit, which is over in milliseconds unless a call has the file.</summary>
    internal static TimeSpan EditWait { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The tools that edit an owner they are given, and the argument naming it.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Editing = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["lvai_create_override"] = "classPath",
        ["lvai_set_class_interfaces"] = "classPath",
        ["lvai_af_add_hook"] = "classPath",
        ["lvai_af_remove_hook"] = "classPath",
        ["lvai_lunit_add_test_method"] = "classPath",
        ["lvai_create_accessors"] = "lvclassPath",
        ["lvai_add_class_field"] = "lvclassPath",
        ["lvai_remove_class_field"] = "lvclassPath",
        ["lvai_rename_class_field"] = "lvclassPath",
        ["lvai_bind_class_fields"] = "lvclassPath",
        ["lvai_add_class_method"] = "lvclassPath",
        ["lvai_add_to_class"] = "lvclassPath",
        ["lvai_create_library"] = "libraryPath",
        ["lvai_add_to_library"] = "libraryPath",
        ["lvai_remove_from_library"] = "libraryPath",
        ["lvai_move_to_folder"] = "ownerPath",
        ["lvai_set_member_scope"] = "ownerPath",
        ["lvai_set_class_description"] = "ownerPath",
        ["lvai_set_owner_icon"] = "ownerPath",
    };

    /// <summary>
    /// The tools that CREATE a class, and the argument with its name; the folder is `directory`. The same
    /// class created twice at once answered `ok` twice, 4 of 4 times, one file over the other (2026-12-25):
    /// both had looked for the file before either wrote it. The second now waits and finds it.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> Creating = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["lvai_create_class"] = "className",
        ["lvai_create_interface"] = "interfaceName",
    };

    /// <summary>The files this async flow has.</summary>
    private static readonly AsyncLocal<ImmutableHashSet<string>?> Held = new();

    /// <summary>The owner a call edits, or null.</summary>
    internal static string? OwnerOf(string tool, IDictionary<string, JsonElement>? arguments)
    {
        if (arguments is null) return null;
        string? Text(string argument) => arguments.TryGetValue(argument, out var value)
            && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
        try
        {
            if (Creating.TryGetValue(tool, out var named))
                return Text("directory") is { } folder && Text(named) is { } created
                    ? Key(Path.Combine(folder, created + ".lvclass")) : null;
            return Editing.TryGetValue(tool, out var name) && Text(name) is { } path ? Key(path) : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    /// <summary>
    /// The turn for <paramref name="owner"/> for a whole call; null after <see cref="MaxWait"/>. The
    /// caller hands it to <see cref="Adopt"/>, in the flow that does the work.
    /// </summary>
    internal static async Task<IDisposable?> TakeAsync(string owner, CancellationToken ct)
    {
        var until = DateTime.UtcNow + MaxWait;
        while (true)
        {
            if (TryOpen(owner) is { } turn) return turn;
            if (DateTime.UtcNow >= until) return null;
            await Task.Delay(20, ct);
        }
    }

    internal static void Adopt(string owner) => Held.Value = (Held.Value ?? []).Add(Key(owner));

    /// <summary>
    /// The turn for one edit of <paramref name="file"/>, with no await inside it. Throws an IOException
    /// that names the reason when another call keeps the file longer than <see cref="EditWait"/>.
    /// </summary>
    internal static IDisposable Hold(string file)
    {
        var key = Key(file);
        var before = Held.Value;
        if (before?.Contains(key) == true) return new Turn(null, null);
        var until = DateTime.UtcNow + EditWait;
        IDisposable? turn;
        while ((turn = TryOpen(key)) is null)
        {
            if (DateTime.UtcNow >= until)
                throw new IOException($"another call has been changing '{file}' for {EditWait.TotalSeconds:0} s, so it was " +
                                      "not written. Call again once that one has ended.");
            Thread.Sleep(10);
        }
        Held.Value = (before ?? []).Add(key);
        return new Turn(turn, () => Held.Value = before);
    }

    internal static string BusyJson(string tool, string owner) => Json.Error("ownerBusy",
        $"{tool} did nothing: another call has been changing '{owner}' for {MaxWait.TotalMinutes:0} minutes. " +
        "Call again once that one has ended; lvai_labview_state shows whether a dialog holds LabVIEW.",
        new { tool, owner });

    private static string Key(string path) => Path.GetFullPath(path).ToLowerInvariant();

    private static IDisposable? TryOpen(string key)
    {
        // nowhere to keep a turn: the call runs as it did before there was one
        try { Directory.CreateDirectory(SharedState.Folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new Turn(null, null); }
        try
        {
            var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key(key))))[..24];
            return new FileStream(NetworkPaths.Guard(Path.Combine(SharedState.Folder, $"owner-{name}.turn")),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        // held by another call, or being deleted by the one that just let go
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private sealed class Turn(IDisposable? file, Action? restore) : IDisposable
    {
        public void Dispose() { restore?.Invoke(); file?.Dispose(); }
    }
}
