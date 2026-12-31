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
    private const string MainRepo = @"C:\src\app\.git";
    private const string Worktree = @"C:\wt\app-feature";

    private static GitPlace MainPlace => GitPlace.Known(Main, MainRepo);

    // A worktree of the main repository: its own top-level, the repository's .git.
    private static GitPlace WorktreeOf(string top) => GitPlace.Known(top, MainRepo);

    [Fact]
    public void The_same_worktree_has_no_note()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\src\app\src", MainPlace, Main, MainPlace));

    [Fact]
    public void A_subfolder_of_the_solutions_worktree_has_no_note()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\src\app\src", MainPlace, @"C:\src\app\src\Core", MainPlace));

    [Fact]
    public void Another_worktree_of_the_same_repository_gets_a_note()
    {
        var note = OpenSolutionCopy.Compare(@"C:\src\app\src", MainPlace, Worktree, WorktreeOf(Worktree));

        Assert.Equal(@"Visual Studio has C:\src\app open; these results describe that copy, not C:\wt\app-feature.", note);
    }

    [Fact]
    public void A_worktree_inside_the_open_folder_still_gets_a_note()
    {
        var inside = @"C:\src\app\.claude\worktrees\x";

        Assert.NotNull(OpenSolutionCopy.Compare(@"C:\src\app\src", MainPlace, inside, WorktreeOf(inside)));
    }

    [Fact]
    public void A_submodule_under_the_open_folder_has_no_note()
    {
        // Its repository lives in the superproject's .git\modules.
        var submodule = GitPlace.Known(@"C:\src\app\src\lib", @"C:\src\app\.git\modules\lib");

        Assert.Null(OpenSolutionCopy.Compare(@"C:\src\app\src", MainPlace, @"C:\src\app\src\lib\sub", submodule));
    }

    [Fact]
    public void A_clone_under_the_open_folder_has_no_note()
    {
        var clone = GitPlace.Known(@"C:\src\app\src\other", @"C:\src\app\src\other\.git");

        Assert.Null(OpenSolutionCopy.Compare(@"C:\src\app\src", MainPlace, @"C:\src\app\src\other", clone));
    }

    [Fact]
    public void Another_repository_elsewhere_gets_a_note()
    {
        var other = GitPlace.Known(@"D:\other", @"D:\other\.git");

        var note = OpenSolutionCopy.Compare(@"C:\src\app\src", MainPlace, @"D:\other\src", other);

        Assert.Equal(@"Visual Studio has C:\src\app open; these results describe that copy, not D:\other.", note);
    }

    [Fact]
    public void An_unrelated_folder_outside_git_gets_a_note()
    {
        var note = OpenSolutionCopy.Compare(@"C:\src\app\src", MainPlace, @"D:\other", GitPlace.NotGit);

        Assert.Equal(@"Visual Studio has C:\src\app open; these results describe that copy, not D:\other.", note);
    }

    [Fact]
    public void Without_git_a_folder_under_the_solution_has_no_note()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\sol", GitPlace.NotGit, @"C:\sol\sub\deeper", GitPlace.NotGit));

    [Fact]
    public void Without_git_the_solution_folder_itself_has_no_note()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\sol", GitPlace.NotGit, @"C:\sol", GitPlace.NotGit));

    [Fact]
    public void Without_git_a_sibling_with_the_same_prefix_gets_a_note()
        => Assert.NotNull(OpenSolutionCopy.Compare(@"C:\sol", GitPlace.NotGit, @"C:\sol2", GitPlace.NotGit));

    [Fact]
    public void Without_git_the_note_names_the_folders()
    {
        var note = OpenSolutionCopy.Compare(@"C:\sol", GitPlace.NotGit, @"D:\x", GitPlace.NotGit);

        Assert.Equal(@"Visual Studio has C:\sol open; these results describe that copy, not D:\x.", note);
    }

    [Fact]
    public void A_folder_under_a_solution_outside_git_has_no_note_whatever_git_says_of_it()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\sol", GitPlace.NotGit, @"C:\sol\sub", MainPlace));

    // Git gave no answer (missing, too slow): only folders with nothing in
    // common are surely other copies.

    [Fact]
    public void When_git_did_not_answer_a_folder_under_the_solution_has_no_note()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\sol", MainPlace, @"C:\sol\sub", GitPlace.Unknown));

    [Fact]
    public void When_git_did_not_answer_a_folder_above_the_solution_has_no_note()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\sol\app", GitPlace.Unknown, @"C:\sol", GitPlace.Unknown));

    [Fact]
    public void When_git_did_not_answer_for_the_solution_an_ancestor_has_no_note()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\src\app\src", GitPlace.Unknown, Main, MainPlace));

    [Fact]
    public void When_git_did_not_answer_a_disjoint_folder_gets_a_note()
        => Assert.Equal(
            @"Visual Studio has C:\sol open; these results describe that copy, not D:\x.",
            OpenSolutionCopy.Compare(@"C:\sol", GitPlace.Unknown, @"D:\x", GitPlace.Unknown));

    [Fact]
    public void When_git_did_not_answer_for_a_disjoint_folder_the_note_names_the_folder_and_the_open_top_level()
        => Assert.Equal(
            @"Visual Studio has C:\src\app open; these results describe that copy, not C:\wt\app-feature\src.",
            OpenSolutionCopy.Compare(@"C:\src\app\src", MainPlace, @"C:\wt\app-feature\src", GitPlace.Unknown));

    [Fact]
    public void Paths_differ_by_case_only_on_Windows()
        => Assert.Null(OpenSolutionCopy.Compare(
            @"c:\SRC\App\src", GitPlace.Known("c:/src/APP", "c:/src/APP/.git"),
            @"C:\Src\app", GitPlace.Known("C:/SRC/app", "C:/SRC/app/.GIT")));

    [Fact]
    public void Trailing_separators_and_slashes_do_not_make_a_copy()
        => Assert.Null(OpenSolutionCopy.Compare(
            @"C:\src\app\src\", GitPlace.Known(Main + @"\", MainRepo + @"\"),
            Main + "/", GitPlace.Known(Main, MainRepo)));

    [Fact]
    public void A_drive_root_keeps_its_separator()
        => Assert.Equal(@"C:\", OpenSolutionCopy.Normalize("C:/"));

    [Fact]
    public void An_empty_path_is_not_compared()
        => Assert.Null(OpenSolutionCopy.Compare(@"C:\sol", MainPlace, "  ", GitPlace.Unknown));

    // No solution open: the package holds the profile folder as a placeholder.

    [Fact]
    public void The_placeholder_folder_is_no_open_solution()
    {
        Assert.Null(OpenSolutionCopy.OpenFolderOrNull(@"C:\Users\me", @"C:\Users\me"));
        Assert.Null(OpenSolutionCopy.OpenFolderOrNull(@"c:/users/ME/", @"C:\Users\me"));
    }

    [Fact]
    public void An_empty_folder_is_no_open_solution()
    {
        Assert.Null(OpenSolutionCopy.OpenFolderOrNull(null, @"C:\Users\me"));
        Assert.Null(OpenSolutionCopy.OpenFolderOrNull("", @"C:\Users\me"));
        Assert.Null(OpenSolutionCopy.OpenFolderOrNull("  ", @"C:\Users\me"));
    }

    [Fact]
    public void Another_folder_is_the_open_solution()
        => Assert.Equal(@"C:\src\app\src\", OpenSolutionCopy.OpenFolderOrNull(@"C:\src\app\src\", @"C:\Users\me"));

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

    // These folders do not exist, so git cannot answer and folders decide.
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

    [Fact]
    public async Task The_cache_runs_one_lookup_for_concurrent_callers_and_a_cancelled_wait_ends_early()
    {
        var cache = new GitPlaceCache();
        var folder = System.IO.Path.GetTempPath();

        var all = await Task.WhenAll(
            cache.GetAsync(folder, CancellationToken.None),
            cache.GetAsync(folder, CancellationToken.None),
            cache.GetAsync(folder + "file.txt", CancellationToken.None));

        // The file shares its folder's entry, so all three see the same answer.
        Assert.Same(all[0], all[1]);
        Assert.Same(all[0], all[2]);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        // An answer already there is returned even to a cancelled caller.
        Assert.Same(all[0], await cache.GetAsync(folder, cancelled.Token));
    }
}
