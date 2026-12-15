using System;
using System.Diagnostics;
using System.IO;
using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

public class LinkedFileSafetyTests
{
    [Theory]
    [InlineData(@"C:\r\notes.txt")]
    [InlineData(@"C:\r\README.md")]
    [InlineData(@"C:\r\data.JSON")]
    [InlineData(@"C:\r\report.pdf")]
    [InlineData(@"C:\r\shot.png")]
    [InlineData(@"C:\r\sheet.xlsx")]
    public void Documents_Open(string path)
    {
        Assert.Equal(DefaultAppDecision.Open, LinkedFileSafety.Classify(path));
    }

    [Theory]
    [InlineData(@"C:\r\setup.exe")]
    [InlineData(@"C:\r\build.cmd")]
    [InlineData(@"C:\r\run.ps1")]
    [InlineData(@"C:\r\deploy.sh")]
    [InlineData(@"C:\r\help.chm")]
    [InlineData(@"C:\r\addin.xll")]
    [InlineData(@"C:\r\tool.pyc")]
    [InlineData(@"C:\r\app.pyz")]
    [InlineData(@"C:\r\App.sln")]
    [InlineData(@"C:\r\App.csproj")]
    [InlineData(@"C:\r\Directory.Build.targets")]
    [InlineData(@"C:\r\server.rdp")]
    [InlineData(@"C:\r\dark.theme")]
    [InlineData(@"C:\r\box.wsb")]
    [InlineData(@"C:\r\site.website")]
    [InlineData(@"C:\r\x.search-connector-ms")]
    [InlineData(@"C:\r\disk.iso")]
    [InlineData(@"C:\r\disk.vhdx")]
    [InlineData(@"C:\r\Module.psd1")]
    [InlineData(@"C:\r\Types.ps1xml")]
    [InlineData(@"C:\r\pkg.appxbundle")]
    [InlineData(@"C:\r\pkg.msixbundle")]
    [InlineData(@"C:\r\Makefile")]          // no extension: Windows would ask
    public void Programs_AreRefused(string path)
    {
        Assert.Equal(DefaultAppDecision.Refuse, LinkedFileSafety.Classify(path));
    }

    [Theory]
    [InlineData(@"C:\r\page.html")]
    [InlineData(@"C:\r\icon.svg")]
    [InlineData(@"C:\r\query.sql")]
    [InlineData(@"C:\r\macro.docm")]
    [InlineData(@"C:\r\unknown.zzq")]
    public void OtherTypes_AreConfirmed(string path)
    {
        Assert.Equal(DefaultAppDecision.Confirm, LinkedFileSafety.Classify(path));
    }

    [Fact]
    public void IsInside_AcceptsFilesUnderTheRootOnly()
    {
        var root = NewFolder();
        var outside = NewFolder();
        try
        {
            var inner = Path.Combine(root, "src", "a.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(inner)!);
            File.WriteAllText(inner, "a");
            var other = Path.Combine(outside, "b.txt");
            File.WriteAllText(other, "b");

            Assert.True(LinkedFileSafety.IsInside(root, inner));
            Assert.True(LinkedFileSafety.IsInside(root, Path.Combine(root, "src")));
            Assert.True(LinkedFileSafety.IsInside(root, root));
            Assert.False(LinkedFileSafety.IsInside(root, other));
            Assert.False(LinkedFileSafety.IsInside(root, Path.Combine(root, "src", "..", "..", Path.GetFileName(outside), "b.txt")));
            // A sibling folder whose name starts with the root's name.
            var sibling = root + "-x";
            Directory.CreateDirectory(sibling);
            File.WriteAllText(Path.Combine(sibling, "c.txt"), "c");
            Assert.False(LinkedFileSafety.IsInside(root, Path.Combine(sibling, "c.txt")));
            Directory.Delete(sibling, recursive: true);
            // A file that does not exist is never inside.
            Assert.False(LinkedFileSafety.IsInside(root, Path.Combine(root, "missing.txt")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void IsInside_RefusesAJunctionThatLeadsOut()
    {
        var root = NewFolder();
        var outside = NewFolder();
        var junction = Path.Combine(root, "link");
        try
        {
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "s");
            using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{outside}\"")
                   { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
            {
                mklink!.WaitForExit();
            }
            Assert.True(Directory.Exists(junction));

            Assert.False(LinkedFileSafety.IsInside(root, Path.Combine(junction, "secret.txt")));
        }
        finally
        {
            if (Directory.Exists(junction)) Directory.Delete(junction);
            Directory.Delete(root, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void AssociatedProgram_NamesTheProgramForAKnownType()
    {
        // Every Windows install opens .txt with something.
        var program = LinkedFileSafety.AssociatedProgram(@"C:\r\notes.txt");
        Assert.NotNull(program);
        Assert.False(string.IsNullOrWhiteSpace(program!.Value.Name));
        Assert.Null(LinkedFileSafety.AssociatedProgram(@"C:\r\unknown.zzq"));
    }

    private static string NewFolder()
    {
        var path = Path.Combine(Path.GetTempPath(), "vsagentic-link-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
