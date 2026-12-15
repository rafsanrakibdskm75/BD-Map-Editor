using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// v2.17.0 Road Type & Lane Type Pro (v2.17.0):
// road classification presets (14 classes) separate from geometry,
// lane configurations (Single..6+6/Custom) with per-lane type/width/
// direction/speed/enabled, visual cross-section editor with top-view
// preview, median geometry + barrier, special-lane tint bands,
// sidewalk/curb/drainage/cycle-path/bus-bay elements, variable width
// along spline (node width scales) + junction taper, auto markings
// from lane config (manual Markings layer override preserved).
// Integrates with existing spline generator; no second generator.
public partial class Main
{
    public class LaneDef
    {
        public string Type = "Driving";
        public float Width = 3.5f;
        public string Direction = "Forward"; // Forward/Backward/Both
        public int SpeedLimit = 60;
        public bool Enabled = true;
        public string ColorHex = "";
        public LaneDef Clone() => (LaneDef)MemberwiseClone();
    }

    public static readonly string[] LaneTypes =
    {
        "Driving", "Overtaking", "Slow", "Fast", "Bus", "BRT",
        "Bicycle", "Motorcycle", "Parking", "Emergency",
        "Acceleration", "Deceleration", "Merging", "Exit", "Entry",
        "Turning", "UTurn", "Truck",
    };

    // Configurable editor defaults (not claimed BD engineering std).
    public static float LaneDefaultWidth(string type) => type switch
    {
        "Bicycle" => 1.5f, "Motorcycle" => 2.0f, "Parking" => 2.5f,
        "Emergency" => 2.5f, "Bus" or "BRT" => 3.5f,
        "Truck" or "Fast" or "Overtaking" => 3.75f,
        "Slow" => 3.25f, _ => 3.5f,
    };

    static int LaneDefaultSpeed(string type) => type switch
    {
        "Bicycle" => 20, "Parking" => 10, "Slow" => 40,
        "Bus" or "BRT" => 50, "Fast" or "Overtaking" => 100,
        "Truck" => 60, "Emergency" => 80, _ => 60,
    };

    static Color LaneTypeColor(string type) => type switch
    {
        "Bus" => new Color(0.65f, 0.22f, 0.18f),
        "BRT" => new Color(0.55f, 0.16f, 0.35f),
        "Bicycle" => new Color(0.16f, 0.5f, 0.28f),
        "Motorcycle" => new Color(0.15f, 0.45f, 0.5f),
        "Parking" => new Color(0.42f, 0.44f, 0.48f),
        "Emergency" => new Color(0.75f, 0.6f, 0.15f),
        "Fast" or "Overtaking" => new Color(0.2f, 0.35f, 0.65f),
        "Slow" or "Truck" => new Color(0.45f, 0.38f, 0.25f),
        "Turning" or "UTurn" => new Color(0.6f, 0.45f, 0.15f),
        _ => new Color(0.28f, 0.3f, 0.34f),
    };

    public static readonly string[] RoadClasses =
    {
        "Village", "District", "Regional", "National", "Expressway",
        "Urban", "Industrial", "Concrete", "Service", "Access",
        "Bridge", "Flyover", "Tunnel", "Ramp",
    };

    public static readonly string[] LaneConfigs =
    {
        "Single", "TwoWaySingle", "1+1", "2+1", "2+2", "3+3",
        "4+4", "6+6", "Custom",
    };

    // class -> (config, divided, median, shoulder, surface, speed)
    static (string Cfg, bool Div, float Median, float Shoulder,
        string Surface, int Speed) RoadClassPreset(string cls) => cls switch
    {
        "Village" => ("TwoWaySingle", false, 0f, 0.5f, "Brick", 30),
        "District" => ("1+1", false, 0f, 1.0f, "Asphalt", 50),
        "Regional" => ("1+1", false, 0f, 1.5f, "Asphalt", 70),
        "National" => ("2+2", true, 2.0f, 2.0f, "Asphalt", 80),
        "Expressway" => ("3+3", true, 3.0f, 2.5f, "Asphalt HD", 100),
        "Urban" => ("2+2", false, 0f, 0.5f, "Asphalt", 40),
        "Industrial" => ("1+1", false, 0f, 1.5f, "Concrete", 40),
        "Concrete" => ("1+1", false, 0f, 0.75f, "Concrete", 50),
        "Service" => ("1+1", false, 0f, 0.5f, "Asphalt", 30),
        "Access" => ("Single", false, 0f, 0.5f, "Dirt", 20),
        "Bridge" => ("1+1", false, 0f, 1.0f, "Concrete", 60),
        "Flyover" => ("2+2", true, 1.5f, 1.5f, "Concrete", 70),
        "Tunnel" => ("1+1", true, 1.0f, 1.0f, "Concrete", 60),
        "Ramp" => ("Single", false, 0f, 1.0f, "Asphalt", 40),
        _ => ("1+1", false, 0f, 1.0f, "Asphalt", 50),
    };

    static LaneDef MakeLane(string type, string dir, int speed = 0) =>
        new()
        {
            Type = type, Direction = dir,
            Width = LaneDefaultWidth(type),
            SpeedLimit = speed > 0 ? speed : LaneDefaultSpeed(type),
        };

