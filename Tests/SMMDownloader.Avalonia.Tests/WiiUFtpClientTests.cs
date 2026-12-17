using System.Net;
using System.Net.Sockets;
using System.Text;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia.Tests;

/// <summary>Save search against a small in-memory FTP server that mimics the Wii U FTP servers' layouts.</summary>
public sealed class WiiUFtpClientTests
{
    private static readonly byte[] Save = [1, 2, 3, 4];

    [Theory]
    [InlineData("/fs/vol/storage_mlc01/usr/save/00050000", "1018dc00", "US", "")] // Aroma ftpiiu, system files on
    [InlineData("/storage_mlc/usr/save/00050000", "1018DD00", "EU", "")] // FTPiiU Everywhere, upper case
    [InlineData("/storage_usb/usr/save/00050000", "1018db00", "JP", "USB")] // save on a USB drive
    public async Task FindsSaveInEveryLayout(string root, string titleId, string region, string storage)
    {
        using var server = new FakeFtpServer();
        server.AddFile($"{root}/{titleId}/user/80000001/save.dat", Save);
        server.AddFile($"{root}/{titleId}/user/80000001/course000/course_data.cdt", Save);
        server.AddFile($"{root}/{titleId}/user/common/x.bin", Save);

        var result = await new WiiUFtpClient("127.0.0.1", server.Port, null, null).FindSmmSavesAsync(CancellationToken.None);

        var profile = Assert.Single(result.Profiles);
        Assert.Equal(region, profile.Region);
        Assert.Equal(storage, profile.Storage);
        Assert.Equal("80000001", profile.User);
        Assert.Equal($"{root}/{titleId}/user/80000001", profile.RemotePath);
    }

    [Fact]
    public async Task RestrictedAromaWithoutSmmRunningExplainsItself()
    {
        using var server = new FakeFtpServer();
        server.AddFile("/fs/vol/external01/wiiu/apps/x.rpx", Save);
        server.AddFile("/fs/vol/content/meta.xml", Save);
        server.AddFile("/fs/vol/save/80000001/other.bin", Save);

        var result = await new WiiUFtpClient("127.0.0.1", server.Port, null, null).FindSmmSavesAsync(CancellationToken.None);

        Assert.Empty(result.Profiles);
        Assert.True(result.LooksLikeRestrictedAroma);
        Assert.True(result.Report.Any(line => line.StartsWith("/fs/vol/storage_mlc01/usr/save/00050000 -> ", StringComparison.Ordinal)), string.Join(" | ", result.Report));
    }

    [Fact]
    public async Task RestrictedAromaFindsTheRunningSmmSave()
    {
        using var server = new FakeFtpServer();
        server.AddFile("/fs/vol/save/80000001/save.dat", Save);
        server.AddFile("/fs/vol/save/80000001/course000/course_data.cdt", Save);

        var client = new WiiUFtpClient("127.0.0.1", server.Port, null, null);
        var result = await client.FindSmmSavesAsync(CancellationToken.None);

        var profile = Assert.Single(result.Profiles);
        Assert.Equal("/fs/vol/save/80000001", profile.RemotePath);
        Assert.Equal(Save, await client.DownloadAsync($"{profile.RemotePath}/save.dat", CancellationToken.None));
    }

    [Fact]
    public async Task RetriesWhenTheDataConnectionFails()
    {
        using var server = new FakeFtpServer();
        server.AddFile("/a/save.dat", Save);
        server.FailNextTransfers = 2; // like the Wii U running out of data sockets

        var data = await new WiiUFtpClient("127.0.0.1", server.Port, null, null).DownloadAsync("/a/save.dat", CancellationToken.None);

        Assert.Equal(Save, data);
    }

    [Fact]
    public async Task MissingFileIsNotRetried()
    {
        using var server = new FakeFtpServer();
        server.AddFile("/a/x.bin", Save);

        Assert.Null(await new WiiUFtpClient("127.0.0.1", server.Port, null, null).DownloadAsync("/a/missing.bin", CancellationToken.None));
    }

