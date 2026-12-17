using Godot;
using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

// In-app update system: checks the built-in update server FIRST
// (address baked in obfuscated below, never shown in UI/settings/docs),
// with a silent fallback when it is unreachable. Popup when a newer
// version exists, one-click Download & Install (download zip -> updater
// .bat waits for exit, extracts over the install folder, relaunches).
// Manual Update click ALWAYS shows a dialog (checking / up-to-date /
// update available / failed) with no server address in it. Auto-check
// on startup is silent unless an update exists.
// The built-in host sits behind an AES bot-check page: a plain GET can
// return a challenge script instead of the file. We solve it (AES-128-CBC
// decrypt, cookie, retry) for BOTH the version check and the zip
// download; see TrySolveBotChallenge.
public partial class Main
{
    const string UpdateRepo = "rafsanrakibdskm75/BD-Map-Editor";
    Panel _updatePanel;
    Label _updateTitle, _updateNotes, _updateProgress;
    Button _updateDownloadBtn, _updateCloseBtn, _rollbackBtn;
    HttpRequest _updateCheckReq, _updateDownloadReq;
    string _latestVersion = "", _latestZipUrl = "", _latestNotes = "";
    string _latestSha256 = "";
    bool _latestFromBuiltIn;               // zip came from built-in server
    string _updateStage = "";              // "server" | "github" (internal)
    string _botCookie = "";                // solved bot-check cookie
    bool _checkChallengeRetried, _downloadChallengeRetried;
    bool _updateLiveCheck;                 // --check-update-live (manual)
    bool _updateDownloading, _updateManual, _updateChecking;

    // Built-in update server base, stored xor+base64 in split parts so
    // the plain address never appears in source, UI, settings or docs.
    static string BuiltInUpdateBase()
    {
        string b64 = string.Concat("V9NttEydN", "utdw2qhTd", "F8thHBa6F", "aiXei");
        byte[] raw = Convert.FromBase64String(b64);
        byte[] key = { 0x3f, 0xa7, 0x19, 0xc4 };
        for (int i = 0; i < raw.Length; i++) raw[i] ^= key[i % key.Length];
        return Encoding.UTF8.GetString(raw);
    }

    // Strip the hidden address/host out of anything user-visible
    // (e.g. release notes that happen to mention it).
    static string ScrubHidden(string text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        string b = BuiltInUpdateBase();
        text = Regex.Replace(text, Regex.Escape(b), "", RegexOptions.IgnoreCase);
        string host = new Uri(b).Host;
        return Regex.Replace(text, Regex.Escape(host), "", RegexOptions.IgnoreCase);
    }