    // Lane list left->right. Forward group first, then Backward
    // (matches cross-section preview Lane1-> ... <-LaneN).
    static List<LaneDef> LanesForConfig(string cfg, int speed = 60)
    {
        var lanes = new List<LaneDef>();
        void Add(int n, string dir, string type = "Driving")
        {
            for (int i = 0; i < n; i++) lanes.Add(MakeLane(type, dir, speed));
        }
        switch (cfg)
        {
            case "Single": Add(1, "Forward"); break;
            case "TwoWaySingle":
                lanes.Add(new LaneDef
                {
                    Type = "Driving", Direction = "Both",
                    Width = 3.0f, SpeedLimit = Math.Min(speed, 30),
                });
                break;
            case "1+1": Add(1, "Forward"); Add(1, "Backward"); break;
            case "2+1": Add(2, "Forward"); Add(1, "Backward"); break;
            case "2+2": Add(2, "Forward"); Add(2, "Backward"); break;
            case "3+3": Add(3, "Forward"); Add(3, "Backward"); break;
            case "4+4": Add(4, "Forward"); Add(4, "Backward"); break;
            case "6+6": Add(6, "Forward"); Add(6, "Backward"); break;
            default: Add(1, "Forward"); Add(1, "Backward"); break;
        }
        return lanes;
    }

    static float ShoulderL(RoadData r) =>
        r.ShoulderLeft >= 0 ? r.ShoulderLeft : r.ShoulderWidth;
    static float ShoulderR(RoadData r) =>
        r.ShoulderRight >= 0 ? r.ShoulderRight : r.ShoulderWidth;

    // Carriageway width = shoulders + lanes + median (ribbon width).
    static float CrossCarriageWidth(RoadData r)
    {
        if (r.Lanes == null || r.Lanes.Count == 0) return r.Width;
        float w = ShoulderL(r) + ShoulderR(r)
            + r.Lanes.Where(l => l.Enabled).Sum(l => l.Width);
        if (r.Divided) w += Math.Max(0f, r.MedianWidth);
        return Math.Max(1.5f, w);
    }

    // Full cross-section incl. side elements (both sides).
    static float CrossTotalWidth(RoadData r) =>
        CrossCarriageWidth(r) + 2f * (r.SidewalkWidth + r.CurbWidth
            + r.DrainageWidth + r.CyclePathWidth) + r.BusBayWidth;

    // Lane centre offsets (left->right), median inserted between the
    // forward and backward groups when divided.
    static List<(LaneDef Lane, float Center, float Left, float Right)>
        LaneLayout(RoadData r)
    {
        var result = new List<(LaneDef, float, float, float)>();
        if (r.Lanes == null) return result;
        float total = CrossCarriageWidth(r);
        float x = -total / 2f + ShoulderL(r);
        bool medianDone = false;
        foreach (var lane in r.Lanes)
        {
            if (!lane.Enabled) continue;
            if (r.Divided && !medianDone && lane.Direction == "Backward")
            {
                x += Math.Max(0f, r.MedianWidth);
                medianDone = true;
            }
            result.Add((lane, x + lane.Width / 2f, x, x + lane.Width));
            x += lane.Width;
        }
        return result;
    }

    static float MedianCenterOffset(RoadData r)
    {
        var layout = LaneLayout(r);
        var lastFwd = layout.LastOrDefault(t => t.Lane.Direction != "Backward");
        return lastFwd.Lane == null ? 0f
            : lastFwd.Right + Math.Max(0f, r.MedianWidth) / 2f;
    }

    string DeriveRoadClass(RoadData r)
    {
        if (!string.IsNullOrEmpty(r.RoadClass)
            && RoadClasses.Contains(r.RoadClass)) return r.RoadClass;
        if (r.Bridge) return "Bridge";
        return r.Width >= 14f ? "National"
            : r.Width >= 9f ? "Regional"
            : r.Width <= 4.5f ? "Village" : "District";
    }

    void EnsureLanes(RoadData road)
    {
        if (road.Lanes != null && road.Lanes.Count > 0) return;
        string cls = DeriveRoadClass(road);
        var p = RoadClassPreset(cls);
        road.RoadClass = cls;
        road.LaneConfig = string.IsNullOrEmpty(road.LaneConfig)
            ? p.Cfg : road.LaneConfig;
        road.Lanes = LanesForConfig(road.LaneConfig, p.Speed);
        if (road.ShoulderLeft < 0 && road.ShoulderWidth <= 0)
            road.ShoulderWidth = p.Shoulder;
    }

