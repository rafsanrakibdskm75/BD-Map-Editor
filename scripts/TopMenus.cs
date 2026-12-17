using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// v2.13.1: real top-bar menus. Before this, File/Edit/Selection/View/Map/
// Window were plain buttons that only set a status text ("menu - later
// parts"), so on Md's PC every top-bar menu looked broken. Each menu is now
// a MenuButton with a real PopupMenu wired to the existing editor actions.
public partial class Main
{
    readonly Dictionary<string, PopupMenu> _topMenus = new();
    readonly Dictionary<string, Action> _menuActions = new();

    void BuildTopMenus(Control top)
    {
        var menus = new (string Name, (string Item, Action Act)[] Items)[]
        {
            ("File", new (string, Action)[]
            {
                ("New Map", ConfirmNewMap),
                ("Open Map...", () => _loadDialog.PopupCentered(new Vector2I(800, 500))),
                ("Import .bdmap...", ShowImportBdmapDialog),
                ("Import Map (merge into current)...", ShowImportMergeDialog),
                ("---", () => { }),
                ("Save Map...", () => _saveDialog.PopupCentered(new Vector2I(800, 500))),
                ("Save As...", () => _saveDialog.PopupCentered(new Vector2I(800, 500))),
                ("Recent Maps", ShowRecent),
                ("Export...", () => _exportDialog.PopupCentered(new Vector2I(900, 560))),
                ("Quit", () => _Notification((int)NotificationWMCloseRequest)),
            }),
            ("Edit", new (string, Action)[]
            {
                ("Undo", Undo),
                ("Redo", Redo),
                ("Duplicate", DuplicateSelected),
                ("Copy Selected (Ctrl+C)", CopySelectedModel),
                ("Paste (Ctrl+V)", () => PasteModel()),
                ("Snap Model to Ground", SnapSelectedToGround),
                ("Snap to Ground On/Off", ToggleSnapToGround),
                ("Delete", DeleteSelected),
            }),
            ("Selection", new (string, Action)[]
            {
                ("Select All Objects", SelectAllObjects),
                ("Deselect", DeselectAll),
                ("Delete Selected", DeleteSelected),
                ("Duplicate Selected", DuplicateSelected),
                ("Group (Ctrl+G)", GroupSelection),
                ("Ungroup (Ctrl+Shift+G)", UngroupSelection),
                ("Align Left", () => AlignSelection("left")),
                ("Align Center X", () => AlignSelection("centerX")),
                ("Align Right", () => AlignSelection("right")),
                ("Align Top", () => AlignSelection("top")),
                ("Align Center Z", () => AlignSelection("centerZ")),
                ("Align Bottom", () => AlignSelection("bottom")),
                ("Distribute Horizontal", () => DistributeSelection(true)),
                ("Distribute Vertical", () => DistributeSelection(false)),
                ("Hide Selected", () => SetSelectionHidden(true)),
                ("Show Selected", () => SetSelectionHidden(false)),
                ("Lock Selected", () => SetSelectionLocked(true)),
                ("Unlock Selected", () => SetSelectionLocked(false)),
            }),
            ("View", new (string, Action)[]
            {
                ("Realistic View (F5)", () => SetViewMode("Realistic")),
                ("Editing View (F6)", () => SetViewMode("Editing")),
                ("Debug View (F7)", () => SetViewMode("Debug")),
                ("Debug Wireframe (F8)", () =>
                {
                    if (_viewMode != "Debug") SetViewMode("Debug");
                    SetDebugWireframe(!_debugWireframe);
                }),
                ("Collision Preview", () => ToggleCollisionPreview()),
                ("Volumetric Fog On/Off (heavy)", ToggleVolumetricFog),
                ("Weather: Morning", () => ApplyWeatherPreset("Morning")),
                ("Weather: Noon", () => ApplyWeatherPreset("Noon")),
                ("Weather: Afternoon Golden", () => ApplyWeatherPreset("Afternoon Golden")),
                ("Weather: Overcast", () => ApplyWeatherPreset("Overcast")),
                ("Weather: Monsoon Rain", () => ApplyWeatherPreset("Monsoon Rain")),
                ("Weather: Dusk", () => ApplyWeatherPreset("Dusk")),
                ("Reflection Probe On/Off (High)", ToggleReflectionProbe),
                ("Vegetation Density +", () => SetVegDensity(_vegDensityFactor + 0.25f)),
                ("Vegetation Density -", () => SetVegDensity(_vegDensityFactor - 0.25f)),
                ("Drainage Ditch On/Off", () =>
                {
                    _showDrainage = !_showDrainage; RebuildRoads(); SaveSettings();
                    SetStatus("Drainage ditch: " + (_showDrainage ? "on" : "off"));
                }),
                ("Electric Poles + Wires On/Off", () =>
                {
                    _showElectricPoles = !_showElectricPoles; RebuildRoads(); SaveSettings();
                    SetStatus("Electric poles: " + (_showElectricPoles ? "on" : "off"));
                }),
                ("Reset Camera", ResetCamera),
                ("Top View (Alt+1)", () => SetCameraView("Top")),
                ("Front View (Alt+2)", () => SetCameraView("Front")),
                ("Side View (Alt+3)", () => SetCameraView("Side")),
                ("Bottom View (Alt+4)", () => SetCameraView("Bottom")),
                ("Orthographic On/Off (O)", ToggleOrtho),
                ("Focus Selected (F)", () => FocusSelected()),
                ("Origin Axes On/Off", ToggleOriginAxes),
                ("Toggle Grid", ToggleGrid),
                ("Zoom In", () => { _camDist = Mathf.Clamp(_camDist * 0.7f, 4f, 800f); UpdateCamera(); }),
                ("Zoom Out", () => { _camDist = Mathf.Clamp(_camDist * 1.4f, 4f, 800f); UpdateCamera(); }),
                ("Bookmark 1: Go (1)", () => RecallBookmark(0)),
                ("Bookmark 2: Go (2)", () => RecallBookmark(1)),
                ("Bookmark 3: Go (3)", () => RecallBookmark(2)),
                ("Bookmark 1: Save (Ctrl+1)", () => SaveBookmark(0)),
                ("Bookmark 2: Save (Ctrl+2)", () => SaveBookmark(1)),
                ("Bookmark 3: Save (Ctrl+3)", () => SaveBookmark(2)),
            }),
            ("Map", new (string, Action)[]
            {
                ("Validate Map", ShowValidation),
                ("Export...", () => _exportDialog.PopupCentered(new Vector2I(900, 560))),
                ("Sector Info", ShowSectorInfo),
                ("Generate Test Highway 5km", GenerateTestHighway5km),
                ("Measure Distance (M)", ToggleMeasure),
                ("Map Statistics", ShowMapStatistics),
                ("Export Current Sector Only...", () => _sectorExportDialog.PopupCentered(new Vector2I(800, 500))),
                ("Streaming: Low (400m)", () => { SetStreamingMode("Low"); SaveSettings(); }),
                ("Streaming: Medium (700m)", () => { SetStreamingMode("Medium"); SaveSettings(); }),
                ("Streaming: High (1200m)", () => { SetStreamingMode("High"); SaveSettings(); }),
                ("Streaming: Off", () => { SetStreamingMode("Off"); SaveSettings(); }),
                ("New Road", NewRoad),
                ("Finish Road", FinishRoad),
            }),
            ("Window", new (string, Action)[]
            {
                ("Hierarchy", () => ToggleHierarchy()),
                ("Assets / Content Browser", ToggleContentBrowser),
                ("Asset Manager", () => ToggleAssetManager()),
                ("Configure Pro (LOD/Pivot/Slots)", () => ToggleConfigurePro()),
                ("Terrain Pro", () => SetItemType("Terrain")),
                ("Restore Default Models", RestoreDefaultModels),
                ("AI / MCP Console", () => ToggleMcpConsole()),
                ("AI / MCP Bridge On/Off", ToggleMcpBridge),
                ("Quality: Low (low-end PC)", () => { ApplyQuality("Low"); RebuildRoads(); RebuildPatches(); SaveSettings(); }),
                ("Quality: Medium", () => { ApplyQuality("Medium"); RebuildRoads(); RebuildPatches(); SaveSettings(); }),
                ("Quality: High", () => { ApplyQuality("High"); RebuildRoads(); RebuildPatches(); SaveSettings(); }),
                ("Settings", ShowSettings),
                ("Check for Updates", () => CheckForUpdates(true)),
                ("Tutorial", ShowTutorial),
                ("Licenses / Third-Party", ShowLicenses),
                ("Help", ShowHelp),
                ("About", ShowAbout),
            }),
        };

        // Official BD Map Editor logo (Md, 2026-12-14) left of the menus.
        var logoTex = GD.Load<Texture2D>("res://icon.png");
        if (logoTex != null)
            top.AddChild(new TextureRect
            {
                Name = "TopBarLogo",
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                Texture = logoTex,
                Position = new Vector2(6, 2),
                Size = new Vector2(32, 32),
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                TooltipText = "BD Map Editor"
            });
        float x = 44;
        foreach (var (name, items) in menus)
        {
            var mb = new MenuButton { Text = name, Position = new Vector2(x, 4) };
            var popup = mb.GetPopup();
            foreach (var (item, act) in items)
            {
                if (item == "---") { popup.AddSeparator(); continue; }
                popup.AddItem(item);
                _menuActions[name + "|" + item] = act;
            }
            string menuName = name;
            popup.IdPressed += id =>
            {
                string item = popup.GetItemText((int)id);
                InvokeMenuAction(menuName, item);
            };
            top.AddChild(mb);
            _topMenus[name] = popup;
            x += 80;
        }
    }

