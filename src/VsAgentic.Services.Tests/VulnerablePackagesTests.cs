using System.Linq;
using VsAgentic.Services.IdeContext;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The vulnerable packages the Solution Explorer bar reads from the assets
/// file, its text, and what "Fix with VsAgentic" puts in the chat.
/// </summary>
public class VulnerablePackagesTests
{
    private const string Project = @"C:\src\App\App.csproj";

    // Shaped like a real project.assets.json after `dotnet restore` with
    // System.Text.Json 8.0.4 and Microsoft.Data.SqlClient 5.1.1.
    private const string Assets = """
        {
          "version": 3,
          "libraries": {
            "Azure.Identity/1.7.0": { "type": "package" },
            "System.Text.Json/8.0.4": { "type": "package" },
            "Lib/1.0.0": { "type": "project" }
          },
          "logs": [
            {
              "code": "NU1903", "level": "Warning", "warningLevel": 1,
              "message": "Package 'Azure.Identity' 1.7.0 has a known high severity vulnerability, https://github.com/advisories/GHSA-5mfx-4wcx-rv27",
              "libraryId": "Azure.Identity", "targetGraphs": [ "net8.0" ]
            },
            {
              "code": "NU1902", "level": "Warning", "warningLevel": 1,
              "message": "Package 'Azure.Identity' 1.7.0 has a known moderate severity vulnerability, https://github.com/advisories/GHSA-m5vv-6r4h-3vj9",
              "libraryId": "Azure.Identity", "targetGraphs": [ "net8.0" ]
            },
            {
              "code": "NU1904", "level": "Error", "warningLevel": 1,
              "message": "Package 'System.Text.Json' 8.0.4 has a known critical severity vulnerability, https://github.com/advisories/GHSA-aaaa-bbbb-cccc",
              "libraryId": "System.Text.Json", "targetGraphs": [ "net8.0" ]
            },
            {
              "code": "NU1608", "level": "Warning", "warningLevel": 1,
              "message": "Detected package version outside of dependency constraint",
              "libraryId": "Other"
            }
          ]
        }
        """;

    [Fact]
    public void ReadsOnlyNuGetAuditEntries()
    {
        var found = VulnerablePackages.ReadAssets(Assets, Project);

        Assert.Equal(3, found.Count);
        Assert.DoesNotContain(found, v => v.PackageId == "Other");
    }

    [Fact]
    public void ReadsSeverityVersionAndLink()
    {
        var first = VulnerablePackages.ReadAssets(Assets, Project)[0];

        Assert.Equal("Azure.Identity", first.PackageId);
        Assert.Equal("1.7.0", first.Version);
        Assert.Equal(VulnerabilitySeverity.High, first.Severity);
        Assert.Equal("NU1903", first.Code);
        Assert.Equal("https://github.com/advisories/GHSA-5mfx-4wcx-rv27", first.AdvisoryUrl);
        Assert.Equal(Project, first.ProjectPath);
        Assert.False(first.IsError);
    }

    [Fact]
    public void ErrorLevelIsKept()
    {
        var json = VulnerablePackages.ReadAssets(Assets, Project).Single(v => v.PackageId == "System.Text.Json");

        Assert.True(json.IsError);
        Assert.Equal(ProblemSeverity.Error, json.ToProblem().Severity);
    }

    [Fact]
    public void NoLogsMeansNothing()
    {
        Assert.Empty(VulnerablePackages.ReadAssets("""{ "version": 3, "libraries": {} }""", Project));
        Assert.Empty(VulnerablePackages.ReadAssets("""{ "logs": [] }""", Project));
    }

    [Fact]
    public void VersionIsLeftOutWhenTheProjectHasTwo()
    {
        const string json = """
            {
              "libraries": { "A/1.0.0": { "type": "package" }, "A/2.0.0": { "type": "package" } },
              "logs": [ { "code": "NU1901", "level": "Warning", "message": "Package 'A' has a known low severity vulnerability", "libraryId": "A" } ]
            }
            """;

        var only = Assert.Single(VulnerablePackages.ReadAssets(json, Project));
        Assert.Null(only.Version);
        Assert.Null(only.AdvisoryUrl);
    }

    [Fact]
    public void SummaryCountsPackagesNotAdvisories()
    {
        var found = VulnerablePackages.ReadAssets(Assets, Project);

        Assert.Equal("2 packages have known vulnerabilities (1 critical).", VulnerablePackages.Summary(found));
    }

    [Fact]
    public void SummaryForOnePackage()
    {
        var found = VulnerablePackages.ReadAssets(Assets, Project).Where(v => v.PackageId == "Azure.Identity").ToList();

        Assert.Equal("1 package has a known high severity vulnerability.", VulnerablePackages.Summary(found));
    }

    [Fact]
    public void SummaryCountsAPackageInTwoProjectsOnce()
    {
        var found = VulnerablePackages.ReadAssets(Assets, Project)
            .Concat(VulnerablePackages.ReadAssets(Assets, @"C:\src\Other\Other.csproj"))
            .ToList();

        Assert.StartsWith("2 packages", VulnerablePackages.Summary(found));
    }

    [Fact]
    public void SignatureIgnoresOrderAndProjects()
    {
        var a = VulnerablePackages.ReadAssets(Assets, Project);
        var b = VulnerablePackages.ReadAssets(Assets, @"C:\src\Other\Other.csproj").Reverse().ToList();

        Assert.Equal(VulnerablePackages.Signature(a), VulnerablePackages.Signature(b));
    }

    [Fact]
    public void SignatureChangesWhenAPackageIsFixed()
    {
        var all = VulnerablePackages.ReadAssets(Assets, Project);
        var fewer = all.Where(v => v.PackageId != "System.Text.Json").ToList();

        Assert.NotEqual(VulnerablePackages.Signature(all), VulnerablePackages.Signature(fewer));
    }

    [Fact]
    public void FixRequestNamesTheProjectFile()
    {
        var problems = VulnerablePackages.ReadAssets(Assets, Project).Select(v => v.ToProblem()).ToList();

        var prompt = FixRequest.BuildPrompt(problems)!;

        Assert.StartsWith("Update these vulnerable packages:\n", prompt);
        Assert.Contains($"- NU1903 in {Project}: Package 'Azure.Identity' 1.7.0", prompt);
        Assert.Empty(FixRequest.Locations(problems));
    }

    [Fact]
    public void DetailsListsEachAdvisoryWithItsLink()
    {
        var details = VulnerablePackages.Details(VulnerablePackages.ReadAssets(Assets, Project));

        Assert.Contains(Project, details);
        Assert.Contains("System.Text.Json 8.0.4: critical (NU1904) https://github.com/advisories/GHSA-aaaa-bbbb-cccc", details);
        Assert.Contains("Azure.Identity 1.7.0: moderate (NU1902) https://github.com/advisories/GHSA-m5vv-6r4h-3vj9", details);
        Assert.True(details.IndexOf("System.Text.Json", System.StringComparison.Ordinal)
                    < details.IndexOf("Azure.Identity", System.StringComparison.Ordinal));
    }
}