    // Apply classification preset: lane config, median, shoulders,
    // surface + marking/roadside defaults (BD preset where mapped).
    void ApplyRoadClass(RoadData road, string cls, bool pushUndo = true)
    {
        if (!RoadClasses.Contains(cls))
        {
            SetStatus($"Unknown road class '{cls}'.");
            return;
        }
        if (pushUndo) PushUndo();
        var p = RoadClassPreset(cls);
        road.RoadClass = cls;
        road.LaneConfig = p.Cfg;
        road.Divided = p.Div;
        road.MedianWidth = p.Median;
        road.MedianBarrier = p.Div && cls is "Expressway" or "Flyover";
        road.ShoulderWidth = p.Shoulder;
        road.ShoulderLeft = p.Shoulder;
        road.ShoulderRight = p.Shoulder;
        road.Surface = p.Surface;
        road.Lanes = LanesForConfig(p.Cfg, p.Speed);
        if (cls == "Urban")
        {
            road.SidewalkWidth = Math.Max(road.SidewalkWidth, 2f);
            road.CurbWidth = 0.25f;
            road.DrainageWidth = 0.6f;
            road.BusBayWidth = 3f;
            // outer lanes become bus + cycle friendly
            road.Lanes.Insert(0, MakeLane("Bicycle", "Forward"));
            road.Lanes.Add(MakeLane("Parking", "Backward"));
            road.LaneConfig = "Custom";
        }
        if (cls == "Industrial")
            foreach (var l in road.Lanes)
            { l.Type = "Truck"; l.Width = LaneDefaultWidth("Truck"); }
        if (cls == "Village")
            foreach (var l in road.Lanes) l.Width = 2.75f;
        if (cls is "Bridge" or "Flyover") road.Bridge = true;
        if (cls == "Tunnel")
        {
            road.Flags = string.IsNullOrEmpty(road.Flags)
                ? "Tunnel" : road.Flags + ",Tunnel";
        }
        NormalizeRoadWidth(road);
        // marking + roadside defaults: reuse BD preset for mapped
        // classes, else auto markings from lane config
        if (cls is "Village" or "District" or "Regional"
            or "National" or "Urban")
        {
            ApplyBdPreset(road, cls, pushUndo: false);
            NormalizeRoadWidth(road); // preset may touch lane fields
        }
        else
        {
            AutoMarkingsFromLanes(road);
            RebuildRoadOnly(road);
        }
        MarkDirty();
        SetStatus($"Road class {cls}: {road.LaneConfig}, " +
            $"{(road.Divided ? "divided" : "undivided")}, " +
            $"total {CrossTotalWidth(road):0.0} m.");
    }

    void ApplyLaneConfig(RoadData road, string cfg, bool pushUndo = true)
    {
        if (!LaneConfigs.Contains(cfg)) return;
        if (pushUndo) PushUndo();
        EnsureLanes(road);
        int speed = road.Lanes.FirstOrDefault()?.SpeedLimit ?? 60;
        road.LaneConfig = cfg;
        if (cfg != "Custom") road.Lanes = LanesForConfig(cfg, speed);
        NormalizeRoadWidth(road);
        RebuildRoadOnly(road);
        MarkDirty();
    }

    // Auto markings from lane relationships. Replaces Markings layer
    // only when explicitly applied (preset/config button/MCP), so
    // manual marking edits are preserved otherwise.
    void AutoMarkingsFromLanes(RoadData road)
    {
        EnsureLanes(road);
        var layout = LaneLayout(road);
        var marks = new List<MarkingEntry>();
        MarkingEntry M(string t, float off = 0f)
        {
            var m = DefaultMarking(t); m.Offset = off; marks.Add(m);
            return m;
        }
        float carriageHalf = CrossCarriageWidth(road) / 2f;
        // edge lines inside shoulders
        var edge = M("EdgeLine",
            carriageHalf - Math.Min(ShoulderL(road), ShoulderR(road)) - 0.2f);
        edge.Side = "Both";
        // boundaries between adjacent lanes
        for (int i = 0; i + 1 < layout.Count; i++)
        {
            var a = layout[i]; var b = layout[i + 1];
            float boundary = a.Right;
            bool directionChange = a.Lane.Direction != b.Lane.Direction
                && a.Lane.Direction != "Both" && b.Lane.Direction != "Both";
            if (directionChange)
            {
                if (road.Divided)
                {
                    // lines flanking the median
                    M("EdgeLine", Math.Abs(boundary) + 0.2f).Side =
                        boundary < 0 ? "Left" : "Right";
                    M("EdgeLine", Math.Abs(b.Left) - 0.2f).Side =
                        b.Left < 0 ? "Left" : "Right";
                }
                else if (layout.Count >= 4)
                    M("DoubleYellow", boundary);
                else
                    M("CenterBroken", boundary);
            }
            else
            {
                var d = M("LaneDivider", boundary);
                d.DashOn = 3f; d.DashOff = 3f;
            }
        }
        if (layout.Count == 1 && layout[0].Lane.Direction == "Both")
            M("CenterBroken", layout[0].Center);
        // arrows per driving lane direction
        foreach (var (lane, center, _, _) in layout)
        {
            if (lane.Type is "Bicycle" or "Parking" or "Emergency")
                continue;
            var ar = M("ArrowStraight", center);
            ar.Interval = 60f;
            ar.Reverse = lane.Direction == "Backward";
        }
        road.Markings = marks;
    }

    // ------------------------------------------------------ geometry
    static float RoadWidthScaleAt(RoadData road, int i, int count)
    {
        if (road == null || count < 2) return 1f;
        float t = i / (float)(count - 1);
        float scale = 1f;
        if (road.NodeWidthScales != null
            && road.NodeWidthScales.Length == road.Nodes.Count
            && road.Nodes.Count >= 2)
        {
            float pos = t * (road.Nodes.Count - 1);
            int a = Math.Clamp((int)pos, 0, road.Nodes.Count - 2);
            float f = pos - a;
            scale = Mathf.Lerp(road.NodeWidthScales[a],
                road.NodeWidthScales[a + 1], f);
        }
        // junction taper: blend toward connected road width at ends
        if (road.TaperStart != 1f && t < 0.15f)
            scale *= Mathf.Lerp(road.TaperStart, 1f, t / 0.15f);
        if (road.TaperEnd != 1f && t > 0.85f)
            scale *= Mathf.Lerp(1f, road.TaperEnd, (t - 0.85f) / 0.15f);
        return Mathf.Clamp(scale, 0.3f, 2.5f);
    }

