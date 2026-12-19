using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SMMDownloader.Avalonia.Services;

/// <summary>How a prepared restore went at the start of the app.</summary>
public sealed record RestoreOutcome(string BackupName, int FileCount, Exception? Error);

/// <summary>
/// Restores a backup in two steps, because the running app keeps its data open and would write over it: first the ZIP
/// is checked and unpacked next to the data folder, then the next start puts the files in place before anything is
/// loaded. Files the backup does not contain stay as they are.
/// </summary>
public sealed class RestoreService(string dataDirectory)
{
    private const string MarkerName = "restore.json";
    private const string DataPrefix = "Data/";
    private const string CemuPrefix = "CemuSave/";

    private sealed record Marker(string BackupName, string? CemuUserRoot);

    private string PendingDirectory => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataDirectory))!, "RestorePending");

    /// <summary>What a backup contains, or null when the file is not a backup of this app.</summary>
    public static BackupManifest? ReadManifest(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            if (zip.GetEntry("backup-info.json") is not { } entry)
            {
                return null;
            }

            using var stream = entry.Open();
            return JsonSerializer.Deserialize<BackupManifest>(stream) is { App: "SMM1 Level Downloader" } manifest ? manifest : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Unpacks the backup for the next start. With <paramref name="cemuUserRoot"/> the Cemu save is restored too.</summary>
    public async Task PrepareAsync(string zipPath, string? cemuUserRoot, CancellationToken ct)
    {
        if (ReadManifest(zipPath) == null)
        {
            throw new InvalidDataException("This file is not a backup of the SMM1 Level Downloader.");
        }

        DeletePending();
        try
        {
            Directory.CreateDirectory(PendingDirectory);
            var root = Path.GetFullPath(PendingDirectory) + Path.DirectorySeparatorChar;
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in zip.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    var wanted = entry.FullName.StartsWith(DataPrefix, StringComparison.Ordinal)
                        ? BackupService.IsBackedUp(entry.FullName[DataPrefix.Length..])
                        : cemuUserRoot != null && entry.FullName.StartsWith(CemuPrefix, StringComparison.Ordinal);
                    if (!wanted || entry.FullName.EndsWith('/'))
                    {
                        continue;
                    }

                    // ".." could leave the folder, or put a file into the other section
                    var target = Path.GetFullPath(Path.Combine(root, entry.FullName));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || entry.FullName.Split('/', '\\').Contains(".."))
                    {
                        throw new InvalidDataException($"The backup contains an invalid path: {entry.FullName}");
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await using (var input = entry.Open())
                    await using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        await input.CopyToAsync(output, ct).ConfigureAwait(false);
                    }

                    File.SetLastWriteTime(target, entry.LastWriteTime.LocalDateTime);
                }
            }

            // written last: without it the next start ignores the folder
            await File.WriteAllTextAsync(Path.Combine(PendingDirectory, MarkerName),
                JsonSerializer.Serialize(new Marker(Path.GetFileName(zipPath), cemuUserRoot)), ct).ConfigureAwait(false);
        }
        catch
        {
            DeletePending();
            throw;
        }
    }

    /// <summary>Call before the app loads its data. Returns null when nothing was prepared.</summary>
    public RestoreOutcome? ApplyPending()
    {
        var markerPath = Path.Combine(PendingDirectory, MarkerName);
        if (!File.Exists(markerPath))
        {
            return null;
        }

        var name = "";
        var count = 0;
        try
        {
            var marker = JsonSerializer.Deserialize<Marker>(File.ReadAllText(markerPath))!;
            name = marker.BackupName;
            // one try only: a later start must not put old files over newer ones
            File.Delete(markerPath);
            KeepCurrentSections();
            count += CopyOver(Path.Combine(PendingDirectory, "Data"), dataDirectory);
            if (marker.CemuUserRoot != null)
            {
                count += CopyOver(Path.Combine(PendingDirectory, "CemuSave"), marker.CemuUserRoot);
            }

            DeletePending();
            return new RestoreOutcome(name, count, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new RestoreOutcome(name, count, ex);
        }
    }

    public void DeletePending()
    {
        if (Directory.Exists(PendingDirectory))
        {
            Directory.Delete(PendingDirectory, recursive: true);
        }
    }

    /// <summary>
    /// The installation's identity, its archive pauses and the backup settings belong to now, not to the time of the
    /// backup: a pause must not be forgotten, and two computers must not end up with the same identity.
    /// </summary>
    private void KeepCurrentSections()
    {
        var current = Path.Combine(dataDirectory, "data.json");
        var restored = Path.Combine(PendingDirectory, "Data", "data.json");
        if (!File.Exists(current) || !File.Exists(restored) ||
            JsonNode.Parse(File.ReadAllText(current)) is not JsonObject now ||
            JsonNode.Parse(File.ReadAllText(restored)) is not JsonObject old)
        {
            return;
        }

        foreach (var section in new[] { "contribute", "backup" })
        {
            if (now[section] is { } value)
            {
                old[section] = value.DeepClone();
            }
        }

        File.WriteAllText(restored, old.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static int CopyOver(string source, string target)
    {
        if (!Directory.Exists(source))
        {
            return 0;
        }

        var count = 0;
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
            count++;
        }

        return count;
    }
}
