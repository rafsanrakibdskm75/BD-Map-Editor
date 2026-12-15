using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Roadside Infrastructure Pro gap-fill (v2.17.0):
// electrical transformer + service-drop cables, traffic sign
// templates (direction/warning/regulatory/informatory, Bangla+
// English text), building-row + village cluster placement, editor
// tools (Paint/Scatter/Path/Array/Erase + align-to-surface),
// vegetation painting areas (tree/bush/grass, DTO-persisted,
// MultiMesh regen), and Road/Environment/Infrastructure workspaces.
// Everything is undoable via the snapshot system; sector streaming
// only hides holders, never deletes data.
public partial class Main
{
    // ------------------------------------------------ sign templates
    public static readonly string[] SignTemplates =
    {
        "DirectionBoard", "WarningBend", "WarningSchool",
        "WarningCrossing", "SpeedLimit", "NoEntry", "NoOvertaking",
        "InfoBusStop", "InfoHospital", "InfoParking",
    };

    static Font _signFont;
    static Font SignFont()
    {
        if (_signFont != null) return _signFont;
        var f = new SystemFont();
        // Bangla first; Windows falls back to its own Bengali font.
        f.FontNames = new[] { "Noto Sans Bengali", "Noto Serif Bengali",
                              "Nirmala UI", "Segoe UI", "Arial" };
        _signFont = f;
        return f;
    }

    Label3D SignLabel(string text, Vector3 pos, float pixel,
        Color color, int fontSize = 128)
    {
        return new Label3D
        {
            Text = text, Position = pos, Font = SignFont(),
            FontSize = fontSize, PixelSize = pixel, Modulate = color,
            OutlineSize = 6, OutlineModulate = new Color(0, 0, 0, 0.55f),
            NoDepthTest = false,
        };
    }

