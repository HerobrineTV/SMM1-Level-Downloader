namespace SMMDownloader.LocalServer.Nex;

/// <summary>Per server NEX parameters (the values the Wii U games expect).</summary>
internal sealed record NexSettings
{
    public required string AccessKey { get; init; }
    /// <summary>NEX library version; from 3.5.0 on every structure carries a version byte and a size.</summary>
    public int NexVersion { get; init; }
    public int PrudpVersion { get; init; } = 1;
    public int PrudpMinorVersion { get; init; } = 4;
    public int StreamType { get; init; } = 10;
    public int FragmentSize { get; init; } = 1300;
    public int KerberosKeySize { get; init; } = 32;
    public int PidSize { get; init; } = 4;
    public TimeSpan ResendTimeout { get; init; } = TimeSpan.FromSeconds(1.5);
    public int ResendLimit { get; init; } = 3;
    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>A connection without any packet for this long is dropped.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public bool VersionedStructures => NexVersion >= 30500;

    /// <summary>Super Mario Maker (Wii U), all regions: game server id 1018DB00, NEX 3.8.10.</summary>
    public static NexSettings SuperMarioMaker => new() { AccessKey = "9f2b4678", NexVersion = 30810 };

    /// <summary>Wii U friends service (game server id 00003200): PRUDP v0 and 16 byte Kerberos keys.</summary>
    public static NexSettings Friends => new()
    {
        AccessKey = "ridfebb9",
        NexVersion = 20000,
        PrudpVersion = 0,
        KerberosKeySize = 16,
        PingInterval = TimeSpan.FromSeconds(30),
        IdleTimeout = TimeSpan.FromSeconds(120)
    };
}
