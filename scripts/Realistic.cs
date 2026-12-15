using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// Realistic graphics overhaul (v2.17.0):
//  A terrain shader blend + road-edge dirt + grass scatter
//  B BD tree species (Vegetation.cs)
//  C PBR material library + asphalt/concrete shaders, worn markings
//  D depth-based water (shaders/water.gdshader)
//  E natural sky/sun/ACES/SSAO/SSIL/fog + quality presets
//  F new BD default props + drainage / electric poles with wires
//  G viewport modes Realistic / Editing / Debug (F5/F6/F7)
//  H natural exposure / grading, low glow
// Streaming stays data-safe: only holder visibility toggles.
public partial class Main
{
    // ------------------------------------------------ material library
    // Reusable PBR preset: albedo/normal/roughness/AO/metallic slots,
    // tiling + tint. Custom textures pick up sidecars automatically:
    // "foo.png" + "foo_normal.png" + "foo_rough.png" in textures_user.
    public class MaterialPreset
    {
        public string Name = "";
        public Color Albedo = Colors.White;
        public string AlbedoTex = "", NormalTex = "", RoughTex = "", AoTex = "";
        public float Metallic, Roughness = 0.9f, Tiling = 1f, NormalScale = 1f;
        public Color Tint = Colors.White;
    }

    public static readonly Dictionary<string, MaterialPreset> MaterialLibrary = new()
    {
        ["Asphalt"] = new() { Name = "Asphalt", Roughness = 0.93f },
        ["Concrete"] = new() { Name = "Concrete", Roughness = 0.9f },
        ["Brick"] = new() { Name = "Brick", Albedo = new Color(0.55f, 0.32f, 0.24f), Roughness = 0.95f },
        ["Tin"] = new() { Name = "Tin", Albedo = new Color(0.58f, 0.6f, 0.62f), Metallic = 0.55f, Roughness = 0.5f },
        ["Steel"] = new() { Name = "Steel", Albedo = new Color(0.42f, 0.46f, 0.5f), Metallic = 0.75f, Roughness = 0.42f },
        ["Wood"] = new() { Name = "Wood", Albedo = new Color(0.46f, 0.34f, 0.22f), Roughness = 0.92f },
        ["Soil"] = new() { Name = "Soil", Albedo = new Color(0.38f, 0.29f, 0.19f), Roughness = 0.97f },
        ["Grass"] = new() { Name = "Grass", Albedo = new Color(0.25f, 0.39f, 0.18f), Roughness = 0.95f },
    };

