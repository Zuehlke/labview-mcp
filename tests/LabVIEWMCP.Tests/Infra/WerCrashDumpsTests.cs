using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The fixture is the REAL dump of the ATM build's crash (2026-12-11, 14:13:45, pid 150356),
/// unwrapped to its header, exception stream, misc info and module list - 339 of 341 modules,
/// the two under the user profile left out - so 82 KB instead of 60 MB. The values asserted are
/// the ones Windows' Application log recorded for that crash: 0xc0000409 in
/// Windows.FileExplorer.Common.dll at offset 0x00012b45.
/// </summary>
public sealed class WerCrashDumpsTests
{
    private static string FixtureDir() =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "wer-dump");

    [Fact]
    public void TheRealDumpNamesTheShellFailFast()
    {
        var crash = WerCrashDumps.Read(Path.Combine(FixtureDir(), "LabVIEW.exe.150356.dmp"));
        Assert.NotNull(crash);
        Assert.Equal(0xC0000409u, crash!.ExceptionCode);
        Assert.Equal("Windows.FileExplorer.Common.dll", crash.Module);
        Assert.Equal(0x12B45ul, crash.Offset);
        Assert.Equal(150356, crash.ProcessId);
        Assert.Equal(7ul, crash.Parameters[0]);                     // __fastfail(7)
        Assert.Equal(0x80070006u, (uint)crash.Parameters[1]);       // E_HANDLE
    }

    [Fact]
    public void LastCrashAnswersTheNewestDumpWithItsSignature()
    {
        var dir = Directory.CreateTempSubdirectory("wer-dump").FullName;
        try
        {
            var dump = Path.Combine(dir, "LabVIEW.exe.150356.dmp");
            File.Copy(Path.Combine(FixtureDir(), "LabVIEW.exe.150356.dmp"), dump);
            // File.Copy keeps the fixture's own date (2026-12-12): from three days after it on, the
            // "older" dump below was the newer one and the test failed by the calendar
            File.SetLastWriteTimeUtc(dump, DateTime.UtcNow);
            var older = Path.Combine(dir, "LabVIEW.exe.1.dmp");
            File.WriteAllBytes(older, [0, 1, 2, 3]);
            File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddDays(-3));
            File.WriteAllBytes(Path.Combine(dir, "Other.exe.7.dmp"), [0]);

            var answer = WerCrashDumps.LastCrash(dir)!;
            Assert.Equal(dump, answer["dumpPath"]!.GetValue<string>());
            Assert.Equal("0xC0000409", answer["exceptionCode"]!.GetValue<string>());
            Assert.Equal("Windows.FileExplorer.Common.dll", answer["faultingModule"]!.GetValue<string>());
            Assert.Equal("0x12B45", answer["faultOffset"]!.GetValue<string>());
            Assert.Equal("shellFailFastOnProjectOpen", answer["knownSignature"]!.GetValue<string>());
            Assert.Contains("nimxsoffline", answer["note"]!.GetValue<string>());
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void NoDumpOrNoMinidumpIsAnsweredWithoutThrowing()
    {
        var dir = Directory.CreateTempSubdirectory("wer-dump").FullName;
        try
        {
            Assert.Null(WerCrashDumps.LastCrash(dir));
            Assert.Null(WerCrashDumps.LastCrash(Path.Combine(dir, "missing")));
            File.WriteAllBytes(Path.Combine(dir, "LabVIEW.exe.9.dmp"), new byte[64]);
            var answer = WerCrashDumps.LastCrash(dir)!;
            Assert.Null(answer["exceptionCode"]);
            Assert.Contains("no exception record", answer["note"]!.GetValue<string>());
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
