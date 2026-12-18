using SMMDownloader.LocalServer.Courses;
using SMMDownloader.LocalServer.Nex;
using SMMDownloader.LocalServer.Rmc;

namespace SMMDownloader.LocalServer.Protocols;

/// <summary>
/// DataStore protocol of Super Mario Maker (0x73): course lists, course metadata and files, Miis and records.
/// Method numbers and structures follow Kinnay's NintendoClients (datastoresmm) and SmmServer.
/// </summary>
internal sealed class DataStoreSmmProtocol(CourseCatalog catalog, Func<long, string> courseUrl, Func<string> uploadUrl, SourceLog log) : IRmcProtocol
{
    private const uint MiiMagic = 300_000_000;
    private const ulong EventCourseId = 900_000;
    private static readonly NexDateTime MiiTime = NexDateTime.Make(29, 4, 2016, 8, 48, 39);

    // Numeric game settings as Nintendo's server answered them (list from SmmServer's example server).
    private static readonly uint[] Config0 =
    [
        0x1, 0x32, 0x96, 0x12C, 0x1F4, 0x320, 0x514, 0x7D0, 0xBB8, 0x1388, 0xA, 0x14, 0x1E, 0x28, 0x32, 0x3C, 0x46, 0x50,
        0x5A, 0x64, 0x23, 0x4B, 0x23, 0x4B, 0x32, 0x0, 0x3, 0x3, 0x64, 0x6, 0x1, 0x60, 0x5, 0x60, 0x1, 0x7E4, 0x1, 0x1, 0xC, 0x0
    ];
    private static readonly uint[] Config1 = [0x2, 0x6982CC70, 0x6982CC50, 0x6982CC38, 0x6982D0DB, 0x6982D0A9, 0x6982D089, 0x6982C459, 0x6982C436];
    private static readonly uint[] Config2 = [0x7DF, 0xC, 0x16, 0x5, 0x0];

    public byte ProtocolId => 0x73;
    public string Name => "DataStoreSMM";

    public async Task HandleAsync(RmcContext context, uint methodId, NexReader input, NexWriter output)
    {
        switch (methodId)
        {
            case 8: GetMeta(context, input, output); break;
            case 24: PreparePost(context, input.Structure(ReadPreparePost), output); break;
            case 25: await PrepareGet(input, output); break;
            case 26: input.Structure(r => r.U64()); break; // complete_post_object
            case 36: GetMetasMultiple(context, input, output); break;
            case 38: break; // change_meta
            case 40: output.U32(0); output.U32(0); break; // rate_objects: no ratings kept locally
            case 45: await FileServerObjectInfos(input, output); break;
            case 48: log.Info($"stars given (rate_custom_ranking), not forwarded yet"); break;
            case 49: output.U32(0); output.U32(0); break; // method49
            case 50: await CustomRankingByDataId(input, output); break;
            case 52: break; // add_to_buffer_queue
            case 53: AddToBufferQueues(input, output); break;
            case 54: input.Structure(r => { r.U64(); return r.U32(); }); output.U32(0); break; // death markers: none
            case 55: output.U32(0); break; // get_buffer_queues
            case 56: break; // clear_buffer_queues
            case 57:
            case 58: input.Structure(r => r.U64()); output.String(uploadUrl() + "_success"); break;
            case 59: PrepareAttach(context, input, output); break;
            case 60: input.U32(); WriteCourses(output, await Search(context, methodId, input, () => MixedWithFresh(10))); break;
            case 61: ApplicationConfig(input.U32(), output); break;
            case 62: case 63: case 73: case 75: case 77: case 80: case 87: break; // settings and reports are ignored
            case 64: WriteCourses(output, await Search(context, methodId, input, () => Task.FromResult(catalog.NewArrivals(50)))); break;
            case 65: WriteCourses(output, await Search(context, methodId, input, () => Task.FromResult(new List<CourseEntry>()))); break; // courses of followed makers
            case 66: await Recommended(input, output); break;
            case 67: case 68: case 82: WriteCourses(output, await Search(context, methodId, input, () => MixedWithFresh(10))); break;
            case 71: log.Info("course record uploaded (ignored)"); break;
            case 72: await CourseRecord(input, output); break;
            case 74: input.U32(); output.U32(0); break; // word filter lists: empty
            case 76: DeletionReasons(input, output); break;
            case 78: await MetasWithCourseRecord(input, output); break;
            case 79: output.Bool(true); break; // check_rate_custom_ranking_counter
            case 81: WriteCourses(output, await Search(context, methodId, input, () => Task.FromResult(catalog.StarRanking(50)))); break;
            case 86: output.U32(0); break; // search_unknown_platform_objects
            default: throw new NexException(NexResult.CoreNotImplemented);
        }
    }

