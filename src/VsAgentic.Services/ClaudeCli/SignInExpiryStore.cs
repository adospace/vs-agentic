using System;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace VsAgentic.Services.ClaudeCli;

/// <summary>
/// When the stored claude.ai sign-in ends, shared by every session, and whether
/// the user has dismissed the warning about it.
///
/// Claude Code reports the date in every <c>result</c> as
/// <c>credential_expires_at</c> (measured on 2.1.358). The date is the server's
/// or a 30-day estimate, and the sign-in can end up to 3 days earlier. The
/// field is missing with an API key, another provider, an older CLI, or a date
/// the CLI does not know.
///
/// The dismissal is saved, so a new Visual Studio does not repeat the warning.
/// </summary>
public sealed class SignInExpiryStore
{
    /// <summary>
    /// The first warning. Early enough that the sign-in still works when it
    /// comes, even if it ends 3 days before the reported date.
    /// </summary>
    public static readonly TimeSpan FirstWarning = TimeSpan.FromDays(7);

    /// <summary>The second warning, for a user who dismissed the first.</summary>
    public static readonly TimeSpan LastWarning = TimeSpan.FromDays(3);

    // The CLI repeats the same date until the user signs in again. The margin
    // is for a date it computes anew.
    private static readonly TimeSpan SameSignIn = TimeSpan.FromDays(1);

    private static readonly Lazy<SignInExpiryStore> LazyShared = new(() => new SignInExpiryStore(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VsAgentic", "sign-in-warning.json")));

    /// <summary>Process-wide instance: each session has its own DI container.</summary>
    public static SignInExpiryStore Shared => LazyShared.Value;

    private readonly string? _path;
    private readonly object _gate = new();
    private DateTimeOffset? _expiresAt;
    private DateTimeOffset? _dismissedExpiry;
    private int _dismissedStage;
    private bool _loaded;
    private bool _signingIn;

    /// <param name="path">File that keeps the dismissal, or null for memory only.</param>
    public SignInExpiryStore(string? path = null)
    {
        _path = path;
    }

    /// <summary>Raised after a result, a dismissal or a sign-in, on the calling thread.</summary>
    public event Action? Changed;

    /// <summary>
    /// Raised after the user went through the sign-in window. Running CLI
    /// processes started with the old sign-in.
    /// </summary>
    public event Action? SignInRan;

    /// <summary>Reads the date from a <c>result</c> event.</summary>
    public void ApplyResult(JsonElement result)
    {
        DateTimeOffset? expiresAt =
            result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("credential_expires_at", out var p)
            && p.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(p.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var value)
                ? value
                : null;

        lock (_gate)
        {
            if (expiresAt is null && _expiresAt is null) return;
            _expiresAt = expiresAt;
        }
        Changed?.Invoke();
    }

    /// <summary>The date to warn about now, or null.</summary>
    public DateTimeOffset? DueWarning(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_expiresAt is not { } expiresAt) return null;
            var stage = Stage(expiresAt, now);
            if (stage == 0) return null;

            LoadLocked();
            var dismissed = _dismissedExpiry is { } d
                            && (d - expiresAt).Duration() < SameSignIn
                            && stage <= _dismissedStage;
            return dismissed ? null : expiresAt;
        }
    }

    /// <summary>Hides the current warning, until the next stage of the same sign-in.</summary>
    public void Dismiss(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_expiresAt is not { } expiresAt) return;
            SetDismissedLocked(expiresAt, Stage(expiresAt, now));
        }
        Changed?.Invoke();
    }

    /// <summary>True while the sign-in window is open, whichever chat opened it.</summary>
    public bool IsSigningIn
    {
        get { lock (_gate) return _signingIn; }
    }

    /// <summary>
    /// Call before the sign-in window opens, and <see cref="SignInEnded"/> after
    /// it closes. False when another chat has it open.
    /// </summary>
    public bool TryBeginSignIn()
    {
        lock (_gate)
        {
            if (_signingIn) return false;
            _signingIn = true;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// The sign-in window closed. After a success the old date is settled: a
    /// chat whose CLI still reports it does not bring the warning back. Without
    /// one the warning stays; a window closed with the × reports a failure even
    /// when the sign-in was done, and the next result then brings the new date.
    /// </summary>
    public void SignInEnded(bool succeeded)
    {
        lock (_gate)
        {
            _signingIn = false;
            if (succeeded)
            {
                if (_expiresAt is { } old) SetDismissedLocked(old, 2);
                _expiresAt = null;
            }
        }
        SignInRan?.Invoke();
        Changed?.Invoke();
    }

    private static int Stage(DateTimeOffset expiresAt, DateTimeOffset now)
    {
        var left = expiresAt - now;
        return left <= LastWarning ? 2 : left <= FirstWarning ? 1 : 0;
    }

    private void SetDismissedLocked(DateTimeOffset expiresAt, int stage)
    {
        _loaded = true;
        _dismissedExpiry = expiresAt;
        _dismissedStage = stage;
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(new Saved
            {
                ExpiresAt = expiresAt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                Stage = stage,
            }));
        }
        catch (Exception)
        {
            // The dismissal still holds in memory for this Visual Studio.
        }
    }

    private void LoadLocked()
    {
        if (_loaded) return;
        _loaded = true;
        if (_path is null) return;
        try
        {
            if (!File.Exists(_path)) return;
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_path));
            if (saved is null || !DateTimeOffset.TryParse(saved.ExpiresAt, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var date))
                return;
            _dismissedExpiry = date;
            _dismissedStage = saved.Stage;
        }
        catch (Exception)
        {
            // A broken file costs one repeated warning.
        }
    }

    private sealed class Saved
    {
        public string? ExpiresAt { get; set; }
        public int Stage { get; set; }
    }
}
