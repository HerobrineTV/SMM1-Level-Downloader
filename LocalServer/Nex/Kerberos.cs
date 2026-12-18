using System.Security.Cryptography;

namespace SMMDownloader.LocalServer.Nex;

/// <summary>NEX Kerberos: password based keys, RC4 + HMAC-MD5 boxes and the two ticket layers.</summary>
internal static class Kerberos
{
    /// <summary>Key derivation used by the Wii U servers: MD5 repeated 65000 + pid % 1024 times.</summary>
    public static byte[] DeriveKey(string password, ulong pid)
    {
        var key = System.Text.Encoding.ASCII.GetBytes(password);
        var rounds = 65000 + (int)(pid % 1024);
        for (var i = 0; i < rounds; i++) key = MD5.HashData(key);
        return key;
    }

    public static byte[] Encrypt(byte[] key, ReadOnlySpan<byte> data)
    {
        var encrypted = new Rc4(key, true).Crypt(data);
        var mac = HMACMD5.HashData(key, encrypted);
        return [.. encrypted, .. mac];
    }

    public static byte[] Decrypt(byte[] key, byte[] box)
    {
        if (box.Length < 16) throw new CryptographicException("Kerberos box too short");
        var body = box.AsSpan(0, box.Length - 16);
        var mac = HMACMD5.HashData(key, body);
        if (!CryptographicOperations.FixedTimeEquals(mac, box.AsSpan(box.Length - 16)))
            throw new CryptographicException("Invalid Kerberos checksum");
        return new Rc4(key, true).Crypt(body);
    }

    /// <summary>
    /// Builds the ticket the client receives at login: session key, target pid and the inner ticket
    /// for the secure server, encrypted with the user's key.
    /// </summary>
    public static byte[] CreateTicket(NexSettings settings, ulong sourcePid, byte[] userKey, byte[] serverKey, out byte[] sessionKey)
    {
        sessionKey = RandomNumberGenerator.GetBytes(settings.KerberosKeySize);

        // Inner (server) ticket, only readable by the secure server.
        var body = new NexWriter(settings);
        body.DateTime(NexDateTime.From(DateTime.Now.AddMinutes(2)));
        body.Pid(sourcePid);
        body.Bytes(sessionKey);
        var ticketKey = RandomNumberGenerator.GetBytes(16);
        var finalKey = MD5.HashData([.. serverKey, .. ticketKey]);
        var inner = new NexWriter(settings);
        inner.Buffer(ticketKey);
        inner.Buffer(Encrypt(finalKey, body.ToArray()));

        var outer = new NexWriter(settings);
        outer.Bytes(sessionKey);
        outer.Pid(1); // target pid as sent by the original servers
        outer.Buffer(inner.ToArray());
        return Encrypt(userKey, outer.ToArray());
    }

    /// <summary>Opens the inner ticket on the secure server. Returns expiration, user pid and session key.</summary>
    public static (NexDateTime Expiration, ulong SourcePid, byte[] SessionKey) OpenServerTicket(NexSettings settings, byte[] serverKey, byte[] ticket)
    {
        var reader = new NexReader(ticket, settings);
        var ticketKey = reader.Buffer();
        var body = reader.Buffer();
        var finalKey = MD5.HashData([.. serverKey, .. ticketKey]);
        var decrypted = new NexReader(Decrypt(finalKey, body), settings);
        var expiration = decrypted.DateTime();
        var pid = decrypted.Pid();
        var sessionKey = decrypted.ReadBytes(settings.KerberosKeySize);
        return (expiration, pid, sessionKey);
    }
}
