using Godot;
using System;
using System.IO;
using System.Text.Json;

// In-app update system: checks GitHub Releases, popup when a newer version
// exists, one-click Download & Install (download zip -> updater .bat waits
// for exit, extracts over the install folder, relaunches the editor).
public partial class Main
{
    const string UpdateRepo = "rafsanrakibdskm75/BD-Map-Editor";
    Panel _updatePanel;
    Label _updateTitle, _updateNotes, _updateProgress;
    Button _updateDownloadBtn;
    HttpRequest _updateCheckReq, _updateDownloadReq;
    string _latestVersion = "", _latestZipUrl = "", _latestNotes = "";
    bool _updateDownloading;

    void BuildUpdater(Control root)
    {
        _updatePanel = MakePanel(new Rect2(450, 220, 700, 420));
        _updatePanel.Visible = false;
        root.AddChild(_updatePanel);
        _updateTitle = MakeLabel("Update available", new Vector2(20, 16), _updatePanel, 19);
        _updateNotes = MakeLabel("", new Vector2(20, 56), _updatePanel, 13);
        _updateNotes.Size = new Vector2(660, 250);
        _updateNotes.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _updateProgress = MakeLabel("", new Vector2(20, 322), _updatePanel, 13);
        _updateDownloadBtn = MakeButton("Download & Install", new Vector2(20, 356), _updatePanel, StartUpdateDownload);
        MakeButton("Later", new Vector2(230, 356), _updatePanel, () => _updatePanel.Visible = false);
        MakeButton("Open GitHub", new Vector2(330, 356), _updatePanel,
            () => OS.ShellOpen($"https://github.com/{UpdateRepo}/releases"));

        _updateCheckReq = new HttpRequest();
        AddChild(_updateCheckReq);
        _updateCheckReq.RequestCompleted += OnUpdateCheckCompleted;
        _updateDownloadReq = new HttpRequest();
        AddChild(_updateDownloadReq);
        _updateDownloadReq.RequestCompleted += OnUpdateDownloadCompleted;
    }

    void CheckForUpdates(bool manual)
    {
        if (_updateCheckReq == null) return;
        _updateCheckReq.SetMeta("manual", manual);
        var headers = new[] { "User-Agent: BDMapEditor", "Accept: application/vnd.github+json" };
        var err = _updateCheckReq.Request(
            $"https://api.github.com/repos/{UpdateRepo}/releases/latest", headers);
        if (err != Error.Ok && manual)
            SetStatus("Update check failed: internet/GitHub reach hocche na.");
        else if (manual)
            SetStatus("Update check hocche...");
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

    void OnUpdateCheckCompleted(long result, long code, string[] headers, byte[] body)
    {
        bool manual = _updateCheckReq.HasMeta("manual") && (bool)_updateCheckReq.GetMeta("manual");
        if (code != 200)
        {
            if (manual) SetStatus(code == 404
                ? "GitHub-e ekhono kono Release nai (zip upload lagbe)."
                : $"Update check failed (HTTP {code}).");
            return;
        }
        try
        {
            using var doc = JsonDocument.Parse(body);
            var rootEl = doc.RootElement;
            _latestVersion = rootEl.GetProperty("tag_name").GetString() ?? "";
            _latestNotes = rootEl.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            _latestZipUrl = "";
            if (rootEl.TryGetProperty("assets", out var assets))
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        _latestZipUrl = asset.GetProperty("browser_download_url").GetString() ?? "";
                }
            if (!IsNewer(_latestVersion, AppVersion))
            {
                if (manual) SetStatus($"Tumi latest version-e acho (v{AppVersion}).");
                return;
            }
            _updateTitle.Text = $"Update available: {_latestVersion}  (current v{AppVersion})";
            _updateNotes.Text = _latestNotes.Length > 900 ? _latestNotes[..900] + "..." : _latestNotes;
            _updateProgress.Text = _latestZipUrl == ""
                ? "Release-e zip asset nai - GitHub theke manually download koro."
                : "Download & Install click korle update download hoye auto install + restart hobe.";
            _updateDownloadBtn.Disabled = _latestZipUrl == "";
            _updatePanel.Visible = true;
        }
        catch (Exception e)
        {
            if (manual) SetStatus("Update check parse failed: " + e.Message);
        }
    }

    void StartUpdateDownload()
    {
        if (_latestZipUrl == "" || _updateDownloading) return;
        _updateDownloading = true;
        _updateDownloadBtn.Disabled = true;
        string zipPath = ProjectSettings.GlobalizePath("user://bdmap-update.zip");
        _updateDownloadReq.DownloadFile = zipPath;
        var err = _updateDownloadReq.Request(_latestZipUrl, new[] { "User-Agent: BDMapEditor" });
        if (err != Error.Ok)
        {
            _updateDownloading = false;
            _updateProgress.Text = "Download start failed.";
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
        string bat = "@echo off\r\n" +
            "timeout /t 2 /nobreak >nul\r\n" +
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