    // PBR material from preset + optional custom albedo texture with
    // automatic _normal / _rough / _ao sidecar maps.
    Material PbrMat(MaterialPreset preset, string customTex, Color tint,
        float tiling, float widthForUv = 8f, Texture2D directTex = null)
    {
        var mat = new StandardMaterial3D
        {
            AlbedoColor = preset.Albedo * tint,
            Metallic = preset.Metallic,
            Roughness = preset.Roughness,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
            Uv1Scale = new Vector3(Mathf.Max(1f, widthForUv / 8f) * tiling, tiling, 1f),
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
        Texture2D tex = directTex ?? (string.IsNullOrEmpty(customTex)
            ? null : LoadUserTexture(customTex));
        if (tex != null)
        {
            mat.AlbedoTexture = tex;
            mat.AlbedoColor = tint;
            string stem = customTex ?? "";
            int dot = stem.LastIndexOf('.');
            if (dot > 0) stem = stem[..dot];
            var nrm = LoadUserTexture(stem + "_normal.png")
                      ?? LoadUserTexture(stem + "_normal.jpg");
            if (nrm != null)
            {
                mat.NormalEnabled = true;
                mat.NormalTexture = nrm;
                mat.NormalScale = preset.NormalScale;
            }
            var rgh = LoadUserTexture(stem + "_rough.png")
                      ?? LoadUserTexture(stem + "_rough.jpg");
            if (rgh != null)
            {
                mat.RoughnessTexture = rgh;
                mat.RoughnessTextureChannel =
                    BaseMaterial3D.TextureChannel.Red;
            }
            var ao = LoadUserTexture(stem + "_ao.png")
                     ?? LoadUserTexture(stem + "_ao.jpg");
            if (ao != null)
            {
                mat.AOEnabled = true;
                mat.AOTexture = ao;
            }
        }
        if (_wetRoad > 0.01f) // monsoon wet: darken + smooth
        {
            mat.AlbedoColor *= 1f - 0.35f * _wetRoad;
            mat.Roughness = Mathf.Max(0.18f,
                mat.Roughness - 0.45f * _wetRoad);
        }
        return mat;
    }

    static ShaderMaterial ShaderMat(string path,
        params (string Name, Variant Value)[] parameters)
    {
        var m = new ShaderMaterial { Shader = GD.Load<Shader>(path) };
        foreach (var (name, value) in parameters)
            m.SetShaderParameter(name, value);
        return m;
    }

    // Natural terrain material per TerrainMaterial name (Grass gets the
    // full multi-layer blend; Soil/Sand/Concrete shift the palette).
    Material TerrainMat(string materialName, string tintHex)
    {
        var tint = ParseTint(tintHex, Colors.White);
        return materialName switch
        {
            "Soil" => ShaderMat("res://shaders/terrain.gdshader",
                ("grass_color", new Color(0.36f, 0.32f, 0.2f)),
                ("dry_color", new Color(0.5f, 0.42f, 0.27f)),
                ("soil_color", new Color(0.38f, 0.28f, 0.18f)),
                ("dry_amount", 0.55f), ("soil_amount", 0.6f), ("tint", tint)),
            "Sand" => ShaderMat("res://shaders/terrain.gdshader",
                ("grass_color", new Color(0.55f, 0.5f, 0.34f)),
                ("dry_color", new Color(0.66f, 0.58f, 0.4f)),
                ("soil_color", new Color(0.52f, 0.42f, 0.29f)),
                ("dirt_color", new Color(0.7f, 0.62f, 0.45f)),
                ("dry_amount", 0.7f), ("soil_amount", 0.35f),
                ("mud_amount", 0.05f), ("tint", tint)),
            "Concrete" => ConcreteMat(tint),
            _ => ShaderMat("res://shaders/terrain.gdshader", ("tint", tint)),
        };
    }

    Material ConcreteMat(Color tint) => ShaderMat(
        "res://shaders/concrete.gdshader", ("tint", tint), ("wet", _wetRoad));

    Material AsphaltMat(Color tint) => ShaderMat(
        "res://shaders/asphalt.gdshader", ("tint", tint), ("wet", _wetRoad));

    // ------------------------------------------------ environment / sky
    void SetupRealisticEnvironment(Godot.Environment e)
    {
        var skyShader = GD.Load<Shader>("res://shaders/sky.gdshader");
        if (skyShader != null)
            e.Sky = new Sky { SkyMaterial = new ShaderMaterial { Shader = skyShader } };
        e.BackgroundMode = Godot.Environment.BGMode.Sky;
        e.AmbientLightSource = Godot.Environment.AmbientSource.Sky;
        e.AmbientLightEnergy = 0.32f; // anti-cartoon: less flat ambient, sun/shadow contrast
        e.ReflectedLightSource = Godot.Environment.ReflectionSource.Sky;
        e.TonemapMode = Godot.Environment.ToneMapper.Aces;
        e.TonemapExposure = 0.92f;
        e.TonemapWhite = 6f;
        e.AdjustmentEnabled = true;
        e.AdjustmentBrightness = 1.0f;
        e.AdjustmentContrast = 1.02f;
        e.AdjustmentSaturation = 0.92f; // anti-cartoon: muted natural colour
        e.GlowEnabled = true;
        e.GlowIntensity = 0.12f;        // very low: sun glints only
        e.GlowStrength = 0.55f;
        e.GlowBloom = 0.02f;
        e.FogEnabled = true;
        e.FogMode = Godot.Environment.FogModeEnum.Exponential;
        e.FogLightColor = new Color(0.66f, 0.72f, 0.79f); // desaturated haze
        e.FogLightEnergy = 0.9f;
        e.FogSunScatter = 0.25f;
        e.FogDensity = 0.00042f;
        e.FogSkyAffect = 0.35f;
    }

    // Quality presets (E): Low keeps low-end smooth (MSAA off, SSAO/SSIL
    // off, shadows off, short fog/streaming, no wind, cheap water);
    // Medium SSAO + MSAA2; High SSAO strong + SSIL + volumetric + MSAA4.
    // Called from ApplyQuality (Streaming.cs) - env/sun/viewport only,
    // no mesh regeneration on switch.
    void ApplyQualityGraphics()
    {
        var vp = GetViewport();
        if (_env != null)
        {
            bool low = _quality == "Low", high = _quality == "High";
            _env.SsaoEnabled = !low;
            _env.SsaoRadius = high ? 1.2f : 0.9f;
            _env.SsaoIntensity = high ? 1.2f : 0.85f; // subtle, no black halos
            _env.SsaoPower = 1.4f;
            _env.SsilEnabled = high;
            if (high)
            {
                _env.SsilRadius = 4f;
                _env.SsilIntensity = 0.85f;
            }
            _env.GlowEnabled = !low;
            _env.FogEnabled = true; // haze is cheap and sells distance
            _fogBaseDensity = low ? 0.0006f : high ? 0.0003f : 0.0004f;
            _env.FogDensity = _fogBaseDensity; // weather scales this
            // Anti-cartoon/perf: volumetric OFF by default even on High
            // (ChatGPT advice, low-end PC). View menu toggle only.
            _env.VolumetricFogEnabled = _volumetricFog;
            if (_volumetricFog)
            {
                _env.VolumetricFogDensity = 0.004f;
                _env.VolumetricFogAlbedo = new Color(0.82f, 0.86f, 0.9f);
                _env.VolumetricFogLength = 220f;
            }
            _env.AdjustmentEnabled = true;
        }
        if (_sun != null)
        {
            // Sun angle/colour/energy come from the weather preset
            // (Noon = calibrated 1.28 warm sun); applied at the end.
            _sun.ShadowEnabled = _quality != "Low";
            _sun.DirectionalShadowMode =
                DirectionalLight3D.ShadowMode.Parallel4Splits;
            _sun.DirectionalShadowMaxDistance = _quality switch
                { "Low" => 150f, "High" => 450f, _ => 280f };
            // Contact-shadow tuning per quality: tighter normal bias
            // + smaller depth bias on High = shadows hug the object
            // (less peter-panning); Low loosens to hide acne at the
            // coarse shadow map. Blur: soft edge, High widest.
            _sun.ShadowBlur = _quality switch
                { "Low" => 0.8f, "High" => 1.6f, _ => 1.1f };
            _sun.ShadowNormalBias = _quality switch
                { "Low" => 0.9f, "High" => 0.45f, _ => 0.6f };
            _sun.ShadowBias = _quality switch
                { "Low" => 0.06f, "High" => 0.03f, _ => 0.04f };
        }
        if (vp != null)
        {
            vp.Msaa3D = _quality switch
            {
                "Low" => Viewport.Msaa.Disabled,
                "High" => Viewport.Msaa.Msaa4X,
                _ => Viewport.Msaa.Msaa2X,
            };
            vp.ScreenSpaceAA = _quality == "Low"
                ? Viewport.ScreenSpaceAAEnum.Disabled
                : Viewport.ScreenSpaceAAEnum.Fxaa;
            // Texture quality: mipmap bias is immediate; aniso level
            // below is a project setting (full effect next start).
            vp.TextureMipmapBias = TextureMipmapBiasFor(_quality);
            // Resolution scale: big low-end win, UI/overlays stay native.
            vp.Scaling3DMode = Viewport.Scaling3DModeEnum.Bilinear;
            vp.Scaling3DScale = ResolutionScaleFor(_quality);
            // Anisotropic level (project setting; materials already use
            // LinearWithMipmapsAnisotropic filter). Takes full effect on
            // next start; value mapping is self-tested.
            ProjectSettings.SetSetting(
                "rendering/textures/default_filters/anisotropic_filtering_level",
                AnisoLevelFor(_quality));
        }
        // Weather preset owns sun/sky/fog/ambient (Noon = calibrated
        // default) and rain amount follows quality.
        ApplyWeatherPreset(_weatherPreset, announce: false);
    }

    // ------------------------------------------------ viewport modes
    // Realistic (default): no grid/markers/debug colours, natural light.
    // Editing: grid + node spheres + gizmos + overlays.
    // Debug: Editing + wireframe toggle, collision viz, sector bounds,
    // origin axes, perf diagnostics overlay.
    string _viewMode = "Realistic";
    bool _debugWireframe;
    Node3D _sectorBoundsNode;
    Label _debugOverlay;
    string _lastSectorKey = "";

    void InitRealistic(Control root)
    {
        _debugOverlay = MakeLabel("", new Vector2(320, 84), root, 12);
        _debugOverlay.AddThemeColorOverride("font_color",
            new Color(0.55f, 0.95f, 0.75f));
        _debugOverlay.Visible = false;
        SetViewMode(_viewMode, announce: false);
    }

    void SetViewMode(string mode, bool announce = true)
    {
        _viewMode = mode is "Editing" or "Debug" ? mode : "Realistic";
        bool realistic = _viewMode == "Realistic";
        bool debug = _viewMode == "Debug";
        if (_gridNode != null) _gridNode.Visible = !realistic;
        if (_originAxes != null)
            _originAxes.Visible = !realistic && _showOriginAxes;
        if (_hoverMarker != null && realistic) _hoverMarker.Visible = false;
        if (_debugOverlay != null) _debugOverlay.Visible = debug;
        if (_sectorBoundsNode != null) _sectorBoundsNode.Visible = debug;
        if (debug) RefreshSectorBounds(force: true);
        if (!debug && _debugWireframe) SetDebugWireframe(false);
        if (debug && !_collisionPreview) ToggleCollisionPreview();
        if (!debug && _collisionPreview) ToggleCollisionPreview();
        ApplyMarkerVisibility();
        ApplyWeatherPreset(_weatherPreset, announce: false);
        if (announce)
            SetStatus(_viewMode switch
            {
                "Realistic" => "Viewport: Realistic (F5) - grid/marker nai, natural light.",
                "Editing" => "Viewport: Editing (F6) - grid + node + gizmo.",
                _ => "Viewport: Debug (F7) - wireframe/collision/sector/perf overlay.",
            });
        SaveSettings();
    }

    void SetDebugWireframe(bool on)
    {
        _debugWireframe = on;
        var vp = GetViewport();
        if (vp != null)
            vp.DebugDraw = on
                ? Viewport.DebugDrawEnum.Wireframe
                : Viewport.DebugDrawEnum.Disabled;
        SetStatus("Debug wireframe: " + (on ? "on" : "off"));
    }

    // Editor markers (road/prefab/patch nodes, connection points, lane
    // arrows) are named EditorMarker / EntryPoint_* / ExitPoint_*.
    // Hidden in Realistic, shown in Editing/Debug. Gizmo + selection
    // ring stay visible in every mode.
    void ApplyMarkerVisibility()
    {
        bool show = _viewMode != "Realistic";
        void Walk(Node n)
        {
            if (n is Node3D n3 && (n.Name.ToString() == "EditorMarker"
                || n.Name.ToString().StartsWith("EntryPoint")
                || n.Name.ToString().StartsWith("ExitPoint")))
                n3.Visible = show;
            foreach (var c in n.GetChildren()) Walk(c);
        }
        if (_roadsRoot != null) Walk(_roadsRoot);
        if (_prefabsRoot != null) Walk(_prefabsRoot);
        if (_patchesRoot != null) Walk(_patchesRoot);
        if (_assetsRoot != null) Walk(_assetsRoot);
        if (_triggersRoot != null) Walk(_triggersRoot);
    }

    void RefreshSectorBounds(bool force = false)
    {
        if (_viewMode != "Debug") return;
        var sector = SectorOf(_camTarget);
        string key = $"{sector}|{_sectorSize}|{StreamingRadius}";
        if (!force && key == _lastSectorKey) return;
        _lastSectorKey = key;
        _sectorBoundsNode?.Free();
        _sectorBoundsNode = new Node3D { Name = "SectorBounds" };
        AddChild(_sectorBoundsNode);
        var im = new ImmediateMesh();
        var mi = new MeshInstance3D
        {
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                VertexColorUseAsAlbedo = true,
                NoDepthTest = true,
            },
        };
        im.SurfaceBegin(Mesh.PrimitiveType.Lines);
        float s = _sectorSize;
        float x0 = (sector.Item1 - 2) * s, x1 = (sector.Item1 + 3) * s;
        float z0 = (sector.Item2 - 2) * s, z1 = (sector.Item2 + 3) * s;
        var col = new Color(0.2f, 0.9f, 0.85f);
        var cur = new Color(1f, 0.75f, 0.2f);
        for (float x = x0; x <= x1 + 0.1f; x += s)
            Line(im, col, new Vector3(x, 0.6f, z0), new Vector3(x, 0.6f, z1));
        for (float z = z0; z <= z1 + 0.1f; z += s)
            Line(im, col, new Vector3(x0, 0.6f, z), new Vector3(x1, 0.6f, z));
        float cx0 = sector.Item1 * s, cz0 = sector.Item2 * s;
        Line(im, cur, new Vector3(cx0, 1f, cz0), new Vector3(cx0 + s, 1f, cz0));
        Line(im, cur, new Vector3(cx0 + s, 1f, cz0), new Vector3(cx0 + s, 1f, cz0 + s));
        Line(im, cur, new Vector3(cx0 + s, 1f, cz0 + s), new Vector3(cx0, 1f, cz0 + s));
        Line(im, cur, new Vector3(cx0, 1f, cz0 + s), new Vector3(cx0, 1f, cz0));
        im.SurfaceEnd();
        mi.Mesh = im;
        _sectorBoundsNode.AddChild(mi);
    }

