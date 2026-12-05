namespace VsAgentic.Services.Services;

/// <summary>One reading of a repository's conflicts, for every chat in it.</summary>
public sealed class GitConflictReading
{
    public GitConflictReading(GitConflictState? state, Exception? error)
    {
        State = state;
        Error = error;
    }

    /// <summary>The conflicts; null when there are none, or when <see cref="Error"/> is set.</summary>
    public GitConflictState? State { get; }

    /// <summary>
    /// Why git could not be read this time (a timeout, a failed command). Not a
    /// sign that the conflicts are gone: the reader keeps what it shows.
    /// </summary>
    public Exception? Error { get; }
}

/// <summary>
/// Watches the Git folder of a repository once, however many chats are open
/// in it, and reads the conflicts once per change for all of them. The first
/// chat in a repository starts the watch; the last one to leave ends it.
/// </summary>
public static class GitConflictWatch
{
    // Git rewrites several files in a row; one reading after the last is enough.
    private static readonly TimeSpan ReadDelay = TimeSpan.FromMilliseconds(500);

    // The files in the Git folder that change when conflicts come or go.
    private static readonly string[] TriggerNames =
    {
        "index", "HEAD", "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "REBASE_HEAD", "rebase-merge", "rebase-apply",
    };

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Repository> Watched = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The repositories watched now. For tests.</summary>
    public static int WatchedCount
    {
        get { lock (Gate) return Watched.Count; }
    }

    /// <summary>
    /// Starts receiving readings for the repository that holds
    /// <paramref name="folder"/>: the last reading at once when there is one,
    /// then one after every change. Null when the folder is in no repository.
    /// Readings arrive on a pool thread.
    /// </summary>
    public static async Task<Subscription?> SubscribeAsync(
        string folder, Action<GitConflictReading> onReading, CancellationToken ct = default)
    {
        var repo = await GitConflicts.FindRepositoryAsync(folder, ct).ConfigureAwait(false);
        if (repo is null) return null;
        ct.ThrowIfCancellationRequested();

        var (root, gitDir) = repo.Value;
        Repository watched;
        Subscription subscription;
        lock (Gate)
        {
            if (!Watched.TryGetValue(gitDir, out watched!))
            {
                watched = new Repository(root, gitDir);
                Watched[gitDir] = watched;
            }
            subscription = watched.Add(onReading);
        }

        if (watched.Last is { } last) subscription.Deliver(last);
        else watched.Schedule(TimeSpan.Zero);
        return subscription;
    }

    private static void Remove(Repository repo)
    {
        lock (Gate)
        {
            if (!repo.IsEmpty) return;
            if (Watched.TryGetValue(repo.GitDir, out var current) && ReferenceEquals(current, repo))
                Watched.Remove(repo.GitDir);
        }
        repo.Close();
    }

    /// <summary>One chat's place in a watch. Dispose to leave it.</summary>
    public sealed class Subscription : IDisposable
    {
        private readonly Repository _repo;
        private readonly Action<GitConflictReading> _onReading;
        private int _disposed;

        internal Subscription(Repository repo, Action<GitConflictReading> onReading)
        {
            _repo = repo;
            _onReading = onReading;
        }

        /// <summary>The repository's root folder.</summary>
        public string RepositoryRoot => _repo.Root;

        /// <summary>
        /// Asks for a new reading soon, for every chat in the repository: after
        /// this chat staged files, or when it comes into view.
        /// </summary>
        public void Refresh() => _repo.Schedule(ReadDelay);

        internal void Deliver(GitConflictReading reading)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            try { _onReading(reading); } catch { /* the chat's problem */ }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (Gate) _repo.RemoveSubscription(this);
            Remove(_repo);
        }
    }

    internal sealed class Repository
    {
        private readonly List<Subscription> _subscriptions = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly Timer _timer;
        private readonly FileSystemWatcher? _watcher;
        private int _version;

        public Repository(string root, string gitDir)
        {
            Root = root;
            GitDir = gitDir;
            _timer = new Timer(_ => _ = ReadAsync(), null, Timeout.Infinite, Timeout.Infinite);
            try
            {
                var watcher = new FileSystemWatcher(gitDir)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                };
                watcher.Changed += OnChanged;
                watcher.Created += OnChanged;
                watcher.Deleted += OnChanged;
                watcher.Renamed += OnChanged;
                watcher.Error += (_, _) => Schedule(ReadDelay);
                watcher.EnableRaisingEvents = true;
                _watcher = watcher;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                // No watch: readings still come when a chat asks (Refresh).
            }
        }

        public string Root { get; }
        public string GitDir { get; }

        /// <summary>The last reading delivered; a chat that joins gets it at once.</summary>
        public GitConflictReading? Last { get; private set; }

        // Under Gate.
        public bool IsEmpty => _subscriptions.Count == 0;

        // Under Gate.
        public Subscription Add(Action<GitConflictReading> onReading)
        {
            var subscription = new Subscription(this, onReading);
            _subscriptions.Add(subscription);
            return subscription;
        }

        // Under Gate.
        public void RemoveSubscription(Subscription subscription) => _subscriptions.Remove(subscription);

        private void OnChanged(object sender, FileSystemEventArgs e)
        {
            foreach (var name in TriggerNames)
            {
                if (string.Equals(e.Name, name, StringComparison.Ordinal))
                {
                    Schedule(ReadDelay);
                    return;
                }
            }
        }

        /// <summary>Reads again after <paramref name="delay"/>; later calls move it.</summary>
        public void Schedule(TimeSpan delay)
        {
            try { _timer.Change(delay, Timeout.InfiniteTimeSpan); }
            catch (ObjectDisposedException) { }
        }

        private async Task ReadAsync()
        {
            var version = Interlocked.Increment(ref _version);
            GitConflictReading reading;
            try
            {
                reading = new GitConflictReading(await GitConflicts.ReadAsync(Root, _cts.Token).ConfigureAwait(false), null);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                reading = new GitConflictReading(null, ex);
            }

            // A later reading has started; it decides.
            if (version != Volatile.Read(ref _version) || _cts.IsCancellationRequested) return;

            Subscription[] subscriptions;
            lock (Gate)
            {
                // A failed reading is not kept: a chat that joins should not
                // start from it, but read again.
                if (reading.Error is null) Last = reading;
                subscriptions = _subscriptions.ToArray();
            }
            foreach (var subscription in subscriptions) subscription.Deliver(reading);
        }

        public void Close()
        {
            try { _cts.Cancel(); } catch { }
            try { _watcher?.Dispose(); } catch { }
            try { _timer.Dispose(); } catch { }
        }
    }
}