    // ---- requests ----

    private void GetMeta(RmcContext context, NexReader input, NexWriter output)
    {
        var param = input.Structure(ReadGetMetaParam);
        if (param.DataId == 0)
        {
            WriteMii(output, MiiFor(param.Owner == 0 ? context.Pid : param.Owner));
        }
        else if (param.DataId == EventCourseId)
        {
            WriteEventMeta(output);
        }
        else if (catalog.Store.Get((long)param.DataId) is { } course)
        {
            WriteCourseMeta(output, course);
        }
        else
        {
            throw new NexException(NexResult.DataStoreNotFound);
        }
    }

    private void GetMetasMultiple(RmcContext context, NexReader input, NexWriter output)
    {
        var parameters = input.List(r => r.Structure(ReadGetMetaParam));
        log.Debug("get metas: " + string.Join(", ", parameters.Select(p => $"{p.DataId}/{p.Owner}/{p.ResultOption}")));
        // One info and one result per requested item, in order: the game waits forever if the lists are shorter.
        var infos = new List<(Action<NexWriter> Write, uint Result)>();
        foreach (var param in parameters)
        {
            if (param.DataId == 0 && param.ResultOption is 0 or 4
                && catalog.Miis.ByPid(param.Owner == 0 ? context.Pid : param.Owner, param.Owner is 0 or 1337 ? "Player" : null) is { } mii)
            {
                infos.Add((w => WriteMii(w, mii), NexResult.DataStoreSuccess));
            }
            else if (param.DataId != 0 && catalog.Store.Get((long)param.DataId) is { } course)
            {
                infos.Add((w => WriteCourseMeta(w, course), NexResult.DataStoreSuccess));
            }
            else
            {
                // Unknown here (for example courses from the player's old play history): an empty info, "not found".
                // Loaded in the background, so they are there the next time.
                if (param.DataId != 0 && _requested.TryAdd((long)param.DataId, 0))
                    _ = catalog.GetAsync((long)param.DataId, fetch: true, CancellationToken.None);
                infos.Add((w => WriteMeta(w, new Meta(0, 0, 0, "", 0, [], NexDateTime.Zero, 0, [], [])), NexResult.DataStoreNotFound));
            }
        }
        output.List(infos, (w, item) => item.Write(w));
        output.List(infos, (w, item) => w.Result(item.Result));
    }

    private async Task PrepareGet(NexReader input, NexWriter output)
    {
        var dataId = input.Structure(r => r.U64());
        var course = await catalog.GetAsync((long)dataId, fetch: false, CancellationToken.None)
                     ?? throw new NexException(NexResult.DataStoreNotFound);
        WriteReqGetInfo(output, course);
    }

    private async Task FileServerObjectInfos(NexReader input, NexWriter output)
    {
        var ids = input.List(r => r.U64());
        var courses = new List<CourseEntry>();
        foreach (var id in ids)
        {
            courses.Add(await catalog.GetAsync((long)id, fetch: false, CancellationToken.None)
                        ?? throw new NexException(NexResult.DataStoreNotFound));
        }
        output.List(courses, (w, course) => w.Structure(0, s =>
        {
            s.U64((ulong)course.Id);
            WriteReqGetInfo(s, course);
        }));
    }

    private async Task CustomRankingByDataId(NexReader input, NexWriter output)
    {
        var (magic, ids) = input.Structure(r =>
        {
            var m = r.U32();
            var list = r.List(x => x.U64());
            r.U8();
            return (m, list);
        });

        var writers = new List<Action<NexWriter>>();
        if (magic == MiiMagic)
        {
            foreach (var id in ids)
            {
                var mii = catalog.Miis.ByDataId(id) ?? throw new NexException(NexResult.DataStoreNotFound);
                writers.Add(w => WriteInfoStuff(w, 0, s => WriteMii(s, mii)));
            }
        }
        else if (magic == 0)
        {
            foreach (var id in ids)
            {
                // A course the console asks for by id (course ID search) is fetched here if needed.
                var course = await catalog.GetAsync((long)id, fetch: true, CancellationToken.None, archive: true)
                             ?? throw new NexException(NexResult.DataStoreNotFound);
                writers.Add(w => WriteCourseStuff(w, course));
            }
        }
        else
        {
            throw new NexException(NexResult.DataStoreInvalidArgument);
        }
        output.List(writers, (w, write) => write(w));
        output.List(writers, (w, _) => w.Result(NexResult.DataStoreSuccess));
    }

