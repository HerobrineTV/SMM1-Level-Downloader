using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SMMDownloader.Avalonia.Models;
using SMMDownloader.Avalonia.Services;
using SMMDownloader.Avalonia.Services.Thumbnails;
using SMMDownloader.LocalServer;

namespace SMMDownloader.Avalonia;

/// <summary>
/// Local Super Mario Maker server (C# port of SmmServer): Cemu connects to it instead of Nintendo's servers and
/// gets courses from the level API. 100 Mario and Course World show courses whose original file is cached;
/// "Show in game" puts search results into the Course World highlights.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// The local server is not part of the release yet: no tab, no "Show in game", and a saved "Start with the app"
    /// is ignored. The saved settings stay as they are. Set to true to bring it back.
    /// </summary>
    internal static readonly bool LocalServerAvailable = false;

    private const int LocalServerLogLimit = 300;

    private readonly ObservableCollection<string> _localServerLog = [];
    private LocalSmmServer? _localServer;
    private DispatcherTimer? _localServerTimer;
    private bool _isLoadingLocalServerUi = true;

    private bool LocalServerRunning => _localServer?.IsRunning == true;

    private void InitializeLocalServerUi()
    {
        LocalServerTab.IsVisible = LocalServerAvailable;
        if (!LocalServerAvailable)
        {
            return;
        }

        _isLoadingLocalServerUi = true;
        LocalServerLogListBox.ItemsSource = _localServerLog;
        LocalServerAutoStartCheckBox.IsChecked = _settings.LocalServerAutoStart;
        if (_settings.LocalServerNoUpdate)
        {
            _settings.LocalServerGameVersion = "1.00";
            _settings.LocalServerNoUpdate = false;
            _store.SaveSettings(_settings);
        }
        var versions = SMMDownloader.LocalServer.LocalServerOptions.GameVersions;
        LocalServerGameVersionComboBox.ItemsSource = versions
            .Select(v => $"{v.Version} ({v.Released.ToString("d", CultureInfo.CurrentCulture)})").ToList();
        var selected = versions.ToList().FindIndex(v => v.Version == _settings.LocalServerGameVersion);
        LocalServerGameVersionComboBox.SelectedIndex = selected < 0 ? versions.Count - 1 : selected;
        LocalServerNnidTextBox.Text = _settings.LocalServerNnid;
        _isLoadingLocalServerUi = false;
        ApplyLocalServerTexts();
        RefreshCemuSetupStatus();
        if (_settings.LocalServerAutoStart)
        {
            StartLocalServer();
        }
    }

    private LocalServerOptions LocalServerOptions => new()
    {
        CacheDirectory = Path.Combine(_paths.DataDirectory, "LocalServer", "Courses"),
        OwnNnid = string.IsNullOrWhiteSpace(_settings.LocalServerNnid) ? null : _settings.LocalServerNnid.Trim(),
        LatestCourseDate = SMMDownloader.LocalServer.LocalServerOptions.LatestCourseDateFor(_settings.LocalServerGameVersion),
        ApiBaseUrl = _settings.UseApiLink && !string.IsNullOrWhiteSpace(_settings.ApiLink) ? _settings.ApiLink : LocalServer.Courses.LevelApi.DefaultBaseUrl
    };

    private void StartLocalServer()
    {
        if (!LocalServerAvailable || LocalServerRunning) return;
        var log = new ServerLog();
        log.Written += entry => Dispatcher.UIThread.Post(() => AddLocalServerLog(entry));
        var server = new LocalSmmServer(LocalServerOptions, log, new PreviewArchiveBudget(_previewPolicy));
        server.Catalog.Thumbnails = LocalServerThumbnailsAsync;
        try
        {
            server.Start();
        }
        catch (Exception ex)
        {
            server.Dispose();
            AppLog.Error("Local server failed to start", ex);
            AddLocalServerLog(new ServerLogEntry(DateTime.Now, ServerLogLevel.Error, "Server",
                string.Format(CultureInfo.InvariantCulture, LS("LocalServerStartFailed"), ex.Message)));
            UpdateLocalServerUi();
            return;
        }

        _localServer = server;
        _localServerTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _localServerTimer.Tick -= LocalServerTimer_OnTick;
        _localServerTimer.Tick += LocalServerTimer_OnTick;
        _localServerTimer.Start();
        UpdateLocalServerUi();
    }

    private void StopLocalServer()
    {
        _localServerTimer?.Stop();
        _localServer?.Dispose();
        _localServer = null;
        UpdateLocalServerUi();
    }

    private void LocalServerTimer_OnTick(object? sender, EventArgs e) => UpdateLocalServerCourses();

    private void AddLocalServerLog(ServerLogEntry entry)
    {
        _localServerLog.Add($"{entry.Time:HH:mm:ss}  {entry.Source,-9} {entry.Message}");
        while (_localServerLog.Count > LocalServerLogLimit)
        {
            _localServerLog.RemoveAt(0);
        }
        LocalServerLogListBox.ScrollIntoView(_localServerLog.Count - 1);
    }

    private void UpdateLocalServerUi()
    {
        var running = LocalServerRunning;
        var options = _localServer?.Options ?? LocalServerOptions;
        LocalServerStartButton.Content = LS(running ? "LocalServerStop" : "LocalServerStart");
        LocalServerStatusText.Text = running
            ? string.Format(CultureInfo.InvariantCulture, LS("LocalServerRunning"), options.Host, options.HttpPort)
            : LS("LocalServerStopped");
        ShowInGameButton.IsVisible = running;
        UpdateLocalServerCourses();
    }

    private void UpdateLocalServerCourses()
    {
        var catalog = _localServer?.Catalog;
        if (catalog == null)
        {
            LocalServerCoursesText.Text = LS("LocalServerCoursesOff");
            return;
        }

        var counts = new int[4];
        foreach (var entry in catalog.Store.All)
        {
            counts[entry.Level.Difficulty]++;
        }
        LocalServerCoursesText.Text = string.Format(CultureInfo.InvariantCulture, LS("LocalServerCoursesCount"),
            catalog.Store.Count, counts[0], counts[1], counts[2], counts[3]);
    }

    private void RefreshCemuSetupStatus()
    {
        var cemuDirectory = _cemuSaveService.ResolveCemuDirectory();
        if (string.IsNullOrWhiteSpace(cemuDirectory))
        {
            LocalServerCemuStatusText.Text = LS("LocalServerCemuNotFound");
            LocalServerCemuSetupButton.IsEnabled = false;
            return;
        }

        LocalServerCemuSetupButton.IsEnabled = true;
        try
        {
            ShowCemuSetupStatus(CemuSetup.Check(cemuDirectory, LocalServerOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            LocalServerCemuStatusText.Text = ex.Message;
        }
    }

    private void ShowCemuSetupStatus(CemuSetupStatus status)
    {
        var lines = new List<string>
        {
            string.Format(CultureInfo.InvariantCulture, LS("LocalServerCemuConfig"), status.ConfigDirectory),
            LS(status.NetworkFileWritten ? "LocalServerCemuNetworkOk" : "LocalServerCemuNetworkMissing"),
            LS(status.ServiceSelected ? "LocalServerCemuServiceOk" : "LocalServerCemuServiceMissing"),
            LS(status.AccountReady ? "LocalServerCemuAccountOk" : "LocalServerCemuAccountMissing")
        };
        lines.Add(status.HasOnlineFiles
            ? LS("LocalServerCemuFilesOk")
            : string.Format(CultureInfo.InvariantCulture, LS("LocalServerCemuFilesMissing"), string.Join(", ", status.MissingOnlineFiles), status.UserDataDirectory));
        if (status.Ready)
        {
            lines.Add(LS("LocalServerCemuReady"));
        }
        LocalServerCemuStatusText.Text = string.Join(Environment.NewLine, lines);
    }

    private void ApplyLocalServerTexts()
    {
        LocalServerTab.Header = LS("LocalServerTab");
        LocalServerTitle.Text = LS("LocalServerTitle");
        LocalServerIntro.Text = LS("LocalServerIntro") + " " + LS("LocalServerCredits");
        LocalServerAutoStartCheckBox.Content = LS("LocalServerAutoStart");
        LocalServerGameVersionLabel.Text = LS("LocalServerGameVersion");
        LocalServerNnidLabel.Text = LS("LocalServerNnid");
        LocalServerNnidTextBox.Watermark = LS("LocalServerNnidWatermark");
        global::Avalonia.Controls.ToolTip.SetTip(LocalServerNnidTextBox, LS("LocalServerNnidHint"));
        global::Avalonia.Controls.ToolTip.SetTip(LocalServerGameVersionComboBox, LS("LocalServerGameVersionHint"));
        LocalServerCemuTitle.Text = "Cemu";
        LocalServerCemuHintText.Text = LS("LocalServerCemuHint");
        LocalServerCemuSetupButton.Content = LS("LocalServerCemuSetup");
        LocalServerCemuCheckButton.Content = LS("LocalServerCemuCheck");
        LocalServerCoursesTitle.Text = LS("LocalServerCoursesTitle");
        LocalServerCoursesHintText.Text = LS("LocalServerCoursesHint");
        LocalServerLogTitle.Text = LS("LocalServerLogTitle");
        ShowInGameButton.Content = LS("LocalServerShowInGame");
        UpdateLocalServerUi();
    }

    private void LocalServerStartButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (LocalServerRunning) StopLocalServer();
        else StartLocalServer();
    }

    private void LocalServerAutoStartCheckBox_OnChanged(object? sender, RoutedEventArgs e)
    {
        if (_isLoadingLocalServerUi) return;
        _settings.LocalServerAutoStart = LocalServerAutoStartCheckBox.IsChecked == true;
        _store.SaveSettings(_settings);
    }

    private void LocalServerNnidTextBox_OnLostFocus(object? sender, RoutedEventArgs e)
    {
        if (_isLoadingLocalServerUi) return;
        var nnid = (LocalServerNnidTextBox.Text ?? "").Trim();
        if (nnid == _settings.LocalServerNnid) return;
        _settings.LocalServerNnid = nnid;
        _store.SaveSettings(_settings);
        if (LocalServerRunning)
        {
            StopLocalServer();
            StartLocalServer();
        }
    }

    private void LocalServerGameVersionComboBox_OnSelectionChanged(object? sender, global::Avalonia.Controls.SelectionChangedEventArgs e)
    {
        if (_isLoadingLocalServerUi) return;
        var versions = SMMDownloader.LocalServer.LocalServerOptions.GameVersions;
        var index = LocalServerGameVersionComboBox.SelectedIndex;
        if (index < 0 || index >= versions.Count || versions[index].Version == _settings.LocalServerGameVersion) return;
        _settings.LocalServerGameVersion = versions[index].Version;
        _store.SaveSettings(_settings);
        if (LocalServerRunning)
        {
            // The course filter is fixed when the server starts.
            StopLocalServer();
            StartLocalServer();
        }
    }

    private void LocalServerCemuSetupButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var cemuDirectory = _cemuSaveService.ResolveCemuDirectory();
        if (string.IsNullOrWhiteSpace(cemuDirectory)) return;
        if (System.Diagnostics.Process.GetProcessesByName("Cemu").Length > 0 || System.Diagnostics.Process.GetProcessesByName("cemu").Length > 0)
        {
            // Cemu writes settings.xml on exit and would undo the change.
            LocalServerCemuStatusText.Text = LS("LocalServerCemuClose");
            return;
        }
        try
        {
            ShowCemuSetupStatus(CemuSetup.Apply(cemuDirectory, LocalServerOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            AppLog.Error("Cemu setup for the local server failed", ex);
            LocalServerCemuStatusText.Text = ex.Message;
        }
    }

    private void LocalServerCemuCheckButton_OnClick(object? sender, RoutedEventArgs e) => RefreshCemuSetupStatus();

    private void ShowInGameButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_localServer == null) return;
        IReadOnlyList<LevelInfo> levels = _isDownloadMultiSelectMode
            ? GetMultiSelectedDownloadLevels()
            : SearchResultsListBox.SelectedItem is LevelInfo selected ? [selected] : SearchResultLevels.ToList();
        var ids = levels.Select(level => level.LevelId).Where(id => id > 0).Take(50).ToList();
        if (ids.Count == 0) return;
        _localServer.Catalog.SetHighlights(ids);
        SetStatus(string.Format(CultureInfo.InvariantCulture, LS("LocalServerShownInGame"), ids.Count));
    }

    private string LS(string key)
    {
        var de = string.Equals(_settings.Language, "de", StringComparison.OrdinalIgnoreCase);
        return de && LocalServerGerman.TryGetValue(key, out var german) ? german : LocalServerEnglish[key];
    }

    private static readonly Dictionary<string, string> LocalServerEnglish = new()
    {
        ["LocalServerTab"] = "Local Server",
        ["LocalServerTitle"] = "Local Super Mario Maker server",
        ["LocalServerIntro"] = "Play Super Mario Maker online in Cemu with courses from the level database: 100 Mario Challenge, Course World and course ID search. Runs on this computer only.",
        ["LocalServerAutoStart"] = "Start with the app",
        ["LocalServerGameVersion"] = "Game version",
        ["LocalServerNnid"] = "Your NNID",
        ["LocalServerNnidWatermark"] = "optional",
        ["LocalServerNnidHint"] = "Your Nintendo Network ID. In the game, your uploaded courses then show the courses this NNID uploaded back then.",
        ["LocalServerGameVersionHint"] = "The version of your Super Mario Maker. Only courses your version can load are shown: courses saved after the next update can use parts an older game does not know, and it crashes on them. Version 1.00 is the game without any update.",
        ["LocalServerStart"] = "Start server",
        ["LocalServerStop"] = "Stop server",
        ["LocalServerRunning"] = "Running on {0} (account service port {1}).",
        ["LocalServerStopped"] = "Stopped.",
        ["LocalServerStartFailed"] = "The server could not start: {0}",
        ["LocalServerCemuNotFound"] = "No Cemu folder found. Set it up in the Coursebot tab first.",
        ["LocalServerCemuConfig"] = "Cemu settings: {0}",
        ["LocalServerCemuNetworkOk"] = "✓ network_services.xml points to this server",
        ["LocalServerCemuNetworkMissing"] = "✗ network_services.xml is missing or points elsewhere",
        ["LocalServerCemuAccountOk"] = "✓ The active Cemu account has online login data",
        ["LocalServerCemuAccountMissing"] = "✗ The active Cemu account has no online login data yet (Set up adds local ones)",
        ["LocalServerCemuServiceOk"] = "✓ The active Cemu account uses the custom network",
        ["LocalServerCemuServiceMissing"] = "✗ The active Cemu account does not use the custom network yet",
        ["LocalServerCemuFilesOk"] = "✓ Online files of your Wii U found",
        ["LocalServerCemuFilesMissing"] = "✗ Missing online files: {0}. Cemu only goes online with files dumped from your own Wii U; copy them to {1}.",
        ["LocalServerCemuReady"] = "Ready: start Cemu and open Course World in Super Mario Maker.",
        ["LocalServerCemuHint"] = "Set up writes network_services.xml and switches the active account to the custom network; an account without online login data gets local ones. The old files are kept as .before-smm-downloader. Close Cemu first.",
        ["LocalServerCemuSetup"] = "Set up Cemu",
        ["LocalServerCemuCheck"] = "Check again",
        ["LocalServerCemuClose"] = "Close Cemu first, it would overwrite the settings when it exits.",
        ["LocalServerCoursesTitle"] = "Courses",
        ["LocalServerCoursesOff"] = "Start the server to fill the course cache.",
        ["LocalServerCoursesCount"] = "{0} courses ready: {1} easy, {2} normal, {3} expert, {4} super expert.",
        ["LocalServerCoursesHint"] = "Lists and 100 Mario only use courses whose data the database or your downloads already have, so they cause no Wayback Machine traffic. Only a course ID search in the game or \"show in game\" fetches a missing course from the archive.",
        ["LocalServerLogTitle"] = "Log",
        ["LocalServerShowInGame"] = "Show in game",
        ["LocalServerShownInGame"] = "{0} course(s) will appear in Course World highlights.",
        ["LocalServerCredits"] = "Based on SmmServer (MIT) and Kinnay's NintendoClients (MIT)."
    };

    private static readonly Dictionary<string, string> LocalServerGerman = new()
    {
        ["LocalServerTab"] = "Lokaler Server",
        ["LocalServerTitle"] = "Lokaler Super-Mario-Maker-Server",
        ["LocalServerIntro"] = "Super Mario Maker in Cemu online spielen, mit Kursen aus der Level-Datenbank: 100-Mario-Herausforderung, Kurswelt und Kurs-ID-Suche. Läuft nur auf diesem Computer.",
        ["LocalServerAutoStart"] = "Mit der App starten",
        ["LocalServerGameVersion"] = "Spielversion",
        ["LocalServerNnid"] = "Deine NNID",
        ["LocalServerNnidWatermark"] = "optional",
        ["LocalServerNnidHint"] = "Deine Nintendo Network ID. Im Spiel zeigen deine hochgeladenen Kurse dann die Kurse, die diese NNID damals hochgeladen hat.",
        ["LocalServerGameVersionHint"] = "Die Version deines Super Mario Maker. Es werden nur Kurse gezeigt, die deine Version laden kann: Kurse, die nach dem nächsten Update gespeichert wurden, können Teile nutzen, die ein älteres Spiel nicht kennt, und es stürzt dann ab. Version 1.00 ist das Spiel ohne Update.",
        ["LocalServerStart"] = "Server starten",
        ["LocalServerStop"] = "Server stoppen",
        ["LocalServerRunning"] = "Läuft auf {0} (Kontodienst-Port {1}).",
        ["LocalServerStopped"] = "Gestoppt.",
        ["LocalServerStartFailed"] = "Der Server konnte nicht starten: {0}",
        ["LocalServerCemuNotFound"] = "Kein Cemu-Ordner gefunden. Richte ihn zuerst im Coursebot-Tab ein.",
        ["LocalServerCemuConfig"] = "Cemu-Einstellungen: {0}",
        ["LocalServerCemuNetworkOk"] = "✓ network_services.xml zeigt auf diesen Server",
        ["LocalServerCemuNetworkMissing"] = "✗ network_services.xml fehlt oder zeigt woanders hin",
        ["LocalServerCemuAccountOk"] = "✓ Das aktive Cemu-Konto hat Online-Anmeldedaten",
        ["LocalServerCemuAccountMissing"] = "✗ Das aktive Cemu-Konto hat noch keine Online-Anmeldedaten (Einrichten trägt lokale ein)",
        ["LocalServerCemuServiceOk"] = "✓ Das aktive Cemu-Konto nutzt das eigene Netzwerk",
        ["LocalServerCemuServiceMissing"] = "✗ Das aktive Cemu-Konto nutzt das eigene Netzwerk noch nicht",
        ["LocalServerCemuFilesOk"] = "✓ Online-Dateien deiner Wii U gefunden",
        ["LocalServerCemuFilesMissing"] = "✗ Fehlende Online-Dateien: {0}. Cemu geht nur mit Dateien aus deiner eigenen Wii U online; kopiere sie nach {1}.",
        ["LocalServerCemuReady"] = "Bereit: Cemu starten und in Super Mario Maker die Kurswelt öffnen.",
        ["LocalServerCemuHint"] = "Einrichten schreibt network_services.xml und stellt das aktive Konto auf das eigene Netzwerk um; ein Konto ohne Online-Anmeldedaten bekommt lokale. Die alten Dateien bleiben als .before-smm-downloader erhalten. Cemu vorher schließen.",
        ["LocalServerCemuSetup"] = "Cemu einrichten",
        ["LocalServerCemuCheck"] = "Erneut prüfen",
        ["LocalServerCemuClose"] = "Bitte zuerst Cemu schließen, sonst überschreibt es die Einstellungen beim Beenden.",
        ["LocalServerCoursesTitle"] = "Kurse",
        ["LocalServerCoursesOff"] = "Starte den Server, um den Kurs-Cache zu füllen.",
        ["LocalServerCoursesCount"] = "{0} Kurse bereit: {1} leicht, {2} normal, {3} schwer, {4} sehr schwer.",
        ["LocalServerCoursesHint"] = "Listen und 100 Mario nutzen nur Kurse, deren Daten die Datenbank oder deine Downloads schon haben, und erzeugen so keinen Wayback-Traffic. Nur eine Kurs-ID-Suche im Spiel oder „Im Spiel zeigen“ holt einen fehlenden Kurs aus dem Archiv.",
        ["LocalServerLogTitle"] = "Protokoll",
        ["LocalServerShowInGame"] = "Im Spiel anzeigen",
        ["LocalServerShownInGame"] = "{0} Kurs(e) erscheinen in den Highlights der Kurswelt.",
        ["LocalServerCredits"] = "Basiert auf SmmServer (MIT) und Kinnays NintendoClients (MIT)."
    };
}
