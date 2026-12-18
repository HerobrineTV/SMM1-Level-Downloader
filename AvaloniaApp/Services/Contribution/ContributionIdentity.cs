using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SMMDownloader.Avalonia.Models;

namespace SMMDownloader.Avalonia.Services.Contribution;

/// <summary>
/// Who this installation is towards the contribution server. The id and token come from the server.
/// A copy lives outside the data folder (Roaming AppData on Windows, ~/.config on Linux), and the server
/// also knows a salted hash of the operating system's machine id, so a reinstall or a deleted data folder
/// gets the same installation back. In an open source app none of this is impossible to change; it only
/// makes a fresh identity costly, the real protection is the server's check of every upload.
/// </summary>
public static class ContributionIdentity
{
    /// <summary>Hashed with the machine id so the value is useless outside this app.</summary>
    private const string Salt = "SMM1-Level-Downloader/contribute/v1:";

    public static string MirrorPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SMM1-Level-Downloader",
        "contribution.json");

    /// <summary>SHA-256 (hex) of the salted machine id; a random id stored next to the mirror if the OS has none.</summary>
    public static string MachineHash()
    {
        var id = ReadMachineId() ?? FallbackId();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Salt + id.Trim().ToLowerInvariant()))).ToLowerInvariant();
    }

    private static string? ReadMachineId()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
                return key?.GetValue("MachineGuid") as string;
            }

            foreach (var file in new[] { "/etc/machine-id", "/var/lib/dbus/machine-id" })
            {
                if (File.Exists(file))
                {
                    var text = File.ReadAllText(file).Trim();
                    if (text.Length > 0)
                    {
                        return text;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Warning($"Machine id not readable: {ex.Message}", "Contribute");
        }

        return null;
    }

    private static string FallbackId()
    {
        var file = Path.Combine(Path.GetDirectoryName(MirrorPath)!, "machine-id");
        try
        {
            if (File.Exists(file))
            {
                return File.ReadAllText(file);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var id = Guid.NewGuid().ToString("N");
            File.WriteAllText(file, id);
            return id;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "unknown";
        }
    }

    /// <summary>Fills empty settings from the mirror (data folder deleted or moved).</summary>
    public static void Restore(ContributeSettings settings)
    {
        if (!string.IsNullOrEmpty(settings.InstanceId) && !string.IsNullOrEmpty(settings.Token))
        {
            return;
        }

        try
        {
            if (!File.Exists(MirrorPath))
            {
                return;
            }

            var saved = JsonSerializer.Deserialize<Mirror>(File.ReadAllText(MirrorPath));
            if (saved is { InstanceId.Length: > 0, Token.Length: > 0 })
            {
                settings.InstanceId = saved.InstanceId;
                settings.Token = saved.Token;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Warning($"Contribution id copy not readable: {ex.Message}", "Contribute");
        }
    }

    public static void Save(ContributeSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MirrorPath)!);
            File.WriteAllText(MirrorPath, JsonSerializer.Serialize(new Mirror(settings.InstanceId, settings.Token)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning($"Contribution id copy not written: {ex.Message}", "Contribute");
        }
    }

    private sealed record Mirror(string InstanceId, string Token);
}
