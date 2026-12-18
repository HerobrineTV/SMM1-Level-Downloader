using SMMDownloader.LocalServer.Nex;
using SMMDownloader.LocalServer.Rmc;

namespace SMMDownloader.LocalServer.Protocols;

/// <summary>Accounts known to a NEX server. The console logs in with its pid as user name.</summary>
internal sealed class NexAccounts(string userPassword)
{
    public const ulong SecureServerPid = 2;
    public const string SecureServerName = "Quazal Rendez-Vous";
    public const string SecureServerPassword = "password";
    private const ulong GuestPid = 100;
    private const string GuestPassword = "MMQea3n!fsik";

    private readonly Dictionary<ulong, byte[]> _keys = new();
    private readonly object _gate = new();

    public string UserPassword { get; } = userPassword;

    /// <summary>Pid for a login name, or null for an unknown name.</summary>
    public static ulong? PidFor(string? username) => username switch
    {
        SecureServerName => SecureServerPid,
        "guest" => GuestPid,
        _ when ulong.TryParse(username, out var pid) && pid > 2 => pid,
        _ => null
    };

    public string PasswordFor(ulong pid) => pid switch
    {
        SecureServerPid => SecureServerPassword,
        GuestPid => GuestPassword,
        _ => UserPassword
    };

    /// <summary>Kerberos key of an account (cached, the derivation runs 65000+ MD5 rounds).</summary>
    public byte[] KeyFor(ulong pid)
    {
        lock (_gate)
        {
            if (!_keys.TryGetValue(pid, out var key))
            {
                key = Kerberos.DeriveKey(PasswordFor(pid), pid);
                _keys[pid] = key;
            }
            return key;
        }
    }
}

/// <summary>Authentication protocol (0x0A): login and Kerberos tickets for the secure server.</summary>
internal sealed class AuthenticationProtocol(NexAccounts accounts, Func<StationUrl> secureStation, string serverName, SourceLog log) : IRmcProtocol
{
    public byte ProtocolId => 0x0A;
    public string Name => "Authentication";

    public Task HandleAsync(RmcContext context, uint methodId, NexReader input, NexWriter output)
    {
        switch (methodId)
        {
            case 1: // Login
                Login(context, input.String(), output);
                break;
            case 2: // LoginEx
                var username = input.String();
                input.SkipAnyData();
                Login(context, username, output);
                break;
            case 3: // RequestTicket
            {
                var source = input.Pid();
                var target = input.Pid();
                output.Result(NexResult.Success);
                output.Buffer(Kerberos.CreateTicket(context.Settings, source, accounts.KeyFor(source), accounts.KeyFor(target), out _));
                break;
            }
            case 4: // GetPID
                output.Pid(NexAccounts.PidFor(input.String()) ?? 0);
                break;
            case 5: // GetName
                output.String(input.Pid().ToString());
                break;
            default:
                throw new NexException(NexResult.CoreNotImplemented);
        }
        return Task.CompletedTask;
    }

    private void Login(RmcContext context, string? username, NexWriter output)
    {
        var pid = NexAccounts.PidFor(username);
        if (pid is null or NexAccounts.SecureServerPid)
        {
            log.Warn($"login with unknown user name '{username}'");
            throw new NexException(NexResult.InvalidUsername);
        }
        log.Info($"login of user {username} from {context.Remote}");

        var ticket = Kerberos.CreateTicket(context.Settings, pid.Value, accounts.KeyFor(pid.Value), accounts.KeyFor(NexAccounts.SecureServerPid), out _);
        output.Result(NexResult.Success);
        output.Pid(pid.Value);
        output.Buffer(ticket);
        // RVConnectionData (version 1 since NEX 3.5)
        output.Structure(1, w =>
        {
            w.StationUrl(secureStation());
            w.List(Array.Empty<byte>(), (x, b) => x.U8(b));
            w.StationUrl(new StationUrl(null));
            if (w.Settings.VersionedStructures) w.DateTime(NexDateTime.Now);
        });
        output.String(serverName);
    }
}

/// <summary>Secure connection protocol (0x0B): registers the console's station URLs.</summary>
internal sealed class SecureConnectionProtocol : IRmcProtocol
{
    private int _nextConnectionId = 10;