    void TickRealistic(double delta)
    {
        TickBenchmark(delta);
        TickWeather();
        if (_viewMode == "Debug")
        {
            RefreshSectorBounds();
            if (_debugOverlay != null)
            {
                double fps = Engine.GetFramesPerSecond();
                double draws = Performance.GetMonitor(
                    Performance.Monitor.RenderTotalDrawCallsInFrame);
                double prims = Performance.GetMonitor(
                    Performance.Monitor.RenderTotalPrimitivesInFrame);
                double mem = Performance.GetMonitor(
                    Performance.Monitor.MemoryStatic) / 1048576.0;
                _debugOverlay.Text =
                    $"DEBUG  FPS {fps:0}  Draw {draws:0}  Tris {prims / 1000.0:0}k  " +
                    $"Mem {mem:0}MB\nSectors {_sectorsLoaded}/{_sectorsTotal} " +
                    $"holders {_holdersVisible}/{_holdersTotal}  stream {_streamingMode} " +
                    $"({StreamingRadius:0}m) sector {_sectorSize:0}m\n" +
                    $"Quality {_quality}  View {_viewMode}  Wireframe {(_debugWireframe ? "on" : "off")}  " +
                    $"Collision {(_collisionPreview ? "on" : "off")}";
            }
        }
    }

