using System.Globalization;
using System.Runtime.CompilerServices;

namespace LabVIEWMcp.Tests.Support;

/// <summary>
/// Runs the whole suite in the culture LABVIEWMCP_TEST_CULTURE names (e.g. de-DE), set once
/// before any test as the process default.
///
/// WHY (issue #236): the SERVER runs culture-invariant - InvariantGlobalization in its .csproj,
/// System.Globalization.Invariant in the published exe - so a user's region setting never reaches
/// a tool answer. The TEST host does not: it runs the server's code in the machine's culture, and
/// AutoSaveRecovery wrote "6,1 kB" under en-DE, which failed a pre-push run. Only that one test had
/// been run in a decimal-comma culture; this switch runs all of them so
/// (`$env:LABVIEWMCP_TEST_CULTURE = "de-DE"` before .githooks/run-tests.ps1). Unset, nothing
/// changes.
/// </summary>
internal static class TestCulture
{
    public const string Variable = "LABVIEWMCP_TEST_CULTURE";

    [ModuleInitializer]
    internal static void Apply()
    {
        var name = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrWhiteSpace(name)) return;
        var culture = CultureInfo.GetCultureInfo(name.Trim());
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }
}

/// <summary>The switch reaches the tests: a run with LABVIEWMCP_TEST_CULTURE set really runs in
/// that culture (unset, the machine's own).</summary>
public sealed class TestCultureTests
{
    [Xunit.Fact]
    public void The_named_culture_is_the_one_the_tests_run_in()
    {
        var name = Environment.GetEnvironmentVariable(TestCulture.Variable);
        if (string.IsNullOrWhiteSpace(name)) return;
        Xunit.Assert.Equal(name.Trim(), CultureInfo.CurrentCulture.Name);
    }
}