    void ComputeJunctionTaper(RoadData road)
    {
        road.TaperStart = 1f; road.TaperEnd = 1f;
        if (road.Nodes.Count < 2 || road.Width <= 0) return;
        foreach (var other in _roads)
        {
            if (other == road || other.Nodes.Count < 2) continue;
            float ratio = Mathf.Clamp(other.Width / road.Width, 0.5f, 1.6f);
            if (Math.Abs(ratio - 1f) < 0.15f) continue;
            foreach (var end in new[] { other.Nodes[0], other.Nodes[^1] })
            {
                if (road.Nodes[0].DistanceTo(end) < 8f)
                    road.TaperStart = ratio;
                if (road.Nodes[^1].DistanceTo(end) < 8f)
                    road.TaperEnd = ratio;
            }
        }
    }

    // Median + special lane tints + cross-section side elements.
    // Named nodes so GLB/OBJ export and tests see them distinctly.
    void BuildCrossSectionExtras(Node3D holder, RoadData road,
        List<Vector3> pts)
    {
        if (road.Lanes == null || road.Lanes.Count == 0) return;
        var layout = LaneLayout(road);
        // special-lane surface tint bands (above ribbon, below markings)
        foreach (var (lane, center, _, _) in layout)
        {
            if (lane.Type is "Driving" or "Slow" or "Fast"
                or "Overtaking" or "Truck" or "Turning" or "UTurn"
                or "Acceleration" or "Deceleration" or "Merging"
                or "Exit" or "Entry")
                continue;
            var col = LaneTypeColor(lane.Type);
            if (!string.IsNullOrEmpty(lane.ColorHex))
                col = ParseTint(lane.ColorHex, col);
            holder.AddChild(new MeshInstance3D
            {
                Name = "LaneTint_" + lane.Type,
                Mesh = RibbonMesh(pts, lane.Width - 0.1f, 0.062f, center, road),
                MaterialOverride = new StandardMaterial3D
                {
                    AlbedoColor = new Color(col.R, col.G, col.B, 0.55f),
                    Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                    Roughness = 0.9f,
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                },
            });
        }
        // raised median + optional barrier
        if (road.Divided && road.MedianWidth > 0.1f)
        {
            float mc = MedianCenterOffset(road);
            float mw = road.MedianWidth;
            var concrete = ConcreteMat(Colors.White);
            holder.AddChild(new MeshInstance3D
            {
                Name = "Median",
                Mesh = RibbonMesh(pts, mw, 0.18f, mc, road),
                MaterialOverride = concrete,
            });
            foreach (float s in new[] { -1f, 1f })
                holder.AddChild(new MeshInstance3D
                {
                    Name = "MedianSide",
                    Mesh = SideRibbon(pts, mc + s * mw / 2f,
                        mc + s * mw / 2f, 0.18f, 0.05f, road),
                    MaterialOverride = concrete,
                });
            if (road.MedianBarrier)
            {
                var barrierMat = new StandardMaterial3D
                {
                    AlbedoColor = new Color(0.62f, 0.63f, 0.65f),
                    Roughness = 0.85f,
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                };
                holder.AddChild(new MeshInstance3D
                {
                    Name = "MedianBarrier",
                    Mesh = RibbonMesh(pts, 0.4f, 0.9f, mc, road),
                    MaterialOverride = barrierMat,
                });
                foreach (float s in new[] { -1f, 1f })
                    holder.AddChild(new MeshInstance3D
                    {
                        Name = "MedianBarrierSide",
                        Mesh = SideRibbon(pts, mc + s * 0.2f,
                            mc + s * 0.2f, 0.9f, 0.18f, road),
                        MaterialOverride = barrierMat,
                    });
            }
        }
        // side elements beyond sidewalk: curb/drainage/cycle/bus bay
        float half = road.Width / 2f;
        void SideBand(string name, float width, float y, Color col,
            bool bothSides = true)
        {
            if (width <= 0.03f) return;
            var mat = new StandardMaterial3D
            {
                AlbedoColor = col, Roughness = 0.92f,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            };
            foreach (int s in bothSides ? new[] { -1, 1 } : new[] { 1 })
            {
                float inner = s * (half + road.SidewalkWidth);
                float outer = s * (half + road.SidewalkWidth + width);
                holder.AddChild(new MeshInstance3D
                {
                    Name = name,
                    Mesh = SideRibbon(pts, inner, outer, y, y, road),
                    MaterialOverride = mat,
                });
            }
        }
        SideBand("Curb", road.CurbWidth, 0.16f,
            new Color(0.55f, 0.55f, 0.57f));
        SideBand("DrainageChannel", road.DrainageWidth, 0.1f,
            new Color(0.3f, 0.34f, 0.32f));
        SideBand("CyclePath", road.CyclePathWidth, 0.13f,
            new Color(0.16f, 0.45f, 0.26f));
        SideBand("BusBay", road.BusBayWidth, 0.07f,
            new Color(0.32f, 0.32f, 0.35f), bothSides: false);
    }