    private async Task CourseRecord(NexReader input, NexWriter output)
    {
        var dataId = input.Structure(r => { var id = r.U64(); r.U8(); return id; });
        var course = await catalog.GetAsync((long)dataId, fetch: false, CancellationToken.None)
                     ?? throw new NexException(NexResult.DataStoreNotFound);
        WriteCourseRecord(output, course);
    }

    private async Task MetasWithCourseRecord(NexReader input, NexWriter output)
    {
        var ids = input.List(r => r.Structure(x => { var id = x.U64(); x.U8(); return id; }));
        input.Structure(ReadGetMetaParam);
        var courses = new List<CourseEntry>();
        foreach (var id in ids)
        {
            courses.Add(await catalog.GetAsync((long)id, fetch: true, CancellationToken.None)
                        ?? throw new NexException(NexResult.DataStoreNotFound));
        }
        output.List(courses, WriteCourseMeta);
        output.List(courses, WriteCourseRecord);
        output.List(courses, (w, _) => w.Result(NexResult.DataStoreSuccess));
    }

    // Lists mix cached courses with a few that are downloaded right now, so they are not limited to the cache.
    private async Task<List<CourseEntry>> MixedWithFresh(int count)
    {
        var fresh = await catalog.FreshAsync(null, Math.Min(count, 5), CancellationToken.None);
        return CourseCatalog.Merge(fresh, catalog.RandomMixed(count), count);
    }

    private async Task Recommended(NexReader input, NexWriter output)
    {
        var conditions = SkipSearch(input);
        if (conditions.Count >= 5 && conditions[0] is "" or "1" && conditions[4] == "0")
        {
            if (conditions[3] == "0")
            {
                // Course World highlights (with an optional difficulty filter).
                var highlights = catalog.Highlights(10);
                if (highlights.Count < 10 || Random.Shared.Next(2) == 0)
                {
                    // Pushed courses stay first; new database courses replace some random cached ones.
                    var fresh = await catalog.FreshAsync(null, 4, CancellationToken.None);
                    var pushed = catalog.PushedHighlightCount;
                    highlights = CourseCatalog.Merge(highlights.Take(pushed).Concat(fresh).ToList(), highlights.Skip(pushed), 10);
                }
                WriteCourses(output, highlights);
                return;
            }
            if (conditions[3] == "" && int.TryParse(conditions[1], out var min) && int.TryParse(conditions[2], out var max))
            {
                var difficulty = min >= 90 ? 3 : min >= 65 ? 2 : max >= 60 ? 1 : 0;
                log.Info($"100 Mario Challenge, difficulty {difficulty} (fail rate {min}-{max}%)");
                // A run plays 8 (easy) to 16 courses: download some new ones, the rest comes from the cache.
                var fresh = await catalog.FreshAsync(difficulty, 8, CancellationToken.None);
                WriteCourses(output, CourseCatalog.Merge(fresh, catalog.RandomByDifficulty(difficulty, 50), 50));
                return;
            }
        }
        log.Warn($"unknown course list request: [{string.Join(", ", conditions)}]");
        WriteCourses(output, catalog.RandomMixed(10));
    }

    private void AddToBufferQueues(NexReader input, NexWriter output)
    {
        var count = input.List(r => r.Structure(x => x.U64())).Count;
        output.List(Enumerable.Range(0, count).ToList(), (w, _) => w.Result(NexResult.DataStoreSuccess));
    }

    private static void DeletionReasons(NexReader input, NexWriter output)
    {
        var ids = input.List(r => r.U64());
        output.List(ids, (w, _) => w.U32(NexResult.DataStoreNotFoundDeleted));
    }

    private static void ApplicationConfig(uint id, NexWriter output)
    {
        var values = id switch { 0 => Config0, 1 => Config1, 2 => Config2, _ => [] };
        output.List(values, (w, v) => w.U32(v));
    }

