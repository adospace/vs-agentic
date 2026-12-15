using System;
using System.IO;
using System.Threading.Tasks;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

public class GitReferencesTests
{
    private const char Sep = '\u001f';

    [Fact]
    public void ParseLog_ReadsCommitsWithAndWithoutStat()
    {
        var output =
            $"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa{Sep}Fix the parser\n" +
            "\n" +
            " 3 files changed, 10 insertions(+), 2 deletions(-)\n" +
            $"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb{Sep}Merge branch 'x'\n" +
            $"cccccccccccccccccccccccccccccccccccccccc{Sep}Only adds\n" +
            "\n" +
            " 1 file changed, 4 insertions(+)\r\n";

        var commits = GitReferences.ParseLog(output);

        Assert.Equal(3, commits.Count);
        Assert.Equal("Commit aaaaaaa", commits[0].DisplayName);
        Assert.Equal("Fix the parser", commits[0].Title);
        Assert.Equal("3 files +10 −2", commits[0].Scope);

        // A merge has no stat line; the next commit's stat is not its own.
        Assert.Equal("Merge branch 'x'", commits[1].Title);
        Assert.Null(commits[1].FileCount);
        Assert.Equal("", commits[1].Scope);

        Assert.Equal("1 file +4 −0", commits[2].Scope);
    }

    [Fact]
    public void ParseLog_SubjectWithSeparatorLikeTextStaysWhole()
    {
        var commits = GitReferences.ParseLog($"dddddddd{Sep}Count 2 files changed, 1 insertion(+)\n");

        Assert.Single(commits);
        Assert.Equal("Count 2 files changed, 1 insertion(+)", commits[0].Title);
        Assert.Null(commits[0].FileCount);
    }

