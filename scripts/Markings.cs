using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// v2.16 road marks / markings editor (Md point-by-point):
// per-road center line (none/solid/dashed/double, white/yellow), edge
// lines on/off + color, lane dividers (auto by width or fixed count),
// lane arrows (straight/left/right at interval), stop line before prefab,
// and zebra crossings (click-place, movable, deletable). All markings are
// flat ribbon/strip meshes just above the asphalt following the spline,
// saved in the road DTO + crossings list, undo/redo, GLB/OBJ export
// (they live in the road holder / crossings root), MCP tools
// set_road_markings + add_zebra_crossing.
public partial class Main
{
    public class CrossingData
    {
        public Vector3 Pos;
        public float RotY;          // direction across the road
        public float Width = 7f;    // across road (stripes span)
        public float Length = 3f;   // along road
        public Node3D Node;
        // v2.17.0 pro: hierarchy flags (persisted in DTO)
        public bool Hidden, Locked;
        public string Layer = "Default", GroupId = "";
    }

    readonly List<CrossingData> _crossings = new();
    Node3D _crossingsRoot;
    CrossingData _selectedCrossing;
    bool _placingCrossing;

    static Color MarkColor(string name) => name switch
    {
        "Yellow" => new Color(0.82f, 0.66f, 0.14f),
        _ => new Color(0.82f, 0.83f, 0.84f),
    };

    // Slightly worn paint: noise shader chips/fades the marking.
    Material MarkMat(Color c) => ShaderMat(
        "res://shaders/noise_surface.gdshader",
        ("base_color", c * 0.8f),
        ("variation_color", c),
        ("noise_scale", 0.35f),
        ("variation_strength", 0.55f),
        ("roughness_value", 0.9f));

    int RoadLanes(RoadData road)
    {
        if (road.LaneCount > 0) return Math.Clamp(road.LaneCount, 1, 8);
        if (road.MarkLanes > 0) return Math.Clamp(road.MarkLanes, 1, 8);
        float lw = road.LaneWidth > 0 ? road.LaneWidth : 3.5f;
        float carriage = Math.Max(lw, road.Width - 2f * road.ShoulderWidth);
        return Math.Clamp((int)Math.Round(carriage / lw), 1, 8);
    }

