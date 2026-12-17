using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Environment = Godot.Environment;

// BD Map Editor - C# foundation
// Part 1 convert (editor shell) + Part 2 (Road item: click nodes, spline curve,
// presets, properties, node drag). ETS2-style, editor only.
public partial class Main : Node3D
{
    static readonly string[] ItemTypes = { "Select", "Road", "Prefab", "Bezier Patch", "Terrain", "Model", "Sign", "Trigger", "Water", "Ramp Connect" };
    static readonly string[] Tools = { "Select", "Move", "Rotate", "Scale" };
    static readonly (string Name, float Width)[] RoadPresets =
    {
        ("Village 4m", 4f), ("Rural 5m", 5f), ("Local 6m", 6f), ("District 7m", 7f),
        ("Regional 7.5m", 7.5f), ("National 14m", 14f), ("Divided 21m", 21f)
    };

    static ShaderMaterial NoiseMat(Color baseCol, Color varCol, float scale, float strength, float rough = 0.95f)
    {
        var m = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/noise_surface.gdshader") };
        m.SetShaderParameter("base_color", baseCol);
        m.SetShaderParameter("variation_color", varCol);
        m.SetShaderParameter("noise_scale", scale);
        m.SetShaderParameter("variation_strength", strength);
        m.SetShaderParameter("roughness_value", rough);
        return m;
    }
    static ShaderMaterial VegMat() => new()
    {
        Shader = GD.Load<Shader>("res://shaders/vegetation_wind.gdshader")
    };

    // Road surface textures (RoadArchitect diffuse, MIT - see THIRD-PARTY.txt).
    // Ribbon UVs: u 0-1 across width, v = distance/10 along length, so the
    // texture tiles every 10 m; Uv1Scale.x repeats across wide roads.
    public static readonly string[] RoadSurfaces =
        { "Asphalt", "Asphalt HD", "Concrete", "Brick", "Cobblestone", "Dirt" };
    static readonly System.Collections.Generic.Dictionary<string, Texture2D> _surfaceTex = new();
    // v2.14: custom texture / tint / scale override the preset surface.
    Material SurfaceMat(string surface, string customTex, string tintHex, float texScale, float width)
    {
        float scale = texScale > 0 ? texScale : 1f;
        var tint = ParseTint(tintHex, new Color(0.92f, 0.92f, 0.92f));
        Texture2D tex = null;
        if (!string.IsNullOrEmpty(customTex)) tex = LoadUserTexture(customTex);
        if (tex == null && string.IsNullOrEmpty(customTex))
            tex = PresetSurfaceTexture(surface);
        if (tex == null)
        {
            // Realistic procedural surfaces (no texture file needed).
            var t = tint / 0.92f;
            if (surface == "Concrete") return ConcreteMat(t);
            if (surface == "Dirt") return TerrainMat("Soil", tintHex);
            return AsphaltMat(t); // Asphalt + fallback
        }
        var preset = MaterialLibrary.TryGetValue(surface, out var pr)
            ? pr : MaterialLibrary["Asphalt"];
        return PbrMat(preset, customTex, tint, scale, width, tex);
    }

    Material RoadSurfaceMat(RoadData road)
    {
        string tint = road.TintHex;
        if (road.Wetness > 0.01f || Math.Abs(road.WornAmount - 0.25f) > 0.01f)
        {
            var c = ParseTint(tint, new Color(0.92f, 0.92f, 0.92f));
            c = c.Lerp(new Color(0.55f, 0.53f, 0.5f),
                Mathf.Clamp((road.WornAmount - 0.25f) * 0.5f, 0f, 0.4f));
            c = c.Lerp(new Color(0.16f, 0.17f, 0.19f),
                Mathf.Clamp(road.Wetness, 0f, 1f) * 0.55f);
            tint = TintHex(c);
        }
        return SurfaceMat(road.Surface, road.CustomTexture, tint,
            road.TexScale, road.Width);
    }

    public class RoadData
    {
        public string Name = "Road_01";
        public float Width = 7f;
        public List<Vector3> Nodes = new();
        // Part 3 road sides
        public float TerrainSize = 18f;
        public string TerrainProfile = "Plain";
        public string TerrainMaterial = "Grass"; // Plain/Hill/Down/Embankment
        public float SidewalkWidth = 1.5f;
        public float VegetationDensity = 50f; // 0-100
        public bool Railing = true;
        public bool Bridge = false;
        public float BridgeHeight = 6f;
        public string BridgeType = "Beam"; // Beam/Causeway/Arch/Suspension
        public string RailingType = "W-Beam";
        public string DividerType = "None";
        // roadside objects along spline
        public string SideObjectName = "";
        public float SideSpacing = 25f, SideOffset = 3f, SideScale = 1f, SideRotation = 0f;
        public string SideMode = "Both"; // Both/Left/Right
        public bool SideFaceRoad = true, SideJitter = false;
        public string Surface = "Asphalt"; // Asphalt/Asphalt HD/Concrete/Brick/Cobblestone/Dirt
        // v2.14 changeable textures (custom image overrides preset/material)
        public string CustomTexture = "", TintHex = "";
        public float TexScale = 1f;
        public string TerrainTexture = "", TerrainTintHex = "";
        public float TerrainTexScale = 1f;
        public string Flags = ""; // NoCollision,NoAI,Secret,LeftHand,ShowOnMap,Tunnel
        public float ViewDistance = 800f;
        // v2.16 road markings
        public string MarkCenter = "Solid"; // None/Solid/Dashed/Double
        public string MarkCenterColor = "Yellow"; // White/Yellow
        public bool MarkEdge = true;
        public string MarkEdgeColor = "White";
        public int MarkLanes = 0; // 0 = auto by width
        public string MarkArrows = "None"; // None/Straight/Left/Right
        public float MarkArrowInterval = 50f;
        public bool MarkStopLine = true;
        // v2.17.0 Phase 3 road-pro (defaults = old .bdmap unchanged)
        public int LaneCount = 0; // 0 auto; MarkLanes kept as legacy mirror
        public float LaneWidth = 3.5f;
        public float ShoulderWidth = 0f;
        public bool WidthFromLanes = false;
        public bool LaneArrowsPerLane = false;
        public float BankAngleDeg = 0f;
        public bool AutoBank = false;
        // v2.17.0 pro: hierarchy flags (persisted in DTO)
        public bool Hidden, Locked;
        public string Layer = "Default", GroupId = "";
        // v2.17.0 Marking/Roadside Pro: separate editable layers.
        // null = legacy simple Mark* settings (old .bdmap identical).
        public List<MarkingEntry> Markings;
        public List<RoadsideEntry> Roadside;
        // v2.17.0 Road Type & Lane Type Pro: classification is
        // separate from geometry; Lanes null = legacy lane settings.
        public string RoadClass = "";
        public string LaneConfig = "";
        public bool Divided;
        public float MedianWidth;
        public bool MedianBarrier;
        public List<LaneDef> Lanes;
        public float ShoulderLeft = -1f, ShoulderRight = -1f; // -1 = ShoulderWidth
        public float CurbWidth, DrainageWidth, CyclePathWidth, BusBayWidth;
        public float[] NodeWidthScales; // variable width along spline
        // v2.17.0 Road Pro tools (defaults = old .bdmap unchanged)
        public float WornAmount = 0.25f, Wetness = 0f;
        public float EmbankmentHeight = 0f, CutSlope = 1.5f, FillSlope = 2f;
        public float TaperStart = 1f, TaperEnd = 1f; // transient junction taper
    }

    public class PatchData
    {
        public string Name = "Patch_01";
        public Vector3 Center;
        public float SizeX = 40f, SizeZ = 30f, RotationY = 0f;
        public float[] Heights = new float[9]; // 3x3 control grid
        public string MaterialName = "Grass";
        public string CustomTexture = "", TintHex = "";
        public float TexScale = 1f;
        public float VegetationDensity = 40f;
        public int Tessellation = 20;
        public float NoisePower = 0f;
        // v2.17.0 pro: hierarchy flags (persisted in DTO)
        public bool Hidden, Locked;
        public string Layer = "Default", GroupId = "";
    }

    public class PrefabData
    {
        public string Name = "Prefab_01";
        public string Type = "Cross"; // Cross / T / Y / Roundabout
        public Vector3 Center;
        public float RotationY = 0f, ArmLength = 22f, RoadWidth = 7f;
        public bool Semaphores = false;
        public float[] NodeTerrainSize = { 10f, 10f, 10f, 10f };
        public string NodeTerrainMaterial = "Grass";
        public string Surface = "Asphalt";
        public string CustomTexture = "", TintHex = "";
        public float TexScale = 1f;
        public bool IntersectionMarkings = true; // auto zebra/stop/arrow
        // v2.17.0 pro: hierarchy flags (persisted in DTO)
        public bool Hidden, Locked;
        public string Layer = "Default", GroupId = "";
    }

    Camera3D _camera;
    float _camYaw = -0.7f, _camPitch = -0.55f, _camDist = 60f;
    Vector3 _camTarget = Vector3.Zero;

    Node3D _objectsRoot, _roadsRoot, _patchesRoot, _prefabsRoot;
    MeshInstance3D _selectionBox;
    MeshInstance3D _hoverMarker;
    Label3D _hoverLabel;
    readonly List<(MeshInstance3D Mi, RoadData Road, int Idx)>
        _nodeMarkers = new();
    MeshInstance3D _gridNode;
    public const float PointPickPx = 44f;   // screen-space point pick radius
    public const float ObjectPickPx = 64f;  // placed model/sign/trigger/water
    float ScreenDist(Vector3 world, Vector2 mouse) =>
        _camera.IsPositionBehind(world) ? 1e9f
            : _camera.UnprojectPosition(world).DistanceTo(mouse);
    StaticBody3D _selected;
    RoadData _currentRoad;          // road being drawn / edited
    int _dragNodeIndex = -1;
    readonly List<RoadData> _roads = new();
    readonly List<PatchData> _patches = new();
    PatchData _currentPatch;
    readonly List<PrefabData> _prefabs = new();
    PrefabData _currentPrefab;
    bool _dragPrefab;
    int _dragPatchPoint = -1;
    bool _dragPatchCenter;
    float _dragPatchStartHeight;
    Vector2 _dragPatchStartMouse;

    string _tool = "Move";
    string _itemType = "Select";
    float _gridSnap = 1f, _rotationSnap = 15f;

    bool _dragging, _orbiting, _panning;
    int _lastHoverTick;
    Vector2 _dragStartMouse;
    Transform3D _dragStartTransform;
    float _dragPlaneY;

    readonly List<string> _undo = new(), _redo = new();

    Label _status, _propsName, _roadInfo, _coordsLabel;
    readonly SpinBox[] _spinPos = new SpinBox[3], _spinRot = new SpinBox[3], _spinScale = new SpinBox[3];
    bool _updatingProps;
    FileDialog _saveDialog, _loadDialog;
    OptionButton _presetOpt;

    public override void _Ready()
    {
        LoadSettings();
        InitSessionGuard(); // crash detection (session.lock + crash.log)
        BuildWorld();
        BuildDemoObjects();
        BuildDemoRoad();
        BuildDemoPatch();
        BuildDemoPrefab();
        BuildUi();
        InitGizmo();
        InitAssets();
        foreach (var arg in OS.GetCmdlineUserArgs())
            if (arg == "--self-test") CallDeferred(nameof(RunSelfTest));
            else if (arg == "--show-gizmo")
            {
                var demoPlaced = _placedAssets.FirstOrDefault();
                if (demoPlaced != null)
                {
                    _selectedAsset = demoPlaced;
                    AttachGizmo(() => demoPlaced.Pos,
                        p => { demoPlaced.Pos = p; demoPlaced.Node.Position = p; },
                        demoPlaced.DefName);
                }
            }
            else if (arg == "--show-assets")
            {
                _browserPanel.Visible = true;
                if (_assetList.ItemCount > 0)
                {
                    _assetList.Select(0);
                    SelectBrowserAsset(0);
                    var def = SelectedDef();
                    if (def != null && def.Points.Count < 4)
                    {
                        def.Points.Add(new ConnectionPoint { Name = "Entry2", Kind = "entry", Pos = new Vector3(def.BoundsMin.X, 0, 0) });
                        def.Points.Add(new ConnectionPoint { Name = "Exit2", Kind = "exit", Pos = new Vector3(def.BoundsMin.X + def.BoundsSize.X, 0, 0) });
                        SyncFromPoints(def);
                    }
                    RefreshConfigure();
                }
            }
            else if (arg == "--show-mcp-console")
                CallDeferred(nameof(ShowMcpConsoleDemo));
            else if (arg.StartsWith("--view="))
                CallDeferred(nameof(SetViewMode), arg["--view=".Length..], false);
            else if (arg == "--show-terrain")
                CallDeferred(nameof(ShowTerrainDemo));
            else if (arg == "--show-asset-manager")
                CallDeferred(nameof(ShowAssetManagerDemo));
            else if (arg == "--show-about")
                CallDeferred(nameof(ShowAbout));
            else if (arg == "--show-file-menu")
                CallDeferred(nameof(ShowFileMenuDemo));
            else if (arg == "--show-update-dialog")
                CallDeferred(nameof(ShowUpdateDialogDemo));
            else if (arg == "--check-update-live")
            {
                _updateLiveCheck = true;
                CallDeferred(nameof(CheckForUpdates), true);
            }
            else if (arg == "--show-validator")
                CallDeferred(nameof(ShowValidatorDemo));
            else if (arg == "--show-tutorial")
                CallDeferred(nameof(ShowTutorial));
            else if (arg == "--show-mcp-security")
                CallDeferred(nameof(ShowMcpConsoleDemo));
            else if (arg == "--show-roadpro")
                CallDeferred(nameof(ShowRoadProDemo));
            else if (arg == "--show-road-pro-tools")
                CallDeferred(nameof(ShowRoadProToolsDemo));
            else if (arg == "--show-hierarchy")
                CallDeferred(nameof(ShowHierarchyDemo));
            else if (arg == "--demo-move")
                CallDeferred(nameof(DemoMoveSelect));
            else if (arg == "--demo-texture")
                CallDeferred(nameof(ApplyDemoTexture));
            else if (arg.StartsWith("--weather="))
                CallDeferred(nameof(ApplyWeatherPreset),
                    arg["--weather=".Length..], false);
            else if (arg == "--show-markings")
                CallDeferred(nameof(ShowMarkingsDemo));
            else if (arg == "--show-roadside")
                CallDeferred(nameof(ShowRoadsideDemo));
            else if (arg == "--show-national")
                CallDeferred(nameof(ShowNationalDemo));
            else if (arg == "--show-points")
                CallDeferred(nameof(ShowPointsDemo));
            else if (arg == "--show-junction")
                CallDeferred(nameof(ShowJunctionDemo));
            else if (arg == "--show-endpoint-t")
                CallDeferred(nameof(ShowEndpointTJunctionDemo), false);
            else if (arg == "--show-endpoint-t-angled")
                CallDeferred(nameof(ShowEndpointTJunctionDemo), true);
            else if (arg == "--show-bridge-customize")
                CallDeferred(nameof(ShowBridgeCustomizeDemo));
            else if (arg == "--show-endpoint-bridge")
                CallDeferred(nameof(ShowEndpointBridgeDemo));
            else if (arg.StartsWith("--show-multi-connect="))
                CallDeferred(nameof(ShowMultiConnectDemo),
                    int.TryParse(arg["--show-multi-connect=".Length..],
                        out int mcN) ? mcN : 3);
            else if (arg == "--show-multi-customize")
                CallDeferred(nameof(ShowMultiCustomizeDemo));
            else if (arg == "--show-railing")
                CallDeferred(nameof(ShowRailingDemo), false);
            else if (arg == "--show-railing-bridge")
                CallDeferred(nameof(ShowRailingDemo), true);
            else if (arg == "--show-bridge-detail")
                CallDeferred(nameof(ShowBridgeDetail));
            else if (arg == "--show-sign-templates")
                CallDeferred(nameof(ShowSignTemplatesDemo));
            else if (arg == "--show-paint-scatter")
                CallDeferred(nameof(ShowPaintScatterDemo));
            else if (arg == "--show-road-config")
                CallDeferred(nameof(ShowRoadConfigDemo));
            else if (arg == "--show-cross-section")
                CallDeferred(nameof(ShowCrossSectionDemo));
            else if (arg == "--show-building-row")
                CallDeferred(nameof(ShowBuildingRowDemo));
            else if (arg == "--show-accel-merge")
                CallDeferred(nameof(ShowAccelMergeDemo));
            else if (arg == "--show-interchange")
                CallDeferred(nameof(ShowInterchangeDemo));
            else if (arg == "--show-cloverleaf-fixed")
                CallDeferred(nameof(ShowCloverleafFixedDemo));
            else if (arg == "--show-cloverleaf-bridge")
                CallDeferred(nameof(ShowCloverleafBridgeDemo));
            else if (arg == "--show-accel-fixed")
                CallDeferred(nameof(ShowAccelFixedDemo));
            else if (arg == "--show-connections-panel")
                CallDeferred(nameof(ShowConnectionsPanelDemo));
            else if (arg == "--show-ramp-continuous")
                CallDeferred(nameof(ShowRampContinuousDemo));
            else if (arg == "--show-ramp-connect")
                CallDeferred(nameof(ShowRampConnectDemo));
            else if (arg == "--show-gore-chevron")
                CallDeferred(nameof(ShowGoreChevronDemo));
            else if (arg == "--show-marking-tabs")
                CallDeferred(nameof(ShowMarkingTabsDemo));
            else if (arg.StartsWith("--show-merge-stage="))
                CallDeferred(nameof(ShowMergeStage),
                    arg["--show-merge-stage=".Length..]);
            else if (arg.StartsWith("--import-test="))
                CallDeferred(nameof(RunImportTest),
                    arg["--import-test=".Length..]);
            else if (arg.StartsWith("--load-map="))
            {
                string mapPath = arg["--load-map=".Length..];
                if (System.IO.File.Exists(mapPath)) LoadMap(mapPath);
                else GD.Print("LOAD-MAP not found: " + mapPath);
            }
            else if (arg.StartsWith("--cam="))
            {
                // --cam=x,y,z,dist[,yawDeg,pitchDeg] screenshot framing
                var parts = arg["--cam=".Length..].Split(',');
                var v = new float[6];
                for (int i = 0; i < parts.Length && i < 6; i++)
                    float.TryParse(parts[i], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out v[i]);
                _camTarget = new Vector3(v[0], v[1], v[2]);
                if (v[3] > 0) _camDist = v[3];
                if (parts.Length > 4) _camYaw = Mathf.DegToRad(v[4]);
                if (parts.Length > 5) _camPitch = Mathf.DegToRad(v[5]);
                UpdateCamera();
            }
            else if (arg == "--streaming-off")
                CallDeferred(nameof(SetStreamingMode), "Off");
            else if (arg.StartsWith("--screenshot-after="))
            {
                string shotPath = arg["--screenshot-after=".Length..];
                GetTree().CreateTimer(2.5).Timeout += () =>
                {
                    var img = GetViewport().GetTexture()?.GetImage();
                    if (img != null) img.SavePng(shotPath);
                    GD.Print("SCREENSHOT " + shotPath);
                    GetTree().Quit(0);
                };
            }
            else if (arg == "--check-interchange-endpoints")
                CallDeferred(nameof(CheckInterchangeEndpoints));
            else if (arg.StartsWith("--show-testscene="))
                CallDeferred(nameof(ShowTestScene),
                    arg["--show-testscene=".Length..]);
            else if (arg.StartsWith("--export-test="))
                CallDeferred(nameof(ExportGlb), arg["--export-test=".Length..]);
        UpdateCamera();
        ApplyQuality(_quality, false);
        InitMcpBridge();
        UpdateStreaming(true);
        UpdatePerfHud(true);
        SetStatus($"BD Map Editor v{AppVersion} ready. Q:{_quality}, stream:{_streamingMode}" +
                  (_mcpListening ? ", MCP on." : "."));
        if (!OS.GetCmdlineUserArgs().Contains("--self-test") &&
            !OS.GetCmdlineUserArgs().Contains("--show-update-dialog") &&
            !OS.GetCmdlineUserArgs().Contains("--check-update-live") &&
            !OS.GetCmdlineUserArgs().Any(a =>
                a.StartsWith("--import-test=")))
            GetTree().CreateTimer(3.0).Timeout += () => CheckForUpdates(false);
        CallDeferred(nameof(MaybeShowFirstLaunchTutorial));
    }

    // Screenshot/demo: select a road node with Move tool so the RGB
    // gizmo + contextual panels are visible.
    void DemoMoveSelect()
    {
        var road = _roads.FirstOrDefault(r => r.Bridge) ?? _roads.FirstOrDefault();
        if (road == null || road.Nodes.Count == 0) return;
        _currentRoad = road;
        int idx = System.Math.Min(1, road.Nodes.Count - 1);
        SetItemType("Road");
        SetTool("Move");
        AttachGizmo(() => road.Nodes[idx],
            p => { road.Nodes[idx] = p; RebuildRoads(); },
            $"{road.Name} node {idx}");
        _camTarget = road.Nodes[idx];
        _camDist = 55f;
        UpdateCamera();
        SetStatus($"{road.Name} node {idx} selected - drag move, RGB arrow axis move, Esc cancel.");
    }

