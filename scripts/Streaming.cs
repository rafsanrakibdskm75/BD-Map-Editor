using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// v2.16: sector streaming for long / full-country maps + low-end quality
// presets + perf HUD. The full map DTO always stays in memory; only the
// scene holders near the camera are visible. Camera forward -> sectors
// behind hide (unload); come back -> they reappear (reload). Save / load /
// export always use the full map data, never the visible subset.
public partial class Main
{
    // ---- settings (persisted via Production.cs SettingsDto) ----
    string _quality = "Medium";        // Low / Medium / High
    string _streamingMode = "Medium";  // Low 400m / Medium 700m / High 1200m / Off
    bool _mcpBridgeEnabled = true;
    bool _showPerfHud = true;
    float _sectorSize = 200f; // changeable in Settings (50-2000m)

    Godot.Environment _env;
    DirectionalLight3D _sun;
    MeshInstance3D _groundNode;

    Label _perfLabel;
    double _streamTimer, _perfTimer, _lowFpsTimer, _lowFpsWarnCooldown;
    int _sectorsLoaded, _sectorsTotal, _holdersVisible, _holdersTotal;
    Vector3 _lastStreamTarget = new(1e9f, 0, 0);

    float StreamingRadius => _streamingMode switch
    {
        "Low" => 400f,
        "High" => 1200f,
        "Off" => 0f,
        _ => 700f,
    };

    // Instance caps per quality (vegetation / roadside are MultiMesh or
    // repeated nodes, so caps directly cut draw calls + memory).
    int VegCapRoad => _quality switch { "Low" => 120, "High" => 500, _ => 300 };
    int VegCapPatch => _quality switch { "Low" => 80, "High" => 300, _ => 180 };
    int SideObjectCap => _quality switch { "Low" => 60, "High" => 300, _ => 150 };

    // ------------------------------------------------------------ quality
    void ApplyQuality(string quality, bool announce = true)
    {
        _quality = quality is "Low" or "High" ? quality : "Medium";
        var vp = GetViewport();
        // Realistic presets (env/sun/MSAA/SSAO/SSIL/volumetric/wind/LOD):
        // Low = low-end safe, Medium = SSAO+MSAA2, High = SSIL+volumetric.
        ApplyQualityGraphics();
        RenderingServer.DirectionalSoftShadowFilterSetQuality(_quality switch
        {
            "Low" => RenderingServer.ShadowQuality.Hard,
            "High" => RenderingServer.ShadowQuality.SoftHigh,
            _ => RenderingServer.ShadowQuality.SoftLow,
        });
        RenderingServer.PositionalSoftShadowFilterSetQuality(_quality switch
        {
            "Low" => RenderingServer.ShadowQuality.Hard,
            "High" => RenderingServer.ShadowQuality.SoftHigh,
            _ => RenderingServer.ShadowQuality.SoftLow,
        });
        RenderingServer.DirectionalShadowAtlasSetSize(
            _quality switch { "Low" => 1024, "High" => 4096, _ => 2048 }, true);
        if (_camera != null)
            _camera.Far = _quality switch { "Low" => 1200f, "High" => 4000f, _ => 2200f };
        // Quality implies a streaming radius unless the user set Off.
        if (_streamingMode != "Off") _streamingMode = _quality;
        _lastStreamTarget = new Vector3(1e9f, 0, 0); // force streaming refresh
        UpdateStreaming(true);
        UpdatePerfHud(true);
        if (announce)
            SetStatus($"Quality {_quality}: MSAA {(vp != null ? vp.Msaa3D.ToString() : "?")}, " +
                      $"SSAO {(_env != null && _env.SsaoEnabled ? "on" : "off")}, " +
                      $"shadow {(_sun != null && _sun.ShadowEnabled ? "on" : "off")}, " +
                      $"streaming {(_streamingMode == "Off" ? "off" : StreamingRadius + "m")}. " +
                      (_quality == "Low" ? "Low-end PC-r jonno best." : ""));
    }

    void SetStreamingMode(string mode)
    {
        _streamingMode = mode is "Low" or "High" or "Off" ? mode : "Medium";
        _lastStreamTarget = new Vector3(1e9f, 0, 0);
        UpdateStreaming(true);
        SetStatus(_streamingMode == "Off"
            ? "Sector streaming OFF - puro map visible (boro map-e slow hote pare)."
            : $"Sector streaming {_streamingMode} ({StreamingRadius:0}m) - camera-r baire sector hide, fire ashle abar load.");
    }

