using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using VsAgentic.Services.IdeContext;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// Whether the IDE tools say that they describe another copy of the code than
/// the one the agent works in (<see cref="OpenSolutionCopy"/>).
/// </summary>
public sealed class OpenSolutionCopyTests
{
    private const string Main = @"C:\src\app";
    private const string Worktree = @"C:\wt\app-feature";

    [Fact]
    public void The_same_worktree_has_no_note()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\src\app\src", Main, Main, Main));

    [Fact]
    public void A_subfolder_of_the_solutions_worktree_has_no_note()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\src\app\src", Main, @"C:\src\app\src\Core", Main));

    [Fact]
    public void Another_worktree_of_the_same_repository_gets_a_note()
    {
        var note = OpenSolutionCopy.Compare(@"C:\src\app\src", Main, Worktree, Worktree);

        Assert.Equal(@"Visual Studio has C:\src\app open; these results describe that copy, not C:\wt\app-feature.", note);
    }

    [Fact]
    public void A_worktree_inside_the_open_folder_still_gets_a_note()
    {
        var inside = @"C:\src\app\.claude\worktrees\x";

        Assert.NotNull(OpenSolutionCopy.Compare(@"C:\src\app\src", Main, inside, inside));
    }

    [Fact]
    public void An_unrelated_folder_gets_a_note()
    {
        var note = OpenSolutionCopy.Compare(@"C:\src\app\src", Main, @"D:\other", null);

        Assert.Equal(@"Visual Studio has C:\src\app open; these results describe that copy, not D:\other.", note);
    }

    [Fact]
    public void Without_git_a_folder_under_the_solution_has_no_note()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\sol", null, @"C:\sol\sub\deeper", null));

    [Fact]
    public void Without_git_the_solution_folder_itself_has_no_note()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\sol", null, @"C:\sol", null));

    [Fact]
    public void Without_git_a_sibling_with_the_same_prefix_gets_a_note()
        => Assert.NotNull(OpenSolutionCopy.Compare(@"C:\sol", null, @"C:\sol2", null));

    [Fact]
    public void Without_git_the_note_names_the_folders()
    {
        var note = OpenSolutionCopy.Compare(@"C:\sol", null, @"D:\x", null);

        Assert.Equal(@"Visual Studio has C:\sol open; these results describe that copy, not D:\x.", note);
    }

    [Fact]
    public void Git_in_the_solution_only_makes_a_folder_outside_it_another_copy()
        => Assert.NotNull(OpenSolutionCopy.Compare(@"C:\src\app\src", Main, @"D:\plain", null));

    [Fact]
    public void Paths_differ_by_case_only_on_Windows()
        => Assert.Null(OpenSolutionCopy.Compare(@"c:\SRC\App\src", "c:/src/APP", @"C:\Src\app", "C:/SRC/app"));

    [Fact]
    public void Trailing_separators_and_slashes_do_not_make_a_copy()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\src\app\src\", Main + @"\", Main + "/", Main));

    [Fact]
    public void Git_top_levels_with_forward_slashes_are_compared_as_paths()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\src\app", "C:/src/app", @"C:\src\app", "C:/src/app"));

    [Fact]
    public void A_drive_root_keeps_its_separator()
        => Assert.Equal(@"C:\", OpenSolutionCopy.Normalize("C:/"));

    [Fact]
    public void An_empty_path_is_not_compared()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\sol", Main, "  ", null));

    // The registry puts the note in front of the result, once.

    private sealed class Provider : IIdeContextProvider
    {
        public IReadOnlyList<IdeTool> Tools { get; }

        public Provider(bool describesOpenSolution)
        {
            Tools = new[]
            {
                new IdeTool(
                    "probe", "Probing", "Test tool.", "{\"type\":\"object\"}",
                    (_, _) => Task.FromResult(IdeToolResult.Success("{\"ok\":true}")),
                    isReadOnly: true,
                    describesOpenSolution: describesOpenSolution),
            };
        }
    }

    private sealed class Source : IOpenSolutionSource
    {
        public string? OpenSolutionDirectory { get; set; }
    }

    private static Task<IdeToolResult> Call(bool describes, string? solution, string? cwd, string args = "{}")
    {
        var registry = new IdeContextRegistry(
            new IIdeContextProvider[] { new Provider(describes) },
            NullLogger<IdeContextRegistry>.Instance,
            new Source { OpenSolutionDirectory = solution });
        using var doc = JsonDocument.Parse(args);
        return registry.InvokeAsync("probe", doc.RootElement.Clone(), CancellationToken.None, cwd);
    }

    // These folders do not exist, so git is not asked and folders decide.
    private const string NoSuchSolution = @"Z:\vsagentic-test-nowhere\solution";

    [Fact]
    public async Task A_tool_that_describes_the_solution_gets_one_note_before_its_result()
    {
        var result = await Call(true, NoSuchSolution, @"Y:\vsagentic-test-nowhere\worktree");

        Assert.Equal(
            "Visual Studio has " + NoSuchSolution + " open; these results describe that copy, not " +
            @"Y:\vsagentic-test-nowhere\worktree." + "\n{\"ok\":true}",
            result.Text);
        Assert.False(result.IsError);
    }

    [Fact]
    public async Task No_note_when_the_working_folder_is_in_the_solution()
    {
        var result = await Call(true, NoSuchSolution, NoSuchSolution + @"\sub");

        Assert.Equal("{\"ok\":true}", result.Text);
    }

    [Fact]
    public async Task No_note_for_a_tool_that_does_not_describe_the_solution()
    {
        var result = await Call(false, NoSuchSolution, @"Y:\vsagentic-test-nowhere\worktree");

        Assert.Equal("{\"ok\":true}", result.Text);
    }

    [Fact]
    public async Task No_note_without_an_open_solution_or_a_working_folder()
    {
        Assert.Equal("{\"ok\":true}", (await Call(true, null, @"Y:\x")).Text);
        Assert.Equal("{\"ok\":true}", (await Call(true, NoSuchSolution, null)).Text);
    }

    [Fact]
    public async Task A_file_in_another_copy_gets_a_note_even_when_the_working_folder_is_in_the_solution()
    {
        var args = JsonSerializer.Serialize(new { file = @"Y:\vsagentic-test-nowhere\worktree\A.cs" });

        var result = await Call(true, NoSuchSolution, NoSuchSolution, args);

        Assert.StartsWith("Visual Studio has " + NoSuchSolution + " open;", result.Text);
        Assert.Contains(@"not Y:\vsagentic-test-nowhere\worktree\A.cs.", result.Text);
    }

    [Fact]
    public async Task A_relative_file_is_not_compared()
    {
        var args = JsonSerializer.Serialize(new { file = @"src\A.cs" });

        var result = await Call(true, NoSuchSolution, NoSuchSolution, args);

        Assert.Equal("{\"ok\":true}", result.Text);
    }
}