    // ------------------------------------------------------------ world
    void BuildWorld()
    {
        var env = new WorldEnvironment();
        var e = new Environment();
        SetupRealisticEnvironment(e); // natural sky/sun/ACES/haze (Realistic.cs)
        env.Environment = e;
        _env = e;
        AddChild(env);

        var sun = new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-48, -38, 0),
            ShadowEnabled = true,
            LightEnergy = 1.18f,
            LightColor = new Color(1f, 0.96f, 0.88f),
            DirectionalShadowMaxDistance = 400f,
            ShadowBlur = 1.4f
        };
        _sun = sun;
        AddChild(sun);

        _camera = new Camera3D { Far = 3000f };
        AddChild(_camera);

        _objectsRoot = new Node3D { Name = "MapObjects" };
        AddChild(_objectsRoot);
        _roadsRoot = new Node3D { Name = "Roads" };
        AddChild(_roadsRoot);
        _patchesRoot = new Node3D { Name = "BezierPatches" };
        AddChild(_patchesRoot);
        _prefabsRoot = new Node3D { Name = "Prefabs" };
        AddChild(_prefabsRoot);

        BuildGrid();
        var ground = new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(2400, 2400), SubdivideWidth = 48, SubdivideDepth = 48 },
            MaterialOverride = TerrainMat("Grass", ""),
            Position = new Vector3(0, -0.01f, 0)
        };
        _groundNode = ground;
        AddChild(ground);

        _selectionBox = new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = Vector3.One },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                AlbedoColor = new Color(1, 0.85f, 0.1f, 0.18f),
                NoDepthTest = true
            },
            Visible = false
        };
        AddChild(_selectionBox);
        _hoverMarker = new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.85f, Height = 1.7f, RadialSegments = 24, Rings = 12 },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                AlbedoColor = new Color(1, 1, 1, 0.45f),
                NoDepthTest = true
            },
            Visible = false
        };
        AddChild(_hoverMarker);
        _hoverLabel = new Label3D
        {
            Text = "", Visible = false, Billboard =
                BaseMaterial3D.BillboardModeEnum.Enabled,
            NoDepthTest = true, FontSize = 64, PixelSize = 0.025f,
            Modulate = new Color(1f, 0.9f, 0.25f),
            OutlineSize = 12,
            OutlineModulate = new Color(0, 0, 0, 0.85f),
        };
        AddChild(_hoverLabel);
    }

    // Nearest editable point within PointPickPx of the cursor (any zoom).
    bool TryHoverPoint(Vector2 mouse, out Vector3 best) =>
        TryHoverPoint(mouse, out best, out _);

    bool TryHoverPoint(Vector2 mouse, out Vector3 best, out string info)
    {
        var found = Vector3.Zero;
        string foundInfo = "";
        float bestD = PointPickPx;
        void Consider(Vector3 p, string label = "")
        {
            float d = ScreenDist(p, mouse);
            if (d < bestD) { bestD = d; found = p; foundInfo = label; }
        }
        foreach (var r in _roads)
        {
            if (r.Hidden || r.Locked) continue;
            float along = 0;
            for (int i = 0; i < r.Nodes.Count; i++)
            {
                if (i > 0) along += r.Nodes[i].DistanceTo(r.Nodes[i - 1]);
                Consider(r.Nodes[i] + Vector3.Up * 0.4f,
                    $"{r.Name} node {i} ({along:0}m)");
            }
        }
        foreach (var pf in _prefabs)
        {
            if (pf.Hidden || pf.Locked) continue;
            Consider(pf.Center + Vector3.Up * 0.8f);
            foreach (var e in PrefabArmEnds(pf)) Consider(e + Vector3.Up * 0.4f);
        }
        foreach (var pa in _patches) { if (pa.Hidden || pa.Locked) continue; for (int i = 0; i < 9; i++) Consider(PatchPointWorld(pa, i) + Vector3.Up * 0.3f); }
        foreach (var a in _placedAssets) if (!a.Hidden && !a.Locked) Consider(a.Pos + Vector3.Up * 2f);
        foreach (var s in _signs) if (!s.Hidden && !s.Locked) Consider(s.Pos + Vector3.Up * 3f);
        foreach (var t in _triggers) if (!t.Hidden && !t.Locked) Consider(t.Pos + Vector3.Up * 4f);
        foreach (var w in _waters) if (!w.Hidden && !w.Locked) Consider(w.Pos + Vector3.Up * 1f);
        foreach (var t in _terrains) if (!t.Hidden && !t.Locked) Consider(t.Center + Vector3.Up * 1f);
        best = found;
        info = foundInfo;
        return bestD < PointPickPx;
    }

    void UpdateHover(Vector2 mouse)
    {
        if (_hoverMarker == null) return;
        bool hit = TryHoverPoint(mouse, out var p, out var info);
        _hoverMarker.Visible = hit && _viewMode != "Realistic";
        if (_hoverLabel != null)
            _hoverLabel.Visible = _hoverMarker.Visible && info.Length > 0;
        if (hit)
        {
            _hoverMarker.GlobalPosition = p;
            float s = NodeMarkerScale() * 1.35f;
            _hoverMarker.Scale = Vector3.One * s;
            if (_hoverLabel != null)
            {
                _hoverLabel.Text = info;
                _hoverLabel.GlobalPosition = p + Vector3.Up *
                    (1.1f * NodeMarkerScale());
                _hoverLabel.Scale = Vector3.One *
                    Mathf.Clamp(_camDist / 60f, 0.7f, 2.4f);
            }
        }
        Input.SetDefaultCursorShape(hit
            ? Input.CursorShape.PointingHand : Input.CursorShape.Arrow);
    }

    void BuildGrid()
    {
        var im = new ImmediateMesh();
        var mi = new MeshInstance3D
        {
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                VertexColorUseAsAlbedo = true
            }
        };
        im.SurfaceBegin(Mesh.PrimitiveType.Lines);
        const int half = 150;
        int step = Math.Max(1, (int)Math.Round(_gridStep));
        for (int i = -half; i <= half; i += step)
        {
            var c = i % 25 == 0 ? new Color(0.35f, 0.4f, 0.48f) : new Color(0.2f, 0.23f, 0.28f);
            Line(im, c, new Vector3(i, 0.02f, -half), new Vector3(i, 0.02f, half));
            Line(im, c, new Vector3(-half, 0.02f, i), new Vector3(half, 0.02f, i));
        }
        Line(im, new Color(0.9f, 0.25f, 0.25f), new Vector3(-half, 0.03f, 0), new Vector3(half, 0.03f, 0));
        Line(im, new Color(0.3f, 0.5f, 1f), new Vector3(0, 0.03f, -half), new Vector3(0, 0.03f, half));
        im.SurfaceEnd();
        mi.Mesh = im;
        _gridNode = mi;
        AddChild(mi);
    }

    static void Line(ImmediateMesh im, Color c, Vector3 a, Vector3 b)
    {
        im.SurfaceSetColor(c); im.SurfaceAddVertex(a);
        im.SurfaceSetColor(c); im.SurfaceAddVertex(b);
    }

    StaticBody3D MakeBox(string name, Vector3 size, Vector3 pos, Color color, string itemType = "Model")
    {
        var body = new StaticBody3D { Name = name, Position = pos };
        body.SetMeta("item_type", itemType);
        body.SetMeta("box_size", size);
        body.SetMeta("color", color);
        body.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = size },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = color }
        });
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
        _objectsRoot.AddChild(body);
        return body;
    }

    void BuildDemoObjects()
    {
        // Detailed starter models (made with Sculta) are placed in
        // InitAssets from the asset library instead of plain boxes.
    }

    void BuildDemoRoad()
    {
        var road = new RoadData { Name = "Road_01", Width = 7f, SideObjectName = "bd_lamp", SideSpacing = 24f, SideOffset = 1.2f, SideScale = 1f, SideMode = "Both" };
        road.Nodes.AddRange(new[]
        {
            new Vector3(-45, 0, 18), new Vector3(-18, 0, 4),
            new Vector3(8, 0, -2), new Vector3(34, 0, 10), new Vector3(55, 0, 26)
        });
        _roads.Add(road);
        var bridge = new RoadData { Name = "Bridge_01", Width = 7f, Bridge = true, BridgeHeight = 6f, BridgeType = "Arch", RailingType = "Steel Tube", TerrainSize = 0, VegetationDensity = 0, Surface = "Concrete" };
        bridge.Nodes.AddRange(new[]
        {
            new Vector3(-24, 0, -52), new Vector3(-18, 3.5f, -28),
            new Vector3(-12, 6f, -2), new Vector3(-6, 3.5f, 24), new Vector3(0, 0, 48)
        });
        _roads.Add(bridge);
        _currentRoad = road;
        RebuildRoads();
    }

    // ------------------------------------------------------------ roads (Part 2)
    static List<Vector3> SampleSpline(List<Vector3> nodes, int perSegment = 16)
    {
        var pts = new List<Vector3>();
        if (nodes.Count < 2) return new List<Vector3>(nodes);
        Vector3 P(int i) => nodes[Math.Clamp(i, 0, nodes.Count - 1)];
        for (int i = 0; i < nodes.Count - 1; i++)
        {
            for (int j = 0; j < perSegment; j++)
            {
                float t = j / (float)perSegment, t2 = t * t, t3 = t2 * t;
                pts.Add(0.5f * ((2f * P(i)) + (-P(i - 1) + P(i + 1)) * t
                    + (2f * P(i - 1) - 5f * P(i) + 4f * P(i + 1) - P(i + 2)) * t2
                    + (-P(i - 1) + 3f * P(i) - 3f * P(i + 1) + P(i + 2)) * t3));
            }
        }
        pts.Add(nodes[^1]);
        return pts;
    }

    // UV contract (Phase 3 verified): u 0..1 across carriageway,
    // v = travelled distance / 10 m along spline. SurfaceMat repeats u
    // by width/8 * TexScale and v by TexScale, so texture density stays
    // roughly constant on wide/long roads. Markings use the same v.
    ArrayMesh RibbonMesh(List<Vector3> pts, float width, float y,
        float centerOffset = 0f, RoadData road = null)
    {
        var verts = new List<Vector3>(); var normals = new List<Vector3>();
        var uvs = new List<Vector2>(); var idx = new List<int>();
        var banks = road != null ? RoadBankAngles(road, pts) : null;
        float dist = 0f;
        for (int i = 0; i < pts.Count; i++)
        {
            if (i > 0) dist += pts[i].DistanceTo(pts[i - 1]);
            float bank = banks != null && i < banks.Count ? banks[i] : 0f;
            float wScale = RoadWidthScaleAt(road, i, pts.Count);
            float hw = width * wScale / 2f;
            verts.Add(RoadPointAt(pts, i, centerOffset * wScale - hw, y, bank));
            verts.Add(RoadPointAt(pts, i, centerOffset * wScale + hw, y, bank));
            var n = RoadNormalAt(pts, i, bank);
            normals.Add(n); normals.Add(n);
            uvs.Add(new Vector2(0, dist / 10f)); uvs.Add(new Vector2(1, dist / 10f));
            if (i > 0)
            {
                int a = (i - 1) * 2;
                idx.AddRange(new[] { a, a + 2, a + 1, a + 1, a + 2, a + 3 });
            }
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = idx.ToArray();
        var mesh = new ArrayMesh();
        if (verts.Count >= 4) mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    void RebuildRoads()
    {
        foreach (var c in _roadsRoot.GetChildren()) { _roadsRoot.RemoveChild(c); c.Free(); }
        foreach (var road in _roads) { var h = BuildRoadHolder(road); h.Visible = ItemEditorVisible(SelRoad(road)); _roadsRoot.AddChild(h); }
        RebuildConnections(); // connection geometry follows road edits
        UpdateRoadInfo();
        UpdateStreaming(true);
    }

    // One road's scene holder (shared by full rebuild + single-road drag
    // rebuild, v2.16 low-end: dragging a node on a country map rebuilds
    // only this road, not every road in the map).
    Node3D BuildRoadHolder(RoadData road)
    {
        var marking = new StandardMaterial3D { AlbedoColor = new Color(0.95f, 0.95f, 0.9f), Roughness = 0.8f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        var centerLine = new StandardMaterial3D { AlbedoColor = new Color(0.98f, 0.8f, 0.15f), Roughness = 0.8f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        var holder = new Node3D { Name = road.Name };
        var pts = SampleSpline(road.Nodes);
        if (pts.Count >= 2)
        {
            NormalizeRoadWidth(road);
            ComputeJunctionTaper(road);
            holder.AddChild(new MeshInstance3D { Mesh = RibbonMesh(pts, road.Width, 0.05f, 0f, road), MaterialOverride = RoadSurfaceMat(road) });
            BuildCrossSectionExtras(holder, road, pts);
            BuildJunctionPatches(holder, road, pts);
            BuildRoadMarkings(holder, road, pts);
            BuildRoadsideInfra(holder, road, pts);
            BuildRoadSides(holder, road, pts);
            BuildRoadEdgeDirt(holder, road, pts);
            BuildDrainage(holder, road, pts);
            BuildElectricPoles(holder, road, pts);
        }
        // EVERY road node point, all roads, screen-space size,
        // index label — easy to see + select (Md request).
        for (int i = 0; i < road.Nodes.Count; i++)
        {
            var node = new MeshInstance3D
            {
                Name = "EditorMarker",
                Visible = _viewMode != "Realistic",
                Mesh = new SphereMesh { Radius = 0.55f, Height = 1.1f,
                    RadialSegments = 20, Rings = 10 },
                MaterialOverride = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    AlbedoColor = new Color(0.25f, 0.85f, 1f),
                    NoDepthTest = true
                },
                Position = road.Nodes[i] + Vector3.Up * 0.4f,
                Scale = Vector3.One * NodeMarkerScale(),
            };
            holder.AddChild(node);
            _nodeMarkers.Add((node, road, i));
            holder.AddChild(new Label3D
            {
                Name = "EditorMarker",
                Text = i.ToString(),
                Visible = _viewMode != "Realistic",
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                NoDepthTest = true, FontSize = 56, PixelSize = 0.02f,
                Modulate = Colors.White,
                OutlineSize = 10,
                OutlineModulate = new Color(0, 0, 0, 0.85f),
                Position = road.Nodes[i] + Vector3.Up * 1.5f,
            });
        }
        UpdateNodeMarkers();
        return holder;
    }

    float RoadLength(RoadData r)
    {
        var pts = SampleSpline(r.Nodes);
        float len = 0;
        for (int i = 1; i < pts.Count; i++) len += pts[i].DistanceTo(pts[i - 1]);
        return len;
    }

    static Aabb RoadAabb(List<Vector3> pts, float pad)
    {
        if (pts.Count == 0) return new Aabb(Vector3.Zero, Vector3.One * 10);
        var min = pts[0]; var max = pts[0];
        foreach (var p in pts) { min = min.Min(p); max = max.Max(p); }
        var padV = new Vector3(pad, 30f, pad);
        return new Aabb(min - padV, (max - min) + padV * 2f);
    }

    void UpdateRoadInfo()
    {
        if (_roadInfo == null) return;
        _roadInfo.Text = _currentRoad == null
            ? "No road selected"
            : $"{_currentRoad.Name}\nWidth: {_currentRoad.Width:0.0} m\nNodes: {_currentRoad.Nodes.Count}\nLength: {RoadLength(_currentRoad):0} m\n{RoadGradeText(_currentRoad)}";
    }

    void NewRoad()
    {
        PushUndo();
        _currentRoad = new RoadData
        {
            Name = $"Road_{_roads.Count + 1:00}",
            Width = RoadPresets[Math.Max(0, _presetOpt.Selected)].Width
        };
        if (_roadDefault != null) CopyRoadSettings(_roadDefault, _currentRoad);
        _roads.Add(_currentRoad);
        _itemType = "Road";
        RebuildRoads();
        SetStatus($"New {_currentRoad.Name}: click ground to add nodes, Enter = finish.");
    }

    void FinishRoad()
    {
        if (_currentRoad != null && _currentRoad.Nodes.Count < 2)
        {
            _roads.Remove(_currentRoad);
            _currentRoad = _roads.LastOrDefault();
        }
        RebuildRoads();
        SetStatus("Road finished. New Road button for another, or drag red nodes to edit curve.");
    }


    // ------------------------------------------------------------ Part 3: road sides
    ArrayMesh SideRibbon(List<Vector3> pts, float innerOff, float outerOff,
        float innerY, float outerY, RoadData road = null)
    {
        var verts = new List<Vector3>(); var normals = new List<Vector3>();
        var uvs = new List<Vector2>(); var idx = new List<int>();
        var banks = road != null ? RoadBankAngles(road, pts) : null;
        float dist = 0f;
        for (int i = 0; i < pts.Count; i++)
        {
            if (i > 0) dist += pts[i].DistanceTo(pts[i - 1]);
            float bank = banks != null && i < banks.Count ? banks[i] : 0f;
            verts.Add(RoadPointAt(pts, i, innerOff, innerY, bank));
            verts.Add(RoadPointAt(pts, i, outerOff, outerY, bank));
            var n = RoadNormalAt(pts, i, bank);
            normals.Add(n); normals.Add(n);
            uvs.Add(new Vector2(0, dist / 10f)); uvs.Add(new Vector2(1, dist / 10f));
            if (i > 0) { int a = (i - 1) * 2; idx.AddRange(new[] { a, a + 1, a + 2, a + 1, a + 3, a + 2 }); }
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = idx.ToArray();
        var mesh = new ArrayMesh();
        if (verts.Count >= 4) mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    void BuildRoadSides(Node3D holder, RoadData road, List<Vector3> pts)
    {
        BuildSideObjects(holder, road, pts);
        if (road.Bridge) { BuildBridgeStructure(holder, road, pts); BuildBridgeStructuralDetail(holder, road, pts); BuildBridgeTypeExtras(holder, road, pts); BuildDivider(holder, road, pts); if (road.Railing) BuildRailing(holder, road, pts); return; }
        float half = road.Width / 2f;
        float outerY = road.TerrainProfile switch { "Hill" => 3.5f, "Down" => -2.5f, "Embankment" => -1.8f, _ => 0f };
        var tcol = road.TerrainMaterial switch
        {
            "Soil" => new Color(0.45f, 0.32f, 0.2f),
            "Concrete" => new Color(0.55f, 0.55f, 0.58f),
            "Sand" => new Color(0.85f, 0.75f, 0.5f),
            _ => new Color(0.25f, 0.48f, 0.2f)
        };
        Material grass;
        var terrainTex = LoadUserTexture(road.TerrainTexture);
        if (terrainTex != null)
        {
            float ts = road.TerrainTexScale > 0 ? road.TerrainTexScale : 1f;
            grass = PbrMat(MaterialLibrary["Grass"], road.TerrainTexture,
                ParseTint(road.TerrainTintHex, Colors.White),
                ts, Mathf.Max(2f, road.TerrainSize));
        }
        else
            grass = TerrainMat(road.TerrainMaterial, road.TerrainTintHex);
        var concrete = ConcreteMat(Colors.White);
        foreach (int sign in new[] { -1, 1 })
        {
            float inner = sign * (half + road.SidewalkWidth);
            float outer = sign * (half + road.SidewalkWidth + road.TerrainSize);
            holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, inner, outer, 0.02f, outerY, road), MaterialOverride = grass });
            if (road.SidewalkWidth > 0.05f)
                holder.AddChild(new MeshInstance3D
                {
                    Mesh = SideRibbon(pts, sign * half, sign * (half + road.SidewalkWidth), 0.12f, 0.12f, road),
                    MaterialOverride = concrete
                });
        }
        ScatterVegetation(holder, road, pts);
        BuildDivider(holder, road, pts);
        if (road.Railing) BuildRailing(holder, road, pts);
    }

    void ScatterVegetation(Node3D holder, RoadData road, List<Vector3> pts)
    {
        int count = (int)Mathf.Clamp(RoadLength(road) / 10f
            * road.VegetationDensity / 50f * _vegDensityFactor, 0, VegCapRoad);
        var rng = new Random(1234 + road.Name.GetHashCode());
        float outerY = road.TerrainProfile switch
            { "Hill" => 3.5f, "Down" => -2.5f, "Embankment" => -1.8f, _ => 0f };
        Vector3 SidePos(int idx, int sign, float off)
        {
            var dir = pts[Math.Min(idx + 1, pts.Count - 1)] - pts[Math.Max(idx - 1, 0)];
            dir.Y = 0;
            dir = dir.Length() > 0.001f ? dir.Normalized() : Vector3.Forward;
            var side = new Vector3(-dir.Z, 0, dir.X);
            float y = outerY * Mathf.Clamp(
                (off - road.Width / 2f) / Mathf.Max(1f, road.TerrainSize), 0f, 1f);
            var pos = pts[idx] + side * sign * off + Vector3.Up * y;
            pos.Y += Mathf.Sin(Mathf.DegToRad(RoadBankAt(road, pts, idx))) * sign * off;
            return pos;
        }
        var aabb = RoadAabb(pts, road.TerrainSize + road.Width);
        if (count > 0)
        {
            var trees = new List<(Vector3, float)>();
            // Clustered groves with gaps (rejection by noise field),
            // not uniform random - anti-cartoon distribution.
            for (int i = 0, guard = 0; i < count && guard < count * 6; guard++)
            {
                int idx = rng.Next(pts.Count);
                int sign = rng.Next(2) == 0 ? -1 : 1;
                float off = road.Width / 2f + road.SidewalkWidth + 2.5f
                    + (float)rng.NextDouble() * Mathf.Max(1f, road.TerrainSize - 3f);
                var pos = SidePos(idx, sign, off);
                if (ClusterNoise(pos.X, pos.Z) < 0.38f
                    && rng.NextDouble() > 0.12) continue; // natural gap
                trees.Add((pos, 0.65f + (float)rng.NextDouble() * 0.7f));
                i++;
            }
            BuildTreeScatter(holder, trees, rng, aabb);
            // Shrubs + rocks ground cover along edges.
            int coverCount = (int)Mathf.Clamp(RoadLength(road) * 0.55f
                * _vegDensityFactor, 0,
                _quality == "Low" ? 90 : _quality == "High" ? 520 : 260);
            var cover = new List<Vector3>();
            for (int i = 0, guard = 0; i < coverCount && guard < coverCount * 5; guard++)
            {
                int idx = rng.Next(pts.Count);
                int sign = rng.Next(2) == 0 ? -1 : 1;
                float off = road.Width / 2f + road.SidewalkWidth + 1.2f
                    + (float)rng.NextDouble() * 7f;
                var pos = SidePos(idx, sign, off);
                if (ClusterNoise(pos.X + 500f, pos.Z) < 0.34f) continue;
                cover.Add(pos); i++;
            }
            BuildGroundCover(holder, cover, rng, aabb);
        }
        // Grass / weed tufts hugging both road edges.
        int grassCount = (int)Mathf.Clamp(RoadLength(road) * 1.6f
            * _vegDensityFactor, 0, GrassCapRoad);
        if (grassCount > 0)
        {
            var tufts = new List<Vector3>();
            for (int i = 0; i < grassCount; i++)
            {
                int idx = rng.Next(pts.Count);
                int sign = rng.Next(2) == 0 ? -1 : 1;
                float off = road.Width / 2f + road.SidewalkWidth + 0.4f
                    + (float)rng.NextDouble() * 4.5f;
                tufts.Add(SidePos(idx, sign, off));
            }
            BuildGrassScatter(holder, tufts, rng, aabb);
        }
    }

    void BuildRailing(Node3D holder, RoadData road, List<Vector3> pts)
    {
        BuildRailingVariant(holder, road, pts);
        return;
        var steel = new StandardMaterial3D { AlbedoColor = new Color(0.75f, 0.78f, 0.82f), Metallic = 0.6f, Roughness = 0.4f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        foreach (int sign in new[] { -1, 1 })
        {
            float off = sign * (road.Width / 2f + 0.6f);
            holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, off, off + sign * 0.08f, 0.75f, 0.75f), MaterialOverride = steel });
            int posts = (int)Mathf.Clamp(RoadLength(road) / 4f, 0, 400);
            if (posts <= 0) continue;
            var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = new BoxMesh { Size = new Vector3(0.14f, 0.75f, 0.14f) } };
            mm.InstanceCount = posts;
            for (int i = 0; i < posts; i++)
            {
                int idx = (int)((i + 0.5f) / posts * (pts.Count - 1));
                var dir = pts[Math.Min(idx + 1, pts.Count - 1)] - pts[Math.Max(idx - 1, 0)];
                dir.Y = 0; dir = dir.Length() > 0.001f ? dir.Normalized() : Vector3.Forward;
                var side = new Vector3(-dir.Z, 0, dir.X);
                mm.SetInstanceTransform(i, new Transform3D(Basis.Identity, pts[idx] + side * off + Vector3.Up * 0.38f));
            }
            holder.AddChild(new MultiMeshInstance3D { Multimesh = mm, MaterialOverride = steel });
        }
    }

    SpinBox _terrainSizeSpin, _sidewalkSpin, _vegSpin;
    OptionButton _profileOpt, _terrainMatOpt, _surfaceOpt;
    RoadData _roadClipboard, _roadDefault;
    CheckBox _railingCheck;

    void BuildRoadSideControls(Node left)
    {
        MakeHeader("ROAD SIDES", new Vector2(10, 356), left);
        MakeLabel("Terrain size (m):", new Vector2(10, 388), left);
        _terrainSizeSpin = new SpinBox { MinValue = 0, MaxValue = 200, Step = 1, Value = 18, Position = new Vector2(140, 384), Size = new Vector2(80, 26) };
        left.AddChild(_terrainSizeSpin);
        MakeLabel("Profile:", new Vector2(10, 422), left);
        _profileOpt = new OptionButton { Position = new Vector2(105, 418), Size = new Vector2(117, 30) };
        foreach (var pr in new[] { "Plain", "Hill", "Down", "Embankment" }) _profileOpt.AddItem(pr);
        left.AddChild(_profileOpt);
        MakeLabel("Sidewalk (m):", new Vector2(10, 456), left);
        _sidewalkSpin = new SpinBox { MinValue = 0, MaxValue = 10, Step = 0.5, Value = 1.5, Position = new Vector2(140, 452), Size = new Vector2(80, 26) };
        left.AddChild(_sidewalkSpin);
        MakeLabel("Vegetation %:", new Vector2(10, 490), left);
        _vegSpin = new SpinBox { MinValue = 0, MaxValue = 100, Step = 5, Value = 50, Position = new Vector2(140, 486), Size = new Vector2(80, 26) };
        left.AddChild(_vegSpin);
        MakeLabel("Material:", new Vector2(10, 522), left);
        _terrainMatOpt = new OptionButton { Position = new Vector2(105, 518), Size = new Vector2(117, 30) };
        foreach (var m in new[] { "Grass", "Soil", "Concrete", "Sand" }) _terrainMatOpt.AddItem(m);
        left.AddChild(_terrainMatOpt);
        _railingCheck = new CheckBox { Text = "Railing", ButtonPressed = true, Position = new Vector2(140, 554) };
        left.AddChild(_railingCheck);
        MakeLabel("Surface:", new Vector2(10, 592), left);
        _surfaceOpt = new OptionButton { Position = new Vector2(90, 588), Size = new Vector2(132, 30) };
        foreach (var sf in RoadSurfaces) _surfaceOpt.AddItem(sf);
        _surfaceOpt.ItemSelected += i =>
        {
            if (_currentRoad == null) { SetStatus("No road - create one first."); return; }
            PushUndo();
            _currentRoad.Surface = RoadSurfaces[i];
            RebuildRoads();
            SetStatus($"Road surface: {_currentRoad.Surface} ({_currentRoad.Name})");
        };
        left.AddChild(_surfaceOpt);
        MakeButton("Apply to Road", new Vector2(10, 556), left, () =>
        {
            if (_currentRoad == null) { SetStatus("No road - create one first."); return; }
            PushUndo();
            _currentRoad.TerrainSize = (float)_terrainSizeSpin.Value;
            _currentRoad.TerrainProfile = _profileOpt.GetItemText(_profileOpt.Selected);
            _currentRoad.TerrainMaterial = _terrainMatOpt.GetItemText(_terrainMatOpt.Selected);
            _currentRoad.SidewalkWidth = (float)_sidewalkSpin.Value;
            _currentRoad.VegetationDensity = (float)_vegSpin.Value;
            _currentRoad.Railing = _railingCheck.ButtonPressed;
            _currentRoad.Surface = _surfaceOpt.GetItemText(_surfaceOpt.Selected);
            RebuildRoads();
            SetStatus($"Road sides applied: terrain {_currentRoad.TerrainSize}m {_currentRoad.TerrainProfile}, veg {_currentRoad.VegetationDensity}%");
        });
        MakeButton("Copy", new Vector2(10, 628), left, () =>
        {
            if (_currentRoad == null) return;
            _roadClipboard = CloneRoadSettings(_currentRoad);
            SetStatus("Road properties copied.");
        });
        MakeButton("Paste", new Vector2(75, 628), left, () =>
        {
            if (_currentRoad == null || _roadClipboard == null) { SetStatus("Age Copy koro."); return; }
            PushUndo();
            CopyRoadSettings(_roadClipboard, _currentRoad);
            RebuildRoads();
            SetStatus("Road properties pasted to " + _currentRoad.Name);
        });
        MakeButton("Set Default", new Vector2(140, 628), left, () =>
        {
            if (_currentRoad == null) return;
            _roadDefault = CloneRoadSettings(_currentRoad);
            SetStatus("Default set - notun road ei setting niye hobe.");
        });
    }

    static RoadData CloneRoadSettings(RoadData r) => new()
    {
        Width = r.Width, TerrainSize = r.TerrainSize, TerrainProfile = r.TerrainProfile,
        TerrainMaterial = r.TerrainMaterial, SidewalkWidth = r.SidewalkWidth,
        VegetationDensity = r.VegetationDensity, Railing = r.Railing,
        SideObjectName = r.SideObjectName, SideSpacing = r.SideSpacing, SideOffset = r.SideOffset,
        SideScale = r.SideScale, SideRotation = r.SideRotation, SideMode = r.SideMode,
        SideFaceRoad = r.SideFaceRoad, SideJitter = r.SideJitter, Surface = r.Surface,
        CustomTexture = r.CustomTexture, TintHex = r.TintHex, TexScale = r.TexScale,
        TerrainTexture = r.TerrainTexture, TerrainTintHex = r.TerrainTintHex,
        TerrainTexScale = r.TerrainTexScale,
        LaneCount = r.LaneCount, LaneWidth = r.LaneWidth,
        ShoulderWidth = r.ShoulderWidth, WidthFromLanes = r.WidthFromLanes,
        LaneArrowsPerLane = r.LaneArrowsPerLane, BankAngleDeg = r.BankAngleDeg,
        AutoBank = r.AutoBank, MarkCenter = r.MarkCenter,
        MarkCenterColor = r.MarkCenterColor, MarkEdge = r.MarkEdge,
        MarkEdgeColor = r.MarkEdgeColor, MarkLanes = r.MarkLanes,
        MarkArrows = r.MarkArrows, MarkArrowInterval = r.MarkArrowInterval,
        MarkStopLine = r.MarkStopLine, RoadClass = r.RoadClass,
        LaneConfig = r.LaneConfig, Divided = r.Divided,
        MedianWidth = r.MedianWidth, MedianBarrier = r.MedianBarrier,
        Lanes = r.Lanes?.Select(l => l.Clone()).ToList(),
        ShoulderLeft = r.ShoulderLeft, ShoulderRight = r.ShoulderRight,
        CurbWidth = r.CurbWidth, DrainageWidth = r.DrainageWidth,
        CyclePathWidth = r.CyclePathWidth, BusBayWidth = r.BusBayWidth,
        NodeWidthScales = r.NodeWidthScales?.ToArray(),
        WornAmount = r.WornAmount, Wetness = r.Wetness,
        EmbankmentHeight = r.EmbankmentHeight, CutSlope = r.CutSlope,
        FillSlope = r.FillSlope,
        Markings = r.Markings?.Select(m => m.Clone()).ToList(),
        Roadside = r.Roadside?.Select(e => e.Clone()).ToList()
    };

    static void CopyRoadSettings(RoadData from, RoadData to)
    {
        to.Width = from.Width; to.TerrainSize = from.TerrainSize; to.TerrainProfile = from.TerrainProfile;
        to.TerrainMaterial = from.TerrainMaterial; to.SidewalkWidth = from.SidewalkWidth;
        to.VegetationDensity = from.VegetationDensity; to.Railing = from.Railing;
        to.SideObjectName = from.SideObjectName; to.SideSpacing = from.SideSpacing; to.SideOffset = from.SideOffset;
        to.SideScale = from.SideScale; to.SideRotation = from.SideRotation; to.SideMode = from.SideMode;
        to.SideFaceRoad = from.SideFaceRoad; to.SideJitter = from.SideJitter; to.Surface = from.Surface;
        to.CustomTexture = from.CustomTexture; to.TintHex = from.TintHex; to.TexScale = from.TexScale;
        to.TerrainTexture = from.TerrainTexture; to.TerrainTintHex = from.TerrainTintHex;
        to.TerrainTexScale = from.TerrainTexScale;
        to.LaneCount = from.LaneCount; to.LaneWidth = from.LaneWidth;
        to.ShoulderWidth = from.ShoulderWidth; to.WidthFromLanes = from.WidthFromLanes;
        to.LaneArrowsPerLane = from.LaneArrowsPerLane;
        to.BankAngleDeg = from.BankAngleDeg; to.AutoBank = from.AutoBank;
        to.MarkCenter = from.MarkCenter; to.MarkCenterColor = from.MarkCenterColor;
        to.MarkEdge = from.MarkEdge; to.MarkEdgeColor = from.MarkEdgeColor;
        to.MarkLanes = from.MarkLanes; to.MarkArrows = from.MarkArrows;
        to.MarkArrowInterval = from.MarkArrowInterval; to.MarkStopLine = from.MarkStopLine;
        to.RoadClass = from.RoadClass; to.LaneConfig = from.LaneConfig;
        to.Divided = from.Divided; to.MedianWidth = from.MedianWidth;
        to.MedianBarrier = from.MedianBarrier;
        to.Lanes = from.Lanes?.Select(l => l.Clone()).ToList();
        to.ShoulderLeft = from.ShoulderLeft; to.ShoulderRight = from.ShoulderRight;
        to.CurbWidth = from.CurbWidth; to.DrainageWidth = from.DrainageWidth;
        to.CyclePathWidth = from.CyclePathWidth; to.BusBayWidth = from.BusBayWidth;
        to.NodeWidthScales = from.NodeWidthScales?.ToArray();
        to.WornAmount = from.WornAmount; to.Wetness = from.Wetness;
        to.EmbankmentHeight = from.EmbankmentHeight;
        to.CutSlope = from.CutSlope; to.FillSlope = from.FillSlope;
        to.Markings = from.Markings?.Select(m => m.Clone()).ToList();
        to.Roadside = from.Roadside?.Select(r => r.Clone()).ToList();
        NormalizeRoadWidth(to);
    }


    // ------------------------------------------------------------ Part 4: Bezier Patch
    void BuildDemoPatch()
    {
        var patch = new PatchData { Name = "Patch_01", Center = new Vector3(6, 0, 42), SizeX = 55, SizeZ = 34 };
        patch.Heights = new float[] { 0, 1, 3, 0, 2.5f, 5, 0, 1, 2 };
        _patches.Add(patch);
        _currentPatch = patch;
        RebuildPatches();
    }

    Vector3 PatchPointWorld(PatchData patch, int i)
    {
        int gx = i % 3, gz = i / 3;
        var local = new Vector3(-patch.SizeX / 2f + gx * patch.SizeX / 2f, patch.Heights[i],
            -patch.SizeZ / 2f + gz * patch.SizeZ / 2f);
        return patch.Center + Basis.FromEuler(new Vector3(0, Mathf.DegToRad(patch.RotationY), 0)) * local;
    }

    static float PatchHeight(PatchData patch, float u, float v)
    {
        float gx = Mathf.Clamp(u, 0, 1) * 2f, gz = Mathf.Clamp(v, 0, 1) * 2f;
        int x0 = Math.Min((int)gx, 1), z0 = Math.Min((int)gz, 1);
        float fx = gx - x0, fz = gz - z0;
        float h00 = patch.Heights[z0 * 3 + x0], h10 = patch.Heights[z0 * 3 + x0 + 1];
        float h01 = patch.Heights[(z0 + 1) * 3 + x0], h11 = patch.Heights[(z0 + 1) * 3 + x0 + 1];
        return Mathf.Lerp(Mathf.Lerp(h00, h10, fx), Mathf.Lerp(h01, h11, fx), fz);
    }

    void RebuildPatches()
    {
        if (_patchesRoot == null) return;
        foreach (var c in _patchesRoot.GetChildren()) { _patchesRoot.RemoveChild(c); c.Free(); }
        foreach (var patch in _patches)
        {
            var holder = new Node3D { Name = patch.Name,
                Visible = ItemEditorVisible(SelPatch(patch)) };
            _patchesRoot.AddChild(holder);
            int tess = Mathf.Clamp(patch.Tessellation, 2, 80);
            var noiseRng = new Random(4242 + patch.Name.GetHashCode());
            var verts = new List<Vector3>(); var normals = new List<Vector3>();
            var uvs = new List<Vector2>(); var idx = new List<int>();
            var basis = Basis.FromEuler(new Vector3(0, Mathf.DegToRad(patch.RotationY), 0));
            for (int j = 0; j <= tess; j++)
                for (int i = 0; i <= tess; i++)
                {
                    float u = i / (float)tess, v = j / (float)tess;
                    float edgeFade = Mathf.Sin(u * Mathf.Pi) * Mathf.Sin(v * Mathf.Pi);
                    float noise = patch.NoisePower * edgeFade * (float)(noiseRng.NextDouble() * 2 - 1);
                    var local = new Vector3(-patch.SizeX / 2f + u * patch.SizeX,
                        PatchHeight(patch, u, v) + noise, -patch.SizeZ / 2f + v * patch.SizeZ);
                    verts.Add(patch.Center + basis * local);
                    normals.Add(Vector3.Up);
                    uvs.Add(new Vector2(u * patch.SizeX / 10f, v * patch.SizeZ / 10f));
                    if (i < tess && j < tess)
                    {
                        int a = j * (tess + 1) + i;
                        idx.AddRange(new[] { a, a + 1, a + tess + 1, a + 1, a + tess + 2, a + tess + 1 }); // upward winding (Phase 4 flip: old order was back-facing, normals flipped dark)
                    }
                }
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
            arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
            arrays[(int)Mesh.ArrayType.Index] = idx.ToArray();
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            Material patchMat;
            var patchTex = LoadUserTexture(patch.CustomTexture);
            if (patchTex != null)
            {
                float ps = patch.TexScale > 0 ? patch.TexScale : 1f;
                patchMat = PbrMat(MaterialLibrary["Grass"], patch.CustomTexture,
                    ParseTint(patch.TintHex, Colors.White), ps, patch.SizeX);
            }
            else
                patchMat = TerrainMat(patch.MaterialName, patch.TintHex);
            holder.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = patchMat });
            // vegetation on patch: BD species trees + grass tufts
            int count = (int)Mathf.Clamp(patch.SizeX * patch.SizeZ / 60f
                * patch.VegetationDensity / 50f * _vegDensityFactor, 0, VegCapPatch);
            if (patch.MaterialName == "Grass")
            {
                var rng = new Random(777 + patch.Name.GetHashCode());
                var patchAabb = new Aabb(
                    patch.Center - new Vector3(patch.SizeX, 5, patch.SizeZ),
                    new Vector3(patch.SizeX * 2, 26, patch.SizeZ * 2));
                Vector3 PatchPos(float u, float v, float up = 0f)
                {
                    var local = new Vector3(-patch.SizeX / 2f + u * patch.SizeX,
                        PatchHeight(patch, u, v) + up,
                        -patch.SizeZ / 2f + v * patch.SizeZ);
                    return patch.Center + basis * local;
                }
                if (count > 0)
                {
                    var trees = new List<(Vector3, float)>();
                    for (int i = 0; i < count; i++)
                        trees.Add((PatchPos((float)rng.NextDouble(),
                            (float)rng.NextDouble()),
                            0.8f + (float)rng.NextDouble() * 0.7f));
                    BuildTreeScatter(holder, trees, rng, patchAabb);
                }
                int tuftCount = (int)Mathf.Clamp(patch.SizeX * patch.SizeZ / 3.5f
                    * _vegDensityFactor, 0, GrassCapPatch);
                var tufts = new List<Vector3>();
                for (int i = 0; i < tuftCount; i++)
                    tufts.Add(PatchPos((float)rng.NextDouble(),
                        (float)rng.NextDouble()));
                BuildGrassScatter(holder, tufts, rng, patchAabb);
            }
            // control points (visible in patch mode or for current patch)
            if (_itemType == "Bezier Patch" || patch == _currentPatch)
                for (int i = 0; i < 9; i++)
                    holder.AddChild(new MeshInstance3D
                    {
                        Name = "EditorMarker",
                        Visible = _viewMode != "Realistic",
                        Mesh = new SphereMesh { Radius = 0.75f, Height = 1.5f },
                        MaterialOverride = new StandardMaterial3D
                        {
                            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                            AlbedoColor = i == 4 ? new Color(0.2f, 0.8f, 1f) : new Color(1f, 0.85f, 0.1f),
                            NoDepthTest = true
                        },
                        Position = PatchPointWorld(patch, i) + Vector3.Up * 0.3f
                    });
        }
    }

    SpinBox _patchSizeX, _patchSizeZ, _patchVeg, _patchRot, _patchTess, _patchNoise;
    OptionButton _patchMat;

    void BuildPatchControls(Node right)
    {
        MakeHeader("BEZIER PATCH", new Vector2(10, 312), right);
        MakeLabel("Size X (m):", new Vector2(10, 345), right);
        _patchSizeX = new SpinBox { MinValue = 5, MaxValue = 300, Step = 1, Value = 40, Position = new Vector2(150, 341), Size = new Vector2(90, 26) };
        right.AddChild(_patchSizeX);
        MakeLabel("Size Z (m):", new Vector2(10, 379), right);
        _patchSizeZ = new SpinBox { MinValue = 5, MaxValue = 300, Step = 1, Value = 30, Position = new Vector2(150, 375), Size = new Vector2(90, 26) };
        right.AddChild(_patchSizeZ);
        MakeLabel("Rotation Y:", new Vector2(10, 413), right);
        _patchRot = new SpinBox { MinValue = -180, MaxValue = 180, Step = 5, Value = 0, Position = new Vector2(150, 409), Size = new Vector2(90, 26) };
        right.AddChild(_patchRot);
        MakeLabel("Vegetation %:", new Vector2(10, 447), right);
        _patchVeg = new SpinBox { MinValue = 0, MaxValue = 100, Step = 5, Value = 40, Position = new Vector2(150, 443), Size = new Vector2(90, 26) };
        right.AddChild(_patchVeg);
        MakeLabel("Material:", new Vector2(10, 481), right);
        _patchMat = new OptionButton { Position = new Vector2(150, 477), Size = new Vector2(100, 30) };
        foreach (var m in new[] { "Grass", "Soil", "Concrete", "Sand" }) _patchMat.AddItem(m);
        right.AddChild(_patchMat);
        MakeButton("Apply to Patch", new Vector2(10, 519), right, () =>
        {
            if (_currentPatch == null) { SetStatus("No patch - place one first."); return; }
            PushUndo();
            _currentPatch.SizeX = (float)_patchSizeX.Value;
            _currentPatch.SizeZ = (float)_patchSizeZ.Value;
            _currentPatch.RotationY = (float)_patchRot.Value;
            _currentPatch.VegetationDensity = (float)_patchVeg.Value;
            _currentPatch.MaterialName = _patchMat.GetItemText(_patchMat.Selected);
            _currentPatch.Tessellation = (int)_patchTess.Value;
            _currentPatch.NoisePower = (float)_patchNoise.Value;
            RebuildPatches();
            SetStatus($"Patch applied: {_currentPatch.SizeX}x{_currentPatch.SizeZ}m {_currentPatch.MaterialName}");
        });
        MakeButton("Reset Heights", new Vector2(140, 519), right, () =>
        {
            if (_currentPatch == null) return;
            PushUndo();
            _currentPatch.Heights = new float[9];
            RebuildPatches();
        });
        MakeLabel("Tessellation:", new Vector2(10, 563), right);
        _patchTess = new SpinBox { MinValue = 2, MaxValue = 80, Step = 1, Value = 20, Position = new Vector2(150, 559), Size = new Vector2(90, 26) };
        right.AddChild(_patchTess);
        MakeLabel("Noise power:", new Vector2(10, 597), right);
        _patchNoise = new SpinBox { MinValue = 0, MaxValue = 5, Step = 0.1, Value = 0, Position = new Vector2(150, 593), Size = new Vector2(90, 26) };
        right.AddChild(_patchNoise);
    }


    // ------------------------------------------------------------ Part 5: Prefab junctions
    void BuildDemoPrefab()
    {
        var pf = new PrefabData { Name = "Prefab_01", Type = "Cross", Center = new Vector3(-38, 0, -34), ArmLength = 20, RoadWidth = 7, Semaphores = true };
        _prefabs.Add(pf);
        _currentPrefab = pf;
        RebuildPrefabs();
    }

    static float[] PrefabAngles(string type) => type switch
    {
        "T" => new[] { 0f, 90f, 180f },
        "Y" => new[] { 0f, 120f, 240f },
        _ => new[] { 0f, 90f, 180f, 270f } // Cross + Roundabout
    };

    // Real approach directions of roads touching this prefab.
    // ROOT CAUSE of "road connect hoi ni" (Dhaka city map): prefab
    // arms were drawn at fixed cardinal angles (0/90/180/270) with
    // RotationY=0 while roads approach at arbitrary angles, so the
    // dark prefab cross sprawled over grass and never met the roads.
    // Arms now follow each touching road's actual approach direction
    // and width; cardinal arms remain only for a standalone prefab
    // with no touching roads (demo / placement preview).
    List<(Vector3 Dir, float Width)> PrefabApproaches(PrefabData pf)
    {
        var list = new List<(Vector3, float)>();
        float ringOuter = pf.ArmLength * 0.55f + pf.RoadWidth / 2f;
        foreach (var r in _roads)
            for (int i = 0; i < r.Nodes.Count; i++)
            {
                float d = r.Nodes[i].DistanceTo(pf.Center);
                bool atCentre = d < 1.0f;
                bool atRing = pf.Type == "Roundabout" &&
                    (i == 0 || i == r.Nodes.Count - 1) &&
                    Math.Abs(d - ringOuter) < 14f;
                if (!atCentre && !atRing) continue;
                foreach (int j in new[] { i - 1, i + 1 })
                {
                    if (j < 0 || j >= r.Nodes.Count) continue;
                    var dir = r.Nodes[j] - pf.Center;
                    dir.Y = 0;
                    if (dir.Length() < 0.01f) continue;
                    dir = dir.Normalized();
                    int dup = list.FindIndex(a => a.Item1.Dot(dir) > 0.92f);
                    if (dup >= 0)
                    {
                        if (r.Width > list[dup].Item2)
                            list[dup] = (list[dup].Item1, r.Width);
                    }
                    else list.Add((dir, r.Width));
                }
            }
        if (list.Count >= 1) return list;
        var card = new List<(Vector3, float)>();
        foreach (float a in PrefabAngles(pf.Type))
        {
            float rad = Mathf.DegToRad(a + pf.RotationY);
            card.Add((new Vector3(Mathf.Sin(rad), 0, Mathf.Cos(rad)),
                pf.RoadWidth));
        }
        return card;
    }

    float PrefabArmReach(PrefabData pf) =>
        pf.Type == "Roundabout" ? pf.ArmLength
            : Math.Min(pf.ArmLength, 26f);

    List<Vector3> PrefabArmEnds(PrefabData pf) =>
        PrefabApproaches(pf)
            .Select(a => pf.Center + a.Dir * PrefabArmReach(pf))
            .ToList();

    void RebuildPrefabs()
    {
        if (_prefabsRoot == null) return;
        foreach (var c in _prefabsRoot.GetChildren()) { _prefabsRoot.RemoveChild(c); c.Free(); }
        var marking = new StandardMaterial3D { AlbedoColor = new Color(0.95f,0.95f,0.9f), CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        var grass = TerrainMat("Grass", "");
        foreach (var pf in _prefabs)
        {
            var holder = new Node3D { Name = pf.Name,
                Visible = ItemEditorVisible(SelPrefab(pf)) };
            _prefabsRoot.AddChild(holder);
            var pfAsphalt = SurfaceMat(pf.Surface, pf.CustomTexture, pf.TintHex, pf.TexScale, pf.RoadWidth);
            var approaches = PrefabApproaches(pf);
            float armReach = PrefabArmReach(pf);
            if (pf.Type == "Roundabout")
            {
                // ring road
                var ring = new List<Vector3>();
                for (int i = 0; i <= 40; i++)
                {
                    float rad = i / 40f * Mathf.Tau;
                    ring.Add(pf.Center + new Vector3(Mathf.Sin(rad), 0, Mathf.Cos(rad)) * (pf.ArmLength * 0.55f));
                }
                holder.AddChild(new MeshInstance3D { Mesh = RibbonMesh(ring, pf.RoadWidth, 0.06f), MaterialOverride = pfAsphalt });
                holder.AddChild(new MeshInstance3D
                {
                    Mesh = new CylinderMesh { TopRadius = pf.ArmLength * 0.55f - pf.RoadWidth / 2f, BottomRadius = pf.ArmLength * 0.55f - pf.RoadWidth / 2f, Height = 0.3f },
                    MaterialOverride = grass, Position = pf.Center + Vector3.Up * 0.15f
                });
            }
            else if (!_roads.Any(r => r.Nodes.Any(n =>
                n.DistanceTo(pf.Center) < 1.0f)))
            {
                // standalone prefab only: centre pad. When roads
                // touch, the shared junction pavement (curb-return
                // polygon) is the surface - a square pad offset
                // from the approaches reads as a disconnected slab.
                // center pfAsphalt pad
                holder.AddChild(new MeshInstance3D
                {
                    Mesh = new BoxMesh { Size = new Vector3(
                        approaches.Max(a => a.Width) * 1.5f, 0.1f,
                        approaches.Max(a => a.Width) * 1.5f) },
                    MaterialOverride = pfAsphalt, Position = pf.Center + Vector3.Up * 0.05f,
                    RotationDegrees = new Vector3(0, pf.RotationY, 0)
                });
            }
            foreach (var (dir, armWidth) in approaches)
            {
                var end = pf.Center + dir * armReach;
                var pts = new List<Vector3> { pf.Center, end };
                holder.AddChild(new MeshInstance3D { Mesh = RibbonMesh(pts, armWidth, 0.055f), MaterialOverride = pfAsphalt });
                var side = new Vector3(-dir.Z, 0, dir.X);
                holder.AddChild(new MeshInstance3D { Mesh = RibbonMesh(pts, 0.18f, 0.075f, -(armWidth/2f-0.35f)), MaterialOverride = marking });
                holder.AddChild(new MeshInstance3D { Mesh = RibbonMesh(pts, 0.18f, 0.075f, armWidth/2f-0.35f), MaterialOverride = marking });
                // lane direction arrow (green cone flat)
                holder.AddChild(new MeshInstance3D
                {
                    Name = "EditorMarker",
                    Visible = _viewMode != "Realistic",
                    Mesh = new CylinderMesh { TopRadius = 0f, BottomRadius = 0.9f, Height = 2.4f },
                    MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(0.25f,0.9f,0.35f), NoDepthTest = true },
                    Position = pf.Center + dir * (armReach * 0.55f) + side * (armWidth * 0.22f) + Vector3.Up * 0.5f,
                    RotationDegrees = new Vector3(90, Mathf.RadToDeg(Mathf.Atan2(dir.X, dir.Z)), 0)
                });
                // connection node
                holder.AddChild(new MeshInstance3D
                {
                    Name = "EditorMarker",
                    Visible = _viewMode != "Realistic",
                    Mesh = new SphereMesh { Radius = 0.8f, Height = 1.6f },
                    MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(0.95f,0.2f,0.2f), NoDepthTest = true },
                    Position = end + Vector3.Up * 0.4f
                });
            }
            BuildIntersectionMarkings(holder, pf);
            BuildPrefabNodeTerrain(holder, pf, grass);
            if (pf.Semaphores) BuildSemaphores(holder, pf);
            // center handle
            holder.AddChild(new MeshInstance3D
            {
                Name = "EditorMarker",
                Visible = _viewMode != "Realistic",
                Mesh = new SphereMesh { Radius = 0.9f, Height = 1.8f },
                MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(0.2f,0.8f,1f), NoDepthTest = true },
                Position = pf.Center + Vector3.Up * 0.8f
            });
        }
    }

    OptionButton _prefabTypeOpt;
    SpinBox _prefabArmSpin, _prefabWidthSpin, _prefabRotSpin;

    void BuildPrefabControls(Node left)
    {
        MakeHeader("PREFAB", new Vector2(10, 356), left);
        MakeLabel("Type:", new Vector2(10, 386), left);
        _prefabTypeOpt = new OptionButton { Position = new Vector2(80, 382), Size = new Vector2(130, 30) };
        foreach (var t in new[] { "Cross", "T", "Y", "Roundabout" }) _prefabTypeOpt.AddItem(t);
        left.AddChild(_prefabTypeOpt);
        MakeLabel("Arm (m):", new Vector2(10, 422), left);
        _prefabArmSpin = new SpinBox { MinValue = 8, MaxValue = 80, Step = 1, Value = 22, Position = new Vector2(120, 418), Size = new Vector2(90, 26) };
        left.AddChild(_prefabArmSpin);
        MakeLabel("Width (m):", new Vector2(10, 454), left);
        _prefabWidthSpin = new SpinBox { MinValue = 3, MaxValue = 25, Step = 0.5, Value = 7, Position = new Vector2(120, 450), Size = new Vector2(90, 26) };
        left.AddChild(_prefabWidthSpin);
        MakeLabel("Rotation:", new Vector2(10, 486), left);
        _prefabRotSpin = new SpinBox { MinValue = -180, MaxValue = 180, Step = 5, Value = 0, Position = new Vector2(120, 482), Size = new Vector2(90, 26) };
        left.AddChild(_prefabRotSpin);
        MakeButton("Apply to Prefab", new Vector2(10, 518), left, () =>
        {
            if (_currentPrefab == null) { SetStatus("No prefab - place one first."); return; }
            PushUndo();
            _currentPrefab.Type = _prefabTypeOpt.GetItemText(_prefabTypeOpt.Selected);
            _currentPrefab.ArmLength = (float)_prefabArmSpin.Value;
            _currentPrefab.RoadWidth = (float)_prefabWidthSpin.Value;
            _currentPrefab.RotationY = (float)_prefabRotSpin.Value;
            RebuildPrefabs();
            SetStatus($"Prefab applied: {_currentPrefab.Type}");
        });
        var semCheck = new CheckBox { Text = "Semaphores (traffic lights)", Position = new Vector2(10, 548) };
        left.AddChild(semCheck);
        semCheck.Toggled += on =>
        {
            if (_currentPrefab == null) return;
            PushUndo();
            _currentPrefab.Semaphores = on;
            RebuildPrefabs();
            SetStatus(on ? "Traffic lights on" : "Traffic lights off");
        };
        MakeLabel("Node terrain: node", new Vector2(10, 576), left, 13);
        var nodeIdxSpin = new SpinBox { MinValue = 0, MaxValue = 3, Step = 1, Value = 0, Position = new Vector2(125, 572), Size = new Vector2(52, 24) };
        left.AddChild(nodeIdxSpin);
        var nodeSizeSpin = new SpinBox { MinValue = 0, MaxValue = 60, Step = 1, Value = 10, Position = new Vector2(182, 572), Size = new Vector2(52, 24) };
        left.AddChild(nodeSizeSpin);
        MakeButton("Apply Node Terrain", new Vector2(10, 602), left, () =>
        {
            if (_currentPrefab == null) return;
            PushUndo();
            _currentPrefab.NodeTerrainSize[(int)nodeIdxSpin.Value] = (float)nodeSizeSpin.Value;
            RebuildPrefabs();
            SetStatus($"Prefab node {(int)nodeIdxSpin.Value} terrain {(float)nodeSizeSpin.Value}m");
        });
    }

    void BuildPrefabNodeTerrain(Node3D holder, PrefabData pf, Material grass)
    {
        var approaches = PrefabApproaches(pf);
        for (int i = 0; i < approaches.Count; i++)
        {
            float size = i < pf.NodeTerrainSize.Length ? pf.NodeTerrainSize[i] : 10f;
            if (size <= 0.1f) continue;
            var (dir, armWidth) = approaches[i];
            var pts = new List<Vector3>
            {
                pf.Center + dir * (armWidth * 0.8f),
                pf.Center + dir * PrefabArmReach(pf)
            };
            float half = armWidth / 2f;
            foreach (int sign in new[] { -1, 1 })
                holder.AddChild(new MeshInstance3D
                {
                    Mesh = SideRibbon(pts, sign * half, sign * (half + size), 0.01f, -0.4f),
                    MaterialOverride = grass
                });
        }
    }

    void BuildSemaphores(Node3D holder, PrefabData pf)
    {
        var steel = new StandardMaterial3D { AlbedoColor = new Color(0.25f, 0.25f, 0.28f), Metallic = 0.6f, Roughness = 0.5f };
        foreach (var (dir, armWidth) in PrefabApproaches(pf))
        {
            float a = Mathf.RadToDeg(Mathf.Atan2(dir.X, dir.Z));
            var side = new Vector3(-dir.Z, 0, dir.X);
            float semDist = pf.Type == "Roundabout"
                ? pf.ArmLength * 0.55f + pf.RoadWidth / 2f + 3f
                : Math.Min(pf.ArmLength, 26f) - 2f;
            var basePos = pf.Center + dir * semDist + side * (armWidth / 2f + 1f);
            holder.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.09f, BottomRadius = 0.09f, Height = 4.2f },
                Position = basePos + Vector3.Up * 2.1f, MaterialOverride = steel
            });
            var head = new Node3D { Position = basePos + Vector3.Up * 4.4f, RotationDegrees = new Vector3(0, a + 180, 0) };
            head.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(0.45f, 1.15f, 0.35f) },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.08f, 0.08f, 0.1f) }
            });
            var colors = new[] { new Color(1, 0.1f, 0.1f), new Color(1, 0.75f, 0.1f), new Color(0.1f, 1, 0.25f) };
            for (int i = 0; i < 3; i++)
                head.AddChild(new MeshInstance3D
                {
                    Mesh = new SphereMesh { Radius = 0.14f, Height = 0.28f },
                    Position = new Vector3(0, 0.36f - i * 0.36f, 0.2f),
                    MaterialOverride = new StandardMaterial3D
                    {
                        AlbedoColor = colors[i], EmissionEnabled = true, Emission = colors[i],
                        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
                    }
                });
            holder.AddChild(head);
        }
    }


    // ------------------------------------------------------------ Part 6: Bridge preset
    void BuildBridgeStructure(Node3D holder, RoadData road, List<Vector3> pts)
    {
        float half = road.Width / 2f;
        var concrete = ConcreteMat(Colors.White);
        // deck girders (vertical sides under deck edge)
        foreach (int sign in new[] { -1, 1 })
            holder.AddChild(new MeshInstance3D
            {
                Mesh = SideRibbon(pts, sign * half, sign * half, -1.1f, 0.02f, road),
                MaterialOverride = concrete
            });
        // pillars every ~16m where deck is raised
        var pillarPts = new List<Vector3>();
        float acc = 0f;
        for (int i = 1; i < pts.Count; i++)
        {
            acc += pts[i].DistanceTo(pts[i - 1]);
            if (acc >= 16f && pts[i].Y > 1.2f) { pillarPts.Add(pts[i]); acc = 0f; }
        }
        if (pillarPts.Count > 0)
        {
            var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = new CylinderMesh { TopRadius = 0.9f, BottomRadius = 1.1f, Height = 1f } };
            mm.InstanceCount = pillarPts.Count * 2;
            int k = 0;
            foreach (var pt in pillarPts)
            {
                var dir = Vector3.Forward;
                var side = new Vector3(1, 0, 0);
                foreach (int sign in new[] { -1, 1 })
                {
                    float h = Mathf.Max(pt.Y - 0.8f, 0.5f);
                    var pos = RoadPointAt(pts, System.Array.IndexOf(pts.ToArray(), pt), sign * (half - 1.2f), 0f, RoadBankAt(road, pts, System.Array.IndexOf(pts.ToArray(), pt)));
                    mm.SetInstanceTransform(k++, new Transform3D(
                        Basis.FromScale(new Vector3(1, h, 1)), new Vector3(pos.X, h / 2f, pos.Z)));
                }
            }
            holder.AddChild(new MultiMeshInstance3D { Multimesh = mm, MaterialOverride = concrete });
        }
    }

    SpinBox _bridgeHeightSpin;

    void BuildBridgeControls(Node right)
    {
        MakeHeader("BRIDGE", new Vector2(10, 312), right);
        MakeLabel("Height (m):", new Vector2(10, 344), right);
        _bridgeHeightSpin = new SpinBox { MinValue = 2, MaxValue = 30, Step = 0.5, Value = 6, Position = new Vector2(150, 340), Size = new Vector2(90, 26) };
        right.AddChild(_bridgeHeightSpin);
        MakeButton("Apply Bridge to Road", new Vector2(10, 378), right, () =>
        {
            if (_currentRoad == null || _currentRoad.Nodes.Count < 2) { SetStatus("Select/draw a road first."); return; }
            PushUndo();
            float h = (float)_bridgeHeightSpin.Value;
            _currentRoad.Bridge = true;
            _currentRoad.BridgeHeight = h;
            _currentRoad.TerrainSize = 0;
            _currentRoad.VegetationDensity = 0;
            _currentRoad.Railing = true;
            for (int i = 0; i < _currentRoad.Nodes.Count; i++)
            {
                float t = _currentRoad.Nodes.Count == 1 ? 0 : i / (float)(_currentRoad.Nodes.Count - 1);
                var n = _currentRoad.Nodes[i];
                n.Y = Mathf.Sin(t * Mathf.Pi) * h;
                _currentRoad.Nodes[i] = n;
            }
            RebuildRoads();
            SetStatus($"Bridge applied to {_currentRoad.Name}: height {h}m, terrain 0, pillars + railing.");
        });
        MakeButton("Bridge Wizard...", new Vector2(10, 412), right, () => _bridgeWizard.Visible = !_bridgeWizard.Visible);
        MakeButton("Remove Bridge", new Vector2(145, 412), right, () =>
        {
            if (_currentRoad == null) return;
            PushUndo();
            _currentRoad.Bridge = false;
            for (int i = 0; i < _currentRoad.Nodes.Count; i++)
            {
                var n = _currentRoad.Nodes[i]; n.Y = 0; _currentRoad.Nodes[i] = n;
            }
            RebuildRoads();
            SetStatus("Bridge removed, road flat again.");
        });
    }

    // ------------------------------------------------------------ UI
    Panel MakePanel(Rect2 rect)
    {
        // MouseFilter.Stop explicit: panels eat clicks (intended), the
        // viewport between panels must stay clickable (root is Ignore).
        var p = new Panel
        {
            Position = rect.Position, Size = rect.Size,
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        p.AddThemeStyleboxOverride("panel", UiBox(UiPanel, UiBorder, 8, 0, 0));
        return p;
    }

    Label MakeLabel(string text, Vector2 pos, Node parent, int size = 14)
    {
        var l = new Label { Text = text, Position = pos, MouseFilter = Control.MouseFilterEnum.Ignore };
        l.AddThemeFontSizeOverride("font_size", size);
        parent.AddChild(l);
        return l;
    }

    Button MakeButton(string text, Vector2 pos, Node parent, Action action,
        string tooltip = null, string icon = null)
    {
        var b = new Button { Text = text, Position = pos, TooltipText = tooltip ?? text };
        if (icon != null) SetBtnIcon(b, icon, 18);
        b.Pressed += action;
        parent.AddChild(b);
        return b;
    }

    void BuildUi()
    {
        var layer = new CanvasLayer();
        AddChild(layer);
        var root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _uiTheme = BuildUiTheme();
        root.Theme = _uiTheme;
        layer.AddChild(root);

        var top = MakePanel(new Rect2(0, 0, 1600, 74));
        root.AddChild(top);
        float x = 8;
        BuildTopMenus(top); // File/Edit/Selection/View/Map/Window (TopMenus.cs)
        x = 500;
        MakeButton("Save", new Vector2(556, 4), top, () => _saveDialog.PopupCentered(new Vector2I(800, 500)), "Save Map (Ctrl+S)", "save");
        MakeButton("Load", new Vector2(640, 4), top, () => _loadDialog.PopupCentered(new Vector2I(800, 500)), "Load Map (.bdmap)", "load");
        MakeButton("Undo", new Vector2(724, 4), top, Undo, "Undo (Ctrl+Z)", "undo");
        MakeButton("Redo", new Vector2(806, 4), top, Redo, "Redo (Ctrl+Y)", "redo");
        MakeButton("Duplicate", new Vector2(888, 4), top, DuplicateSelected, "Duplicate selected (Ctrl+D)", "duplicate");
        MakeButton("Delete", new Vector2(1006, 4), top, DeleteSelected, "Delete selected (Del)", "delete");

        MakeLabel("Item type:", new Vector2(8, 42), top);
        var itemOpt = new OptionButton { Position = new Vector2(80, 38) };
        _itemOpt = itemOpt;
        foreach (var t in ItemTypes) itemOpt.AddItem(t);
        itemOpt.ItemSelected += i => SetItemType(ItemTypes[i]);
        top.AddChild(itemOpt);

        x = 270;
        foreach (var t in Tools)
        {
            string tool = t;
            var tb = MakeButton(tool, new Vector2(x, 38), top,
                () => SetTool(tool), $"Tool: {tool}", tool.ToLowerInvariant());
            tb.ToggleMode = true;
            _toolButtons[tool] = tb;
            x += 88;
        }
        MakeLabel("Grid snap:", new Vector2(625, 42), top);
        var gs = new SpinBox { MinValue = 0.1, MaxValue = 25, Step = 0.1, Value = _gridSnap, Position = new Vector2(705, 38) };
        gs.ValueChanged += v => _gridSnap = (float)v;
        top.AddChild(gs);
        MakeLabel("Rotation snap:", new Vector2(815, 42), top);
        var rs = new SpinBox { MinValue = 1, MaxValue = 90, Step = 1, Value = _rotationSnap, Position = new Vector2(925, 38) };
        rs.ValueChanged += v => _rotationSnap = (float)v;
        top.AddChild(rs);

        var left = MakePanel(new Rect2(0, 74, 230, 792));
        _leftPanel = left;
        root.AddChild(left);
        // Item-type grid (icon + label, active highlighted) - v2.15 UI
        MakeHeader("ITEM TYPE", new Vector2(10, 6), left);
        var itemIcons = new[]
        {
            ("Select", "select", "Select"), ("Road", "road", "Road"), ("Prefab", "prefab", "Prefab"),
            ("Bezier Patch", "patch", "Patch"), ("Terrain", "terrain", "Terrain"), ("Model", "model", "Model"),
            ("Sign", "sign", "Sign"), ("Trigger", "trigger", "Trigger"), ("Water", "water", "Water")
        };
        for (int i = 0; i < itemIcons.Length; i++)
        {
            var (itemName, itemIcon, itemLabel) = itemIcons[i];
            var ib = new Button
            {
                Text = itemLabel, ToggleMode = true,
                TooltipText = "Item type: " + itemName,
                Position = new Vector2(8 + (i % 3) * 73, 30 + (i / 3) * 36),
                Size = new Vector2(70, 32)
            };
            SetBtnIcon(ib, itemIcon, 20);
            ib.AddThemeFontSizeOverride("font_size", 11);
            ib.Pressed += () => SetItemType(itemName);
            left.AddChild(ib);
            _itemButtons.Add((ib, itemName));
        }
        MakeHeader("ROAD TOOL", new Vector2(10, 142), left);
        MakeLabel("Preset:", new Vector2(10, 172), left);
        _presetOpt = new OptionButton { Position = new Vector2(70, 168), Size = new Vector2(150, 30) };
        foreach (var p in RoadPresets) _presetOpt.AddItem(p.Name);
        _presetOpt.Selected = 3;
        _presetOpt.ItemSelected += i =>
        {
            if (_currentRoad != null)
            {
                PushUndo();
                _currentRoad.Width = RoadPresets[i].Width;
                RebuildRoads();
                SetStatus($"Road preset: {RoadPresets[i].Name}");
            }
        };
        left.AddChild(_presetOpt);
        MakeButton("+ New Road", new Vector2(10, 206), left, NewRoad, "Start a new road");
        MakeButton("Finish Road", new Vector2(115, 206), left, FinishRoad, "Finish current road (Enter)");
        MakeButton("Delete Node", new Vector2(10, 242), left, () =>
        {
            if (_currentRoad != null && _currentRoad.Nodes.Count > 0)
            {
                PushUndo();
                _currentRoad.Nodes.RemoveAt(_currentRoad.Nodes.Count - 1);
                RebuildRoads();
            }
        });
        _roadInfo = MakeLabel("", new Vector2(10, 276), left, 12);
        var beforeRoadSide = SnapshotChildren(left);
        BuildRoadSideControls(left);
        BuildRoadsideUi(root, left);
        BuildMarkingsUi(root, left);
        BuildMarkingProUi(root, left);
        BuildRoadProUi(root, left);
        BuildRoadTypeUi(root, left);
        BuildConnectionsUi(root, left);
        BuildBridgeCustomizeUi(root, left);
        BuildMultiConnectUi(root, left);
        BuildRampConnectUi(root, left);
        RegisterGroup(_roadSideControls, left, beforeRoadSide);
        var beforePrefab = SnapshotChildren(left);
        BuildPrefabControls(left);
        RegisterGroup(_prefabControls, left, beforePrefab);
        MakeButton("+ Add Box", new Vector2(135, 242), left, () =>
        {
            PushUndo();
            var o = MakeBox($"Box_{_objectsRoot.GetChildCount() + 1:00}", new Vector3(4, 3, 4),
                new Vector3(0, 1.5f, 16), new Color(0.6f, 0.65f, 0.75f));
            Select(o);
        });


        var right = MakePanel(new Rect2(1330, 74, 270, 792));
        _rightPanel = right;
        root.AddChild(right);
        MakeHeader("PROPERTIES", new Vector2(10, 8), right);
        _propsName = MakeLabel("Nothing selected", new Vector2(10, 38), right);
        var beforeTransform = SnapshotChildren(right);
        MakeSpinRow(right, "Position", 76, _spinPos);
        MakeSpinRow(right, "Rotation", 150, _spinRot);
        MakeSpinRow(right, "Scale", 224, _spinScale);
        RegisterGroup(_transformControls, right, beforeTransform);
        var beforePatch = SnapshotChildren(right);
        BuildPatchControls(right);
        RegisterGroup(_patchControls, right, beforePatch);
        var beforeBridge = SnapshotChildren(right);
        BuildBridgeControls(right);
        RegisterGroup(_bridgeControls, right, beforeBridge);

        var bottom = MakePanel(new Rect2(0, 866, 1600, 34));
        root.AddChild(bottom);
        _status = MakeLabel("", new Vector2(10, 7), bottom, 13);
        _status.Size = new Vector2(430, 20);
        _status.ClipText = true;
        _coordsLabel = MakeLabel("", new Vector2(448, 8), bottom, 11);
        _coordsLabel.Size = new Vector2(185, 20);
        _coordsLabel.ClipText = true;
        _coordsLabel.AddThemeColorOverride("font_color", UiAccent);
        _perfLabel = MakeLabel("", new Vector2(640, 8), bottom, 11);
        _perfLabel.Size = new Vector2(350, 20);
        _perfLabel.ClipText = true;
        _perfLabel.AddThemeColorOverride("font_color", UiAccent);
        var shortcuts = MakeLabel(
            "WASD Fly | Shift+click Multi | Box-select | F Focus | O Ortho | Alt+1-4 Views | Del | Esc",
            new Vector2(995, 9), bottom, 11);
        shortcuts.AddThemeColorOverride("font_color", UiMuted);

        BuildAssetUi(root, top);
        BuildMapToolsUi(root, top);
        InitSigns(root);
        InitTriggers(root);
        InitWater(root);
        InitProduction(top);
        _saveDialog = new FileDialog { FileMode = FileDialog.FileModeEnum.SaveFile, CurrentFile = "my-map.bdmap" };
        _saveDialog.Filters = new[] { "*.bdmap ; BD Map" };
        _saveDialog.FileSelected += SaveMap;
        AddChild(_saveDialog);
        _loadDialog = new FileDialog { FileMode = FileDialog.FileModeEnum.OpenFile };
        _loadDialog.Filters = new[] { "*.bdmap ; BD Map" };
        _loadDialog.FileSelected += LoadMap;
        AddChild(_loadDialog);
        BuildBdmapImportUi(root); // File > Import .bdmap / merge / drop
        BuildQuickTools(root);
        BuildBridgeWizard(root);
        BuildUpdater(root);
        CollectPropertyGroups();
        BuildTextureUi(root);
        InitEditorExtras();
        InitProFeatures(root);
        InitTerrainPro(root);
        BuildAssetManagerUi(root);
        BuildConfigureProUi(root);
        InitMcpConsole(root);
        BuildValidatorUi(root);
        BuildTutorialUi(root);
        InitRealistic(root);
        InitRoadsidePro(root);
        ApplyThemeToWindows(this);
        RefreshToolButtons();
        UpdateRoadInfo();
    }

    void MakeSpinRow(Node parent, string title, float y, SpinBox[] spins)
    {
        MakeLabel(title, new Vector2(10, y), parent, 13);
        string[] axes = { "X ", "Y ", "Z " };
        for (int i = 0; i < 3; i++)
        {
            var s = new SpinBox
            {
                Prefix = axes[i], MinValue = -10000, MaxValue = 10000, Step = 0.1,
                Position = new Vector2(10 + i * 86, y + 18), Size = new Vector2(82, 26)
            };
            s.ValueChanged += _ => ApplyProps();
            parent.AddChild(s);
            spins[i] = s;
        }
    }

    void SetStatus(string text) { if (_status != null) _status.Text = text; }

    // ------------------------------------------------------------ camera + input
    // Screen-space-constant node marker size (~20px at any zoom).
    float NodeMarkerScale() =>
        Mathf.Clamp(_camDist * 0.016f, 0.65f, 1.8f);

    void UpdateNodeMarkers()
    {
        _nodeMarkers.RemoveAll(m => !IsInstanceValid(m.Mi));
        float s = NodeMarkerScale();
        foreach (var (mi, road, idx) in _nodeMarkers)
        {
            mi.Scale = Vector3.One * s;
            bool selected = road == _selNodeRoad && idx == _selNodeIndex;
            if (mi.MaterialOverride is StandardMaterial3D mat)
                mat.AlbedoColor = selected
                    ? new Color(1f, 0.85f, 0.1f)          // selected: yellow
                    : idx == 0 ? new Color(0.2f, 0.95f, 0.35f)
                    : idx == road.Nodes.Count - 1
                        ? new Color(1f, 0.3f, 0.85f)      // end: magenta
                    : road == _currentRoad
                        ? new Color(1f, 0.45f, 0.15f)     // current: orange
                        : new Color(0.25f, 0.85f, 1f);    // others: cyan
        }
    }

    void UpdateCamera()
    {
        UpdateNodeMarkers();
        if (_camera != null)
        {
            // Phase 2: orthographic toggle keeps framing: ortho size =
            // perspective visible height at the target distance.
            _camera.Projection = _ortho
                ? Camera3D.ProjectionType.Orthogonal
                : Camera3D.ProjectionType.Perspective;
            if (_ortho)
                _camera.Size = Mathf.Clamp(_camDist * 1.53f, 6f, 1200f);
        }
        var offset = new Vector3(
            Mathf.Sin(_camYaw) * Mathf.Cos(_camPitch),
            -Mathf.Sin(_camPitch),
            Mathf.Cos(_camYaw) * Mathf.Cos(_camPitch)) * _camDist;
        _camera.Position = _camTarget + offset;
        _camera.LookAt(_camTarget, Vector3.Up);
    }

    public override void _Process(double delta)
    {
        RotateThumbnails(delta);
        if (_quickBar != null && _browserPanel != null)
            _quickBar.Visible = !_browserPanel.Visible;
        UpdateGizmo();
        UpdatePropertiesPanel();
        UpdateTexturePanel();
        UpdateDownloadProgress();
        UpdateSectorLabel();
        TickAutosave(delta);
        DrainMcpQueue();
        TickMcpConsole();
        TickRealistic(delta);
        TickStreamingAndPerf(delta);
        TickProFeatures();
        TickAssetLod(delta);
        var move = Vector3.Zero;
        bool typing = GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit;
        if (!typing && Input.IsKeyPressed(Key.W)) move -= _camera.GlobalTransform.Basis.Z;
        if (!typing && Input.IsKeyPressed(Key.S)) move += _camera.GlobalTransform.Basis.Z;
        if (!typing && Input.IsKeyPressed(Key.A)) move -= _camera.GlobalTransform.Basis.X;
        if (!typing && Input.IsKeyPressed(Key.D)) move += _camera.GlobalTransform.Basis.X;
        if (!typing && Input.IsKeyPressed(Key.E)) move += Vector3.Up;
        if (!typing && Input.IsKeyPressed(Key.Q)) move -= Vector3.Up;
        if (move != Vector3.Zero)
        {
            // Camera speed slider (Settings); Shift = fast x3, Alt = slow
            // x0.3 - only while a fly key is held, so Alt+1/2/3/4 views
            // and Shift+click multi-select are unaffected.
            float speed = CameraSpeedFactor(
                Input.IsKeyPressed(Key.Shift), Input.IsKeyPressed(Key.Alt));
            _camTarget += move.Normalized() * (float)delta * _camDist * 0.7f * speed;
            UpdateCamera();
        }
        if (_selected != null)
        {
            _selectionBox.GlobalPosition = _selected.GlobalPosition;
            _selectionBox.GlobalRotation = _selected.GlobalRotation;
            _selectionBox.Scale = (Vector3)_selected.GetMeta("box_size") * _selected.Scale + new Vector3(0.25f, 0.25f, 0.25f);
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton mb)
        {
            switch (mb.ButtonIndex)
            {
                case MouseButton.WheelUp when mb.Pressed:
                    _camDist = Mathf.Clamp(_camDist * 0.88f, 4f, 800f); UpdateCamera(); break;
                case MouseButton.WheelDown when mb.Pressed:
                    _camDist = Mathf.Clamp(_camDist * 1.13f, 4f, 800f); UpdateCamera(); break;
                case MouseButton.Right: _orbiting = mb.Pressed; break;
                case MouseButton.Middle: _panning = mb.Pressed; break;
                case MouseButton.Left:
                    if (mb.Pressed) OnLeftPress(mb.Position);
                    else if (!FinishBand(mb.Position)) EndDrag();
                    break;
            }
        }
        else if (@event is InputEventMouseMotion mm)
        {
            if (_orbiting)
            {
                _camYaw -= mm.Relative.X * 0.006f;
                _camPitch = Mathf.Clamp(_camPitch - mm.Relative.Y * 0.006f, -1.52f, 1.52f);
                UpdateCamera();
            }
            else if (_panning)
            {
                _camTarget += (-_camera.GlobalTransform.Basis.X * mm.Relative.X
                    + _camera.GlobalTransform.Basis.Y * mm.Relative.Y) * _camDist * 0.0016f;
                UpdateCamera();
            }
            else if (_bandActive) UpdateBand(mm.Position);
            else if (DragTerrainBrushMotion(mm.Position)) { }
            else if (ToolDragMotion(mm.Position)) { }
            else if (DragGizmoMotion(mm.Position)) { }
            else if (DragWaterMotion(mm.Position)) { }
            else if (DragTriggerMotion(mm.Position)) { }
            else if (DragSignMotion(mm.Position)) { }
            else if (DragAssetMotion(mm.Position)) { }
            else if (_dragPrefab && _currentPrefab != null)
            {
                var gp = GroundPoint(mm.Position, 0f);
                _currentPrefab.Center = new Vector3(Mathf.Snapped(gp.X, _gridSnap), 0, Mathf.Snapped(gp.Z, _gridSnap));
                RebuildPrefabs();
            }
            else if (_dragPatchPoint >= 0 && _currentPatch != null)
            {
                float h = _dragPatchStartHeight + (_dragPatchStartMouse.Y - mm.Position.Y) * 0.05f;
                _currentPatch.Heights[_dragPatchPoint] = Mathf.Snapped(Mathf.Clamp(h, -20f, 30f), 0.5f);
                RebuildPatches();
            }
            else if (_dragPatchCenter && _currentPatch != null)
            {
                var gp = GroundPoint(mm.Position, 0f);
                _currentPatch.Center = new Vector3(Mathf.Snapped(gp.X, _gridSnap), 0, Mathf.Snapped(gp.Z, _gridSnap));
                RebuildPatches();
            }
            else if (_dragNodeIndex >= 0 && _currentRoad != null)
            {
                if (Input.IsKeyPressed(Key.Shift))
                {
                    // Shift+drag node = height up/down (raised road / bridge node)
                    var n = _currentRoad.Nodes[_dragNodeIndex];
                    n.Y = Mathf.Clamp(Mathf.Snapped(n.Y - mm.Relative.Y * 0.05f, 0.5f), -5f, 40f);
                    _currentRoad.Nodes[_dragNodeIndex] = n;
                    RebuildRoadOnly(_currentRoad);
                    SetStatus($"Node {_dragNodeIndex} height {n.Y:0.0}m (Shift+drag)");
                }
                else
                {
                    var p = GroundPoint(mm.Position, 0f);
                    p.X = Mathf.Snapped(p.X, _gridSnap); p.Z = Mathf.Snapped(p.Z, _gridSnap);
                    p.Y = _currentRoad.Nodes[_dragNodeIndex].Y;
                    _currentRoad.Nodes[_dragNodeIndex] = p;
                    RebuildRoadOnly(_currentRoad);
                }
            }
            else if (_dragging && _selected != null) DragSelected(mm.Position);
            // v2.16 low-end: hover/picking throttled (allocations + screen
            // projections over a country map are not free).
            int hoverTick = (int)Time.GetTicksMsec();
            if (hoverTick - _lastHoverTick >= 33)
            {
                _lastHoverTick = hoverTick;
                if (!AnyDragActive) GizmoHover(mm.Position);
                UpdateHover(mm.Position);
                UpdateBrushRing(mm.Position);
            }
            UpdateStatusCoords(mm.Position);
        }
        else if (@event is InputEventKey k && k.Pressed && !k.Echo)
        {
            if (k.Keycode == Key.Escape)
            {
                if (_proTool == "Path" && _pathPoints.Count > 0)
                { _pathPoints.Clear(); SetStatus("Path cancel."); }
                else if (_measureMode) ToggleMeasure();
                else if (!CancelDrag()) DeselectAll();
            }
            else if (!k.CtrlPressed && !k.AltPressed
                     && GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit)
                     && k.Keycode is Key.P or Key.B or Key.X)
            {
                if (_proToolsPanel != null) _proToolsPanel.Visible = true;
                SetProTool(k.Keycode switch
                {
                    Key.P => "Paint",
                    Key.B => "TreePaint",
                    _ => "Erase",
                });
            }
            else if (k.Keycode == Key.F5) SetViewMode("Realistic");
            else if (k.Keycode == Key.F6) SetViewMode("Editing");
            else if (k.Keycode == Key.F7) SetViewMode("Debug");
            else if (k.Keycode == Key.F8 && _viewMode == "Debug")
                SetDebugWireframe(!_debugWireframe);
            else if (k.AltPressed && k.Keycode == Key.Key1) SetCameraView("Top");
            else if (k.AltPressed && k.Keycode == Key.Key2) SetCameraView("Front");
            else if (k.AltPressed && k.Keycode == Key.Key3) SetCameraView("Side");
            else if (k.AltPressed && k.Keycode == Key.Key4) SetCameraView("Bottom");
            else if (k.CtrlPressed && k.ShiftPressed && k.Keycode == Key.G) UngroupSelection();
            else if (k.CtrlPressed && k.Keycode == Key.G) GroupSelection();
            else if (!k.CtrlPressed && !k.AltPressed && k.Keycode == Key.O
                     && GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit))
                ToggleOrtho();
            else if (!k.CtrlPressed && !k.AltPressed && k.Keycode == Key.F
                     && GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit))
                FocusSelected();
            else if (k.Keycode == Key.Delete && _multiSel.Count > 1)
                DeleteMultiSelection();
            else if ((k.Keycode == Key.Enter || k.Keycode == Key.KpEnter)
                     && _proTool == "Path" && _pathPoints.Count > 0)
                FinishPathTool();
            else if ((k.Keycode == Key.Enter || k.Keycode == Key.KpEnter)
                     && _itemType == "Ramp Connect")
                FinishRampDraw();
            else if (k.Keycode == Key.Enter || k.Keycode == Key.KpEnter) FinishRoad();
            else if (k.Keycode == Key.R && _selectedCrossing != null)
            {
                PushUndo();
                _selectedCrossing.RotY += 15f;
                _selectedCrossing.Node.RotationDegrees = new Vector3(0, _selectedCrossing.RotY, 0);
            }
            else if (k.Keycode == Key.Delete && _selectedCrossing != null)
                DeleteSelectedCrossing();
            else if (k.Keycode == Key.R && _selectedWater != null)
            {
                PushUndo();
                _selectedWater.RotY += 15f;
                _selectedWater.Node.RotationDegrees = new Vector3(0, _selectedWater.RotY, 0);
            }
            else if (k.Keycode == Key.Delete && _selectedWater != null)
            {
                PushUndo();
                _selectedWater.Node.QueueFree();
                _waters.Remove(_selectedWater);
                _selectedWater = null;
                _waterPanel.Visible = false;
            }
            else if (k.Keycode == Key.R && _selectedTrigger != null)
            {
                PushUndo();
                _selectedTrigger.RotY += 15f;
                _selectedTrigger.Node.RotationDegrees = new Vector3(0, _selectedTrigger.RotY, 0);
            }
            else if (k.Keycode == Key.Delete && _selectedTrigger != null)
            {
                PushUndo();
                _selectedTrigger.Node.QueueFree();
                _triggers.Remove(_selectedTrigger);
                _selectedTrigger = null;
                _triggerPanel.Visible = false;
            }
            else if (k.Keycode == Key.R && _selectedSign != null)
            {
                PushUndo();
                _selectedSign.RotY += 15f;
                _selectedSign.Node.RotationDegrees = new Vector3(0, _selectedSign.RotY, 0);
            }
            else if (k.Keycode == Key.Delete && _selectedSign != null)
            {
                PushUndo();
                _selectedSign.Node.QueueFree();
                _signs.Remove(_selectedSign);
                _selectedSign = null;
                _signPanel.Visible = false;
            }
            else if (k.Keycode == Key.R && _selectedAsset != null)
            {
                PushUndo();
                _selectedAsset.RotY += 15f;
                _selectedAsset.Node.RotationDegrees = new Vector3(0, _selectedAsset.RotY, 0);
            }
            else if (k.Keycode == Key.Delete && _selectedAsset != null)
            {
                PushUndo();
                _selectedAsset.Node.QueueFree();
                _placedAssets.Remove(_selectedAsset);
                _selectedAsset = null;
                RefreshAssetList();
            }
            else if (k.Keycode == Key.R && _selectedTerrain != null)
            {
                PushUndo();
                _selectedTerrain.RotationY += 15f;
                RebuildTerrain(_selectedTerrain);
                UpdateStreaming(true);
            }
            else if (k.Keycode == Key.Delete && _selectedTerrain != null)
                DeleteMultiSelection();
            else if (k.Keycode == Key.Delete) DeleteSelected();
            else if (k.CtrlPressed && k.Keycode == Key.Z) Undo();
            else if (k.CtrlPressed && k.Keycode == Key.Y) Redo();
            else if (k.CtrlPressed && k.Keycode == Key.D) DuplicateSelected();
            else if (k.CtrlPressed && k.Keycode == Key.C) CopySelectedModel();
            else if (k.CtrlPressed && k.Keycode == Key.V) PasteModel();
            else if (k.CtrlPressed && k.Keycode == Key.Key1) SaveBookmark(0);
            else if (k.CtrlPressed && k.Keycode == Key.Key2) SaveBookmark(1);
            else if (k.CtrlPressed && k.Keycode == Key.Key3) SaveBookmark(2);
            else if (k.Keycode == Key.Key1) RecallBookmark(0);
            else if (k.Keycode == Key.Key2) RecallBookmark(1);
            else if (k.Keycode == Key.Key3) RecallBookmark(2);
            else if (k.Keycode == Key.M) ToggleMeasure();
            else if (k.CtrlPressed && k.Keycode == Key.S) _saveDialog.PopupCentered(new Vector2I(800, 500));
        }
    }

    void OnLeftPress(Vector2 mouse)
    {
        // Ctrl+click road point = add/remove from multi-connect set.
        if (Input.IsKeyPressed(Key.Ctrl) && TryMultiPointPick(mouse))
            return;
        if (_itemType == "Ramp Connect" && TryRampConnectPress(mouse))
            return;
        if (TryProToolPress(mouse)) return;
        if (_placingCrossing)
        {
            _placingCrossing = false;
            var gp = GroundPoint(mouse, 0f);
            // align crossing across the nearest road direction
            float rot = 0f; float width = 7f;
            RoadData nearest = null; float bestD = 1e9f;
            foreach (var r in _roads)
                for (int i = 1; i < r.Nodes.Count; i++)
                {
                    float d = DistToSegmentXZ(new Vector3(gp.X, 0, gp.Z), r.Nodes[i - 1], r.Nodes[i]);
                    if (d < bestD) { bestD = d; nearest = r; }
                }
            if (nearest != null && nearest.Nodes.Count >= 2)
            {
                var dir = nearest.Nodes[^1] - nearest.Nodes[0];
                rot = Mathf.RadToDeg(Mathf.Atan2(dir.X, dir.Z));
                width = nearest.Width;
            }
            var crossing = AddCrossing(new Vector3(gp.X, 0, gp.Z), rot, width);
            SetStatus($"Zebra crossing boslo ({gp.X:0}, {gp.Z:0}), width {width:0}m. Move tool drag, R rotate, Del delete.");
            return;
        }
        if (_measureMode)
        {
            var gp = GroundPoint(mouse, 0f);
            AddMeasurePointAt(new Vector3(gp.X, 0, gp.Z));
            return;
        }
        // Shift+click = multi-select toggle (models/signs/triggers/
        // water/boxes/prefabs/patches/crossings). Road mode + Select
        // tool keeps Shift meanings (insert node / angle snap / height).
        if (Input.IsKeyPressed(Key.Shift)
            && (_tool != "Select" || _itemType is "Select" or "Model")
            && TryShiftTogglePick(mouse)) return;
        if (TryGizmoPress(mouse)) return;
        // v2.15 move-tool fix: Move/Rotate/Scale pick ANY editable
        // point/object whatever the item type is; empty ground does NOT
        // fall through to placement (that made clicks add road nodes /
        // place items instead of moving, and finished-road nodes could
        // never be selected at all).
        if (_tool is "Move" or "Rotate" or "Scale")
        {
            if (TryPickEditable(mouse)) return;
            Pick(mouse);
            if (_selected != null && TryMultiMemberPick(SelBox(_selected), mouse))
                return;
            if (_selected != null)
            {
                _dragging = true;
                _dragStartMouse = mouse;
                _dragStartTransform = _selected.GlobalTransform;
                _dragPlaneY = _selected.GlobalPosition.Y;
                _toolDragRestore = () => { if (IsInstanceValid(_selected)) _selected.GlobalTransform = _dragStartTransform; };
                PushUndo();
                SetStatus($"{_selected.Name} selected - drag {_tool.ToLowerInvariant()}, RGB arrow axis move, Esc cancel.");
            }
            else SetStatus($"Tool {_tool}: point/object-er upor click koro (road node, model, prefab...).");
            return;
        }
        // Select tool in Select/Model mode: same unified picking.
        if (_itemType is "Select" or "Model")
        {
            if (TryPickEditable(mouse)) return;
            Pick(mouse);
            if (_selected != null && TryMultiMemberPick(SelBox(_selected), mouse))
                return;
            if (_selected != null)
            {
                _dragging = true;
                _dragStartMouse = mouse;
                _dragStartTransform = _selected.GlobalTransform;
                _dragPlaneY = _selected.GlobalPosition.Y;
                _toolDragRestore = () => { if (IsInstanceValid(_selected)) _selected.GlobalTransform = _dragStartTransform; };
                PushUndo();
            }
            else if (_tool == "Select")
                BeginBand(mouse); // rubber-band box select (click = deselect)
            else { DetachGizmo(); ClearSelections(); }
            return;
        }
        if (_itemType == "Terrain" && TryTerrainPress(mouse)) return;
        if (TryWaterPress(mouse)) return;
        if (TryTriggerPress(mouse)) return;
        if (TrySignPress(mouse)) return;
        if (_itemType == "Prefab")
        {
            if (TryPickEditable(mouse, "prefab")) return;
            PushUndo();
            var gp = GroundPoint(mouse, 0f);
            _currentPrefab = new PrefabData
            {
                Name = $"Prefab_{_prefabs.Count + 1:00}",
                Type = _prefabTypeOpt.GetItemText(_prefabTypeOpt.Selected),
                Center = new Vector3(Mathf.Snapped(gp.X, _gridSnap), 0, Mathf.Snapped(gp.Z, _gridSnap)),
                ArmLength = (float)_prefabArmSpin.Value,
                RoadWidth = (float)_prefabWidthSpin.Value,
                RotationY = (float)_prefabRotSpin.Value
            };
            _prefabs.Add(_currentPrefab);
            var pfRef = _currentPrefab;
            AttachGizmo(() => pfRef.Center, p => { pfRef.Center = p; RebuildPrefabs(); }, pfRef.Name);
            RebuildPrefabs();
            SetStatus($"{_currentPrefab.Name} ({_currentPrefab.Type}) placed. Road mode: click red node to connect.");
            return;
        }
        if (_itemType == "Bezier Patch")
        {
            if (TryPickEditable(mouse, "patch")) return;
            PushUndo();
            var gp = GroundPoint(mouse, 0f);
            _currentPatch = new PatchData
            {
                Name = $"Patch_{_patches.Count + 1:00}",
                Center = new Vector3(Mathf.Snapped(gp.X, _gridSnap), 0, Mathf.Snapped(gp.Z, _gridSnap))
            };
            _patches.Add(_currentPatch);
            var paRef = _currentPatch;
            AttachGizmo(() => paRef.Center, p => { paRef.Center = p; RebuildPatches(); }, paRef.Name);
            RebuildPatches();
            SetStatus($"{_currentPatch.Name} placed. Drag yellow points up/down to shape ground.");
            return;
        }
        if (_itemType == "Road")
        {
            bool shift = Input.IsKeyPressed(Key.Shift);
            if (Input.IsKeyPressed(Key.Alt) && TryTJunctionPress(mouse)) return;
            if (TryRoadConnectPress(mouse, shift)) return;
            // Node of ANY road: select + drag (finished roads too).
            // Shift+click node = insert new node after it.
            if (shift)
            {
                RoadData nearRoad = null; int nearNode = -1; float nearD = PointPickPx;
                foreach (var r in _roads)
                    for (int i = 0; i < r.Nodes.Count; i++)
                    {
                        float d = ScreenDist(r.Nodes[i] + Vector3.Up * 0.4f, mouse);
                        if (d < nearD) { nearD = d; nearRoad = r; nearNode = i; }
                    }
                if (nearRoad != null)
                {
                    PushUndo();
                    _currentRoad = nearRoad;
                    var cur = nearRoad.Nodes[nearNode];
                    var next = nearNode + 1 < nearRoad.Nodes.Count
                        ? nearRoad.Nodes[nearNode + 1] : cur + Vector3.Forward * 10f;
                    nearRoad.Nodes.Insert(nearNode + 1, (cur + next) / 2f);
                    _dragNodeIndex = nearNode + 1;
                    RebuildRoads();
                    SetStatus($"Shift: new node inserted after {nearRoad.Name} node {nearNode} - drag kore boshao, Shift+drag = height.");
                    return;
                }
            }
            else if (TryPickEditable(mouse, "road")) return;
            if (_currentRoad == null) NewRoad();
            PushUndo();
            var p = GroundPoint(mouse, 0f);
            p.X = Mathf.Snapped(p.X, _gridSnap); p.Z = Mathf.Snapped(p.Z, _gridSnap); p.Y = 0;
            if (shift && _currentRoad.Nodes.Count > 0)
            {
                // Shift+click: straight/angle snap (15 deg) from last node, same height
                var last = _currentRoad.Nodes[^1];
                var delta = p - last; delta.Y = 0;
                float dist = delta.Length();
                if (dist > 0.5f)
                {
                    float angle = Mathf.Atan2(delta.X, delta.Z);
                    angle = Mathf.Snapped(angle, Mathf.DegToRad(15f));
                    p = last + new Vector3(Mathf.Sin(angle), 0, Mathf.Cos(angle)) * dist;
                    p.Y = last.Y;
                    SetStatus($"Shift: angle snap {Mathf.RadToDeg(angle):0} deg, length {dist:0}m");
                }
            }
            foreach (var pf in _prefabs)
                foreach (var end in PrefabArmEnds(pf))
                    if (p.DistanceTo(end) < 7f) { p = end; SetStatus($"Road connected to {pf.Name} node!"); }
            RoadData snapRoad = null; int snapNode = -1;
            foreach (var other in _roads.Where(r => r != _currentRoad))
                for (int ni = 0; ni < other.Nodes.Count; ni++)
                    if (p.DistanceTo(other.Nodes[ni]) < 7f)
                    { snapRoad = other; snapNode = ni; p = other.Nodes[ni]; }
            if (snapRoad == null &&
                TryNearestRoadSpline(p, _currentRoad, 7f,
                    out var splineRoad, out int splineSeg, out var splinePt))
            {
                // T-junction: split through road, bridge to its node.
                p = InsertJunctionNode(splineRoad, splineSeg, splinePt);
                snapRoad = splineRoad;
                snapNode = splineRoad.Nodes.FindIndex(n =>
                    n.DistanceTo(p) < 0.6f);
            }
            if (snapRoad != null && snapNode >= 0 &&
                _currentRoad.Nodes.Count >= 1)
            {
                // Md rule: connect the two points with a continuous
                // mesh instead of dropping a coincident node.
                if (_currentRoad.Nodes[^1].DistanceTo(p) > 0.6f)
                {
                    ConnectEndpoints(_currentRoad,
                        _currentRoad.Nodes.Count - 1,
                        snapRoad, snapNode, pushUndo: false);
                    return;
                }
                SetStatus($"Road connected to {snapRoad.Name} node!");
            }
            foreach (var placed in _placedAssets)
            {
                var def = _assetDefs.FirstOrDefault(d => d.Name == placed.DefName);
                if (def == null) continue;
                foreach (var pt in def.Points)
                {
                    var world = placed.Pos + Basis.FromEuler(new Vector3(0, Mathf.DegToRad(placed.RotY), 0)) * (pt.Pos * placed.Scale);
                    if (p.DistanceTo(world) < 7f) { p = world; SetStatus($"Road connected to {def.Name} {pt.Name} point!"); }
                }
            }
            _currentRoad.Nodes.Add(p);
            RebuildRoads();
            SetStatus($"{_currentRoad.Name}: node {_currentRoad.Nodes.Count} added at ({p.X:0}, {p.Z:0}). Enter = finish.");
            return;
        }
        Pick(mouse);
        if (_selected != null && _tool != "Select")
        {
            _dragging = true;
            _dragStartMouse = mouse;
            _dragStartTransform = _selected.GlobalTransform;
            _dragPlaneY = _selected.GlobalPosition.Y;
            PushUndo();
        }
    }

    void UpdateStatusCoords(Vector2 mouse)
    {
        var from = _camera.ProjectRayOrigin(mouse);
        var dir = _camera.ProjectRayNormal(mouse);
        if (Mathf.Abs(dir.Y) < 0.0001f) return;
        float t = -from.Y / dir.Y;
        if (t <= 0) return;
        var p = from + dir * t;
        var sector = new Vector2I(Mathf.FloorToInt(p.X / _sectorSize), Mathf.FloorToInt(p.Z / _sectorSize));
        if (_coordsLabel != null)
            _coordsLabel.Text = $"X {p.X:0.0}  Z {p.Z:0.0}  Sector [{sector.X},{sector.Y}]  {_tool}/{_itemType}";
    }

    void Pick(Vector2 mouse)
    {
        var from = _camera.ProjectRayOrigin(mouse);
        var to = from + _camera.ProjectRayNormal(mouse) * 3000f;
        var query = PhysicsRayQueryParameters3D.Create(from, to);
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        var body = hit.Count > 0
            && hit["collider"].AsGodotObject() is StaticBody3D b ? b : null;
        if (body != null && !ItemEditorVisible(SelBox(body))) body = null;
        if (body != null && BoxFlag(body, "locked")) body = null;
        Select(body);
    }

    Vector3 GroundPoint(Vector2 mouse, float planeY)
    {
        var from = _camera.ProjectRayOrigin(mouse);
        var dir = _camera.ProjectRayNormal(mouse);
        if (Mathf.Abs(dir.Y) < 0.0001f) return _dragStartTransform.Origin;
        return from + dir * ((planeY - from.Y) / dir.Y);
    }

    void DragSelected(Vector2 mouse)
    {
        switch (_tool)
        {
            case "Move":
                var p = _dragStartTransform.Origin + (GroundPoint(mouse, _dragPlaneY) - GroundPoint(_dragStartMouse, _dragPlaneY));
                p.X = Mathf.Snapped(p.X, _gridSnap); p.Z = Mathf.Snapped(p.Z, _gridSnap);
                _selected.GlobalPosition = p;
                break;
            case "Rotate":
                _selected.GlobalTransform = _dragStartTransform;
                _selected.RotateY(Mathf.DegToRad(Mathf.Snapped((mouse.X - _dragStartMouse.X) * 0.5f, _rotationSnap)));
                break;
            case "Scale":
                float f = Mathf.Clamp(1f + (_dragStartMouse.Y - mouse.Y) * 0.005f, 0.1f, 10f);
                _selected.Scale = _dragStartTransform.Basis.Scale * f;
                break;
        }
        RefreshProps();
    }

    // ------------------------------------------------------------ selection / props
    void Select(StaticBody3D obj)
    {
        if (obj != null && !(_multiSel.Count == 1
                && _multiSel[0].Equals(SelBox(obj))))
            ClearMultiSelection(silent: true);
        _selected = obj;
        if (obj != null)
        {
            _selectedAsset = null; _selectedSign = null;
            _selectedTrigger = null; _selectedWater = null;
            AttachGizmo(() => obj.GlobalPosition, p => obj.GlobalPosition = p, obj.Name);
        }
        _selectionBox.Visible = obj != null;
        RefreshProps();
    }

    void RefreshProps()
    {
        _updatingProps = true;
        if (_selected != null)
        {
            _propsName.Text = $"{_selected.Name}  [{_selected.GetMeta("item_type")}]";
            var p = _selected.GlobalPosition; var r = _selected.GlobalRotationDegrees; var s = _selected.Scale;
            for (int i = 0; i < 3; i++) { _spinPos[i].Value = p[i]; _spinRot[i].Value = r[i]; _spinScale[i].Value = s[i]; }
        }
        else _propsName.Text = "Nothing selected";
        _updatingProps = false;
    }

    void ApplyProps()
    {
        if (_updatingProps || _selected == null) return;
        _selected.GlobalPosition = new Vector3((float)_spinPos[0].Value, (float)_spinPos[1].Value, (float)_spinPos[2].Value);
        _selected.GlobalRotationDegrees = new Vector3((float)_spinRot[0].Value, (float)_spinRot[1].Value, (float)_spinRot[2].Value);
        _selected.Scale = new Vector3(Mathf.Max((float)_spinScale[0].Value, 0.01f),
            Mathf.Max((float)_spinScale[1].Value, 0.01f), Mathf.Max((float)_spinScale[2].Value, 0.01f));
    }

    void DeleteSelected()
    {
        if (_multiSel.Count > 1) { DeleteMultiSelection(); return; }
        if (_selected == null) return;
        PushUndo();
        SetStatus("Deleted " + _selected.Name + " (Ctrl+Z undo)");
        _selected.QueueFree();
        Select(null);
    }

    void DuplicateSelected()
    {
        if (_multiSel.Count > 1) { DuplicateMultiSelection(); return; }
        if (DuplicateAnySelected()) return;
        if (_selected == null)
        {
            SetStatus("Duplicate: age kichu select koro (model/sign/trigger/water/box).");
            return;
        }
        PushUndo();
        var copy = MakeBox(_selected.Name + "_copy", (Vector3)_selected.GetMeta("box_size"),
            _selected.GlobalPosition + new Vector3(3, 0, 3), (Color)_selected.GetMeta("color"),
            (string)_selected.GetMeta("item_type"));
        copy.GlobalRotation = _selected.GlobalRotation;
        copy.Scale = _selected.Scale;
        Select(copy);
    }

    // ------------------------------------------------------------ undo / save (0 loss)
    public class ObjectDto
    {
        public string Name { get; set; } public string ItemType { get; set; }
        public float[] Pos { get; set; } public float[] Rot { get; set; } public float[] Scale { get; set; }
        public float[] BoxSize { get; set; } public float[] Color { get; set; }
        // v2.17.0 pro hierarchy flags; defaults = old .bdmap loads visible/unlocked/Default/no group
        public bool Hidden { get; set; } public bool Locked { get; set; }
        public string Layer { get; set; } = "Default"; public string GroupId { get; set; } = "";
    }
    public class RoadDto
    {
        public string Name { get; set; } public float Width { get; set; }
        public List<float[]> Nodes { get; set; }
        public float TerrainSize { get; set; } = 18f;
        public string TerrainProfile { get; set; } public string TerrainMaterial { get; set; } = "Plain";
        public float SidewalkWidth { get; set; } = 1.5f;
        public float VegetationDensity { get; set; } = 50f;
        public bool Railing { get; set; } = true;
        public string SideObjectName { get; set; } public float SideSpacing { get; set; } public float SideOffset { get; set; }
        public float SideScale { get; set; } public float SideRotation { get; set; } public string SideMode { get; set; }
        public bool SideFaceRoad { get; set; } public bool SideJitter { get; set; }
        public string Flags { get; set; } public float ViewDistance { get; set; }
        public bool Bridge { get; set; }
        public float BridgeHeight { get; set; } = 6f;
        public string BridgeType { get; set; } public string RailingType { get; set; } public string DividerType { get; set; }
        public string Surface { get; set; } = "Asphalt";
        public string CustomTexture { get; set; } public string Tint { get; set; }
        public float TexScale { get; set; } = 1f;
        public string TerrainTexture { get; set; } public string TerrainTint { get; set; }
        public float TerrainTexScale { get; set; } = 1f;
        // v2.16 markings (defaults keep old .bdmap loading identical)
        public string MarkCenter { get; set; } = "Solid";
        public string MarkCenterColor { get; set; } = "Yellow";
        public bool MarkEdge { get; set; } = true;
        public string MarkEdgeColor { get; set; } = "White";
        public int MarkLanes { get; set; }
        public string MarkArrows { get; set; } = "None";
        public float MarkArrowInterval { get; set; } = 50f;
        public bool MarkStopLine { get; set; } = true;
        public int LaneCount { get; set; }
        public float LaneWidth { get; set; } = 3.5f;
        public float ShoulderWidth { get; set; }
        public bool WidthFromLanes { get; set; }
        public bool LaneArrowsPerLane { get; set; }
        public float BankAngleDeg { get; set; }
        public bool AutoBank { get; set; }
        // v2.17.0 pro hierarchy flags; defaults = old .bdmap loads visible/unlocked/Default/no group
        public bool Hidden { get; set; } public bool Locked { get; set; }
        public string Layer { get; set; } = "Default"; public string GroupId { get; set; } = "";
        // v2.17.0 Marking/Roadside Pro; null in old .bdmap = legacy
        public List<MarkingDto> Markings { get; set; }
        public List<RoadsideDto> Roadside { get; set; }
        // v2.17.0 Road Type & Lane Type Pro; null/empty in old maps
        public string RoadClass { get; set; }
        public string LaneConfig { get; set; }
        public bool Divided { get; set; }
        public float MedianWidth { get; set; }
        public bool MedianBarrier { get; set; }
        public List<LaneDto> Lanes { get; set; }
        public float ShoulderLeft { get; set; } = -1f;
        public float ShoulderRight { get; set; } = -1f;
        public float CurbWidth { get; set; }
        public float DrainageWidth { get; set; }
        public float CyclePathWidth { get; set; }
        public float BusBayWidth { get; set; }
        public float[] NodeWidthScales { get; set; }
        // v2.17.0 Road Pro tools; defaults = old .bdmap loads same
        public float WornAmount { get; set; } = 0.25f;
        public float Wetness { get; set; }
        public float EmbankmentHeight { get; set; }
        public float CutSlope { get; set; } = 1.5f;
        public float FillSlope { get; set; } = 2f;
    }
    public class ConnectionDto
    {
        public string Id { get; set; } public string Type { get; set; } = "Acceleration";
        public string MainRoad { get; set; } = ""; public string ConnectingRoad { get; set; } = "";
        public string Side { get; set; } = "Right";
        public float StartDistance { get; set; } public float LaneLength { get; set; } = 90f;
        public float TaperLength { get; set; } = 45f; public float MergeAngle { get; set; } = 4f;
        public float LateralOffset { get; set; } public float LaneWidth { get; set; } = 3.5f;
        public float GoreWidth { get; set; } = 1.6f; public float GoreLength { get; set; }
        public int MainLaneCount { get; set; } public int RampLaneCount { get; set; } = 1;
        public int MergeTargetLane { get; set; } public float AccelLaneWidth { get; set; }
        public float ShoulderWidth { get; set; }
        public float MergeStart { get; set; } public float MergeEnd { get; set; }
        // Ramp Connect tool fields (defaults = old .bdmap loads same)
        public string ConnectKind { get; set; } = "";
        public string PresetName { get; set; } = "";
        public float RampWidth { get; set; } = 7f;
        public float RampRadius { get; set; } = 120f;
        public float EntryCurveLength { get; set; } = 150f;
        public float ExitCurveLength { get; set; } = 150f;
        public float RampGradient { get; set; } = 2.5f;
        public float RampElevation { get; set; }
        public float Superelevation { get; set; } = 6f;
        public float SidewalkWidth { get; set; }
        public bool AccelEnabled { get; set; } = true;
        public float AccelOffset { get; set; }
        public float ParallelDistance { get; set; }
        public bool GoreEnabled { get; set; } = true;
        public float ChevronAngle { get; set; } = 45f;
        public float ChevronSpacing { get; set; } = 6f;
        public float ChevronWidth { get; set; } = 0.45f;
        public bool AutoMarkings { get; set; } = true;
        // EndpointBridge (absent in old maps = off)
        public bool BridgeMesh { get; set; }
        public string FromRoad { get; set; } = "";
        public string ToRoad { get; set; } = "";
        public int FromNode { get; set; } = -1;
        public int ToNode { get; set; } = -1;
        public float BridgeCornerRadius { get; set; } = 10f;
        public float LeftFlare { get; set; } = -1f;
        public float RightFlare { get; set; } = -1f;
        public float LeftWidthAdd { get; set; }
        public float RightWidthAdd { get; set; }
        public string BridgeSideMode { get; set; } = "Both";
        public bool CrossingMarkings { get; set; } = true;
        // MultiPoint (absent in old maps = off / auto hub)
        public bool MultiMesh { get; set; }
        public float HubRadius { get; set; }
        public List<MultiArmDto> Arms { get; set; }
    }
    public class MultiArmDto
    {
        public string Road { get; set; } = "";
        public int Node { get; set; } = -1;
        public float LeftFlare { get; set; } = -1f;
        public float RightFlare { get; set; } = -1f;
        public float LeftWidthAdd { get; set; }
        public float RightWidthAdd { get; set; }
        public string SideMode { get; set; } = "Both";
    }
    public class LaneDto
    {
        public string Type { get; set; } = "Driving";
        public float Width { get; set; } = 3.5f;
        public string Direction { get; set; } = "Forward";
        public int SpeedLimit { get; set; } = 60;
        public bool Enabled { get; set; } = true;
        public string Color { get; set; } = "";
    }
    public class MarkingDto
    {
        public string Id { get; set; } public string Type { get; set; }
        public string Color { get; set; } = "White";
        public string Side { get; set; } = "Both";
        public float Width { get; set; } = 0.16f;
        public float DashOn { get; set; } = 3f; public float DashOff { get; set; } = 3f;
        public float Offset { get; set; }
        public float StartDist { get; set; } public float EndDist { get; set; }
        public float Interval { get; set; } = 50f;
        public float Scale { get; set; } = 1f;
        public float Opacity { get; set; } = 1f;
        public float Worn { get; set; } = 0.25f;
        public bool Reflective { get; set; } public bool Reverse { get; set; }
    }
    public class RoadsideDto
    {
        public string Id { get; set; } public string Type { get; set; }
        public string Side { get; set; } = "Both";
        public float Offset { get; set; } = 1.2f;
        public float Spacing { get; set; } = 4f;
        public float StartDist { get; set; } public float EndDist { get; set; }
        public float Density { get; set; } = 1f;
        public float Jitter { get; set; }
        public float RandomScale { get; set; }
        public float RandomRotation { get; set; }
        public float HeightOffset { get; set; }
        public float Scale { get; set; } = 1f;
    }
    public class CrossingDto
    {
        public float[] Pos { get; set; } public float RotY { get; set; }
        public float Width { get; set; } = 7f; public float Length { get; set; } = 3f;
        // v2.17.0 pro hierarchy flags; defaults = old .bdmap loads visible/unlocked/Default/no group
        public bool Hidden { get; set; } public bool Locked { get; set; }
        public string Layer { get; set; } = "Default"; public string GroupId { get; set; } = "";
    }
    public class PatchDto
    {
        public string Name { get; set; } public float[] Center { get; set; }
        public float SizeX { get; set; } public float SizeZ { get; set; } public float RotationY { get; set; }
        public float[] Heights { get; set; } public string MaterialName { get; set; }
        public int Tessellation { get; set; } public float NoisePower { get; set; }
        public float VegetationDensity { get; set; }
        public string CustomTexture { get; set; } public string Tint { get; set; }
        public float TexScale { get; set; } = 1f;
        // v2.17.0 pro hierarchy flags; defaults = old .bdmap loads visible/unlocked/Default/no group
        public bool Hidden { get; set; } public bool Locked { get; set; }
        public string Layer { get; set; } = "Default"; public string GroupId { get; set; } = "";
    }
    public class PrefabDto
    {
        public string Name { get; set; } public string Type { get; set; } public float[] Center { get; set; }
        public float RotationY { get; set; } public float ArmLength { get; set; } public float RoadWidth { get; set; } public bool Semaphores { get; set; } public float[] NodeTerrainSize { get; set; }
        public string Surface { get; set; } = "Asphalt";
        public string CustomTexture { get; set; } public string Tint { get; set; }
        public float TexScale { get; set; } = 1f;
        public bool IntersectionMarkings { get; set; } = true;
        // v2.17.0 pro hierarchy flags; defaults = old .bdmap loads visible/unlocked/Default/no group
        public bool Hidden { get; set; } public bool Locked { get; set; }
        public string Layer { get; set; } = "Default"; public string GroupId { get; set; } = "";
    }
    public class PointDto
    {
        public string Name { get; set; } public string Kind { get; set; } public float[] Pos { get; set; }
    }
    public class MaterialSlotDto
    {
        public int Index { get; set; }
        public string TexturePath { get; set; } public string Tint { get; set; }
    }
    public class AssetDefDto
    {
        public string Name { get; set; } public string Category { get; set; }
        public string RelPath { get; set; } public string Format { get; set; } public float Scale { get; set; }
        public float[] Entry { get; set; } public float[] Exit { get; set; }
        public List<PointDto> Points { get; set; } = new();
        public string TexturePath { get; set; } public string Tint { get; set; }
        public float TexScale { get; set; } = 1f;
        // Phase 4 Asset Pro (defaults = old .bdmap unchanged)
        public string Lod1Name { get; set; } = ""; public string Lod2Name { get; set; } = "";
        public float Lod1Dist { get; set; } = 120f; public float Lod2Dist { get; set; } = 300f;
        public float[] Pivot { get; set; }
        public List<MaterialSlotDto> MaterialSlots { get; set; } = new();
        public string FileHash { get; set; } = ""; public string FileModifiedUtc { get; set; } = "";
        public long FileSize { get; set; }
    }
    public class TerrainDto
    {
        public string Name { get; set; } public float[] Center { get; set; }
        public float SizeX { get; set; } = 120f; public float SizeZ { get; set; } = 120f;
        public int ResX { get; set; } = 65; public int ResZ { get; set; } = 65;
        public float RotationY { get; set; }
        // gzip+base64: heights float32, paint 5 bytes/vertex, holes bitset
        public string HeightsB64 { get; set; } = "";
        public string PaintB64 { get; set; } = "";
        public string HolesB64 { get; set; } = "";
        public bool Hidden { get; set; } public bool Locked { get; set; }
        public string Layer { get; set; } = "Default"; public string GroupId { get; set; } = "";
    }
    public class PlacedAssetDto
    {
        public string DefName { get; set; } public float[] Pos { get; set; }
        public float RotY { get; set; } public float Scale { get; set; }
        public string TexturePath { get; set; } public string Tint { get; set; }
        public float TexScale { get; set; }
        // v2.17.0 pro hierarchy flags; defaults = old .bdmap loads visible/unlocked/Default/no group
        public bool Hidden { get; set; } public bool Locked { get; set; }
        public string Layer { get; set; } = "Default"; public string GroupId { get; set; } = "";
    }
    public class TriggerDto
    {
        public string Name { get; set; } public string Type { get; set; }
        public float[] Pos { get; set; } public float[] Size { get; set; } public float RotY { get; set; }
        // v2.17.0 pro hierarchy flags; defaults = old .bdmap loads visible/unlocked/Default/no group
        public bool Hidden { get; set; } public bool Locked { get; set; }
        public string Layer { get; set; } = "Default"; public string GroupId { get; set; } = "";
    }
    public class SignDto
    {
        public float[] Pos { get; set; } public float RotY { get; set; } public string Text { get; set; }
        // Roadside Pro sign templates (defaults = legacy plain board)
        public string Template { get; set; } = ""; public string Text2 { get; set; } = "";
        public float Size { get; set; } = 1f; public float PoleHeight { get; set; } = 3f;
        public string TexturePath { get; set; } public string Tint { get; set; }
        public float TexScale { get; set; } = 1f;
        // v2.17.0 pro hierarchy flags; defaults = old .bdmap loads visible/unlocked/Default/no group
        public bool Hidden { get; set; } public bool Locked { get; set; }
        public string Layer { get; set; } = "Default"; public string GroupId { get; set; } = "";
    }
    public class WaterDto
    {
        public string Name { get; set; } public string Preset { get; set; }
        public float[] Pos { get; set; } public float SizeX { get; set; } public float SizeZ { get; set; }
        public float RotY { get; set; } public float WaveSpeed { get; set; } public float WaveHeight { get; set; }
        // v2.17.0 pro hierarchy flags; defaults = old .bdmap loads visible/unlocked/Default/no group
        public bool Hidden { get; set; } public bool Locked { get; set; }
        public string Layer { get; set; } = "Default"; public string GroupId { get; set; } = "";
    }
    public class MapDto
    {
        public int Version { get; set; } = 2;
        public string Name { get; set; } = "BD Map";
        public List<ObjectDto> Objects { get; set; } = new();
        public List<RoadDto> Roads { get; set; } = new();
        public List<PatchDto> Patches { get; set; } = new();
        public List<PrefabDto> Prefabs { get; set; } = new();
        public List<AssetDefDto> AssetDefs { get; set; } = new();
        public List<PlacedAssetDto> PlacedAssets { get; set; } = new();
        public List<SignDto> Signs { get; set; } = new();
        public List<TriggerDto> Triggers { get; set; } = new();
        public List<WaterDto> Waters { get; set; } = new();
        public List<CrossingDto> Crossings { get; set; } = new();
        public List<TerrainDto> Terrains { get; set; } = new();
        public List<VegAreaDto> VegAreas { get; set; } = new();
        // v2.17.0 Road Connection & Interchange; absent in old maps
        public List<ConnectionDto> Connections { get; set; } = new();
    }

    static float[] V(Vector3 v) => new[] { v.X, v.Y, v.Z };
    static Vector3 V(float[] a) => a == null || a.Length < 3 ? Vector3.Zero : new Vector3(a[0], a[1], a[2]);

    string Snapshot()
    {
        var dto = new MapDto();
        foreach (var child in _objectsRoot.GetChildren())
        {
            if (child is not StaticBody3D o || o.IsQueuedForDeletion()) continue;
            var c = (Color)o.GetMeta("color");
            dto.Objects.Add(new ObjectDto
            {
                Name = o.Name, ItemType = (string)o.GetMeta("item_type"),
                Pos = V(o.GlobalPosition), Rot = V(o.GlobalRotationDegrees), Scale = V(o.Scale),
                BoxSize = V((Vector3)o.GetMeta("box_size")), Color = new[] { c.R, c.G, c.B },
                Hidden = BoxFlag(o, "hidden"), Locked = BoxFlag(o, "locked"), Layer = BoxLayer(o), GroupId = BoxGroup(o)
            });
        }
        foreach (var r in _roads)
            dto.Roads.Add(new RoadDto { Name = r.Name, Width = r.Width, Nodes = r.Nodes.Select(V).ToList(), TerrainSize = r.TerrainSize, TerrainProfile = r.TerrainProfile, TerrainMaterial = r.TerrainMaterial, SidewalkWidth = r.SidewalkWidth, VegetationDensity = r.VegetationDensity, Railing = r.Railing, Bridge = r.Bridge, BridgeHeight = r.BridgeHeight, BridgeType = r.BridgeType, RailingType = r.RailingType, DividerType = r.DividerType, Surface = r.Surface, CustomTexture = r.CustomTexture, Tint = r.TintHex, TexScale = r.TexScale, TerrainTexture = r.TerrainTexture, TerrainTint = r.TerrainTintHex, TerrainTexScale = r.TerrainTexScale, SideObjectName = r.SideObjectName, SideSpacing = r.SideSpacing, SideOffset = r.SideOffset, SideScale = r.SideScale, SideRotation = r.SideRotation, SideMode = r.SideMode, SideFaceRoad = r.SideFaceRoad, SideJitter = r.SideJitter, Flags = r.Flags, ViewDistance = r.ViewDistance, MarkCenter = r.MarkCenter, MarkCenterColor = r.MarkCenterColor, MarkEdge = r.MarkEdge, MarkEdgeColor = r.MarkEdgeColor, MarkLanes = r.MarkLanes, MarkArrows = r.MarkArrows, MarkArrowInterval = r.MarkArrowInterval, MarkStopLine = r.MarkStopLine, LaneCount = r.LaneCount, LaneWidth = r.LaneWidth, ShoulderWidth = r.ShoulderWidth, WidthFromLanes = r.WidthFromLanes, LaneArrowsPerLane = r.LaneArrowsPerLane, BankAngleDeg = r.BankAngleDeg, AutoBank = r.AutoBank, Hidden = r.Hidden, Locked = r.Locked, Layer = r.Layer, GroupId = r.GroupId,
                Markings = r.Markings?.Select(m => new MarkingDto { Id = m.Id, Type = m.Type, Color = m.Color, Side = m.Side, Width = m.Width, DashOn = m.DashOn, DashOff = m.DashOff, Offset = m.Offset, StartDist = m.StartDist, EndDist = m.EndDist, Interval = m.Interval, Scale = m.Scale, Opacity = m.Opacity, Worn = m.Worn, Reflective = m.Reflective, Reverse = m.Reverse }).ToList(),
                RoadClass = r.RoadClass, LaneConfig = r.LaneConfig, Divided = r.Divided, MedianWidth = r.MedianWidth, MedianBarrier = r.MedianBarrier, Lanes = r.Lanes?.Select(l => new LaneDto { Type = l.Type, Width = l.Width, Direction = l.Direction, SpeedLimit = l.SpeedLimit, Enabled = l.Enabled, Color = l.ColorHex }).ToList(), ShoulderLeft = r.ShoulderLeft, ShoulderRight = r.ShoulderRight, CurbWidth = r.CurbWidth, DrainageWidth = r.DrainageWidth, CyclePathWidth = r.CyclePathWidth, BusBayWidth = r.BusBayWidth, NodeWidthScales = r.NodeWidthScales, WornAmount = r.WornAmount, Wetness = r.Wetness, EmbankmentHeight = r.EmbankmentHeight, CutSlope = r.CutSlope, FillSlope = r.FillSlope, Roadside = r.Roadside?.Select(e => new RoadsideDto { Id = e.Id, Type = e.Type, Side = e.Side, Offset = e.Offset, Spacing = e.Spacing, StartDist = e.StartDist, EndDist = e.EndDist, Density = e.Density, Jitter = e.Jitter, RandomScale = e.RandomScale, RandomRotation = e.RandomRotation, HeightOffset = e.HeightOffset, Scale = e.Scale }).ToList() });
        foreach (var pa in _patches)
            dto.Patches.Add(new PatchDto { Name = pa.Name, Center = V(pa.Center), SizeX = pa.SizeX, SizeZ = pa.SizeZ,
                RotationY = pa.RotationY, Heights = pa.Heights, MaterialName = pa.MaterialName, VegetationDensity = pa.VegetationDensity, Tessellation = pa.Tessellation, NoisePower = pa.NoisePower, CustomTexture = pa.CustomTexture, Tint = pa.TintHex, TexScale = pa.TexScale, Hidden = pa.Hidden, Locked = pa.Locked, Layer = pa.Layer, GroupId = pa.GroupId });
        foreach (var pf in _prefabs)
            dto.Prefabs.Add(new PrefabDto { Name = pf.Name, Type = pf.Type, Center = V(pf.Center),
                RotationY = pf.RotationY, ArmLength = pf.ArmLength, RoadWidth = pf.RoadWidth, Semaphores = pf.Semaphores, NodeTerrainSize = pf.NodeTerrainSize, Surface = pf.Surface, CustomTexture = pf.CustomTexture, Tint = pf.TintHex, TexScale = pf.TexScale, IntersectionMarkings = pf.IntersectionMarkings, Hidden = pf.Hidden, Locked = pf.Locked, Layer = pf.Layer, GroupId = pf.GroupId });
        foreach (var d in _assetDefs)
        {
            if (string.IsNullOrEmpty(d.FileHash)) StampAssetVersion(d);
            var ad = new AssetDefDto { Name = d.Name, Category = d.Category, RelPath = d.RelPath, Format = d.Format, Scale = d.Scale, TexturePath = d.TexturePath, Tint = d.TintHex, TexScale = d.TexScale, Entry = d.HasEntry ? V(d.EntryPoint) : null, Exit = d.HasExit ? V(d.ExitPoint) : null, Lod1Name = d.Lod1Name ?? "", Lod2Name = d.Lod2Name ?? "", Lod1Dist = d.Lod1Dist, Lod2Dist = d.Lod2Dist, Pivot = V(d.PivotOffset), FileHash = d.FileHash ?? "", FileModifiedUtc = d.FileModifiedUtc ?? "", FileSize = d.FileSize };
            foreach (var pt in d.Points)
                ad.Points.Add(new PointDto { Name = pt.Name, Kind = pt.Kind, Pos = V(pt.Pos) });
            foreach (var slot in d.MaterialSlots)
                ad.MaterialSlots.Add(new MaterialSlotDto { Index = slot.Index, TexturePath = slot.TexturePath ?? "", Tint = slot.TintHex ?? "" });
            dto.AssetDefs.Add(ad);
        }
        foreach (var t in _terrains) dto.Terrains.Add(TerrainToDto(t));
        foreach (var pa in _placedAssets)
            dto.PlacedAssets.Add(new PlacedAssetDto { DefName = pa.DefName, Pos = V(pa.Pos), RotY = pa.RotY, Scale = pa.Scale, TexturePath = pa.TexturePath, Tint = pa.TintHex, TexScale = pa.TexScale, Hidden = pa.Hidden, Locked = pa.Locked, Layer = pa.Layer, GroupId = pa.GroupId });
        foreach (var sign in _signs)
            dto.Signs.Add(new SignDto { Pos = V(sign.Pos), RotY = sign.RotY, Text = sign.Text, Template = sign.Template ?? "", Text2 = sign.Text2 ?? "", Size = sign.Size, PoleHeight = sign.PoleHeight, TexturePath = sign.TexturePath, Tint = sign.TintHex, TexScale = sign.TexScale, Hidden = sign.Hidden, Locked = sign.Locked, Layer = sign.Layer, GroupId = sign.GroupId });
        foreach (var a in _vegAreas)
            dto.VegAreas.Add(new VegAreaDto { Id = a.Id, Kind = a.Kind, Center = V(a.Center), Radius = a.Radius, Density = a.Density, Species = a.Species, Seed = a.Seed });
        foreach (var w in _waters)
            dto.Waters.Add(new WaterDto { Name = w.Name, Preset = w.Preset, Pos = V(w.Pos), SizeX = w.SizeX, SizeZ = w.SizeZ, RotY = w.RotY, WaveSpeed = w.WaveSpeed, WaveHeight = w.WaveHeight, Hidden = w.Hidden, Locked = w.Locked, Layer = w.Layer, GroupId = w.GroupId });
        foreach (var trigger in _triggers)
            dto.Triggers.Add(new TriggerDto { Name = trigger.Name, Type = trigger.Type, Pos = V(trigger.Pos), Size = V(trigger.Size), RotY = trigger.RotY, Hidden = trigger.Hidden, Locked = trigger.Locked, Layer = trigger.Layer, GroupId = trigger.GroupId });
        foreach (var crossing in _crossings)
            dto.Crossings.Add(new CrossingDto { Pos = V(crossing.Pos), RotY = crossing.RotY, Width = crossing.Width, Length = crossing.Length, Hidden = crossing.Hidden, Locked = crossing.Locked, Layer = crossing.Layer, GroupId = crossing.GroupId });
        foreach (var c in _connections)
            dto.Connections.Add(new ConnectionDto { Id = c.Id, Type = c.Type, MainRoad = c.MainRoad, ConnectingRoad = c.ConnectingRoad, Side = c.Side, StartDistance = c.StartDistance, LaneLength = c.LaneLength, TaperLength = c.TaperLength, MergeAngle = c.MergeAngle, LateralOffset = c.LateralOffset, LaneWidth = c.LaneWidth, GoreWidth = c.GoreWidth, GoreLength = c.GoreLength, MainLaneCount = c.MainLaneCount, RampLaneCount = c.RampLaneCount, MergeTargetLane = c.MergeTargetLane, AccelLaneWidth = c.AccelLaneWidth, ShoulderWidth = c.ShoulderWidth, MergeStart = c.MergeStart, MergeEnd = c.MergeEnd, ConnectKind = c.ConnectKind, PresetName = c.PresetName, RampWidth = c.RampWidth, RampRadius = c.RampRadius, EntryCurveLength = c.EntryCurveLength, ExitCurveLength = c.ExitCurveLength, RampGradient = c.RampGradient, RampElevation = c.RampElevation, Superelevation = c.Superelevation, SidewalkWidth = c.SidewalkWidth, AccelEnabled = c.AccelEnabled, AccelOffset = c.AccelOffset, ParallelDistance = c.ParallelDistance, GoreEnabled = c.GoreEnabled, ChevronAngle = c.ChevronAngle, ChevronSpacing = c.ChevronSpacing, ChevronWidth = c.ChevronWidth, AutoMarkings = c.AutoMarkings, BridgeMesh = c.BridgeMesh, FromRoad = c.FromRoad, ToRoad = c.ToRoad, FromNode = c.FromNode, ToNode = c.ToNode, BridgeCornerRadius = c.BridgeCornerRadius, LeftFlare = c.LeftFlare, RightFlare = c.RightFlare, LeftWidthAdd = c.LeftWidthAdd, RightWidthAdd = c.RightWidthAdd, BridgeSideMode = c.BridgeSideMode, CrossingMarkings = c.CrossingMarkings, MultiMesh = c.MultiMesh, HubRadius = c.HubRadius, Arms = c.Arms?.Select(a => new MultiArmDto { Road = a.Road, Node = a.Node, LeftFlare = a.LeftFlare, RightFlare = a.RightFlare, LeftWidthAdd = a.LeftWidthAdd, RightWidthAdd = a.RightWidthAdd, SideMode = a.SideMode }).ToList() });
        return JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true });
    }

    void Restore(string json)
    {
        var dto = JsonSerializer.Deserialize<MapDto>(json);
        if (dto == null) return;
        dto.Objects ??= new(); dto.Roads ??= new(); dto.Patches ??= new();
        dto.Prefabs ??= new(); dto.AssetDefs ??= new(); dto.PlacedAssets ??= new();
        dto.Signs ??= new(); dto.Triggers ??= new(); dto.Waters ??= new(); dto.Crossings ??= new();
        dto.Terrains ??= new(); dto.VegAreas ??= new(); dto.Connections ??= new();
        DetachGizmo();
        _selectedTerrain = null;
        _selectedAsset = null; _selectedSign = null;
        _selectedTrigger = null; _selectedWater = null;
        foreach (var c in _objectsRoot.GetChildren()) { _objectsRoot.RemoveChild(c); c.Free(); }
        Select(null);
        foreach (var d in dto.Objects)
        {
            var col = d.Color != null && d.Color.Length >= 3
                ? new Color(d.Color[0], d.Color[1], d.Color[2])
                : new Color(0.6f, 0.65f, 0.75f);
            var o = MakeBox(d.Name ?? "Box", V(d.BoxSize), V(d.Pos), col, d.ItemType ?? "Model");
            o.GlobalRotationDegrees = V(d.Rot);
            o.Scale = V(d.Scale);
            SetBoxFlags(o, d.Hidden, d.Locked, d.Layer, d.GroupId);
        }
        _roads.Clear();
        foreach (var d in dto.Roads)
            _roads.Add(new RoadData { Name = d.Name, Width = d.Width, Nodes = (d.Nodes ?? new()).Select(V).ToList(), TerrainSize = d.TerrainSize, TerrainProfile = d.TerrainProfile ?? "Plain", SidewalkWidth = d.SidewalkWidth, VegetationDensity = d.VegetationDensity, Railing = d.Railing, Bridge = d.Bridge, BridgeHeight = d.BridgeHeight, BridgeType = d.BridgeType ?? "Beam", RailingType = d.RailingType ?? "W-Beam", DividerType = d.DividerType ?? "None", Surface = d.Surface ?? "Asphalt", CustomTexture = d.CustomTexture ?? "", TintHex = d.Tint ?? "", TexScale = d.TexScale == 0 ? 1 : d.TexScale, TerrainTexture = d.TerrainTexture ?? "", TerrainTintHex = d.TerrainTint ?? "", TerrainTexScale = d.TerrainTexScale == 0 ? 1 : d.TerrainTexScale, TerrainMaterial = d.TerrainMaterial ?? "Grass", SideObjectName = d.SideObjectName ?? "", SideSpacing = d.SideSpacing == 0 ? 25 : d.SideSpacing, SideOffset = d.SideOffset, SideScale = d.SideScale == 0 ? 1 : d.SideScale, SideRotation = d.SideRotation, SideMode = d.SideMode ?? "Both", SideFaceRoad = d.SideFaceRoad, SideJitter = d.SideJitter, Flags = d.Flags ?? "", ViewDistance = d.ViewDistance == 0 ? 800 : d.ViewDistance, MarkCenter = d.MarkCenter ?? "Solid", MarkCenterColor = d.MarkCenterColor ?? "Yellow", MarkEdge = d.MarkEdge, MarkEdgeColor = d.MarkEdgeColor ?? "White", MarkLanes = d.MarkLanes, MarkArrows = d.MarkArrows ?? "None", MarkArrowInterval = d.MarkArrowInterval == 0 ? 50 : d.MarkArrowInterval, MarkStopLine = d.MarkStopLine, LaneCount = d.LaneCount, LaneWidth = d.LaneWidth == 0 ? 3.5f : Mathf.Clamp(d.LaneWidth, 2.5f, 4f), ShoulderWidth = Mathf.Clamp(d.ShoulderWidth, 0f, 5f), WidthFromLanes = d.WidthFromLanes, LaneArrowsPerLane = d.LaneArrowsPerLane, BankAngleDeg = Mathf.Clamp(d.BankAngleDeg, -15f, 15f), AutoBank = d.AutoBank, Hidden = d.Hidden, Locked = d.Locked, Layer = NormLayer(d.Layer), GroupId = d.GroupId ?? "",
                Markings = d.Markings?.Select(m => new MarkingEntry { Id = string.IsNullOrEmpty(m.Id) ? Guid.NewGuid().ToString("N")[..8] : m.Id, Type = m.Type ?? "CenterBroken", Color = m.Color ?? "White", Side = m.Side ?? "Both", Width = m.Width <= 0 ? 0.16f : m.Width, DashOn = m.DashOn, DashOff = m.DashOff, Offset = m.Offset, StartDist = m.StartDist, EndDist = m.EndDist, Interval = m.Interval, Scale = m.Scale <= 0 ? 1f : m.Scale, Opacity = m.Opacity <= 0 ? 1f : m.Opacity, Worn = m.Worn, Reflective = m.Reflective, Reverse = m.Reverse }).ToList(),
                RoadClass = d.RoadClass ?? "", LaneConfig = d.LaneConfig ?? "", Divided = d.Divided, MedianWidth = Mathf.Clamp(d.MedianWidth, 0f, 12f), MedianBarrier = d.MedianBarrier, Lanes = d.Lanes?.Select(l => new LaneDef { Type = LaneTypes.Contains(l.Type) ? l.Type : "Driving", Width = Mathf.Clamp(l.Width <= 0 ? LaneDefaultWidth(l.Type) : l.Width, 0.8f, 6f), Direction = l.Direction ?? "Forward", SpeedLimit = l.SpeedLimit, Enabled = l.Enabled, ColorHex = l.Color ?? "" }).ToList(), ShoulderLeft = d.ShoulderLeft, ShoulderRight = d.ShoulderRight, CurbWidth = d.CurbWidth, DrainageWidth = d.DrainageWidth, CyclePathWidth = d.CyclePathWidth, BusBayWidth = d.BusBayWidth, NodeWidthScales = d.NodeWidthScales, WornAmount = Mathf.Clamp(d.WornAmount, 0f, 1f), Wetness = Mathf.Clamp(d.Wetness, 0f, 1f), EmbankmentHeight = d.EmbankmentHeight, CutSlope = d.CutSlope <= 0 ? 1.5f : d.CutSlope, FillSlope = d.FillSlope <= 0 ? 2f : d.FillSlope, Roadside = d.Roadside?.Select(e => new RoadsideEntry { Id = string.IsNullOrEmpty(e.Id) ? Guid.NewGuid().ToString("N")[..8] : e.Id, Type = e.Type ?? "GuardrailWBeam", Side = e.Side ?? "Both", Offset = e.Offset, Spacing = e.Spacing, StartDist = e.StartDist, EndDist = e.EndDist, Density = e.Density <= 0 ? 1f : e.Density, Jitter = e.Jitter, RandomScale = e.RandomScale, RandomRotation = e.RandomRotation, HeightOffset = e.HeightOffset, Scale = e.Scale <= 0 ? 1f : e.Scale }).ToList() });
        _currentRoad = _roads.LastOrDefault();
        _connections.Clear();
        foreach (var d in dto.Connections)
            _connections.Add(new RoadConnection { Id = string.IsNullOrEmpty(d.Id) ? Guid.NewGuid().ToString("N")[..8] : d.Id, Type = ConnectionTypes.Contains(d.Type) ? d.Type : "Acceleration", MainRoad = d.MainRoad ?? "", ConnectingRoad = d.ConnectingRoad ?? "", Side = d.Side == "Left" ? "Left" : "Right", StartDistance = d.StartDistance, LaneLength = d.LaneLength <= 0 ? 90f : d.LaneLength, TaperLength = d.TaperLength <= 0 ? 45f : d.TaperLength, MergeAngle = d.MergeAngle, LateralOffset = d.LateralOffset, LaneWidth = d.LaneWidth <= 0 ? 3.5f : d.LaneWidth, GoreWidth = d.GoreWidth <= 0 ? 1.6f : d.GoreWidth, GoreLength = d.GoreLength, MainLaneCount = d.MainLaneCount, RampLaneCount = d.RampLaneCount <= 0 ? 1 : d.RampLaneCount, MergeTargetLane = d.MergeTargetLane, AccelLaneWidth = d.AccelLaneWidth, ShoulderWidth = d.ShoulderWidth, MergeStart = d.MergeStart, MergeEnd = d.MergeEnd, ConnectKind = d.ConnectKind ?? "", PresetName = d.PresetName ?? "", RampWidth = d.RampWidth <= 0 ? 7f : d.RampWidth, RampRadius = d.RampRadius <= 0 ? 120f : d.RampRadius, EntryCurveLength = d.EntryCurveLength, ExitCurveLength = d.ExitCurveLength, RampGradient = d.RampGradient, RampElevation = d.RampElevation, Superelevation = d.Superelevation, SidewalkWidth = d.SidewalkWidth, AccelEnabled = d.AccelEnabled, AccelOffset = d.AccelOffset, ParallelDistance = d.ParallelDistance, GoreEnabled = d.GoreEnabled, ChevronAngle = d.ChevronAngle <= 0 ? 45f : d.ChevronAngle, ChevronSpacing = d.ChevronSpacing <= 0 ? 6f : d.ChevronSpacing, ChevronWidth = d.ChevronWidth <= 0 ? 0.45f : d.ChevronWidth, AutoMarkings = d.AutoMarkings, BridgeMesh = d.BridgeMesh || d.Type == "EndpointBridge", FromRoad = d.FromRoad ?? "", ToRoad = d.ToRoad ?? "", FromNode = d.FromNode, ToNode = d.ToNode, BridgeCornerRadius = d.BridgeCornerRadius <= 0 ? 10f : d.BridgeCornerRadius, LeftFlare = d.LeftFlare, RightFlare = d.RightFlare, LeftWidthAdd = d.LeftWidthAdd, RightWidthAdd = d.RightWidthAdd, BridgeSideMode = string.IsNullOrEmpty(d.BridgeSideMode) ? "Both" : d.BridgeSideMode, CrossingMarkings = d.CrossingMarkings, MultiMesh = d.MultiMesh || d.Type == "MultiPoint", HubRadius = d.HubRadius, Arms = d.Arms?.Select(a => new MultiArm { Road = a.Road ?? "", Node = a.Node, LeftFlare = a.LeftFlare, RightFlare = a.RightFlare, LeftWidthAdd = a.LeftWidthAdd, RightWidthAdd = a.RightWidthAdd, SideMode = string.IsNullOrEmpty(a.SideMode) ? "Both" : a.SideMode }).ToList() ?? new List<MultiArm>() });
        RebuildRoads();
        RebuildConnections();
        _patches.Clear();
        if (dto.Patches != null)
            foreach (var d in dto.Patches)
                _patches.Add(new PatchData { Name = d.Name, Center = V(d.Center), SizeX = d.SizeX, SizeZ = d.SizeZ,
                    RotationY = d.RotationY, Heights = d.Heights != null && d.Heights.Length == 9 ? d.Heights : new float[9],
                    MaterialName = d.MaterialName ?? "Grass", VegetationDensity = d.VegetationDensity, Tessellation = d.Tessellation == 0 ? 20 : d.Tessellation, NoisePower = d.NoisePower, CustomTexture = d.CustomTexture ?? "", TintHex = d.Tint ?? "", TexScale = d.TexScale == 0 ? 1 : d.TexScale, Hidden = d.Hidden, Locked = d.Locked, Layer = NormLayer(d.Layer), GroupId = d.GroupId ?? "" });
        _currentPatch = _patches.LastOrDefault();
        RebuildPatches();
        _prefabs.Clear();
        if (dto.Prefabs != null)
            foreach (var d in dto.Prefabs)
                _prefabs.Add(new PrefabData { Name = d.Name, Type = d.Type ?? "Cross", Center = V(d.Center),
                    RotationY = d.RotationY, ArmLength = d.ArmLength, RoadWidth = d.RoadWidth, Semaphores = d.Semaphores, NodeTerrainSize = d.NodeTerrainSize != null && d.NodeTerrainSize.Length == 4 ? d.NodeTerrainSize : new float[] { 10, 10, 10, 10 }, Surface = d.Surface ?? "Asphalt", CustomTexture = d.CustomTexture ?? "", TintHex = d.Tint ?? "", TexScale = d.TexScale == 0 ? 1 : d.TexScale, IntersectionMarkings = d.IntersectionMarkings, Hidden = d.Hidden, Locked = d.Locked, Layer = NormLayer(d.Layer), GroupId = d.GroupId ?? "" });
        _currentPrefab = _prefabs.LastOrDefault();
        RebuildPrefabs();
        if (dto.AssetDefs != null && dto.AssetDefs.Count > 0)
        {
            _assetDefs.Clear();
            foreach (var d in dto.AssetDefs)
            {
                var def = new AssetDef { Name = d.Name, Category = d.Category, RelPath = d.RelPath, Format = d.Format, Scale = d.Scale, TexturePath = d.TexturePath ?? "", TintHex = d.Tint ?? "", TexScale = d.TexScale == 0 ? 1 : d.TexScale, EntryPoint = d.Entry != null ? V(d.Entry) : Vector3.Zero, ExitPoint = d.Exit != null ? V(d.Exit) : Vector3.Zero, HasEntry = d.Entry != null, HasExit = d.Exit != null, Lod1Name = d.Lod1Name ?? "", Lod2Name = d.Lod2Name ?? "", Lod1Dist = d.Lod1Dist <= 0 ? 120f : d.Lod1Dist, Lod2Dist = d.Lod2Dist <= 0 ? 300f : d.Lod2Dist, PivotOffset = V(d.Pivot), FileHash = d.FileHash ?? "", FileModifiedUtc = d.FileModifiedUtc ?? "", FileSize = d.FileSize };
                if (d.MaterialSlots != null)
                    foreach (var slot in d.MaterialSlots)
                        def.MaterialSlots.Add(new MaterialSlot { Index = slot.Index, TexturePath = slot.TexturePath ?? "", TintHex = slot.Tint ?? "" });
                if (d.Points != null && d.Points.Count > 0)
                {
                    foreach (var pt in d.Points)
                        def.Points.Add(new ConnectionPoint { Name = pt.Name, Kind = pt.Kind, Pos = V(pt.Pos) });
                    SyncFromPoints(def);
                }
                else SyncLegacyPoints(def);
                _assetDefs.Add(def);
            }
        }
        foreach (var pa in _placedAssets) pa.Node?.Free();
        _placedAssets.Clear();
        _selectedAsset = null;
        _batchPlacing = true;
        if (dto.PlacedAssets != null)
            foreach (var d in dto.PlacedAssets)
            {
                var def = _assetDefs.FirstOrDefault(x => x.Name == d.DefName);
                if (def != null)
                {
                    var placed = PlaceAsset(def, V(d.Pos), d.RotY, d.Scale, d.TexturePath ?? "", d.Tint ?? "", d.TexScale);
                    if (placed != null) { placed.Hidden = d.Hidden; placed.Locked = d.Locked; placed.Layer = NormLayer(d.Layer); placed.GroupId = d.GroupId ?? ""; }
                }
            }
        _batchPlacing = false;
        RefreshAssetList();
        foreach (var sign in _signs) sign.Node?.Free();
        _signs.Clear();
        _selectedSign = null;
        foreach (var trigger in _triggers) trigger.Node?.Free();
        _triggers.Clear();
        _selectedTrigger = null;
        if (dto.Triggers != null)
            foreach (var d in dto.Triggers)
            {
                var trigger = new TriggerData { Name = d.Name ?? "Trigger", Type = d.Type ?? "Area", Pos = V(d.Pos), Size = d.Size != null ? V(d.Size) : new Vector3(20, 6, 20), RotY = d.RotY, Hidden = d.Hidden, Locked = d.Locked, Layer = NormLayer(d.Layer), GroupId = d.GroupId ?? "" };
                _triggers.Add(trigger);
                RebuildTrigger(trigger);
            }
        foreach (var w in _waters) w.Node?.Free();
        _waters.Clear();
        _selectedWater = null;
        if (dto.Waters != null)
            foreach (var d in dto.Waters)
            {
                var water = new WaterData { Name = d.Name ?? "Water", Preset = d.Preset ?? "Pond", Pos = V(d.Pos), SizeX = d.SizeX == 0 ? 40 : d.SizeX, SizeZ = d.SizeZ == 0 ? 30 : d.SizeZ, RotY = d.RotY, WaveSpeed = d.WaveSpeed, WaveHeight = d.WaveHeight, Hidden = d.Hidden, Locked = d.Locked, Layer = NormLayer(d.Layer), GroupId = d.GroupId ?? "" };
                _waters.Add(water);
                RebuildWater(water);
            }
        if (dto.Signs != null)
            foreach (var d in dto.Signs)
            {
                var sign = new SignData { Pos = V(d.Pos), RotY = d.RotY, Text = d.Text ?? "Sign", Template = d.Template ?? "", Text2 = d.Text2 ?? "", Size = d.Size <= 0 ? 1f : d.Size, PoleHeight = d.PoleHeight <= 0 ? 3f : d.PoleHeight, TexturePath = d.TexturePath ?? "", TintHex = d.Tint ?? "", TexScale = d.TexScale == 0 ? 1 : d.TexScale, Hidden = d.Hidden, Locked = d.Locked, Layer = NormLayer(d.Layer), GroupId = d.GroupId ?? "" };
                _signs.Add(sign);
                RebuildSign(sign);
            }
        foreach (var crossing in _crossings) crossing.Node?.Free();
        _crossings.Clear();
        _selectedCrossing = null;
        foreach (var d in dto.Crossings)
        {
            var crossing = new CrossingData { Pos = V(d.Pos), RotY = d.RotY, Width = d.Width == 0 ? 7 : d.Width, Length = d.Length == 0 ? 3 : d.Length, Hidden = d.Hidden, Locked = d.Locked, Layer = NormLayer(d.Layer), GroupId = d.GroupId ?? "" };
            _crossings.Add(crossing);
            RebuildCrossing(crossing);
        }
        foreach (var t in _terrains) t.Node?.Free();
        _terrains.Clear();
        _currentTerrain = null;
        foreach (var d in dto.Terrains)
        {
            var terrain = TerrainFromDto(d);
            _terrains.Add(terrain);
            RebuildTerrain(terrain);
        }
        _currentTerrain = _terrains.LastOrDefault();
        RefreshTerrainPanel();
        _vegAreas.Clear();
        foreach (var d in dto.VegAreas)
            _vegAreas.Add(new VegAreaData { Id = string.IsNullOrEmpty(d.Id) ? Guid.NewGuid().ToString("N")[..8] : d.Id, Kind = d.Kind ?? "Tree", Center = V(d.Center), Radius = d.Radius <= 0 ? 12f : d.Radius, Density = d.Density <= 0 ? 1f : d.Density, Species = d.Species ?? "Mix", Seed = d.Seed });
        RebuildVegAreas();
        ClearMultiSelection(silent: true);
        UpdateStreaming(true);
        MarkHierarchyDirty();
    }

    void PushUndo()
    {
        MarkDirty();
        _undo.Add(Snapshot());
        if (_undo.Count > 100) _undo.RemoveAt(0);
        // Cap total undo memory: full-map snapshots of a big city map
        // are megabytes each; 100 of them can OOM a low-end PC.
        long undoBytes = 0;
        foreach (string snap in _undo) undoBytes += snap.Length;
        while (_undo.Count > 5 && undoBytes > 64_000_000)
        {
            undoBytes -= _undo[0].Length;
            _undo.RemoveAt(0);
        }
        _redo.Clear();
    }

    void Undo()
    {
        if (_undo.Count == 0) { SetStatus("Nothing to undo"); return; }
        _redo.Add(Snapshot());
        var s = _undo[^1]; _undo.RemoveAt(_undo.Count - 1);
        Restore(s);
        SetStatus("Undo done");
    }

    void Redo()
    {
        if (_redo.Count == 0) { SetStatus("Nothing to redo"); return; }
        _undo.Add(Snapshot());
        var s = _redo[^1]; _redo.RemoveAt(_redo.Count - 1);
        Restore(s);
        SetStatus("Redo done");
    }

    void SaveMap(string path)
    {
        try
        {
            WriteBdmap(path); // custom .bdmap pack: map + assets + checksum
            File.Copy(path, path + ".bak", true); // 0 loss backup
            MarkClean(path);
            Log("Saved " + path);
            SetStatus("Saved: " + path + " (+ .bak)");
        }
        catch (Exception ex) { SetStatus("Save FAILED: " + ex.Message); }
    }

    void LoadMap(string path)
    {
        try
        {
            PushUndo();
            Restore(ReadBdmapOrJson(path));
            MarkClean(path);
            Log("Loaded " + path);
            SetStatus("Loaded: " + path);
        }
        catch (Exception ex) { SetStatus("Load FAILED: " + ex.Message); }
    }
}
