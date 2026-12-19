using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SMMDownloader.Avalonia.Controls;
using SMMDownloader.Avalonia.Services;
using SMMDownloader.Avalonia.Services.Contribution;
using SMMDownloader.Avalonia.Services.Thumbnails;

namespace SMMDownloader.Avalonia;

/// <summary>
/// Opt-in "Support the project": while the app is open, fetch the chosen number of levels per minute (1 to 30) that the level
/// database lacks and send them to the project's server. Off by default; asked once after the update.
/// </summary>
public partial class MainWindow
{
    private ContributionService? _contribution;
    private DispatcherTimer? _contributionDownloadWatch;
    private volatile bool _anyDownloadRunning;

    private static string ContributionUserAgent =>
        ArchiveUserAgent.Value.TrimEnd(')') + "; opt-in contribution, at most 25 archive lookups per minute)";

    /// <summary>Needs the loaded settings and the preview budget (InitializeThumbnailPreview).</summary>
    private void InitializeContribution()
    {
        if (_contribution != null || _previewCoordinator == null)
        {
            return;
        }

        var fetcher = WaybackPreviewFetcher.CreateDefault(ContributionUserAgent);
        _contribution = new ContributionService(
            _settings.Contribute,
            () => Dispatcher.UIThread.Post(() => _store.SaveSettings(_settings)),
            new ContributionClient(() => _settings.ApiLink, CurrentReleaseTag),
            _previewCoordinator.Policy,
            fetcher.FetchAsync,
            () => _anyDownloadRunning);
        _contribution.StatusChanged += status => Dispatcher.UIThread.Post(() => ShowContributionStatus(status));
        // Normal downloads go along when the database has no details or no course file for the level yet.
        _downloadService.PackedCourseDownloaded += (level, packed) =>
        {
            if (!_settings.Contribute.Enabled || !_settings.Contribute.UploadDownloads)
            {
                return;
            }

            if (level.ArchiveStatus == 1 && level.HasCourseFile == true)
            {
                AppLog.Info($"Level {level.LevelId}: not sent, the database already has its course file.", AppLog.ApiServerSource);
                return;
            }

            _contribution?.SubmitDownloaded(level.LevelId, packed);
        };

        // Downloads always come first; the dictionary is only read on the UI thread.
        _contributionDownloadWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _contributionDownloadWatch.Tick += (_, _) => _anyDownloadRunning = _downloadStates.Values.Any(state => state.IsDownloading);
        _contributionDownloadWatch.Start();

        _contribution.Apply();
        ShowContributionStatus(_contribution.Status);
    }

    private void DisposeContribution()
    {
        _contributionDownloadWatch?.Stop();
        _contribution?.Dispose();
        _contribution = null;
    }

    /// <summary>Asked once after the update that brought the option (and on a fresh install).</summary>
    private async Task AskForContributionIfNeededAsync()
    {
        if (_settings.Contribute.Asked)
        {
            return;
        }

        // One check box to join; once ticked, all support settings show up right here.
        var join = new CheckBox { Content = TC("CheckBox"), FontWeight = global::Avalonia.Media.FontWeight.SemiBold };
        var uploadDownloads = new CheckBox { Content = TC("UploadDownloads"), IsChecked = _settings.Contribute.UploadDownloads };
        var rate = new NumericUpDown
        {
            Minimum = 1, Maximum = 30, Increment = 1, FormatString = "0", Width = 120,
            Value = Math.Clamp(_settings.Contribute.LevelsPerMinute, 1, 30)
        };
        global::Avalonia.Controls.ToolTip.SetTip(rate, TC("RateHint"));
        var uploadAll = new CheckBox { Content = TC("BackfillButton"), IsChecked = false };
        global::Avalonia.Controls.ToolTip.SetTip(uploadAll, TC("BackfillHint"));
        uploadDownloads.IsCheckedChanged += (_, _) => uploadAll.IsEnabled = uploadDownloads.IsChecked == true;
        var options = new StackPanel
        {
            Spacing = 8,
            Margin = new global::Avalonia.Thickness(24, 0, 0, 0),
            IsVisible = false,
            Children =
            {
                uploadDownloads,
                new StackPanel
                {
                    Orientation = global::Avalonia.Layout.Orientation.Horizontal,
                    Spacing = 10,
                    Children = { new TextBlock { Text = TC("RateLabel"), VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center }, rate }
                },
                uploadAll
            }
        };
        join.IsCheckedChanged += (_, _) => options.IsVisible = join.IsChecked == true;

        var done = new Button { Content = TC("PromptDone"), Classes = { "dsPrimary" } };
        var progressText = DsDialog.Text(TC("ProgressLoading"));
        var progressBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, IsIndeterminate = true };
        var dialog = DsDialog.Create(
            TC("PromptTitle"),
            560,
            [DsDialog.Text(TC("PromptText")), progressText, progressBar, join, options, DsDialog.Text(TC("PromptSettingsHint"))],
            done);
        _ = ShowDatabaseProgressAsync(progressText, progressBar);
        done.Click += (_, _) => dialog.Close(true);
        await dialog.ShowDialog<bool>(this);