    void SetVegDensity(float factor)
    {
        _vegDensityFactor = Mathf.Clamp(factor, 0.2f, 2.5f);
        RebuildRoads();
        RebuildPatches();
        SaveSettings();
        SetStatus($"Vegetation density: {_vegDensityFactor:0.00}x " +
                  "(tree/grass scatter, quality cap applies).");
    }

    // --show-mcp-console: simulate an AI session for screenshot/demo.
    void ShowMcpConsoleDemo()
    {
        McpClientConnected("127.0.0.1:51024");
        DispatchMcpCommand("{\"command\":\"get_map_info\"}");
        DispatchMcpCommand(
            "{\"command\":\"create_road\",\"params\":{\"points\":[[0,0,80],[120,0,80]],\"width\":7.5,\"name\":\"AiRoad\"}}");
        DispatchMcpCommand(
            "{\"command\":\"place_model\",\"params\":{\"asset\":\"bd_brick_house\",\"pos\":[30,0,60]}}");
        McpLog("AI > list_objects -> OK (2ms)");
        TickMcpConsole();
        if (_mcpConsolePanel != null) _mcpConsolePanel.Visible = true;
    }

    // -------------------------------------------- roadside realistic extras
    bool _showDrainage = true;       // Settings / View menu toggles
    bool _showElectricPoles = true;