    public byte ProtocolId => 0x0B;
    public string Name => "SecureConnection";

    public Task HandleAsync(RmcContext context, uint methodId, NexReader input, NexWriter output)
    {
        switch (methodId)
        {
            case 1: // Register
            case 4: // RegisterEx
            {
                var urls = input.List(r => r.StationUrl());
                var station = urls.Count > 0 ? urls[0].Copy() : new StationUrl();
                station["address"] = context.Remote.Address.ToString();
                station["port"] = context.Remote.Port.ToString();
                station["type"] = "3";
                output.Result(NexResult.Success);
                output.U32((uint)Interlocked.Increment(ref _nextConnectionId));
                output.StationUrl(station);
                break;
            }
            case 2: // RequestConnectionData
            case 3: // RequestUrls
                output.Bool(false);
                output.U32(0);
                break;
            case 5: // TestConnectivity
            case 6: // ReplaceURL
            case 7: // SendReport
                break;
            default:
                throw new NexException(NexResult.CoreNotImplemented);
        }
        return Task.CompletedTask;
    }
}

/// <summary>Utility protocol (0x6E): unique ids and settings. Answers with harmless defaults.</summary>
internal sealed class UtilityProtocol : IRmcProtocol
{
    public byte ProtocolId => 0x6E;
    public string Name => "Utility";

    public Task HandleAsync(RmcContext context, uint methodId, NexReader input, NexWriter output)
    {
        var uniqueId = 1000 + context.Pid;
        switch (methodId)
        {
            case 1: // AcquireNexUniqueId
                output.U64(uniqueId);
                break;
            case 2: // AcquireNexUniqueIdWithPassword
            case 5: // GetAssociatedNexUniqueIdWithMyPrincipalId
                output.Structure(0, w =>
                {
                    w.U64(uniqueId);
                    w.U64(0);
                });
                break;
            case 3:
            case 4: // AssociateNexUniqueId(s)WithMyPrincipalId
                break;
            case 6: // GetAssociatedNexUniqueIdsWithMyPrincipalId
            case 7: // GetIntegerSettings
            case 8: // GetStringSettings
                output.U32(0);
                break;
            default:
                throw new NexException(NexResult.CoreNotImplemented);
        }
        return Task.CompletedTask;
    }
}

/// <summary>Message delivery protocol (0x1B): accepts and ignores messages.</summary>
internal sealed class MessageDeliveryProtocol : IRmcProtocol
{
    public byte ProtocolId => 0x1B;
    public string Name => "MessageDelivery";

    public Task HandleAsync(RmcContext context, uint methodId, NexReader input, NexWriter output) =>
        methodId == 1 ? Task.CompletedTask : throw new NexException(NexResult.CoreNotImplemented);
}

/// <summary>Friends protocol (0x66) of the Wii U friends server: an empty friend list for everyone.</summary>
internal sealed class FriendsProtocol : IRmcProtocol
{
    public byte ProtocolId => 0x66;
    public string Name => "Friends";

    public Task HandleAsync(RmcContext context, uint methodId, NexReader input, NexWriter output)
    {
        switch (methodId)
        {
            case 1: // GetAllInformation
                // PrincipalPreference
                output.Structure(0, w =>
                {
                    w.Bool(true);
                    w.Bool(true);
                    w.Bool(false);
                });
                // Comment
                output.Structure(0, w =>
                {
                    w.U8(0);
                    w.String("");
                    w.DateTime(NexDateTime.Zero);
                });
                output.U32(0); // friends
                output.U32(0); // sent requests
                output.U32(0); // received requests
                output.U32(0); // blacklist
                output.Bool(false);
                output.U32(0); // notifications
                output.Bool(false);
                break;
            case 13: // UpdatePresence
            case 14: // UpdateMii
            case 15: // UpdateComment
            case 16: // UpdatePreference
            case 10: // MarkFriendRequestsAsReceived
                break;
            case 17: // GetBasicInfo
                output.U32(0);
                break;
            case 19: // CheckSettingStatus
                output.U8(0);
                break;
            case 20: // GetRequestBlockSettings
                output.U32(0);
                break;
            default:
                throw new NexException(NexResult.CoreNotImplemented);
        }
        return Task.CompletedTask;
    }
}
