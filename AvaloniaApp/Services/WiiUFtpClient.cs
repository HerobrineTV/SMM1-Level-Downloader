using System.Net;
using System.Security.Cryptography;

#pragma warning disable SYSLIB0014 // FtpWebRequest is obsolete but still the only FTP client in the BCL.

namespace SMMDownloader.Avalonia.Services;

/// <summary>An SMM1 save found on a Wii U, e.g. region EU, user 80000001.</summary>
public sealed record WiiUSaveProfile(string Region, string TitleId, string User, string RemotePath)
{
    public string DisplayName => $"{Region} · {User}";
    public string Key => $"{TitleId}/{User}";
    public override string ToString() => DisplayName;
}

/// <summary>
/// Minimal FTP access to a modded Wii U (FTPiiU / FTPiiU Everywhere / the Aroma ftpiiu plugin).
/// The password is only kept in memory. Course data is mirrored into a local folder so the
/// rest of the app can read it like a Cemu profile; only save.dat is written back.
/// </summary>
public sealed class WiiUFtpClient
{
    // SMM1 save title ids by region (lower case as the console lists them).
    private static readonly (string Region, string TitleId)[] SmmTitles =
    [
        ("EU", "1018dd00"),
        ("US", "1018db00"),
        ("JP", "1018da00")
    ];

    // Where different FTP servers expose the console's internal storage.
    private static readonly string[] SaveRoots =
    [
        "/storage_mlc/usr/save/00050000",
        "/storage_mlc01/usr/save/00050000",
        "/vol/storage_mlc01/usr/save/00050000",
        "/mlc/usr/save/00050000"
    ];

    private static readonly string[] CourseFiles =
        ["course_data.cdt", "course_data_sub.cdt", "thumbnail0.tnl", "thumbnail1.tnl"];

    public WiiUFtpClient(string host, int port, string? user, string? password)
    {
        Host = host.Trim();
        Port = port is > 0 and < 65536 ? port : 21;
        User = string.IsNullOrWhiteSpace(user) ? "anonymous" : user.Trim();
        Password = string.IsNullOrEmpty(password) ? "anonymous" : password;
    }

    public string Host { get; }
    public int Port { get; }
    private string User { get; }
    private string Password { get; }

