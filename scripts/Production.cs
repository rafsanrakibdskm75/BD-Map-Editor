using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

// v2.0 Production: settings, recent files, dirty/quit guard, autosave
// recovery, help/about, logging, new map.
public partial class Main
{
    public const string AppVersion = "2.16.1";
    bool _dirty;
    string _currentMapPath = "";
    double _autosaveSeconds = 60;
    readonly List<string> _recentFiles = new();

    class SettingsDto
    {
        public float GridSnap { get; set; } = 1f;
        public float RotationSnap { get; set; } = 15f;
        public double AutosaveSeconds { get; set; } = 60;
        public List<string> Recent { get; set; } = new();
        // v2.16 low-end + streaming + AI bridge
        public string Quality { get; set; } = "Medium";
        public string Streaming { get; set; } = "Medium";
        public bool McpBridge { get; set; } = true;
        public bool ShowPerfHud { get; set; } = true;
        public float SectorSize { get; set; } = 200f;
        public float GridStep { get; set; } = 5f;
        public bool SnapToGround { get; set; } = false;
    }

    string SettingsPath => ProjectSettings.GlobalizePath("user://settings.json");
    string AutosavePath => ProjectSettings.GlobalizePath("user://autosave.bdmap");

    void Log(string msg)
    {
        try
        {
            var path = ProjectSettings.GlobalizePath("user://editor.log");
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}\n");
        }
        catch { /* logging must never crash the editor */ }
    }

    void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return;
            var s = JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(SettingsPath));
            if (s == null) return;
            _gridSnap = Mathf.Clamp(s.GridSnap, 0.1f, 25f);
            _rotationSnap = Mathf.Clamp(s.RotationSnap, 1f, 90f);
            _autosaveSeconds = Math.Clamp(s.AutosaveSeconds, 15, 600);
            _recentFiles.Clear();
            _recentFiles.AddRange((s.Recent ?? new()).Where(File.Exists).Take(10));
            _quality = s.Quality is "Low" or "High" ? s.Quality : "Medium";
            _streamingMode = s.Streaming is "Low" or "High" or "Off" ? s.Streaming : "Medium";
            _mcpBridgeEnabled = s.McpBridge;
            _showPerfHud = s.ShowPerfHud;
            _sectorSize = Mathf.Clamp(s.SectorSize, 50f, 2000f);
            _gridStep = Mathf.Clamp(s.GridStep, 1f, 50f);
            _snapToGround = s.SnapToGround;
        }
        catch (Exception ex) { Log("Settings load failed: " + ex.Message); }
    }

    void SaveSettings()
    {
        try
        {
            var s = new SettingsDto
            {
                GridSnap = _gridSnap,
                RotationSnap = _rotationSnap,
                AutosaveSeconds = _autosaveSeconds,
                Recent = _recentFiles.Take(10).ToList(),
                Quality = _quality,
                Streaming = _streamingMode,
                McpBridge = _mcpBridgeEnabled,
                ShowPerfHud = _showPerfHud,
                SectorSize = _sectorSize,
                GridStep = _gridStep,
                SnapToGround = _snapToGround
            };
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(s,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log("Settings save failed: " + ex.Message); }
    }

    void AddRecent(string path)
    {
        _recentFiles.Remove(path);
        _recentFiles.Insert(0, path);
        while (_recentFiles.Count > 10) _recentFiles.RemoveAt(_recentFiles.Count - 1);
        SaveSettings();
    }

    void MarkDirty()
    {
        _dirty = true;
        UpdateTitle();
    }

    void MarkClean(string path)
    {
        _dirty = false;
        if (!string.IsNullOrEmpty(path)) { _currentMapPath = path; AddRecent(path); }
        UpdateTitle();
    }

    void UpdateTitle()
    {
        string name = string.IsNullOrEmpty(_currentMapPath)
            ? "Untitled Map" : Path.GetFileName(_currentMapPath);
        DisplayServer.WindowSetTitle(
            $"BD Map Editor v{AppVersion} - {name}{(_dirty ? " *" : "")}");
    }

    void InitProduction(Control top)
    {
        GetTree().AutoAcceptQuit = false;
        MakeButton("New Map", new Vector2(1000, 38), top, ConfirmNewMap, "New Map", "new");
        MakeButton("Recent", new Vector2(1112, 38), top, ShowRecent, "Recent maps", "recent");
        MakeButton("Settings", new Vector2(1196, 38), top, ShowSettings, "Settings", "settings");
        MakeButton("Help", new Vector2(1288, 38), top, ShowHelp, "Help", "help");
        MakeButton("About", new Vector2(1352, 38), top, ShowAbout, "About", "about");
        MakeButton("Update", new Vector2(1428, 38), top, () => CheckForUpdates(true), "Check for updates", "update");
        UpdateTitle();
        Log($"BD Map Editor v{AppVersion} started");
        // Crash/autosave recovery (skipped in self-test runs)
        bool selfTest = OS.GetCmdlineUserArgs().Any(a => a == "--self-test");
        if (!selfTest && File.Exists(AutosavePath) &&
            new FileInfo(AutosavePath).Length > 100)
        {
            var dlg = new ConfirmationDialog
            {
                Title = "Recover autosave?",
                DialogText = "An autosaved map was found from a previous session.\n" +
                             "Recover it? (Your current demo map will be replaced;\n" +
                             "Undo can bring it back.)",
                OkButtonText = "Recover",
                CancelButtonText = "Discard"
            };
            dlg.Theme = _uiTheme;
            AddChild(dlg);
            dlg.Confirmed += () =>
            {
                try
                {
                    PushUndo();
                    Restore(File.ReadAllText(AutosavePath));
                    MarkDirty();
                    SetStatus("Autosave recovered. Save Map diye save kore nao.");
                    Log("Autosave recovered");
                }
                catch (Exception ex) { SetStatus("Recovery FAILED: " + ex.Message); }
            };
            dlg.Canceled += () =>
            {
                try { File.Delete(AutosavePath); } catch { }
                Log("Autosave discarded by user");
            };
            dlg.PopupCentered(new Vector2I(520, 220));
        }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest)
        {
            if (!_dirty) { SaveSettings(); GetTree().Quit(); return; }
            var dlg = new ConfirmationDialog
            {
                Title = "Unsaved changes",
                DialogText = "Map-e unsaved change ache. Save na kore ber hoba?",
                OkButtonText = "Quit without saving",
                CancelButtonText = "Stay"
            };
            dlg.Theme = _uiTheme;
            AddChild(dlg);
            dlg.Confirmed += () => { SaveSettings(); GetTree().Quit(); };
            dlg.PopupCentered(new Vector2I(480, 200));
        }
    }

    void ConfirmNewMap()
    {
        if (!_dirty) { NewMap(); return; }
        var dlg = new ConfirmationDialog
        {
            Title = "New Map",
            DialogText = "Unsaved change hariye jabe. New map start korba?",
            OkButtonText = "New Map",
            CancelButtonText = "Cancel"
        };
            dlg.Theme = _uiTheme;
        AddChild(dlg);
        dlg.Confirmed += NewMap;
        dlg.PopupCentered(new Vector2I(480, 200));
    }

    void NewMap()
    {
        PushUndo();
        foreach (var c in _objectsRoot.GetChildren()) { _objectsRoot.RemoveChild(c); c.QueueFree(); }
        foreach (var s in _signs) s.Node?.QueueFree();
        foreach (var t in _triggers) t.Node?.QueueFree();
        foreach (var p in _placedAssets) p.Node?.QueueFree();
        _roads.Clear(); _prefabs.Clear(); _patches.Clear();
        _signs.Clear(); _triggers.Clear(); _placedAssets.Clear();
        _currentRoad = null; _currentPrefab = null; _currentPatch = null;
        _selected = null; _selectedAsset = null; _selectedSign = null; _selectedTrigger = null;
        RebuildRoads(); RebuildPatches(); RebuildPrefabs(); RefreshProps();
        _currentMapPath = "";
        _dirty = false;
        UpdateTitle();
        SetStatus("New empty map. Item type = Road diye start koro. (Undo = demo map back)");
        Log("New map created");
    }

    void ShowRecent()
    {
        var dlg = new AcceptDialog { Title = "Recent Maps" };
            dlg.Theme = _uiTheme;
        var list = new ItemList { CustomMinimumSize = new Vector2(560, 260) };
        foreach (var f in _recentFiles) list.AddItem(f);
        if (_recentFiles.Count == 0) list.AddItem("(no recent maps yet - Save/Load a map first)");
        list.ItemActivated += i =>
        {
            if (i < _recentFiles.Count) { LoadMap(_recentFiles[(int)i]); dlg.Hide(); }
        };
        dlg.AddChild(list);
        AddChild(dlg);
        dlg.PopupCentered(new Vector2I(620, 360));
    }

    void ShowSettings()
    {
        var dlg = new AcceptDialog { Title = "Settings" };
            dlg.Theme = _uiTheme;
        var vb = new VBoxContainer();
        SpinBox Row(string label, double min, double max, double step, double val)
        {
            var hb = new HBoxContainer();
            hb.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(220, 0) });
            var sp = new SpinBox { MinValue = min, MaxValue = max, Step = step, Value = val };
            hb.AddChild(sp);
            vb.AddChild(hb);
            return sp;
        }
        var grid = Row("Grid snap (m)", 0.1, 25, 0.1, _gridSnap);
        var rot = Row("Rotation snap (deg)", 1, 90, 1, _rotationSnap);
        var auto = Row("Autosave every (seconds)", 15, 600, 15, _autosaveSeconds);
        var sectorRow = Row("Sector size (m) 100/200/400/500/1000", 50, 2000, 50, _sectorSize);
        var gridRow = Row("Grid size (m)", 1, 50, 1, _gridStep);
        OptionButton OptRow(string label, string[] items, string current)
        {
            var hb = new HBoxContainer();
            hb.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(220, 0) });
            var ob = new OptionButton();
            foreach (var it in items) ob.AddItem(it);
            ob.Selected = Math.Max(0, Array.IndexOf(items, current));
            hb.AddChild(ob);
            vb.AddChild(hb);
            return ob;
        }
        var qualityOpt = OptRow("Quality (low-end PC = Low)",
            new[] { "Low", "Medium", "High" }, _quality);
        var streamOpt = OptRow("Sector streaming radius",
            new[] { "Low", "Medium", "High", "Off" }, _streamingMode);
        vb.AddChild(new Label
        {
            Text = "Streaming: Low 400m / Medium 700m / High 1200m.\n" +
                   "Camera-r baire sector hide, fire ashle abar load -\n" +
                   "full country map-o low-end PC-te smooth."
        });
        var mcpCheck = new CheckBox
        {
            Text = $"AI / MCP Bridge (127.0.0.1:{McpPort}) - jekono AI map banate parbe",
            ButtonPressed = _mcpBridgeEnabled
        };
        vb.AddChild(mcpCheck);
        var perfCheck = new CheckBox
        {
            Text = "Status bar-e FPS / draw calls / sectors dekhao",
            ButtonPressed = _showPerfHud
        };
        vb.AddChild(perfCheck);
        vb.AddChild(new Label { Text = "Settings auto-save hobe, next start-eo thakbe." });
        dlg.AddChild(vb);
        AddChild(dlg);
        dlg.Confirmed += () =>
        {
            _gridSnap = (float)grid.Value;
            _rotationSnap = (float)rot.Value;
            _autosaveSeconds = auto.Value;
            string newQuality = qualityOpt.GetItemText(qualityOpt.Selected);
            string newStreaming = streamOpt.GetItemText(streamOpt.Selected);
            bool qualityChanged = newQuality != _quality;
            _showPerfHud = perfCheck.ButtonPressed;
            SetSectorSize((float)sectorRow.Value);
            if (Math.Abs(gridRow.Value - _gridStep) > 0.01) ApplyGridStep((float)gridRow.Value);
            if (mcpCheck.ButtonPressed != _mcpBridgeEnabled) ToggleMcpBridge();
            ApplyQuality(newQuality, false);
            SetStreamingMode(newStreaming);
            if (qualityChanged) { RebuildRoads(); RebuildPatches(); }
            SaveSettings();
            UpdatePerfHud(true);
            SetStatus($"Settings saved: quality {_quality}, streaming {_streamingMode}, " +
                      $"MCP {(_mcpListening ? "on" : "off")}, sector {_sectorSize:0}m, grid {_gridStep:0}m, autosave {_autosaveSeconds}s");
        };
        dlg.PopupCentered(new Vector2I(560, 520));
    }

    void ShowHelp()
    {
        var dlg = new AcceptDialog
        {
            Title = "Help - Shortcuts",
            DialogText =
                "CAMERA: Right-drag orbit, Middle-drag pan, Wheel zoom, WASD/QE fly\n" +
                "ROAD: click ground = node, drag red node = curve\n" +
                "  Shift+Click ground = 15deg angle snap (straight road)\n" +
                "  Shift+Click node = insert node, Shift+Drag node = height\n" +
                "  Enter = finish road\n" +
                "PREFAB: click = place junction, drag center = move\n" +
                "PATCH: click = place, drag yellow point = height\n" +
                "SIGN / TRIGGER: click = place, drag = move, R = rotate, Del = delete\n" +
                "MODEL: Assets = import/configure/library, click placed model = drag\n" +
                "Ctrl+S save, Ctrl+Z undo, Ctrl+Y redo, Ctrl+D duplicate, Del delete\n" +
                "Check = validation report, Export = GLB / JSON\n" +
                "Map menu: Generate Test Highway 5km (streaming test)\n" +
                "Settings: Quality Low/Medium/High + streaming radius\n" +
                "Window: AI / MCP Bridge - Claude/Cursor/VS Code diye\n" +
                "  map banano jay (mcp/README.md)\n" +
                "Ctrl+C/V copy/paste model, M measure, 1/2/3 camera\n" +
                "  bookmark (Ctrl+1/2/3 save), Map > Statistics /\n" +
                "  Export Current Sector. Sector size Settings-e.\n" +
                "Autosave + .bak backup = 0 loss. Full guide: USER-MANUAL.md"
        };
            dlg.Theme = _uiTheme;
        AddChild(dlg);
        dlg.PopupCentered(new Vector2I(760, 460));
    }

    void ShowAbout()
    {
        var dlg = new AcceptDialog
        {
            Title = "About BD Map Editor",
            DialogText =
                $"BD Map Editor v{AppVersion}\n" +
                "ETS2-style map editor - roads, junctions, terrain,\n" +
                "bezier patches, bridges, signs, triggers, model import.\n\n" +
                "Made for Md / BD Map Studio.\n" +
                "Clean-room software: no SCS/ETS2 code or assets.\n" +
                "Map format: .bdmap (JSON) + GLB export."
        };
            dlg.Theme = _uiTheme;
        AddChild(dlg);
        dlg.PopupCentered(new Vector2I(520, 340));
    }
}
