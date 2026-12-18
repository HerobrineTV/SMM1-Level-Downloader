using System.Globalization;
using System.Text;

namespace SMMDownloader.LocalServer.Nex;

/// <summary>NEX date: seconds, minutes, hours, day, month and year packed into one 64 bit value.</summary>
internal readonly record struct NexDateTime(ulong Value)
{
    public static NexDateTime Zero => new(0);
    public static NexDateTime Never => Make(31, 12, 9999, 0, 0, 0);

    public static NexDateTime Make(int day, int month, int year, int hour, int minute, int second) =>
        new((ulong)(uint)second | ((ulong)(uint)minute << 6) | ((ulong)(uint)hour << 12) | ((ulong)(uint)day << 17) |
            ((ulong)(uint)month << 22) | ((ulong)(uint)year << 26));

    public static NexDateTime From(DateTime time) =>
        Make(time.Day, time.Month, time.Year, time.Hour, time.Minute, time.Second);

    public static NexDateTime Now => From(DateTime.Now);

    public DateTime? ToDateTime()
    {
        try
        {
            return new DateTime((int)(Value >> 26), (int)((Value >> 22) & 15), (int)((Value >> 17) & 31),
                (int)((Value >> 12) & 31), (int)((Value >> 6) & 63), (int)(Value & 63));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    public override string ToString() => ToDateTime()?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? $"0x{Value:X}";
}

/// <summary>A station URL such as <c>prudps:/address=127.0.0.1;port=59921;PID=2;CID=1;type=2;sid=1;stream=10</c>.</summary>
internal sealed class StationUrl
{
    public string? Scheme { get; set; }
    public List<KeyValuePair<string, string>> Params { get; } = [];

    public StationUrl(string? scheme = "prudp") => Scheme = scheme;

    public string? this[string key]
    {
        get => Params.FirstOrDefault(p => p.Key == key).Value;
        set
        {
            var index = Params.FindIndex(p => p.Key == key);
            if (value is null)
            {
                if (index >= 0) Params.RemoveAt(index);
            }
            else if (index >= 0) Params[index] = new(key, value);
            else Params.Add(new(key, value));
        }
    }

    public StationUrl Set(string key, object value)
    {
        this[key] = Convert.ToString(value, CultureInfo.InvariantCulture);
        return this;
    }

    public StationUrl Copy()
    {
        var copy = new StationUrl(Scheme);
        copy.Params.AddRange(Params);
        return copy;
    }

    public static StationUrl Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return new StationUrl(null);
        var split = text.IndexOf(":/", StringComparison.Ordinal);
        var url = new StationUrl(split >= 0 ? text[..split] : null);
        var fields = split >= 0 ? text[(split + 2)..] : text;
        foreach (var field in fields.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = field.IndexOf('=');
            if (eq > 0) url.Params.Add(new(field[..eq], field[(eq + 1)..]));
        }
        return url;
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        if (Scheme != null) sb.Append(Scheme).Append(":/");
        sb.AppendJoin(';', Params.Select(p => p.Key + "=" + p.Value));
        return sb.ToString();
    }
}

/// <summary>NEX result codes used by the servers.</summary>
internal static class NexResult
{
    public const uint Success = 0x00010001;
    public const uint DataStoreSuccess = 0x00690001;
    public const uint CoreNotImplemented = 0x80010002;
    public const uint CoreException = 0x80010005;
    public const uint CoreInvalidArgument = 0x8001000A;
    public const uint InvalidUsername = 0x80030064;
    public const uint DataStoreUnknown = 0x80690001;
    public const uint DataStoreInvalidArgument = 0x80690002;
    public const uint DataStoreNotFound = 0x80690004;
    public const uint DataStoreNotFoundDeleted = 0x80690007;
}

/// <summary>Thrown by protocol handlers to answer a call with a NEX error code.</summary>
internal sealed class NexException(uint code, string? message = null)
    : Exception(message ?? $"NEX error 0x{code:X8}")
{
    public uint Code { get; } = code;
}
