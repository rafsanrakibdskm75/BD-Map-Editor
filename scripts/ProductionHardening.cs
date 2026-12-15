using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

// v2.17.0: production hardening.
// - ZIP/path-traversal protection for .bdmap load + asset ZIP import
//   (reject ../, absolute paths, drive paths, symlink entries).
// - Crash recovery: session lock file; if the previous session did not
//   exit cleanly, crash.log gets an entry with the last-action
//   breadcrumb and the autosave recovery dialog is offered.
// - First-launch tutorial (5 steps + logo, don't-show-again persisted,
//   Help/Window > Tutorial reopens).
// - Licensing page (About > Licenses) with third-party notices.
public partial class Main
{
    // ---------------------------------------------------------- ZIP safety
    // Returns the safe destination path for a zip entry under root, or
    // null when the entry must be rejected (traversal / absolute /
    // symlink). Directory entries return "" (skip, not an error).
    static string SafeZipEntryDest(string root, ZipArchiveEntry entry)
    {
        string name = entry.FullName.Replace('\\', '/');
        if (name.EndsWith("/")) return "";
        if (name.StartsWith("/") || name.StartsWith("~")) return null;
        if (name.Length >= 2 && char.IsLetter(name[0]) && name[1] == ':')
            return null; // drive-absolute C:/...
        var segments = name.Split('/');
        if (segments.Any(s => s == ".." || s == "")) return null;
        // Unix symlink entries: file-type bits 0xA000 in external attrs.
        int unixMode = (entry.ExternalAttributes >> 16) & 0xFFFF;
        if ((unixMode & 0xF000) == 0xA000) return null;
        string rootFull = Path.GetFullPath(root);
        string dest = Path.GetFullPath(Path.Combine(rootFull,
            name.Replace('/', Path.DirectorySeparatorChar)));
        string prefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull : rootFull + Path.DirectorySeparatorChar;
        return dest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? dest : null;
    }

    // Extract a zip with traversal protection. Unsafe entries are
    // skipped and counted, never written outside destDir.
    (int Extracted, int Skipped) ExtractZipSafely(string zipPath, string destDir)
    {
        Directory.CreateDirectory(destDir);
        int extracted = 0, skipped = 0;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            string dest = SafeZipEntryDest(destDir, entry);
            if (dest == "") continue;
            if (dest == null) { skipped++; continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            using var s = entry.Open();
            using var outFs = new FileStream(dest, FileMode.Create);
            s.CopyTo(outFs);
            extracted++;
        }
        if (skipped > 0)
            Log($"ZIP safety: {skipped} unsafe entr{(skipped == 1 ? "y" : "ies")} " +
                $"rejected from {zipPath} (traversal/absolute/symlink)");
        return (extracted, skipped);
    }

    // ---------------------------------------------------------- MCP paths
    // AI file access restriction: by default MCP save/load/export paths
    // must resolve inside user://, the current map folder, or the
    // project folder, with an allowed extension. Full permission (or an
    // explicit confirm flag) may write elsewhere. Traversal that
    // escapes the allowed roots is rejected.
    string UserDirPath => ProjectSettings.GlobalizePath("user://");
    string ProjectDirPath => ProjectSettings.GlobalizePath("res://");