    static byte[] HexToBytes(string hex)
    {
        var bytes = new byte[hex.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        return bytes;
    }

    // Bot-check page carries toNumbers("a"), toNumbers("b"),
    // toNumbers("c"): AES-128-CBC decrypt c with key=a, iv=b, no
    // padding; the plaintext hex becomes Cookie: __test=<hex>.
    static bool TrySolveBotChallenge(string html, out string cookieHeader)
    {
        cookieHeader = "";
        if (string.IsNullOrEmpty(html)) return false;
        var m = Regex.Matches(html, @"toNumbers\(""([0-9a-fA-F]+)""\)");
        if (m.Count < 3) return false;
        try
        {
            byte[] key = HexToBytes(m[0].Groups[1].Value);
            byte[] iv = HexToBytes(m[1].Groups[1].Value);
            byte[] cipher = HexToBytes(m[2].Groups[1].Value);
            if (key.Length != 16 || iv.Length != 16 ||
                cipher.Length == 0 || cipher.Length % 16 != 0) return false;
            using var aes = Aes.Create();
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.None;
            aes.Key = key;
            aes.IV = iv;
            using var dec = aes.CreateDecryptor();
            byte[] plain = dec.TransformFinalBlock(cipher, 0, cipher.Length);
            cookieHeader = "__test=" +
                Convert.ToHexString(plain).ToLowerInvariant();
            return true;
        }
        catch { return false; }
    }

    static bool LooksLikeBotChallenge(string text) =>
        !string.IsNullOrEmpty(text) && text.Contains("toNumbers(");

    string[] UpdateHeaders(bool withCookie)
    {
        var h = new System.Collections.Generic.List<string>
            { "User-Agent: BDMapEditor/" + AppVersion };
        if (withCookie && _botCookie != "") h.Add("Cookie: " + _botCookie);
        return h.ToArray();
    }

    void FinishLiveCheck(string outcome)
    {
        if (!_updateLiveCheck) return;
        _updateLiveCheck = false;
        GD.Print("UPDATE-LIVE " + outcome);
        GetTree().Quit(0);
    }

    // Trim, add https:// if scheme missing, drop trailing slash.
    static string NormalizeUpdateServerUrl(string url)
    {
        url = (url ?? "").Trim();
        if (url == "") return "";
        if (!url.Contains("://")) url = "https://" + url;
        return url.TrimEnd('/');
    }

    // <server>/update.json, unless the user pasted the .json URL itself.
    static string UpdateJsonUrl(string serverUrl)
    {
        string u = NormalizeUpdateServerUrl(serverUrl);
        if (u == "") return "";
        return u.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? u : u + "/update.json";
    }

    // Parse the update server's update.json:
    // {version, download_url, notes, sha256, ...}. Relative download_url
    // resolves against the server base. False = unusable (fallback).
    static bool TryParseUpdateJson(string json, string serverUrl,
        out string version, out string notes, out string zipUrl, out string sha256)
    {
        version = ""; notes = ""; zipUrl = ""; sha256 = "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return false;
            string Get(string k) => r.TryGetProperty(k, out var v) &&
                v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            version = Get("version").Trim();
            notes = Get("notes");
            zipUrl = Get("download_url").Trim();
            sha256 = Get("sha256").Trim().ToLowerInvariant();
            if (version == "") return false;
            if (zipUrl != "" && !zipUrl.Contains("://"))
            {
                string b = NormalizeUpdateServerUrl(serverUrl);
                if (b.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    b = b[..b.LastIndexOf('/')];
                zipUrl = b + "/" + zipUrl.TrimStart('/');
            }
            return true;
        }
        catch { return false; }
    }

    // Screenshot/demo: mock newer version, dialog exactly as users see
    // it (version + notes + Download & Install, no address anywhere).
    void ShowUpdateDialogDemo()
    {
        _latestVersion = "2.19.0";
        _latestZipUrl = "https://example.com/update.zip";
        _latestSha256 = "";
        _latestFromBuiltIn = true;
        ShowUpdateDialog(
            $"Update available: v{_latestVersion}  (current v{AppVersion})",
            "Notun version ready!\n\n" +
            "- Road connection aro smooth\n" +
            "- Junction markings improved\n" +
            "- Bug fix + performance better\n\n" +
            "SHA256 verify hobe download-er pore.",
            "Download & Install click korle download hoye auto install + restart hobe.",
            true);
    }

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
        _updateTitle.Text = ScrubHidden(title);
        notes = ScrubHidden(notes);
        _updateNotes.Text = notes.Length > 1100 ? notes[..1100] + "..." : notes;
        _updateProgress.Text = ScrubHidden(progress);
        _updateDownloadBtn.Disabled = !canDownload;
        if (_rollbackBtn != null) _rollbackBtn.Disabled = !UpdateBackupExists();
        _updatePanel.Visible = true;
    }

    void CheckForUpdates(bool manual)
    {
        if (_updateCheckReq == null || _updateChecking) return;
        _updateManual = manual;
        _checkChallengeRetried = false;
        if (manual)
            ShowUpdateDialog("Update check hocche...",
                $"Current version: v{AppVersion}",
                "Internet connection lagbe. Ektu wait koro...", false);
        _updateChecking = true;
        _updateStage = "server";
        var err = _updateCheckReq.Request(UpdateJsonUrl(BuiltInUpdateBase()),
            UpdateHeaders(withCookie: true));
        if (err != Error.Ok) StartGitHubUpdateCheck(manual); // silent fallback
        else if (manual) SetStatus("Update check hocche...");
    }

