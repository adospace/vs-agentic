using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// One watch per repository, however many chats are open in it. With a real
/// git, in a temporary repository; skipped silently when git is not on the PATH.
/// </summary>
public sealed class GitConflictWatchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vsagentic-watch-" + Guid.NewGuid().ToString("N"));

    public GitConflictWatchTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task TwoChatsInOneRepository_ShareOneWatch_AndBothSeeTheConflict()
    {
        if (!Git("init", "-q", "-b", "main")) return;
        Git("config", "user.name", "Test");
        Git("config", "user.email", "test@example.invalid");
        Git("config", "core.autocrlf", "false");
        Directory.CreateDirectory(Path.Combine(_root, "sub"));
        Write("sub/a.txt", "one\n");
        Git("add", ".");
        Git("commit", "-q", "-m", "base");

        var before = GitConflictWatch.WatchedCount;
        var first = new ConcurrentQueue<GitConflictReading>();
        var second = new ConcurrentQueue<GitConflictReading>();

        // One chat at the root, one in a subfolder of the same repository.
        using var a = await GitConflictWatch.SubscribeAsync(_root, first.Enqueue);
        var b = await GitConflictWatch.SubscribeAsync(Path.Combine(_root, "sub"), second.Enqueue);
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.Equal(before + 1, GitConflictWatch.WatchedCount);

        // Both get the first reading: no conflicts.
        Assert.True(await Until(() => first.Any() && second.Any()));
        Assert.Null(first.Last().State);

        // A merge stops on a conflict; the watch reads it once for both.
        Git("checkout", "-q", "-b", "feature/x");
        Write("sub/a.txt", "feature\n");
        Git("commit", "-q", "-am", "feature");
        Git("checkout", "-q", "main");
        Write("sub/a.txt", "main\n");
        Git("commit", "-q", "-am", "main");
        Git("merge", "feature/x");

        Assert.True(await Until(() => first.Any(r => r.State is not null) && second.Any(r => r.State is not null)));
        Assert.Equal("sub/a.txt", second.Last(r => r.State is not null).State!.Files.Single().Path);

        // The second chat closes: the watch stays for the first.
        b!.Dispose();
        Assert.Equal(before + 1, GitConflictWatch.WatchedCount);

        // A chat that joins now gets the last reading at once.
        var third = new ConcurrentQueue<GitConflictReading>();
        using (var c = await GitConflictWatch.SubscribeAsync(_root, third.Enqueue))
        {
            Assert.True(third.TryPeek(out var joined));
            Assert.NotNull(joined!.State);
        }

        a!.Dispose();
        Assert.Equal(before, GitConflictWatch.WatchedCount);
        Git("merge", "--abort");
    }

    [Fact]
    public async Task AFolderInNoRepository_HasNoWatch()
    {
        Assert.Null(await GitConflictWatch.SubscribeAsync(_root, _ => { }));
    }

    private static async Task<bool> Until(Func<bool> condition)
    {
        for (var i = 0; i < 100; i++)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }
        return condition();
    }

    private void Write(string path, string text) =>
        File.WriteAllText(Path.Combine(_root, path), text, new UTF8Encoding(false));

    private bool Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git", string.Join(" ", args))
        {
            WorkingDirectory = _root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        try
        {
            using var p = Process.Start(psi)!;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
