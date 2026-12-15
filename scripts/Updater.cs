using Godot;
using System;
using System.IO;
using System.Text.Json;

// In-app update system: checks GitHub Releases, popup when a newer version
// exists, one-click Download & Install (download zip -> updater .bat waits
// for exit, extracts over the install folder, relaunches the editor).
//
// v2.14.0 clarity: manual Update click ALWAYS shows a dialog explaining the
// result (checking / up-to-date / update available / no Release published
// yet with steps / network or rate-limit error). Auto-check on startup is
// silent unless an update exists; failures only note the status bar.
// Uses the releases LIST (first non-draft, prerelease allowed) instead of
// /releases/latest so prereleases and zip-less releases are handled.
public partial class Main
{
    const string UpdateRepo = "rafsanrakibdskm75/BD-Map-Editor";
    Panel _updatePanel;
    Label _updateTitle, _updateNotes, _updateProgress;
    Button _updateDownloadBtn, _updateCloseBtn, _rollbackBtn;
    HttpRequest _updateCheckReq, _updateDownloadReq;
    string _latestVersion = "", _latestZipUrl = "", _latestNotes = "";
    bool _updateDownloading, _updateManual, _updateChecking;

    void BuildUpdater(Control root)
    {
        _updatePanel = MakePanel(new Rect2(450, 200, 700, 470));
        _updatePanel.Visible = false;
        root.AddChild(_updatePanel);
        _updateTitle = MakeLabel("Update", new Vector2(20, 16), _updatePanel, 19);
        _updateNotes = MakeLabel("", new Vector2(20, 56), _updatePanel, 14);
        _updateNotes.Size = new Vector2(660, 250);
        _updateNotes.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _updateProgress = MakeLabel("", new Vector2(20, 322), _updatePanel, 13);
        _updateDownloadBtn = MakeButton("Download & Install", new Vector2(20, 356), _updatePanel, StartUpdateDownload);
        _updateCloseBtn = MakeButton("Close", new Vector2(230, 356), _updatePanel,
            () => _updatePanel.Visible = false);
        MakeButton("Open GitHub Releases", new Vector2(330, 356), _updatePanel,
            () => OS.ShellOpen($"https://github.com/{UpdateRepo}/releases"));
        _rollbackBtn = MakeButton("Rollback to Previous Version",
            new Vector2(20, 400), _updatePanel, StartRollback,
            "Update-er age backup rakha ager version-e ferot jao");
        MakeLabel("Update install-er age current version backup hobe " +
                  "(bdmap-backup folder) - problem hole Rollback.",
            new Vector2(280, 404), _updatePanel, 11);

        _updateCheckReq = new HttpRequest();
        AddChild(_updateCheckReq);
        _updateCheckReq.RequestCompleted += OnUpdateCheckCompleted;
        _updateDownloadReq = new HttpRequest();
        AddChild(_updateDownloadReq);
        _updateDownloadReq.RequestCompleted += OnUpdateDownloadCompleted;
    }

    void ShowUpdateDialog(string title, string notes, string progress, bool canDownload)
    {
        _updateTitle.Text = title;
        _updateNotes.Text = notes.Length > 1100 ? notes[..1100] + "..." : notes;
        _updateProgress.Text = progress;
        _updateDownloadBtn.Disabled = !canDownload;
        if (_rollbackBtn != null) _rollbackBtn.Disabled = !UpdateBackupExists();
        _updatePanel.Visible = true;
    }

    void CheckForUpdates(bool manual)
    {
        if (_updateCheckReq == null) return;
        _updateManual = manual;
        if (manual)
            ShowUpdateDialog("Update check hocche...",
                $"GitHub theke latest version check kortesi.\nCurrent version: v{AppVersion}\nRepo: {UpdateRepo}",
                "Internet connection lagbe. Ektu wait koro...", false);
        if (_updateChecking) return;
        _updateChecking = true;
        var headers = new[] { "User-Agent: BDMapEditor/" + AppVersion, "Accept: application/vnd.github+json" };
        var err = _updateCheckReq.Request(
            $"https://api.github.com/repos/{UpdateRepo}/releases?per_page=10", headers);
        if (err != Error.Ok)
        {
            _updateChecking = false;
            if (manual)
                ShowUpdateDialog("Update check failed",
                    $"GitHub-e connect kora jay nai (error: {err}).\nInternet check kore abar Update button chap dao.",
                    "", false);
            else SetStatus("Update check failed: internet/GitHub reach hocche na.");
        }
        else if (manual) SetStatus("Update check hocche...");
    }

