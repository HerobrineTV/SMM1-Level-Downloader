namespace SMMDownloader.LocalServer.Courses;

/// <summary>
/// Decides which courses the game sees. Lists (100 Mario, Course World) only show courses whose file is
/// already cached, because every new file costs one archive request and the budget is 10 per minute.
/// A background task keeps a pool per 100 Mario difficulty filled; a course ID search fetches on demand.
/// </summary>
public sealed class CourseCatalog : IDisposable
{
    private readonly LevelApi _api;
    private readonly WaybackCourseFetcher _wayback;
    private readonly SourceLog _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, Lazy<Task<CourseEntry?>>> _inFlight = new();
    private readonly object _highlightGate = new();
    private List<long> _highlights = [];
    private Task? _filler;

    internal CourseCatalog(LevelApi api, WaybackCourseFetcher wayback, CourseStore store, MiiStore miis, SourceLog log)
    {
        _api = api;
        _wayback = wayback;
        Store = store;
        Miis = miis;
        _log = log;
    }

    public CourseStore Store { get; }
    public MiiStore Miis { get; }

    /// <summary>Courses kept ready per 100 Mario difficulty; past that, preloading picks from the whole database.</summary>
    public int PoolTarget { get; init; } = 30;

    /// <summary>Background preloading fetches at most one course per interval (3 per minute).</summary>
    public TimeSpan PreloadInterval { get; init; } = TimeSpan.FromSeconds(20);

    // When each course was last put in a console list: lists prefer courses the console has not seen yet,
    // so newly preloaded courses from the database show up on the next refresh.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, DateTime> _shown = new();

    private List<CourseEntry> Rotate(IEnumerable<CourseEntry> entries, int count)
    {
        var picked = Shuffle(entries)
            .OrderBy(e => _shown.TryGetValue(e.Id, out var at) ? at : DateTime.MinValue)
            .Take(count)
            .ToList();
        var now = DateTime.UtcNow;
        foreach (var e in picked) _shown[e.Id] = now;
        return picked;
    }

    /// <summary>Background fetching stops at this many cached courses.</summary>
    public int MaxCached { get; init; } = 2000;

    /// <summary>Optional source for course files the app already has (its download library), tried before the archive.</summary>
    public Func<long, CancellationToken, Task<byte[]?>>? LocalFiles { get; set; }

    /// <summary>False: only cached courses, no requests to the API or the archive.</summary>
    public bool Fetching { get; init; } = true;

    public void Start()
    {
        Store.Load(_log.Warn);
        foreach (var entry in Store.All) RegisterMiis(entry.Level);
        _log.Info($"{Store.Count} courses in the cache");
        if (Fetching) _filler ??= Task.Run(() => FillLoop(_stop.Token));
    }

    /// <summary>
    /// A course by id; unknown ones are looked up and fetched when <paramref name="fetch"/> is set.
    /// The Wayback Machine is only asked with <paramref name="archive"/>: when the player asked for exactly
    /// this course (course ID search, "show in game"). Everything else uses local files and database data.
    /// </summary>
    public async Task<CourseEntry?> GetAsync(long id, bool fetch, CancellationToken token, bool archive = false)
    {
        if (Store.Get(id) is { } cached) return cached;
        if (!fetch || !Fetching || id <= 0) return null;
        var level = await _api.GetLevelAsync(id, token);
        if (level == null || level.Id != id) return null;
        return await FetchAsync(level, priority: true, token, archive);
    }

