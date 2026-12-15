namespace SMMDownloader.Avalonia.Tests;

/// <summary>
/// Optional real packages from the local app data folder (never committed). Tests that use them
/// return early when the folder does not exist, so the suite also runs on a clean machine.
/// </summary>
internal static class LocalFixtures
{
    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SMM1-Level-Downloader", "Data");

    public static IReadOnlyList<string> OfficialPackages()
    {
        var folder = Path.Combine(DataDirectory, "OfficialCourses", "OriginalFiles");
        return Directory.Exists(folder) ? Directory.GetFiles(folder).OrderBy(path => path).ToList() : [];
    }
}