    // ------------------------------------------------------------ UI
    Panel _roadTypePanel;
    OptionButton _rtClassOpt, _rtConfigOpt, _rtDirectionOpt;
    OptionButton _rtLaneTypeOpt, _rtLaneDirOpt;
    ItemList _rtLaneList;
    SpinBox _rtMedian, _rtShoulderL, _rtShoulderR, _rtSidewalk,
        _rtCurb, _rtDrain, _rtCyclePath, _rtBusBay, _rtLaneWidth,
        _rtLaneSpeed;
    CheckBox _rtBarrier, _rtLaneEnabled;
    Label _rtInfo, _rtTotal;
    HBoxContainer _rtPreview;
    bool _rtRefreshing;

    RoadData RoadTypeRoad => _currentRoad ?? _roads.FirstOrDefault();

    void BuildRoadTypeUi(Control root, Panel left)
    {
        MakeButton("Road Type / Lanes", new Vector2(1330, 4), root, () =>
        {
            RefreshRoadTypePanel();
            _roadTypePanel.Visible = !_roadTypePanel.Visible;
        }, "Road classification, lane configuration, cross-section");
        _roadTypePanel = MakePanel(new Rect2(400, 84, 760, 772));
        _roadTypePanel.Visible = false;
        root.AddChild(_roadTypePanel);
        MakeHeader("ROAD CONFIGURATION - type / lanes / cross-section",
            new Vector2(16, 10), _roadTypePanel);
        MakeButton("Close", new Vector2(690, 8), _roadTypePanel,
            () => _roadTypePanel.Visible = false);
        _rtInfo = MakeLabel("", new Vector2(16, 36), _roadTypePanel, 13);

        MakeLabel("Road Type:", new Vector2(16, 66), _roadTypePanel);
        _rtClassOpt = new OptionButton
            { Position = new Vector2(110, 62), Size = new Vector2(170, 30) };
        foreach (var c in RoadClasses) _rtClassOpt.AddItem(c);
        _rtClassOpt.ItemSelected += i =>
        {
            if (_rtRefreshing) return;
            var road = RoadTypeRoad; if (road == null) return;
            ApplyRoadClass(road, RoadClasses[i]);
            RefreshRoadTypePanel();
        };
        _roadTypePanel.AddChild(_rtClassOpt);

        MakeLabel("Lane Config:", new Vector2(300, 66), _roadTypePanel);
        _rtConfigOpt = new OptionButton
            { Position = new Vector2(400, 62), Size = new Vector2(150, 30) };
        foreach (var c in LaneConfigs) _rtConfigOpt.AddItem(c);
        _rtConfigOpt.ItemSelected += i =>
        {
            if (_rtRefreshing) return;
            var road = RoadTypeRoad; if (road == null) return;
            ApplyLaneConfig(road, LaneConfigs[i]);
            RefreshRoadTypePanel();
        };
        _roadTypePanel.AddChild(_rtConfigOpt);

        MakeLabel("Direction:", new Vector2(570, 66), _roadTypePanel);
        _rtDirectionOpt = new OptionButton
            { Position = new Vector2(650, 62), Size = new Vector2(100, 30) };
        _rtDirectionOpt.AddItem("Divided");
        _rtDirectionOpt.AddItem("Undivided");
        _rtDirectionOpt.ItemSelected += i =>
        {
            if (_rtRefreshing) return;
            var road = RoadTypeRoad; if (road == null) return;
            PushUndo(); EnsureLanes(road);
            road.Divided = i == 0;
            if (road.Divided && road.MedianWidth <= 0) road.MedianWidth = 2f;
            NormalizeRoadWidth(road); RebuildRoadOnly(road); MarkDirty();
            RefreshRoadTypePanel();
        };
        _roadTypePanel.AddChild(_rtDirectionOpt);

        // cross-section top-view preview (colored lane blocks)
        MakeHeader("LANE PREVIEW - TOP VIEW", new Vector2(16, 104),
            _roadTypePanel);
        _rtPreview = new HBoxContainer
        {
            Position = new Vector2(16, 130), Size = new Vector2(728, 64),
        };
        _rtPreview.AddThemeConstantOverride("separation", 2);
        _roadTypePanel.AddChild(_rtPreview);
        _rtTotal = MakeLabel("", new Vector2(16, 200), _roadTypePanel, 15);

        // lane list + per-lane editor
        MakeHeader("LANES (left to right)", new Vector2(16, 232),
            _roadTypePanel);
        _rtLaneList = new ItemList
            { Position = new Vector2(16, 258), Size = new Vector2(360, 170) };
        _rtLaneList.ItemSelected += _ => RefreshRoadTypeLaneProps();
        _roadTypePanel.AddChild(_rtLaneList);

        MakeButton("Add Lane", new Vector2(16, 434), _roadTypePanel, () =>
        {
            var road = RoadTypeRoad; if (road == null) return;
            PushUndo(); EnsureLanes(road);
            road.Lanes.Add(MakeLane(
                LaneTypes[Math.Max(0, _rtLaneTypeOpt.Selected)],
                "Forward"));
            road.LaneConfig = "Custom";
            NormalizeRoadWidth(road); RebuildRoadOnly(road); MarkDirty();
            RefreshRoadTypePanel();
        });
        MakeButton("Remove", new Vector2(110, 434), _roadTypePanel, () =>
        {
            var road = RoadTypeRoad; var lane = SelectedLane();
            if (road == null || lane == null || road.Lanes.Count <= 1) return;
            PushUndo(); road.Lanes.Remove(lane);
            road.LaneConfig = "Custom";
            NormalizeRoadWidth(road); RebuildRoadOnly(road); MarkDirty();
            RefreshRoadTypePanel();
        });
        MakeButton("Move Up", new Vector2(190, 434), _roadTypePanel, () =>
            MoveSelectedLane(-1));
        MakeButton("Move Down", new Vector2(275, 434), _roadTypePanel, () =>
            MoveSelectedLane(1));

        MakeLabel("Lane Type:", new Vector2(400, 258), _roadTypePanel);
        _rtLaneTypeOpt = new OptionButton
            { Position = new Vector2(490, 254), Size = new Vector2(160, 30) };
        foreach (var t in LaneTypes) _rtLaneTypeOpt.AddItem(t);
        _rtLaneTypeOpt.ItemSelected += i =>
        {
            if (_rtRefreshing) return;
            var road = RoadTypeRoad; var lane = SelectedLane();
            if (road == null || lane == null) return;
            PushUndo();
            lane.Type = LaneTypes[i];
            lane.Width = LaneDefaultWidth(lane.Type);
            lane.SpeedLimit = LaneDefaultSpeed(lane.Type);
            NormalizeRoadWidth(road); RebuildRoadOnly(road); MarkDirty();
            RefreshRoadTypePanel();
        };
        _roadTypePanel.AddChild(_rtLaneTypeOpt);

        MakeLabel("Direction:", new Vector2(400, 296), _roadTypePanel);
        _rtLaneDirOpt = new OptionButton
            { Position = new Vector2(490, 292), Size = new Vector2(160, 30) };
        foreach (var d in new[] { "Forward", "Backward", "Both" })
            _rtLaneDirOpt.AddItem(d);
        _rtLaneDirOpt.ItemSelected += i =>
        {
            if (_rtRefreshing) return;
            var road = RoadTypeRoad; var lane = SelectedLane();
            if (road == null || lane == null) return;
            PushUndo();
            lane.Direction = new[] { "Forward", "Backward", "Both" }[i];
            RebuildRoadOnly(road); MarkDirty(); RefreshRoadTypePanel();
        };
        _roadTypePanel.AddChild(_rtLaneDirOpt);

        SpinBox Spin(string label, float x, float y, double min,
            double max, double step, Action<float> apply)
        {
            MakeLabel(label, new Vector2(x, y + 3), _roadTypePanel, 13);
            var spin = new SpinBox
            {
                MinValue = min, MaxValue = max, Step = step,
                Position = new Vector2(x + 150, y),
                Size = new Vector2(90, 26),
            };
            spin.ValueChanged += v =>
            {
                if (_rtRefreshing) return;
                var road = RoadTypeRoad; if (road == null) return;
                PushUndo(); EnsureLanes(road);
                apply((float)v);
                NormalizeRoadWidth(road); RebuildRoadOnly(road);
                MarkDirty(); RefreshRoadTypePanel(keepSelection: true);
            };
            _roadTypePanel.AddChild(spin);
            return spin;
        }
        _rtLaneWidth = Spin("Lane Width (m):", 400, 330, 0.8, 6, 0.05,
            v => { var l = SelectedLane(); if (l != null) l.Width = v; });
        _rtLaneSpeed = Spin("Speed Limit:", 400, 364, 0, 140, 5,
            v => { var l = SelectedLane(); if (l != null) l.SpeedLimit = (int)v; });
        _rtLaneEnabled = new CheckBox
        {
            Text = "Lane Enabled", Position = new Vector2(400, 398),
        };
        _rtLaneEnabled.Toggled += on =>
        {
            if (_rtRefreshing) return;
            var road = RoadTypeRoad; var lane = SelectedLane();
            if (road == null || lane == null) return;
            PushUndo(); lane.Enabled = on;
            NormalizeRoadWidth(road); RebuildRoadOnly(road); MarkDirty();
            RefreshRoadTypePanel(keepSelection: true);
        };
        _roadTypePanel.AddChild(_rtLaneEnabled);

        // cross-section elements
        MakeHeader("CROSS-SECTION ELEMENTS", new Vector2(16, 478),
            _roadTypePanel);
        _rtMedian = Spin("Median Width (m):", 16, 504, 0, 12, 0.25,
            v => RoadTypeRoad.MedianWidth = v);
        _rtShoulderL = Spin("Left Shoulder (m):", 16, 538, 0, 6, 0.25,
            v => RoadTypeRoad.ShoulderLeft = v);
        _rtShoulderR = Spin("Right Shoulder (m):", 16, 572, 0, 6, 0.25,
            v => RoadTypeRoad.ShoulderRight = v);
        _rtSidewalk = Spin("Sidewalk (m):", 16, 606, 0, 8, 0.25,
            v => RoadTypeRoad.SidewalkWidth = v);
        _rtCurb = Spin("Curb (m):", 400, 504, 0, 2, 0.05,
            v => RoadTypeRoad.CurbWidth = v);
        _rtDrain = Spin("Drainage (m):", 400, 538, 0, 3, 0.1,
            v => RoadTypeRoad.DrainageWidth = v);
        _rtCyclePath = Spin("Cycle Path (m):", 400, 572, 0, 4, 0.25,
            v => RoadTypeRoad.CyclePathWidth = v);
        _rtBusBay = Spin("Bus Bay (m):", 400, 606, 0, 5, 0.25,
            v => RoadTypeRoad.BusBayWidth = v);
        _rtBarrier = new CheckBox
        {
            Text = "Median Barrier", Position = new Vector2(400, 640),
        };
        _rtBarrier.Toggled += on =>
        {
            if (_rtRefreshing) return;
            var road = RoadTypeRoad; if (road == null) return;
            PushUndo(); EnsureLanes(road);
            road.MedianBarrier = on;
            RebuildRoadOnly(road); MarkDirty();
        };
        _roadTypePanel.AddChild(_rtBarrier);

        MakeButton("Auto Markings from Lanes", new Vector2(16, 660),
            _roadTypePanel, () =>
            {
                var road = RoadTypeRoad; if (road == null) return;
                PushUndo();
                AutoMarkingsFromLanes(road);
                RebuildRoadOnly(road); MarkDirty();
                SetStatus("Auto markings applied (manual edits after " +
                    "this stay in Markings Pro).");
            });
        MakeButton("Reset to Preset", new Vector2(230, 660),
            _roadTypePanel, () =>
            {
                var road = RoadTypeRoad; if (road == null) return;
                ApplyRoadClass(road, DeriveRoadClass(road));
                RefreshRoadTypePanel();
            });
        MakeLabel("Classification alada, geometry alada - lane width " +
            "bodlale total width auto update hoy.",
            new Vector2(16, 700), _roadTypePanel, 12);
    }

