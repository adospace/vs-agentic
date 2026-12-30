using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using VsAgentic.Services.IdeContext;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The arguments of the review findings tool (<see cref="ReviewFindingsReader"/>),
/// how their paths are found (<see cref="ReviewPathResolver"/>), and clearing
/// them with the conversation (<see cref="IdeContextRegistry.ConversationCleared"/>).
/// </summary>
public sealed class ReviewFindingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vsagentic-review-" + Guid.NewGuid().ToString("N"));

    public ReviewFindingsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static ReviewReport? Read(string json, Func<string, string?>? resolve = null)
    {
        using var doc = JsonDocument.Parse(json);
        return ReviewFindingsReader.Read(doc.RootElement, resolve ?? (p => @"C:\repo\" + p));
    }

    private string File(string relative)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, "x");
        return path;
    }

    // ---- arguments

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"findings\":{}}")]
    [InlineData("{\"findings\":\"a.cs\"}")]
    [InlineData("[]")]
    public void Findings_that_are_not_an_array_are_refused(string json) =>
        Assert.Null(Read(json));

    [Fact]
    public void An_empty_list_clears_the_findings() =>
        Assert.Empty(Read("{\"findings\":[]}")!.Findings);

    [Fact]
    public void A_finding_is_read_with_0_based_line_and_column()
    {
        var f = Assert.Single(Read(
            "{\"findings\":[{\"file\":\" a.cs \",\"line\":12,\"column\":5,\"severity\":\"error\",\"message\":\" Null. \",\"category\":\"bug\"}]}")!.Findings);
        Assert.Equal(@"C:\repo\a.cs", f.Path);
        Assert.Equal(11, f.Line);
        Assert.Equal(4, f.Column);
        Assert.Equal(ReviewSeverity.Error, f.Severity);
        Assert.Equal("Null.", f.Message);
        Assert.Equal("bug", f.Category);
    }

    [Fact]
    public void Missing_or_wrong_line_column_and_severity_fall_back()
    {
        var f = Assert.Single(Read(
            "{\"findings\":[{\"file\":\"a.cs\",\"line\":0,\"column\":\"3\",\"severity\":\"fatal\",\"message\":\"m\"}]}")!.Findings);
        Assert.Equal(0, f.Line);
        Assert.Equal(0, f.Column);
        Assert.Equal(ReviewSeverity.Warning, f.Severity);
        Assert.Null(f.Category);
    }

    [Fact]
    public void Message_severity_is_kept() =>
        Assert.Equal(ReviewSeverity.Message, Read(
            "{\"findings\":[{\"file\":\"a.cs\",\"line\":1,\"severity\":\"message\",\"message\":\"m\"}]}")!.Findings[0].Severity);

    [Fact]
    public void Findings_without_a_file_or_a_message_or_not_objects_are_counted_as_invalid()
    {
        var r = Read("{\"findings\":[{\"line\":1,\"message\":\"m\"},{\"file\":\"a.cs\",\"message\":\"  \"},3,\"a.cs\",{\"file\":\"b.cs\",\"message\":\"m\"}]}")!;
        Assert.Equal(4, r.Invalid);
        Assert.Single(r.Findings);
        Assert.False(r.Truncated);
    }

    [Fact]
    public void Findings_whose_file_is_not_found_are_listed_as_sent()
    {
        var r = Read("{\"findings\":[{\"file\":\"gone.cs\",\"message\":\"m\"},{\"file\":\"a.cs\",\"message\":\"m\"}]}",
            p => p == "a.cs" ? @"C:\repo\a.cs" : null)!;
        Assert.Equal(new[] { "gone.cs" }, r.NotFound);
        Assert.Single(r.Findings);
        Assert.False(r.Truncated);
    }

    [Fact]
    public void At_most_200_findings_are_shown_and_the_rest_is_reported_as_truncated()
    {
        var items = string.Join(",", Enumerable.Range(1, 205).Select(i => $"{{\"file\":\"f{i}.cs\",\"message\":\"m\"}}"));
        var r = Read("{\"findings\":[" + items + "]}")!;
        Assert.Equal(ReviewFindingsReader.MaxFindings, r.Findings.Count);
        Assert.True(r.Truncated);
    }

    [Fact]
    public void Exactly_200_findings_are_not_truncated()
    {
        var items = string.Join(",", Enumerable.Range(1, 200).Select(i => $"{{\"file\":\"f{i}.cs\",\"message\":\"m\"}}"));
        Assert.False(Read("{\"findings\":[" + items + "]}")!.Truncated);
    }

    // ---- paths

    [Fact]
    public void A_relative_path_is_found_in_the_solution_folder()
    {
        var file = File(@"repo\src\App\Program.cs");
        Directory.CreateDirectory(Path.Combine(_root, @"repo\.git"));
        var resolver = new ReviewPathResolver(Path.Combine(_root, @"repo\src"));
        Assert.Equal(file, resolver.Resolve("App/Program.cs"));
    }

    [Fact]
    public void A_path_relative_to_the_repository_root_above_the_solution_folder_is_found()
    {
        var file = File(@"repo\docs\README.md");
        Directory.CreateDirectory(Path.Combine(_root, @"repo\.git"));
        Directory.CreateDirectory(Path.Combine(_root, @"repo\src"));
        var resolver = new ReviewPathResolver(Path.Combine(_root, @"repo\src"));
        Assert.Equal(file, resolver.Resolve("docs/README.md"));
    }

    [Fact]
    public void A_git_file_marks_the_root_of_a_worktree()
    {
        var file = File(@"wt\README.md");
        File(@"wt\.git");
        Directory.CreateDirectory(Path.Combine(_root, @"wt\src"));
        Assert.Equal(file, new ReviewPathResolver(Path.Combine(_root, @"wt\src")).Resolve("README.md"));
    }

    [Fact]
    public void The_lookup_stops_at_the_repository_root()
    {
        File("README.md");
        Directory.CreateDirectory(Path.Combine(_root, @"repo\.git"));
        Directory.CreateDirectory(Path.Combine(_root, @"repo\src"));
        Assert.Null(new ReviewPathResolver(Path.Combine(_root, @"repo\src")).Resolve("README.md"));
    }

    [Fact]
    public void Without_a_repository_only_the_solution_folder_is_tried()
    {
        // _root is in %TEMP%, with no .git above it.
        File("README.md");
        var solution = Path.Combine(_root, "solution");
        Directory.CreateDirectory(solution);
        var resolver = new ReviewPathResolver(solution);
        Assert.Null(resolver.Resolve("README.md"));

        var own = File(@"solution\README.md");
        Assert.Equal(own, resolver.Resolve("README.md"));
    }

    [Fact]
    public void An_absolute_path_is_taken_when_the_file_exists()
    {
        var file = File("a.cs");
        var resolver = new ReviewPathResolver(null);
        Assert.Equal(file, resolver.Resolve(file));
        Assert.Null(resolver.Resolve(Path.Combine(_root, "b.cs")));
    }

    [Theory]
    [InlineData(@"\\server\share\a.cs")]
    [InlineData("//server/share/a.cs")]
    public void A_UNC_path_is_refused(string path) =>
        Assert.Null(new ReviewPathResolver(_root).Resolve(path));

    [Fact]
    public void A_relative_path_without_a_solution_folder_is_not_found()
    {
        File("a.cs");
        Assert.Null(new ReviewPathResolver(null).Resolve("a.cs"));
    }

    [Fact]
    public void An_invalid_path_is_not_found() =>
        Assert.Null(new ReviewPathResolver(_root).Resolve("a<>|.cs"));

    // ---- clearing with the conversation

    private sealed class Provider : IIdeContextProvider, IConversationIdeState
    {
        public int Cleared;
        public bool Throw;
        public IReadOnlyList<IdeTool> Tools { get; } = Array.Empty<IdeTool>();

        public void ConversationCleared()
        {
            Cleared++;
            if (Throw) throw new InvalidOperationException("boom");
        }
    }

    private sealed class PlainProvider : IIdeContextProvider
    {
        public IReadOnlyList<IdeTool> Tools { get; } = Array.Empty<IdeTool>();
    }

    [Fact]
    public void Clearing_the_conversation_reaches_every_provider_that_keeps_conversation_state()
    {
        var failing = new Provider { Throw = true };
        var other = new Provider();
        var registry = new IdeContextRegistry(
            new IIdeContextProvider[] { failing, new PlainProvider(), other },
            NullLogger<IdeContextRegistry>.Instance);

        registry.ConversationCleared();

        Assert.Equal(1, failing.Cleared);
        Assert.Equal(1, other.Cleared);
    }
}