    List<string> McpAllowedRoots()
    {
        var roots = new List<string> { UserDirPath, ProjectDirPath };
        if (!string.IsNullOrEmpty(_currentMapPath))
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(_currentMapPath));
            if (!string.IsNullOrEmpty(dir)) roots.Add(dir);
        }
        return roots.Select(r => Path.GetFullPath(r)).Distinct().ToList();
    }

    static bool PathInside(string fullPath, string root)
    {
        string prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root : root + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
               || string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase);
    }

    // Returns (ok, normalizedPath, error).
    (bool, string, string) McpCheckPath(string path, string[] allowedExts,
                                        bool confirm)
    {
        if (string.IsNullOrWhiteSpace(path))
            return (false, "", "path lagbe (empty path not allowed)");
        string p = path.Trim();
        if (p.StartsWith("user://", StringComparison.OrdinalIgnoreCase))
            p = Path.Combine(UserDirPath, p["user://".Length..]);
        else if (p.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
            p = Path.Combine(ProjectDirPath, p["res://".Length..]);
        string full;
        try { full = Path.GetFullPath(p); }
        catch (Exception ex) { return (false, "", "invalid path: " + ex.Message); }
        string ext = Path.GetExtension(full).ToLowerInvariant();
        if (allowedExts.Length > 0 && !allowedExts.Contains(ext))
            return (false, full,
                $"file extension '{ext}' allowed na (allowed: {string.Join(", ", allowedExts)})");
        bool inside = McpAllowedRoots().Any(r => PathInside(full, r));
        if (inside) return (true, full, "");
        if (_mcpPermission == "Full" || confirm)
            return (true, full, "");
        return (false, full,
            "path allowed root-er baire: " + full +
            " | AI file access shudhu user://, current map folder, project folder-e. " +
            "Baire save korte MCP permission Full koro (AI Console) ba confirm:true dao.");
    }

    // ---------------------------------------------------------- crash guard
    string SessionLockPath => ProjectSettings.GlobalizePath("user://session.lock");
    string CrashLogPath => ProjectSettings.GlobalizePath("user://crash.log");
    bool _previousSessionCrashed;
    string _previousSessionInfo = "";
    string _lastBreadcrumb = "startup";
    double _breadcrumbTimer;

    void InitSessionGuard()
    {
        try
        {
            if (File.Exists(SessionLockPath))
            {
                _previousSessionInfo = File.ReadAllText(SessionLockPath).Trim();
                // A lock left behind = previous session did not exit
                // cleanly (crash / kill / power loss). Self-test runs
                // also leave one if killed; that is still honest.
                _previousSessionCrashed = _previousSessionInfo.Length > 0;
                if (_previousSessionCrashed)
                {
                    File.AppendAllText(CrashLogPath,
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Previous session " +
                        $"did not exit cleanly. Last known state: {_previousSessionInfo}\n");
                    Log("Crash recovery: previous session lock found: " +
                        _previousSessionInfo);
                }
            }
            WriteSessionLock("startup");
        }
        catch { /* session guard must never block startup */ }
    }

    void WriteSessionLock(string action)
    {
        try
        {
            File.WriteAllText(SessionLockPath,
                $"pid={System.Diagnostics.Process.GetCurrentProcess().Id} " +
                $"version={AppVersion} started={DateTime.Now:yyyy-MM-dd HH:mm:ss} " +
                $"lastAction={action} map={_currentMapPath}");
        }
        catch { }
    }

    // Last-action breadcrumb for crash.log (throttled file writes).
    void Breadcrumb(string action)
    {
        _lastBreadcrumb = action;
        double now = Time.GetTicksMsec() / 1000.0;
        if (now - _breadcrumbTimer < 2.0) return;
        _breadcrumbTimer = now;
        WriteSessionLock(action);
    }

    void MarkSessionClean()
    {
        try { if (File.Exists(SessionLockPath)) File.Delete(SessionLockPath); }
        catch { }
    }

    // ---------------------------------------------------------- tutorial
    bool _tutorialSeen;
    Panel _tutorialPanel;
    CheckBox _tutorialDontShow;

    void BuildTutorialUi(Control root)
    {
        _tutorialPanel = MakePanel(new Rect2(400, 100, 800, 650));
        _tutorialPanel.Visible = false;
        root.AddChild(_tutorialPanel);
        var logoTex = GD.Load<Texture2D>("res://logo.png");
        if (logoTex != null)
            _tutorialPanel.AddChild(new TextureRect
            {
                Name = "TutorialLogo",
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                Texture = logoTex,
                Position = new Vector2(250, 14),
                Size = new Vector2(300, 170),
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            });
        MakeHeader("WELCOME TO BD MAP EDITOR - 5 STEP-E START",
            new Vector2(180, 196), _tutorialPanel);
        var steps = new Label
        {
            Position = new Vector2(36, 232), Size = new Vector2(728, 300),
            Text =
                "1. ROAD BANANO: Left panel theke Road select koro, ground-e click = node,\n" +
                "    Enter = finish. Node drag kore curve, Shift+Click = straight snap.\n\n" +
                "2. JUNCTION + BRIDGE: Prefab item diye Cross/T/Y junction bosao;\n" +
                "    road select kore Bridge Wizard diye Beam/Arch/Suspension bridge.\n\n" +
                "3. MODEL IMPORT: Assets / Content Browser theke nijer GLB/OBJ/ZIP\n" +
                "    import koro, configure kore map-e bosao. Texture-o change kora jay.\n\n" +
                "4. TERRAIN + WATER: Terrain item-e sculpt/paint brush, Water item-e\n" +
                "    pond/river. F5 Realistic, F6 Editing, F7 Debug view.\n\n" +
                "5. CHECK + EXPORT: Map > Validate Map diye error check koro, tarpor\n" +
                "    Export .bdmap / GLB / Unity / Unreal / Godot. Ctrl+S = save (+ .bak).\n\n" +
                "AI diyeo map banano jay: Window > AI / MCP Console (Claude/Cursor/VS Code).",
        };
        steps.AddThemeFontSizeOverride("font_size", 14);
        _tutorialPanel.AddChild(steps);
        _tutorialDontShow = new CheckBox
        {
            Text = "Don't show again (ar dekhaiyo na)",
            Position = new Vector2(36, 596),
            ButtonPressed = _tutorialSeen,
        };
        _tutorialPanel.AddChild(_tutorialDontShow);
        MakeButton("Start Editing", new Vector2(600, 592), _tutorialPanel, () =>
        {
            _tutorialSeen = _tutorialDontShow.ButtonPressed;
            SaveSettings();
            _tutorialPanel.Visible = false;
            SetStatus("Tutorial bondho. Help > Tutorial theke abar khula jabe.");
        });
    }

    void ShowTutorial()
    {
        if (_tutorialPanel == null) return;
        _tutorialDontShow.ButtonPressed = _tutorialSeen;
        _tutorialPanel.Visible = true;
    }

    void MaybeShowFirstLaunchTutorial()
    {
        var args = OS.GetCmdlineUserArgs();
        if (_tutorialSeen || args.Any(a => a == "--self-test" ||
                a.StartsWith("--show-") || a == "--benchmark"))
            return;
        ShowTutorial();
    }

    // ---------------------------------------------------------- licensing
    const string LicensingText =
        "BD Map Editor - Third-Party Licenses\n\n" +
        "RoadArchitect meshes (ra_*.glb in asset library) and textures\n" +
        "(textures/) from https://github.com/MicroGSD/RoadArchitect\n" +
        "- MIT License. Copyright (c) Micro GSD.\n" +
        "Converted FBX -> GLB, geometry unchanged.\n" +
        "Full license: https://github.com/MicroGSD/RoadArchitect/blob/master/LICENSE\n\n" +
        "Godot Engine 4.4 - MIT License.\n" +
        "Copyright (c) 2014-present Godot Engine contributors.\n" +
        "https://godotengine.org/license\n\n" +
        "BD starter models (bd_*.glb) were generated for this project\n" +
        "with the Sculta tool; no third-party model assets are claimed\n" +
        "as original where they are not. Procedural BD props\n" +
        "(bd_concrete_building, bd_brick_house, bd_tin_house,\n" +
        "bd_market_stall, bd_electric_pole, bd_boundary_wall,\n" +
        "bd_drainage_ditch) are original to this project.\n\n" +
        "BD Map Editor logo supplied by Md (project owner).\n\n" +
        "Clean-room software: no SCS Software / ETS2 code or assets.\n" +
        "Your imported assets remain yours - check their licenses\n" +
        "before public/commercial release of a map.";

    void ShowLicenses()
    {
        var dlg = new AcceptDialog { Title = "Licenses / Third-Party Notices" };
        var text = new RichTextLabel
        {
            CustomMinimumSize = new Vector2(640, 440),
            Text = LicensingText, ScrollActive = true,
            SelectionEnabled = true,
        };
        dlg.AddChild(text);
        dlg.Theme = _uiTheme;
        AddChild(dlg);
        dlg.PopupCentered(new Vector2I(700, 520));
    }
}