    // Template sign: pole(s) + shaped board (exportable geometry) +
    // Label3D text (stored in DTO; text itself is not baked into
    // GLB/OBJ - board geometry + colours export, text re-renders
    // from the DTO in-editor and in engine packs).
    void RebuildSignTemplate(SignData sign)
    {
        sign.Node?.Free();
        float s = sign.Size > 0 ? sign.Size : 1f;
        float poleH = sign.PoleHeight > 0 ? sign.PoleHeight : 3f;
        var node = new Node3D
        {
            Name = "Sign_" + sign.Template,
            Position = sign.Pos,
            RotationDegrees = new Vector3(0, sign.RotY, 0),
        };
        var steel = InfraMat(new Color(0.55f, 0.57f, 0.6f), 0.45f, 0.7f);
        var white = InfraMat(new Color(0.92f, 0.92f, 0.9f), 0.55f);
        var red = InfraMat(new Color(0.72f, 0.12f, 0.1f), 0.55f);
        var green = InfraMat(new Color(0.04f, 0.38f, 0.2f), 0.6f);
        var blue = InfraMat(new Color(0.08f, 0.3f, 0.68f), 0.6f);
        var black = InfraMat(new Color(0.08f, 0.08f, 0.09f), 0.7f);

        void Pole(float x, float h) => node.AddChild(new MeshInstance3D
        {
            Mesh = new CylinderMesh
            {
                TopRadius = 0.06f * s, BottomRadius = 0.07f * s,
                Height = h, RadialSegments = 10,
            },
            Position = new Vector3(x, h / 2f, 0), MaterialOverride = steel,
        });
        void Board(Vector3 size, Vector3 pos, Material mat) =>
            node.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = size },
                Position = pos, MaterialOverride = mat,
            });
        // flat prism from 2D polygon (front/back + sides), depth d
        void Prism(Vector2[] poly, float cy, float d, Material mat)
        {
            var acc = new MeshAccum();
            int n = poly.Length;
            for (int i = 1; i < n - 1; i++)
            {
                acc.Tri(new Vector3(poly[0].X, cy + poly[0].Y, d / 2),
                        new Vector3(poly[i].X, cy + poly[i].Y, d / 2),
                        new Vector3(poly[i + 1].X, cy + poly[i + 1].Y, d / 2),
                        Vector3.Back);
                acc.Tri(new Vector3(poly[0].X, cy + poly[0].Y, -d / 2),
                        new Vector3(poly[i + 1].X, cy + poly[i + 1].Y, -d / 2),
                        new Vector3(poly[i].X, cy + poly[i].Y, -d / 2),
                        Vector3.Forward);
            }
            for (int i = 0; i < n; i++)
            {
                var a = poly[i]; var b = poly[(i + 1) % n];
                acc.Quad(new Vector3(a.X, cy + a.Y, -d / 2),
                         new Vector3(b.X, cy + b.Y, -d / 2),
                         new Vector3(b.X, cy + b.Y, d / 2),
                         new Vector3(a.X, cy + a.Y, d / 2));
            }
            node.AddChild(new MeshInstance3D
            {
                Mesh = acc.Build(), MaterialOverride = mat,
            });
        }
        void Disc(float r, float cy, float d, Material mat)
        {
            var acc = new MeshAccum();
            acc.Prism(new Vector3(0, -d / 2, 0), new Vector3(0, d / 2, 0),
                      r, 28);
            // Prism axis is Y; rotate node so the disc faces +Z
            node.AddChild(new MeshInstance3D
            {
                Mesh = acc.Build(), MaterialOverride = mat,
                RotationDegrees = new Vector3(90, 0, 0),
                Position = new Vector3(0, cy, 0),
            });
        }

        string t1 = sign.Text ?? "", t2 = sign.Text2 ?? "";
        switch (sign.Template)
        {
            case "DirectionBoard":
            {
                float w = 4.2f * s, h = 1.7f * s;
                Pole(-w * 0.36f, poleH); Pole(w * 0.36f, poleH);
                Board(new Vector3(w, h, 0.1f),
                      new Vector3(0, poleH + h / 2f, 0), green);
                Board(new Vector3(w * 0.96f, h * 0.9f, 0.02f),
                      new Vector3(0, poleH + h / 2f, 0.055f), white);
                Board(new Vector3(w * 0.93f, h * 0.84f, 0.02f),
                      new Vector3(0, poleH + h / 2f, 0.065f), green);
                node.AddChild(SignLabel(t1,
                    new Vector3(-0.2f * s, poleH + h * 0.68f, 0.1f),
                    0.0052f * s, Colors.White));
                node.AddChild(SignLabel(t2,
                    new Vector3(-0.2f * s, poleH + h * 0.3f, 0.1f),
                    0.0042f * s, Colors.White));
                // arrow (flat geometry, right side)
                float ay = poleH + h / 2f;
                Prism(new[]
                {
                    new Vector2(w * 0.3f, -0.09f * s),
                    new Vector2(w * 0.42f, -0.09f * s),
                    new Vector2(w * 0.42f, -0.24f * s),
                    new Vector2(w * 0.485f, 0),
                    new Vector2(w * 0.42f, 0.24f * s),
                    new Vector2(w * 0.42f, 0.09f * s),
                    new Vector2(w * 0.3f, 0.09f * s),
                }, ay, 0.03f, white);
                break;
            }
            case "WarningBend": case "WarningSchool":
            case "WarningCrossing":
            {
                float r = 0.85f * s;
                Pole(0, poleH);
                var tri = new[]
                {
                    new Vector2(0, r), new Vector2(-r, -r * 0.72f),
                    new Vector2(r, -r * 0.72f),
                };
                Prism(tri, poleH + r * 0.55f, 0.06f, red);
                var inner = tri.Select(p => p * 0.78f).ToArray();
                var accW = new MeshAccum();
                accW.Tri(new Vector3(inner[0].X, poleH + r * 0.55f + inner[0].Y, 0.045f),
                         new Vector3(inner[1].X, poleH + r * 0.55f + inner[1].Y, 0.045f),
                         new Vector3(inner[2].X, poleH + r * 0.55f + inner[2].Y, 0.045f),
                         Vector3.Back);
                node.AddChild(new MeshInstance3D
                    { Mesh = accW.Build(), MaterialOverride = white });
                string sym = sign.Template switch
                {
                    "WarningBend" => "↱",
                    "WarningSchool" => "⚠",
                    _ => "✚",
                };
                node.AddChild(SignLabel(
                    t1 != "" ? t1 : sym,
                    new Vector3(0, poleH + r * 0.42f, 0.09f),
                    0.005f * s, Colors.Black));
                if (t2 != "")
                    node.AddChild(SignLabel(t2,
                        new Vector3(0, poleH - 0.35f * s, 0.09f),
                        0.0032f * s, Colors.White));
                break;
            }
            case "SpeedLimit": case "NoEntry": case "NoOvertaking":
            {
                float r = 0.62f * s;
                Pole(0, poleH);
                Disc(r, poleH + r * 0.7f, 0.06f, red);
                Disc(r * 0.8f, poleH + r * 0.7f + 0.0f, 0.075f, white);
                if (sign.Template == "SpeedLimit")
                    node.AddChild(SignLabel(t1 != "" ? t1 : "40",
                        new Vector3(0, poleH + r * 0.7f, 0.1f),
                        0.0058f * s, Colors.Black));
                else if (sign.Template == "NoEntry")
                    Board(new Vector3(r * 1.25f, r * 0.34f, 0.03f),
                          new Vector3(0, poleH + r * 0.7f, 0.06f), red);
                else
                {
                    node.AddChild(SignLabel(t1 != "" ? t1 : "🚗🚗",
                        new Vector3(0, poleH + r * 0.7f, 0.1f),
                        0.0036f * s, Colors.Black));
                    var slash = new MeshInstance3D
                    {
                        Mesh = new BoxMesh
                            { Size = new Vector3(r * 1.7f, r * 0.16f, 0.03f) },
                        Position = new Vector3(0, poleH + r * 0.7f, 0.07f),
                        RotationDegrees = new Vector3(0, 0, -45),
                        MaterialOverride = red,
                    };
                    node.AddChild(slash);
                }
                if (t2 != "")
                    node.AddChild(SignLabel(t2,
                        new Vector3(0, poleH - 0.35f * s, 0.09f),
                        0.0032f * s, Colors.White));
                break;
            }
            default: // InfoBusStop / InfoHospital / InfoParking
            {
                float w = 1.15f * s, h = 1.15f * s;
                Pole(0, poleH);
                Board(new Vector3(w, h, 0.07f),
                      new Vector3(0, poleH + h / 2f, 0), blue);
                string sym = sign.Template switch
                {
                    "InfoHospital" => "H",
                    "InfoParking" => "P",
                    _ => "🚌",
                };
                node.AddChild(SignLabel(t1 != "" ? t1 : sym,
                    new Vector3(0, poleH + h * 0.62f, 0.08f),
                    0.0075f * s, Colors.White));
                if (t2 != "")
                    node.AddChild(SignLabel(t2,
                        new Vector3(0, poleH + h * 0.18f, 0.08f),
                        0.0034f * s, Colors.White));
                break;
            }
        }
        sign.Node = node;
        node.Visible = ItemEditorVisible(SelSign(sign));
        _signsRoot.AddChild(node);
    }

    SignData AddSignTemplate(string template, Vector3 pos, float rotY,
        string text, string text2, float size = 1f, float poleH = 3f)
    {
        var sign = new SignData
        {
            Pos = pos, RotY = rotY, Template = template,
            Text = text ?? "", Text2 = text2 ?? "",
            Size = size <= 0 ? 1f : size,
            PoleHeight = poleH <= 0 ? 3f : poleH,
        };
        _signs.Add(sign);
        RebuildSign(sign);
        return sign;
    }

    // ------------------------------------------ vegetation areas
    // Painted tree/bush/grass areas: DTO-persisted, deterministic
    // MultiMesh regen (same seed = same layout after load).
    public class VegAreaData
    {
        public string Id = Guid.NewGuid().ToString("N")[..8];
        public string Kind = "Tree"; // Tree / Bush / Grass
        public Vector3 Center;
        public float Radius = 12f;
        public float Density = 1f;   // 0.1..3 multiplier
        public string Species = "Mix"; // Mix or species name (Tree)
        public int Seed = 1234;
    }
    public class VegAreaDto
    {
        public string Id { get; set; } public string Kind { get; set; }
        public float[] Center { get; set; } public float Radius { get; set; }
        public float Density { get; set; } public string Species { get; set; }
        public int Seed { get; set; }
    }

    readonly List<VegAreaData> _vegAreas = new();
    Node3D _vegAreasRoot;

    float SurfaceHeightAt(Vector3 p)
    {
        foreach (var t in _terrains)
            if (t.ContainsWorld(p)) return t.HeightAtWorld(p);
        return 0f;
    }

    int VegAreaCount(VegAreaData a) => a.Kind switch
    {
        "Tree" => Math.Max(1, (int)(a.Radius * a.Radius * 0.045f * a.Density)),
        "Bush" => Math.Max(1, (int)(a.Radius * a.Radius * 0.35f * a.Density)),
        _ => Math.Max(1, (int)(a.Radius * a.Radius * 2.2f * a.Density)),
    };

    void RebuildVegAreas()
    {
        if (_vegAreasRoot == null)
        {
            _vegAreasRoot = new Node3D { Name = "VegetationAreas" };
            AddChild(_vegAreasRoot);
        }
        foreach (var c in _vegAreasRoot.GetChildren())
        { _vegAreasRoot.RemoveChild(c); c.Free(); }
        int treeCap = _quality switch { "Low" => 400, "High" => 2500, _ => 1200 };
        int treesUsed = 0;
        foreach (var a in _vegAreas)
        {
            var holder = new Node3D { Name = "Veg_" + a.Kind + "_" + a.Id };
            _vegAreasRoot.AddChild(holder);
            var rng = new Random(a.Seed ^ a.Id.GetHashCode());
            int count = VegAreaCount(a);
            var pts = new List<Vector3>();
            float minGap = a.Kind == "Tree" ? 3.2f : a.Kind == "Bush" ? 1.1f : 0f;
            int guard = count * 30;
            while (pts.Count < count && guard-- > 0)
            {
                float ang = (float)rng.NextDouble() * Mathf.Tau;
                float rr = a.Radius * Mathf.Sqrt((float)rng.NextDouble());
                var p = a.Center + new Vector3(
                    Mathf.Cos(ang) * rr, 0, Mathf.Sin(ang) * rr);
                p.Y = SurfaceHeightAt(p);
                if (minGap > 0 && pts.Any(q =>
                        new Vector2(q.X - p.X, q.Z - p.Z).Length() < minGap))
                    continue;
                pts.Add(p);
            }
            var aabb = new Aabb(a.Center - new Vector3(a.Radius, 2, a.Radius),
                                new Vector3(a.Radius * 2, 30, a.Radius * 2));
            if (a.Kind == "Tree")
            {
                var trees = pts.Take(Math.Max(0, treeCap - treesUsed))
                    .Select(p => (p, 0.8f + (float)rng.NextDouble() * 0.55f))
                    .ToList();
                treesUsed += trees.Count;
                if (a.Species != "Mix" && Species.ContainsKey(a.Species))
                    BuildTreeScatterSpecies(holder, trees, rng, aabb, a.Species);
                else
                    BuildTreeScatter(holder, trees, rng, aabb);
            }
            else if (a.Kind == "Bush")
                BuildGroundCover(holder, pts, rng, aabb);
            else
                BuildGrassScatter(holder, pts, rng, aabb);
        }
        UpdateStreaming(true);
    }

    // Single-species variant: temporarily weight PickSpecies by
    // building through the normal path with a fixed-species rng is
    // not possible, so group manually via a one-species call.
    void BuildTreeScatterSpecies(Node3D holder,
        List<(Vector3 Pos, float Scale)> trees, Random rng, Aabb aabb,
        string species)
    {
        // Reuse BuildTreeScatter but bias: swap weights, restore after.
        var saved = Species.ToDictionary(kv => kv.Key, kv => kv.Value.Weight);
        foreach (var kv in Species)
            kv.Value.Weight = kv.Key == species ? 1f : 0.0001f;
        BuildTreeScatter(holder, trees, rng, aabb);
        foreach (var kv in Species) kv.Value.Weight = saved[kv.Key];
    }

    VegAreaData PaintVegArea(string kind, Vector3 center, float radius,
        float density, string species, int seed)
    {
        var a = new VegAreaData
        {
            Kind = kind, Center = center,
            Radius = Mathf.Clamp(radius, 1f, 200f),
            Density = Mathf.Clamp(density, 0.1f, 3f),
            Species = string.IsNullOrEmpty(species) ? "Mix" : species,
            Seed = seed,
        };
        _vegAreas.Add(a);
        RebuildVegAreas();
        return a;
    }

    int EraseVegAreas(Vector3 center, float radius)
    {
        int before = _vegAreas.Count;
        _vegAreas.RemoveAll(a =>
            new Vector2(a.Center.X - center.X, a.Center.Z - center.Z)
                .Length() <= radius + a.Radius * 0.4f);
        if (_vegAreas.Count != before) RebuildVegAreas();
        return before - _vegAreas.Count;
    }

    // ------------------------------------------ placement helpers
    AssetDef FindDef(string name) => _assetDefs.FirstOrDefault(d =>
        string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));

    // Paint/scatter core (UI + MCP): place def in disc, min spacing.
    int ScatterAssets(AssetDef def, Vector3 center, float radius,
        int count, float minSpacing, int seed, bool alignSurface,
        float randomRot = 180f)
    {
        var rng = new Random(seed);
        int placed = 0, guard = count * 40;
        var pts = new List<Vector3>();
        bool wasBatch = _batchPlacing;
        _batchPlacing = true;
        while (placed < count && guard-- > 0)
        {
            float ang = (float)rng.NextDouble() * Mathf.Tau;
            float rr = radius * Mathf.Sqrt((float)rng.NextDouble());
            var p = center + new Vector3(Mathf.Cos(ang) * rr, 0,
                                         Mathf.Sin(ang) * rr);
            if (minSpacing > 0 && pts.Any(q =>
                    new Vector2(q.X - p.X, q.Z - p.Z).Length() < minSpacing))
                continue;
            p.Y = alignSurface ? SurfaceHeightAt(p) : center.Y;
            float rot = randomRot > 0
                ? (float)(rng.NextDouble() * 2 - 1) * randomRot : 0f;
            float sc = def.Scale * (0.85f + (float)rng.NextDouble() * 0.3f);
            PlaceAsset(def, p, rot, sc);
            pts.Add(p);
            placed++;
        }
        _batchPlacing = wasBatch;
        RefreshAssetList();
        UpdateStreaming(true);
        return placed;
    }

    int EraseAssetsInRadius(Vector3 center, float radius,
        bool includeVeg = true)
    {
        int removed = 0;
        for (int i = _placedAssets.Count - 1; i >= 0; i--)
        {
            var a = _placedAssets[i];
            if (a.Locked) continue;
            if (new Vector2(a.Pos.X - center.X, a.Pos.Z - center.Z)
                    .Length() <= radius)
            {
                a.Node?.QueueFree();
                _placedAssets.RemoveAt(i);
                removed++;
            }
        }
        if (includeVeg) removed += EraseVegAreas(center, radius);
        if (removed > 0) { RefreshAssetList(); MarkHierarchyDirty(); }
        return removed;
    }

    // Building row along a road: placed assets, individually editable.
    int PlaceBuildingRow(RoadData road, string[] defNames, string side,
        float spacing, float setback, float jitter, int seed,
        bool faceRoad = true)
    {
        var defs = defNames.Select(FindDef).Where(d => d != null).ToList();
        if (defs.Count == 0 || road == null || road.Nodes.Count < 2)
            return 0;
        var frames = RoadFrames(road, SampleSpline(road.Nodes));
        if (frames.Count < 2) return 0;
        float len = frames[^1].Dist;
        var sides = side switch
        {
            "Left" => new[] { -1f },
            "Right" => new[] { 1f },
            _ => new[] { -1f, 1f },
        };
        var rng = new Random(seed);
        int placed = 0;
        bool wasBatch = _batchPlacing;
        _batchPlacing = true;
        foreach (float sgn in sides)
            for (float d = spacing * 0.5f; d < len; d += spacing)
            {
                var f = FrameAt(frames, d);
                float off = sgn * (road.Width / 2f + setback
                    + (jitter > 0
                        ? (float)(rng.NextDouble() * 2 - 1) * jitter : 0));
                var pos = f.Point(off, 0);
                pos.Y = SurfaceHeightAt(pos);
                var def = defs[rng.Next(defs.Count)];
                float yaw = Mathf.RadToDeg(Mathf.Atan2(f.Dir.X, f.Dir.Z));
                float rot = faceRoad
                    ? yaw + (sgn > 0 ? -90f : 90f)
                    : yaw;
                rot += (float)(rng.NextDouble() * 2 - 1) * 6f;
                PlaceAsset(def, pos, rot, def.Scale);
                placed++;
            }
        _batchPlacing = wasBatch;
        RefreshAssetList();
        UpdateStreaming(true);
        MarkHierarchyDirty();
        return placed;
    }

    // Village cluster: houses/shops/stalls/trees around a centre.
    int PlaceVillageCluster(Vector3 center, float radius, int count,
        int seed)
    {
        string[] names =
        {
            "bd_tin_house", "bd_brick_house", "bd_house", "bd_shop",
            "bd_market_stall", "bd_teastall", "bd_tree",
            "bd_boundary_wall", "bd_electric_pole",
        };
        var defs = names.Select(FindDef).Where(d => d != null).ToList();
        if (defs.Count == 0) return 0;
        var rng = new Random(seed);
        int placed = 0, guard = count * 40;
        var pts = new List<Vector3>();
        bool wasBatch = _batchPlacing;
        _batchPlacing = true;
        while (placed < count && guard-- > 0)
        {
            float ang = (float)rng.NextDouble() * Mathf.Tau;
            float rr = radius * (0.25f + 0.75f *
                Mathf.Sqrt((float)rng.NextDouble()));
            var p = center + new Vector3(Mathf.Cos(ang) * rr, 0,
                                         Mathf.Sin(ang) * rr);
            if (pts.Any(q => new Vector2(q.X - p.X, q.Z - p.Z)
                    .Length() < 9f)) continue;
            p.Y = SurfaceHeightAt(p);
            var def = defs[rng.Next(defs.Count)];
            // face roughly toward cluster centre (village courtyard)
            float rot = Mathf.RadToDeg(Mathf.Atan2(
                center.X - p.X, center.Z - p.Z))
                + (float)(rng.NextDouble() * 2 - 1) * 25f;
            PlaceAsset(def, p, rot, def.Scale);
            pts.Add(p);
            placed++;
        }
        _batchPlacing = wasBatch;
        RefreshAssetList();
        UpdateStreaming(true);
        MarkHierarchyDirty();
        return placed;
    }

    // ------------------------------------------ editor tools
    // Paint / Scatter / Path / Array / Erase + vegetation brushes.
    // Active only while the Tools Pro panel tool is chosen; viewport
    // press/drag is intercepted before normal placement.
    string _proTool = ""; // "", Paint, Scatter, Path, Array, Erase,
                          // TreePaint, BushPaint, GrassPaint, VegErase
    Panel _proToolsPanel;
    OptionButton _proAssetOpt, _proSpeciesOpt, _proSignOpt;
    SpinBox _proRadius, _proSpacing, _proCount, _proDensity;
    CheckBox _proAlign;
    LineEdit _proSignText, _proSignText2;
    readonly List<Button> _proToolButtons = new();
    readonly List<Vector3> _pathPoints = new();
    Vector3 _lastPaintPos = new(1e9f, 0, 0);
    int _proSeed = 20261214;

    string ProAssetName =>
        _proAssetOpt != null && _proAssetOpt.Selected >= 0
            ? _proAssetOpt.GetItemText(_proAssetOpt.Selected) : "";

    void RefreshProAssetOptions()
    {
        if (_proAssetOpt == null) return;
        string keep = ProAssetName;
        _proAssetOpt.Clear();
        foreach (var d in _assetDefs) _proAssetOpt.AddItem(d.Name);
        for (int i = 0; i < _proAssetOpt.ItemCount; i++)
            if (_proAssetOpt.GetItemText(i) == keep)
                _proAssetOpt.Selected = i;
        if (_proAssetOpt.Selected < 0 && _proAssetOpt.ItemCount > 0)
        {
            int idx = _assetDefs.FindIndex(d => d.Name == "bd_tree");
            _proAssetOpt.Selected = idx >= 0 ? idx : 0;
        }
    }

    void SetProTool(string tool)
    {
        _proTool = _proTool == tool ? "" : tool;
        _pathPoints.Clear();
        foreach (var b in _proToolButtons)
            b.ButtonPressed = b.Text == _proTool;
        if (_proTool != "")
            SetStatus(_proTool switch
            {
                "Paint" => "PAINT: drag ground-e asset bosbe (spacing onujayi). Esc/off = panel button abar click.",
                "Scatter" => "SCATTER: click = radius-er moddhe N asset random bosbe.",
                "Path" => "PATH: click click point dao, Enter/double-click = spline borabor asset bosbe.",
                "Array" => "ARRAY: age model select koro, tarpor click = linear/grid copy bosbe.",
                "Erase" => "ERASE: drag = radius-er asset + vegetation muche jabe (locked bade).",
                "TreePaint" => "TREE PAINT: drag = gachher area bosbe (species mix).",
                "BushPaint" => "BUSH PAINT: drag = jhop area bosbe.",
                "GrassPaint" => "GRASS PAINT: drag = ghas density area bosbe.",
                "VegErase" => "VEG ERASE: drag = vegetation area muche jabe.",
                _ => _proTool,
            });
    }

    bool TryProToolPress(Vector2 mouse)
    {
        if (_proTool == "") return false;
        var gp = GroundPoint(mouse, 0f);
        var center = new Vector3(gp.X, 0, gp.Z);
        float radius = (float)_proRadius.Value;
        float spacing = (float)_proSpacing.Value;
        int count = (int)_proCount.Value;
        bool align = _proAlign.ButtonPressed;
        switch (_proTool)
        {
            case "Paint":
            {
                var def = FindDef(ProAssetName);
                if (def == null) { SetStatus("Paint: asset select koro."); return true; }
                _lastPaintPos = center;
                PaintAt(def, center, spacing, align);
                BeginToolDrag("Paint", mouse, m =>
                {
                    var p = GroundPoint(m, 0f);
                    var c = new Vector3(p.X, 0, p.Z);
                    if (c.DistanceTo(_lastPaintPos) >= Math.Max(0.5f, spacing))
                    {
                        _lastPaintPos = c;
                        PaintAt(def, c, spacing, align);
                    }
                }, () => { });
                return true;
            }
            case "Scatter":
            {
                var def = FindDef(ProAssetName);
                if (def == null) { SetStatus("Scatter: asset select koro."); return true; }
                PushUndo();
                int n = ScatterAssets(def, center, radius, count,
                    spacing, _proSeed++, align);
                SetStatus($"Scatter: {n} x {def.Name} boslo (radius {radius:0}m).");
                return true;
            }
            case "Path":
            {
                if (Input.IsMouseButtonPressed(MouseButton.Left)
                    && _pathPoints.Count > 0
                    && center.DistanceTo(_pathPoints[^1]) < 0.5f)
                {
                    FinishPathTool();
                    return true;
                }
                _pathPoints.Add(center);
                SetStatus($"Path point {_pathPoints.Count} - Enter ba shesh point-e abar click = bosao, Esc = cancel.");
                return true;
            }
            case "Array":
            {
                if (_selectedAsset == null)
                {
                    SetStatus("Array: age ekta placed model select koro.");
                    return true;
                }
                PushUndo();
                int n = ArraySelected(count, spacing);
                SetStatus($"Array: {n} copy boslo.");
                return true;
            }
            case "Erase":
            {
                EraseAssetsInRadius(center, radius);
                BeginToolDrag("Erase", mouse, m =>
                {
                    var p = GroundPoint(m, 0f);
                    EraseAssetsInRadius(new Vector3(p.X, 0, p.Z), radius);
                }, () => { });
                return true;
            }
            case "TreePaint": case "BushPaint": case "GrassPaint":
            {
                string kind = _proTool[..^5]; // Tree/Bush/Grass
                string species = _proSpeciesOpt.GetItemText(
                    Math.Max(0, _proSpeciesOpt.Selected));
                float density = (float)_proDensity.Value;
                PushUndo();
                PaintVegArea(kind, center, radius, density, species,
                    _proSeed++);
                _lastPaintPos = center;
                BeginToolDrag(_proTool, mouse, m =>
                {
                    var p = GroundPoint(m, 0f);
                    var c = new Vector3(p.X, 0, p.Z);
                    if (c.DistanceTo(_lastPaintPos) >= radius * 0.9f)
                    {
                        _lastPaintPos = c;
                        PaintVegArea(kind, c, radius, density, species,
                            _proSeed++);
                    }
                }, () => { });
                SetStatus($"{kind} paint area boslo (radius {radius:0}m).");
                return true;
            }
            case "VegErase":
            {
                PushUndo();
                EraseVegAreas(center, radius);
                BeginToolDrag("VegErase", mouse, m =>
                {
                    var p = GroundPoint(m, 0f);
                    EraseVegAreas(new Vector3(p.X, 0, p.Z), radius);
                }, () => { });
                return true;
            }
        }
        return false;
    }

    void PaintAt(AssetDef def, Vector3 center, float spacing, bool align)
    {
        // one asset per brush step, jittered inside spacing*0.4
        var rng = new Random(_proSeed++);
        var p = center + new Vector3(
            (float)(rng.NextDouble() * 2 - 1) * spacing * 0.2f, 0,
            (float)(rng.NextDouble() * 2 - 1) * spacing * 0.2f);
        p.Y = align ? SurfaceHeightAt(p) : 0f;
        bool wasBatch = _batchPlacing;
        _batchPlacing = true;
        PlaceAsset(def, p, (float)rng.NextDouble() * 360f, def.Scale);
        _batchPlacing = wasBatch;
        RefreshAssetList();
    }

    void FinishPathTool()
    {
        if (_pathPoints.Count < 2)
        {
            SetStatus("Path: kompokkhe 2 point lagbe.");
            _pathPoints.Clear();
            return;
        }
        var def = FindDef(ProAssetName);
        if (def == null) { SetStatus("Path: asset select koro."); return; }
        PushUndo();
        float spacing = Math.Max(0.5f, (float)_proSpacing.Value);
        bool align = _proAlign.ButtonPressed;
        int placed = 0;
        bool wasBatch = _batchPlacing;
        _batchPlacing = true;
        float carry = 0;
        for (int i = 1; i < _pathPoints.Count; i++)
        {
            var a = _pathPoints[i - 1]; var b = _pathPoints[i];
            float segLen = a.DistanceTo(b);
            float yaw = Mathf.RadToDeg(Mathf.Atan2(b.X - a.X, b.Z - a.Z));
            for (float d = carry; d <= segLen; d += spacing)
            {
                var p = a.Lerp(b, segLen > 0 ? d / segLen : 0);
                p.Y = align ? SurfaceHeightAt(p) : 0f;
                PlaceAsset(def, p, yaw, def.Scale);
                placed++;
            }
            carry = spacing - (segLen - carry) % spacing;
            if (carry >= spacing) carry = 0;
        }
        _batchPlacing = wasBatch;
        _pathPoints.Clear();
        RefreshAssetList();
        UpdateStreaming(true);
        SetStatus($"Path: {placed} x {def.Name} spline borabor boslo.");
    }

    // Linear array along +X from selected, grid when count > 10
    // (rows of 10). Returns copies placed (excluding original).
    int ArraySelected(int count, float spacing)
    {
        if (_selectedAsset == null || count <= 0) return 0;
        var src = _selectedAsset;
        var def = FindDef(src.DefName);
        if (def == null) return 0;
        int cols = count > 10 ? 10 : count;
        int placed = 0;
        bool wasBatch = _batchPlacing;
        _batchPlacing = true;
        for (int i = 1; i <= count; i++)
        {
            int col = i % cols, row = i / cols;
            var p = src.Pos + new Vector3(col * spacing, 0, row * spacing);
            PlaceAsset(def, p, src.RotY, src.Scale,
                src.TexturePath, src.TintHex, src.TexScale);
            placed++;
        }
        _batchPlacing = wasBatch;
        RefreshAssetList();
        UpdateStreaming(true);
        return placed;
    }

    // ------------------------------------------ workspaces
    string _workspace = "Road";
    readonly List<Button> _workspaceButtons = new();
    static readonly Dictionary<string, string[]> WorkspaceItems = new()
    {
        ["Road"] = new[] { "Select", "Road", "Prefab", "Sign", "Trigger", "Ramp Connect" },
        ["Environment"] = new[]
            { "Select", "Bezier Patch", "Terrain", "Water", "Model" },
        ["Infrastructure"] = new[] { "Select", "Model", "Sign", "Trigger" },
    };

    void SetWorkspace(string ws)
    {
        if (!WorkspaceItems.ContainsKey(ws)) return;
        _workspace = ws;
        foreach (var b in _workspaceButtons)
            b.ButtonPressed = b.Text.StartsWith(ws);
        var visible = WorkspaceItems[ws];
        foreach (var (btn, item) in _itemButtons)
            btn.Visible = visible.Contains(item);
        // contextual panels per studio
        if (_proToolsPanel != null)
            _proToolsPanel.Visible = ws != "Road";
        SetStatus(ws switch
        {
            "Road" => "ROAD STUDIO: roads, bridges, junctions, signs, triggers.",
            "Environment" => "ENVIRONMENT STUDIO: terrain, water, vegetation paint, models.",
            _ => "INFRASTRUCTURE STUDIO: buildings, signs, utilities, paint/scatter tools.",
        });
    }

    int WorkspaceVisibleItemCount() =>
        _itemButtons.Where(t => t.Btn.Visible)
            .Select(t => t.Item).Distinct().Count();

    // ------------------------------------------ UI
    void InitRoadsidePro(Control root)
    {
        // workspace tabs (top centre, under top bar)
        var tabs = MakePanel(new Rect2(470, 78, 660, 34));
        root.AddChild(tabs);
        string[] wsNames = { "Road Studio", "Environment Studio",
                             "Infrastructure Studio" };
        for (int i = 0; i < wsNames.Length; i++)
        {
            string ws = wsNames[i].Split(' ')[0];
            var b = new Button
            {
                Text = wsNames[i], ToggleMode = true,
                Position = new Vector2(6 + i * 218, 4),
                Size = new Vector2(212, 26),
                TooltipText = "Workspace: " + wsNames[i],
            };
            b.Pressed += () => SetWorkspace(ws);
            tabs.AddChild(b);
            _workspaceButtons.Add(b);
        }

        _proToolsPanel = MakePanel(new Rect2(238, 118, 300, 560));
        _proToolsPanel.Visible = false;
        root.AddChild(_proToolsPanel);
        var p = _proToolsPanel;
        MakeHeader("TOOLS PRO", new Vector2(12, 8), p);
        string[] tools =
        {
            "Paint", "Scatter", "Path", "Array", "Erase",
            "TreePaint", "BushPaint", "GrassPaint", "VegErase",
        };
        for (int i = 0; i < tools.Length; i++)
        {
            string tool = tools[i];
            var b = new Button
            {
                Text = tool, ToggleMode = true,
                Position = new Vector2(12 + (i % 3) * 94, 36 + (i / 3) * 34),
                Size = new Vector2(90, 30),
                TooltipText = "Tool: " + tool,
            };
            b.AddThemeFontSizeOverride("font_size", 12);
            b.Pressed += () => SetProTool(tool);
            p.AddChild(b);
            _proToolButtons.Add(b);
        }
        float y = 146;
        MakeLabel("Asset:", new Vector2(12, y), p, 12);
        _proAssetOpt = new OptionButton
            { Position = new Vector2(70, y - 4), Size = new Vector2(218, 28) };
        p.AddChild(_proAssetOpt);
        y += 36;
        MakeLabel("Species:", new Vector2(12, y), p, 12);
        _proSpeciesOpt = new OptionButton
            { Position = new Vector2(70, y - 4), Size = new Vector2(218, 28) };
        _proSpeciesOpt.AddItem("Mix");
        foreach (var sp in TreeSpecies) _proSpeciesOpt.AddItem(sp);
        p.AddChild(_proSpeciesOpt);
        y += 38;
        SpinBox Spin(string label, float val, float min, float max,
            float step)
        {
            MakeLabel(label, new Vector2(12, y), p, 12);
            var s = new SpinBox
            {
                MinValue = min, MaxValue = max, Step = step, Value = val,
                Position = new Vector2(150, y - 4), Size = new Vector2(110, 26),
            };
            p.AddChild(s);
            y += 32;
            return s;
        }
        _proRadius = Spin("Radius (m)", 14, 1, 200, 1);
        _proSpacing = Spin("Spacing (m)", 6, 0.5f, 100, 0.5f);
        _proCount = Spin("Count", 24, 1, 500, 1);
        _proDensity = Spin("Veg density", 1, 0.1f, 3, 0.1f);
        _proAlign = new CheckBox
        {
            Text = "Align to surface (terrain height)",
            Position = new Vector2(12, y), ButtonPressed = true,
        };
        p.AddChild(_proAlign);
        y += 36;
        MakeHeader("BUILDINGS", new Vector2(12, y), p); y += 28;
        MakeButton("Building Row (selected road)", new Vector2(12, y), p,
            () =>
            {
                if (_currentRoad == null)
                { SetStatus("Building Row: age road select koro."); return; }
                PushUndo();
                int n = PlaceBuildingRow(_currentRoad,
                    new[] { "bd_concrete_building", "bd_brick_house",
                            "bd_shop", "bd_market_stall", "bd_tin_house" },
                    "Both", Math.Max(8f, (float)_proSpacing.Value * 2.5f),
                    7f, 2f, _proSeed++);
                SetStatus($"Building Row: {n} building boslo {_currentRoad.Name} pashe.");
            });
        y += 36;
        MakeButton("Village Cluster (camera centre)", new Vector2(12, y), p,
            () =>
            {
                PushUndo();
                int n = PlaceVillageCluster(
                    new Vector3(_camTarget.X, 0, _camTarget.Z),
                    (float)_proRadius.Value * 2.5f,
                    (int)_proCount.Value, _proSeed++);
                SetStatus($"Village Cluster: {n} house/shop/tree boslo.");
            });
        y += 42;
        MakeHeader("SIGN TEMPLATE", new Vector2(12, y), p); y += 28;
        _proSignOpt = new OptionButton
            { Position = new Vector2(12, y), Size = new Vector2(276, 28) };
        foreach (var t in SignTemplates) _proSignOpt.AddItem(t);
        p.AddChild(_proSignOpt);
        y += 34;
        _proSignText = new LineEdit
        {
            Position = new Vector2(12, y), Size = new Vector2(276, 30),
            Text = "ঢাকা ১০ কিমি", PlaceholderText = "Line 1 (Bangla/English)",
        };
        p.AddChild(_proSignText);
        y += 36;
        _proSignText2 = new LineEdit
        {
            Position = new Vector2(12, y), Size = new Vector2(276, 30),
            Text = "Dhaka 10 km →", PlaceholderText = "Line 2",
        };
        p.AddChild(_proSignText2);
        y += 38;
        MakeButton("Place Sign (camera centre)", new Vector2(12, y), p,
            () =>
            {
                PushUndo();
                string tpl = SignTemplates[
                    Math.Max(0, _proSignOpt.Selected)];
                var sign = AddSignTemplate(tpl,
                    new Vector3(_camTarget.X, 0, _camTarget.Z),
                    0f, _proSignText.Text, _proSignText2.Text);
                _selectedSign = sign;
                SetStatus($"Sign template {tpl} boslo - drag move, R rotate.");
            });
        MakeButton("Apply to Selected Sign", new Vector2(150, y), p,
            () =>
            {
                if (_selectedSign == null)
                { SetStatus("Age sign select koro."); return; }
                PushUndo();
                _selectedSign.Template = SignTemplates[
                    Math.Max(0, _proSignOpt.Selected)];
                _selectedSign.Text = _proSignText.Text;
                _selectedSign.Text2 = _proSignText2.Text;
                RebuildSign(_selectedSign);
                SetStatus("Sign template apply holo.");
            });
        RefreshProAssetOptions();
        SetWorkspace("Road");
    }

    // ------------------------------------------ screenshot demos
    void ShowSignTemplatesDemo()
    {
        SetWorkspace("Infrastructure");
        _proToolsPanel.Visible = true;
        (string tpl, string t1, string t2)[] demo =
        {
            ("WarningBend", "", "সামনে বাঁক"),
            ("WarningSchool", "", "স্কুল"),
            ("SpeedLimit", "40", ""),
            ("DirectionBoard", "ঢাকা ১০ কিমি", "Dhaka 10 km"),
            ("NoEntry", "", ""),
            ("InfoBusStop", "", "বাস স্টপ"),
            ("InfoHospital", "", "হাসপাতাল"),
            ("InfoParking", "", "পার্কিং"),
        };
        for (int i = 0; i < demo.Length; i++)
            AddSignTemplate(demo[i].tpl,
                new Vector3(40 + i * 6f, 0, 140), 0f,
                demo[i].t1, demo[i].t2,
                demo[i].tpl == "DirectionBoard" ? 1.15f : 1.3f);
        _camTarget = new Vector3(60, 2, 140);
        _camDist = 34f; _camYaw = 0f; _camPitch = -0.24f;
        UpdateCamera();
        SetStatus("Sign templates: direction (Bangla+English), warning, regulatory, informatory.");
    }

    void ShowPaintScatterDemo()
    {
        SetWorkspace("Environment");
        _proToolsPanel.Visible = true;
        SetProTool("TreePaint");
        PaintVegArea("Tree", new Vector3(-38, 0, 30), 18, 1.2f, "Mix", 777);
        PaintVegArea("Bush", new Vector3(-16, 0, 38), 12, 1f, "Mix", 778);
        PaintVegArea("Grass", new Vector3(-28, 0, 22), 22, 1f, "Mix", 779);
        var tree = FindDef("bd_tree");
        if (tree != null)
            ScatterAssets(tree, new Vector3(18, 0, 34), 16, 14, 5f,
                4242, true);
        _camTarget = new Vector3(-10, 0, 28);
        _camDist = 72f; _camYaw = -0.6f; _camPitch = -0.55f;
        UpdateCamera();
        SetStatus("Paint/Scatter: tree+bush+grass paint areas, asset scatter.");
    }

    void ShowBuildingRowDemo()
    {
        SetWorkspace("Infrastructure");
        _proToolsPanel.Visible = true;
        var road = new RoadData
        {
            Name = "RowDemo", Width = 7.5f,
            Nodes = new List<Vector3>
            {
                new(-70, 0, 78), new(-25, 0, 70), new(25, 0, 72),
                new(70, 0, 82),
            },
        };
        _roads.Add(road);
        _currentRoad = road;
        EnsureRoadside(road).Add(DefaultRoadside("Transformer"));
        var drop = DefaultRoadside("ServiceDropCable");
        EnsureRoadside(road).Add(drop);
        PlaceBuildingRow(road,
            new[] { "bd_concrete_building", "bd_brick_house", "bd_shop",
                    "bd_market_stall", "bd_tin_house" },
            "Both", 17f, 7f, 2f, 99);
        RebuildRoads();
        _camTarget = new Vector3(0, 0, 74);
        _camDist = 78f; _camYaw = -0.5f; _camPitch = -0.52f;
        UpdateCamera();
        SetStatus("Building Row + transformer + service-drop cables.");
    }
}
