namespace SMMDownloader.LocalServer;

public enum ServerLogLevel
{
    Debug,
    Info,
    Warning,
    Error
}

/// <summary>Log line of the local server, tagged with the part that wrote it (Account, SMM, Friends, ...).</summary>
public sealed record ServerLogEntry(DateTime Time, ServerLogLevel Level, string Source, string Message);

/// <summary>Collects log lines and hands them to whoever listens (the app's server tab, the console host).</summary>
public sealed class ServerLog
{
    public event Action<ServerLogEntry>? Written;

    public ServerLogLevel MinimumLevel { get; set; } = ServerLogLevel.Info;

    public void Write(ServerLogLevel level, string source, string message)
    {
        if (level < MinimumLevel) return;
        Written?.Invoke(new ServerLogEntry(DateTime.Now, level, source, message));
    }

    internal SourceLog For(string source) => new(this, source);
}

internal sealed class SourceLog(ServerLog log, string source)
{
    public void Debug(string message) => log.Write(ServerLogLevel.Debug, source, message);
    public void Info(string message) => log.Write(ServerLogLevel.Info, source, message);
    public void Warn(string message) => log.Write(ServerLogLevel.Warning, source, message);
    public void Error(string message) => log.Write(ServerLogLevel.Error, source, message);
}