    static int[] ParseVersion(string v)
    {
        var parts = v.Trim().TrimStart('v', 'V').Split('.');
        var nums = new int[3];
        for (int i = 0; i < Math.Min(3, parts.Length); i++)
            int.TryParse(new string(Array.FindAll(parts[i].ToCharArray(), char.IsDigit)), out nums[i]);
        return nums;
    }

    static bool IsNewer(string latest, string current)
    {
        var a = ParseVersion(latest);
        var b = ParseVersion(current);
        for (int i = 0; i < 3; i++)
            if (a[i] != b[i]) return a[i] > b[i];
        return false;
    }

    // Parse the GitHub releases LIST. Picks the first non-draft release that
    // has a .zip asset; if none has a zip, the first non-draft release.
    // Returns false only on unparseable JSON. releaseCount = non-draft count.
    static bool TryParseReleases(string json, out string version, out string notes,
        out string zipUrl, out int releaseCount)
    {
        version = ""; notes = ""; zipUrl = ""; releaseCount = 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;
            string firstVersion = "", firstNotes = "";
            foreach (var rel in doc.RootElement.EnumerateArray())
            {
                if (rel.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True)
                    continue;
                releaseCount++;
                string tag = rel.TryGetProperty("tag_name", out var tg) ? tg.GetString() ?? "" : "";
                string body = rel.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
                if (firstVersion == "") { firstVersion = tag; firstNotes = body; }
                string zip = "";
                if (rel.TryGetProperty("assets", out var assets) &&
                    assets.ValueKind == JsonValueKind.Array)
                    foreach (var asset in assets.EnumerateArray())
                    {
                        string name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                            zip = asset.TryGetProperty("browser_download_url", out var u)
                                ? u.GetString() ?? "" : "";
                    }
                if (zip != "")
                {
                    version = tag; notes = body; zipUrl = zip;
                    return true;
                }
            }
            version = firstVersion; notes = firstNotes; zipUrl = "";
            return true;
        }
        catch { return false; }
    }

    void OnUpdateCheckCompleted(long result, long code, string[] headers, byte[] body)
    {
        _updateChecking = false;
        bool manual = _updateManual;
        if (result != (long)HttpRequest.Result.Success || code != 200)
        {
            string why = code == 403
                ? "GitHub rate limit (403): ek ghontay beshi check hoyeche. Pore abar try koro."
                : code == 404
                    ? "GitHub repo/release pawa jay nai (404)."
                    : $"Network/GitHub error (result {result}, HTTP {code}). Internet check koro.";
            if (manual)
                ShowUpdateDialog("Update check failed", why +
                    $"\n\nCurrent version: v{AppVersion}", "", false);
            else SetStatus("Update check failed: " + why);
            return;
        }
        string json = System.Text.Encoding.UTF8.GetString(body);
        if (!TryParseReleases(json, out _latestVersion, out _latestNotes,
                out _latestZipUrl, out int releaseCount))
        {
            if (manual)
                ShowUpdateDialog("Update check failed",
                    "GitHub response bujha jay nai (parse error). Pore abar try koro.", "", false);
            else SetStatus("Update check parse failed.");
            return;
        }
        if (releaseCount == 0 || _latestVersion == "")
        {
            // The real reason "update kaj kore na": no Release published yet.
            if (manual)
                ShowUpdateDialog("GitHub-e ekhono kono Release nai",
                    "Update system thik ache, kintu GitHub repo-te ekhono kono " +
                    "Release publish hoy nai, tai software update khuje pay na.\n\n" +
                    "Release publish korte (repo owner):\n" +
                    "1. GitHub repo -> Releases -> Draft a new release\n" +
                    $"2. Tag: v{AppVersion}   Title: BD Map Editor v{AppVersion}\n" +
                    $"3. BDMapEditor-Windows-v{AppVersion}.zip attach koro\n" +
                    "4. Publish release\n\n" +
                    "Erpor theke notun version asle ei software-ei update popup asbe, " +
                    "Download & Install click korlei auto update + restart hobe.\n\n" +
                    $"Current version: v{AppVersion}",
                    "Niche 'Open GitHub Releases' button diye shohoje jete paro.", false);
            // auto-check: silent when no release exists
            return;
        }
        if (!IsNewer(_latestVersion, AppVersion))
        {
            if (manual)
                ShowUpdateDialog("Tumi latest version-e acho",
                    $"GitHub latest release: {_latestVersion}\nCurrent version: v{AppVersion}\n\n" +
                    "Notun update asle startup-e popup asbe, ba Update button chap dile ekhane dekhabe.",
                    "", false);
            return;
        }
        ShowUpdateDialog(
            $"Update available: {_latestVersion}  (current v{AppVersion})",
            _latestNotes == "" ? "(Release note nai)" : _latestNotes,
            _latestZipUrl == ""
                ? "Release-e zip asset nai - GitHub theke manually download koro."
                : "Download & Install click korle update download hoye auto install + restart hobe.",
            _latestZipUrl != "");
    }

    // ---- rollback: previous version backup ----
    string UpdateBackupDir =>
        Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? ".",
                     "bdmap-backup-previous");

    bool UpdateBackupExists() =>
        Directory.Exists(UpdateBackupDir) &&
        File.Exists(Path.Combine(UpdateBackupDir, "ROLLBACK.txt"));

    // Bat fragment run by the updater BEFORE extracting the new version:
    // copy the current install to bdmap-backup-previous (excluding the
    // backup itself and update temp), write ROLLBACK.txt + rollback bat.
    string BackupBatLines(string exeDir, string exePath)
    {
        string backup = Path.Combine(exeDir, "bdmap-backup-previous");
        return
            $"if exist \"{backup}\" rmdir /S /Q \"{backup}\"\r\n" +
            $"mkdir \"{backup}\"\r\n" +
            $"xcopy /E /Y /I /EXCLUDE:{exeDir}\\bdmap-backup-exclude.txt " +
            $"\"{exeDir}\\*\" \"{backup}\\\" >nul\r\n" +
            $"echo BD Map Editor previous version backup (before update from v{AppVersion}). " +
            $"Rollback: editor About/Update dialog theke Rollback button, ba " +
            $"bdmap-rollback.bat chalao. > \"{backup}\\ROLLBACK.txt\"\r\n";
    }

    void StartRollback()
    {
        if (!UpdateBackupExists())
        {
            SetStatus("Rollback: kono previous-version backup nai ekhono.");
            return;
        }
        string exePath = OS.GetExecutablePath();
        string exeDir = Path.GetDirectoryName(exePath) ?? ".";
        string batPath = Path.Combine(exeDir, "bdmap-rollback.bat");
        try
        {
            File.WriteAllText(Path.Combine(exeDir, "bdmap-backup-exclude.txt"),
                "bdmap-backup-previous\r\nbdmap-update-tmp\r\nbdmap-updater.bat\r\n");
        }
        catch { }
        string bat = "@echo off\r\n" +
            "timeout /t 2 /nobreak >nul\r\n" +
            BackupBatLines(exeDir, exePath) +
            $"xcopy /E /Y /I \"{UpdateBackupDir}\\*\" \"{exeDir}\\\" >nul\r\n" +
            $"start \"\" \"{exePath}\"\r\n" +
            "del \"%~f0\"\r\n";
        try
        {
            File.WriteAllText(batPath, bat);
            Log("Rollback started from " + UpdateBackupDir);
            SetStatus("Rollback hocche - editor restart hoye ager version asbe...");
            MarkSessionClean();
            OS.CreateProcess("cmd.exe", new[] { "/c", batPath });
            GetTree().Quit();
        }
        catch (Exception e)
        {
            SetStatus("Rollback start failed: " + e.Message +
                      " Manual: " + UpdateBackupDir + " theke copy koro.");
        }
    }

    void StartUpdateDownload()
    {
        if (_latestZipUrl == "" || _updateDownloading) return;
        _updateDownloading = true;
        _updateDownloadBtn.Disabled = true;
        string zipPath = ProjectSettings.GlobalizePath("user://bdmap-update.zip");
        _updateDownloadReq.DownloadFile = zipPath;
        var err = _updateDownloadReq.Request(_latestZipUrl,
            new[] { "User-Agent: BDMapEditor/" + AppVersion });
        if (err != Error.Ok)
        {
            _updateDownloading = false;
            _updateDownloadBtn.Disabled = false;
            _updateProgress.Text = "Download start failed (internet check koro).";
        }
        else _updateProgress.Text = "Downloading update...";
    }

    void UpdateDownloadProgress()
    {
        if (!_updateDownloading || _updateDownloadReq == null) return;
        long got = _updateDownloadReq.GetDownloadedBytes();
        long total = _updateDownloadReq.GetBodySize();
        _updateProgress.Text = total > 0
            ? $"Downloading... {got / 1048576.0:0.0} / {total / 1048576.0:0.0} MB ({got * 100 / Math.Max(total, 1)}%)"
            : $"Downloading... {got / 1048576.0:0.0} MB";
    }

    void OnUpdateDownloadCompleted(long result, long code, string[] headers, byte[] body)
    {
        _updateDownloading = false;
        string zipPath = ProjectSettings.GlobalizePath("user://bdmap-update.zip");
        if (code != 200 || !File.Exists(zipPath) || new FileInfo(zipPath).Length < 1000000)
        {
            _updateProgress.Text = $"Download failed (HTTP {code}). Pore abar try koro.";
            _updateDownloadBtn.Disabled = false;
            return;
        }
        // updater script: wait for exit, extract, copy over install, relaunch
        string exePath = OS.GetExecutablePath();
        string exeDir = Path.GetDirectoryName(exePath) ?? ".";
        string batPath = Path.Combine(exeDir, "bdmap-updater.bat");
        try
        {
            File.WriteAllText(Path.Combine(exeDir, "bdmap-backup-exclude.txt"),
                "bdmap-backup-previous\r\nbdmap-update-tmp\r\nbdmap-updater.bat\r\n");
        }
        catch { }
        string bat = "@echo off\r\n" +
            "timeout /t 2 /nobreak >nul\r\n" +
            BackupBatLines(exeDir, exePath) +
            $"powershell -NoProfile -Command \"Expand-Archive -Force '{zipPath}' '{exeDir}\\bdmap-update-tmp'\"\r\n" +
            $"if exist \"{exeDir}\\bdmap-update-tmp\\BDMapEditor-Windows\" xcopy /E /Y /I \"{exeDir}\\bdmap-update-tmp\\BDMapEditor-Windows\\*\" \"{exeDir}\\\" >nul\r\n" +
            $"if not exist \"{exeDir}\\bdmap-update-tmp\\BDMapEditor-Windows\" xcopy /E /Y /I \"{exeDir}\\bdmap-update-tmp\\*\" \"{exeDir}\\\" >nul\r\n" +
            $"rmdir /S /Q \"{exeDir}\\bdmap-update-tmp\"\r\n" +
            $"start \"\" \"{exePath}\"\r\n" +
            "del \"%~f0\"\r\n";
        try
        {
            File.WriteAllText(batPath, bat);
            _updateProgress.Text = "Download done. Editor restart hoye update install hobe...";
            OS.CreateProcess("cmd.exe", new[] { "/c", batPath });
            GetTree().Quit();
        }
        catch (Exception e)
        {
            _updateProgress.Text = "Install start failed: " + e.Message +
                " Zip downloaded: " + zipPath;
            _updateDownloadBtn.Disabled = false;
        }
    }
}