    // ------------------------------------------------------------ streaming
    static float DistToSegmentXZ(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = new Vector2(b.X - a.X, b.Z - a.Z);
        float len2 = ab.LengthSquared();
        float t = len2 < 0.001f ? 0f
            : Mathf.Clamp(new Vector2(p.X - a.X, p.Z - a.Z).Dot(ab) / len2, 0f, 1f);
        var q = new Vector2(a.X, a.Z) + ab * t;
        return new Vector2(p.X, p.Z).DistanceTo(q);
    }

    (int, int) SectorOf(Vector3 p) =>
        (Mathf.FloorToInt(p.X / _sectorSize), Mathf.FloorToInt(p.Z / _sectorSize));

    void SetSectorSize(float size)
    {
        _sectorSize = Mathf.Clamp(size, 50f, 2000f);
        UpdateStreaming(true);
        UpdatePerfHud(true);
    }

    // One streaming pass: toggle holder visibility by camera distance.
    // Roads stay visible if ANY part of the polyline is inside the radius.
    void UpdateStreaming(bool force = false)
    {
        float radius = StreamingRadius;
        var cam = _camTarget;
        var loaded = new HashSet<(int, int)>();
        var total = new HashSet<(int, int)>();
        int visible = 0, holders = 0;

        void Apply(Node3D node, bool near, IEnumerable<Vector3> sectorPoints, bool keep,
            bool editorVisible = true)
        {
            if (node == null || !IsInstanceValid(node)) return;
            holders++;
            // Hierarchy hidden / layer-hidden always wins over streaming
            // (even for the selected item).
            bool show = editorVisible && (radius <= 0f || near || keep);
            if (node.Visible != show) node.Visible = show;
            node.SetProcess(show);
            foreach (var p in sectorPoints)
            {
                total.Add(SectorOf(p));
                if (show) loaded.Add(SectorOf(p));
            }
            if (show) visible++;
        }
        bool Near(Vector3 p, float pad) =>
            new Vector2(p.X - cam.X, p.Z - cam.Z).Length() <= radius + pad;

        for (int i = 0; i < _roads.Count && _roadsRoot != null && i < _roadsRoot.GetChildCount(); i++)
        {
            var road = _roads[i];
            bool near = road.Nodes.Count == 1
                ? Near(road.Nodes[0], road.Width)
                : Enumerable.Range(0, Math.Max(0, road.Nodes.Count - 1))
                    .Any(s => DistToSegmentXZ(cam, road.Nodes[s], road.Nodes[s + 1])
                              <= radius + road.Width + road.TerrainSize);
            bool keep = AnyDragActive && road == _currentRoad;
            Apply(_roadsRoot.GetChild(i) as Node3D, near, road.Nodes, keep,
                ItemEditorVisible(SelRoad(road)));
        }
        for (int i = 0; i < _patches.Count && _patchesRoot != null && i < _patchesRoot.GetChildCount(); i++)
        {
            var pa = _patches[i];
            float pad = Mathf.Sqrt(pa.SizeX * pa.SizeX + pa.SizeZ * pa.SizeZ) / 2f;
            Apply(_patchesRoot.GetChild(i) as Node3D, Near(pa.Center, pad),
                new[] { pa.Center }, AnyDragActive && pa == _currentPatch,
                ItemEditorVisible(SelPatch(pa)));
        }
        for (int i = 0; i < _prefabs.Count && _prefabsRoot != null && i < _prefabsRoot.GetChildCount(); i++)
        {
            var pf = _prefabs[i];
            Apply(_prefabsRoot.GetChild(i) as Node3D, Near(pf.Center, pf.ArmLength),
                new[] { pf.Center }, AnyDragActive && pf == _currentPrefab,
                ItemEditorVisible(SelPrefab(pf)));
        }
        foreach (var a in _placedAssets)
            Apply(a.Node, Near(a.Pos, 20f), new[] { a.Pos }, a == _selectedAsset,
                ItemEditorVisible(SelModel(a)));
        foreach (var s in _signs)
            Apply(s.Node, Near(s.Pos, 10f), new[] { s.Pos }, s == _selectedSign,
                ItemEditorVisible(SelSign(s)));
        foreach (var t in _triggers)
            Apply(t.Node, Near(t.Pos, Math.Max(t.Size.X, t.Size.Z) / 2f),
                new[] { t.Pos }, t == _selectedTrigger,
                ItemEditorVisible(SelTrigger(t)));
        foreach (var w in _waters)
            Apply(w.Node, Near(w.Pos, Math.Max(w.SizeX, w.SizeZ) / 2f),
                new[] { w.Pos }, w == _selectedWater,
                ItemEditorVisible(SelWater(w)));
        foreach (var c in _crossings)
            Apply(c.Node, Near(c.Pos, c.Width), new[] { c.Pos },
                c == _selectedCrossing, ItemEditorVisible(SelCrossing(c)));
        // Vegetation paint areas: holder per area streams by centre
        // distance; area data always stays (render-only streaming).
        if (_vegAreasRoot != null)
            for (int i = 0; i < _vegAreas.Count
                 && i < _vegAreasRoot.GetChildCount(); i++)
                Apply(_vegAreasRoot.GetChild(i) as Node3D,
                    Near(_vegAreas[i].Center, _vegAreas[i].Radius),
                    new[] { _vegAreas[i].Center }, false);
        // Phase 4 terrain: holder follows editor visibility; each of the
        // 4x4 chunks streams by its own center distance (plus the
        // VisibilityRangeEnd renderer cull set at rebuild). Honest LOD:
        // chunks are the streaming unit, no decimated geometry.
        foreach (var t in _terrains)
        {
            if (t.Node == null || !IsInstanceValid(t.Node)) continue;
            bool editorVisible = ItemEditorVisible(SelTerrain(t));
            t.Node.Visible = editorVisible;
            float chunkPad = Mathf.Sqrt(t.SizeX * t.SizeX + t.SizeZ * t.SizeZ) / 8f;
            for (int i = 0; i < t.ChunkNodes.Count; i++)
            {
                var chunk = t.ChunkNodes[i];
                if (!IsInstanceValid(chunk)) continue;
                var center = i < t.ChunkCenters.Count
                    ? t.ChunkCenters[i] : t.Center;
                bool show = editorVisible && (radius <= 0f
                    || Near(center, chunkPad)
                    || t == _selectedTerrain || _brushDragging && t == _currentTerrain);
                if (chunk.Visible != show) chunk.Visible = show;
                chunk.VisibilityRangeEnd = radius > 0
                    ? radius + chunkPad * 2f + 50f : 0f;
                holders++;
                total.Add(SectorOf(center));
                if (show) { loaded.Add(SectorOf(center)); visible++; }
            }
        }
        if (_objectsRoot != null)
            foreach (var c in _objectsRoot.GetChildren())
                if (c is StaticBody3D o)
                    Apply(o, Near(o.GlobalPosition, 15f),
                        new[] { o.GlobalPosition }, o == _selected,
                        ItemEditorVisible(SelBox(o)));

        _sectorsLoaded = loaded.Count;
        _sectorsTotal = total.Count;
        _holdersVisible = visible;
        _holdersTotal = holders;
        _lastStreamTarget = cam;

        // Ground + grid follow the camera (snapped) so a country-size map
        // never runs off the 600m ground plane.
        var snapped = new Vector3(Mathf.Snapped(cam.X, 100f), 0, Mathf.Snapped(cam.Z, 100f));
        if (_groundNode != null) _groundNode.Position = snapped + Vector3.Down * 0.01f;
        if (_gridNode != null) _gridNode.Position = snapped;
    }

