using System.Globalization;
using System.Xml.Linq;

namespace SMMDownloader.LocalServer;

/// <summary>What Cemu still needs before it can go online with the local server.</summary>
public sealed record CemuSetupStatus(
    string ConfigDirectory,
    string UserDataDirectory,
    bool NetworkFileWritten,
    bool ServiceSelected,
    uint? PersistentId,
    IReadOnlyList<string> MissingOnlineFiles)
{
    /// <summary>Cemu only allows online mode with the console's own otp.bin, seeprom.bin and certificate dumps.</summary>
    public bool HasOnlineFiles => MissingOnlineFiles.Count == 0;
    public bool Ready => NetworkFileWritten && ServiceSelected && HasOnlineFiles;
}

/// <summary>
/// Points Cemu at the local server: network_services.xml ("Custom" network) and the account's network
/// service. Paths follow Cemu's rules: a "portable" folder or a settings.xml next to Cemu.exe, otherwise
/// %APPDATA%\Cemu on Windows and the XDG folders on Linux. Existing files are backed up once.
/// </summary>
public static class CemuSetup
{
    public const string NetworkName = "SMM1 Level Downloader (local)";
    private const int CustomService = 3;

    // Cemu allows online mode only with the console's own otp.bin, seeprom.bin and the certificate folders of
    // system title 0005001b-10054000 (iosuCrypt_checkRequirementsForOnlineMode). They are never shipped with the app.
    private static readonly string[] CertificateFolders = ["ccerts", "scerts"];

    /// <summary>Config and user data folders of the Cemu installation in <paramref name="cemuDirectory"/>.</summary>
    public static (string Config, string UserData) ResolvePaths(string cemuDirectory)
    {
        var portable = Path.Combine(cemuDirectory, "portable");
        if (Directory.Exists(portable)) return (portable, portable);
        if (File.Exists(Path.Combine(cemuDirectory, "settings.xml"))) return (cemuDirectory, cemuDirectory);
        if (OperatingSystem.IsWindows())
        {
            var roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Cemu");
            return (roaming, roaming);
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c ? c : Path.Combine(home, ".config");
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d ? d : Path.Combine(home, ".local", "share");
        return (Path.Combine(config, "Cemu"), Path.Combine(data, "Cemu"));
    }

    public static CemuSetupStatus Check(string cemuDirectory, LocalServerOptions options)
    {
        var (config, userData) = ResolvePaths(cemuDirectory);
        var networkFile = Path.Combine(config, "network_services.xml");
        var networkOk = File.Exists(networkFile) && ReadAct(networkFile) == AccountUrl(options);

        uint? persistentId = null;
        var serviceOk = false;
        var settings = Path.Combine(config, "settings.xml");
        if (File.Exists(settings))
        {
            var doc = XDocument.Load(settings);
            persistentId = ParseId(doc.Root?.Element("Account")?.Element("PersistentId")?.Value);
            serviceOk = persistentId is { } id && doc.Root?.Element("AccountService")?.Elements("SelectedService")
                .Any(e => ParseId((string?)e.Attribute("PersistentId")) == id && (string?)e.Attribute("Service") == "3") == true;
        }

        return new CemuSetupStatus(config, userData, networkOk, serviceOk, persistentId, MissingOnlineFiles(userData, settings));
    }

    /// <summary>Writes network_services.xml and selects the custom network for Cemu's active account. Cemu must be closed.</summary>
    public static CemuSetupStatus Apply(string cemuDirectory, LocalServerOptions options)
    {
        var (config, _) = ResolvePaths(cemuDirectory);
        Directory.CreateDirectory(config);

        var networkFile = Path.Combine(config, "network_services.xml");
        BackupOnce(networkFile);
        var act = AccountUrl(options);
        new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XElement("content",
                new XElement("networkname", NetworkName),
                new XElement("disablesslverification", "1"),
                new XElement("urls",
                    new XElement("act", act),
                    // The game only needs the account service; the shop and other services stay unreachable.
                    new XElement("ecs", act), new XElement("nus", act), new XElement("ias", act),
                    new XElement("ccsu", act), new XElement("ccs", act), new XElement("idbe", act),
                    new XElement("boss", act), new XElement("tagaya", act), new XElement("olv", act))))
            .Save(networkFile);

        var settings = Path.Combine(config, "settings.xml");
        if (File.Exists(settings))
        {
            BackupOnce(settings);
            var doc = XDocument.Load(settings);
            var root = doc.Root!;
            if (ParseId(root.Element("Account")?.Element("PersistentId")?.Value) is { } id)
            {
                var services = root.Element("AccountService");
                if (services == null) root.Add(services = new XElement("AccountService"));
                var entry = services.Elements("SelectedService").FirstOrDefault(e => ParseId((string?)e.Attribute("PersistentId")) == id);
                if (entry == null) services.Add(entry = new XElement("SelectedService", new XAttribute("PersistentId", id)));
                entry.SetAttributeValue("Service", CustomService);
                doc.Save(settings);
            }
        }
        return Check(cemuDirectory, options);
    }

    private static string AccountUrl(LocalServerOptions options) => $"http://{options.Host}:{options.HttpPort}";

    private static string? ReadAct(string file)
    {
        try { return XDocument.Load(file).Root?.Element("urls")?.Element("act")?.Value.Trim(); }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException) { return null; }
    }

    private static uint? ParseId(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        // Cemu writes the persistent id as a decimal number; older builds used hex.
        if (uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var dec) && dec >= 0x80000001) return dec;
        return uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) ? hex : null;
    }

    private static List<string> MissingOnlineFiles(string userData, string settingsFile)
    {
        var missing = new List<string>();
        if (!HasSize(Path.Combine(userData, "otp.bin"), 1024)) missing.Add("otp.bin");
        if (!HasSize(Path.Combine(userData, "seeprom.bin"), 512)) missing.Add("seeprom.bin");

        var mlc = Path.Combine(userData, "mlc01");
        if (File.Exists(settingsFile))
        {
            try
            {
                var custom = XDocument.Load(settingsFile).Root?.Element("mlc_path")?.Value;
                if (!string.IsNullOrWhiteSpace(custom)) mlc = custom;
            }
            catch (Exception ex) when (ex is IOException or System.Xml.XmlException) { }
        }
        var content = Path.Combine(mlc, "sys", "title", "0005001b", "10054000", "content");
        foreach (var folder in CertificateFolders)
        {
            var path = Path.Combine(content, folder);
            if (!Directory.Exists(path) || !Directory.EnumerateFiles(path).Any())
                missing.Add($"mlc01/sys/title/0005001b/10054000/content/{folder}");
        }
        return missing;
    }

    private static bool HasSize(string path, long size) => File.Exists(path) && new FileInfo(path).Length == size;

    private static void BackupOnce(string path)
    {
        var backup = path + ".before-smm-downloader";
        if (File.Exists(path) && !File.Exists(backup)) File.Copy(path, backup);
    }
}