    /// <summary>The list the app pushed with "show in game"; shown first in Course World highlights.</summary>
    public void SetHighlights(IEnumerable<long> ids)
    {
        var list = ids.Distinct().Take(50).ToList();
        lock (_highlightGate) _highlights = list;
        _ = Task.Run(async () =>
        {
            foreach (var id in list)
            {
                try { await GetAsync(id, Fetching, _stop.Token, archive: true); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { _log.Warn($"highlight {id}: {ex.Message}"); }
            }
        });
    }

    /// <summary>
    /// Random courses of one 100 Mario difficulty. While that pool is still small, the closest difficulties fill
    /// the list: the game reports "service unavailable" when it gets fewer courses than a run needs.
    /// </summary>
    public List<CourseEntry> RandomByDifficulty(int difficulty, int count, int minimum = 16)
    {
        var list = Shuffle(Playable.Where(e => e.Level.Difficulty == difficulty)).Take(count).ToList();
        for (var distance = 1; list.Count < Math.Min(minimum, count) && distance <= 3; distance++)
        {
            foreach (var other in new[] { difficulty - distance, difficulty + distance })
            {
                if (other is < 0 or > 3) continue;
                list.AddRange(Shuffle(Playable.Where(e => e.Level.Difficulty == other)).Take(Math.Min(minimum, count) - list.Count));
            }
        }
        return list;
    }

    public List<CourseEntry> RandomMixed(int count) => Rotate(Playable, count);

    /// <summary>How long a console list request waits for courses that are not cached yet.</summary>
    /// <summary>Only courses saved before this day go to the console (game without updates); null for all.</summary>
    public DateTime? LatestCourseDate { get; init; }

    /// <summary>Whether the console's game version can load the course.</summary>
    public bool IsPlayable(CourseEntry entry) =>
        LatestCourseDate is not { } latest || entry.Package.CreatedAt is { } created && created < latest;

    // Uploaded after the cut-off means saved after it too: such levels are not downloaded at all.
    private bool MayBePlayable(ApiLevel level) =>
        LatestCourseDate is not { } latest || level.UploadTime is not { } uploaded || uploaded < latest;

    private IEnumerable<CourseEntry> Playable => Store.All.Where(IsPlayable);

    public TimeSpan FreshWait { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Random levels from the database that are not cached yet, downloaded for a console list request.
    /// Only levels whose course data the database stores (built here, no archive download). Builds that do not finish
    /// within <see cref="FreshWait"/> keep running and land in the cache for later lists.
    /// </summary>
    public async Task<List<CourseEntry>> FreshAsync(int? difficulty, int count, CancellationToken token)
    {
        if (!Fetching || count <= 0) return [];
        var fresh = new System.Collections.Concurrent.ConcurrentQueue<CourseEntry>();
        var work = Task.Run(async () =>
        {
            try
            {
                var filter = difficulty is { } d ? LevelFilter.ForDifficulty(d) : new LevelFilter(MinClears: 0);
                filter = filter with { UploadTo = LatestCourseDate?.AddDays(-1) };
                // only levels whose course data the database has: building them costs no archive request
                var levels = await _api.RandomLevelsAsync(filter with { HasCourseFile = true }, Math.Min(20, count * 2), _stop.Token);

                var fetches = levels
                    .Where(l => Store.Get(l.Id) == null && MayBePlayable(l) && (difficulty == null || l.Difficulty == difficulty))
                    .DistinctBy(l => l.Id)
                    .Take(count)
                    .Select(async l =>
                    {
                        if (await FetchAsync(l, priority: true, _stop.Token) is { } entry && IsPlayable(entry)) fresh.Enqueue(entry);
                    });
                await Task.WhenAll(fetches);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
            {
                _log.Debug($"new courses for a list: {ex.Message}");
            }
        });

        // The whole lookup is bounded: the console gives up on a request after a few seconds.
        await Task.WhenAny(work, Task.Delay(FreshWait, token));
        var list = fresh.ToList();
        _log.Info($"console list: {list.Count} new course(s){(work.IsCompleted ? "" : ", more still loading")}");
        return list;
    }

    /// <summary>New courses first, then cached ones, without duplicates.</summary>
    public static List<CourseEntry> Merge(List<CourseEntry> fresh, IEnumerable<CourseEntry> cached, int count) =>
        fresh.Concat(cached).DistinctBy(e => e.Id).Take(count).ToList();

    /// <summary>How many of the current highlights the app pushed ("show in game") and are cached.</summary>
    public int PushedHighlightCount
    {
        get
        {
            List<long> pushed;
            lock (_highlightGate) pushed = _highlights;
            return pushed.Count(id => Store.Get(id) is { } e && IsPlayable(e));
        }
    }

    public List<CourseEntry> Highlights(int count)
    {
        List<long> pushed;
        lock (_highlightGate) pushed = _highlights;
        var list = pushed.Select(Store.Get).OfType<CourseEntry>().Where(IsPlayable).ToList();
        if (list.Count < count) list.AddRange(Rotate(Playable.Where(e => !pushed.Contains(e.Id)), count - list.Count));
        return list.Take(count).ToList();
    }

    /// <summary>The player's own NNID, for "your uploaded courses" (see <see cref="LocalServerOptions.OwnNnid"/>).</summary>
    public string? OwnNnid { get; init; }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, List<ApiLevel> Levels)> _makerLevels = new();

    /// <summary>
    /// Courses uploaded by one maker, by player id or NNID. Cached ones come at once; the others are
    /// downloaded, and those that are not done within <see cref="FreshWait"/> show up the next time.
    /// </summary>
    public async Task<List<CourseEntry>> ByMakerAsync(ulong pid, string? nnid, int count, CancellationToken token)
    {
        bool Mine(ApiLevel l) => nnid != null
            ? string.Equals(l.Creator, nnid, StringComparison.OrdinalIgnoreCase)
            : (ulong)l.CreatorPid == pid;
        var cached = Store.All.Where(e => Mine(e.Level) && IsPlayable(e)).ToList();
        if (!Fetching) return cached.Take(count).ToList();

        var key = nnid != null ? "n:" + nnid.ToLowerInvariant() : "p:" + pid;
        List<ApiLevel> levels;
        if (_makerLevels.TryGetValue(key, out var known) && DateTime.UtcNow - known.At < TimeSpan.FromMinutes(10))
        {
            levels = known.Levels;
        }
        else
        {
            try
            {
                levels = nnid != null
                    ? await _api.SearchAsync(nnid, "creator", 1, token)
                    : await _api.SearchAsync(pid.ToString(System.Globalization.CultureInfo.InvariantCulture), "creatorid", 1, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.Warn($"courses of maker {nnid ?? pid.ToString()}: {ex.Message}");
                levels = [];
            }
            levels = levels.Where(Mine).ToList();
            _makerLevels[key] = (DateTime.UtcNow, levels);
            _log.Info($"maker {nnid ?? pid.ToString()}: {levels.Count} uploaded course(s) in the database");
        }

        var missing = levels.Where(l => Store.Get(l.Id) == null && MayBePlayable(l)).Take(count).ToList();
        if (missing.Count > 0)
        {
            var downloads = missing.Select(l => FetchAsync(l, priority: true, _stop.Token)).ToList();
            await Task.WhenAny(Task.WhenAll(downloads), Task.Delay(FreshWait, token));
        }
        var order = levels.Select((l, i) => (l.Id, i)).ToDictionary(x => x.Id, x => x.i);
        return levels.Select(l => Store.Get(l.Id)).OfType<CourseEntry>().Where(IsPlayable)
            .Concat(cached).DistinctBy(e => e.Id)
            .OrderBy(e => order.GetValueOrDefault(e.Id, int.MaxValue))
            .Take(count).ToList();
    }

    public List<CourseEntry> NewArrivals(int count) =>
        Playable.OrderByDescending(e => e.Level.UploadTime ?? DateTime.MinValue).Take(count).ToList();

    public List<CourseEntry> StarRanking(int count) =>
        Playable.OrderByDescending(e => e.Level.Stars).Take(count).ToList();

    /// <summary>Fetches a course file once even if several requests ask for it; a console request does not wait for background work.</summary>
    private Task<CourseEntry?> FetchAsync(ApiLevel level, bool priority, CancellationToken token, bool archive = false)
    {
        var lazy = _inFlight.GetOrAdd(level.Id, _ => new Lazy<Task<CourseEntry?>>(() => FetchOnceAsync(level, priority, token, archive)));
        return lazy.Value;
    }

    private async Task<CourseEntry?> FetchOnceAsync(ApiLevel level, bool priority, CancellationToken token, bool archive)
    {
        try
        {
            if (Store.Get(level.Id) is { } cached) return cached;
            byte[]? file = null;
            if (LocalFiles != null)
            {
                try { file = await LocalFiles(level.Id, token); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.Warn($"local file for {level.Id}: {ex.Message}"); }
            }
            file ??= await FromApiAsync(level, token);
            // the archive only for a course the player asked for by itself; lists use database data only
            if (file == null && archive) file = await _wayback.FetchAsync(level.Id, level.Url, priority, token);
            if (file == null)
            {
                _log.Debug(archive ? $"no archived file for course {level.Id}" : $"course {level.Id} has no course data in the database yet");
                return null;
            }
            var entry = Store.Add(level, file);
            RegisterMiis(level);
            _log.Info($"cached course {level.Id} \"{level.Name}\" by {level.Creator}");
            return entry;
        }
        catch (InvalidDataException ex)
        {
            _log.Warn($"course {level.Id} is not a valid course file: {ex.Message}");
            return null;
        }
        finally
        {
            _inFlight.TryRemove(level.Id, out _);
        }
    }

    /// <summary>
    /// Thumbnails for a course built from database data: the app's cached originals, or pictures it renders
    /// from the course. Null: only original course files are used.
    /// </summary>
    public Func<ApiLevel, byte[], CancellationToken, Task<CourseThumbnails?>>? Thumbnails { get; set; }

    /// <summary>
    /// The database stores the course data (main and sub area) of many levels: the course file is built
    /// from it, so no archive download is needed. Without stored sub area data only courses whose pipes do
    /// not lead into a sub area are built, with an empty one.
    /// </summary>
    private async Task<byte[]?> FromApiAsync(ApiLevel level, CancellationToken token)
    {
        if (Thumbnails == null) return null;
        try
        {
            var mainAsh = Base64(level, "course_data_ash");
            if (mainAsh == null) return null;
            var main = CourseBuilder.DecodeMain(mainAsh);
            if (main == null) return null;

            // Lists and searches carry only the main area; the sub area comes from the level itself.
            var subAsh = Base64(level, "course_data_sub_ash");
            if (subAsh == null && await _api.GetLevelWithFilesAsync(level.Id, token) is { } full) subAsh = Base64(full, "course_data_sub_ash");
            if (subAsh == null && CourseBuilder.UsesSubArea(main)) return null;

            var thumbnails = await Thumbnails(level, main, token);
            if (thumbnails == null) return null;
            var file = CourseBuilder.Build(mainAsh, main, thumbnails, subAsh);
            _log.Debug($"course {level.Id} built from database data{(subAsh == null ? " (empty sub area)" : "")}");
            return file;
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or InvalidOperationException)
        {
            _log.Debug($"course {level.Id} could not be built from database data: {ex.Message}");
            return null;
        }
    }

    private static byte[]? Base64(ApiLevel level, string field)
    {
        var text = level.Raw?[field] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var s) ? s : null;
        return string.IsNullOrEmpty(text) ? null : Convert.FromBase64String(text);
    }

    /// <summary>
    /// Preloads courses at a steady 3 per minute: first the smallest 100 Mario pool until each has
    /// <see cref="PoolTarget"/> courses, then random courses from the whole database for the course lists. Only
    /// levels whose course data the database stores are used, so preloading never asks the Wayback Machine.
    /// </summary>
    private async Task FillLoop(CancellationToken token)
    {
        var queue = new Queue<ApiLevel>();
        int? queueDifficulty = -1;
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (Store.Count >= MaxCached)
                {
                    await Task.Delay(TimeSpan.FromMinutes(10), token);
                    continue;
                }
                var counts = Enumerable.Range(0, 4).Select(d => Playable.Count(e => e.Level.Difficulty == d)).ToArray();
                int? difficulty = counts.Min() < PoolTarget ? Array.IndexOf(counts, counts.Min()) : null;
                if (difficulty != queueDifficulty) queue.Clear();
                queueDifficulty = difficulty;

                if (queue.Count == 0)
                {
                    var filter = (difficulty is { } d ? LevelFilter.ForDifficulty(d) : new LevelFilter(MinClears: 0))
                        with { UploadTo = LatestCourseDate?.AddDays(-1), HasCourseFile = true };
                    foreach (var level in await _api.RandomLevelsAsync(filter, 10, token))
                    {
                        if (Store.Get(level.Id) == null && MayBePlayable(level) && (difficulty == null || level.Difficulty == difficulty))
                            queue.Enqueue(level);
                    }
                    if (queue.Count == 0)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), token);
                        continue;
                    }
                }

                var started = DateTime.UtcNow;
                await FetchAsync(queue.Dequeue(), priority: false, token);
                var rest = PreloadInterval - (DateTime.UtcNow - started);
                if (rest > TimeSpan.Zero) await Task.Delay(rest, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.Warn($"background course fetch failed: {ex.Message}");
                try { await Task.Delay(TimeSpan.FromSeconds(30), token); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private void RegisterMiis(ApiLevel level)
    {
        Miis.Register(level.CreatorPid, level.Creator, level.CreatorMii, level.CountryFlag);
        Miis.Register(level.WorldRecordPid, level.WorldRecordNnid, level.WorldRecordMii, null);
        Miis.Register(level.FirstClearPid, level.FirstClearNnid, level.FirstClearMii, null);
    }

    private static List<T> Shuffle<T>(IEnumerable<T> items)
    {
        var list = items.ToList();
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = Random.Shared.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _filler?.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
        _stop.Dispose();
    }
}
