namespace SMMDownloader.Avalonia.Services.Thumbnails;

/// <summary>
/// Exact identity of a selected search result: the provider, the result object itself, the search
/// generation that produced it and its validated archive target. A matching level ID alone is never enough.
/// </summary>
public sealed record PreviewIdentity(string Provider, object Owner, long Generation, ArchiveTarget Target)
{
    public long LevelId => Target.LevelId;

    public bool Matches(PreviewIdentity? other) =>
        other != null &&
        ReferenceEquals(Owner, other.Owner) &&
        Generation == other.Generation &&
        string.Equals(Provider, other.Provider, StringComparison.Ordinal) &&
        Target.Equals(other.Target);

    /// <summary>Download snapshots carry no generation; the row object and its target must still match.</summary>
    public bool MatchesRow(string provider, object owner, ArchiveTarget target) =>
        ReferenceEquals(Owner, owner) && string.Equals(Provider, provider, StringComparison.Ordinal) && Target.Equals(target);

    // Records compare members by value; identity here must use the owner reference.
    public bool Equals(PreviewIdentity? other) => Matches(other);
    public override int GetHashCode() => HashCode.Combine(Provider, Generation, Target, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Owner));
}

public enum PreviewState
{
    Disabled,
    Waiting,
    Loading,
    Ready,
    ArchiveUnavailable,
    RateLimited,
    Failed,
    InvalidPackage
}

public sealed record PreviewUpdate(PreviewIdentity Identity, PreviewState State, Smm1CoursePackage? Package = null);

/// <summary>
/// Single-flight coordinator for optional preview acquisition and its one settled in-memory package.
/// Thread-safe; updates are delivered through <c>post</c> (the UI dispatcher in the app).
/// Explicit downloads always win: while one runs, no optional acquisition is started, and unrelated
/// optional work is cancelled.
/// </summary>
public sealed class CoursePreviewCoordinator : IDisposable
{
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(750);

    private readonly object _gate = new();
    private readonly PreviewPolicy _policy;
    private readonly Func<ArchiveTarget, PreviewTraffic, CancellationToken, Task<FetchResult>> _fetch;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Action<Action> _post;
    private readonly Func<bool> _isEnabled;

    private PreviewIdentity? _desired;
    private long _selectionVersion;
    private CancellationTokenSource? _debounce;
    private Acquisition? _active;
    private Settled? _settled;
    private int _downloadsRunning;
    private bool _visible = true;
    private bool _disposed;

    public CoursePreviewCoordinator(
        PreviewPolicy policy,
        Func<ArchiveTarget, PreviewTraffic, CancellationToken, Task<FetchResult>> fetch,
        Func<bool> isEnabled,
        Action<Action>? post = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _policy = policy;
        _fetch = fetch;
        _isEnabled = isEnabled;
        _post = post ?? (action => action());
        _delay = delay ?? Task.Delay;
    }

    public event Action<PreviewUpdate>? Updated;

    public PreviewPolicy Policy => _policy;

    /// <summary>Number of acquisition chains started (for diagnostics and tests).</summary>
    public int ChainsStarted { get; private set; }

    public bool HasSettledCandidate
    {
        get { lock (_gate) { return _settled != null; } }
    }

    public bool HasActiveAcquisition
    {
        get { lock (_gate) { return _active != null; } }
    }

