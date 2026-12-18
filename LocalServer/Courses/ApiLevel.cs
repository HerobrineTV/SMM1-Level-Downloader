using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SMMDownloader.LocalServer.Courses;

/// <summary>One level as the SMM1 level API returns it (only the fields the server uses).</summary>
public sealed class ApiLevel
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string Creator { get; init; } = "";
    public long CreatorPid { get; init; }
    public string? Url { get; init; }
    public int Clears { get; init; }
    public int Failures { get; init; }
    public int Attempts { get; init; }
    public int Stars { get; init; }
    public int Plays { get; init; }
    public DateTime? UploadTime { get; init; }
    public string? CreatorMii { get; init; }
    public long WorldRecordMs { get; init; }
    public long WorldRecordPid { get; init; }
    public string? WorldRecordNnid { get; init; }
    public string? WorldRecordMii { get; init; }
    public DateTime? WorldRecordTime { get; init; }
    public long FirstClearPid { get; init; }
    public string? FirstClearNnid { get; init; }
    public string? FirstClearMii { get; init; }
    public string? CountryFlag { get; init; }
    public int? Theme { get; init; }
    public string? GameStyle { get; init; }

    /// <summary>The raw JSON object, kept in the course cache next to the course file.</summary>
    public JsonObject? Raw { get; init; }

    /// <summary>Share of failed attempts in percent (the game sorts 100 Mario difficulties by it).</summary>
    public double FailRate => Attempts > 0 ? 100.0 * (Attempts - Clears) / Attempts : 100;

    /// <summary>100 Mario difficulty: 0 easy, 1 normal, 2 expert, 3 super expert.</summary>
    public int Difficulty => FailRate switch
    {
        < 35 => 0,
        < 75 => 1,
        < 96 => 2,
        _ => 3
    };

    public static ApiLevel? FromJson(JsonObject json)
    {
        var id = Long(json, "levelid");
        if (id <= 0) return null;
        return new ApiLevel
        {
            Id = id,
            Name = Str(json, "name") ?? "",
            Creator = Str(json, "creator") ?? "",
            CreatorPid = Long(json, "creatorid"),
            Url = Str(json, "url"),
            Clears = (int)Long(json, "clears"),
            Failures = (int)Long(json, "failures"),
            Attempts = (int)Long(json, "total_attempts"),
            Stars = (int)Long(json, "stars"),
            Plays = (int)Long(json, "user_plays"),
            UploadTime = Date(json, "uploadTime"),
            CreatorMii = Str(json, "creator_mii_data"),
            WorldRecordMs = Long(json, "world_record_ms"),
            WorldRecordPid = Long(json, "world_record_holder_pid"),
            WorldRecordNnid = Str(json, "world_record_holder_nnid"),
            WorldRecordMii = Str(json, "world_record_best_time_player_mii_data"),
            WorldRecordTime = Date(json, "world_record_updated_time") ?? Date(json, "world_record_created_time"),
            FirstClearPid = Long(json, "first_clear_pid"),
            FirstClearNnid = Str(json, "first_clear_nnid"),
            FirstClearMii = Str(json, "first_clear_player_mii_data"),
            CountryFlag = Str(json, "country_flag"),
            Theme = json["theme"] is null ? null : (int)Long(json, "theme"),
            GameStyle = Str(json, "gamestyle"),
            Raw = json
        };
    }

    /// <summary>Parses an API answer: an array of levels, or an object with an error.</summary>
    public static List<ApiLevel> ListFromJson(string text)
    {
        var node = JsonNode.Parse(text);
        var list = new List<ApiLevel>();
        if (node is JsonArray array)
        {
            foreach (var item in array)
            {
                if (item is JsonObject obj && FromJson(obj) is { } level) list.Add(level);
            }
        }
        else if (node is JsonObject single && FromJson(single) is { } level)
        {
            list.Add(level);
        }
        return list;
    }

    private static string? Str(JsonObject json, string key) =>
        json[key] is JsonValue value && value.TryGetValue<JsonElement>(out var e)
            ? e.ValueKind switch
            {
                JsonValueKind.String => e.GetString(),
                JsonValueKind.Number => e.GetRawText(),
                _ => null
            }
            : null;

    private static long Long(JsonObject json, string key)
    {
        var text = Str(json, key);
        if (text == null) return 0;
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return l;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? (long)d : 0;
    }

    private static DateTime? Date(JsonObject json, string key) =>
        DateTime.TryParse(Str(json, key), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date)
            ? date
            : null;
}
