using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

// v2.17.0 Road Pro Tools (v2.17.0):
// one organized Road Pro panel with tabs Geometry / Profile /
// Cross-Section / Surface / Markings / Roadside / Operations, plus
// the existing Lanes+Banking+Collision panel as the first tab.
// Every operation is undoable (snapshot), works on the selected
// road, and persists through the .bdmap DTO where it is data.
public partial class Main
{
    RoadData SelRoadPro() => _currentRoad ?? _roads.FirstOrDefault();

    void RoadProDone(RoadData road, string msg)
    {
        RebuildRoads(); MarkDirty(); RefreshRoadProTools();
        SetStatus(msg);
    }

    // ------------------------------------------------------ geometry
    bool RpInsertNodeMidpoint(RoadData road, int seg, bool pushUndo = true)
    {
        if (road == null || seg < 0 || seg >= road.Nodes.Count - 1) return false;
        if (pushUndo) PushUndo();
        road.Nodes.Insert(seg + 1, road.Nodes[seg].Lerp(road.Nodes[seg + 1], 0.5f));
        if (road.NodeWidthScales != null && road.NodeWidthScales.Length == road.Nodes.Count - 1)
        {
            var s = road.NodeWidthScales.ToList();
            s.Insert(seg + 1, (s[seg] + s[seg + 1]) / 2f);
            road.NodeWidthScales = s.ToArray();
        }
        RoadProDone(road, $"{road.Name}: node insert holo segment {seg}-e ({road.Nodes.Count} node).");
        return true;
    }

    bool RpDeleteNode(RoadData road, int idx, bool pushUndo = true)
    {
        if (road == null || idx < 0 || idx >= road.Nodes.Count ||
            road.Nodes.Count <= 2) return false;
        if (pushUndo) PushUndo();
        road.Nodes.RemoveAt(idx);
        if (road.NodeWidthScales != null && road.NodeWidthScales.Length == road.Nodes.Count + 1)
        {
            var s = road.NodeWidthScales.ToList(); s.RemoveAt(idx);
            road.NodeWidthScales = s.ToArray();
        }
        RoadProDone(road, $"{road.Name}: node {idx} delete ({road.Nodes.Count} node).");
        return true;
    }

    bool RpSetNode(RoadData road, int idx, Vector3 pos, bool pushUndo = true)
    {
        if (road == null || idx < 0 || idx >= road.Nodes.Count) return false;
        if (pushUndo) PushUndo();
        road.Nodes[idx] = pos;
        RoadProDone(road, $"{road.Name} node {idx} = ({pos.X:0.0}, {pos.Y:0.0}, {pos.Z:0.0}).");
        return true;
    }

