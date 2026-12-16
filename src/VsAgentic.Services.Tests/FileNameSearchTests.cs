using System;
using System.IO;
using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

public class FileNameSearchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vsagentic-names-" + Guid.NewGuid().ToString("N"));

    public FileNameSearchTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Touch(string relative, DateTime? written = null)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        if (written is { } w) File.SetLastWriteTimeUtc(path, w);
        return path;
    }

    [Fact]
    public void Find_ReturnsTheFileInASubfolder()
    {
        var path = Touch(@"Api\Database\PREDLOG_047_GRANT.sql");

        var result = FileNameSearch.Find(new[] { "PREDLOG_047_GRANT.sql" }, _root);

        Assert.Equal(path, result["PREDLOG_047_GRANT.sql"]);
    }

    [Fact]
    public void Find_IgnoresCaseAndKeysByTheAskedName()
    {
        var path = Touch(@"src\Readme.MD");

        var result = FileNameSearch.Find(new[] { "readme.md" }, _root);

        Assert.Equal(path, result["readme.md"]);
    }

    [Fact]
    public void Find_PrefersTheMostRecentlyChangedFile()
    {
        Touch(@"a\notes.txt", new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var newer = Touch(@"b\c\notes.txt", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var result = FileNameSearch.Find(new[] { "notes.txt" }, _root);

        Assert.Equal(newer, result["notes.txt"]);
    }

    [Theory]
    [InlineData(@"bin\Debug\app.json")]
    [InlineData(@"obj\app.json")]
    [InlineData(@"node_modules\pkg\app.json")]
    [InlineData(@".git\app.json")]
    [InlineData(@".vs\app.json")]
    public void Find_SkipsBuildOutputAndHiddenFolders(string relative)
    {
        Touch(relative);

        Assert.Empty(FileNameSearch.Find(new[] { "app.json" }, _root));
    }

    [Fact]
    public void Find_DoesNotFollowAJunction()
    {
        var outside = Path.Combine(Path.GetTempPath(), "vsagentic-names-out-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        try
        {
            File.WriteAllText(Path.Combine(outside, "elsewhere.txt"), "x");
            var link = Path.Combine(_root, "link");
            using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"") { UseShellExecute = false, CreateNoWindow = true })!)
                mklink.WaitForExit();
            Assert.True(Directory.Exists(link));

            Assert.Empty(FileNameSearch.Find(new[] { "elsewhere.txt" }, _root));
        }
        finally
        {
            try { Directory.Delete(Path.Combine(_root, "link")); } catch (IOException) { }
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void Find_LeavesOutNamesThatAreNotFound()
    {
        Touch("found.cs");

        var result = FileNameSearch.Find(new[] { "found.cs", "node.nodeValue" }, _root);

        Assert.Single(result);
        Assert.True(result.ContainsKey("found.cs"));
    }

    [Theory]
    [InlineData(@"..\secret.txt")]
    [InlineData(@"sub\file.cs")]
    [InlineData("sub/file.cs")]
    [InlineData("..")]
    [InlineData("")]
    [InlineData(" file.cs")]
    public void Find_RefusesAnythingButAPlainName(string name)
    {
        Touch(@"sub\file.cs");

        Assert.False(FileNameSearch.IsPlainFileName(name));
        Assert.Empty(FileNameSearch.Find(new[] { name }, _root));
    }

    [Fact]
    public void Find_StopsAtTheFolderLimit()
    {
        Touch(@"a\b\c\d\deep.txt");

        Assert.Empty(FileNameSearch.Find(new[] { "deep.txt" }, _root, maxFolders: 2));
        Assert.Single(FileNameSearch.Find(new[] { "deep.txt" }, _root, maxFolders: 10));
    }

    [Fact]
    public void Find_MissingRootFindsNothing()
    {
        Assert.Empty(FileNameSearch.Find(new[] { "a.cs" }, Path.Combine(_root, "missing")));
    }
}