    /// <summary>
    /// A deliberate user selection (or re-show). Returns the settled package immediately when it matches,
    /// otherwise arms the debounce. Passing null retires all selection-bound work.
    /// </summary>
    public PreviewUpdate? Select(PreviewIdentity? identity)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return null;
            }

            _selectionVersion++;
            CancelDebounce();
            _desired = identity;
            if (identity == null)
            {
                RetireLocked(keepSettled: false);
                return null;
            }

            if (_settled != null && !SettledUsable(_settled, identity))
            {
                ReplaceSettled(null);
            }

            if (_active != null && !_active.Adopted && !_active.Identity.Matches(identity))
            {
                _active.Cancel();
            }

            if (_settled != null)
            {
                return new PreviewUpdate(identity, PreviewState.Ready, _settled.Package);
            }

            if (!_isEnabled())
            {
                return new PreviewUpdate(identity, PreviewState.Disabled);
            }

            if (_active != null && _active.Identity.Matches(identity))
            {
                return new PreviewUpdate(identity, PreviewState.Loading);
            }

            ArmDebounceLocked(_selectionVersion);
            return new PreviewUpdate(identity, PreviewState.Waiting);
        }
    }

    /// <summary>Explicit retirement: new search, cleared selection, closed panel.</summary>
    public void Retire()
    {
        lock (_gate)
        {
            _selectionVersion++;
            CancelDebounce();
            _desired = null;
            RetireLocked(keepSettled: false);
        }
    }

    /// <summary>
    /// Compact/hidden presentation (e.g. another tab is shown): unsettled optional work is cancelled,
    /// a settled matching package is kept for re-expansion.
    /// </summary>
    public void SetVisible(bool visible)
    {
        lock (_gate)
        {
            if (_disposed || _visible == visible)
            {
                return;
            }

            _visible = visible;
            if (!visible)
            {
                CancelDebounce();
                if (_active is { Adopted: false })
                {
                    _active.Cancel();
                }

                return;
            }

            if (_desired != null && _settled == null)
            {
                ArmDebounceLocked(_selectionVersion);
            }
        }
    }

    /// <summary>The opt-in setting changed.</summary>
    public void EnabledChanged()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (!_isEnabled())
            {
                CancelDebounce();
                if (_active is { Adopted: false })
                {
                    _active.Cancel();
                }

                return;
            }

            if (_desired != null && _settled == null)
            {
                ArmDebounceLocked(_selectionVersion);
            }
        }
    }

    /// <summary>
    /// Called by an explicit download after its own checks. Takes exclusive ownership of the matching
    /// settled package, or adopts the matching active acquisition (selection changes can no longer cancel it).
    /// Returns null when nothing matches or the adopted work failed; the caller then uses its normal path.
    /// </summary>
    public async Task<Smm1CoursePackage?> ClaimForDownloadAsync(string provider, object owner, ArchiveTarget target)
    {
        Task<Smm1CoursePackage?> adopted;
        lock (_gate)
        {
            if (_disposed)
            {
                return null;
            }

            if (_settled != null && _settled.Identity.MatchesRow(provider, owner, target))
            {
                var settled = _settled;
                ReplaceSettled(null);
                return _policy.Now < settled.ExpiresAt && settled.Package.VerifyRawIntegrity() ? settled.Package : null;
            }

            if (_active == null || !_active.Identity.MatchesRow(provider, owner, target) || _active.IsCancelled)
            {
                return null;
            }

            _active.Adopted = true;
            adopted = _active.Completion.Task;
        }

        return await adopted.ConfigureAwait(false);
    }

    public void DownloadStarted()
    {
        lock (_gate)
        {
            _downloadsRunning++;
            CancelDebounce();
            if (_active is { Adopted: false })
            {
                _active.Cancel();
            }
        }
    }

    public void DownloadFinished()
    {
        lock (_gate)
        {
            _downloadsRunning = Math.Max(0, _downloadsRunning - 1);
            if (_downloadsRunning == 0 && _desired != null && _settled == null && !_disposed)
            {
                ArmDebounceLocked(_selectionVersion);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CancelDebounce();
            _desired = null;
            ReplaceSettled(null);
            _active?.Cancel();
        }
    }

    private bool SettledUsable(Settled settled, PreviewIdentity identity) =>
        settled.Identity.Matches(identity) && _policy.Now < settled.ExpiresAt;

    private void RetireLocked(bool keepSettled)
    {
        if (!keepSettled)
        {
            ReplaceSettled(null);
        }

        if (_active is { Adopted: false })
        {
            _active.Cancel();
        }
    }

    private void CancelDebounce()
    {
        _debounce?.Cancel();
        _debounce?.Dispose();
        _debounce = null;
    }

    private void ArmDebounceLocked(long version)
    {
        CancelDebounce();
        var cts = new CancellationTokenSource();
        _debounce = cts;
        _ = RunDebounceAsync(version, cts.Token);
    }

    private async Task RunDebounceAsync(long version, CancellationToken token)
    {
        try
        {
            await _delay(Debounce, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        PreviewUpdate? update;
        lock (_gate)
        {
            if (token.IsCancellationRequested || version != _selectionVersion)
            {
                return;
            }

            update = TryStartLocked();
        }

        Publish(update);
    }

    /// <summary>Rechecks every admission condition right before dispatch.</summary>
    private PreviewUpdate? TryStartLocked()
    {
        var identity = _desired;
        if (_disposed || identity == null || !_visible || _downloadsRunning > 0)
        {
            return null;
        }

        if (!_isEnabled())
        {
            return new PreviewUpdate(identity, PreviewState.Disabled);
        }

        if (_settled != null && SettledUsable(_settled, identity))
        {
            return new PreviewUpdate(identity, PreviewState.Ready, _settled.Package);
        }

        if (_active != null)
        {
            // Matching work keeps running; obsolete work is draining and re-evaluates on completion.
            return _active.Identity.Matches(identity) ? new PreviewUpdate(identity, PreviewState.Loading) : null;
        }

        var traffic = _policy.TryReserve(identity.LevelId, out var reason);
        if (traffic == null)
        {
            return new PreviewUpdate(identity, reason switch
            {
                PreviewSuppression.RecentlyFailed => PreviewState.ArchiveUnavailable,
                _ => PreviewState.RateLimited
            });
        }

        var acquisition = new Acquisition(identity, traffic);
        _active = acquisition;
        ChainsStarted++;
        _ = Task.Run(() => RunAcquisitionAsync(acquisition));
        return new PreviewUpdate(identity, PreviewState.Loading);
    }

    private async Task RunAcquisitionAsync(Acquisition acquisition)
    {
        Smm1CoursePackage? package = null;
        var state = PreviewState.Failed;
        var suppressCourse = false;
        try
        {
            var result = await _fetch(acquisition.Identity.Target, acquisition.Traffic, acquisition.Token).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case FetchOutcome.Captured when result.Capture != null:
                    try
                    {
                        package = Smm1CoursePackage.Validate(result.Capture.Raw, acquisition.Token);
                        state = PreviewState.Ready;
                    }
                    catch (PackageFormatException)
                    {
                        state = PreviewState.InvalidPackage;
                        suppressCourse = true;
                    }

                    break;
                case FetchOutcome.Missing:
                    state = PreviewState.ArchiveUnavailable;
                    suppressCourse = true;
                    break;
                case FetchOutcome.RateLimited:
                    state = PreviewState.RateLimited;
                    suppressCourse = true;
                    break;
                case FetchOutcome.Cancelled:
                    state = PreviewState.Waiting;
                    break;
                default:
                    state = PreviewState.Failed;
                    suppressCourse = true;
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            state = PreviewState.Waiting;
        }
        catch (Exception)
        {
            state = PreviewState.Failed;
            suppressCourse = true;
        }

        if (acquisition.IsCancelled && !acquisition.Adopted)
        {
            package = null;
            suppressCourse = false;
        }

        PreviewUpdate? update = null;
        PreviewUpdate? next = null;
        lock (_gate)
        {
            _policy.Complete(acquisition.Identity.LevelId, acquisition.Traffic, suppressCourse);
            if (ReferenceEquals(_active, acquisition))
            {
                _active = null;
            }

            if (acquisition.Adopted)
            {
                // The confirmed download owns this result; it is not published as a cache candidate.
                acquisition.Completion.TrySetResult(package);
            }
            else
            {
                acquisition.Completion.TrySetResult(null);
                if (!_disposed && acquisition.Identity.Matches(_desired) && !acquisition.IsCancelled)
                {
                    if (package != null)
                    {
                        ReplaceSettled(new Settled(acquisition.Identity, package, _policy.Now.Add(_policy.Limits.Retention)));
                    }

                    update = new PreviewUpdate(acquisition.Identity, state, package);
                }
            }

            // Obsolete work has drained: the current selection may start now.
            if (!_disposed && _desired != null && !acquisition.Identity.Matches(_desired) && _settled == null)
            {
                next = TryStartLocked();
            }

            acquisition.Dispose();
        }

        Publish(update);
        Publish(next);
    }

    /// <summary>
    /// Holds at most one settled candidate. Replacing or clearing it also cancels its expiry timer, so
    /// no timer keeps a retired package reachable.
    /// </summary>
    private void ReplaceSettled(Settled? settled)
    {
        if (_settled != null)
        {
            _settled.Expiry.Cancel();
            _settled.Expiry.Dispose();
        }

        _settled = settled;
        if (settled != null)
        {
            _ = ExpireLaterAsync(new WeakReference<Settled>(settled), settled.Expiry.Token);
        }
    }

    private async Task ExpireLaterAsync(WeakReference<Settled> reference, CancellationToken token)
    {
        try
        {
            await _delay(_policy.Limits.Retention, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        lock (_gate)
        {
            if (reference.TryGetTarget(out var settled) && ReferenceEquals(_settled, settled))
            {
                ReplaceSettled(null);
            }
        }
    }

    private void Publish(PreviewUpdate? update)
    {
        if (update == null)
        {
            return;
        }

        _post(() =>
        {
            bool current;
            lock (_gate)
            {
                current = !_disposed && update.Identity.Matches(_desired);
            }

            if (current)
            {
                Updated?.Invoke(update);
            }
        });
    }

    private sealed record Settled(PreviewIdentity Identity, Smm1CoursePackage Package, DateTimeOffset ExpiresAt)
    {
        public CancellationTokenSource Expiry { get; } = new();
    }

    private sealed class Acquisition(PreviewIdentity identity, PreviewTraffic traffic) : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private bool _disposed;

        public PreviewIdentity Identity { get; } = identity;
        public PreviewTraffic Traffic { get; } = traffic;
        public TaskCompletionSource<Smm1CoursePackage?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Adopted { get; set; }
        public bool IsCancelled { get; private set; }
        public CancellationToken Token => _cts.Token;

        public void Cancel()
        {
            if (IsCancelled || _disposed)
            {
                return;
            }

            IsCancelled = true;
            _cts.Cancel();
        }

        public void Dispose()
        {
            _disposed = true;
            _cts.Dispose();
        }
    }
}
