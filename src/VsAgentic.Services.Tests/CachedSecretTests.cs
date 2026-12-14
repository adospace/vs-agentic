using System.Collections.Generic;
using VsAgentic.Services.Dictation;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The dictation key on the Options page: saving the page must not delete a
/// stored key that nobody read, and a failed read must not be saved back.
/// </summary>
public class CachedSecretTests
{
    private sealed class Store
    {
        public string? Stored = "sk-stored";
        public bool Fails;
        public readonly List<string> Writes = new();
        public int Reads;

        public CachedSecret Secret() => new(
            () => { Reads++; return Fails ? null : Stored; },
            value => { Writes.Add(value); Stored = value; });
    }

    [Fact]
    public void Saving_before_the_key_was_read_leaves_the_stored_key()
    {
        var store = new Store();
        var secret = store.Secret();

        secret.Save();

        Assert.Empty(store.Writes);
        Assert.Equal("sk-stored", store.Stored);
    }

    [Fact]
    public void Saving_after_a_reload_leaves_the_stored_key()
    {
        // The page reloads its settings (Cancel, or VS starting) and is saved
        // again before the grid shows the key.
        var store = new Store();
        var secret = store.Secret();
        Assert.Equal("sk-stored", secret.Value);

        secret.Forget();
        secret.Save();

        Assert.Empty(store.Writes);
    }

    [Fact]
    public void A_failed_read_is_not_saved_back()
    {
        var store = new Store { Fails = true };
        var secret = store.Secret();

        Assert.Equal("", secret.Value);
        secret.Save();

        Assert.Empty(store.Writes);
        Assert.Equal("sk-stored", store.Stored);
    }

    [Fact]
    public void A_failed_read_is_tried_again()
    {
        var store = new Store { Fails = true };
        var secret = store.Secret();
        Assert.Equal("", secret.Value);

        store.Fails = false;

        Assert.Equal("sk-stored", secret.Value);
        Assert.Equal(2, store.Reads);
    }

    [Fact]
    public void A_typed_key_is_saved_trimmed()
    {
        var store = new Store();
        var secret = store.Secret();

        secret.Value = "  sk-new  ";
        secret.Save();

        Assert.Equal(new[] { "sk-new" }, store.Writes);
    }

    [Fact]
    public void Clearing_the_key_saves_empty_which_deletes_it()
    {
        var store = new Store();
        var secret = store.Secret();

        secret.Value = "";
        secret.Save();

        Assert.Equal(new[] { "" }, store.Writes);
    }

    [Fact]
    public void A_key_that_was_read_is_saved_unchanged()
    {
        var store = new Store();
        var secret = store.Secret();
        _ = secret.Value;

        secret.Save();

        Assert.Equal(new[] { "sk-stored" }, store.Writes);
    }
}