    // Curve tension/smoothness: pull interior control nodes toward
    // their neighbours' midpoint (amount 0..1). Repeated = smoother.
    bool RpSmoothCurve(RoadData road, float amount, bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 3) return false;
        if (pushUndo) PushUndo();
        var src = road.Nodes.ToList();
        for (int i = 1; i < src.Count - 1; i++)
            road.Nodes[i] = src[i].Lerp((src[i - 1] + src[i + 1]) / 2f,
                Mathf.Clamp(amount, 0f, 1f));
        RoadProDone(road, $"{road.Name}: curve smooth/tension {amount:0.00} apply holo.");
        return true;
    }

    bool RpStraightenNode(RoadData road, int idx, bool pushUndo = true)
    {
        if (road == null || idx <= 0 || idx >= road.Nodes.Count - 1) return false;
        if (pushUndo) PushUndo();
        var a = road.Nodes[idx - 1]; var b = road.Nodes[idx + 1];
        var ab = b - a; ab.Y = 0;
        float t = ab.LengthSquared() < 0.001f ? 0.5f
            : Mathf.Clamp((road.Nodes[idx] - a).Dot(ab) / ab.LengthSquared(), 0f, 1f);
        var p = a.Lerp(b, t); p.Y = road.Nodes[idx].Y;
        road.Nodes[idx] = p;
        RoadProDone(road, $"{road.Name}: node {idx} straight line-e boslo.");
        return true;
    }

    bool RpStraightenRoad(RoadData road, bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 3) return false;
        if (pushUndo) PushUndo();
        var a = road.Nodes[0]; var b = road.Nodes[^1];
        for (int i = 1; i < road.Nodes.Count - 1; i++)
        {
            float t = i / (float)(road.Nodes.Count - 1);
            var p = a.Lerp(b, t); p.Y = road.Nodes[i].Y;
            road.Nodes[i] = p;
        }
        RoadProDone(road, $"{road.Name}: pura road straight holo (height same).");
        return true;
    }

    // Fillet/round a corner node: replace it with two points pulled
    // back along both edges + a mid point, radius clamped to edges.
    bool RpFilletCorner(RoadData road, int idx, float radius, bool pushUndo = true)
    {
        if (road == null || idx <= 0 || idx >= road.Nodes.Count - 1) return false;
        var c = road.Nodes[idx];
        var dPrev = road.Nodes[idx - 1] - c;
        var dNext = road.Nodes[idx + 1] - c;
        float r = Math.Min(radius, Math.Min(dPrev.Length(), dNext.Length()) * 0.45f);
        if (r < 0.5f) return false;
        if (pushUndo) PushUndo();
        var p1 = c + dPrev.Normalized() * r;
        var p2 = c + dNext.Normalized() * r;
        var mid = (p1 + p2) / 2f;
        mid = mid.Lerp(c, 0.35f); // keep some of the corner bulge
        road.Nodes.RemoveAt(idx);
        road.Nodes.InsertRange(idx, new[] { p1, mid, p2 });
        road.NodeWidthScales = null;
        RoadProDone(road, $"{road.Name}: corner fillet radius {r:0.0}m.");
        return true;
    }

    bool RpReverseRoad(RoadData road, bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 2) return false;
        if (pushUndo) PushUndo();
        road.Nodes.Reverse();
        if (road.NodeWidthScales != null) Array.Reverse(road.NodeWidthScales);
        if (road.Markings != null)
            foreach (var m in road.Markings) m.Reverse = !m.Reverse;
        RoadProDone(road, $"{road.Name}: direction reverse holo.");
        return true;
    }

    bool RpExtendRoad(RoadData road, bool atStart, float length, bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 2 || length <= 0) return false;
        if (pushUndo) PushUndo();
        if (atStart)
        {
            var dir = road.Nodes[0] - road.Nodes[1];
            dir = dir.Length() < 0.01f ? Vector3.Forward : dir.Normalized();
            road.Nodes.Insert(0, road.Nodes[0] + dir * length);
        }
        else
        {
            var dir = road.Nodes[^1] - road.Nodes[^2];
            dir = dir.Length() < 0.01f ? Vector3.Forward : dir.Normalized();
            road.Nodes.Add(road.Nodes[^1] + dir * length);
        }
        road.NodeWidthScales = null;
        RoadProDone(road, $"{road.Name}: {(atStart ? "start" : "end")} {length:0}m extend, length {RoadLength(road):0}m.");
        return true;
    }

    bool RpTrimRoad(RoadData road, bool atStart, float length, bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 2 || length <= 0) return false;
        if (RoadLength(road) - length < 5f) return false;
        if (pushUndo) PushUndo();
        var nodes = atStart ? road.Nodes.ToList() : road.Nodes.AsEnumerable().Reverse().ToList();
        float remain = length;
        while (remain > 0 && nodes.Count > 2)
        {
            float seg = nodes[0].DistanceTo(nodes[1]);
            if (seg <= remain) { remain -= seg; nodes.RemoveAt(0); }
            else
            {
                nodes[0] = nodes[0].Lerp(nodes[1], remain / seg);
                remain = 0;
            }
        }
        if (!atStart) nodes.Reverse();
        road.Nodes = nodes;
        road.NodeWidthScales = null;
        RoadProDone(road, $"{road.Name}: {(atStart ? "start" : "end")} {length:0}m trim, length {RoadLength(road):0}m.");
        return true;
    }

    RoadData RpParallelOffset(RoadData road, float distance, int sideSign,
        bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 2) return null;
        if (pushUndo) PushUndo();
        var copy = CloneRoadSettings(road);
        copy.Name = road.Name + (sideSign >= 0 ? "_parallelR" : "_parallelL");
        copy.Nodes = new List<Vector3>();
        for (int i = 0; i < road.Nodes.Count; i++)
        {
            var dir = road.Nodes[Math.Min(i + 1, road.Nodes.Count - 1)]
                    - road.Nodes[Math.Max(i - 1, 0)];
            dir.Y = 0;
            dir = dir.Length() < 0.01f ? Vector3.Forward : dir.Normalized();
            var side = new Vector3(-dir.Z, 0, dir.X) * sideSign;
            copy.Nodes.Add(road.Nodes[i] + side * distance);
        }
        copy.Hidden = false; copy.Locked = false;
        _roads.Add(copy);
        _currentRoad = copy;
        RoadProDone(copy, $"Parallel road: {copy.Name} {distance:0.0}m {(sideSign >= 0 ? "right" : "left")} side-e.");
        return copy;
    }

    RoadData RpMirrorRoad(RoadData road, bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 2) return null;
        if (pushUndo) PushUndo();
        float cx = road.Nodes.Average(n => n.X);
        var copy = CloneRoadSettings(road);
        copy.Name = road.Name + "_mirror";
        copy.Nodes = road.Nodes.Select(n =>
            new Vector3(2f * cx - n.X, n.Y, n.Z)).Reverse().ToList();
        copy.Hidden = false; copy.Locked = false;
        _roads.Add(copy);
        _currentRoad = copy;
        RoadProDone(copy, $"Mirror road: {copy.Name} (X axis mirror).");
        return copy;
    }

    bool RpAlignNodesHeight(RoadData road, float? y = null, bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 2) return false;
        if (pushUndo) PushUndo();
        float target = y ?? road.Nodes.Average(n => n.Y);
        for (int i = 0; i < road.Nodes.Count; i++)
        {
            var n = road.Nodes[i]; n.Y = target; road.Nodes[i] = n;
        }
        RoadProDone(road, $"{road.Name}: shob node height {target:0.0}m.");
        return true;
    }

    bool RpAlignNodesLine(RoadData road, bool pushUndo = true) =>
        RpStraightenRoad(road, pushUndo);

    // Evenly redistribute control nodes by arc length (same count).
    bool RpDistributeNodes(RoadData road, bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 3) return false;
        if (pushUndo) PushUndo();
        var pts = SampleSpline(road.Nodes, 24);
        road.Nodes = ResamplePoints(pts, road.Nodes.Count);
        road.NodeWidthScales = null;
        RoadProDone(road, $"{road.Name}: node evenly distribute holo.");
        return true;
    }

    static List<Vector3> ResamplePoints(List<Vector3> pts, int count)
    {
        var result = new List<Vector3>();
        if (pts.Count < 2 || count < 2) return result;
        var cum = new List<float> { 0f };
        for (int i = 1; i < pts.Count; i++)
            cum.Add(cum[^1] + pts[i].DistanceTo(pts[i - 1]));
        float total = cum[^1];
        int j = 1;
        for (int k = 0; k < count; k++)
        {
            float d = total * k / (count - 1);
            while (j < cum.Count - 1 && cum[j] < d) j++;
            float seg = Math.Max(0.001f, cum[j] - cum[j - 1]);
            result.Add(pts[j - 1].Lerp(pts[j], (d - cum[j - 1]) / seg));
        }
        return result;
    }

    bool RpResampleRoad(RoadData road, float spacing, bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 2 || spacing < 2f) return false;
        if (pushUndo) PushUndo();
        int count = Math.Clamp((int)Math.Round(RoadLength(road) / spacing) + 1, 2, 400);
        road.Nodes = ResamplePoints(SampleSpline(road.Nodes, 24), count);
        road.NodeWidthScales = null;
        RoadProDone(road, $"{road.Name}: {spacing:0}m spacing-e resample, {count} node.");
        return true;
    }

    // Douglas-Peucker simplify (tolerance m).
    bool RpSimplifyNodes(RoadData road, float tolerance, bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 3) return false;
        var keep = new bool[road.Nodes.Count];
        keep[0] = keep[^1] = true;
        void Recurse(int a, int b)
        {
            if (b <= a + 1) return;
            var ab = road.Nodes[b] - road.Nodes[a];
            float maxD = 0f; int maxI = -1;
            for (int i = a + 1; i < b; i++)
            {
                float d = ab.Length() < 0.001f
                    ? road.Nodes[i].DistanceTo(road.Nodes[a])
                    : (road.Nodes[i] - road.Nodes[a]).Cross(ab).Length() / ab.Length();
                if (d > maxD) { maxD = d; maxI = i; }
            }
            if (maxI > 0 && maxD > tolerance)
            {
                keep[maxI] = true;
                Recurse(a, maxI); Recurse(maxI, b);
            }
        }
        Recurse(0, road.Nodes.Count - 1);
        var nodes = road.Nodes.Where((n, i) => keep[i]).ToList();
        if (nodes.Count == road.Nodes.Count) return false;
        if (pushUndo) PushUndo();
        int before = road.Nodes.Count;
        road.Nodes = nodes;
        road.NodeWidthScales = null;
        RoadProDone(road, $"{road.Name}: simplify {before} -> {nodes.Count} node (tol {tolerance:0.0}m).");
        return true;
    }

    // ------------------------------------------------------- profile
    List<(float Dist, float Height, float Grade)> RpProfile(RoadData road)
    {
        var list = new List<(float, float, float)>();
        if (road == null) return list;
        float dist = 0f;
        for (int i = 0; i < road.Nodes.Count; i++)
        {
            float grade = 0f;
            if (i > 0)
            {
                var a = road.Nodes[i - 1]; var b = road.Nodes[i];
                float run = new Vector2(b.X - a.X, b.Z - a.Z).Length();
                dist += a.DistanceTo(b);
                grade = run > 0.01f ? (b.Y - a.Y) / run * 100f : 0f;
            }
            list.Add((dist, road.Nodes[i].Y, grade));
        }
        return list;
    }

    bool RpSetGrade(RoadData road, float gradePct, bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 2) return false;
        if (pushUndo) PushUndo();
        float y = road.Nodes[0].Y;
        for (int i = 1; i < road.Nodes.Count; i++)
        {
            var a = road.Nodes[i - 1]; var b = road.Nodes[i];
            float run = new Vector2(b.X - a.X, b.Z - a.Z).Length();
            y += run * gradePct / 100f;
            b.Y = y; road.Nodes[i] = b;
        }
        RoadProDone(road, $"{road.Name}: grade {gradePct:0.0}% set, end height {y:0.0}m.");
        return true;
    }

    bool RpRaiseLower(RoadData road, float delta, bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 1) return false;
        if (pushUndo) PushUndo();
        for (int i = 0; i < road.Nodes.Count; i++)
            road.Nodes[i] += Vector3.Up * delta;
        RoadProDone(road, $"{road.Name}: {delta:+0.0;-0.0}m {(delta >= 0 ? "raise" : "lower")} holo.");
        return true;
    }

    (float Length, float Area, int Nodes, float MaxGrade, float MinRadius)
        RpStatistics(RoadData road)
    {
        if (road == null || road.Nodes.Count < 2) return (0, 0, 0, 0, 0);
        float len = RoadLength(road);
        float minR = float.MaxValue;
        for (int i = 1; i < road.Nodes.Count - 1; i++)
        {
            var a = road.Nodes[i - 1]; var b = road.Nodes[i]; var c = road.Nodes[i + 1];
            float ab = a.DistanceTo(b), bc = b.DistanceTo(c), ca = c.DistanceTo(a);
            float area2 = (b - a).Cross(c - a).Length();
            if (area2 > 0.01f) minR = Math.Min(minR, ab * bc * ca / (2f * area2));
        }
        return (len, len * road.Width, road.Nodes.Count,
            MaxRoadGrade(road), minR == float.MaxValue ? 0f : minR);
    }
}