    bool InvokeMenuAction(string menu, string item)
    {
        if (_menuActions.TryGetValue(menu + "|" + item, out var act))
        {
            act();
            return true;
        }
        return false;
    }

    void ToggleContentBrowser()
    {
        _browserPanel.Visible = !_browserPanel.Visible;
        if (_browserPanel.Visible)
        {
            RefreshAssetList();
            var def = SelectedDef() ?? _assetDefs.FirstOrDefault();
            if (def != null) SelectBrowserAsset(_assetDefs.IndexOf(def));
        }
    }

    void SelectAllObjects()
    {
        var all = AllSelItems()
            .Where(i => !ItemLocked(i) && ItemEditorVisible(i)).ToList();
        SetMultiSelection(all);
    }

    void DeselectAll()
    {
        ClearMultiSelection(silent: true);
        Select(null);
        _selectedAsset = null;
        _selectedSign = null;
        _selectedTrigger = null;
        _selectedWater = null;
        _selectedTerrain = null;
        DetachGizmo();
        RefreshProps();
        SetStatus("Deselected.");
    }

    void ResetCamera()
    {
        _camYaw = -0.7f;
        _camPitch = -0.55f;
        _camDist = 60f;
        _camTarget = Vector3.Zero;
        UpdateCamera();
        SetStatus("Camera reset.");
    }

    void TopView() => SetCameraView("Top");

    void ToggleGrid()
    {
        if (_gridNode != null)
        {
            _gridNode.Visible = !_gridNode.Visible;
            SetStatus("Grid " + (_gridNode.Visible ? "on." : "off."));
        }
    }

    void ShowSectorInfo()
    {
        var sector = new Vector2I(
            Mathf.FloorToInt(_camTarget.X / _sectorSize),
            Mathf.FloorToInt(_camTarget.Z / _sectorSize));
        SetStatus($"Camera sector {sector} ({_sectorSize:0}m), loaded {_sectorsLoaded}/{_sectorsTotal} sectors, " +
                  $"visible {_holdersVisible}/{_holdersTotal} objects, streaming {_streamingMode} " +
                  $"({StreamingRadius:0}m), target ({_camTarget.X:0}, {_camTarget.Z:0}).");
    }
}
