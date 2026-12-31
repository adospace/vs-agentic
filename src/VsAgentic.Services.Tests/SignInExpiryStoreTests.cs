using System;
using System.IO;
using System.Text.Json;
using VsAgentic.Services.ClaudeCli;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>The warning before the stored sign-in ends.</summary>
public sealed class SignInExpiryStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vsagentic-sign-in-" + Guid.NewGuid().ToString("N"));
    private string PathName => Path.Combine(_dir, "sign-in-warning.json");

    private static readonly DateTimeOffset End = new(2030, 5, 20, 12, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (Exception) { }
    }

    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static JsonElement Result(DateTimeOffset end) =>
        Json($$"""{ "type": "result", "credential_expires_at": "{{end.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffZ}}" }""");

    private static SignInExpiryStore Store(string? path = null)
    {
        var store = new SignInExpiryStore(path);
        store.ApplyResult(Result(End));
        return store;
    }

    [Theory]
    [InlineData(-8, false)]
    [InlineData(-7, true)]
    [InlineData(-1, true)]
    [InlineData(1, true)]
    public void WarnsFromAWeekBefore(int days, bool due) =>
        Assert.Equal(due ? End : null, Store().DueWarning(End.AddDays(days)));

    [Theory]
    [InlineData("""{ "type": "result" }""")]
    [InlineData("""{ "type": "result", "credential_expires_at": null }""")]
    [InlineData("""{ "type": "result", "credential_expires_at": "soon" }""")]
    public void NoWarningWithoutADate(string result)
    {
        var store = Store();
        store.ApplyResult(Json(result));
        Assert.Null(store.DueWarning(End));
    }

    [Fact]
    public void DismissedWarningComesBackOnceNearTheEnd()
    {
        var store = Store();
        store.Dismiss(End.AddDays(-6));
        Assert.Null(store.DueWarning(End.AddDays(-4)));
        Assert.Equal(End, store.DueWarning(End.AddDays(-3)));

        store.Dismiss(End.AddDays(-3));
        store.ApplyResult(Result(End));
        Assert.Null(store.DueWarning(End.AddDays(-1)));
    }

    [Fact]
    public void DismissalSurvivesARestart()
    {
        Store(PathName).Dismiss(End.AddDays(-6));
        var restarted = Store(PathName);
        Assert.Null(restarted.DueWarning(End.AddDays(-5)));
        Assert.Equal(End, restarted.DueWarning(End.AddDays(-2)));
    }

    [Fact]
    public void DismissalDoesNotCoverTheNextSignIn()
    {
        var store = Store();
        store.Dismiss(End.AddDays(-2));
        var next = End.AddDays(28);
        store.ApplyResult(Result(next));
        Assert.Equal(next, store.DueWarning(next.AddDays(-6)));
    }

    [Fact]
    public void AfterSigningInAnOldDateDoesNotWarnAgain()
    {
        var store = Store();
        var ran = 0;
        store.SignInRan += () => ran++;
        store.SignInEnded(succeeded: true);
        Assert.Equal(1, ran);

        store.ApplyResult(Result(End));
        Assert.Null(store.DueWarning(End.AddDays(-1)));
    }

    [Fact]
    public void OnlyOneSignInIsOpenAtATime()
    {
        var store = Store();
        var changed = 0;
        store.Changed += () => changed++;

        Assert.True(store.TryBeginSignIn());
        Assert.True(store.IsSigningIn);
        Assert.Equal(1, changed);
        Assert.False(store.TryBeginSignIn());
        Assert.Equal(1, changed);

        store.SignInEnded(succeeded: false);
        Assert.False(store.IsSigningIn);
        Assert.True(store.TryBeginSignIn());
    }

    [Fact]
    public void AfterAFailedSignInTheWarningStays()
    {
        var store = Store();
        var ran = 0;
        store.SignInRan += () => ran++;
        store.SignInEnded(succeeded: false);
        Assert.Equal(1, ran);
        Assert.Equal(End, store.DueWarning(End.AddDays(-1)));
    }

    [Fact]
    public void BrokenFileDoesNotHideTheWarning()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(PathName, "{ not json");
        Assert.Equal(End, Store(PathName).DueWarning(End.AddDays(-1)));
    }
}