    [Theory]
    [InlineData(" 1 file changed, 1 deletion(-)", 1, 0, 1)]
    [InlineData(" 12 files changed, 340 insertions(+), 7 deletions(-)", 12, 340, 7)]
    [InlineData(" 2 files changed, 5 insertions(+)", 2, 5, 0)]
    public void ParseShortStat_ReadsCounts(string line, int files, int added, int removed)
    {
        var (f, a, r) = GitReferences.ParseShortStat(line);
        Assert.Equal(files, f);
        Assert.Equal(added, a);
        Assert.Equal(removed, r);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a stat")]
    public void ParseShortStat_NotAStat(string? line)
    {
        Assert.Equal((null, null, null), GitReferences.ParseShortStat(line));
    }

    [Fact]
    public void ParsePullRequests_ReadsGhJson()
    {
        var json = """
            [{"additions":120,"changedFiles":4,"deletions":30,"number":42,"title":"Add the thing"},
             {"number":7,"title":null},
             {"title":"no number"}]
            """;

        var prs = GitReferences.ParsePullRequests(json);

        Assert.Equal(2, prs.Count);
        Assert.Equal("PR #42", prs[0].DisplayName);
        Assert.Equal("4 files +120 −30", prs[0].Scope);
        Assert.Contains("gh pr diff 42", prs[0].PromptLine);
        Assert.Contains("(Add the thing)", prs[0].PromptLine);
        Assert.Equal("", prs[1].Scope);
        Assert.DoesNotContain("()", prs[1].PromptLine);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no pull requests found")]
    [InlineData("{\"number\":1}")]
    public void ParsePullRequests_NotAList(string json)
    {
        Assert.Empty(GitReferences.ParsePullRequests(json));
    }

    [Fact]
    public void Branch_NamesBothSidesAndShortensRemoteBase()
    {
        var branch = ChatGitAttachment.Branch("feature/x", "origin/main", 2, 8, 1);

        Assert.Equal("feature/x vs main", branch.DisplayName);
        Assert.Contains("`git diff origin/main...feature/x`", branch.PromptLine);
        Assert.Equal("2 files +8 −1", branch.Scope);
    }

    [Fact]
    public void Commit_IsReadByItsFullHash()
    {
        var commit = ChatGitAttachment.Commit("2ecd1a1ef474b084831a8d6a5bff02f4266a825d", "Fix it");

        Assert.Equal("Commit 2ecd1a1", commit.DisplayName);
        // Seven characters can name more than one commit in a large repository.
        Assert.Contains("`git show 2ecd1a1ef474b084831a8d6a5bff02f4266a825d`", commit.PromptLine);
    }

    [Fact]
    public void Branch_WithANameAShellWouldRun_IsReadByItsCommit()
    {
        const string tip = "1111111111111111111111111111111111111111";
        const string baseTip = "2222222222222222222222222222222222222222";
        var branch = ChatGitAttachment.Branch("x$(touch pwned);y", "origin/main", 1, 1, 0, tip, baseTip);

        Assert.Contains($"`git diff origin/main...{tip}`", branch.PromptLine);
        Assert.Contains($"`git log origin/main..{tip}`", branch.PromptLine);
        // The text still says which branch it is.
        Assert.Contains("`x$(touch pwned);y`", branch.PromptLine);
        Assert.DoesNotContain("...x$(", branch.PromptLine);
    }

    [Fact]
    public void Branch_WithoutItsCommit_IsReadAsHead()
    {
        var branch = ChatGitAttachment.Branch("a|b", "origin/main");

        Assert.Contains("`git diff origin/main...HEAD`", branch.PromptLine);
    }

    [Fact]
    public void Branch_AgainstABaseAShellWouldRun_UsesTheBaseCommit()
    {
        const string baseTip = "3333333333333333333333333333333333333333";
        var branch = ChatGitAttachment.Branch("feature/x", "origin/ma`in", 1, 1, 0, null, baseTip);

        Assert.Contains($"`git diff {baseTip}...feature/x`", branch.PromptLine);
        // A backtick in a name does not break its code span.
        Assert.Contains("``origin/ma`in``", branch.PromptLine);
    }

    [Theory]
    [InlineData("feature/x", true)]
    [InlineData("origin/main", true)]
    [InlineData("release-1.2_rc", true)]
    [InlineData("2ecd1a1ef474b084831a8d6a5bff02f4266a825d", true)]
    [InlineData("x$(id)", false)]
    [InlineData("a;b", false)]
    [InlineData("a|b", false)]
    [InlineData("a`b", false)]
    [InlineData("it's", false)]
    [InlineData("-n", false)]          // read as an option
    [InlineData("a..b", false)]        // read as a range
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSafeRef_AcceptsPlainNamesOnly(string? name, bool safe)
    {
        Assert.Equal(safe, ChatGitAttachment.IsSafeRef(name));
    }

    [Fact]
    public async Task ABranchWithShellCharactersInARealRepository_IsAttachedByCommit()
    {
        var folder = Path.Combine(Path.GetTempPath(), "vsagentic-git-ref-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Git(folder, "init", "-q", "-b", "main");
            Git(folder, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "--allow-empty", "-m", "base");
            // Git allows these in a branch name; a shell runs them.
            Git(folder, "checkout", "-q", "-b", "fix$(touch_pwned)`x`;y");
            File.WriteAllText(Path.Combine(folder, "a.txt"), "a\n");
            Git(folder, "add", "a.txt");
            Git(folder, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "change");
            var tip = Git(folder, "rev-parse", "HEAD").Trim();

            var branch = await GitReferences.GetBranchChangesAsync(folder);

            Assert.NotNull(branch);
            Assert.Equal("fix$(touch_pwned)`x`;y", branch!.Title);
            Assert.Equal("1 file +1 −0", branch.Scope);
            Assert.Contains($"`git diff main...{tip}`", branch.PromptLine);
        }
        finally
        {
            try { DeleteTree(folder); } catch (IOException) { }
        }
    }

    private static string Git(string folder, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.Arguments = string.Join(" ", Array.ConvertAll(args, a => "\"" + a.Replace("\"", "\\\"") + "\""));
        using var p = System.Diagnostics.Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException("git " + string.Join(" ", args) + ": " + error);
        return output;
    }

    // Git marks its object files read-only.
    private static void DeleteTree(string folder)
    {
        foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void SameReference_SameSourcePath()
    {
        Assert.Equal(
            ChatGitAttachment.PullRequest(42, null).SourcePath,
            ChatGitAttachment.PullRequest(42, "Title", 1, 2, 3).SourcePath);
        Assert.NotEqual(
            ChatGitAttachment.Commit("abc", "x").SourcePath,
            ChatGitAttachment.Commit("abd", "x").SourcePath);
    }

    [Fact]
    public async Task Cancelling_DoesNotStopTheProcessOnTheCancellingThread()
    {
        using var cts = new System.Threading.CancellationTokenSource();
        var run = GitReferences.RunAsync(
            "ping", Path.GetTempPath(), TimeSpan.FromSeconds(30), cts.Token, "-n", "30", "127.0.0.1");
        await Task.Delay(300);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        cts.Cancel();
        watch.Stop();

        // The UI thread cancels when the menu reopens or the chat closes;
        // stopping the process tree (taskkill) must happen elsewhere.
        Assert.False(run.IsCompleted);
        Assert.True(watch.ElapsedMilliseconds < 200, $"Cancel took {watch.ElapsedMilliseconds} ms");
        Assert.Null(await run);
    }

    [Fact]
    public async Task OutsideARepository_GivesNothing()
    {
        var folder = Path.Combine(Path.GetTempPath(), "vsagentic-no-repo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Assert.Empty(await GitReferences.GetRecentCommitsAsync(folder, 5));
            Assert.Null(await GitReferences.GetBranchChangesAsync(folder));
        }
        finally
        {
            Directory.Delete(folder);
        }
    }
}