    // Flat ribbon along pts at a side offset; dashOn/dashOff in metres
    // (dashOff 0 = solid). One mesh even for a 5 km dashed line.
    ArrayMesh MarkingMesh(List<Vector3> pts, float offset, float width,
        float y, float dashOn = 0f, float dashOff = 0f, RoadData road = null)
    {
        var verts = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var idx = new List<int>();
        float dist = 0f;
        var banks = road != null ? RoadBankAngles(road, pts) : null;
        for (int i = 1; i < pts.Count; i++)
        {
            float segLen = pts[i].DistanceTo(pts[i - 1]);
            if (dashOff > 0)
            {
                float phase = dist % (dashOn + dashOff);
                if (phase > dashOn) { dist += segLen; continue; }
            }
            dist += segLen;
            foreach (int j in new[] { i - 1, i })
            {
                float bank = banks != null && j < banks.Count ? banks[j] : 0f;
                verts.Add(RoadPointAt(pts, j, offset - width / 2f, y, bank));
                verts.Add(RoadPointAt(pts, j, offset + width / 2f, y, bank));
                var n = RoadNormalAt(pts, j, bank);
                normals.Add(n); normals.Add(n);
                float v = dist / 10f;
                uvs.Add(new Vector2(0, v)); uvs.Add(new Vector2(1, v));
            }
            int a = verts.Count - 4;
            idx.AddRange(new[] { a, a + 1, a + 2, a + 1, a + 3, a + 2 });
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

    // Lane arrows as one flat mesh: shaft + head, rotated for left/right.
    ArrayMesh ArrowMesh(RoadData road, List<Vector3> pts)
    {
        var verts = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var idx = new List<int>();
        float interval = road.MarkArrowInterval > 0 ? road.MarkArrowInterval : 1e9f;
        float nextAt = Math.Min(interval, 20f);
        float dist = 0f;
        float turn = road.MarkArrows switch { "Left" => -40f, "Right" => 40f, _ => 0f };
        var banks = RoadBankAngles(road, pts);
        var laneOffsets = new List<float>();
        if (road.LaneArrowsPerLane)
        {
            int lanes = RoadLanes(road);
            float lw = EffectiveLaneWidth(road);
            for (int li = 0; li < lanes; li++)
                laneOffsets.Add(-lanes * lw / 2f + (li + 0.5f) * lw);
        }
        else laneOffsets.Add(0f);
        // arrow polygon (local: x across, z along direction of travel)
        var poly = new[]
        {
            new Vector2(-0.25f, -1.8f), new Vector2(0.25f, -1.8f),
            new Vector2(0.25f, 0.4f), new Vector2(0.9f, 0.4f),
            new Vector2(0f, 1.8f), new Vector2(-0.9f, 0.4f),
            new Vector2(-0.25f, 0.4f),
        };
        var tris = new[] { 0, 1, 2, 0, 2, 6, 6, 2, 3, 6, 3, 5, 5, 3, 4 };
        for (int i = 1; i < pts.Count; i++)
        {
            dist += pts[i].DistanceTo(pts[i - 1]);
            if (dist < nextAt) continue;
            nextAt += interval;
            var dir = pts[i] - pts[i - 1];
            dir.Y = 0;
            if (dir.Length() < 0.001f) continue;
            dir = dir.Normalized();
            var side = new Vector3(-dir.Z, 0, dir.X);
            float bank = i < banks.Count ? banks[i] : 0f;
            float bankRad = Mathf.DegToRad(bank);
            var lateral = side * Mathf.Cos(bankRad) + Vector3.Up * Mathf.Sin(bankRad);
            var normal = -side * Mathf.Sin(bankRad) + Vector3.Up * Mathf.Cos(bankRad);
            foreach (float laneOff in laneOffsets)
            {
                // Left-hand traffic: lanes left of centre travel opposite.
                float dirSign = road.LaneArrowsPerLane && laneOff < -0.01f ? -1f : 1f;
                var travel = dir * dirSign;
                float yawTurn = turn * dirSign;
                // local arrow axes in world: x=lateral, z=travel (banked)
                var along = travel * Mathf.Cos(bankRad)
                    + normal * (Mathf.Sin(bankRad) * 0f);
                int baseIdx = verts.Count;
                foreach (var p in poly)
                {
                    float alongDist = p.Y;
                    float across = laneOff + p.X * Mathf.Cos(Mathf.DegToRad(yawTurn))
                        - alongDist * Mathf.Sin(Mathf.DegToRad(yawTurn)) * dirSign;
                    float fwd = alongDist * Mathf.Cos(Mathf.DegToRad(yawTurn)) * dirSign
                        + p.X * Mathf.Sin(Mathf.DegToRad(yawTurn));
                    verts.Add(pts[i] + lateral * across + dir * fwd + normal * 0.09f);
                    normals.Add(normal);
                    uvs.Add(new Vector2(p.X, p.Y));
                }
                foreach (int t in tris) idx.Add(baseIdx + t);
            }
            if (verts.Count > 60000) break; // safety cap
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = idx.ToArray();
        var mesh = new ArrayMesh();
        if (verts.Count >= 3) mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    // Called from BuildRoadHolder instead of the old fixed lines.
    void BuildRoadMarkings(Node3D holder, RoadData road, List<Vector3> pts)
    {
        // Pro entry layer replaces legacy simple settings when present
        if (road.Markings != null)
        {
            BuildMarkingEntries(holder, road, pts);
            return;
        }
        void Add(Mesh mesh, Color color)
        {
            if (mesh != null)
                holder.AddChild(new MeshInstance3D
                    { Mesh = mesh, MaterialOverride = MarkMat(color) });
        }
        float half = road.Width / 2f;
        int lanes0 = RoadLanes(road);
        float laneW = EffectiveLaneWidth(road);
        float carriageHalf = lanes0 * laneW / 2f;
        if (road.MarkEdge)
        {
            var c = MarkColor(road.MarkEdgeColor);
            Add(MarkingMesh(pts, -(carriageHalf - 0.35f), 0.18f, 0.07f, 0, 0, road), c);
            Add(MarkingMesh(pts, carriageHalf - 0.35f, 0.18f, 0.07f, 0, 0, road), c);
        }
        var centerColor = MarkColor(road.MarkCenterColor);
        switch (road.MarkCenter)
        {
            case "Solid":
                Add(MarkingMesh(pts, 0f, 0.16f, 0.07f, 0, 0, road), centerColor);
                break;
            case "Dashed":
                Add(MarkingMesh(pts, 0f, 0.16f, 0.07f, 3f, 3f, road), centerColor);
                break;
            case "Double":
                Add(MarkingMesh(pts, -0.2f, 0.14f, 0.07f, 0, 0, road), centerColor);
                Add(MarkingMesh(pts, 0.2f, 0.14f, 0.07f, 0, 0, road), centerColor);
                break;
        }
        int lanes = lanes0;
        for (int i = 1; i < lanes; i++)
        {
            float offset = -carriageHalf + i * laneW;
            if (Math.Abs(offset) < 0.3f) continue; // center line already there
            Add(MarkingMesh(pts, offset, 0.14f, 0.07f, 3f, 4.5f, road),
                MarkColor("White"));
        }
        if (road.MarkArrows is "Straight" or "Left" or "Right")
            Add(ArrowMesh(road, pts), MarkColor("White"));
        if (road.MarkStopLine) BuildStopLines(holder, road);
    }

    // Stop bar across the road just before a prefab junction.
    void BuildStopLines(Node3D holder, RoadData road)
    {
        if (_prefabs.Count == 0 || road.Nodes.Count < 2) return;
        foreach (var end in new[] { road.Nodes[0], road.Nodes[^1] })
        {
            bool nearPrefab = _prefabs.Any(pf =>
                pf.Center.DistanceTo(end) < pf.ArmLength + 15f ||
                PrefabArmEnds(pf).Any(a => a.DistanceTo(end) < 15f));
            if (!nearPrefab) continue;
            var other = end == road.Nodes[0] ? road.Nodes[1] : road.Nodes[^2];
            var dir = (other - end);
            dir.Y = 0;
            if (dir.Length() < 0.001f) continue;
            dir = dir.Normalized();
            float yaw = Mathf.RadToDeg(Mathf.Atan2(dir.X, dir.Z));
            holder.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(road.Width - 0.7f, 0.04f, 0.5f) },
                MaterialOverride = MarkMat(MarkColor("White")),
                Position = end + dir * 3f + Vector3.Up * 0.08f,
                RotationDegrees = new Vector3(0, yaw, 0),
            });
        }
    }

    // ------------------------------------------------ zebra crossings
    void EnsureCrossingsRoot()
    {
        if (_crossingsRoot == null)
        {
            _crossingsRoot = new Node3D { Name = "Crossings" };
            AddChild(_crossingsRoot);
        }
    }

    void RebuildCrossing(CrossingData crossing)
    {
        EnsureCrossingsRoot();
        crossing.Node?.Free();
        var node = new Node3D
        {
            Name = "ZebraCrossing",
            Position = crossing.Pos,
            RotationDegrees = new Vector3(0, crossing.RotY, 0),
        };
        var white = MarkMat(MarkColor("White"));
        int stripes = Math.Max(2, (int)(crossing.Width / 1.2f));
        for (int i = 0; i < stripes; i++)
        {
            float x = -crossing.Width / 2f + (i + 0.5f) * (crossing.Width / stripes);
            node.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh
                {
                    Size = new Vector3(crossing.Width / stripes * 0.55f,
                                       0.04f, crossing.Length),
                },
                MaterialOverride = white,
                Position = new Vector3(x, 0.09f, 0),
            });
        }
        node.Visible = ItemEditorVisible(SelCrossing(crossing));
        _crossingsRoot.AddChild(node);
        crossing.Node = node;
    }

    CrossingData AddCrossing(Vector3 pos, float rotY, float width = 7f,
        float length = 3f, bool pushUndo = true)
    {
        if (pushUndo) PushUndo();
        var crossing = new CrossingData
            { Pos = pos, RotY = rotY, Width = width, Length = length };
        _crossings.Add(crossing);
        RebuildCrossing(crossing);
        _selectedCrossing = crossing;
        UpdateStreaming(true);
        MarkDirty();
        return crossing;
    }

    // ------------------------------------------------ UI panel (Road mode)
    Panel _markingsPanel;
    OptionButton _markCenterOpt, _markCenterColorOpt, _markEdgeColorOpt,
        _markArrowsOpt;
    CheckBox _markEdgeCheck, _markStopCheck;
    SpinBox _markLanesSpin, _markArrowIntervalSpin;

    void BuildMarkingsUi(Control root, Panel left)
    {
        EnsureCrossingsRoot();
        MakeButton("Road Markings...", new Vector2(10, 700), left, () =>
        {
            RefreshMarkingsPanel();
            _markingsPanel.Visible = !_markingsPanel.Visible;
        });
        _markingsPanel = MakePanel(new Rect2(500, 110, 520, 560));
        _markingsPanel.Visible = false;
        root.AddChild(_markingsPanel);
        MakeHeader("ROAD MARKINGS - current road", new Vector2(16, 12), _markingsPanel);
        MakeButton("Close", new Vector2(440, 10), _markingsPanel,
            () => _markingsPanel.Visible = false);

        OptionButton Row(string label, float y, string[] items)
        {
            MakeLabel(label, new Vector2(16, y + 4), _markingsPanel);
            var ob = new OptionButton { Position = new Vector2(210, y), Size = new Vector2(200, 30) };
            foreach (var it in items) ob.AddItem(it);
            _markingsPanel.AddChild(ob);
            return ob;
        }
        _markCenterOpt = Row("Center line:", 56,
            new[] { "None", "Solid", "Dashed", "Double" });
        _markCenterColorOpt = Row("Center color:", 96, new[] { "White", "Yellow" });
        _markEdgeCheck = new CheckBox
            { Text = "Edge lines", Position = new Vector2(16, 140), ButtonPressed = true };
        _markingsPanel.AddChild(_markEdgeCheck);
        _markEdgeColorOpt = Row("Edge color:", 172, new[] { "White", "Yellow" });
        MakeLabel("Lanes (0 = auto by width):", new Vector2(16, 216), _markingsPanel);
        _markLanesSpin = new SpinBox
        {
            MinValue = 0, MaxValue = 8, Step = 1, Value = 0,
            Position = new Vector2(210, 210), Size = new Vector2(110, 28),
        };
        _markingsPanel.AddChild(_markLanesSpin);
        _markArrowsOpt = Row("Lane arrows:", 252,
            new[] { "None", "Straight", "Left", "Right" });
        MakeLabel("Arrow every (m):", new Vector2(16, 296), _markingsPanel);
        _markArrowIntervalSpin = new SpinBox
        {
            MinValue = 10, MaxValue = 1000, Step = 10, Value = 50,
            Position = new Vector2(210, 290), Size = new Vector2(110, 28),
        };
        _markingsPanel.AddChild(_markArrowIntervalSpin);
        _markStopCheck = new CheckBox
        {
            Text = "Stop line before prefab/junction",
            Position = new Vector2(16, 334), ButtonPressed = true,
        };
        _markingsPanel.AddChild(_markStopCheck);
        MakeButton("Apply to Road", new Vector2(16, 372), _markingsPanel,
            () => ApplyMarkingsPanel());
        MakeButton("Apply to ALL Roads", new Vector2(170, 372), _markingsPanel,
            () => ApplyMarkingsPanel(allRoads: true));
        MakeLabel("Zebra crossing: button chap, tarpor road-er upor click koro.\n" +
                  "Move tool diye drag, R rotate, Del delete.",
            new Vector2(16, 420), _markingsPanel, 13);
        MakeButton("Add Zebra Crossing (click road)", new Vector2(16, 466),
            _markingsPanel, () =>
            {
                _placingCrossing = true;
                _markingsPanel.Visible = false;
                SetStatus("Zebra crossing: road-er upor click koro, crossing bosbe.");
            });
        MakeButton("Delete Selected Crossing", new Vector2(16, 506),
            _markingsPanel, DeleteSelectedCrossing);
    }

    void RefreshMarkingsPanel()
    {
        var road = _currentRoad ?? _roads.FirstOrDefault();
        if (road == null) return;
        void Select(OptionButton ob, string value)
        {
            for (int i = 0; i < ob.ItemCount; i++)
                if (ob.GetItemText(i) == value) ob.Selected = i;
        }
        Select(_markCenterOpt, road.MarkCenter);
        Select(_markCenterColorOpt, road.MarkCenterColor);
        Select(_markEdgeColorOpt, road.MarkEdgeColor);
        Select(_markArrowsOpt, road.MarkArrows);
        _markEdgeCheck.ButtonPressed = road.MarkEdge;
        _markStopCheck.ButtonPressed = road.MarkStopLine;
        _markLanesSpin.Value = road.LaneCount > 0 ? road.LaneCount : road.MarkLanes;
        _markArrowIntervalSpin.Value = road.MarkArrowInterval;
    }

    void ApplyMarkingsPanel(bool allRoads = false)
    {
        var targets = allRoads ? _roads.ToList()
            : new List<RoadData> { _currentRoad ?? _roads.FirstOrDefault() };
        targets.RemoveAll(r => r == null);
        if (targets.Count == 0)
        {
            SetStatus("Markings: age road select/draw koro.");
            return;
        }
        PushUndo();
        foreach (var road in targets)
        {
            road.Markings = null; // legacy panel overrides pro entries
            road.MarkCenter = _markCenterOpt.GetItemText(_markCenterOpt.Selected);
            road.MarkCenterColor = _markCenterColorOpt.GetItemText(_markCenterColorOpt.Selected);
            road.MarkEdge = _markEdgeCheck.ButtonPressed;
            road.MarkEdgeColor = _markEdgeColorOpt.GetItemText(_markEdgeColorOpt.Selected);
            road.MarkLanes = (int)_markLanesSpin.Value; road.LaneCount = road.MarkLanes; NormalizeRoadWidth(road);
            road.MarkArrows = _markArrowsOpt.GetItemText(_markArrowsOpt.Selected);
            road.MarkArrowInterval = (float)_markArrowIntervalSpin.Value;
            road.MarkStopLine = _markStopCheck.ButtonPressed;
        }
        RebuildRoads();
        MarkDirty();
        SetStatus(allRoads
            ? $"Markings sob road-e apply holo ({targets.Count} road)."
            : $"Markings apply holo: {targets[0].Name} center={targets[0].MarkCenter}, " +
              $"lanes={RoadLanes(targets[0])}, arrows={targets[0].MarkArrows}.");
    }

    void DeleteSelectedCrossing()
    {
        if (_selectedCrossing == null)
        {
            SetStatus("Crossing select kora nai - Move tool diye crossing click koro.");
            return;
        }
        PushUndo();
        _selectedCrossing.Node?.QueueFree();
        _crossings.Remove(_selectedCrossing);
        _selectedCrossing = null;
        DetachGizmo();
        MarkDirty();
        SetStatus("Zebra crossing deleted.");
    }
}
