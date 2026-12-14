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
    static readonly string[] ItemTypes = { "Select", "Road", "Prefab", "Bezier Patch", "Terrain", "Model", "Sign", "Trigger", "Water" };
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
        if (tex == null) // Asphalt = procedural noise shader (tint multiplies)
        {
            var baseCol = new Color(0.11f, 0.11f, 0.13f) * tint / 0.92f;
            var varCol = new Color(0.22f, 0.22f, 0.25f) * tint / 0.92f;
            return NoiseMat(baseCol, varCol, 0.9f, 0.5f);
        }
        return new StandardMaterial3D
        {
            AlbedoTexture = tex, AlbedoColor = tint, Roughness = 0.95f,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
            Uv1Scale = new Vector3(Mathf.Max(1f, width / 8f) * scale, scale, 1f),
            CullMode = BaseMaterial3D.CullModeEnum.Disabled
        };
    }

    Material RoadSurfaceMat(RoadData road) =>
        SurfaceMat(road.Surface, road.CustomTexture, road.TintHex, road.TexScale, road.Width);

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
    }

    Camera3D _camera;
    float _camYaw = -0.7f, _camPitch = -0.55f, _camDist = 60f;
    Vector3 _camTarget = Vector3.Zero;

    Node3D _objectsRoot, _roadsRoot, _patchesRoot, _prefabsRoot;
    MeshInstance3D _selectionBox;
    MeshInstance3D _hoverMarker;
    MeshInstance3D _gridNode;
    public const float PointPickPx = 32f;   // screen-space point pick radius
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
            else if (arg == "--demo-move")
                CallDeferred(nameof(DemoMoveSelect));
            else if (arg == "--demo-texture")
                CallDeferred(nameof(ApplyDemoTexture));
            else if (arg.StartsWith("--export-test="))
                CallDeferred(nameof(ExportGlb), arg["--export-test=".Length..]);
        UpdateCamera();
        ApplyQuality(_quality, false);
        InitMcpBridge();
        UpdateStreaming(true);
        UpdatePerfHud(true);
        SetStatus($"BD Map Editor v{AppVersion} ready. Q:{_quality}, stream:{_streamingMode}" +
                  (_mcpListening ? ", MCP on." : "."));
        if (!OS.GetCmdlineUserArgs().Contains("--self-test"))
            GetTree().CreateTimer(3.0).Timeout += () => CheckForUpdates(false);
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
        var skyMat = new ProceduralSkyMaterial
        {
            SkyTopColor = new Color(0.25f, 0.5f, 0.85f),
            SkyHorizonColor = new Color(0.75f, 0.85f, 0.95f),
            GroundBottomColor = new Color(0.2f, 0.28f, 0.18f),
            GroundHorizonColor = new Color(0.7f, 0.8f, 0.85f),
            SunAngleMax = 25f
        };
        var e = new Environment
        {
            BackgroundMode = Environment.BGMode.Sky,
            Sky = new Sky { SkyMaterial = skyMat },
            AmbientLightSource = Environment.AmbientSource.Sky,
            AmbientLightEnergy = 0.5f,
            ReflectedLightSource = Environment.ReflectionSource.Sky,
            TonemapMode = Environment.ToneMapper.Filmic,
            TonemapExposure = 0.9f,
            SsaoEnabled = true,
            SsaoRadius = 1.2f,
            SsaoIntensity = 1.4f,
            GlowEnabled = true,
            GlowIntensity = 0.35f,
            GlowStrength = 0.7f,
            AdjustmentEnabled = true,
            AdjustmentBrightness = 0.98f,
            AdjustmentContrast = 1.06f,
            AdjustmentSaturation = 1.08f,
            FogEnabled = true,
            FogLightColor = new Color(0.75f, 0.85f, 0.95f),
            FogDensity = 0.0005f
        };
        env.Environment = e;
        _env = e;
        AddChild(env);

        var sun = new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-52, -38, 0),
            ShadowEnabled = true,
            LightEnergy = 1.1f,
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
            Mesh = new PlaneMesh { Size = new Vector2(600, 600), SubdivideWidth = 64, SubdivideDepth = 64 },
            MaterialOverride = NoiseMat(new Color(0.24f, 0.42f, 0.2f), new Color(0.34f, 0.52f, 0.24f), 0.55f, 0.55f),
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
    }

    // Nearest editable point within PointPickPx of the cursor (any zoom).
    bool TryHoverPoint(Vector2 mouse, out Vector3 best)
    {
        var found = Vector3.Zero;
        float bestD = PointPickPx;
        void Consider(Vector3 p)
        {
            float d = ScreenDist(p, mouse);
            if (d < bestD) { bestD = d; found = p; }
        }
        foreach (var r in _roads) foreach (var n in r.Nodes) Consider(n + Vector3.Up * 0.4f);
        foreach (var pf in _prefabs)
        {
            Consider(pf.Center + Vector3.Up * 0.8f);
            foreach (var e in PrefabArmEnds(pf)) Consider(e + Vector3.Up * 0.4f);
        }
        foreach (var pa in _patches) for (int i = 0; i < 9; i++) Consider(PatchPointWorld(pa, i) + Vector3.Up * 0.3f);
        foreach (var a in _placedAssets) Consider(a.Pos + Vector3.Up * 2f);
        foreach (var s in _signs) Consider(s.Pos + Vector3.Up * 3f);
        foreach (var t in _triggers) Consider(t.Pos + Vector3.Up * 4f);
        foreach (var w in _waters) Consider(w.Pos + Vector3.Up * 1f);
        best = found;
        return bestD < PointPickPx;
    }

    void UpdateHover(Vector2 mouse)
    {
        if (_hoverMarker == null) return;
        bool hit = TryHoverPoint(mouse, out var p);
        _hoverMarker.Visible = hit;
        if (hit)
        {
            _hoverMarker.GlobalPosition = p;
            float s = Mathf.Clamp(_camDist / 60f, 0.6f, 2.2f);
            _hoverMarker.Scale = Vector3.One * s;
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

    static ArrayMesh RibbonMesh(List<Vector3> pts, float width, float y, float centerOffset = 0f)
    {
        var verts = new List<Vector3>(); var normals = new List<Vector3>();
        var uvs = new List<Vector2>(); var idx = new List<int>();
        float dist = 0f;
        for (int i = 0; i < pts.Count; i++)
        {
            var dir = (pts[Math.Min(i + 1, pts.Count - 1)] - pts[Math.Max(i - 1, 0)]);
            dir.Y = 0; dir = dir.Length() > 0.001f ? dir.Normalized() : Vector3.Forward;
            var side = new Vector3(-dir.Z, 0, dir.X);
            if (i > 0) dist += pts[i].DistanceTo(pts[i - 1]);
            var c = pts[i] + side * centerOffset;
            verts.Add(c - side * width / 2f + Vector3.Up * y);
            verts.Add(c + side * width / 2f + Vector3.Up * y);
            normals.Add(Vector3.Up); normals.Add(Vector3.Up);
            uvs.Add(new Vector2(0, dist / 10f)); uvs.Add(new Vector2(1, dist / 10f));
            if (i > 0)
            {
                int a = (i - 1) * 2;
                idx.AddRange(new[] { a, a + 2, a + 1, a + 1, a + 2, a + 3 }); // winding up (lit texture)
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
        foreach (var road in _roads) _roadsRoot.AddChild(BuildRoadHolder(road));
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
            holder.AddChild(new MeshInstance3D { Mesh = RibbonMesh(pts, road.Width, 0.05f), MaterialOverride = RoadSurfaceMat(road) });
            BuildRoadMarkings(holder, road, pts);
            BuildRoadSides(holder, road, pts);
        }
        bool active = road == _currentRoad && _itemType == "Road";
        for (int i = 0; i < road.Nodes.Count; i++)
        {
            var node = new MeshInstance3D
            {
                Mesh = new SphereMesh { Radius = active ? 0.75f : 0.55f, Height = active ? 1.5f : 1.1f },
                MaterialOverride = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    AlbedoColor = i == 0 ? new Color(0.2f, 0.9f, 0.3f) : new Color(0.95f, 0.2f, 0.2f),
                    NoDepthTest = true
                },
                Position = road.Nodes[i] + Vector3.Up * 0.4f
            };
            holder.AddChild(node);
        }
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
            : $"{_currentRoad.Name}\nWidth: {_currentRoad.Width:0.0} m\nNodes: {_currentRoad.Nodes.Count}\nLength: {RoadLength(_currentRoad):0} m";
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
    static ArrayMesh SideRibbon(List<Vector3> pts, float innerOff, float outerOff, float innerY, float outerY)
    {
        var verts = new List<Vector3>(); var normals = new List<Vector3>();
        var uvs = new List<Vector2>(); var idx = new List<int>();
        float dist = 0f;
        for (int i = 0; i < pts.Count; i++)
        {
            var dir = pts[Math.Min(i + 1, pts.Count - 1)] - pts[Math.Max(i - 1, 0)];
            dir.Y = 0; dir = dir.Length() > 0.001f ? dir.Normalized() : Vector3.Forward;
            var side = new Vector3(-dir.Z, 0, dir.X);
            if (i > 0) dist += pts[i].DistanceTo(pts[i - 1]);
            verts.Add(pts[i] + side * innerOff + Vector3.Up * innerY);
            verts.Add(pts[i] + side * outerOff + Vector3.Up * outerY);
            normals.Add(Vector3.Up); normals.Add(Vector3.Up);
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
        if (road.Bridge) { BuildBridgeStructure(holder, road, pts); BuildBridgeTypeExtras(holder, road, pts); BuildDivider(holder, road, pts); if (road.Railing) BuildRailing(holder, road, pts); return; }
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
            grass = new StandardMaterial3D
            {
                AlbedoTexture = terrainTex,
                AlbedoColor = ParseTint(road.TerrainTintHex, Colors.White),
                Roughness = 1f,
                TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
                Uv1Scale = new Vector3(Mathf.Max(0.2f, road.TerrainSize / 10f) * ts, ts, 1f),
                CullMode = BaseMaterial3D.CullModeEnum.Disabled
            };
        }
        else
        {
            var tc = string.IsNullOrEmpty(road.TerrainTintHex)
                ? tcol : tcol * ParseTint(road.TerrainTintHex, Colors.White);
            grass = NoiseMat(tc, tc.Lightened(0.3f), 0.25f, 0.55f, 1f);
        }
        var concrete = NoiseMat(new Color(0.5f,0.5f,0.53f), new Color(0.65f,0.65f,0.68f), 0.6f, 0.35f, 0.9f);
        foreach (int sign in new[] { -1, 1 })
        {
            float inner = sign * (half + road.SidewalkWidth);
            float outer = sign * (half + road.SidewalkWidth + road.TerrainSize);
            holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, inner, outer, 0.02f, outerY), MaterialOverride = grass });
            if (road.SidewalkWidth > 0.05f)
                holder.AddChild(new MeshInstance3D
                {
                    Mesh = SideRibbon(pts, sign * half, sign * (half + road.SidewalkWidth), 0.12f, 0.12f),
                    MaterialOverride = concrete
                });
        }
        ScatterVegetation(holder, road, pts);
        BuildDivider(holder, road, pts);
        if (road.Railing) BuildRailing(holder, road, pts);
    }

    void ScatterVegetation(Node3D holder, RoadData road, List<Vector3> pts)
    {
        int count = (int)Mathf.Clamp(RoadLength(road) / 6f * road.VegetationDensity / 50f, 0, VegCapRoad);
        if (count <= 0) return;
        var rng = new Random(1234 + road.Name.GetHashCode());
        var canopyMesh = new SphereMesh { Radius = 1.6f, Height = 3.2f, RadialSegments = 24, Rings = 12 };
        var canopy = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, Mesh = canopyMesh };
        var canopy2 = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, Mesh = canopyMesh };
        var canopy3 = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, Mesh = canopyMesh };
        var trunk = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = new CylinderMesh { TopRadius = 0.14f, BottomRadius = 0.3f, Height = 2.6f, RadialSegments = 10 } };
        canopy.InstanceCount = count; canopy2.InstanceCount = count; canopy3.InstanceCount = count; trunk.InstanceCount = count;
        for (int i = 0; i < count; i++)
        {
            int idx = rng.Next(pts.Count);
            var dir = pts[Math.Min(idx + 1, pts.Count - 1)] - pts[Math.Max(idx - 1, 0)];
            dir.Y = 0; dir = dir.Length() > 0.001f ? dir.Normalized() : Vector3.Forward;
            var side = new Vector3(-dir.Z, 0, dir.X);
            int sign = rng.Next(2) == 0 ? -1 : 1;
            float off = road.Width / 2f + road.SidewalkWidth + 2f + (float)rng.NextDouble() * Mathf.Max(1f, road.TerrainSize - 3f);
            float outerY = road.TerrainProfile switch { "Hill" => 3.5f, "Down" => -2.5f, "Embankment" => -1.8f, _ => 0f };
            float y = outerY * Mathf.Clamp((off - road.Width / 2f) / Mathf.Max(1f, road.TerrainSize), 0f, 1f);
            var pos = pts[idx] + side * sign * off + Vector3.Up * y;
            float sc = 0.8f + (float)rng.NextDouble() * 0.7f;
            float hue = 0.85f + (float)rng.NextDouble() * 0.35f;
            var leaf = new Color(0.16f * hue, 0.46f * hue, 0.18f * hue);
            canopy.SetInstanceTransform(i, new Transform3D(Basis.FromScale(new Vector3(sc, sc * 0.92f, sc)), pos + Vector3.Up * (2.6f + 1.3f * sc)));
            canopy.SetInstanceColor(i, leaf);
            canopy2.SetInstanceTransform(i, new Transform3D(Basis.FromScale(Vector3.One * sc * 0.68f),
                pos + new Vector3(1.05f * sc, 2.6f + 0.85f * sc, 0.4f * sc)));
            canopy2.SetInstanceColor(i, leaf.Lightened(0.12f));
            canopy3.SetInstanceTransform(i, new Transform3D(Basis.FromScale(Vector3.One * sc * 0.6f),
                pos + new Vector3(-1.0f * sc, 2.6f + 0.95f * sc, -0.35f * sc)));
            canopy3.SetInstanceColor(i, leaf.Darkened(0.1f));
            trunk.SetInstanceTransform(i, new Transform3D(Basis.FromScale(Vector3.One * sc), pos + Vector3.Up * 1.3f * sc));
        }
        // Correct culling AABB over the whole road, else Godot culls the
        // whole MultiMesh when its origin leaves the frustum (v2.16).
        var vegAabb = RoadAabb(pts, road.TerrainSize + road.Width);
        foreach (var mm in new[] { canopy, canopy2, canopy3 })
            holder.AddChild(new MultiMeshInstance3D { Multimesh = mm, MaterialOverride = VegMat(), CustomAabb = vegAabb });
        holder.AddChild(new MultiMeshInstance3D { Multimesh = trunk, CustomAabb = vegAabb, MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.35f, 0.23f, 0.14f), Roughness = 1f } });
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
        TerrainTexScale = r.TerrainTexScale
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
            var holder = new Node3D { Name = patch.Name };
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
                        idx.AddRange(new[] { a, a + 1, a + tess + 1, a + 1, a + tess + 2, a + tess + 1 });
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
            var col = patch.MaterialName switch
            {
                "Soil" => new Color(0.45f, 0.32f, 0.2f),
                "Concrete" => new Color(0.55f, 0.55f, 0.58f),
                "Sand" => new Color(0.85f, 0.75f, 0.5f),
                _ => new Color(0.3f, 0.55f, 0.25f)
            };
            Material patchMat;
            var patchTex = LoadUserTexture(patch.CustomTexture);
            if (patchTex != null)
            {
                float ps = patch.TexScale > 0 ? patch.TexScale : 1f;
                patchMat = new StandardMaterial3D
                {
                    AlbedoTexture = patchTex,
                    AlbedoColor = ParseTint(patch.TintHex, Colors.White),
                    Roughness = 1f,
                    TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
                    Uv1Scale = new Vector3(ps, ps, 1f),
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled
                };
            }
            else
            {
                var pc = string.IsNullOrEmpty(patch.TintHex)
                    ? col : col * ParseTint(patch.TintHex, Colors.White);
                patchMat = NoiseMat(pc, pc.Lightened(0.25f), 0.3f, 0.5f, 1f);
            }
            holder.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = patchMat });
            // vegetation on patch
            int count = (int)Mathf.Clamp(patch.SizeX * patch.SizeZ / 60f * patch.VegetationDensity / 50f, 0, VegCapPatch);
            if (count > 0 && patch.MaterialName == "Grass")
            {
                var rng = new Random(777 + patch.Name.GetHashCode());
                var canopy = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = new SphereMesh { Radius = 1.4f, Height = 2.8f } };
                canopy.InstanceCount = count;
                for (int i = 0; i < count; i++)
                {
                    float u = (float)rng.NextDouble(), v = (float)rng.NextDouble();
                    var local = new Vector3(-patch.SizeX / 2f + u * patch.SizeX,
                        PatchHeight(patch, u, v) + 2.4f, -patch.SizeZ / 2f + v * patch.SizeZ);
                    float sc = 0.8f + (float)rng.NextDouble() * 0.7f;
                    canopy.SetInstanceTransform(i, new Transform3D(Basis.FromScale(Vector3.One * sc), patch.Center + basis * local));
                }
                holder.AddChild(new MultiMeshInstance3D { Multimesh = canopy, MaterialOverride = VegMat(),
                    CustomAabb = new Aabb(patch.Center - new Vector3(patch.SizeX, 5, patch.SizeZ),
                                          new Vector3(patch.SizeX * 2, 20, patch.SizeZ * 2)) });
            }
            // control points (visible in patch mode or for current patch)
            if (_itemType == "Bezier Patch" || patch == _currentPatch)
                for (int i = 0; i < 9; i++)
                    holder.AddChild(new MeshInstance3D
                    {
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

    List<Vector3> PrefabArmEnds(PrefabData pf)
    {
        var ends = new List<Vector3>();
        foreach (float a in PrefabAngles(pf.Type))
        {
            float rad = Mathf.DegToRad(a + pf.RotationY);
            ends.Add(pf.Center + new Vector3(Mathf.Sin(rad), 0, Mathf.Cos(rad)) * pf.ArmLength);
        }
        return ends;
    }

    void RebuildPrefabs()
    {
        if (_prefabsRoot == null) return;
        foreach (var c in _prefabsRoot.GetChildren()) { _prefabsRoot.RemoveChild(c); c.Free(); }
        var marking = new StandardMaterial3D { AlbedoColor = new Color(0.95f,0.95f,0.9f), CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        var grass = NoiseMat(new Color(0.2f,0.4f,0.17f), new Color(0.38f,0.6f,0.24f), 0.25f, 0.55f, 1f);
        foreach (var pf in _prefabs)
        {
            var holder = new Node3D { Name = pf.Name };
            _prefabsRoot.AddChild(holder);
            var pfAsphalt = SurfaceMat(pf.Surface, pf.CustomTexture, pf.TintHex, pf.TexScale, pf.RoadWidth);
            var ends = PrefabArmEnds(pf);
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
            else
            {
                // center pfAsphalt pad
                holder.AddChild(new MeshInstance3D
                {
                    Mesh = new BoxMesh { Size = new Vector3(pf.RoadWidth * 1.15f, 0.1f, pf.RoadWidth * 1.15f) },
                    MaterialOverride = pfAsphalt, Position = pf.Center + Vector3.Up * 0.05f,
                    RotationDegrees = new Vector3(0, pf.RotationY, 0)
                });
            }
            foreach (var end in ends)
            {
                var pts = new List<Vector3> { pf.Center, end };
                holder.AddChild(new MeshInstance3D { Mesh = RibbonMesh(pts, pf.RoadWidth, 0.055f), MaterialOverride = pfAsphalt });
                var dir = (end - pf.Center).Normalized();
                var side = new Vector3(-dir.Z, 0, dir.X);
                holder.AddChild(new MeshInstance3D { Mesh = RibbonMesh(pts, 0.18f, 0.075f, -(pf.RoadWidth/2f-0.35f)), MaterialOverride = marking });
                holder.AddChild(new MeshInstance3D { Mesh = RibbonMesh(pts, 0.18f, 0.075f, pf.RoadWidth/2f-0.35f), MaterialOverride = marking });
                // lane direction arrow (green cone flat)
                holder.AddChild(new MeshInstance3D
                {
                    Mesh = new CylinderMesh { TopRadius = 0f, BottomRadius = 0.9f, Height = 2.4f },
                    MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(0.25f,0.9f,0.35f), NoDepthTest = true },
                    Position = pf.Center + dir * (pf.ArmLength * 0.55f) + side * (pf.RoadWidth * 0.22f) + Vector3.Up * 0.5f,
                    RotationDegrees = new Vector3(90, Mathf.RadToDeg(Mathf.Atan2(dir.X, dir.Z)), 0)
                });
                // connection node
                holder.AddChild(new MeshInstance3D
                {
                    Mesh = new SphereMesh { Radius = 0.8f, Height = 1.6f },
                    MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(0.95f,0.2f,0.2f), NoDepthTest = true },
                    Position = end + Vector3.Up * 0.4f
                });
            }
            BuildPrefabNodeTerrain(holder, pf, grass);
            if (pf.Semaphores) BuildSemaphores(holder, pf);
            // center handle
            holder.AddChild(new MeshInstance3D
            {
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
        var angles = PrefabAngles(pf.Type);
        for (int i = 0; i < angles.Length; i++)
        {
            float size = i < pf.NodeTerrainSize.Length ? pf.NodeTerrainSize[i] : 10f;
            if (size <= 0.1f) continue;
            float rad = Mathf.DegToRad(angles[i] + pf.RotationY);
            var dir = new Vector3(Mathf.Sin(rad), 0, Mathf.Cos(rad));
            var pts = new List<Vector3>
            {
                pf.Center + dir * (pf.RoadWidth * 0.8f),
                pf.Center + dir * pf.ArmLength
            };
            float half = pf.RoadWidth / 2f;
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
        foreach (float a in PrefabAngles(pf.Type))
        {
            float rad = Mathf.DegToRad(a + pf.RotationY);
            var dir = new Vector3(Mathf.Sin(rad), 0, Mathf.Cos(rad));
            var side = new Vector3(-dir.Z, 0, dir.X);
            var basePos = pf.Center + dir * (pf.ArmLength - 2f) + side * (pf.RoadWidth / 2f + 1f);
            holder.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.09f, BottomRadius = 0.09f, Height = 4.2f },
                Position = basePos + Vector3.Up * 2.1f, MaterialOverride = steel
            });
            var head = new Node3D { Position = basePos + Vector3.Up * 4.4f, RotationDegrees = new Vector3(0, a + pf.RotationY + 180, 0) };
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
        var concrete = NoiseMat(new Color(0.5f,0.5f,0.53f), new Color(0.65f,0.65f,0.68f), 0.6f, 0.35f, 0.9f);
        // deck girders (vertical sides under deck edge)
        foreach (int sign in new[] { -1, 1 })
            holder.AddChild(new MeshInstance3D
            {
                Mesh = SideRibbon(pts, sign * half, sign * half, -1.1f, 0.02f),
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
                    var pos = pt + side * sign * (half - 1.2f);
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
            "WASD Fly | RMB Orbit | Wheel Zoom | Del | Ctrl+S/Z/Y | Esc",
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
        BuildQuickTools(root);
        BuildBridgeWizard(root);
        BuildUpdater(root);
        CollectPropertyGroups();
        BuildTextureUi(root);
        InitEditorExtras();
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
    void UpdateCamera()
    {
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
        TickStreamingAndPerf(delta);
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
            _camTarget += move.Normalized() * (float)delta * _camDist * 0.7f;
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
                    else EndDrag();
                    break;
            }
        }
        else if (@event is InputEventMouseMotion mm)
        {
            if (_orbiting)
            {
                _camYaw -= mm.Relative.X * 0.006f;
                _camPitch = Mathf.Clamp(_camPitch - mm.Relative.Y * 0.006f, -1.45f, -0.05f);
                UpdateCamera();
            }
            else if (_panning)
            {
                _camTarget += (-_camera.GlobalTransform.Basis.X * mm.Relative.X
                    + _camera.GlobalTransform.Basis.Y * mm.Relative.Y) * _camDist * 0.0016f;
                UpdateCamera();
            }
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
            }
            UpdateStatusCoords(mm.Position);
        }
        else if (@event is InputEventKey k && k.Pressed && !k.Echo)
        {
            if (k.Keycode == Key.Escape)
            {
                if (_measureMode) ToggleMeasure();
                else if (!CancelDrag()) DeselectAll();
            }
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
            if (_selected != null)
            {
                _dragging = true;
                _dragStartMouse = mouse;
                _dragStartTransform = _selected.GlobalTransform;
                _dragPlaneY = _selected.GlobalPosition.Y;
                _toolDragRestore = () => { if (IsInstanceValid(_selected)) _selected.GlobalTransform = _dragStartTransform; };
                PushUndo();
            }
            else { DetachGizmo(); ClearSelections(); }
            return;
        }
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
            foreach (var other in _roads.Where(r => r != _currentRoad))
                foreach (var n in other.Nodes)
                    if (p.DistanceTo(n) < 7f) { p = n; SetStatus($"Road connected to {other.Name} node!"); }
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
        Select(hit.Count > 0 && hit["collider"].AsGodotObject() is StaticBody3D body ? body : null);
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
        if (_selected == null) return;
        PushUndo();
        SetStatus("Deleted " + _selected.Name + " (Ctrl+Z undo)");
        _selected.QueueFree();
        Select(null);
    }

    void DuplicateSelected()
    {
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
    }
    public class CrossingDto
    {
        public float[] Pos { get; set; } public float RotY { get; set; }
        public float Width { get; set; } = 7f; public float Length { get; set; } = 3f;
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
    }
    public class PrefabDto
    {
        public string Name { get; set; } public string Type { get; set; } public float[] Center { get; set; }
        public float RotationY { get; set; } public float ArmLength { get; set; } public float RoadWidth { get; set; } public bool Semaphores { get; set; } public float[] NodeTerrainSize { get; set; }
        public string Surface { get; set; } = "Asphalt";
        public string CustomTexture { get; set; } public string Tint { get; set; }
        public float TexScale { get; set; } = 1f;
    }
    public class PointDto
    {
        public string Name { get; set; } public string Kind { get; set; } public float[] Pos { get; set; }
    }
    public class AssetDefDto
    {
        public string Name { get; set; } public string Category { get; set; }
        public string RelPath { get; set; } public string Format { get; set; } public float Scale { get; set; }
        public float[] Entry { get; set; } public float[] Exit { get; set; }
        public List<PointDto> Points { get; set; } = new();
        public string TexturePath { get; set; } public string Tint { get; set; }
        public float TexScale { get; set; } = 1f;
    }
    public class PlacedAssetDto
    {
        public string DefName { get; set; } public float[] Pos { get; set; }
        public float RotY { get; set; } public float Scale { get; set; }
        public string TexturePath { get; set; } public string Tint { get; set; }
        public float TexScale { get; set; }
    }
    public class TriggerDto
    {
        public string Name { get; set; } public string Type { get; set; }
        public float[] Pos { get; set; } public float[] Size { get; set; } public float RotY { get; set; }
    }
    public class SignDto
    {
        public float[] Pos { get; set; } public float RotY { get; set; } public string Text { get; set; }
        public string TexturePath { get; set; } public string Tint { get; set; }
        public float TexScale { get; set; } = 1f;
    }
    public class WaterDto
    {
        public string Name { get; set; } public string Preset { get; set; }
        public float[] Pos { get; set; } public float SizeX { get; set; } public float SizeZ { get; set; }
        public float RotY { get; set; } public float WaveSpeed { get; set; } public float WaveHeight { get; set; }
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
                BoxSize = V((Vector3)o.GetMeta("box_size")), Color = new[] { c.R, c.G, c.B }
            });
        }
        foreach (var r in _roads)
            dto.Roads.Add(new RoadDto { Name = r.Name, Width = r.Width, Nodes = r.Nodes.Select(V).ToList(), TerrainSize = r.TerrainSize, TerrainProfile = r.TerrainProfile, TerrainMaterial = r.TerrainMaterial, SidewalkWidth = r.SidewalkWidth, VegetationDensity = r.VegetationDensity, Railing = r.Railing, Bridge = r.Bridge, BridgeHeight = r.BridgeHeight, BridgeType = r.BridgeType, RailingType = r.RailingType, DividerType = r.DividerType, Surface = r.Surface, CustomTexture = r.CustomTexture, Tint = r.TintHex, TexScale = r.TexScale, TerrainTexture = r.TerrainTexture, TerrainTint = r.TerrainTintHex, TerrainTexScale = r.TerrainTexScale, SideObjectName = r.SideObjectName, SideSpacing = r.SideSpacing, SideOffset = r.SideOffset, SideScale = r.SideScale, SideRotation = r.SideRotation, SideMode = r.SideMode, SideFaceRoad = r.SideFaceRoad, SideJitter = r.SideJitter, Flags = r.Flags, ViewDistance = r.ViewDistance, MarkCenter = r.MarkCenter, MarkCenterColor = r.MarkCenterColor, MarkEdge = r.MarkEdge, MarkEdgeColor = r.MarkEdgeColor, MarkLanes = r.MarkLanes, MarkArrows = r.MarkArrows, MarkArrowInterval = r.MarkArrowInterval, MarkStopLine = r.MarkStopLine });
        foreach (var pa in _patches)
            dto.Patches.Add(new PatchDto { Name = pa.Name, Center = V(pa.Center), SizeX = pa.SizeX, SizeZ = pa.SizeZ,
                RotationY = pa.RotationY, Heights = pa.Heights, MaterialName = pa.MaterialName, VegetationDensity = pa.VegetationDensity, Tessellation = pa.Tessellation, NoisePower = pa.NoisePower, CustomTexture = pa.CustomTexture, Tint = pa.TintHex, TexScale = pa.TexScale });
        foreach (var pf in _prefabs)
            dto.Prefabs.Add(new PrefabDto { Name = pf.Name, Type = pf.Type, Center = V(pf.Center),
                RotationY = pf.RotationY, ArmLength = pf.ArmLength, RoadWidth = pf.RoadWidth, Semaphores = pf.Semaphores, NodeTerrainSize = pf.NodeTerrainSize, Surface = pf.Surface, CustomTexture = pf.CustomTexture, Tint = pf.TintHex, TexScale = pf.TexScale });
        foreach (var d in _assetDefs)
        {
            var ad = new AssetDefDto { Name = d.Name, Category = d.Category, RelPath = d.RelPath, Format = d.Format, Scale = d.Scale, TexturePath = d.TexturePath, Tint = d.TintHex, TexScale = d.TexScale, Entry = d.HasEntry ? V(d.EntryPoint) : null, Exit = d.HasExit ? V(d.ExitPoint) : null };
            foreach (var pt in d.Points)
                ad.Points.Add(new PointDto { Name = pt.Name, Kind = pt.Kind, Pos = V(pt.Pos) });
            dto.AssetDefs.Add(ad);
        }
        foreach (var pa in _placedAssets)
            dto.PlacedAssets.Add(new PlacedAssetDto { DefName = pa.DefName, Pos = V(pa.Pos), RotY = pa.RotY, Scale = pa.Scale, TexturePath = pa.TexturePath, Tint = pa.TintHex, TexScale = pa.TexScale });
        foreach (var sign in _signs)
            dto.Signs.Add(new SignDto { Pos = V(sign.Pos), RotY = sign.RotY, Text = sign.Text, TexturePath = sign.TexturePath, Tint = sign.TintHex, TexScale = sign.TexScale });
        foreach (var w in _waters)
            dto.Waters.Add(new WaterDto { Name = w.Name, Preset = w.Preset, Pos = V(w.Pos), SizeX = w.SizeX, SizeZ = w.SizeZ, RotY = w.RotY, WaveSpeed = w.WaveSpeed, WaveHeight = w.WaveHeight });
        foreach (var trigger in _triggers)
            dto.Triggers.Add(new TriggerDto { Name = trigger.Name, Type = trigger.Type, Pos = V(trigger.Pos), Size = V(trigger.Size), RotY = trigger.RotY });
        foreach (var crossing in _crossings)
            dto.Crossings.Add(new CrossingDto { Pos = V(crossing.Pos), RotY = crossing.RotY, Width = crossing.Width, Length = crossing.Length });
        return JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true });
    }

    void Restore(string json)
    {
        var dto = JsonSerializer.Deserialize<MapDto>(json);
        if (dto == null) return;
        dto.Objects ??= new(); dto.Roads ??= new(); dto.Patches ??= new();
        dto.Prefabs ??= new(); dto.AssetDefs ??= new(); dto.PlacedAssets ??= new();
        dto.Signs ??= new(); dto.Triggers ??= new(); dto.Waters ??= new(); dto.Crossings ??= new();
        DetachGizmo();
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
        }
        _roads.Clear();
        foreach (var d in dto.Roads)
            _roads.Add(new RoadData { Name = d.Name, Width = d.Width, Nodes = (d.Nodes ?? new()).Select(V).ToList(), TerrainSize = d.TerrainSize, TerrainProfile = d.TerrainProfile ?? "Plain", SidewalkWidth = d.SidewalkWidth, VegetationDensity = d.VegetationDensity, Railing = d.Railing, Bridge = d.Bridge, BridgeHeight = d.BridgeHeight, BridgeType = d.BridgeType ?? "Beam", RailingType = d.RailingType ?? "W-Beam", DividerType = d.DividerType ?? "None", Surface = d.Surface ?? "Asphalt", CustomTexture = d.CustomTexture ?? "", TintHex = d.Tint ?? "", TexScale = d.TexScale == 0 ? 1 : d.TexScale, TerrainTexture = d.TerrainTexture ?? "", TerrainTintHex = d.TerrainTint ?? "", TerrainTexScale = d.TerrainTexScale == 0 ? 1 : d.TerrainTexScale, TerrainMaterial = d.TerrainMaterial ?? "Grass", SideObjectName = d.SideObjectName ?? "", SideSpacing = d.SideSpacing == 0 ? 25 : d.SideSpacing, SideOffset = d.SideOffset, SideScale = d.SideScale == 0 ? 1 : d.SideScale, SideRotation = d.SideRotation, SideMode = d.SideMode ?? "Both", SideFaceRoad = d.SideFaceRoad, SideJitter = d.SideJitter, Flags = d.Flags ?? "", ViewDistance = d.ViewDistance == 0 ? 800 : d.ViewDistance, MarkCenter = d.MarkCenter ?? "Solid", MarkCenterColor = d.MarkCenterColor ?? "Yellow", MarkEdge = d.MarkEdge, MarkEdgeColor = d.MarkEdgeColor ?? "White", MarkLanes = d.MarkLanes, MarkArrows = d.MarkArrows ?? "None", MarkArrowInterval = d.MarkArrowInterval == 0 ? 50 : d.MarkArrowInterval, MarkStopLine = d.MarkStopLine });
        _currentRoad = _roads.LastOrDefault();
        RebuildRoads();
        _patches.Clear();
        if (dto.Patches != null)
            foreach (var d in dto.Patches)
                _patches.Add(new PatchData { Name = d.Name, Center = V(d.Center), SizeX = d.SizeX, SizeZ = d.SizeZ,
                    RotationY = d.RotationY, Heights = d.Heights != null && d.Heights.Length == 9 ? d.Heights : new float[9],
                    MaterialName = d.MaterialName ?? "Grass", VegetationDensity = d.VegetationDensity, Tessellation = d.Tessellation == 0 ? 20 : d.Tessellation, NoisePower = d.NoisePower, CustomTexture = d.CustomTexture ?? "", TintHex = d.Tint ?? "", TexScale = d.TexScale == 0 ? 1 : d.TexScale });
        _currentPatch = _patches.LastOrDefault();
        RebuildPatches();
        _prefabs.Clear();
        if (dto.Prefabs != null)
            foreach (var d in dto.Prefabs)
                _prefabs.Add(new PrefabData { Name = d.Name, Type = d.Type ?? "Cross", Center = V(d.Center),
                    RotationY = d.RotationY, ArmLength = d.ArmLength, RoadWidth = d.RoadWidth, Semaphores = d.Semaphores, NodeTerrainSize = d.NodeTerrainSize != null && d.NodeTerrainSize.Length == 4 ? d.NodeTerrainSize : new float[] { 10, 10, 10, 10 }, Surface = d.Surface ?? "Asphalt", CustomTexture = d.CustomTexture ?? "", TintHex = d.Tint ?? "", TexScale = d.TexScale == 0 ? 1 : d.TexScale });
        _currentPrefab = _prefabs.LastOrDefault();
        RebuildPrefabs();
        if (dto.AssetDefs != null && dto.AssetDefs.Count > 0)
        {
            _assetDefs.Clear();
            foreach (var d in dto.AssetDefs)
            {
                var def = new AssetDef { Name = d.Name, Category = d.Category, RelPath = d.RelPath, Format = d.Format, Scale = d.Scale, TexturePath = d.TexturePath ?? "", TintHex = d.Tint ?? "", TexScale = d.TexScale == 0 ? 1 : d.TexScale, EntryPoint = d.Entry != null ? V(d.Entry) : Vector3.Zero, ExitPoint = d.Exit != null ? V(d.Exit) : Vector3.Zero, HasEntry = d.Entry != null, HasExit = d.Exit != null };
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
                if (def != null) PlaceAsset(def, V(d.Pos), d.RotY, d.Scale, d.TexturePath ?? "", d.Tint ?? "", d.TexScale);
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
                var trigger = new TriggerData { Name = d.Name ?? "Trigger", Type = d.Type ?? "Area", Pos = V(d.Pos), Size = d.Size != null ? V(d.Size) : new Vector3(20, 6, 20), RotY = d.RotY };
                _triggers.Add(trigger);
                RebuildTrigger(trigger);
            }
        foreach (var w in _waters) w.Node?.Free();
        _waters.Clear();
        _selectedWater = null;
        if (dto.Waters != null)
            foreach (var d in dto.Waters)
            {
                var water = new WaterData { Name = d.Name ?? "Water", Preset = d.Preset ?? "Pond", Pos = V(d.Pos), SizeX = d.SizeX == 0 ? 40 : d.SizeX, SizeZ = d.SizeZ == 0 ? 30 : d.SizeZ, RotY = d.RotY, WaveSpeed = d.WaveSpeed, WaveHeight = d.WaveHeight };
                _waters.Add(water);
                RebuildWater(water);
            }
        if (dto.Signs != null)
            foreach (var d in dto.Signs)
            {
                var sign = new SignData { Pos = V(d.Pos), RotY = d.RotY, Text = d.Text ?? "Sign", TexturePath = d.TexturePath ?? "", TintHex = d.Tint ?? "", TexScale = d.TexScale == 0 ? 1 : d.TexScale };
                _signs.Add(sign);
                RebuildSign(sign);
            }
        foreach (var crossing in _crossings) crossing.Node?.Free();
        _crossings.Clear();
        _selectedCrossing = null;
        foreach (var d in dto.Crossings)
        {
            var crossing = new CrossingData { Pos = V(d.Pos), RotY = d.RotY, Width = d.Width == 0 ? 7 : d.Width, Length = d.Length == 0 ? 3 : d.Length };
            _crossings.Add(crossing);
            RebuildCrossing(crossing);
        }
        UpdateStreaming(true);
    }

    void PushUndo()
    {
        MarkDirty();
        _undo.Add(Snapshot());
        if (_undo.Count > 100) _undo.RemoveAt(0);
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