    LaneDef SelectedLane()
    {
        var road = RoadTypeRoad;
        if (road?.Lanes == null) return null;
        var sel = _rtLaneList?.GetSelectedItems();
        if (sel == null || sel.Length == 0) return road.Lanes.FirstOrDefault();
        int i = sel[0];
        return i >= 0 && i < road.Lanes.Count ? road.Lanes[i] : null;
    }

    void MoveSelectedLane(int delta)
    {
        var road = RoadTypeRoad; var lane = SelectedLane();
        if (road == null || lane == null) return;
        int i = road.Lanes.IndexOf(lane);
        int j = i + delta;
        if (j < 0 || j >= road.Lanes.Count) return;
        PushUndo();
        (road.Lanes[i], road.Lanes[j]) = (road.Lanes[j], road.Lanes[i]);
        road.LaneConfig = "Custom";
        RebuildRoadOnly(road); MarkDirty();
        RefreshRoadTypePanel();
        _rtLaneList.Select(j);
    }

    void RefreshRoadTypePanel(bool keepSelection = false)
    {
        if (_roadTypePanel == null) return;
        var road = RoadTypeRoad;
        _rtRefreshing = true;
        if (road == null)
        {
            _rtInfo.Text = "No road - age road banao/select koro.";
            _rtRefreshing = false;
            return;
        }
        EnsureLanes(road);
        NormalizeRoadWidth(road);
        string cls = DeriveRoadClass(road);
        _rtInfo.Text = $"{road.Name} - {cls} / {road.LaneConfig} / " +
            $"{(road.Divided ? "Divided" : "Undivided")} / {road.Surface}";
        _rtClassOpt.Selected = Math.Max(0, Array.IndexOf(RoadClasses, cls));
        _rtConfigOpt.Selected = Math.Max(0,
            Array.IndexOf(LaneConfigs, road.LaneConfig));
        _rtDirectionOpt.Selected = road.Divided ? 0 : 1;
        _rtMedian.Value = road.MedianWidth;
        _rtShoulderL.Value = ShoulderL(road);
        _rtShoulderR.Value = ShoulderR(road);
        _rtSidewalk.Value = road.SidewalkWidth;
        _rtCurb.Value = road.CurbWidth;
        _rtDrain.Value = road.DrainageWidth;
        _rtCyclePath.Value = road.CyclePathWidth;
        _rtBusBay.Value = road.BusBayWidth;
        _rtBarrier.ButtonPressed = road.MedianBarrier;

        int keepIdx = keepSelection
            ? (_rtLaneList.GetSelectedItems().FirstOrDefault())
            : 0;
        _rtLaneList.Clear();
        for (int i = 0; i < road.Lanes.Count; i++)
        {
            var l = road.Lanes[i];
            string arrow = l.Direction switch
            {
                "Forward" => "->", "Backward" => "<-", _ => "<->",
            };
            _rtLaneList.AddItem(
                $"Lane {i + 1} {arrow} {l.Type} {l.Width:0.00}m " +
                $"{l.SpeedLimit}km/h{(l.Enabled ? "" : " [off]")}");
        }
        if (road.Lanes.Count > 0)
            _rtLaneList.Select(Math.Clamp(keepIdx, 0, road.Lanes.Count - 1));

        // preview blocks: shoulder | lanes (+median) | shoulder
        foreach (var c in _rtPreview.GetChildren())
        { _rtPreview.RemoveChild(c); c.Free(); }
        float total = Math.Max(1f, CrossCarriageWidth(road));
        void Block(string text, float widthM, Color col)
        {
            var panel = new PanelContainer
            {
                CustomMinimumSize = new Vector2(
                    Math.Max(34f, 720f * widthM / total), 60),
            };
            panel.AddThemeStyleboxOverride("panel",
                UiBox(col, UiBorder, 4, 0, 0));
            var label = new Label
            {
                Text = text,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            label.AddThemeFontSizeOverride("font_size", 11);
            panel.AddChild(label);
            _rtPreview.AddChild(panel);
        }
        if (ShoulderL(road) > 0.05f)
            Block($"Shoulder\n{ShoulderL(road):0.0}m", ShoulderL(road),
                new Color(0.35f, 0.33f, 0.3f));
        bool medianDone = false;
        int laneNo = 0;
        foreach (var lane in road.Lanes)
        {
            laneNo++;
            if (!lane.Enabled) continue;
            if (road.Divided && !medianDone
                && lane.Direction == "Backward")
            {
                Block($"MEDIAN\n{road.MedianWidth:0.0}m",
                    Math.Max(0.5f, road.MedianWidth),
                    new Color(0.25f, 0.55f, 0.3f));
                medianDone = true;
            }
            string arrow = lane.Direction switch
            {
                "Forward" => "->", "Backward" => "<-", _ => "<->",
            };
            Block($"Lane {laneNo} {arrow}\n{lane.Type} {lane.Width:0.0}m",
                lane.Width, LaneTypeColor(lane.Type));
        }
        if (ShoulderR(road) > 0.05f)
            Block($"Shoulder\n{ShoulderR(road):0.0}m", ShoulderR(road),
                new Color(0.35f, 0.33f, 0.3f));
        _rtTotal.Text = $"{cls.ToUpperInvariant()} - {road.LaneConfig} " +
            $"LANES - carriageway {CrossCarriageWidth(road):0.0} m - " +
            $"TOTAL CROSS-SECTION {CrossTotalWidth(road):0.0} m";
        RefreshRoadTypeLaneProps();
        _rtRefreshing = false;
    }

    void RefreshRoadTypeLaneProps()
    {
        var lane = SelectedLane();
        if (lane == null) return;
        bool was = _rtRefreshing;
        _rtRefreshing = true;
        _rtLaneTypeOpt.Selected = Math.Max(0,
            Array.IndexOf(LaneTypes, lane.Type));
        _rtLaneDirOpt.Selected = lane.Direction switch
        { "Backward" => 1, "Both" => 2, _ => 0 };
        _rtLaneWidth.Value = lane.Width;
        _rtLaneSpeed.Value = lane.SpeedLimit;
        _rtLaneEnabled.ButtonPressed = lane.Enabled;
        _rtRefreshing = was;
    }

    // ---------------------------------------------------------- demos
    void ShowRoadConfigDemo()
    {
        var road = new RoadData
        {
            Name = "NationalDivided", Width = 14f,
            Nodes = new List<Vector3>
            {
                new(-95, 0, 62), new(-45, 0, 52), new(5, 0, 50),
                new(55, 0, 56), new(100, 0, 68),
            },
        };
        _roads.Add(road);
        _currentRoad = road;
        ApplyRoadClass(road, "National", pushUndo: false);
        road.MedianBarrier = true;
        RebuildRoads();
        RefreshRoadTypePanel();
        _roadTypePanel.Position = new Vector2(305, 116);
        _roadTypePanel.Visible = true;
        _camTarget = new Vector3(8, 0, 52);
        _camDist = 72f; _camYaw = -0.55f; _camPitch = -0.58f;
        UpdateCamera();
        SetStatus("National Highway 2+2 divided: 4x3.5 + 2 median + " +
            "2x2 shoulder = 20.0 m.");
    }

    void ShowCrossSectionDemo()
    {
        var road = new RoadData
        {
            Name = "UrbanCross", Width = 12f,
            Nodes = new List<Vector3>
            {
                new(-80, 0, -70), new(-30, 0, -62), new(30, 0, -60),
                new(85, 0, -68),
            },
        };
        _roads.Add(road);
        _currentRoad = road;
        ApplyRoadClass(road, "Urban", pushUndo: false);
        // explicit urban cross-section: cycle/bus/driving/parking
        road.Lanes = new List<LaneDef>
        {
            MakeLane("Bicycle", "Forward"),
            MakeLane("Bus", "Forward"),
            MakeLane("Driving", "Forward"),
            MakeLane("Driving", "Backward"),
            MakeLane("Bus", "Backward"),
            MakeLane("Parking", "Backward"),
        };
        road.LaneConfig = "Custom";
        road.CyclePathWidth = 0f; // cycle is a lane here
        NormalizeRoadWidth(road);
        AutoMarkingsFromLanes(road);
        RebuildRoads();
        RefreshRoadTypePanel();
        _roadTypePanel.Position = new Vector2(305, 116);
        _roadTypePanel.Visible = true;
        _camTarget = new Vector3(5, 0, -62);
        _camDist = 68f; _camYaw = -0.5f; _camPitch = -0.6f;
        UpdateCamera();
        SetStatus("Urban cross-section: cycle + bus + driving + " +
            "parking + sidewalk/curb/drainage/bus bay.");
    }
}