        _settings.Contribute.Asked = true;
        var joined = join.IsChecked == true;
        if (joined)
        {
            _settings.Contribute.UploadDownloads = uploadDownloads.IsChecked == true;
            _settings.Contribute.LevelsPerMinute = Math.Clamp((int)(rate.Value ?? 3), 1, 30);
            LoadContributionSettingsIntoUi();
            ShowContributeHint();
        }

        SetContributionEnabled(joined);
        if (joined && uploadDownloads.IsChecked == true && uploadAll.IsChecked == true)
        {
            UploadAllDownloadsButton_OnClick(null, new RoutedEventArgs());
        }
    }

    /// <summary>Fills the dialog with the database progress from the API (GET /crawlprogress).</summary>
    private async Task ShowDatabaseProgressAsync(TextBlock text, ProgressBar bar)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        CrawlProgress? progress = null;
        try
        {
            progress = await _apiClient.GetCrawlProgressAsync(_settings, timeout.Token);
        }
        catch (OperationCanceledException)
        {
        }

        bar.IsIndeterminate = false;
        if (progress is not { TotalLevels: > 0 })
        {
            text.Text = TC("ProgressUnavailable");
            bar.IsVisible = false;
            return;
        }

        var culture = ContributionCulture;
        var percent = progress.Processed * 100.0 / progress.TotalLevels;
        bar.Value = Math.Max(percent, 0.5); // a sliver stays visible at the start
        text.Text = string.Format(culture, TC("Progress"), progress.Processed, progress.TotalLevels, percent);
    }

    private void ContributeCheckBox_OnChanged(object? sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _isLoadingSettings)
        {
            return;
        }

        _settings.Contribute.Asked = true;
        SetContributionEnabled(ContributeCheckBox.IsChecked == true);
    }

    private void SetContributionEnabled(bool enabled)
    {
        _settings.Contribute.Enabled = enabled;
        _store.SaveSettings(_settings);
        _isLoadingSettings = true;
        try
        {
            ContributeCheckBox.IsChecked = enabled;
            UploadDownloadsCheckBox.IsEnabled = enabled;
            UpdateContributeExtrasEnabled();
            DonateOverlay.ContributeEnabled = enabled;
        }
        finally
        {
            _isLoadingSettings = false;
        }

        AppLog.Info(enabled ? "Contribution to the level database turned on." : "Contribution to the level database turned off.", "Contribute");
        _contribution?.Apply();
        if (_contribution != null)
        {
            ShowContributionStatus(_contribution.Status);
        }
    }

    private System.Globalization.CultureInfo ContributionCulture =>
        string.Equals(_settings.Language, "de", StringComparison.OrdinalIgnoreCase)
            ? System.Globalization.CultureInfo.GetCultureInfo("de-DE")
            : System.Globalization.CultureInfo.GetCultureInfo("en-US");

    private void LoadContributionSettingsIntoUi()
    {
        ContributeCheckBox.IsChecked = _settings.Contribute.Enabled;
        UploadDownloadsCheckBox.IsChecked = _settings.Contribute.UploadDownloads;
        UploadDownloadsCheckBox.IsEnabled = _settings.Contribute.Enabled;
        ContributeRateUpDown.Value = Math.Clamp(_settings.Contribute.LevelsPerMinute, 1, 30);
        UpdateContributeExtrasEnabled();
        DonateOverlay.ContributeEnabled = _settings.Contribute.Enabled;
        ShowContributedCount(null);
    }

    private bool _checkingDownloads;

    private void UpdateContributeExtrasEnabled()
    {
        ContributeRateUpDown.IsEnabled = _settings.Contribute.Enabled;
        UploadAllDownloadsButton.IsEnabled = _settings.Contribute.Enabled && _settings.Contribute.UploadDownloads && !_checkingDownloads;
    }

    /// <summary>The settings text names the chosen levels per minute.</summary>
    private void ShowContributeHint()
    {
        var text = string.Format(ContributionCulture, TC("Hint"), Math.Clamp(_settings.Contribute.LevelsPerMinute, 1, 30));
        var c = _settings.Contribute;
        if (c.RateCap is { } cap && c.RateCapUntil is { } until && until > DateTimeOffset.Now && cap < c.LevelsPerMinute)
        {
            text += " " + string.Format(ContributionCulture, TC("RateCapped"), cap, until.ToLocalTime().ToString("HH:mm", ContributionCulture));
        }

        ContributeHint.Text = text;
    }

    private void ContributeRateUpDown_OnValueChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (!IsInitialized || _isLoadingSettings || e.NewValue is not { } value)
        {
            return;
        }

        _settings.Contribute.LevelsPerMinute = Math.Clamp((int)value, 1, 30);
        _store.SaveSettings(_settings);
        ShowContributeHint();
        _contribution?.Apply();
    }

    /// <summary>
    /// Queues every downloaded level the database lacks. Their original files are no longer on disk (only the
    /// unpacked, patched parts), so the contribution fetches each one from the archive again at the user's pace.
    /// The database is asked first (about 85 per minute, below the API's 100).
    /// </summary>
    private async void UploadAllDownloadsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_contribution == null || _checkingDownloads)
        {
            return;
        }

        _checkingDownloads = true;
        UpdateContributeExtrasEnabled();
        var levels = JsonStore.ToLevelList(_store.LoadDownloaded()).Where(l => l.LevelId > 0 && !string.IsNullOrEmpty(l.Url)).ToList();
        var missing = new List<(long, string)>();
        try
        {
            for (var i = 0; i < levels.Count; i++)
            {
                UploadAllDownloadsStatus.Text = string.Format(ContributionCulture, TC("BackfillChecking"), i + 1, levels.Count);
                var started = DateTime.UtcNow;
                try
                {
                    var known = await _apiClient.GetLevelAsync(_settings, levels[i].LevelId, _lifetimeCts.Token);
                    if (known is not { ArchiveStatus: 1, HasCourseFile: true })
                    {
                        missing.Add((levels[i].LevelId, levels[i].Url));
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
                {
                    missing.Add((levels[i].LevelId, levels[i].Url)); // the server says "duplicate" if it has it
                }

                var rest = TimeSpan.FromMilliseconds(700) - (DateTime.UtcNow - started);
                if (rest > TimeSpan.Zero)
                {
                    await Task.Delay(rest, _lifetimeCts.Token);
                }
            }

            var added = _contribution.AddBackfill(missing);
            UploadAllDownloadsStatus.Text = string.Format(ContributionCulture, TC("BackfillQueued"), added, levels.Count - missing.Count, _contribution.BackfillRemaining);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _checkingDownloads = false;
            UpdateContributeExtrasEnabled();
        }
    }

    private void UploadDownloadsCheckBox_OnChanged(object? sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _isLoadingSettings)
        {
            return;
        }

        _settings.Contribute.UploadDownloads = UploadDownloadsCheckBox.IsChecked == true;
        _store.SaveSettings(_settings);
        UpdateContributeExtrasEnabled();
        AppLog.Info(_settings.Contribute.UploadDownloads
            ? "Downloaded levels are sent to the database."
            : "Downloaded levels are no longer sent to the database.", "Contribute");
    }

    /// <summary>Header badge: levels this installation added to the database (server count, cached for offline).</summary>
    private void ShowContributedCount(ContributionStats? totals)
    {
        var levels = totals?.Accepted ?? _settings.Contribute.ContributedLevels;
        var verified = totals?.Verified ?? _settings.Contribute.VerifiedLevels;
        ContributedBadge.IsVisible = _settings.Contribute.Enabled || levels > 0;
        ContributedBadgeText.Text = string.Format(ContributionCulture,
            levels == 1 ? TC("BadgeOne") : TC("BadgeMany"), levels);
        ToolTip.SetTip(ContributedBadge, string.Format(TC("BadgeTip"), levels, verified));
    }

    private void ContributedBadge_OnClick(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e) =>
        ShowContributionSettings();

    private void ShowContributionSettings()
    {
        MainTabs.SelectedItem = SettingsTab;
        ShowSettingsCategory("support");
        // After the tab switch has laid out, show the whole section, not just its title at the bottom edge.
        Dispatcher.UIThread.Post(
            () => (ContributeTitle.Parent?.Parent as Control ?? ContributeTitle).BringIntoView(),
            DispatcherPriority.Background);
    }

    /// <summary>The Donate overlay offers the same opt-in as a switch.</summary>
    private void InitializeDonateContributeSwitch()
    {
        DonateOverlay.ContributeEnabled = _settings.Contribute.Enabled;
        DonateOverlay.ContributeChanged += (_, enabled) =>
        {
            _settings.Contribute.Asked = true;
            SetContributionEnabled(enabled);
        };
        DonateOverlay.ContributeDetailsRequested += (_, _) => ShowContributionSettings();
    }

    private void ShowContributionStatus(ContributionStatus status)
    {
        ShowContributeHint();
        var line = status.State switch
        {
            ContributionState.Off => TC("StateOff"),
            ContributionState.Starting => TC("StateStarting"),
            ContributionState.Working => TC("StateWorking"),
            ContributionState.Yielding => TC("StateYielding"),
            ContributionState.Paused => status.Until is { } until
                ? string.Format(TC("StatePausedUntil"), until.ToLocalTime().ToString("HH:mm"))
                : TC("StatePaused"),
            ContributionState.Idle => TC("StateIdle"),
            ContributionState.NotOffered => TC("StateNotOffered"),
            ContributionState.Banned => string.Format(TC("StateBanned"), status.Detail ?? "-"),
            _ => string.Format(TC("StateError"), status.Detail ?? "-")
        };

        if (status.SessionStored > 0 || status.SessionChecked > 0 || status.Totals != null)
        {
            line += " " + string.Format(TC("Counts"), status.SessionStored, status.SessionChecked,
                status.Totals?.Accepted ?? status.SessionStored);
        }

        ContributeStatusText.Text = line;
        ShowContributedCount(status.Totals);
    }

    private void ApplyContributionTexts()
    {
        ContributeTitle.Text = TC("Title");
        ContributeCheckBox.Content = TC("CheckBox");
        UploadDownloadsCheckBox.Content = TC("UploadDownloads");
        ContributeRateLabel.Text = TC("RateLabel");
        global::Avalonia.Controls.ToolTip.SetTip(ContributeRateUpDown, TC("RateHint"));
        UploadAllDownloadsButton.Content = TC("BackfillButton");
        global::Avalonia.Controls.ToolTip.SetTip(UploadAllDownloadsButton, TC("BackfillHint"));
        global::Avalonia.Controls.ToolTip.SetTip(UploadDownloadsCheckBox, TC("UploadDownloadsHint"));
        ShowContributeHint();
        DonateOverlay.SetContributeTexts(TC("CheckBox"), TC("DonateHint"), TC("DonateMore"));
        if (_contribution != null)
        {
            ShowContributionStatus(_contribution.Status);
        }
        else
        {
            ContributeStatusText.Text = TC("StateOff");
            ShowContributedCount(null);
        }
    }

    private string TC(string key)
    {
        var de = string.Equals(_settings.Language, "de", StringComparison.OrdinalIgnoreCase);
        return de && ContributeGermanText.TryGetValue(key, out var text) ? text : ContributeEnglishText[key];
    }

    private static readonly Dictionary<string, string> ContributeEnglishText = new()
    {
        ["Title"] = "Support the project",
        ["UploadDownloads"] = "Upload downloaded levels to the server",
        ["RateLabel"] = "Levels per minute from the archive",
        ["RateCapped"] = "The Wayback Machine slowed down recently, so it runs at most {0} levels per minute until {1}.",
        ["RateHint"] = "1 to 30, default 3. Runs in the background with the lowest priority: your downloads always go first, only thumbnails wait for it. All archive lookups of the app together, downloads included, never exceed 25 per minute; the archive allows about 30 per connection.",
        ["BackfillButton"] = "Upload all my downloaded levels",
        ["BackfillHint"] = "Checks which of your downloaded levels the database lacks and sends them at the pace above. Their original files are no longer on disk, so each one is fetched from the archive again.",
        ["BackfillChecking"] = "Checking {0} of {1}…",
        ["BackfillQueued"] = "{0} queued, {1} already in the database. {2} waiting.",
        ["UploadDownloadsHint"] = "Levels you download yourself are sent along if the database still lacks their course file. They need no extra archive request. Only while helping is turned on.",
        ["AutostartTitle"] = "Autostart",
        ["AutostartCheckBox"] = "Start the downloader when I log in",
        ["AutostartHint"] = "Opens minimised in the taskbar, so contributing to the database and the background tasks run without you starting it. Only for your user, no admin rights needed.",
        ["AutostartFailed"] = "The system did not allow the autostart entry; see the log for details.",
        ["CheckBox"] = "Help fill the level database",
        ["Hint"] = "While the downloader is open, it fetches up to {0} levels per minute that the level database does not have yet from the Internet Archive and sends them to the project's server, which checks them and adds their details (style, theme, objects, course file) for everyone. Levels you download yourself are sent along too if the database still lacks them. Your own downloads and thumbnails always come first: it pauses while you download and stops at once if the archive asks to slow down. Course files are only kept in memory and never saved. To recognise misuse, the server gives this installation an id and stores with it a salted hash of your computer's machine id, your IP address, the app version, the operating system and the times of use. Off by default, you can turn it off here at any time.",
        ["StateOff"] = "Not taking part.",
        ["StateStarting"] = "Starting...",
        ["StateWorking"] = "Taking part.",
        ["StateYielding"] = "Waiting: downloads and thumbnails go first.",
        ["StatePaused"] = "Paused because the archive asked to slow down.",
        ["StatePausedUntil"] = "Paused until {0} because the archive asked to slow down.",
        ["StateIdle"] = "Nothing to do right now, asking again later.",
        ["StateNotOffered"] = "The server does not accept contributions yet; trying again later.",
        ["StateBanned"] = "The server no longer accepts contributions from this installation ({0}).",
        ["StateError"] = "Problem, trying again later ({0}).",
        ["Counts"] = "This session: {0} new levels, {1} checks. In total: {2} levels.",
        ["BadgeOne"] = "{0:N0} level contributed",
        ["BadgeMany"] = "{0:N0} levels contributed",
        ["BadgeTip"] = "Levels this installation added to the database: {0}. Confirmed by a second installation: {1}. Click for the settings.",
        ["PromptTitle"] = "Help fill the level database?",
        ["PromptText"] = "Many levels in the database still lack their details and course file. While the downloader is open, it can fetch some of them from the Internet Archive (3 per minute by default, you choose) and send them to the project's server, along with levels you download yourself that the database lacks. Your own downloads always come first, files are only kept in memory. To recognise misuse, the server stores an id for this installation, a salted hash of your machine id, your IP address, the app version, the operating system and the times of use.",
        ["PromptSettingsHint"] = "You can change this at any time under Settings > Support the project.",
        ["ProgressLoading"] = "Loading the database progress...",
        ["ProgressUnavailable"] = "The current progress could not be loaded.",
        ["Progress"] = "Progress so far: {0:N0} of {1:N0} levels have their details ({2:0.00} %).",
        ["PromptDone"] = "Done",
        ["DonateHint"] = "Free way to help: while the app is open, it fetches missing levels for the level database in the background.",
        ["DonateMore"] = "Open Support the project settings"
    };

    private static readonly Dictionary<string, string> ContributeGermanText = new()
    {
        ["Title"] = "Projekt unterstützen",
        ["UploadDownloads"] = "Heruntergeladene Level an den Server schicken",
        ["RateLabel"] = "Level pro Minute aus dem Archiv",
        ["RateCapped"] = "Die Wayback Machine hat zuletzt gebremst, darum sind es bis {1} höchstens {0} Level pro Minute.",
        ["RateHint"] = "1 bis 30, Standard 3. Läuft im Hintergrund mit niedrigster Priorität: Deine Downloads gehen immer vor, nur Vorschaubilder warten darauf. Alle Archiv-Suchen der App zusammen, Downloads eingeschlossen, bleiben unter 25 pro Minute. Das Archiv erlaubt etwa 30 pro Anschluss.",
        ["BackfillButton"] = "Alle meine Downloads hochladen",
        ["BackfillHint"] = "Prüft, welche deiner heruntergeladenen Level der Datenbank fehlen, und schickt sie im Tempo darüber. Ihre Originaldateien liegen nicht mehr auf der Platte, darum wird jedes noch einmal aus dem Archiv geholt.",
        ["BackfillChecking"] = "Prüfe {0} von {1}…",
        ["BackfillQueued"] = "{0} eingereiht, {1} schon in der Datenbank. {2} warten.",
        ["UploadDownloadsHint"] = "Level, die du selbst herunterlädst, werden mitgeschickt, wenn der Datenbank ihre Leveldatei noch fehlt. Dafür ist keine zusätzliche Archiv-Anfrage nötig. Nur, solange das Mithelfen eingeschaltet ist.",
        ["AutostartTitle"] = "Autostart",
        ["AutostartCheckBox"] = "Downloader beim Anmelden starten",
        ["AutostartHint"] = "Öffnet sich minimiert in der Taskleiste, damit der Datenbank-Beitrag und die Hintergrundaufgaben laufen, ohne dass du ihn starten musst. Nur für deinen Benutzer, keine Adminrechte nötig.",
        ["AutostartFailed"] = "Das System hat den Autostart-Eintrag nicht erlaubt, Details stehen im Log.",
        ["CheckBox"] = "Beim Füllen der Level-Datenbank helfen",
        ["Hint"] = "Solange der Downloader offen ist, holt er bis zu {0} Level pro Minute, die der Level-Datenbank noch fehlen, aus dem Internet Archive und schickt sie an den Server des Projekts. Der prüft sie und trägt ihre Details (Stil, Thema, Objekte, Leveldatei) für alle ein. Level, die du selbst herunterlädst, werden ebenfalls mitgeschickt, wenn sie der Datenbank noch fehlen. Eigene Downloads und Thumbnails haben immer Vorrang: Während du lädst, pausiert es, und wenn das Archiv bremst, hört es sofort auf. Leveldateien liegen nur im Arbeitsspeicher und werden nie gespeichert. Um Missbrauch zu erkennen, bekommt diese Installation vom Server eine ID. Dazu speichert er einen gesalzenen Hash der Maschinen-ID deines Computers, deine IP-Adresse, die App-Version, das Betriebssystem und die Zeiten der Nutzung. Standardmäßig aus, du kannst es hier jederzeit abschalten.",
        ["StateOff"] = "Nimmt nicht teil.",
        ["StateStarting"] = "Startet...",
        ["StateWorking"] = "Hilft mit.",
        ["StateYielding"] = "Wartet: Downloads und Thumbnails gehen vor.",
        ["StatePaused"] = "Pausiert, weil das Archiv gebremst hat.",
        ["StatePausedUntil"] = "Pausiert bis {0}, weil das Archiv gebremst hat.",
        ["StateIdle"] = "Gerade nichts zu tun, fragt später wieder.",
        ["StateNotOffered"] = "Der Server nimmt noch keine Beiträge an, versucht es später wieder.",
        ["StateBanned"] = "Der Server nimmt von dieser Installation keine Beiträge mehr an ({0}).",
        ["StateError"] = "Problem, versucht es später wieder ({0}).",
        ["Counts"] = "Diese Sitzung: {0} neue Level, {1} Prüfungen. Insgesamt: {2} Level.",
        ["BadgeOne"] = "{0:N0} Level beigetragen",
        ["BadgeMany"] = "{0:N0} Level beigetragen",
        ["BadgeTip"] = "Level, die diese Installation zur Datenbank beigetragen hat: {0}. Von einer zweiten Installation bestätigt: {1}. Klicken für die Einstellungen.",
        ["PromptTitle"] = "Beim Füllen der Level-Datenbank helfen?",
        ["PromptText"] = "Vielen Leveln in der Datenbank fehlen noch Details und Leveldatei. Solange der Downloader offen ist, kann er einige davon aus dem Internet Archive holen (standardmäßig 3 pro Minute, du wählst) und an den Server des Projekts schicken, dazu Level, die du selbst herunterlädst und die der Datenbank fehlen. Eigene Downloads haben immer Vorrang, Dateien liegen nur im Arbeitsspeicher. Um Missbrauch zu erkennen, speichert der Server eine ID für diese Installation, einen gesalzenen Hash deiner Maschinen-ID, deine IP-Adresse, die App-Version, das Betriebssystem und die Zeiten der Nutzung.",
        ["PromptSettingsHint"] = "Du kannst das jederzeit unter Einstellungen > Projekt unterstützen ändern.",
        ["ProgressLoading"] = "Lade den Fortschritt der Datenbank...",
        ["ProgressUnavailable"] = "Der aktuelle Fortschritt konnte nicht geladen werden.",
        ["Progress"] = "Bisheriger Fortschritt: {0:N0} von {1:N0} Leveln haben ihre Details ({2:0.00} %).",
        ["PromptDone"] = "Fertig",
        ["DonateHint"] = "Kostenlos helfen: Solange die App offen ist, holt sie im Hintergrund fehlende Level für die Level-Datenbank.",
        ["DonateMore"] = "Zu den Einstellungen „Projekt unterstützen“"
    };
}
