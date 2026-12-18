using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace SMMDownloader.LocalServer.Courses;

/// <summary>A course the server can hand to the game: API data plus the checked original file.</summary>
public sealed class CourseEntry(ApiLevel level, CoursePackage package, string filePath)
{
    public ApiLevel Level { get; } = level;
    public CoursePackage Package { get; } = package;
    public string FilePath { get; } = filePath;
    public long Id => Level.Id;
    public DateTime AddedUtc { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// Disk cache of course files: {root}/{id:D11}-00001 (the file as archived) and a .json with the API data.
/// Only files that decode as a valid SMM1 package are kept.
/// </summary>
public sealed class CourseStore
{
    private readonly ConcurrentDictionary<long, CourseEntry> _entries = new();

    public CourseStore(string root)
    {
        Root = root;
        Directory.CreateDirectory(root);
    }

    public string Root { get; }
    public int Count => _entries.Count;
    public ICollection<CourseEntry> All => _entries.Values;

    public CourseEntry? Get(long id) => _entries.GetValueOrDefault(id);

    /// <summary>Reads every cached course once at start; broken entries are removed.</summary>
    public void Load(Action<string>? warn = null)
    {
        foreach (var file in Directory.EnumerateFiles(Root, "*-00001"))
        {
            var json = file + ".json";
            try
            {
                var level = File.Exists(json) && JsonNode.Parse(File.ReadAllText(json)) is JsonObject obj ? ApiLevel.FromJson(obj) : null;
                if (level == null) continue;
                var package = CoursePackage.Parse(File.ReadAllBytes(file));
                _entries[level.Id] = new CourseEntry(level, package, file) { AddedUtc = File.GetLastWriteTimeUtc(file) };
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                warn?.Invoke($"cached course {Path.GetFileName(file)} is unusable ({ex.Message}), removing it");
                TryDelete(file);
                TryDelete(json);
            }
        }
    }

    /// <summary>Checks and stores a course file; returns null if it is not a valid SMM1 course.</summary>
    public CourseEntry? Add(ApiLevel level, byte[] file)
    {
        var package = CoursePackage.Parse(file);
        var path = Path.Combine(Root, level.Id.ToString("D11") + "-00001");
        File.WriteAllBytes(path + ".tmp", file);
        File.Move(path + ".tmp", path, true);
        if (level.Raw != null) File.WriteAllText(path + ".json", level.Raw.ToJsonString());
        var entry = new CourseEntry(level, package, path);
        _entries[level.Id] = entry;
        return entry;
    }

    /// <summary>Newer API data (clears, stars, records) for a cached course.</summary>
    public void Refresh(ApiLevel level)
    {
        if (!_entries.TryGetValue(level.Id, out var old)) return;
        _entries[level.Id] = new CourseEntry(level, old.Package, old.FilePath) { AddedUtc = old.AddedUtc };
        if (level.Raw != null)
        {
            try { File.WriteAllText(old.FilePath + ".json", level.Raw.ToJsonString()); }
            catch (IOException) { }
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
