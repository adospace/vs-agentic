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

    [Theory]
    [InlineData(@"C:\r\page.html", true)]
    [InlineData(@"C:\r\PAGE.HTM", true)]
    [InlineData(@"C:\r\page.html.exe", false)]
    [InlineData(@"C:\r\page.hta", false)]
    [InlineData(@"C:\r\page.mhtml", false)]
    [InlineData(@"C:\r\icon.svg", false)]
    [InlineData(@"C:\r\html", false)]
    public void IsWebPage_IsHtmlOnly(string path, bool expected)
    {
        Assert.Equal(expected, LinkedFileSafety.IsWebPage(path));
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
    public void IsInside_RefusesTheGitFolder()
    {
        var root = NewFolder();
        try
        {
            var config = Path.Combine(root, ".git", "config");
            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            File.WriteAllText(config, "[remote]");
            var nested = Path.Combine(root, "lib", ".git");
            Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
            File.WriteAllText(nested, "gitdir: x");

            Assert.False(LinkedFileSafety.IsInside(root, config));
            Assert.False(LinkedFileSafety.IsInside(root, Path.Combine(root, ".git")));
            Assert.False(LinkedFileSafety.IsInside(root, nested));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Boundary_IsTheRepositoryOrTheSolutionFolder()
    {
        var home = NewFolder();
        try
        {
            var solution = Path.Combine(home, "source", "Foo");
            Directory.CreateDirectory(solution);
            var profile = Path.Combine(home, "profile");
            Directory.CreateDirectory(profile);

            // No repository: the solution folder.
            Assert.Equal(solution, LinkedFileSafety.Boundary(solution, profile));

            // A repository above it.
            Directory.CreateDirectory(Path.Combine(home, "source", ".git"));
            Assert.Equal(Path.Combine(home, "source"), LinkedFileSafety.Boundary(solution, profile));

            Assert.Null(LinkedFileSafety.Boundary(null, profile));
            Assert.Null(LinkedFileSafety.Boundary(Path.Combine(home, "missing"), profile));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public void Boundary_IsNoneWhenTheRepositoryHoldsTheProfile()
    {
        // Dotfiles kept in git in the profile: the solution has no .git of
        // its own, and the repository found above it is the whole profile.
        var profile = NewFolder();
        try
        {
            var solution = Path.Combine(profile, "source", "Foo");
            Directory.CreateDirectory(solution);
            Directory.CreateDirectory(Path.Combine(profile, ".git"));

            Assert.Null(LinkedFileSafety.Boundary(solution, profile));
            // The profile itself, and a folder that contains it.
            Assert.Null(LinkedFileSafety.Boundary(profile, profile));
            Assert.Null(LinkedFileSafety.Boundary(Path.GetDirectoryName(profile), profile));
        }
        finally
        {
            Directory.Delete(profile, recursive: true);
        }
    }

    [Fact]
    public void IsUserWide_CoversDriveRootsAndTheProfile()
    {
        var profile = @"C:\Users\someone";
        Assert.True(LinkedFileSafety.IsUserWide(@"C:\", profile));
        Assert.True(LinkedFileSafety.IsUserWide(@"D:\", profile));
        Assert.True(LinkedFileSafety.IsUserWide(@"C:\Users", profile));
        Assert.True(LinkedFileSafety.IsUserWide(@"C:\Users\someone\", profile));
        Assert.False(LinkedFileSafety.IsUserWide(@"C:\Users\someone\source\Foo", profile));
        Assert.False(LinkedFileSafety.IsUserWide(@"C:\Users\someone2", profile));
        Assert.False(LinkedFileSafety.IsUserWide(@"D:\repo", profile));
    }

    [Fact]
    public void TryFinalPath_ResolvesLongPathsAndNotMissingOnes()
    {
        var root = NewFolder();
        try
        {
            // Longer than MAX_PATH and than the first 1024-character buffer.
            var deep = root;
            while (deep.Length < 1100) deep = Path.Combine(deep, new string('d', 60));
            Directory.CreateDirectory(@"\\?\" + deep);

            Assert.Equal(deep, LinkedFileSafety.TryFinalPath(deep), StringComparer.OrdinalIgnoreCase);
            Assert.Null(LinkedFileSafety.TryFinalPath(Path.Combine(root, "missing")));
        }
        finally
        {
            Directory.Delete(@"\\?\" + root, recursive: true);
        }
    }

    [Theory]
    [InlineData(@"C:\r\Db.sqlproj")]
    [InlineData(@"C:\r\Setup.wixproj")]
    [InlineData(@"C:\r\App.esproj")]
    [InlineData(@"C:\r\Tool.pyproj")]
    [InlineData(@"C:\r\Web.njsproj")]
    [InlineData(@"C:\r\Shared.shproj")]
    [InlineData(@"C:\r\Old.vcproj")]
    [InlineData(@"C:\r\Any.msbuildproj")]
    [InlineData(@"C:\r\update.msu")]
    [InlineData(@"C:\r\app.jnlp")]
    public void MoreProjectAndInstallerTypes_AreRefused(string path)
    {
        Assert.Equal(DefaultAppDecision.Refuse, LinkedFileSafety.Classify(path));
    }

    [Theory]
    [InlineData(@"C:\x\tool.custom")]
    [InlineData(@"C:\x\setup.EXE")]
    public void TypesInPathExt_AreRefused(string path)
    {
        Assert.Equal(DefaultAppDecision.Refuse, LinkedFileSafety.Classify(path, ".COM;.EXE;.CUSTOM"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IsInsideRepository_AcceptsTheOtherWorktrees(bool relative)
    {
        var home = NewFolder();
        try
        {
            var main = Path.Combine(home, "main");
            var first = AddWorktree(main, Path.Combine(home, "wt", "first"), relative);
            var second = AddWorktree(main, Path.Combine(home, "wt", "second"), relative);
            var profile = Path.Combine(home, "profile");
            Directory.CreateDirectory(profile);
            var inMain = AddFile(main);
            var inFirst = AddFile(first);
            var inSecond = AddFile(second);

            Assert.True(LinkedFileSafety.IsInsideRepository(main, inMain, profile));
            Assert.True(LinkedFileSafety.IsInsideRepository(main, inFirst, profile));
            Assert.True(LinkedFileSafety.IsInsideRepository(main, first, profile));
            Assert.True(LinkedFileSafety.IsInsideRepository(first, inMain, profile));
            Assert.True(LinkedFileSafety.IsInsideRepository(first, inSecond, profile));

            Assert.False(LinkedFileSafety.IsInsideRepository(main, Path.Combine(first, ".git"), profile));
            Assert.False(LinkedFileSafety.IsInsideRepository(first, Path.Combine(main, ".git", "config"), profile));
            Assert.False(LinkedFileSafety.IsInsideRepository(main, Path.Combine(first, "missing.html"), profile));
            // A worktree that holds the profile.
            Assert.False(LinkedFileSafety.IsInsideRepository(main, inFirst, first));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public void IsInsideRepository_RefusesFoldersTheRepositoryDoesNotList()
    {
        var home = NewFolder();
        try
        {
            var main = Path.Combine(home, "main");
            var real = AddWorktree(main, Path.Combine(home, "real"), relative: false);
            var profile = Path.Combine(home, "profile");
            Directory.CreateDirectory(profile);

            // Another repository, and a folder outside any.
            var other = Path.Combine(home, "other");
            Directory.CreateDirectory(Path.Combine(other, ".git"));
            Assert.False(LinkedFileSafety.IsInsideRepository(main, AddFile(other), profile));
            Assert.False(LinkedFileSafety.IsInsideRepository(main, AddFile(Path.Combine(home, "plain")), profile));

            // Claims the entry of a real worktree.
            var copy = Path.Combine(home, "copy");
            var inCopy = AddFile(copy);
            File.Copy(Path.Combine(real, ".git"), Path.Combine(copy, ".git"));
            Assert.False(LinkedFileSafety.IsInsideRepository(main, inCopy, profile));

            // Brings its own entry, which names the repository.
            var forged = Path.Combine(home, "forged");
            var inForged = AddFile(forged);
            var entry = Path.Combine(forged, "entry");
            Directory.CreateDirectory(entry);
            File.WriteAllText(Path.Combine(forged, ".git"), "gitdir: " + entry);
            File.WriteAllText(Path.Combine(entry, "gitdir"), Path.Combine(forged, ".git"));
            File.WriteAllText(Path.Combine(entry, "commondir"), Path.Combine(main, ".git"));
            Assert.False(LinkedFileSafety.IsInsideRepository(main, inForged, profile));

            // Listed by the repository, but the folder does not name it back.
            var victim = Path.Combine(home, "victim");
            var inVictim = AddFile(victim);
            var listed = Path.Combine(main, ".git", "worktrees", "victim");
            Directory.CreateDirectory(listed);
            File.WriteAllText(Path.Combine(listed, "gitdir"), Path.Combine(victim, ".git"));
            File.WriteAllText(Path.Combine(listed, "commondir"), "../..");
            Assert.False(LinkedFileSafety.IsInsideRepository(main, inVictim, profile));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static string AddFile(string folder)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "page.html");
        File.WriteAllText(file, "x");
        return file;
    }

    /// <summary>Writes the files "git worktree add" writes.</summary>
    private static string AddWorktree(string main, string folder, bool relative)
    {
        var name = Path.GetFileName(folder);
        var entry = Path.Combine(main, ".git", "worktrees", name);
        Directory.CreateDirectory(entry);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(main, ".git", "config"), "[core]");
        var toEntry = relative ? "../../main/.git/worktrees/" + name : entry.Replace('\\', '/');
        var toFolder = relative ? "../../../../wt/" + name + "/.git" : folder.Replace('\\', '/') + "/.git";
        File.WriteAllText(Path.Combine(folder, ".git"), "gitdir: " + toEntry + "\n");
        File.WriteAllText(Path.Combine(entry, "gitdir"), toFolder + "\n");
        File.WriteAllText(Path.Combine(entry, "commondir"), "../..\n");
        return folder;
    }

    private static string NewFolder()
    {
        var path = Path.Combine(Path.GetTempPath(), "vsagentic-link-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