    // Export must always contain the FULL map, even hidden sectors.
    void WithAllVisible(Action act)
    {
        var hidden = new List<Node3D>();
        void Collect(Node root)
        {
            if (root == null) return;
            foreach (var c in root.GetChildren())
                if (c is Node3D n && !n.Visible) { hidden.Add(n); n.Visible = true; }
        }
        Collect(_roadsRoot); Collect(_patchesRoot); Collect(_prefabsRoot);
        Collect(_assetsRoot); Collect(_signsRoot); Collect(_watersRoot);
        Collect(_triggersRoot); Collect(_objectsRoot); Collect(_crossingsRoot);
        Collect(_terrainsRoot);
        // Terrain chunks stream individually: unhide them too.
        var hiddenChunks = new List<MeshInstance3D>();
        foreach (var t in _terrains)
            foreach (var chunk in t.ChunkNodes)
                if (IsInstanceValid(chunk) && !chunk.Visible)
                {
                    hiddenChunks.Add(chunk);
                    chunk.Visible = true;
                }
        try { act(); }
        finally
        {
            foreach (var n in hidden) if (IsInstanceValid(n)) n.Visible = false;
            foreach (var chunk in hiddenChunks)
                if (IsInstanceValid(chunk)) chunk.Visible = false;
        }
    }

