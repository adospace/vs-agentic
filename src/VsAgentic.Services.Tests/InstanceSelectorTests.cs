using System;
using System.IO;
using VsAgentic.Services.McpPermissionServer;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>Which open Visual Studio an agent outside VsAgentic gets.</summary>
public sealed class InstanceSelectorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vsagentic-select-" + Guid.NewGuid().ToString("N"));

    public InstanceSelectorTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Folder(string path)
    {
        var folder = Path.Combine(_root, path);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static VsInstance Instance(int pid, string folder) => new() { Pid = pid, Started = pid, Folder = folder };

    [Fact]
    public void Working_folder_inside_the_solution()
    {
        var found = InstanceSelector.Select(
            new[] { Instance(1, Folder("a")), Instance(2, Folder("b")) }, Folder(@"b\src\x"), null, out _);
        Assert.Equal(2, found?.Pid);
    }

    [Fact]
    public void Deepest_solution_wins()
    {
        var found = InstanceSelector.Select(
            new[] { Instance(1, Folder(@"a\inner")), Instance(2, Folder("a")) }, Folder(@"a\inner\x"), null, out _);
        Assert.Equal(1, found?.Pid);
    }

    [Fact]
    public void Similar_name_is_not_a_parent()
    {
        var found = InstanceSelector.Select(new[] { Instance(1, Folder("app")) }, Folder("app2"), null, out var problem);
        Assert.Null(found);
        Assert.Contains(Path.Combine(_root, "app"), problem);
    }

    [Fact]
    public void Case_and_trailing_slash_do_not_matter()
    {
        var folder = Folder("Repo");
        var found = InstanceSelector.Select(new[] { Instance(1, folder + "\\") }, folder.ToUpperInvariant(), null, out _);
        Assert.Equal(1, found?.Pid);
    }

    [Fact]
    public void Solution_below_the_working_folder()
    {
        var found = InstanceSelector.Select(new[] { Instance(1, Folder(@"a\src")) }, Folder("a"), null, out _);
        Assert.Equal(1, found?.Pid);
    }

    [Fact]
    public void Two_solutions_below_the_working_folder_are_not_guessed()
    {
        var found = InstanceSelector.Select(
            new[] { Instance(1, Folder(@"a\x")), Instance(2, Folder(@"a\y")) }, Folder("a"), 1, out var problem);
        Assert.Null(found);
        Assert.Contains("More than one", problem);
    }

    [Fact]
    public void Same_repository()
    {
        Folder(@"repo\.git");
        Folder(@"other\.git");
        var found = InstanceSelector.Select(
            new[] { Instance(1, Folder(@"other\src")), Instance(2, Folder(@"repo\src")) },
            Folder(@"repo\docs"), null, out _);
        Assert.Equal(2, found?.Pid);
    }

    [Fact]
    public void Another_worktree_is_another_repository()
    {
        Folder(@"repo\.git");
        File.WriteAllText(Path.Combine(Folder(@"repo\worktree"), ".git"), "gitdir: x");
        var found = InstanceSelector.Select(
            new[] { Instance(1, Folder(@"repo\src")) }, Folder(@"repo\worktree\docs"), null, out _);
        Assert.Null(found);
    }

    [Fact]
    public void Same_solution_twice_keeps_the_connected_one_and_else_takes_the_newest()
    {
        var folder = Folder("a");
        var both = new[] { Instance(1, folder), Instance(2, folder) };
        Assert.Equal(2, InstanceSelector.Select(both, folder, null, out _)?.Pid);
        Assert.Equal(1, InstanceSelector.Select(both, folder, 1, out _)?.Pid);
    }

    [Fact]
    public void No_solution_open_is_not_a_match()
    {
        Assert.Null(InstanceSelector.Select(new[] { Instance(1, "") }, Folder("a"), null, out var problem));
        Assert.Contains("(no solution open)", problem);
    }

    [Fact]
    public void Nothing_running()
    {
        Assert.Null(InstanceSelector.Select(Array.Empty<VsInstance>(), Folder("a"), null, out var problem));
        Assert.Contains("not running", problem);
    }
}
