using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.IO;
using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The project folders a chat gets with --add-dir. Each test builds a fake
/// profile and solution in a temporary folder.
/// </summary>
public sealed class WorkspaceFolderListTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "vsagentic-wfl-" + Guid.NewGuid().ToString("N"));
    private readonly string _profile;
    private readonly string _solution;

    public WorkspaceFolderListTests()
    {
        _profile = Dir("Users", "me");
        _solution = Dir("Users", "me", "source", "App");
    }

    public void Dispose()
    {
        // Junctions first, so the delete does not follow them.
        foreach (var dir in Directory.GetDirectories(_base, "*", SearchOption.AllDirectories)
                     .Where(d => new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)))
            Directory.Delete(dir);
        try { Directory.Delete(_base, recursive: true); } catch (IOException) { }
    }

    private string Dir(params string[] parts)
    {
        var path = Path.Combine(new[] { _base }.Concat(parts).ToArray());
        Directory.CreateDirectory(path);
        return path;
    }

    private IReadOnlyList<string> Outside(params string[] folders) =>
        WorkspaceFolderList.OutsideRoot(_solution, folders, _profile);

    [Fact]
    public void A_project_beside_the_solution_is_added()
    {
        var shared = Dir("Users", "me", "source", "Shared");
        Assert.Equal(new[] { shared }, Outside(shared, Path.Combine(_solution, "Web")));
    }

    [Fact]
    public void Nested_and_repeated_folders_give_one_entry()
    {
        var shared = Dir("Users", "me", "source", "Shared");
        var inner = Dir("Users", "me", "source", "Shared", "Lib");
        Assert.Equal(new[] { shared }, Outside(inner, shared + "\\", shared));
    }

    [Fact]
    public void The_profile_and_a_folder_holding_it_are_left_out()
    {
        Assert.Empty(Outside(_profile, _profile + "\\", Path.Combine(_base, "Users")));
    }

    [Theory]
    [InlineData(".ssh")]
    [InlineData(".aws")]
    [InlineData(".azure")]
    [InlineData(".gnupg")]
    [InlineData("AppData")]
    public void Secret_folders_in_the_profile_and_folders_in_them_are_left_out(string secret)
    {
        var folder = Dir("Users", "me", secret);
        var inner = Dir("Users", "me", secret, "inner");
        Assert.Empty(Outside(folder, inner));
    }

    [Fact]
    public void A_folder_named_like_a_secret_elsewhere_is_added()
    {
        var ssh = Dir("Users", "me", "source", ".ssh");
        Assert.Equal(new[] { ssh }, Outside(ssh));
    }

    [Fact]
    public void Drive_roots_network_paths_and_missing_folders_are_left_out()
    {
        Assert.Empty(Outside(@"C:\", @"\\server\share\Shared", Path.Combine(_base, "missing"), null, "  "));
    }

    [Fact]
    public void A_junction_into_a_secret_folder_is_left_out()
    {
        var ssh = Dir("Users", "me", ".ssh");
        var link = Path.Combine(_base, "Users", "me", "source", "Keys");
        Junction(link, ssh);

        Assert.Empty(Outside(link));
    }

    [Fact]
    public void A_junction_to_an_ordinary_folder_is_added()
    {
        var shared = Dir("Elsewhere", "Shared");
        var link = Path.Combine(_base, "Users", "me", "source", "Shared");
        Junction(link, shared);

        Assert.Equal(new[] { link }, Outside(link));
    }

    private static void Junction(string link, string target)
    {
        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        mklink.StandardOutput.ReadToEnd();
        mklink.WaitForExit();
        Assert.True(Directory.Exists(link), "mklink /J failed");
    }
}