    void TickStreamingAndPerf(double delta)
    {
        _streamTimer += delta;
        if (_streamTimer >= 0.25 &&
            (_camTarget.DistanceTo(_lastStreamTarget) > 5f || _streamTimer >= 1.0))
        {
            _streamTimer = 0;
            UpdateStreaming();
        }
        _perfTimer += delta;
        if (_perfTimer >= 0.25) { _perfTimer = 0; UpdatePerfHud(); }

        // Sustained low FPS -> suggest Low quality (never auto-switch).
        _lowFpsWarnCooldown = Math.Max(0, _lowFpsWarnCooldown - delta);
        double fps = Engine.GetFramesPerSecond();
        if (fps > 0 && fps < 25 && _quality != "Low") _lowFpsTimer += delta;
        else _lowFpsTimer = 0;
        if (_lowFpsTimer >= 5 && _lowFpsWarnCooldown <= 0)
        {
            _lowFpsTimer = 0;
            _lowFpsWarnCooldown = 60;
            SetStatus($"FPS {fps:0} kom - Settings theke Quality = Low korle low-end PC-te smooth cholbe.");
        }
    }

    void UpdatePerfHud(bool force = false)
    {
        if (_perfLabel == null) return;
        _perfLabel.Visible = _showPerfHud;
        if (!_showPerfHud) return;
        double fps = Engine.GetFramesPerSecond();
        double draws = Performance.GetMonitor(
            Performance.Monitor.RenderTotalDrawCallsInFrame);
        string mcp = _mcpListening ? "MCP ● 28765" : "MCP ○ off";
        _perfLabel.Text =
            $"FPS {fps:0} ({(fps > 0 ? 1000.0 / fps : 0):0}ms) Draw {draws:0} " +
            $"Sec {_sectorsLoaded}/{_sectorsTotal} {mcp} Q:{_quality}";
    }

    // ------------------------------------------------------------ test highway
    // Map menu: 5 km highway so Md can fly forward/back and watch sectors
    // unload behind and reload on return. Undoable.
    RoadData GenerateHighway(Vector3 from, Vector3 to, float width = 14f,
        string surface = "Asphalt HD", string name = null, bool pushUndo = true)
    {
        if (pushUndo) PushUndo();
        float length = from.DistanceTo(to);
        int segments = Math.Max(2, (int)Math.Ceiling(length / 250f));
        var dir = (to - from).Normalized();
        var side = new Vector3(-dir.Z, 0, dir.X);
        var road = new RoadData
        {
            Name = name ?? $"Highway_{_roads.Count + 1:00}",
            Width = width,
            Surface = RoadSurfaces.Contains(surface) ? surface : "Asphalt",
            TerrainSize = 22f,
            VegetationDensity = 30f,
            Railing = true,
            SidewalkWidth = 1f,
        };
        for (int i = 0; i <= segments; i++)
        {
            float t = i / (float)segments;
            // gentle S-curve so it reads as a real highway, ends exact
            float bend = Mathf.Sin(t * Mathf.Pi * 2f) * Math.Min(60f, length * 0.02f)
                         * Mathf.Sin(t * Mathf.Pi);
            road.Nodes.Add(from.Lerp(to, t) + side * bend);
        }
        _roads.Add(road);
        _currentRoad = road;
        RebuildRoads();
        UpdateStreaming(true);
        MarkDirty();
        return road;
    }

    void GenerateTestHighway5km()
    {
        var from = new Vector3(Mathf.Snapped(_camTarget.X, 10f), 0,
                               Mathf.Snapped(_camTarget.Z, 10f));
        var road = GenerateHighway(from, from + new Vector3(5000, 0, 0));
        SetStatus($"{road.Name} 5km ready ({RoadLength(road):0}m). WASD diye samne jao - " +
                  $"pichoner sector hide hobe, fire ashle abar asbe. Streaming: {_streamingMode}.");
        Log($"Generated test highway {road.Name} length={RoadLength(road):0}");
    }

    // Rebuild ONLY one road holder (node drag on a country map must not
    // rebuild every road). Falls back to full rebuild if holder missing.
    void RebuildRoadOnly(RoadData road)
    {
        int idx = _roads.IndexOf(road);
        if (idx < 0 || _roadsRoot == null || idx >= _roadsRoot.GetChildCount())
        {
            RebuildRoads();
            return;
        }
        var old = _roadsRoot.GetChild(idx) as Node3D;
        bool wasVisible = old == null || old.Visible;
        if (old != null) { _roadsRoot.RemoveChild(old); old.Free(); }
        // Build via the same code path as RebuildRoads for one road:
        var holder = BuildRoadHolder(road);
        holder.Visible = wasVisible && ItemEditorVisible(SelRoad(road));
        _roadsRoot.AddChild(holder);
        _roadsRoot.MoveChild(holder, idx);
        UpdateRoadInfo();
    }
}