    /// <summary>The console stores its own Mii (and later courses) here; the Mii is kept so others see it.</summary>
    private void PreparePost(RmcContext context, PostParam param, NexWriter output)
    {
        ulong dataId = 0;
        if (param.DataType == 1 && MiiStore.IsMiiMeta(param.MetaBinary))
        {
            catalog.Miis.Register((long)context.Pid, param.Name, Convert.ToBase64String(param.MetaBinary), null);
            dataId = catalog.Miis.ByPid(context.Pid)?.DataId ?? 0;
            log.Info($"console saved its Mii \"{param.Name}\"");
        }
        else
        {
            log.Info($"console uploads an object of type {param.DataType} ({param.Size} bytes); uploads are not stored yet");
        }
        output.Structure(0, w =>
        {
            w.U64(dataId);
            w.String(uploadUrl());
            w.U32(0); // headers
            w.U32(0); // form
            w.Buffer([]);
        });
    }

    private void PrepareAttach(RmcContext context, NexReader input, NexWriter output)
    {
        var param = input.Structure(r =>
        {
            var post = r.Structure(ReadPreparePost);
            r.U64();
            r.String();
            return post;
        });
        PreparePost(context, param, output);
    }

    // ---- structures ----

    private sealed record GetMetaParam(ulong DataId, ulong Owner, byte ResultOption);
    private sealed record PostParam(uint Size, string Name, ushort DataType, byte[] MetaBinary);

    private static GetMetaParam ReadGetMetaParam(NexReader r)
    {
        var dataId = r.U64();
        var owner = r.Structure(t => { var pid = t.Pid(); t.U16(); return pid; });
        var option = r.U8();
        r.U64();
        return new GetMetaParam(dataId, owner, option);
    }

    private static PostParam ReadPreparePost(NexReader r)
    {
        var size = r.U32();
        var name = r.String() ?? "";
        var type = r.U16();
        var meta = r.QBuffer();
        return new PostParam(size, name, type, meta); // the remaining fields are not needed
    }

    /// <summary>Reads the search condition struct and the string list that every course search sends; returns the strings.</summary>
    /// <summary>
    /// A course search: with player ids in it (a maker's uploaded courses, the player's own or courses of
    /// followed makers) it returns those makers' courses, otherwise <paramref name="general"/>.
    /// </summary>
    private async Task<List<CourseEntry>> Search(RmcContext context, uint methodId, NexReader input, Func<Task<List<CourseEntry>>> general)
    {
        var pids = input.Structure(r => { r.U8(); return r.List(x => x.Pid()); });
        var conditions = input.List(r => r.String() ?? "");
        if (pids.Count == 0) return await general();

        log.Debug($"search {methodId}: makers {string.Join(",", pids)}, conditions [{string.Join(",", conditions)}]");
        var result = new List<CourseEntry>();
        foreach (var pid in pids.Distinct().Take(20))
        {
            // The local account has its own player id; its uploads are the ones of the configured NNID.
            var own = pid == context.Pid;
            if (own && string.IsNullOrWhiteSpace(catalog.OwnNnid)) continue;
            var courses = await catalog.ByMakerAsync(pid, own ? catalog.OwnNnid!.Trim() : null, 50, CancellationToken.None);
            if (own) foreach (var c in courses) _ownCourses[c.Id] = pid;
            result.AddRange(courses);
        }
        return result.DistinctBy(e => e.Id).Take(50).ToList();
    }

    private static List<string> SkipSearch(NexReader input)
    {
        input.Structure(r => 0);
        return input.List(r => r.String() ?? "");
    }

    private MiiProfile MiiFor(ulong pid) =>
        catalog.Miis.ByPid(pid, pid == 1337 ? "Player" : null) ?? throw new NexException(NexResult.DataStoreNotFound);

    private void WriteCourses(NexWriter output, List<CourseEntry> courses)
    {
        foreach (var course in courses)
        {
            // Make sure the maker's Mii can be shown.
            catalog.Miis.ByPid((ulong)course.Level.CreatorPid, course.Level.Creator);
        }
        output.List(courses, WriteCourseStuff);
    }