    [Fact]
    public async Task OfflineConsoleIsReportedAsUnreachable()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop(); // nothing listens there now

        var ex = await Assert.ThrowsAnyAsync<Exception>(() =>
            new WiiUFtpClient("127.0.0.1", port, null, null).FindSmmSavesAsync(CancellationToken.None));

        Assert.True(WiiUFtpClient.IsUnreachable(ex), ex.ToString());
        Assert.False(WiiUFtpClient.IsTransient(ex));
    }

    [Fact]
    public async Task UploadsACourseFolderAndRemovesFilesItDoesNotHave()
    {
        using var server = new FakeFtpServer();
        const string user = "/fs/vol/save/80000001";
        server.AddFile($"{user}/save.dat", Save);
        server.AddFile($"{user}/course003/course_data_sub.cdt", Save); // old course had a sub area, the new one not
        var local = Directory.CreateTempSubdirectory("ftpcourse").FullName;
        try
        {
            byte[] main = [9, 8, 7];
            File.WriteAllBytes(Path.Combine(local, "course_data.cdt"), main);
            File.WriteAllBytes(Path.Combine(local, "thumbnail0.tnl"), [5]);
            var client = new WiiUFtpClient("127.0.0.1", server.Port, null, null);
            var profile = new WiiUSaveProfile("EU", "1018dd00", "80000001", user);

            await client.UploadCourseAsync(profile, "course003", local, null, CancellationToken.None);
            await client.UploadCourseAsync(profile, "course004", local, null, CancellationToken.None); // new folder

            Assert.Equal(main, await client.DownloadAsync($"{user}/course003/course_data.cdt", CancellationToken.None));
            Assert.Null(await client.DownloadAsync($"{user}/course003/course_data_sub.cdt", CancellationToken.None));
            Assert.Equal(main, await client.DownloadAsync($"{user}/course004/course_data.cdt", CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                client.UploadCourseAsync(profile, "../save.dat", local, null, CancellationToken.None));
        }
        finally
        {
            Directory.Delete(local, true);
        }
    }

    [Fact]
    public void ParsesFullPathsAndListLines()
    {
        var names = WiiUFtpClient.ParseNameList(
            "/fs/vol/a/1018dc00\r\ndrwxrwxrwx 1 root root 0 Jan  1 00:00 1018dd00\r\n.\r\n..\r\ncourse000/\r\n");
        Assert.Equal(["1018dc00", "1018dd00", "course000"], names);
    }

    /// <summary>Just enough FTP (USER, PASS, PWD, CWD, TYPE, PASV, NLST, RETR, STOR, DELE) for FtpWebRequest.</summary>
    private sealed class FakeFtpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
        private readonly CancellationTokenSource _cts = new();

        public FakeFtpServer()
        {
            _listener.Start();
            _ = AcceptLoopAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        /// <summary>How many of the next NLST/RETR/STOR are answered with 425 instead of opening the data connection.</summary>
        public int FailNextTransfers;

        public void AddFile(string path, byte[] data)
        {
            lock (_files)
            {
                _files[path] = data;
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch (Exception)
                {
                    return;
                }

                _ = Task.Run(() => SessionAsync(client));
            }
        }

        private bool IsDirectory(string path)
        {
            lock (_files)
            {
                return path == "/" || _files.Keys.Any(file => file.StartsWith(path.TrimEnd('/') + "/", StringComparison.Ordinal));
            }
        }

        private List<string> Children(string dir)
        {
            var prefix = dir.TrimEnd('/') + "/";
            lock (_files)
            {
                return _files.Keys
                    .Where(file => file.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(file => file[prefix.Length..].Split('/')[0])
                    .Distinct()
                    .ToList();
            }
        }

        private static string Resolve(string cwd, string arg)
        {
            var path = arg.StartsWith('/') ? arg : cwd.TrimEnd('/') + "/" + arg;
            var parts = new List<string>();
            foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
                else if (part != ".") parts.Add(part);
            }

            return "/" + string.Join('/', parts);
        }

        private async Task SessionAsync(TcpClient client)
        {
            using var _ = client;
            var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.ASCII);
            var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
            var cwd = "/";
            TcpListener? pasv = null;
            await writer.WriteLineAsync("220 fake wii u");
            while (await reader.ReadLineAsync() is { } line)
            {
                var space = line.IndexOf(' ');
                var cmd = (space < 0 ? line : line[..space]).ToUpperInvariant();
                var arg = space < 0 ? "" : line[(space + 1)..];
                switch (cmd)
                {
                    case "USER": await writer.WriteLineAsync("331 ok"); break;
                    case "PASS": await writer.WriteLineAsync("230 ok"); break;
                    case "PWD": await writer.WriteLineAsync($"257 \"{cwd}\""); break;
                    case "TYPE": case "OPTS": await writer.WriteLineAsync("200 ok"); break;
                    case "CWD":
                        var target = Resolve(cwd, arg);
                        if (IsDirectory(target)) { cwd = target; await writer.WriteLineAsync("250 ok"); }
                        else await writer.WriteLineAsync("550 not found");
                        break;
                    case "PASV":
                        pasv = new TcpListener(IPAddress.Loopback, 0);
                        pasv.Start();
                        var port = ((IPEndPoint)pasv.LocalEndpoint).Port;
                        await writer.WriteLineAsync($"227 Entering Passive Mode (127,0,0,1,{port / 256},{port % 256})");
                        break;
                    case "NLST":
                    case "RETR":
                    case "STOR":
                        await TransferAsync(cmd, Resolve(cwd, arg), pasv!, writer);
                        pasv = null;
                        break;
                    case "MKD":
                        var dir = Resolve(cwd, arg);
                        if (IsDirectory(dir)) await writer.WriteLineAsync("550 exists");
                        else { AddFile(dir + "/.keep", []); await writer.WriteLineAsync("257 created"); }
                        break;
                    case "DELE":
                        lock (_files) _files.Remove(Resolve(cwd, arg));
                        await writer.WriteLineAsync("250 ok");
                        break;
                    case "QUIT": await writer.WriteLineAsync("221 bye"); return;
                    default: await writer.WriteLineAsync("502 not implemented"); break;
                }
            }
        }

        private async Task TransferAsync(string cmd, string path, TcpListener pasv, StreamWriter writer)
        {
            byte[]? data = null;
            if (Interlocked.Decrement(ref FailNextTransfers) >= 0)
            {
                pasv.Stop();
                await writer.WriteLineAsync("425 Can't open data connection");
                return;
            }

            if (cmd == "NLST")
            {
                if (!IsDirectory(path)) { pasv.Stop(); await writer.WriteLineAsync("550 not found"); return; }
                data = Encoding.ASCII.GetBytes(string.Concat(Children(path).Select(name => name + "\r\n")));
            }
            else if (cmd == "RETR")
            {
                lock (_files) _files.TryGetValue(path, out data);
                if (data == null) { pasv.Stop(); await writer.WriteLineAsync("550 not found"); return; }
            }

            await writer.WriteLineAsync("150 opening data connection");
            using (var dataClient = await pasv.AcceptTcpClientAsync())
            await using (var dataStream = dataClient.GetStream())
            {
                if (cmd == "STOR")
                {
                    using var memory = new MemoryStream();
                    await dataStream.CopyToAsync(memory);
                    AddFile(path, memory.ToArray());
                }
                else
                {
                    await dataStream.WriteAsync(data!);
                }
            }

            pasv.Stop();
            await writer.WriteLineAsync("226 done");
        }
    }
}