    /// <summary>Lists a directory; returns names only (no paths). Empty when it doesn't exist.</summary>
    public async Task<IReadOnlyList<string>> ListAsync(string path, CancellationToken ct)
    {
        try
        {
            var request = CreateRequest(path.TrimEnd('/') + "/", WebRequestMethods.Ftp.ListDirectory);
            using var response = (FtpWebResponse)await request.GetResponseAsync().WaitAsync(ct);
            using var reader = new StreamReader(response.GetResponseStream());
            var text = await reader.ReadToEndAsync(ct);
            return text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim().TrimEnd('/'))
                .Select(line => line.Contains('/') ? line[(line.LastIndexOf('/') + 1)..] : line)
                .Where(name => name is not ("." or ".." or ""))
                .ToList();
        }
        catch (WebException ex) when (ex.Response is FtpWebResponse { StatusCode: FtpStatusCode.ActionNotTakenFileUnavailable })
        {
            return [];
        }
    }

    public async Task<byte[]?> DownloadAsync(string path, CancellationToken ct)
    {
        try
        {
            var request = CreateRequest(path, WebRequestMethods.Ftp.DownloadFile);
            using var response = (FtpWebResponse)await request.GetResponseAsync().WaitAsync(ct);
            using var stream = response.GetResponseStream();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory, ct);
            return memory.ToArray();
        }
        catch (WebException ex) when (ex.Response is FtpWebResponse { StatusCode: FtpStatusCode.ActionNotTakenFileUnavailable })
        {
            return null;
        }
    }

    public async Task UploadAsync(string path, byte[] data, CancellationToken ct)
    {
        var request = CreateRequest(path, WebRequestMethods.Ftp.UploadFile);
        request.ContentLength = data.Length;
        await using (var stream = await request.GetRequestStreamAsync().WaitAsync(ct))
        {
            await stream.WriteAsync(data, ct);
        }

        using var response = (FtpWebResponse)await request.GetResponseAsync().WaitAsync(ct);
    }

    /// <summary>Looks for SMM1 saves (all regions, all users) on the console.</summary>
    public async Task<IReadOnlyList<WiiUSaveProfile>> FindSmmSavesAsync(CancellationToken ct)
    {
        var found = new List<WiiUSaveProfile>();
        foreach (var root in SaveRoots)
        {
            var titles = await ListAsync(root, ct);
            if (titles.Count == 0)
            {
                continue;
            }

            foreach (var (region, titleId) in SmmTitles)
            {
                var title = titles.FirstOrDefault(name => string.Equals(name, titleId, StringComparison.OrdinalIgnoreCase));
                if (title == null)
                {
                    continue;
                }

                var userRoot = $"{root}/{title}/user";
                foreach (var user in await ListAsync(userRoot, ct))
                {
                    var files = await ListAsync($"{userRoot}/{user}", ct);
                    if (files.Any(name => string.Equals(name, "save.dat", StringComparison.OrdinalIgnoreCase)))
                    {
                        found.Add(new WiiUSaveProfile(region, titleId, user, $"{userRoot}/{user}"));
                    }
                }
            }

            if (found.Count > 0)
            {
                break;
            }
        }

        return found;
    }

    /// <summary>
    /// Copies save.dat and every course folder's course and thumbnail files into <paramref name="localFolder"/>
    /// (old course folders there are removed first). Returns the SHA-256 of the downloaded save.dat.
    /// </summary>
    public async Task<string> MirrorProfileAsync(
        WiiUSaveProfile profile,
        string localFolder,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(localFolder);
        foreach (var old in Directory.EnumerateDirectories(localFolder, "course*"))
        {
            Directory.Delete(old, recursive: true);
        }

        var save = await DownloadAsync($"{profile.RemotePath}/save.dat", ct)
                   ?? throw new FileNotFoundException("save.dat was not found on the console.");
        await File.WriteAllBytesAsync(Path.Combine(localFolder, "save.dat"), save, ct);

        var courses = (await ListAsync(profile.RemotePath, ct))
            .Where(name => name.Length == 9 && name.StartsWith("course", StringComparison.OrdinalIgnoreCase))
            .Order()
            .ToList();
        for (var i = 0; i < courses.Count; i++)
        {
            progress?.Report($"{courses[i]} ({i + 1}/{courses.Count})");
            var target = Path.Combine(localFolder, courses[i].ToLowerInvariant());
            Directory.CreateDirectory(target);
            foreach (var file in CourseFiles)
            {
                var data = await DownloadAsync($"{profile.RemotePath}/{courses[i]}/{file}", ct);
                if (data != null)
                {
                    await File.WriteAllBytesAsync(Path.Combine(target, file), data, ct);
                }
            }
        }

        return Hash(save);
    }

    /// <summary>
    /// Uploads save.dat, but only if the console's copy is still the one that was mirrored, so a change made
    /// on the console in the meantime is never overwritten. Returns the new hash.
    /// </summary>
    public async Task<string> UploadSaveAsync(WiiUSaveProfile profile, byte[] data, string expectedRemoteHash, CancellationToken ct)
    {
        var remote = await DownloadAsync($"{profile.RemotePath}/save.dat", ct)
                     ?? throw new FileNotFoundException("save.dat was not found on the console.");
        if (Hash(remote) != expectedRemoteHash)
        {
            throw new InvalidOperationException("The save on the console changed since it was loaded. Reload and try again.");
        }

        // Write, read back and compare; one retry, then give up loudly (the local backup is still there).
        var expected = Hash(data);
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            await UploadAsync($"{profile.RemotePath}/save.dat", data, ct);
            var written = await DownloadAsync($"{profile.RemotePath}/save.dat", ct);
            if (written != null && Hash(written) == expected)
            {
                return expected;
            }
        }

        throw new IOException("save.dat on the console does not match after uploading twice. Restore it from the backup.");
    }

    /// <summary>
    /// Sends 64 KB of random data into the save folder, reads it back, compares the SHA-256 and deletes it again.
    /// Proves that the connection transfers binary data without loss before anything real is written.
    /// </summary>
    public async Task VerifyTransferAsync(WiiUSaveProfile profile, CancellationToken ct)
    {
        var data = RandomNumberGenerator.GetBytes(64 * 1024);
        var path = $"{profile.RemotePath}/smmdl_transfer_test.bin";
        try
        {
            await UploadAsync(path, data, ct);
            var back = await DownloadAsync(path, ct);
            if (back == null || Hash(back) != Hash(data))
            {
                throw new IOException(
                    $"FTP transfer test failed: sent {data.Length} bytes, got back {back?.Length ?? 0} with a different hash.");
            }
        }
        finally
        {
            await DeleteAsync(path, CancellationToken.None);
        }
    }

    public async Task DeleteAsync(string path, CancellationToken ct)
    {
        try
        {
            var request = CreateRequest(path, WebRequestMethods.Ftp.DeleteFile);
            using var response = (FtpWebResponse)await request.GetResponseAsync().WaitAsync(ct);
        }
        catch (WebException)
        {
            // Nothing to delete.
        }
    }

    public static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private FtpWebRequest CreateRequest(string path, string method)
    {
        var uri = new UriBuilder("ftp", Host, Port, path).Uri;
        var request = (FtpWebRequest)WebRequest.Create(uri);
        request.Method = method;
        request.Credentials = new NetworkCredential(User, Password);
        request.UseBinary = true;
        request.UsePassive = true;
        request.KeepAlive = true;
        request.Timeout = 15000;
        request.ReadWriteTimeout = 30000;
        return request;
    }
}