    private static void WriteInfoStuff(NexWriter w, uint stars, Action<NexWriter> meta) => w.Structure(0, s =>
    {
        s.U32(0);
        s.U32(stars);
        meta(s);
    });

    // Courses the configured NNID uploaded are shown as the local player's own: the game's "uploaded courses"
    // list expects them to belong to the player who asks.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, ulong> _ownCourses = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, byte> _requested = new();

    private void WriteCourseStuff(NexWriter w, CourseEntry course) =>
        WriteInfoStuff(w, (uint)Math.Max(0, course.Level.Stars), s => WriteCourseMeta(s, course));

    private void WriteCourseMeta(NexWriter w, CourseEntry course)
    {
        var level = course.Level;
        var created = level.UploadTime is { } t ? NexDateTime.From(t) : NexDateTime.Make(1, 1, 2016, 0, 0, 0);
        var plays = (uint)Math.Max(0, level.Plays);
        WriteMeta(w, new Meta(
            (ulong)level.Id, _ownCourses.TryGetValue(level.Id, out var owner) ? owner : (ulong)Math.Max(0, level.CreatorPid), (uint)course.Package.Length, level.Name, 6,
            course.Package.MetaBinary(), created, 0xF00, [""],
            [
                (0, plays, plays), (1, 0, 0), (2, (uint)level.Clears, plays), (3, (uint)level.Attempts, plays),
                (4, (uint)level.Failures, plays), (5, plays, plays), (6, 0, 0)
            ]));
    }

    private static void WriteMii(NexWriter w, MiiProfile mii) =>
        WriteMeta(w, new Meta(mii.DataId, mii.Pid, 0, mii.Nnid, 1, mii.MetaBinary, MiiTime, 0x100, [mii.Country],
            Enumerable.Range(0, 9).Select(i => ((byte)i, 0u, 0u)).ToArray()));

    private static void WriteEventMeta(NexWriter w) =>
        WriteMeta(w, new Meta(EventCourseId, 2, 0, "", 50, [], MiiTime, 0x100, [], []));

    private sealed record Meta(ulong DataId, ulong Owner, uint Size, string Name, ushort DataType, byte[] MetaBinary,
        NexDateTime Created, uint Flag, string[] Tags, (byte Slot, uint Total, uint Count)[] Ratings);

    private static void WriteMeta(NexWriter w, Meta m) => w.Structure(0, s =>
    {
        s.U64(m.DataId);
        s.Pid(m.Owner);
        s.U32(m.Size);
        s.String(m.Name);
        s.U16(m.DataType);
        s.QBuffer(m.MetaBinary);
        WritePermission(s, 0);
        WritePermission(s, 3);
        s.DateTime(m.Created);
        s.DateTime(m.Created);
        s.U16(90); // period
        s.U8(0); // status
        s.U32(0); // referred count
        s.U32(0); // refer data id
        s.U32(m.Flag);
        s.DateTime(m.Created);
        s.DateTime(NexDateTime.Never);
        s.List(m.Tags, (t, tag) => t.String(tag));
        s.List(m.Ratings, (t, rating) => t.Structure(0, slot =>
        {
            slot.U8(rating.Slot);
            slot.Structure(0, info =>
            {
                info.S64(rating.Total);
                info.U32(rating.Count);
                info.S64(0);
            });
        }));
    });

    private static void WritePermission(NexWriter w, byte permission) => w.Structure(0, s =>
    {
        s.U8(permission);
        s.U32(0);
    });

    private void WriteReqGetInfo(NexWriter w, CourseEntry course) => w.Structure(0, s =>
    {
        s.String(courseUrl(course.Id));
        s.U32(0); // headers
        s.U32((uint)course.Package.Length);
        s.Buffer([]);
        s.U64((ulong)course.Id);
    });

    private static void WriteCourseRecord(NexWriter w, CourseEntry course) => w.Structure(0, s =>
    {
        var level = course.Level;
        s.U64((ulong)course.Id);
        s.U8(0);
        s.Pid((ulong)Math.Max(0, level.WorldRecordPid));
        s.Pid((ulong)Math.Max(0, level.FirstClearPid));
        s.U32((uint)Math.Clamp(level.WorldRecordMs, 0, uint.MaxValue));
        s.DateTime(level.WorldRecordTime is { } wr ? NexDateTime.From(wr) : NexDateTime.Zero);
        s.DateTime(NexDateTime.Zero);
    });
}