    // Silent fallback only: user-facing text never names the source.
    void StartGitHubUpdateCheck(bool manual)
    {
        _updateStage = "github";
        var headers = new[] { "User-Agent: BDMapEditor/" + AppVersion, "Accept: application/vnd.github+json" };
        var err = _updateCheckReq.Request(
            $"https://api.github.com/repos/{UpdateRepo}/releases?per_page=10", headers);
        if (err != Error.Ok)
        {
            _updateChecking = false;
            if (manual)
                ShowUpdateDialog("Update check failed",
                    "Update check kora jay nai. Internet check kore abar " +
                    $"Update button chap dao.\n\nCurrent version: v{AppVersion}",
                    "", false);
            else SetStatus("Update check failed: internet reach hocche na.");
            FinishLiveCheck("failed stage=fallback-request");
        }
    }

    // Built-in server result: bot-check page -> solve + retry once;
    // newer -> dialog; same/older -> up-to-date (server authoritative);
    // any other failure -> silent fallback.
    void OnServerUpdateCompleted(long result, long code, byte[] body)
    {
        bool manual = _updateManual;
        string text = body != null && body.Length > 0
            ? Encoding.UTF8.GetString(body) : "";
        if (LooksLikeBotChallenge(text) && !_checkChallengeRetried &&
            TrySolveBotChallenge(text, out string cookie))
        {
            _botCookie = cookie;
            _checkChallengeRetried = true;
            var err = _updateCheckReq.Request(
                UpdateJsonUrl(BuiltInUpdateBase()), UpdateHeaders(withCookie: true));
            if (err == Error.Ok) return;
            StartGitHubUpdateCheck(manual);
            return;
        }
        bool ok = result == (long)HttpRequest.Result.Success && code == 200 &&
            TryParseUpdateJson(text, BuiltInUpdateBase(),
                out _latestVersion, out _latestNotes,
                out _latestZipUrl, out _latestSha256);
        if (!ok)
        {
            Log($"Update check: built-in server unusable (result {result}, HTTP {code}), fallback.");
            StartGitHubUpdateCheck(manual);
            return;
        }
        _updateChecking = false;
        _latestFromBuiltIn = true;
        FinishLiveCheck($"ok version={_latestVersion} " +
            $"newer={IsNewer(_latestVersion, AppVersion)} " +
            $"zip={(_latestZipUrl != "" ? "yes" : "no")} " +
            $"sha256={(_latestSha256 != "" ? "yes" : "no")}");
        if (!IsNewer(_latestVersion, AppVersion))
        {
            if (manual)
                ShowUpdateDialog("Tumi latest version-e acho",
                    $"Latest version: v{_latestVersion.TrimStart('v', 'V')}\n" +
                    $"Current version: v{AppVersion}\n\n" +
                    "Notun update asle startup-e popup asbe.",
                    "", false);
            return;
        }
        ShowUpdateDialog(
            $"Update available: v{_latestVersion.TrimStart('v', 'V')}  (current v{AppVersion})",
            (_latestNotes == "" ? "(Release note nai)" : _latestNotes) +
            (_latestSha256 != "" ? "\n\nSHA256 verify hobe download-er pore." : ""),
            _latestZipUrl == ""
                ? "Download ekhono ready na, pore abar try koro."
                : "Download & Install click korle download hoye auto install + restart hobe.",
            _latestZipUrl != "");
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
        if (_updateStage == "server")
        {
            OnServerUpdateCompleted(result, code, body);
            return;
        }
        _updateChecking = false;
        _latestFromBuiltIn = false;
        _latestSha256 = "";
        bool manual = _updateManual;
        if (result != (long)HttpRequest.Result.Success || code != 200)
        {
            if (manual)
                ShowUpdateDialog("Update check failed",
                    "Update check kora jay nai. Internet check kore pore " +
                    $"abar try koro.\n\nCurrent version: v{AppVersion}", "", false);
            else SetStatus("Update check failed: internet reach hocche na.");
            FinishLiveCheck($"failed stage=fallback http={code}");
            return;
        }
        string json = Encoding.UTF8.GetString(body);
        if (!TryParseReleases(json, out _latestVersion, out _latestNotes,
                out _latestZipUrl, out int releaseCount) ||
            releaseCount == 0 || _latestVersion == "")
        {
            if (manual)
                ShowUpdateDialog("Tumi latest version-e acho",
                    $"Current version: v{AppVersion}\n\n" +
                    "Notun update asle startup-e popup asbe, ba Update " +
                    "button chap dile ekhane dekhabe.", "", false);
            FinishLiveCheck("ok fallback=no-release");
            return;
        }
        FinishLiveCheck($"ok fallback version={_latestVersion} " +
            $"newer={IsNewer(_latestVersion, AppVersion)}");
        if (!IsNewer(_latestVersion, AppVersion))
        {
            if (manual)
                ShowUpdateDialog("Tumi latest version-e acho",
                    $"Latest version: {_latestVersion}\nCurrent version: v{AppVersion}\n\n" +
                    "Notun update asle startup-e popup asbe, ba Update button chap dile ekhane dekhabe.",
                    "", false);
            return;
        }
        ShowUpdateDialog(
            $"Update available: {_latestVersion}  (current v{AppVersion})",
            _latestNotes == "" ? "(Release note nai)" : _latestNotes,
            _latestZipUrl == ""
                ? "Download ekhono ready na, pore abar try koro."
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
        _downloadChallengeRetried = false;
        _updateDownloadBtn.Disabled = true;
        string zipPath = ProjectSettings.GlobalizePath("user://bdmap-update.zip");
        _updateDownloadReq.DownloadFile = zipPath;
        // Cookie only ever goes back to the built-in server, never to
        // a fallback download host.
        var err = _updateDownloadReq.Request(_latestZipUrl,
            UpdateHeaders(withCookie: _latestFromBuiltIn));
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
        string zipPath = ProjectSettings.GlobalizePath("user://bdmap-update.zip");
        // Bot-check page instead of the zip: solve + retry once with
        // the cookie (challenge HTML lands in the download file).
        if (!_downloadChallengeRetried && File.Exists(zipPath) &&
            new FileInfo(zipPath).Length < 1000000)
        {
            string maybeChallenge = "";
            try { maybeChallenge = File.ReadAllText(zipPath); } catch { }
            if (LooksLikeBotChallenge(maybeChallenge) &&
                TrySolveBotChallenge(maybeChallenge, out string cookie))
            {
                _botCookie = cookie;
                _downloadChallengeRetried = true;
                _updateDownloadReq.DownloadFile = zipPath;
                var retryErr = _updateDownloadReq.Request(_latestZipUrl,
                    UpdateHeaders(withCookie: true));
                if (retryErr == Error.Ok)
                {
                    _updateProgress.Text = "Downloading update...";
                    return; // still downloading
                }
            }
        }
        _updateDownloading = false;
        if (code != 200 || !File.Exists(zipPath) || new FileInfo(zipPath).Length < 1000000)
        {
            _updateProgress.Text = $"Download failed (HTTP {code}). Pore abar try koro.";
            _updateDownloadBtn.Disabled = false;
            return;
        }
        if (_latestSha256 != "")
        {
            string actual;
            using (var fs = File.OpenRead(zipPath))
            using (var sha = SHA256.Create())
                actual = Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
            if (actual != _latestSha256)
            {
                _updateProgress.Text =
                    "SHA256 mismatch - download corrupt/tampered, install bondho. " +
                    "Abar try koro.";
                _updateDownloadBtn.Disabled = false;
                Log($"Update SHA256 mismatch: expected {_latestSha256} got {actual}");
                return;
            }
            Log("Update SHA256 verified: " + actual);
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