    // Dirt transition strip where asphalt meets terrain (both edges).
    void BuildRoadEdgeDirt(Node3D holder, RoadData road, List<Vector3> pts)
    {
        if (road.Bridge) return;
        var dirt = ShaderMat("res://shaders/terrain.gdshader",
            ("grass_color", new Color(0.4f, 0.34f, 0.23f)),
            ("dry_color", new Color(0.5f, 0.42f, 0.28f)),
            ("soil_color", new Color(0.36f, 0.28f, 0.18f)),
            ("dry_amount", 0.6f), ("soil_amount", 0.65f),
            ("mud_amount", 0.25f));
        float half = road.Width / 2f;
        foreach (int sign in new[] { -1, 1 })
            holder.AddChild(new MeshInstance3D
            {
                Name = "EdgeDirt",
                Mesh = SideRibbon(pts, sign * half,
                    sign * (half + road.SidewalkWidth + 1.6f), 0.035f, 0.015f, road),
                MaterialOverride = dirt,
            });
    }

    // Concrete drainage ditch along both sides (option).
    void BuildDrainage(Node3D holder, RoadData road, List<Vector3> pts)
    {
        if (road.Bridge || !_showDrainage) return;
        if (road.Flags != null && road.Flags.Contains("NoDrainage")) return;
        var concrete = ConcreteMat(Colors.White);
        var waterMat = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.14f, 0.24f, 0.2f, 0.9f),
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            Roughness = 0.15f,
        };
        float half = road.Width / 2f;
        foreach (int sign in new[] { -1, 1 })
        {
            float inner = sign * (half + road.SidewalkWidth + 0.55f);
            float outer = sign * (half + road.SidewalkWidth + 1.75f);
            float mid = (inner + outer) / 2f;
            // channel walls + base + muddy water line
            holder.AddChild(new MeshInstance3D
            {
                Name = "Drainage",
                Mesh = SideRibbon(pts, inner, inner, -0.42f, 0.1f, road),
                MaterialOverride = concrete,
            });
            holder.AddChild(new MeshInstance3D
            {
                Name = "Drainage",
                Mesh = SideRibbon(pts, outer, outer, -0.42f, 0.1f, road),
                MaterialOverride = concrete,
            });
            holder.AddChild(new MeshInstance3D
            {
                Name = "Drainage",
                Mesh = SideRibbon(pts, inner, outer, -0.42f, -0.42f, road),
                MaterialOverride = concrete,
            });
            holder.AddChild(new MeshInstance3D
            {
                Name = "DrainageWater",
                Mesh = SideRibbon(pts, mid - sign * 0.42f, mid + sign * 0.42f,
                    -0.18f, -0.18f, road),
                MaterialOverride = waterMat,
            });
        }
    }

    // Electric poles + catenary wires along one side (option).
    void BuildElectricPoles(Node3D holder, RoadData road, List<Vector3> pts)
    {
        if (road.Bridge || !_showElectricPoles) return;
        if (road.Flags != null && road.Flags.Contains("NoPoles")) return;
        float length = RoadLength(road);
        if (length < 60f) return;
        var rng = new Random(99 + road.Name.GetHashCode());
        var poleMat = new StandardMaterial3D
            { AlbedoColor = new Color(0.44f, 0.42f, 0.4f), Roughness = 0.95f };
        var armMat = new StandardMaterial3D
            { AlbedoColor = new Color(0.34f, 0.29f, 0.24f), Roughness = 0.95f };
        float off = road.Width / 2f + road.SidewalkWidth + 2.6f;
        var tops = new List<Vector3>();
        var poleXf = new List<(Transform3D, Color?)>();
        var armXf = new List<(Transform3D, Color?)>();
        int count = Math.Clamp((int)(length / 42f), 2, 160);
        for (int i = 0; i <= count; i++)
        {
            int idx = (int)((float)i / count * (pts.Count - 1));
            var dir = pts[Math.Min(idx + 1, pts.Count - 1)] - pts[Math.Max(idx - 1, 0)];
            dir.Y = 0;
            dir = dir.Length() > 0.001f ? dir.Normalized() : Vector3.Forward;
            var side = new Vector3(-dir.Z, 0, dir.X);
            var pos = pts[idx] + side * off;
            pos.Y = pts[idx].Y;
            float yaw = Mathf.Atan2(dir.X, dir.Z);
            poleXf.Add((new Transform3D(
                Basis.FromEuler(new Vector3(0, yaw, 0)), pos + Vector3.Up * 4.5f), null));
            armXf.Add((new Transform3D(
                Basis.FromEuler(new Vector3(0, yaw, 0)), pos + Vector3.Up * 8.55f), null));
            tops.Add(pos + Vector3.Up * 8.75f);
        }
        var aabb = RoadAabb(pts, road.Width + 30f);
        AddMultiMesh(holder,
            new CylinderMesh { TopRadius = 0.14f, BottomRadius = 0.2f, Height = 9f, RadialSegments = 8 },
            poleMat, aabb, poleXf);
        AddMultiMesh(holder,
            new BoxMesh { Size = new Vector3(2.6f, 0.16f, 0.16f) },
            armMat, aabb, armXf);
        // Catenary wires: 3 lines, sagging between pole tops.
        var wireMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(0.08f, 0.08f, 0.09f),
        };
        var im = new ImmediateMesh();
        var mi = new MeshInstance3D
            { Name = "ElectricWires", MaterialOverride = wireMat, CustomAabb = aabb };
        im.SurfaceBegin(Mesh.PrimitiveType.Lines);
        foreach (float lateral in new[] { -1.15f, 0f, 1.15f })
            for (int i = 1; i < tops.Count; i++)
            {
                var a = tops[i - 1]; var b = tops[i];
                var dir = (b - a); dir.Y = 0;
                var side = dir.Length() > 0.001f
                    ? new Vector3(-dir.Normalized().Z, 0, dir.Normalized().X)
                    : Vector3.Right;
                const int seg = 10;
                for (int sIdx = 0; sIdx < seg; sIdx++)
                {
                    float t0 = sIdx / (float)seg, t1 = (sIdx + 1) / (float)seg;
                    Vector3 P(float t) => a.Lerp(b, t) + side * lateral
                        - Vector3.Up * (Mathf.Sin(t * Mathf.Pi) * 1.1f);
                    im.SurfaceAddVertex(P(t0));
                    im.SurfaceAddVertex(P(t1));
                }
            }
        im.SurfaceEnd();
        mi.Mesh = im;
        holder.AddChild(mi);
    }

    // ------------------------------------------------ anti-cartoon pass
    bool _volumetricFog; // default OFF (persisted), View menu toggle
    static float ResolutionScaleFor(string q) =>
        q == "Low" ? 0.75f : q == "High" ? 1.0f : 0.9f;
    // Godot aniso levels: 2=4x, 3=8x, 4=16x
    static int AnisoLevelFor(string q) => q == "Low" ? 2 : q == "High" ? 4 : 3;
    void ToggleVolumetricFog()
    {
        _volumetricFog = !_volumetricFog;
        ApplyQualityGraphics();
        SaveSettings();
        SetStatus("Volumetric fog: " + (_volumetricFog
            ? "ON (heavy - low-end PC slow hote pare)" : "OFF (default)"));
    }

    // --benchmark: collect frame times on current demo map, print JSON.
    // Honest VM numbers only; software renderer caveat included.
    readonly List<double> _benchFrames = new();
    readonly List<double> _benchCpuMs = new();
    int _benchWarmup;

    // Benchmark JSON with CPU/GPU split. Godot exposes CPU process /
    // physics time and VRAM counters, but no per-frame GPU time via
    // the public C# API - gpu_frame_ms stays 0 and is labelled, never
    // invented.
    string BuildBenchmarkJson(double avg, double p99, int frames)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        double cpuAvg = _benchCpuMs.Count > 0 ? _benchCpuMs.Average() : 0;
        double physMs = Performance.GetMonitor(
            Performance.Monitor.TimePhysicsProcess) * 1000.0;
        double vramMb = RenderingServer.GetRenderingInfo(
            RenderingServer.RenderingInfo.VideoMemUsed) / 1048576.0;
        double texMb = RenderingServer.GetRenderingInfo(
            RenderingServer.RenderingInfo.TextureMemUsed) / 1048576.0;
        return "{" +
            $"\"quality\":\"{_quality}\",\"weather\":\"{_weatherPreset}\",\"resolution_scale\":{ResolutionScaleFor(_quality).ToString(inv)}," +
            $"\"frames\":{frames},\"avg_frame_ms\":{avg.ToString("0.00", inv)}," +
            $"\"avg_fps\":{(1000.0 / avg).ToString("0.0", inv)}," +
            $"\"one_percent_low_fps\":{(1000.0 / p99).ToString("0.0", inv)}," +
            $"\"cpu_process_ms\":{cpuAvg.ToString("0.00", inv)}," +
            $"\"cpu_physics_ms\":{physMs.ToString("0.00", inv)}," +
            "\"gpu_frame_ms\":0,\"gpu_note\":\"not exposed by Godot C# API - use RenderDoc/NSight on target PC\"," +
            $"\"draw_calls\":{Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame):0}," +
            $"\"primitives\":{Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame):0}," +
            $"\"video_mem_mb\":{vramMb.ToString("0", inv)},\"texture_mem_mb\":{texMb.ToString("0", inv)}," +
            $"\"memory_mb\":{(Performance.GetMonitor(Performance.Monitor.MemoryStatic) / 1048576.0).ToString("0", inv)}," +
            "\"note\":\"VM software renderer - not representative of Md PC\"}";
    }
    void TickBenchmark(double delta)
    {
        if (!OS.GetCmdlineUserArgs().Contains("--benchmark")) return;
        if (_benchWarmup++ < 5) return;
        _benchFrames.Add(delta * 1000.0);
        _benchCpuMs.Add(Performance.GetMonitor(
            Performance.Monitor.TimeProcess) * 1000.0);
        if (_benchFrames.Count < 30) return;
        var sorted = _benchFrames.OrderBy(x => x).ToList();
        double avg = sorted.Average();
        double p99 = sorted[(int)(sorted.Count * 0.99) - 1];
        GD.Print("BENCHMARK " + BuildBenchmarkJson(avg, p99, sorted.Count));
        GetTree().Quit();
    }
}
