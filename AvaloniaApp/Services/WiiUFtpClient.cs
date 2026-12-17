using System.Net;
using System.Security.Cryptography;

#pragma warning disable SYSLIB0014 // FtpWebRequest is obsolete but still the only FTP client in the BCL.

namespace SMMDownloader.Avalonia.Services;

/// <summary>An SMM1 save found on a Wii U, e.g. region EU, user 80000001, on the internal storage or USB.</summary>
public sealed record WiiUSaveProfile(string Region, string TitleId, string User, string RemotePath, string Storage = "")
{
    public string DisplayName => Storage.Length == 0 ? $"{Region} · {User}" : $"{Region} · {User} ({Storage})";
    public string Key => Storage.Length == 0 ? $"{TitleId}/{User}" : $"{Storage}:{TitleId}/{User}";
    public override string ToString() => DisplayName;
}

/// <summary>Result of the save search: the saves found and, line by line, what was checked on the console.</summary>
public sealed record WiiUSaveSearchResult(IReadOnlyList<WiiUSaveProfile> Profiles, IReadOnlyList<string> Report, IReadOnlyList<string> RootEntries)
{
    /// <summary>True when the console only exposes the Aroma ftpiiu plugin's restricted folders.</summary>
    public bool LooksLikeRestrictedAroma { get; init; }
}

/// <summary>
/// Minimal FTP access to a modded Wii U (FTPiiU / FTPiiU Everywhere / the Aroma ftpiiu plugin).
/// The password is only kept in memory. Course data is mirrored into a local folder so the
/// rest of the app can read it like a Cemu profile; only save.dat is written back.
/// </summary>
public sealed class WiiUFtpClient
{
    // SMM1 save title ids by region (00050000-1018DB00 JPN, -1018DC00 USA, -1018DD00 EUR; see the WiiUBrew title database).
    private static readonly (string Region, string TitleId)[] SmmTitles =
    [
        ("EU", "1018dd00"),
        ("US", "1018dc00"),
        ("JP", "1018db00")
    ];

    // Where different FTP servers expose the console's save folders. The Aroma ftpiiu plugin uses /fs/vol/...
    // (and only with "Allow access to system files" on), FTPiiU Everywhere uses /storage_mlc and /storage_usb.
    private static readonly (string Storage, string Path)[] SaveRoots =
    [
        ("", "/fs/vol/storage_mlc01/usr/save/00050000"),
        ("", "/storage_mlc/usr/save/00050000"),
        ("", "/storage_mlc01/usr/save/00050000"),
        ("", "/vol/storage_mlc01/usr/save/00050000"),
        ("", "/mlc/usr/save/00050000"),
        ("USB", "/fs/vol/storage_usb01/usr/save/00050000"),
        ("USB", "/fs/vol/storage_usb02/usr/save/00050000"),
        ("USB", "/storage_usb/usr/save/00050000"),
        ("USB", "/storage_usb01/usr/save/00050000"),
        ("USB", "/vol/storage_usb01/usr/save/00050000"),
        ("USB", "/usb/usr/save/00050000")
    ];

    // The Aroma ftpiiu plugin's folder for the save of the game that is running right now (system files off).
    private const string RunningTitleSaveRoot = "/fs/vol/save";

