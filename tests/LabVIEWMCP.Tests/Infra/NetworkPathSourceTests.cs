using System.Text.RegularExpressions;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// NetworkPaths holds only while every file access goes through it. These fail on the line that
/// would walk around it - System.IO named in full, or a loader that takes a path by itself.
/// </summary>
public class NetworkPathSourceTests
{
    // the guard itself, and the settings file it asks which servers are allowed
    private static readonly string[] Below = ["GuardedFile.cs", "ServerSettings.cs", "GlobalUsings.cs"];

    [Theory]
    [InlineData(@"System\.IO\.(File|Directory)\.", "File and Directory, without System.IO")]
    [InlineData(@"\b(XDocument|XElement)\.Load(Async)?\((?!stream\b|reader\b)", "XmlFile.Load or XmlFile.Root")]
    [InlineData(@"\bXmlReader\.Create\(""|\bXmlDocument\b", "XmlFile.Load")]
    [InlineData(@"\bnew FileInfo\(", "File.Info")]
    [InlineData(@"\bnew DirectoryInfo\((?!AppContext\.BaseDirectory\))", "Directory.Info")]
    [InlineData(@"\bnew FileStream\((?!\s*NetworkPaths\.Guard\(|\s*$|Path\.Combine\(Calls,)", "NetworkPaths.Guard around the path")]
    public void NoFileAccessGoesAroundTheGuard(string pattern, string instead)
    {
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(RepoTree.Path("src", "LabVIEWMCP"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(@"\obj\") || file.Contains(@"\bin\") || Below.Contains(Path.GetFileName(file))) continue;
            var number = 0;
            foreach (var line in File.ReadLines(file))
            {
                number++;
                if (line.TrimStart().StartsWith("//")) continue;
                if (Regex.IsMatch(line, pattern)) found.Add($"{file}:{number}: {line.Trim()}");
            }
        }
        Assert.True(found.Count == 0, $"Use {instead} (Infra/NetworkPaths.cs):\n" + string.Join("\n", found));
    }
}