// ------------------------------------------------------------ part 2
public partial class Main
{
    // ---------------------------------------------------- operations
    RoadData _rpClipboard;

    bool RpConnectNearestEndpoint(RoadData road, bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 2) return false;
        RoadData best = null; Vector3 bestPt = default; bool myStart = false;
        float bestD = 60f;
        foreach (var other in _roads)
        {
            if (other == road || other.Nodes.Count < 2) continue;
            foreach (bool ms in new[] { true, false })
                foreach (var pt in new[] { other.Nodes[0], other.Nodes[^1] })
                {
                    float d = (ms ? road.Nodes[0] : road.Nodes[^1]).DistanceTo(pt);
                    if (d < bestD) { bestD = d; best = other; bestPt = pt; myStart = ms; }
                }
        }
        if (best == null) return false;
        if (pushUndo) PushUndo();
        if (myStart) road.Nodes[0] = bestPt; else road.Nodes[^1] = bestPt;
        RoadProDone(road, $"{road.Name} endpoint {best.Name}-er endpoint-e connect holo ({bestD:0.0}m snap).");
        return true;
    }

    bool RpMakeBridge(RoadData road, float height, bool pushUndo = true)
    {
        if (road == null) return false;
        if (pushUndo) PushUndo();
        road.Bridge = true;
        road.BridgeHeight = Mathf.Clamp(height, 2f, 40f);
        RoadProDone(road, $"{road.Name}: bridge holo, height {road.BridgeHeight:0.0}m.");
        return true;
    }

    bool RpMakeTunnel(RoadData road, bool pushUndo = true)
    {
        if (road == null) return false;
        if (pushUndo) PushUndo();
        var flags = (road.Flags ?? "").Split(',',
            StringSplitOptions.RemoveEmptyEntries).ToList();
        if (!flags.Contains("Tunnel")) flags.Add("Tunnel");
        road.Flags = string.Join(",", flags);
        road.Bridge = false;
        RoadProDone(road, $"{road.Name}: tunnel flag set (Flags={road.Flags}).");
        return true;
    }

    void RpCopySettings(RoadData road)
    {
        if (road == null) return;
        _rpClipboard = CloneRoadSettings(road);
        SetStatus($"{road.Name} settings copy holo (width/lanes/surface/markings/roadside).");
    }

    bool RpPasteSettings(RoadData road, bool allRoads = false, bool pushUndo = true)
    {
        if (_rpClipboard == null) return false;
        var targets = allRoads ? _roads.ToList()
            : new List<RoadData> { road };
        targets.RemoveAll(r => r == null);
        if (targets.Count == 0) return false;
        if (pushUndo) PushUndo();
        foreach (var t in targets) CopyRoadSettings(_rpClipboard, t);
        RoadProDone(targets[0],
            $"Settings paste holo {targets.Count} road-e (width {targets[0].Width:0.0}m, surface {targets[0].Surface}).");
        return true;
    }

    string RpPresetPath => ProjectSettings.GlobalizePath("user://road_presets.json");

    bool RpSavePreset(RoadData road)
    {
        if (road == null) return false;
        var presets = RpLoadPresets();
        string name = string.IsNullOrEmpty(road.RoadClass)
            ? road.Name : road.RoadClass + " (" + road.Name + ")";
        presets[name] = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["width"] = road.Width, ["lanes"] = road.LaneCount,
            ["laneWidth"] = road.LaneWidth, ["shoulder"] = road.ShoulderWidth,
            ["surface"] = road.Surface, ["median"] = road.MedianWidth,
            ["sidewalk"] = road.SidewalkWidth, ["curb"] = road.CurbWidth,
            ["drainage"] = road.DrainageWidth, ["bank"] = road.BankAngleDeg,
        }));
        File.WriteAllText(RpPresetPath, JsonSerializer.Serialize(presets,
            new JsonSerializerOptions { WriteIndented = true }));
        SetStatus($"Road preset save holo: {name} (user://road_presets.json).");
        return true;
    }

    Dictionary<string, Dictionary<string, JsonElement>> RpLoadPresets()
    {
        try
        {
            if (File.Exists(RpPresetPath))
                return JsonSerializer.Deserialize<
                    Dictionary<string, Dictionary<string, JsonElement>>>(
                    File.ReadAllText(RpPresetPath)) ?? new();
        }
        catch { }
        return new();
    }

    bool RpApplyPreset(RoadData road, string name, bool pushUndo = true)
    {
        var presets = RpLoadPresets();
        if (road == null || !presets.TryGetValue(name, out var p)) return false;
        if (pushUndo) PushUndo();
        float F(string k, float d) => p.TryGetValue(k, out var v) &&
            v.ValueKind == JsonValueKind.Number ? (float)v.GetDouble() : d;
        road.Width = F("width", road.Width);
        road.LaneCount = (int)F("lanes", road.LaneCount);
        road.LaneWidth = F("laneWidth", road.LaneWidth);
        road.ShoulderWidth = F("shoulder", road.ShoulderWidth);
        if (p.TryGetValue("surface", out var s) &&
            s.ValueKind == JsonValueKind.String) road.Surface = s.GetString();
        road.MedianWidth = F("median", road.MedianWidth);
        road.SidewalkWidth = F("sidewalk", road.SidewalkWidth);
        road.CurbWidth = F("curb", road.CurbWidth);
        road.DrainageWidth = F("drainage", road.DrainageWidth);
        road.BankAngleDeg = F("bank", road.BankAngleDeg);
        NormalizeRoadWidth(road);
        RoadProDone(road, $"Preset apply: {name} -> {road.Name}.");
        return true;
    }

    // ------------------------------------------------------------ UI
    Panel _rpToolsPanel;
    TabContainer _rpTabs;
    Label _rpInfo, _rpStats, _rpProfileText;
    ItemList _rpNodeList, _rpPresetList;
    SpinBox _rpNodeX, _rpNodeY, _rpNodeZ, _rpAmount, _rpRadius,
        _rpExtend, _rpOffset, _rpSpacing, _rpTol, _rpGrade,
        _rpRaise, _rpEmb, _rpCut, _rpFill, _rpWidth, _rpLanes,
        _rpLaneW, _rpMedian, _rpShoulder, _rpSidewalk, _rpCurb,
        _rpDrain, _rpTexScale, _rpWorn, _rpWet, _rpSideSpacing,
        _rpBridgeH;
    OptionButton _rpSurfaceOpt;
    CheckBox _rpGuardL, _rpGuardR, _rpArrows;
    ProfileGraph _rpGraph;
    int _rpSelNode = -1;

    public partial class ProfileGraph : Control
    {
        public List<Vector2> Pts = new(); // x=dist, y=height
        public int Sel = -1;
        public Action<int, float> OnDragHeight;
        public override void _Draw()
        {
            DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.08f, 0.1f, 0.13f));
            if (Pts.Count < 2) return;
            float maxD = Math.Max(1f, Pts[^1].X);
            float minH = Pts.Min(p => p.Y), maxH = Pts.Max(p => p.Y);
            if (maxH - minH < 2f) { maxH += 1f; minH -= 1f; }
            Vector2 Map(Vector2 p) => new(
                24f + p.X / maxD * (Size.X - 48f),
                Size.Y - 24f - (p.Y - minH) / (maxH - minH) * (Size.Y - 48f));
            for (int i = 1; i < Pts.Count; i++)
                DrawLine(Map(Pts[i - 1]), Map(Pts[i]),
                    new Color(0.2f, 0.9f, 0.75f), 2.5f);
            for (int i = 0; i < Pts.Count; i++)
                DrawCircle(Map(Pts[i]), i == Sel ? 7f : 5f,
                    i == Sel ? new Color(1f, 0.75f, 0.2f)
                             : new Color(0.95f, 0.3f, 0.3f));
            DrawString(GetThemeDefaultFont(), new Vector2(24, 18),
                $"height {minH:0.0}..{maxH:0.0}m   dist 0..{maxD:0}m   (point drag = height)",
                HorizontalAlignment.Left, -1, 13, Colors.White);
        }
        public override void _GuiInput(InputEvent ev)
        {
            if (Pts.Count < 2) return;
            Vector2 pos = default; bool active = false;
            if (ev is InputEventMouseButton mb && mb.Pressed &&
                mb.ButtonIndex == MouseButton.Left)
            { pos = mb.Position; active = true; }
            else if (ev is InputEventMouseMotion mm &&
                (mm.ButtonMask & MouseButtonMask.Left) != 0)
            { pos = mm.Position; active = true; }
            if (!active) return;
            float maxD = Math.Max(1f, Pts[^1].X);
            float minH = Pts.Min(p => p.Y), maxH = Pts.Max(p => p.Y);
            if (maxH - minH < 2f) { maxH += 1f; minH -= 1f; }
            int best = 0; float bestD = 1e9f;
            for (int i = 0; i < Pts.Count; i++)
            {
                float x = 24f + Pts[i].X / maxD * (Size.X - 48f);
                float d = Math.Abs(x - pos.X);
                if (d < bestD) { bestD = d; best = i; }
            }
            Sel = best;
            float h = minH + (Size.Y - 24f - pos.Y) / (Size.Y - 48f) * (maxH - minH);
            OnDragHeight?.Invoke(best, h);
            QueueRedraw();
            AcceptEvent();
        }
    }

    Control RpPage(string title)
    {
        var page = new Control { Name = title };
        _rpTabs.AddChild(page);
        return page;
    }

    SpinBox RpSpin(Control page, string label, float x, float y,
        double min, double max, double step, double val)
    {
        MakeLabel(label, new Vector2(x, y + 4), page, 13);
        var sp = new SpinBox
        {
            MinValue = min, MaxValue = max, Step = step, Value = val,
            Position = new Vector2(x + 215, y), Size = new Vector2(105, 28),
        };
        page.AddChild(sp);
        return sp;
    }

    void BuildRoadProToolsUi(Control root)
    {
        _rpToolsPanel = MakePanel(new Rect2(305, 132, 1240, 738));
        _rpToolsPanel.Visible = false;
        root.AddChild(_rpToolsPanel);
        MakeHeader("ROAD PRO - shob road tools (selected road)",
            new Vector2(16, 10), _rpToolsPanel);
        MakeButton("Close", new Vector2(1160, 8), _rpToolsPanel,
            () => _rpToolsPanel.Visible = false);
        _rpInfo = MakeLabel("", new Vector2(16, 36), _rpToolsPanel, 13);
        _rpTabs = new TabContainer
        {
            Position = new Vector2(12, 62), Size = new Vector2(1216, 664),
        };
        _rpToolsPanel.AddChild(_rpTabs);

        // Existing lanes/banking/collision panel becomes first tab.
        if (_roadProPanel != null)
        {
            _roadProPanel.GetParent()?.RemoveChild(_roadProPanel);
            _roadProPanel.Name = "Lanes+Bank";
            _roadProPanel.Position = Vector2.Zero;
            _roadProPanel.Size = new Vector2(1216, 680);
            _roadProPanel.Visible = true;
            _rpTabs.AddChild(_roadProPanel);
        }

        // ---------------- Geometry
        var geo = RpPage("Geometry");
        MakeHeader("NODE EDIT", new Vector2(16, 10), geo);
        _rpNodeList = new ItemList
        {
            Position = new Vector2(16, 40), Size = new Vector2(330, 300),
        };
        _rpNodeList.ItemSelected += i =>
        {
            _rpSelNode = (int)i; RefreshRoadProTools();
        };
        geo.AddChild(_rpNodeList);
        _rpNodeX = RpSpin(geo, "Node X (m):", 370, 40, -100000, 100000, 0.5, 0);
        _rpNodeY = RpSpin(geo, "Node Y height (m):", 370, 74, -200, 500, 0.5, 0);
        _rpNodeZ = RpSpin(geo, "Node Z (m):", 370, 108, -100000, 100000, 0.5, 0);
        MakeButton("Apply Node XYZ", new Vector2(370, 142), geo, () =>
        {
            var r = SelRoadPro();
            if (r == null || !RpSetNode(r, _rpSelNode,
                new Vector3((float)_rpNodeX.Value, (float)_rpNodeY.Value,
                    (float)_rpNodeZ.Value)))
                SetStatus("Age node list theke node select koro.");
        });
        MakeButton("Insert Node (midpoint)", new Vector2(370, 178), geo, () =>
        {
            var r = SelRoadPro();
            int seg = Math.Clamp(_rpSelNode, 0,
                r != null ? r.Nodes.Count - 2 : 0);
            if (r == null || !RpInsertNodeMidpoint(r, seg))
                SetStatus("Insert: road/segment nai.");
            else _rpSelNode = seg + 1;
            RefreshRoadProTools();
        });
        MakeButton("Delete Node", new Vector2(590, 178), geo, () =>
        {
            var r = SelRoadPro();
            if (r == null || !RpDeleteNode(r, _rpSelNode))
                SetStatus("Delete: node select koro (min 2 node thakte hobe).");
            RefreshRoadProTools();
        });
        _rpAmount = RpSpin(geo, "Curve tension/smooth 0..1:", 370, 216, 0, 1, 0.05, 0.35);
        MakeButton("Smooth Curve", new Vector2(370, 250), geo, () =>
        { var r = SelRoadPro(); if (r != null) RpSmoothCurve(r, (float)_rpAmount.Value); });
        MakeButton("Straighten Node", new Vector2(510, 250), geo, () =>
        {
            var r = SelRoadPro();
            if (r == null || !RpStraightenNode(r, _rpSelNode))
                SetStatus("Straighten: majher node select koro.");
        });
        MakeButton("Straighten Road", new Vector2(680, 250), geo, () =>
        { var r = SelRoadPro(); if (r != null) RpStraightenRoad(r); });
        _rpRadius = RpSpin(geo, "Fillet radius (m):", 370, 288, 1, 120, 1, 18);
        MakeButton("Fillet/Round Corner", new Vector2(370, 322), geo, () =>
        {
            var r = SelRoadPro();
            if (r == null || !RpFilletCorner(r, _rpSelNode, (float)_rpRadius.Value))
                SetStatus("Fillet: corner node select koro.");
            RefreshRoadProTools();
        });
        MakeButton("Reverse Direction", new Vector2(570, 322), geo, () =>
        { var r = SelRoadPro(); if (r != null) RpReverseRoad(r); });
        MakeHeader("EXTEND / TRIM / COPY", new Vector2(16, 360), geo);
        _rpExtend = RpSpin(geo, "Extend/trim length (m):", 16, 390, 0, 1000, 5, 40);
        MakeButton("Extend Start", new Vector2(16, 426), geo, () =>
        { var r = SelRoadPro(); if (r != null) RpExtendRoad(r, true, (float)_rpExtend.Value); });
        MakeButton("Extend End", new Vector2(150, 426), geo, () =>
        { var r = SelRoadPro(); if (r != null) RpExtendRoad(r, false, (float)_rpExtend.Value); });
        MakeButton("Trim Start", new Vector2(280, 426), geo, () =>
        { var r = SelRoadPro(); if (r != null && !RpTrimRoad(r, true, (float)_rpExtend.Value)) SetStatus("Trim: road onek chhoto hoye jabe."); });
        MakeButton("Trim End", new Vector2(400, 426), geo, () =>
        { var r = SelRoadPro(); if (r != null && !RpTrimRoad(r, false, (float)_rpExtend.Value)) SetStatus("Trim: road onek chhoto hoye jabe."); });
        _rpOffset = RpSpin(geo, "Parallel offset (m):", 16, 464, 2, 200, 1, 18);
        MakeButton("Parallel Left", new Vector2(16, 500), geo, () =>
        { var r = SelRoadPro(); if (r != null) RpParallelOffset(r, (float)_rpOffset.Value, -1); });
        MakeButton("Parallel Right", new Vector2(160, 500), geo, () =>
        { var r = SelRoadPro(); if (r != null) RpParallelOffset(r, (float)_rpOffset.Value, 1); });
        MakeButton("Mirror Road (X)", new Vector2(310, 500), geo, () =>
        { var r = SelRoadPro(); if (r != null) RpMirrorRoad(r); });
        MakeHeader("ALIGN / DISTRIBUTE / SIMPLIFY", new Vector2(560, 360), geo);
        MakeButton("Align Height (avg)", new Vector2(560, 390), geo, () =>
        { var r = SelRoadPro(); if (r != null) RpAlignNodesHeight(r); });
        MakeButton("Align Line", new Vector2(730, 390), geo, () =>
        { var r = SelRoadPro(); if (r != null) RpAlignNodesLine(r); });
        MakeButton("Distribute Nodes", new Vector2(560, 426), geo, () =>
        { var r = SelRoadPro(); if (r != null) RpDistributeNodes(r); });
        _rpSpacing = RpSpin(geo, "Resample spacing (m):", 560, 464, 2, 200, 1, 25);
        MakeButton("Resample", new Vector2(560, 500), geo, () =>
        { var r = SelRoadPro(); if (r != null) RpResampleRoad(r, (float)_rpSpacing.Value); });
        _rpTol = RpSpin(geo, "Simplify tol (m):", 820, 464, 0, 30, 0.5, 2);
        MakeButton("Simplify Nodes", new Vector2(820, 500), geo, () =>
        {
            var r = SelRoadPro();
            if (r != null && !RpSimplifyNodes(r, (float)_rpTol.Value))
                SetStatus("Simplify: tolerance-e kono node bad jay na.");
            RefreshRoadProTools();
        });

        // ---------------- Profile
        var prof = RpPage("Profile");
        MakeHeader("ELEVATION PROFILE (distance vs height, point drag koro)",
            new Vector2(16, 10), prof);
        _rpGraph = new ProfileGraph
        {
            Position = new Vector2(16, 42), Size = new Vector2(760, 300),
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        _rpGraph.OnDragHeight = (idx, h) =>
        {
            var r = SelRoadPro();
            if (r == null || idx < 0 || idx >= r.Nodes.Count) return;
            var n = r.Nodes[idx]; n.Y = h;
            RpSetNode(r, idx, n, pushUndo: false);
        };
        prof.AddChild(_rpGraph);
        _rpProfileText = MakeLabel("", new Vector2(800, 42), prof, 13);
        _rpGrade = RpSpin(prof, "Set grade (%):", 16, 360, -20, 20, 0.5, 2);
        MakeButton("Apply Grade", new Vector2(16, 396), prof, () =>
        { var r = SelRoadPro(); if (r != null) RpSetGrade(r, (float)_rpGrade.Value); });
        MakeButton("Smooth Heights", new Vector2(160, 396), prof, () =>
        { var r = SelRoadPro(); if (r != null) { SmoothRoadHeights(r); RefreshRoadProTools(); } });
        MakeButton("Flatten (avg height)", new Vector2(330, 396), prof, () =>
        { var r = SelRoadPro(); if (r != null) RpAlignNodesHeight(r); });
        _rpRaise = RpSpin(prof, "Raise/lower (m):", 16, 434, -50, 50, 0.5, 2);
        MakeButton("Raise/Lower Road", new Vector2(16, 470), prof, () =>
        { var r = SelRoadPro(); if (r != null) RpRaiseLower(r, (float)_rpRaise.Value); });
        MakeHeader("EMBANKMENT / CUT / FILL", new Vector2(560, 360), prof);
        _rpEmb = RpSpin(prof, "Embankment height (m):", 560, 390, 0, 20, 0.5, 2);
        _rpCut = RpSpin(prof, "Cut slope (H:1V):", 560, 424, 0.5, 6, 0.25, 1.5);
        _rpFill = RpSpin(prof, "Fill slope (H:1V):", 560, 458, 0.5, 6, 0.25, 2);
        MakeButton("Apply Embankment/Slopes", new Vector2(560, 494), prof, () =>
        {
            var r = SelRoadPro(); if (r == null) return;
            PushUndo();
            r.EmbankmentHeight = (float)_rpEmb.Value;
            r.CutSlope = (float)_rpCut.Value;
            r.FillSlope = (float)_rpFill.Value;
            if (r.EmbankmentHeight > 0)
            {
                r.TerrainProfile = "Embankment";
                r.TerrainSize = Math.Max(r.TerrainSize,
                    r.EmbankmentHeight * r.FillSlope + 6f);
            }
            RoadProDone(r, $"{r.Name}: embankment {r.EmbankmentHeight:0.0}m, cut {r.CutSlope}:1 fill {r.FillSlope}:1, terrain ribbon {r.TerrainSize:0}m.");
        });

        // ---------------- Cross-section quick
        var cross = RpPage("Cross-Section");
        MakeHeader("CROSS-SECTION QUICK (full editor: Road Type / Lanes panel)",
            new Vector2(16, 10), cross);
        _rpWidth = RpSpin(cross, "Road width (m):", 16, 44, 2, 60, 0.5, 7);
        _rpLanes = RpSpin(cross, "Lanes:", 16, 78, 1, 12, 1, 2);
        _rpLaneW = RpSpin(cross, "Lane width (m):", 16, 112, 2.5, 4, 0.1, 3.5);
        _rpMedian = RpSpin(cross, "Median width (m):", 16, 146, 0, 12, 0.5, 0);
        _rpShoulder = RpSpin(cross, "Shoulder each side (m):", 16, 180, 0, 5, 0.5, 1);
        _rpSidewalk = RpSpin(cross, "Sidewalk width (m):", 460, 44, 0, 6, 0.5, 1.5);
        _rpCurb = RpSpin(cross, "Curb width (m):", 460, 78, 0, 2, 0.1, 0);
        _rpDrain = RpSpin(cross, "Drainage width (m):", 460, 112, 0, 4, 0.25, 0);
        _rpGuardL = new CheckBox { Text = "Guardrail left", Position = new Vector2(460, 150) };
        _rpGuardR = new CheckBox { Text = "Guardrail right", Position = new Vector2(620, 150) };
        cross.AddChild(_rpGuardL); cross.AddChild(_rpGuardR);
        MakeButton("Apply Cross-Section", new Vector2(16, 224), cross, () =>
        {
            var r = SelRoadPro(); if (r == null) return;
            PushUndo();
            r.Width = (float)_rpWidth.Value;
            r.LaneCount = (int)_rpLanes.Value;
            r.LaneWidth = (float)_rpLaneW.Value;
            r.MedianWidth = (float)_rpMedian.Value;
            r.Divided = r.MedianWidth > 0;
            r.ShoulderWidth = (float)_rpShoulder.Value;
            r.SidewalkWidth = (float)_rpSidewalk.Value;
            r.CurbWidth = (float)_rpCurb.Value;
            r.DrainageWidth = (float)_rpDrain.Value;
            r.Railing = _rpGuardL.ButtonPressed || _rpGuardR.ButtonPressed;
            var side = EnsureRoadside(r);
            side.RemoveAll(e => e.Type == "GuardrailWBeam");
            if (_rpGuardL.ButtonPressed)
                side.Add(new RoadsideEntry { Type = "GuardrailWBeam", Side = "Left", Spacing = 4 });
            if (_rpGuardR.ButtonPressed)
                side.Add(new RoadsideEntry { Type = "GuardrailWBeam", Side = "Right", Spacing = 4 });
            NormalizeRoadWidth(r);
            RoadProDone(r, $"{r.Name}: cross-section width {r.Width:0.0}m lanes {r.LaneCount} median {r.MedianWidth:0.0}m.");
        });

        // ---------------- Surface
        var surf = RpPage("Surface");
        MakeHeader("SURFACE QUICK", new Vector2(16, 10), surf);
        MakeLabel("Surface type:", new Vector2(16, 48), surf, 13);
        _rpSurfaceOpt = new OptionButton { Position = new Vector2(231, 44) };
        foreach (var s in RoadSurfaces) _rpSurfaceOpt.AddItem(s);
        surf.AddChild(_rpSurfaceOpt);
        _rpTexScale = RpSpin(surf, "Texture scale:", 16, 82, 0.1, 8, 0.1, 1);
        _rpWorn = RpSpin(surf, "Worn/dirt amount 0..1:", 16, 116, 0, 1, 0.05, 0.25);
        _rpWet = RpSpin(surf, "Wetness override 0..1:", 16, 150, 0, 1, 0.05, 0);
        MakeLabel("Tint:", new Vector2(16, 192), surf, 13);
        foreach (var (name, hex, x) in new[]
            { ("White", "#ffffff", 90f), ("Grey", "#b8b8b8", 190f),
              ("Dark", "#777777", 280f), ("Warm", "#d8c8b0", 370f) })
        {
            string h = hex;
            MakeButton(name, new Vector2(x, 188), surf, () =>
            {
                var r = SelRoadPro(); if (r == null) return;
                PushUndo(); r.TintHex = h;
                RoadProDone(r, $"{r.Name}: tint {name}.");
            });
        }
        MakeButton("Apply Surface", new Vector2(16, 232), surf, () =>
        {
            var r = SelRoadPro(); if (r == null) return;
            PushUndo();
            r.Surface = RoadSurfaces[Math.Clamp(_rpSurfaceOpt.Selected, 0,
                RoadSurfaces.Length - 1)];
            r.TexScale = (float)_rpTexScale.Value;
            r.WornAmount = (float)_rpWorn.Value;
            r.Wetness = (float)_rpWet.Value;
            if (r.Markings != null)
                foreach (var m in r.Markings) m.Worn = r.WornAmount;
            RoadProDone(r, $"{r.Name}: surface {r.Surface}, worn {r.WornAmount:0.00}, wet {r.Wetness:0.00}.");
        });

        // ---------------- Markings quick
        var mark = RpPage("Markings");
        MakeHeader("MARKINGS QUICK (full editor: Markings Pro panel)",
            new Vector2(16, 10), mark);
        float mx = 16;
        foreach (var preset in BdRoadPresets)
        {
            string p = preset;
            MakeButton(p + " preset", new Vector2(mx, 44), mark, () =>
            {
                var r = SelRoadPro(); if (r == null) return;
                ApplyBdPreset(r, p); RefreshRoadProTools();
            });
            mx += 170;
        }
        MakeButton("Center: Solid", new Vector2(16, 84), mark, () =>
            RpQuickMarking("CenterSolid"));
        MakeButton("Center: Broken", new Vector2(170, 84), mark, () =>
            RpQuickMarking("CenterBroken"));
        MakeButton("Center: Double Yellow", new Vector2(330, 84), mark, () =>
            RpQuickMarking("DoubleYellow"));
        MakeButton("Edge Lines", new Vector2(560, 84), mark, () =>
            RpQuickMarking("EdgeLine"));
        MakeButton("Lane Dividers", new Vector2(690, 84), mark, () =>
            RpQuickMarking("LaneDivider"));
        _rpArrows = new CheckBox
        {
            Text = "Direction arrows", Position = new Vector2(16, 124),
        };
        _rpArrows.Toggled += on =>
        {
            var r = SelRoadPro(); if (r == null) return;
            PushUndo();
            var list = EnsureMarkings(r);
            list.RemoveAll(m => m.Type == "ArrowStraight");
            if (on) list.Add(DefaultMarking("ArrowStraight"));
            RoadProDone(r, $"{r.Name}: arrows {(on ? "ON" : "OFF")}.");
        };
        mark.AddChild(_rpArrows);
        MakeButton("Zebra at Start", new Vector2(16, 160), mark, () =>
            RpQuickZebra(atStart: true));
        MakeButton("Zebra at End", new Vector2(180, 160), mark, () =>
            RpQuickZebra(atStart: false));
        MakeButton("Clear Markings", new Vector2(340, 160), mark, () =>
        {
            var r = SelRoadPro(); if (r == null) return;
            PushUndo(); EnsureMarkings(r).Clear();
            RoadProDone(r, $"{r.Name}: markings clear (nijer marks jog koro).");
        });

        // ---------------- Roadside quick
        var side2 = RpPage("Roadside");
        MakeHeader("ROADSIDE QUICK-ADD (full editor: Markings Pro > Roadside)",
            new Vector2(16, 10), side2);
        _rpSideSpacing = RpSpin(side2, "Spacing (m):", 16, 44, 4, 200, 1, 35);
        foreach (var (label, type, x, y) in new[]
        {
            ("Street Lights", "StreetLight", 16f, 84f),
            ("Guardrail Both", "GuardrailWBeam", 190f, 84f),
            ("Delineators", "Delineator", 370f, 84f),
            ("Road Studs", "RoadStud", 530f, 84f),
            ("Concrete Barrier", "ConcreteBarrier", 16f, 122f),
            ("Kilometer Posts", "KilometerPost", 220f, 122f),
            ("Drain Covers", "DrainCover", 430f, 122f),
        })
        {
            string t = type;
            MakeButton(label, new Vector2(x, y), side2, () =>
            {
                var r = SelRoadPro(); if (r == null) return;
                PushUndo();
                EnsureRoadside(r).Add(new RoadsideEntry
                {
                    Type = t, Side = "Both",
                    Spacing = (float)_rpSideSpacing.Value,
                });
                RoadProDone(r, $"{r.Name}: {t} jog holo spacing {_rpSideSpacing.Value:0}m.");
            });
        }
        MakeButton("Electric Poles ON/OFF", new Vector2(16, 164), side2, () =>
            RpToggleFlag("NoPoles", "Electric poles"));
        MakeButton("Drainage ON/OFF", new Vector2(240, 164), side2, () =>
            RpToggleFlag("NoDrainage", "Drainage"));
        MakeButton("Trees/Vegetation Dense", new Vector2(440, 164), side2, () =>
        {
            var r = SelRoadPro(); if (r == null) return;
            PushUndo(); r.VegetationDensity = 90f;
            RoadProDone(r, $"{r.Name}: vegetation density 90%.");
        });
        MakeButton("Clear Roadside", new Vector2(16, 204), side2, () =>
        {
            var r = SelRoadPro(); if (r == null) return;
            PushUndo(); EnsureRoadside(r).Clear();
            RoadProDone(r, $"{r.Name}: roadside clear holo.");
        });

        // ---------------- Operations
        var ops = RpPage("Operations");
        MakeHeader("OPERATIONS", new Vector2(16, 10), ops);
        MakeButton("Split at Selected Node", new Vector2(16, 44), ops, () =>
        {
            var r = SelRoadPro();
            if (r == null || !SplitRoadAtNode(r, _rpSelNode))
                SetStatus("Split: Geometry tab-e majher node select koro.");
            RefreshRoadProTools();
        });
        MakeButton("Merge Nearest Road", new Vector2(240, 44), ops, () =>
        {
            var r = SelRoadPro(); if (r == null) return;
            var other = _roads.Where(x => x != r && x.Nodes.Count >= 2)
                .OrderBy(x => Math.Min(x.Nodes[0].DistanceTo(r.Nodes[^1]),
                    x.Nodes[^1].DistanceTo(r.Nodes[^1]))).FirstOrDefault();
            if (other == null || !MergeRoads(r, other))
                SetStatus("Merge: kachakachi (30m) road nai.");
            RefreshRoadProTools();
        });
        MakeButton("Connect Nearest Endpoint", new Vector2(450, 44), ops, () =>
        {
            var r = SelRoadPro();
            if (r == null || !RpConnectNearestEndpoint(r))
                SetStatus("Connect: 60m-er moddhe onno road endpoint nai.");
        });
        _rpBridgeH = RpSpin(ops, "Bridge height (m):", 16, 84, 2, 40, 0.5, 6);
        MakeButton("Make Bridge", new Vector2(16, 120), ops, () =>
        { var r = SelRoadPro(); if (r != null) RpMakeBridge(r, (float)_rpBridgeH.Value); });
        MakeButton("Make Tunnel", new Vector2(170, 120), ops, () =>
        { var r = SelRoadPro(); if (r != null) RpMakeTunnel(r); });
        MakeButton("Copy Settings", new Vector2(16, 164), ops, () =>
            RpCopySettings(SelRoadPro()));
        MakeButton("Paste Settings", new Vector2(180, 164), ops, () =>
        {
            if (!RpPasteSettings(SelRoadPro()))
                SetStatus("Age Copy Settings koro.");
        });
        MakeButton("Paste to ALL Roads", new Vector2(340, 164), ops, () =>
        {
            if (!RpPasteSettings(SelRoadPro(), allRoads: true))
                SetStatus("Age Copy Settings koro.");
        });
        MakeButton("Save as Preset", new Vector2(16, 204), ops, () =>
        {
            if (RpSavePreset(SelRoadPro())) RefreshRoadProTools();
        });
        _rpPresetList = new ItemList
        {
            Position = new Vector2(16, 240), Size = new Vector2(360, 180),
        };
        ops.AddChild(_rpPresetList);
        MakeButton("Apply Selected Preset", new Vector2(400, 240), ops, () =>
        {
            var sel = _rpPresetList.GetSelectedItems();
            if (sel.Length == 0) { SetStatus("Preset list theke select koro."); return; }
            RpApplyPreset(SelRoadPro(), _rpPresetList.GetItemText(sel[0]));
        });
        _rpStats = MakeLabel("", new Vector2(620, 44), ops, 14);
    }

    void RpQuickMarking(string type)
    {
        var r = SelRoadPro(); if (r == null) return;
        PushUndo();
        var list = EnsureMarkings(r);
        list.RemoveAll(m => m.Type == type);
        list.Add(DefaultMarking(type));
        RoadProDone(r, $"{r.Name}: {type} marking jog holo (editable).");
    }

    void RpQuickZebra(bool atStart)
    {
        var r = SelRoadPro(); if (r == null) return;
        PushUndo();
        var z = DefaultMarking("ZebraCrossing");
        z.StartDist = atStart ? 3f : Math.Max(3f, RoadLength(r) - 9f);
        EnsureMarkings(r).Add(z);
        RoadProDone(r, $"{r.Name}: zebra {(atStart ? "start" : "end")}-e boslo.");
    }

    void RpToggleFlag(string flag, string label)
    {
        var r = SelRoadPro(); if (r == null) return;
        PushUndo();
        var flags = (r.Flags ?? "").Split(',',
            StringSplitOptions.RemoveEmptyEntries).ToList();
        bool off = flags.Contains(flag);
        if (off) flags.Remove(flag); else flags.Add(flag);
        r.Flags = string.Join(",", flags);
        RoadProDone(r, $"{r.Name}: {label} {(off ? "ON" : "OFF")}.");
    }

    void RefreshRoadProTools()
    {
        var r = SelRoadPro();
        if (r == null || _rpInfo == null) return;
        var st = RpStatistics(r);
        _rpInfo.Text = $"{r.Name}: length {st.Length:0}m, width {r.Width:0.0}m, " +
            $"nodes {st.Nodes}, lanes {RoadLanes(r)}, surface {r.Surface}, " +
            $"max grade {st.MaxGrade:0.0}%, min radius {(st.MinRadius > 0 ? st.MinRadius.ToString("0") + "m" : "-")}";
        if (_rpStats != null)
            _rpStats.Text = "STATISTICS\n" +
                $"Length: {st.Length:0.0} m\nArea: {st.Area:0} m2\n" +
                $"Nodes: {st.Nodes}\nMax grade: {st.MaxGrade:0.0}%\n" +
                $"Min radius: {(st.MinRadius > 0 ? st.MinRadius.ToString("0.0") + " m" : "-")}\n" +
                $"Width: {r.Width:0.0} m   Lanes: {RoadLanes(r)}";
        if (_rpNodeList != null)
        {
            _rpNodeList.Clear();
            var profile = RpProfile(r);
            for (int i = 0; i < r.Nodes.Count; i++)
            {
                var n = r.Nodes[i];
                _rpNodeList.AddItem(
                    $"{i}: ({n.X:0.0}, {n.Y:0.0}, {n.Z:0.0})  d={profile[i].Dist:0}m g={profile[i].Grade:0.0}%");
            }
            _rpSelNode = Math.Clamp(_rpSelNode, 0, Math.Max(0, r.Nodes.Count - 1));
            if (r.Nodes.Count > 0)
            {
                _rpNodeList.Select(_rpSelNode);
                var n = r.Nodes[_rpSelNode];
                _rpNodeX.Value = n.X; _rpNodeY.Value = n.Y; _rpNodeZ.Value = n.Z;
            }
        }
        if (_rpGraph != null)
        {
            _rpGraph.Pts = RpProfile(r)
                .Select(p => new Vector2(p.Dist, p.Height)).ToList();
            _rpGraph.Sel = _rpSelNode;
            _rpGraph.QueueRedraw();
        }
        if (_rpProfileText != null)
            _rpProfileText.Text = "Segment grades:\n" + string.Join("\n",
                RpProfile(r).Skip(1).Select((p, i) =>
                    $"seg {i}: {p.Grade:0.0}%  h={p.Height:0.0}m"));
        if (_rpWidth != null)
        {
            _rpWidth.Value = r.Width; _rpLanes.Value = Math.Max(1, RoadLanes(r));
            _rpLaneW.Value = r.LaneWidth; _rpMedian.Value = r.MedianWidth;
            _rpShoulder.Value = r.ShoulderWidth;
            _rpSidewalk.Value = r.SidewalkWidth; _rpCurb.Value = r.CurbWidth;
            _rpDrain.Value = r.DrainageWidth;
            _rpEmb.Value = r.EmbankmentHeight; _rpCut.Value = r.CutSlope;
            _rpFill.Value = r.FillSlope;
            _rpTexScale.Value = r.TexScale; _rpWorn.Value = r.WornAmount;
            _rpWet.Value = r.Wetness;
            int si = Array.IndexOf(RoadSurfaces, r.Surface);
            if (si >= 0) _rpSurfaceOpt.Selected = si;
            _rpArrows.ButtonPressed = r.Markings != null &&
                r.Markings.Any(m => m.Type == "ArrowStraight");
        }
        if (_rpPresetList != null)
        {
            _rpPresetList.Clear();
            foreach (var name in RpLoadPresets().Keys) _rpPresetList.AddItem(name);
        }
        RefreshRoadProPanel();
    }

    void ShowRoadProToolsDemo()
    {
        var road = _roads.FirstOrDefault(r => !r.Bridge) ?? _roads.FirstOrDefault();
        if (road == null) return;
        _currentRoad = road;
        _rpSelNode = Math.Min(2, road.Nodes.Count - 1);
        SetItemType("Road");
        _texClosedKey = string.Join("|",
            CurrentTexTargets().Select(t => t.Key));
        _texPanel.Visible = false;
        _rpToolsPanel.Visible = true;
        _rpTabs.CurrentTab = 1; // Geometry
        RefreshRoadProTools();
        var mid = road.Nodes[road.Nodes.Count / 2];
        _camTarget = mid;
        _camDist = 85f; _camYaw = -0.55f; _camPitch = -0.7f;
        UpdateCamera();
        UpdateStreaming(true);
        SetStatus("Road Pro: Geometry/Profile/Cross/Surface/Markings/Roadside/Operations tabs.");
    }
}
