using System.Reflection;

namespace SMMDownloader.Avalonia.Services;

/// <summary>
/// Release builds are a single executable now. An update from an older release copies it over the
/// old install, which leaves the runtime and DLL files of the old layout beside it. This removes
/// exactly those files (the names are listed in Assets/legacy-layout-files.txt), nothing else.
/// </summary>
public static class LegacyLayoutCleanup
{
    public static void Run()
    {
        try
        {
            // Only a single-file build has no assembly location; a normal build still needs these files.
            if (!string.IsNullOrEmpty(typeof(LegacyLayoutCleanup).Assembly.Location))
            {
                return;
            }

            var directory = Path.GetDirectoryName(Environment.ProcessPath);
            if (string.IsNullOrEmpty(directory))
            {
                return;
            }

            DeleteListedFiles(directory, ReadFileList());
        }
        catch
        {
            // Leftover files are harmless; never keep the app from starting.
        }
    }

    internal static IReadOnlyList<string> ReadFileList()
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("SMMDownloader.Avalonia.legacy-layout-files.txt");
        if (stream == null)
        {
            return [];
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
    }

    internal static int DeleteListedFiles(string directory, IEnumerable<string> fileNames)
    {
        var deleted = 0;
        foreach (var name in fileNames)
        {
            // Plain file names only, so the list can never reach outside the install folder.
            if (name.Length == 0 || name != Path.GetFileName(name))
            {
                continue;
            }

            var path = Path.Combine(directory, name);
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                    deleted++;
                }
            }
            catch
            {
                // A file in use or without permission stays; it is not needed any more.
            }
        }

        return deleted;
    }
}