    public static readonly string[] CourseFiles =
        ["course_data.cdt", "course_data_sub.cdt", "thumbnail0.tnl", "thumbnail1.tnl", "sound.bwv"];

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
            return await ListOrThrowAsync(path, ct);
        }
        catch (WebException ex) when (ex.Response is FtpWebResponse { StatusCode: FtpStatusCode.ActionNotTakenFileUnavailable })
        {
            return [];
        }
    }

    /// <summary>
    /// Lists a directory for the save search: any FTP error reply (550, 553, 501, ...) just means "not here" and is
    /// returned as text, so one refused folder does not end the search. Network errors still throw.
    /// </summary>
    private async Task<(IReadOnlyList<string> Names, string? Error)> TryListAsync(string path, CancellationToken ct)
    {
        try
        {
            return (await ListOrThrowAsync(path, ct), null);
        }
        catch (WebException ex) when (ex.Response is FtpWebResponse response && !IsTransient(ex))
        {
            var reply = (response.StatusDescription ?? "").Trim();
            return ([], reply.Length > 0 ? reply : ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private Task<IReadOnlyList<string>> ListOrThrowAsync(string path, CancellationToken ct) =>
        WithRetryAsync(async () =>
        {
            var request = CreateRequest(path.TrimEnd('/') + "/", WebRequestMethods.Ftp.ListDirectory);
            using var response = (FtpWebResponse)await request.GetResponseAsync().WaitAsync(ct);
            using var reader = new StreamReader(response.GetResponseStream());
            var text = await reader.ReadToEndAsync(ct);
            return ParseNameList(text);
        }, ct);

    /// <summary>
    /// The FTP servers on the Wii U run out of data sockets now and then: a passive data connection times out
    /// ("227 Entering Passive Mode" + socket timeout) or the server answers 421/425/426. Such a hiccup is retried
    /// a few times with a growing pause; a real answer like 550 is not.
    /// </summary>
    private static async Task<T> WithRetryAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await action();
            }
            catch (Exception ex) when (attempt < MaxAttempts && IsTransient(ex) && !ct.IsCancellationRequested)
            {
                AppLog.Warning($"FTP hiccup (attempt {attempt} of {MaxAttempts}), retrying: {ex.Message}", "WiiU FTP");
                await Task.Delay(TimeSpan.FromMilliseconds(750 * attempt * attempt), ct);
            }
        }
    }

    private const int MaxAttempts = 5;

    /// <summary>True when the console could not be reached at all (no FTP server answering).</summary>
    public static bool IsUnreachable(Exception ex) =>
        ex is WebException web && !HasServerReply(web) &&
        web.Status is WebExceptionStatus.ConnectFailure or WebExceptionStatus.NameResolutionFailure or WebExceptionStatus.Timeout
            or WebExceptionStatus.ConnectionClosed or WebExceptionStatus.ReceiveFailure;

    // FtpWebRequest attaches an empty FtpWebResponse (status Undefined) even when the connect itself failed.
    private static bool HasServerReply(WebException web) =>
        web.Response is FtpWebResponse { StatusCode: not FtpStatusCode.Undefined };

    /// <summary>True for network trouble (timeouts, refused or dropped data connections), false for FTP answers like 550.</summary>
    public static bool IsTransient(Exception ex)
    {
        switch (ex)
        {
            case OperationCanceledException:
                return false;
            case WebException { Response: FtpWebResponse response } web when HasServerReply(web):
            {
                var code = (int)response.StatusCode;
                // A success code in an error means the transfer itself failed (e.g. the data socket after 227).
                return code < 400 || code is 421 or 425 or 426 or 450 or 451 || ex.InnerException is IOException or System.Net.Sockets.SocketException;
            }
            case WebException web:
                // ConnectFailure/NameResolutionFailure/Timeout without any server reply: the console is off or
                // unreachable, which retrying here would only drag out (the startup auto-connect handles that).
                return web.Status is WebExceptionStatus.ConnectionClosed or WebExceptionStatus.ReceiveFailure
                    or WebExceptionStatus.SendFailure or WebExceptionStatus.KeepAliveFailure or WebExceptionStatus.PipelineFailure;
            case IOException or System.Net.Sockets.SocketException or TimeoutException:
                return true;
            default:
                return false;
        }
    }

    /// <summary>Parses an NLST reply. Some servers send full paths or a LIST-style line; only the name is kept.</summary>
    public static IReadOnlyList<string> ParseNameList(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Select(line => LooksLikeListLine(line) ? line[(line.LastIndexOf(' ') + 1)..] : line)
            .Select(line => line.TrimEnd('/'))
            .Select(line => line.Contains('/') ? line[(line.LastIndexOf('/') + 1)..] : line)
            .Where(name => name is not ("." or ".." or ""))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    // "drwxrwxrwx 1 root root 0 Jan 1 00:00 name": a server that answers NLST like LIST.
    private static bool LooksLikeListLine(string line) =>
        System.Text.RegularExpressions.Regex.IsMatch(line, @"^[dl-][rwxsStT-]{9}\S*\s+\S");

    public async Task<byte[]?> DownloadAsync(string path, CancellationToken ct)
    {
        try
        {
            return await WithRetryAsync<byte[]?>(async () =>
            {
                var request = CreateRequest(path, WebRequestMethods.Ftp.DownloadFile);
                using var response = (FtpWebResponse)await request.GetResponseAsync().WaitAsync(ct);
                using var stream = response.GetResponseStream();
                using var memory = new MemoryStream();
                await stream.CopyToAsync(memory, ct);
                return memory.ToArray();
            }, ct);
        }
        catch (WebException ex) when (ex.Response is FtpWebResponse { StatusCode: FtpStatusCode.ActionNotTakenFileUnavailable })
        {
            return null;
        }
    }

    public Task UploadAsync(string path, byte[] data, CancellationToken ct) =>
        // Retrying a whole STOR is safe: the file is written again from the start (save.dat is checked afterwards).
        WithRetryAsync(async () =>
        {
            var request = CreateRequest(path, WebRequestMethods.Ftp.UploadFile);
            request.ContentLength = data.Length;
            await using (var stream = await request.GetRequestStreamAsync().WaitAsync(ct))
            {
                await stream.WriteAsync(data, ct);
            }

            using var response = (FtpWebResponse)await request.GetResponseAsync().WaitAsync(ct);
            return true;
        }, ct);

    /// <summary>
    /// Looks for SMM1 saves (all regions, all users, internal storage and USB) on the console.
    /// The result also says what was checked, so an empty search can be explained.
    /// </summary>
    public async Task<WiiUSaveSearchResult> FindSmmSavesAsync(CancellationToken ct)
    {
        var report = new List<string>();

        // The root listing proves the login works; a failure here is a real connection problem and is thrown.
        var rootEntries = await ListOrThrowAsync("/", ct);
        report.Add($"/ -> {Describe(rootEntries)}");

        var found = new List<WiiUSaveProfile>();
        var internalFound = false;
        foreach (var (storage, root) in SaveRoots)
        {
            // Once internal saves were found under one layout, other layouts of the same storage are aliases.
            if (storage.Length == 0 && internalFound)
            {
                continue;
            }

            var (titles, error) = await TryListAsync(root, ct);
            report.Add($"{root} -> {(error ?? Describe(titles))}");
            if (titles.Count == 0)
            {
                continue;
            }

            var before = found.Count;
            foreach (var (region, titleId) in SmmTitles)
            {
                var title = titles.FirstOrDefault(name => string.Equals(name, titleId, StringComparison.OrdinalIgnoreCase));
                if (title == null)
                {
                    continue;
                }

                await AddUsersAsync($"{root}/{title}/user", region, titleId, storage, found, report, ct);
            }

            if (storage.Length == 0 && found.Count > before)
            {
                internalFound = true;
            }
        }

        // Aroma ftpiiu without "Allow access to system files": only the running game's save is reachable.
        var restricted = found.Count == 0 && IsRestrictedAromaRoot(rootEntries) && !await CanSeeSystemFilesAsync(ct);
        if (found.Count == 0)
        {
            await AddRunningTitleSaveAsync(found, report, ct);
        }

        // Same save reachable under two USB layouts: keep the first.
        var unique = found
            .GroupBy(profile => profile.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
        return new WiiUSaveSearchResult(unique, report, rootEntries) { LooksLikeRestrictedAroma = restricted };
    }

    private async Task AddUsersAsync(
        string userRoot,
        string region,
        string titleId,
        string storage,
        List<WiiUSaveProfile> found,
        List<string> report,
        CancellationToken ct)
    {
        var (users, error) = await TryListAsync(userRoot, ct);
        report.Add($"{userRoot} -> {(error ?? Describe(users))}");
        foreach (var user in users.Where(name => !string.Equals(name, "common", StringComparison.OrdinalIgnoreCase)))
        {
            var (files, fileError) = await TryListAsync($"{userRoot}/{user}", ct);
            if (files.Any(name => string.Equals(name, "save.dat", StringComparison.OrdinalIgnoreCase)))
            {
                report.Add($"{userRoot}/{user} -> save.dat found");
                found.Add(new WiiUSaveProfile(region, titleId, user, $"{userRoot}/{user}", storage));
            }
            else
            {
                report.Add($"{userRoot}/{user} -> {fileError ?? "no save.dat"}");
            }
        }
    }

    /// <summary>
    /// /fs/vol/save is the save of the game running right now. It only counts as SMM1 when a user folder holds
    /// save.dat next to courseNNN folders, so another running game's save is never picked up.
    /// </summary>
    private async Task AddRunningTitleSaveAsync(List<WiiUSaveProfile> found, List<string> report, CancellationToken ct)
    {
        var (entries, error) = await TryListAsync(RunningTitleSaveRoot, ct);
        report.Add($"{RunningTitleSaveRoot} -> {(error ?? Describe(entries))}");
        if (entries.Count == 0)
        {
            return;
        }

        var userRoot = entries.Any(name => string.Equals(name, "user", StringComparison.OrdinalIgnoreCase))
            ? $"{RunningTitleSaveRoot}/user"
            : RunningTitleSaveRoot;
        var (users, _) = userRoot == RunningTitleSaveRoot ? (entries, null) : await TryListAsync(userRoot, ct);
        foreach (var user in users.Where(name => !string.Equals(name, "common", StringComparison.OrdinalIgnoreCase)))
        {
            var (files, _) = await TryListAsync($"{userRoot}/{user}", ct);
            var isSmm = files.Any(name => string.Equals(name, "save.dat", StringComparison.OrdinalIgnoreCase))
                        && files.Any(IsCourseFolderName);
            report.Add($"{userRoot}/{user} -> {(isSmm ? "SMM1 save of the running game" : "not an SMM1 save")}");
            if (isSmm)
            {
                found.Add(new WiiUSaveProfile("?", "running", user, $"{userRoot}/{user}", "running game"));
            }
        }
    }

    private static bool IsCourseFolderName(string name) =>
        name.Length == 9 && name.StartsWith("course", StringComparison.OrdinalIgnoreCase) && name[6..].All(char.IsAsciiDigit);

    // Aroma ftpiiu shows /fs (and maybe a few virtual folders); FTPiiU Everywhere shows storage_mlc etc. at the root.
    private static bool IsRestrictedAromaRoot(IReadOnlyList<string> rootEntries) =>
        rootEntries.Any(name => string.Equals(name, "fs", StringComparison.OrdinalIgnoreCase));

    private async Task<bool> CanSeeSystemFilesAsync(CancellationToken ct)
    {
        var (entries, _) = await TryListAsync("/fs/vol", ct);
        return entries.Any(name => name.StartsWith("storage_", StringComparison.OrdinalIgnoreCase));
    }

    private static string Describe(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "empty",
        <= 12 => string.Join(", ", names),
        _ => $"{string.Join(", ", names.Take(12))}, ... ({names.Count} entries)"
    };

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
    /// Writes a course folder (e.g. course081) of the save on the console from <paramref name="localFolder"/>:
    /// creates the folder if needed, uploads every course file that exists locally, deletes the ones that don't,
    /// and reads each upload back to compare its hash. save.dat is not touched here.
    /// </summary>
    public async Task UploadCourseAsync(
        WiiUSaveProfile profile,
        string folderName,
        string localFolder,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(folderName, "^course[0-9]{3}$"))
        {
            throw new ArgumentException($"Not a course folder: {folderName}", nameof(folderName));
        }

        var remoteFolder = $"{profile.RemotePath}/{folderName}";
        await MakeDirectoryAsync(remoteFolder, ct);
        foreach (var file in CourseFiles)
        {
            ct.ThrowIfCancellationRequested();
            var local = Path.Combine(localFolder, file);
            var remote = $"{remoteFolder}/{file}";
            if (!File.Exists(local))
            {
                await DeleteAsync(remote, ct);
                continue;
            }

            progress?.Report(file);
            var data = await File.ReadAllBytesAsync(local, ct);
            for (var attempt = 1; ; attempt++)
            {
                await UploadAsync(remote, data, ct);
                var back = await DownloadAsync(remote, ct);
                if (back != null && Hash(back) == Hash(data))
                {
                    break;
                }

                if (attempt == 2)
                {
                    throw new IOException($"{folderName}/{file} on the console does not match after uploading twice.");
                }
            }
        }
    }

    /// <summary>Creates a folder; one that already exists is fine.</summary>
    private async Task MakeDirectoryAsync(string path, CancellationToken ct)
    {
        try
        {
            await WithRetryAsync(async () =>
            {
                var request = CreateRequest(path, WebRequestMethods.Ftp.MakeDirectory);
                using var response = (FtpWebResponse)await request.GetResponseAsync().WaitAsync(ct);
                return true;
            }, ct);
        }
        catch (WebException ex) when (ex.Response is FtpWebResponse { StatusCode: FtpStatusCode.ActionNotTakenFileUnavailable })
        {
            // 550: usually "already exists". If it really failed, the upload right after reports it.
        }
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
