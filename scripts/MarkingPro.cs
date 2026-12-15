using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Professional Road Marking system (v2.17.0).
// Markings are a SEPARATE editable data layer: each road owns a list
// of MarkingEntry (stable Id, referencing the road by containment),
// persisted in the .bdmap DTO. They are never merged into the road
// ribbon mesh; rebuilding markings only rebuilds the marking meshes
// inside the road holder. Legacy roads (Markings == null) keep the
// old simple center/edge/lane/arrow settings until first edited in
// the Markings Pro panel / MCP / BD preset, which migrates them via
// EnsureMarkings() with identical visuals.
public partial class Main
{
    // Marking geometry height above spline centre. Road ribbon is at
    // y=0.05, so markings float 25 mm above asphalt: no z-fighting,
    // no visible float at editor distances.
    public const float MarkingSurfaceOffset = 0.075f;
    public const float RoadSurfaceY = 0.05f;

    public class MarkingEntry
    {
        public string Id = Guid.NewGuid().ToString("N")[..8];
        public string Type = "CenterBroken";
        public string Color = "White";      // White/Yellow/Green/Red/Blue/Black
        public string Side = "Both";        // Both/Left/Right (edge-type lines)
        public float Width = 0.16f;         // line width / band width (m)
        public float DashOn = 3f, DashOff = 3f; // DashOff 0 = solid
        public float Offset = 0f;           // from centre; 0 = auto for type
        public float StartDist = 0f;        // along road (m)
        public float EndDist = 0f;          // 0 = to road end
        public float Interval = 50f;        // decal repeat spacing (m)
        public float Scale = 1f;            // decal scale
        public float Opacity = 1f;
        public float Worn = 0.25f;          // 0 fresh .. 1 heavily worn
        public bool Reflective = false;
        public bool Reverse = false;        // flip travel direction / sides
        public MarkingEntry Clone() => (MarkingEntry)MemberwiseClone();
    }

    public class RoadsideEntry
    {
        public string Id = Guid.NewGuid().ToString("N")[..8];
        public string Type = "GuardrailWBeam";
        public string Side = "Both";        // Both/Left/Right
        public float Offset = 1.2f;         // from road edge (m, may be <0)
        public float Spacing = 4f;          // between repeated objects (m)
        public float StartDist = 0f, EndDist = 0f; // 0 end = road end
        public float Density = 1f;          // 0..1 keep probability
        public float Jitter = 0f;           // position jitter (m)
        public float RandomScale = 0f;      // +/- fraction
        public float RandomRotation = 0f;   // +/- degrees
        public float HeightOffset = 0f;
        public float Scale = 1f;
        public RoadsideEntry Clone() => (RoadsideEntry)MemberwiseClone();
    }

    public static readonly string[] MarkingTypes =
    {
        "CenterSolid", "CenterBroken", "DoubleYellow", "DoubleWhite",
        "SolidBroken", "NoPassing", "EdgeLine", "ShoulderLine",
        "EmergencyLane", "LaneDivider", "BusLane", "CycleLane",
        "GiveWayTriangle", "ArrowStraight", "ArrowLeft", "ArrowRight",
        "ArrowUTurn", "ArrowStraightTurn", "BusStopBox", "ParkingLines",
        "SpeedBreaker", "SchoolZone", "RailwayCrossing", "ZebraCrossing",
        "StopLine",
    };

    public static readonly string[] RoadsideTypes =
    {
        "GuardrailWBeam", "ConcreteBarrier", "SteelBarrier",
        "CableBarrier", "Delineator", "RoadStud", "FlexibleBollard",
        "SafetyFence", "CrashCushion", "StreetLight", "KilometerPost",
        "BusShelter", "Bench", "Dustbin", "ConcreteDrain", "Gutter",
        "DrainCover", "Culvert",
        // Roadside Infrastructure Pro electrical
        "Transformer", "ServiceDropCable",
    };

    public static readonly string[] BdRoadPresets =
        { "Village", "District", "Regional", "National", "Urban" };

    static bool IsDecalType(string t) => t is "GiveWayTriangle"
        or "ArrowStraight" or "ArrowLeft" or "ArrowRight" or "ArrowUTurn"
        or "ArrowStraightTurn" or "BusStopBox" or "ParkingLines"
        or "SpeedBreaker" or "SchoolZone" or "RailwayCrossing"
        or "ZebraCrossing" or "StopLine";

    public static MarkingEntry DefaultMarking(string type)
    {
        var m = new MarkingEntry { Type = type };
        switch (type)
        {
            case "CenterSolid": m.DashOff = 0; break;
            case "CenterBroken": m.DashOn = 3; m.DashOff = 4.5f; break;
            case "DoubleYellow": m.Color = "Yellow"; m.DashOff = 0; m.Width = 0.14f; break;
            case "DoubleWhite": m.DashOff = 0; m.Width = 0.14f; break;
            case "SolidBroken": m.Color = "Yellow"; m.DashOn = 3; m.DashOff = 3; break;
            case "NoPassing": m.Color = "Yellow"; m.DashOff = 0; m.Width = 0.14f; break;
            case "EdgeLine": m.DashOff = 0; m.Width = 0.18f; break;
            case "ShoulderLine": m.DashOff = 0; m.Width = 0.15f; break;
            case "EmergencyLane": m.Width = 2.2f; m.DashOff = 0; m.Opacity = 0.55f; break;
            case "LaneDivider": m.DashOn = 3; m.DashOff = 4.5f; m.Width = 0.14f; break;
            case "BusLane": m.Color = "Red"; m.Width = 3.2f; m.DashOff = 0; m.Opacity = 0.75f; m.Side = "Left"; break;
            case "CycleLane": m.Color = "Green"; m.Width = 1.6f; m.DashOff = 0; m.Opacity = 0.8f; break;
            case "GiveWayTriangle": m.Interval = 0; break;
            case "ArrowStraight": case "ArrowLeft": case "ArrowRight":
            case "ArrowUTurn": case "ArrowStraightTurn": m.Interval = 50; break;
            case "BusStopBox": m.Color = "Yellow"; m.Interval = 0; m.Side = "Left"; break;
            case "ParkingLines": m.Interval = 5.5f; m.Side = "Right"; break;
            case "SpeedBreaker": m.Color = "Yellow"; m.Interval = 0; break;
            case "SchoolZone": m.Color = "Yellow"; m.Interval = 0; break;
            case "RailwayCrossing": m.Interval = 0; break;
            case "ZebraCrossing": m.Interval = 0; break;
            case "StopLine": m.Interval = 0; break;
        }
        return m;
    }

    public static RoadsideEntry DefaultRoadside(string type)
    {
        var r = new RoadsideEntry { Type = type };
        switch (type)
        {
            case "GuardrailWBeam": r.Spacing = 4; r.Offset = 1.0f; break;
            case "ConcreteBarrier": r.Spacing = 2; r.Offset = 0.8f; break;
            case "SteelBarrier": r.Spacing = 4; r.Offset = 1.0f; break;
            case "CableBarrier": r.Spacing = 3; r.Offset = 1.2f; break;
            case "Delineator": r.Spacing = 25; r.Offset = 0.9f; break;
            case "RoadStud": r.Spacing = 12; r.Offset = -0.35f; break;
            case "FlexibleBollard": r.Spacing = 8; r.Offset = 0.5f; break;
            case "SafetyFence": r.Spacing = 3; r.Offset = 2.5f; break;
            case "CrashCushion": r.Spacing = 0; r.Offset = 0.8f; r.Side = "Right"; break;
            case "StreetLight": r.Spacing = 35; r.Offset = 1.4f; break;
            case "KilometerPost": r.Spacing = 1000; r.Offset = 1.6f; r.Side = "Left"; break;
            case "BusShelter": r.Spacing = 400; r.Offset = 2.2f; r.Side = "Left"; break;
            case "Bench": r.Spacing = 120; r.Offset = 2.0f; break;
            case "Dustbin": r.Spacing = 150; r.Offset = 1.8f; break;
            case "ConcreteDrain": r.Spacing = 0; r.Offset = 1.1f; break;
            case "Gutter": r.Spacing = 0; r.Offset = 0.35f; break;
            case "DrainCover": r.Spacing = 2.2f; r.Offset = 1.1f; break;
            case "Culvert": r.Spacing = 0; r.Offset = 0; r.Side = "Both"; break;
            case "Transformer": r.Spacing = 150; r.Offset = 2.6f; r.Side = "Right"; break;
            case "ServiceDropCable": r.Spacing = 42; r.Offset = 2.2f; break;
        }
        return r;
    }

    // Migrate legacy simple settings to the entry list (same visuals).
    List<MarkingEntry> EnsureMarkings(RoadData road)
    {
        if (road.Markings != null) return road.Markings;
        var list = new List<MarkingEntry>();
        if (road.MarkEdge)
        {
            var e = DefaultMarking("EdgeLine");
            e.Color = road.MarkEdgeColor;
            list.Add(e);
        }
        switch (road.MarkCenter)
        {
            case "Solid":
                var s = DefaultMarking("CenterSolid");
                s.Color = road.MarkCenterColor; list.Add(s); break;
            case "Dashed":
                var d = DefaultMarking("CenterBroken");
                d.Color = road.MarkCenterColor; d.DashOff = 3; list.Add(d); break;
            case "Double":
                var db = DefaultMarking(road.MarkCenterColor == "Yellow"
                    ? "DoubleYellow" : "DoubleWhite");
                list.Add(db); break;
        }
        if (RoadLanes(road) > 1) list.Add(DefaultMarking("LaneDivider"));
        if (road.MarkArrows is "Straight" or "Left" or "Right")
        {
            var a = DefaultMarking("Arrow" + road.MarkArrows);
            a.Interval = road.MarkArrowInterval > 0 ? road.MarkArrowInterval : 50;
            list.Add(a);
        }
        road.Markings = list;
        return list;
    }

    List<RoadsideEntry> EnsureRoadside(RoadData road) =>
        road.Roadside ??= new List<RoadsideEntry>();

    // ------------------------------------------------ BD presets
    // One-click Bangladesh road-class marking + roadside sets.
    // Configurable afterwards in the panel; nothing is hardcoded
    // into geometry.
    void ApplyBdPreset(RoadData road, string preset, bool pushUndo = true)
    {
        if (pushUndo) PushUndo();
        var marks = new List<MarkingEntry>();
        var side = new List<RoadsideEntry>();
        MarkingEntry M(string t) { var m = DefaultMarking(t); marks.Add(m); return m; }
        RoadsideEntry R(string t) { var r = DefaultRoadside(t); side.Add(r); return r; }
        switch (preset)
        {
            case "Village":
                M("CenterBroken").DashOff = 6;
                M("EdgeLine");
                R("ConcreteDrain");
                R("Delineator").Spacing = 50;
                break;
            case "District":
                M("CenterBroken");
                M("EdgeLine");
                M("LaneDivider");
                R("RoadStud");
                R("Delineator");
                R("GuardrailWBeam");
                break;
            case "Regional":
                M("CenterBroken");
                M("EdgeLine");
                M("LaneDivider");
                M("ArrowStraight").Interval = 80;
                R("GuardrailWBeam");
                R("KilometerPost");
                R("Delineator");
                R("RoadStud");
                break;
            case "National":
                road.LaneCount = 4; road.MarkLanes = 4;
                road.ShoulderWidth = Math.Max(road.ShoulderWidth, 1.5f);
                road.WidthFromLanes = true;
                NormalizeRoadWidth(road);
                M("DoubleYellow");
                M("EdgeLine");
                M("LaneDivider");
                M("ShoulderLine");
                M("ArrowStraight").Interval = 100;
                R("GuardrailWBeam");
                R("RoadStud");
                R("KilometerPost");
                R("StreetLight");
                R("CrashCushion");
                break;
            case "Urban":
                M("CenterSolid");
                M("EdgeLine");
                M("LaneDivider");
                M("CycleLane");
                M("ArrowStraightTurn").Interval = 40;
                var zb = M("ZebraCrossing"); zb.StartDist = 30;
                var sl = M("StopLine"); sl.StartDist = 26;
                var gw = M("GiveWayTriangle"); gw.StartDist = 22;
                M("ParkingLines");
                var bs = M("BusStopBox"); bs.StartDist = 55;
                R("StreetLight").Spacing = 28;
                R("BusShelter");
                R("Dustbin");
                R("Gutter");
                break;
            default:
                SetStatus($"Unknown BD preset '{preset}' " +
                          $"({string.Join("/", BdRoadPresets)}).");
                return;
        }
        road.Markings = marks;
        road.Roadside = side;
        RebuildRoadOnly(road);
        MarkDirty();
        SetStatus($"BD preset {preset} applied to {road.Name}: " +
                  $"{marks.Count} markings, {side.Count} roadside systems.");
    }

    // ------------------------------------------------ spline frames
    // Resampled spline frames at ~step metres so dash phase is by
    // travelled distance (consistent on curves), not sample index.
    struct RoadFrame
    {
        public Vector3 Pos;      // centre point
        public Vector3 Dir;      // travel direction (horizontal)
        public Vector3 Lateral;  // banked side axis (+ = right)
        public Vector3 Normal;   // banked surface normal
        public float Dist;
        public Vector3 Point(float offset, float y) =>
            Pos + Lateral * offset + Normal * y;
    }

    List<RoadFrame> RoadFrames(RoadData road, List<Vector3> pts,
        float step = 0.75f)
    {
        var frames = new List<RoadFrame>();
        if (pts.Count < 2) return frames;
        var banks = RoadBankAngles(road, pts);
        float total = 0;
        var cum = new float[pts.Count];
        for (int i = 1; i < pts.Count; i++)
        {
            total += pts[i].DistanceTo(pts[i - 1]);
            cum[i] = total;
        }
        int count = Math.Clamp((int)(total / step) + 1, 2, 30000);
        int seg = 1;
        for (int k = 0; k < count; k++)
        {
            float d = total * k / (count - 1);
            while (seg < pts.Count - 1 && cum[seg] < d) seg++;
            float segLen = Math.Max(0.0001f, cum[seg] - cum[seg - 1]);
            float t = Mathf.Clamp((d - cum[seg - 1]) / segLen, 0, 1);
            var pos = pts[seg - 1].Lerp(pts[seg], t);
            var dir = pts[seg] - pts[seg - 1];
            dir.Y = 0;
            dir = dir.Length() > 0.001f ? dir.Normalized() : Vector3.Forward;
            float bank = Mathf.DegToRad(
                banks[seg - 1] + (banks[seg] - banks[seg - 1]) * t);
            var side = new Vector3(-dir.Z, 0, dir.X);
            frames.Add(new RoadFrame
            {
                Pos = pos, Dir = dir, Dist = d,
                Lateral = side * Mathf.Cos(bank) + Vector3.Up * Mathf.Sin(bank),
                Normal = -side * Mathf.Sin(bank) + Vector3.Up * Mathf.Cos(bank),
            });
        }
        return frames;
    }

    static RoadFrame FrameAt(List<RoadFrame> frames, float dist)
    {
        if (frames.Count == 0) return default;
        if (dist <= 0) return frames[0];
        if (dist >= frames[^1].Dist) return frames[^1];
        int lo = 0, hi = frames.Count - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (frames[mid].Dist <= dist) lo = mid; else hi = mid;
        }
        float span = Math.Max(0.0001f, frames[hi].Dist - frames[lo].Dist);
        float t = (dist - frames[lo].Dist) / span;
        var a = frames[lo]; var b = frames[hi];
        return new RoadFrame
        {
            Pos = a.Pos.Lerp(b.Pos, t),
            Dir = a.Dir.Lerp(b.Dir, t).Normalized(),
            Lateral = a.Lateral.Lerp(b.Lateral, t).Normalized(),
            Normal = a.Normal.Lerp(b.Normal, t).Normalized(),
            Dist = dist,
        };
    }

    // ------------------------------------------------ mesh accumulator
    // Merged geometry (one draw call per material group) that also
    // exports cleanly to GLB/OBJ, unlike MultiMesh instances.
    class MeshAccum
    {
        public readonly List<Vector3> V = new(), N = new();
        public readonly List<Vector2> Uv = new();
        public readonly List<int> I = new();
        public bool Empty => I.Count == 0;

        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            // a-b-c-d around the quad; normal from winding
            var n = (b - a).Cross(d - a);
            n = n.Length() > 0.0001f ? n.Normalized() : Vector3.Up;
            int s = V.Count;
            V.AddRange(new[] { a, b, c, d });
            for (int i = 0; i < 4; i++) N.Add(n);
            Uv.AddRange(new[]
                { new Vector2(0, 0), new Vector2(1, 0),
                  new Vector2(1, 1), new Vector2(0, 1) });
            I.AddRange(new[] { s, s + 1, s + 2, s, s + 2, s + 3 });
        }

        // Horizontal quad with explicit UVs; winding auto-corrected
        // so the normal always faces up (no inverted road surfaces).
        public void QuadUvUp(Vector3 a, Vector3 b, Vector3 c, Vector3 d,
            Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud)
        {
            var n = (b - a).Cross(d - a);
            if (n.Y < 0) { (b, d) = (d, b); (ub, ud) = (ud, ub); n = -n; }
            n = n.Length() > 0.0001f ? n.Normalized() : Vector3.Up;
            int s = V.Count;
            V.AddRange(new[] { a, b, c, d });
            for (int i = 0; i < 4; i++) N.Add(n);
            Uv.AddRange(new[] { ua, ub, uc, ud });
            I.AddRange(new[] { s, s + 1, s + 2, s, s + 2, s + 3 });
        }

        public void QuadUp(Vector3 a, Vector3 b, Vector3 c, Vector3 d) =>
            QuadUvUp(a, b, c, d, new Vector2(0, 0), new Vector2(1, 0),
                     new Vector2(1, 1), new Vector2(0, 1));

        public void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 normal)
        {
            int s = V.Count;
            V.AddRange(new[] { a, b, c });
            for (int i = 0; i < 3; i++) N.Add(normal);
            Uv.AddRange(new[]
                { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 1) });
            I.AddRange(new[] { s, s + 1, s + 2 });
        }

        // Oriented box: axes right/up/forward (unit), half extents.
        public void Box(Vector3 centre, Vector3 right, Vector3 up,
            Vector3 fwd, Vector3 half)
        {
            Vector3 C(float x, float y, float z) =>
                centre + right * (x * half.X) + up * (y * half.Y)
                       + fwd * (z * half.Z);
            Quad(C(-1, 1, -1), C(1, 1, -1), C(1, 1, 1), C(-1, 1, 1));   // top
            Quad(C(-1, -1, 1), C(1, -1, 1), C(1, -1, -1), C(-1, -1, -1)); // bottom
            Quad(C(1, -1, -1), C(1, -1, 1), C(1, 1, 1), C(1, 1, -1));   // right
            Quad(C(-1, -1, 1), C(-1, -1, -1), C(-1, 1, -1), C(-1, 1, 1)); // left
            Quad(C(-1, -1, 1), C(1, -1, 1), C(1, 1, 1), C(-1, 1, 1));   // front
            Quad(C(1, -1, -1), C(-1, -1, -1), C(-1, 1, -1), C(1, 1, -1)); // back
        }

        // Vertical prism (cylinder approx) between two centres.
        public void Prism(Vector3 bottom, Vector3 top, float radius,
            int sides = 8)
        {
            for (int i = 0; i < sides; i++)
            {
                float a0 = i / (float)sides * Mathf.Tau;
                float a1 = (i + 1) / (float)sides * Mathf.Tau;
                var o0 = new Vector3(Mathf.Cos(a0), 0, Mathf.Sin(a0)) * radius;
                var o1 = new Vector3(Mathf.Cos(a1), 0, Mathf.Sin(a1)) * radius;
                Quad(bottom + o0, bottom + o1, top + o1, top + o0);
            }
            // top cap fan
            for (int i = 0; i < sides; i++)
            {
                float a0 = i / (float)sides * Mathf.Tau;
                float a1 = (i + 1) / (float)sides * Mathf.Tau;
                Tri(top,
                    top + new Vector3(Mathf.Cos(a0), 0, Mathf.Sin(a0)) * radius,
                    top + new Vector3(Mathf.Cos(a1), 0, Mathf.Sin(a1)) * radius,
                    Vector3.Up);
            }
        }

        public ArrayMesh Build()
        {
            if (Empty) return null;
            // Mesh QA repair: weld duplicate vertices (same pos +
            // normal + uv, flat shading preserved) and drop
            // degenerate triangles before upload.
            var map = new System.Collections.Generic.Dictionary<string, int>();
            var v2 = new System.Collections.Generic.List<Vector3>();
            var n2 = new System.Collections.Generic.List<Vector3>();
            var uv2 = new System.Collections.Generic.List<Vector2>();
            var remap = new int[V.Count];
            for (int i = 0; i < V.Count; i++)
            {
                string key = $"{V[i].X:F3},{V[i].Y:F3},{V[i].Z:F3}|" +
                    $"{N[i].X:F2},{N[i].Y:F2},{N[i].Z:F2}|" +
                    $"{Uv[i].X:F3},{Uv[i].Y:F3}";
                if (!map.TryGetValue(key, out int ni))
                {
                    ni = v2.Count; map[key] = ni;
                    v2.Add(V[i]); n2.Add(N[i]); uv2.Add(Uv[i]);
                }
                remap[i] = ni;
            }
            var i2 = new System.Collections.Generic.List<int>();
            for (int k = 0; k + 2 < I.Count; k += 3)
            {
                int a = remap[I[k]], b = remap[I[k + 1]], c = remap[I[k + 2]];
                if (a == b || b == c || a == c) continue;
                if ((v2[b] - v2[a]).Cross(v2[c] - v2[a]).Length() < 1e-6f)
                    continue;
                i2.Add(a); i2.Add(b); i2.Add(c);
            }
            if (i2.Count == 0) return null;
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = v2.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = n2.ToArray();
            arrays[(int)Mesh.ArrayType.TexUV] = uv2.ToArray();
            arrays[(int)Mesh.ArrayType.Index] = i2.ToArray();
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            return mesh;
        }
    }

    static Color MarkingColor(string name) => name switch
    {
        "Yellow" => new Color(0.85f, 0.68f, 0.13f),
        "Green" => new Color(0.13f, 0.5f, 0.28f),
        "Red" => new Color(0.62f, 0.2f, 0.16f),
        "Blue" => new Color(0.16f, 0.32f, 0.66f),
        "Black" => new Color(0.08f, 0.08f, 0.09f),
        _ => new Color(0.86f, 0.87f, 0.88f),
    };

    Material MarkingMat(MarkingEntry m) => ShaderMat(
        "res://shaders/marking_paint.gdshader",
        ("base_color", MarkingColor(m.Color)),
        ("opacity", Mathf.Clamp(m.Opacity, 0.05f, 1f)),
        ("worn_amount", Mathf.Clamp(m.Worn, 0f, 1f)),
        ("reflective", m.Reflective ? 1f : 0f),
        ("roughness_value", 0.75f));

    // ------------------------------------------------ marking geometry
    // Ribbon strip between frames, dash phase by travelled distance.
    void MarkingRibbon(MeshAccum acc, List<RoadFrame> frames,
        float offset, float width, float start, float end,
        float dashOn, float dashOff)
    {
        float y = MarkingSurfaceOffset;
        for (int i = 1; i < frames.Count; i++)
        {
            var a = frames[i - 1]; var b = frames[i];
            float mid = (a.Dist + b.Dist) / 2f;
            if (mid < start || mid > end) continue;
            if (dashOff > 0.01f)
            {
                float phase = (mid - start) % (dashOn + dashOff);
                if (phase > dashOn) continue;
            }
            acc.Quad(
                a.Point(offset - width / 2f, y), a.Point(offset + width / 2f, y),
                b.Point(offset + width / 2f, y), b.Point(offset - width / 2f, y));
        }
    }

    // Flat decal polygon at a distance: local x across, z along travel.
    void MarkingDecal(MeshAccum acc, RoadFrame f, float offset,
        Vector2[] poly, int[] tris, float scale, bool reverse)
    {
        float dirSign = reverse ? -1f : 1f;
        var pts = poly.Select(p => f.Point(
            offset + p.X * scale,
            MarkingSurfaceOffset) + f.Dir * (p.Y * scale * dirSign)).ToArray();
        for (int i = 0; i + 2 < tris.Length; i += 3)
            acc.Tri(pts[tris[i]], pts[tris[i + 1]], pts[tris[i + 2]], f.Normal);
    }

    void MarkingQuadDecal(MeshAccum acc, RoadFrame f, float offset,
        float halfX, float z0, float z1, float scale, bool reverse)
    {
        float s = reverse ? -1f : 1f;
        Vector3 P(float x, float z) => f.Point(offset + x * scale,
            MarkingSurfaceOffset) + f.Dir * (z * scale * s);
        acc.Quad(P(-halfX, z0), P(halfX, z0), P(halfX, z1), P(-halfX, z1));
    }

    static readonly Vector2[] ArrowPoly =
    {
        new(-0.28f, -2.2f), new(0.28f, -2.2f), new(0.28f, 0.5f),
        new(1.0f, 0.5f), new(0f, 2.2f), new(-1.0f, 0.5f), new(-0.28f, 0.5f),
    };
    static readonly int[] ArrowTris = { 0, 1, 2, 0, 2, 6, 6, 2, 3, 6, 3, 5, 5, 3, 4 };

    void BuildDecalEntry(MeshAccum acc, RoadData road,
        List<RoadFrame> frames, MarkingEntry m, float roadLen)
    {
        float carriageHalf = RoadLanes(road) * EffectiveLaneWidth(road) / 2f;
        float start = Math.Max(0, m.StartDist);
        float end = m.EndDist > 0 ? Math.Min(m.EndDist, roadLen) : roadLen;
        var dists = new List<float>();
        if (m.Interval > 0.5f)
            for (float d = start + Math.Min(m.Interval, 20f); d <= end;
                 d += m.Interval)
                dists.Add(d);
        if (dists.Count == 0) dists.Add(Math.Min(start, roadLen));
        float sideSign = m.Side == "Left" ? -1f : 1f;
        foreach (float d in dists)
        {
            var f = FrameAt(frames, d);
            float off = m.Offset;
            switch (m.Type)
            {
                case "GiveWayTriangle":
                    MarkingDecal(acc, f, off != 0 ? off : -carriageHalf / 2f,
                        new[] { new Vector2(-0.9f, -0.8f), new Vector2(0.9f, -0.8f),
                                new Vector2(0f, 1.0f) },
                        new[] { 0, 1, 2 }, m.Scale, m.Reverse);
                    break;
                case "ArrowStraight":
                    MarkingDecal(acc, f, off, ArrowPoly, ArrowTris, m.Scale, m.Reverse);
                    break;
                case "ArrowLeft": case "ArrowRight":
                {
                    float turn = (m.Type == "ArrowLeft" ? -1f : 1f);
                    var poly = ArrowPoly.Select(p =>
                    {
                        float a = Mathf.DegToRad(42f) * turn;
                        return new Vector2(
                            p.X * Mathf.Cos(a) - p.Y * Mathf.Sin(a) * 0.55f,
                            p.Y * Mathf.Cos(a) + p.X * Mathf.Sin(a));
                    }).ToArray();
                    MarkingDecal(acc, f, off, poly, ArrowTris, m.Scale, m.Reverse);
                    break;
                }
                case "ArrowUTurn":
                {
                    // shaft up, arc across, head pointing back down
                    MarkingQuadDecal(acc, f, off - 0.55f, 0.28f, -2.2f, 1.2f, m.Scale, m.Reverse);
                    MarkingQuadDecal(acc, f, off, 0.83f, 0.95f, 1.5f, m.Scale, m.Reverse);
                    MarkingDecal(acc, f, off + 0.55f,
                        new[] { new Vector2(-0.85f, 1.0f), new Vector2(0.85f, 1.0f),
                                new Vector2(0f, -0.9f) },
                        new[] { 0, 1, 2 }, m.Scale, m.Reverse);
                    MarkingQuadDecal(acc, f, off + 0.55f, 0.28f, -0.2f, 1.0f, m.Scale, m.Reverse);
                    break;
                }
                case "ArrowStraightTurn":
                    MarkingDecal(acc, f, off, ArrowPoly, ArrowTris, m.Scale, m.Reverse);
                    MarkingDecal(acc, f, off,
                        new[] { new Vector2(0.2f, -0.4f), new Vector2(1.7f, 0.9f),
                                new Vector2(0.75f, 1.15f), new Vector2(0.2f, 0.45f) },
                        new[] { 0, 1, 2, 0, 2, 3 }, m.Scale, m.Reverse);
                    break;
                case "BusStopBox":
                {
                    float o = off != 0 ? off : sideSign * (carriageHalf - 1.7f);
                    // outline rectangle 3.2 x 12 m + inner bars (no text)
                    MarkingQuadDecal(acc, f, o - 1.6f, 0.14f, -6f, 6f, m.Scale, m.Reverse);
                    MarkingQuadDecal(acc, f, o + 1.6f, 0.14f, -6f, 6f, m.Scale, m.Reverse);
                    MarkingQuadDecal(acc, f, o, 1.6f, -6f, -5.7f, m.Scale, m.Reverse);
                    MarkingQuadDecal(acc, f, o, 1.6f, 5.7f, 6f, m.Scale, m.Reverse);
                    for (int i = 0; i < 3; i++)
                        MarkingQuadDecal(acc, f, o, 0.9f,
                            -3.5f + i * 2.6f, -2.9f + i * 2.6f, m.Scale, m.Reverse);
                    break;
                }
                case "ParkingLines":
                {
                    float o = off != 0 ? off : sideSign * (carriageHalf - 1.25f);
                    // stall divider perpendicular to travel
                    MarkingQuadDecal(acc, f, o, 1.25f, -0.07f, 0.07f, m.Scale, m.Reverse);
                    MarkingQuadDecal(acc, f, o + sideSign * 1.25f, 0.07f,
                        -2.75f, 2.75f, m.Scale, m.Reverse);
                    break;
                }
                case "SpeedBreaker":
                    for (int i = 0; i < 8; i++)
                    {
                        float o = -carriageHalf + (i + 0.5f) * (carriageHalf * 2f / 8f);
                        if (i % 2 == 0)
                            MarkingQuadDecal(acc, f, o, carriageHalf / 8f,
                                -0.45f, 0.45f, m.Scale, m.Reverse);
                    }
                    break;
                case "SchoolZone":
                {
                    // yellow zigzags along both edges for 24 m + triangle
                    for (int s = -1; s <= 1; s += 2)
                    {
                        float baseOff = s * (carriageHalf - 0.7f);
                        for (int i = 0; i < 8; i++)
                        {
                            var f0 = FrameAt(frames, d + i * 3f);
                            var f1 = FrameAt(frames, d + (i + 1) * 3f);
                            float o0 = baseOff + (i % 2 == 0 ? -0.35f : 0.35f);
                            float o1 = baseOff + (i % 2 == 0 ? 0.35f : -0.35f);
                            acc.Quad(
                                f0.Point(o0 - 0.09f, MarkingSurfaceOffset),
                                f0.Point(o0 + 0.09f, MarkingSurfaceOffset),
                                f1.Point(o1 + 0.09f, MarkingSurfaceOffset),
                                f1.Point(o1 - 0.09f, MarkingSurfaceOffset));
                        }
                    }
                    MarkingDecal(acc, f, 0,
                        new[] { new Vector2(-1.1f, -1f), new Vector2(1.1f, -1f),
                                new Vector2(0f, 1.3f) },
                        new[] { 0, 1, 2 }, m.Scale, m.Reverse);
                    break;
                }
                case "RailwayCrossing":
                {
                    // crosshatch box + X + stop line
                    float hw = carriageHalf;
                    MarkingQuadDecal(acc, f, 0, hw, -3.2f, -2.9f, m.Scale, m.Reverse);
                    MarkingQuadDecal(acc, f, 0, hw, 2.9f, 3.2f, m.Scale, m.Reverse);
                    MarkingQuadDecal(acc, f, -hw, 0.15f, -3.2f, 3.2f, m.Scale, m.Reverse);
                    MarkingQuadDecal(acc, f, hw, 0.15f, -3.2f, 3.2f, m.Scale, m.Reverse);
                    foreach (float sgn in new[] { -1f, 1f })
                    {
                        var p0 = f.Point(-hw, MarkingSurfaceOffset)
                                 + f.Dir * (-3f * sgn);
                        var p1 = f.Point(hw, MarkingSurfaceOffset)
                                 + f.Dir * (3f * sgn);
                        var perp = f.Lateral * 0.18f;
                        acc.Quad(p0 - perp, p0 + perp, p1 + perp, p1 - perp);
                    }
                    var fs = FrameAt(frames, Math.Max(0, d - 5f));
                    MarkingQuadDecal(acc, fs, -carriageHalf / 2f,
                        carriageHalf / 2f, -0.25f, 0.25f, m.Scale, m.Reverse);
                    break;
                }
                case "ZebraCrossing":
                {
                    int stripes = Math.Max(2, (int)(carriageHalf * 2f / 1.2f));
                    for (int i = 0; i < stripes; i++)
                    {
                        float o = -carriageHalf
                            + (i + 0.5f) * (carriageHalf * 2f / stripes);
                        MarkingQuadDecal(acc, f, o,
                            carriageHalf / stripes * 0.55f,
                            -1.5f, 1.5f, m.Scale, m.Reverse);
                    }
                    break;
                }
                case "StopLine":
                    MarkingQuadDecal(acc, f,
                        off != 0 ? off : -carriageHalf / 2f,
                        carriageHalf / 2f, -0.25f, 0.25f, m.Scale, m.Reverse);
                    break;
            }
        }
    }

    // Build all marking entries into the road holder. Separate node
    // "Markings" so export/inspection sees the layer distinctly and
    // the road ribbon mesh is untouched.
    void BuildMarkingEntries(Node3D holder, RoadData road, List<Vector3> pts)
    {
        if (road.Markings == null || road.Markings.Count == 0) return;
        var frames = RoadFrames(road, pts);
        if (frames.Count < 2) return;
        float roadLen = frames[^1].Dist;
        int lanes = RoadLanes(road);
        float laneW = EffectiveLaneWidth(road);
        float carriageHalf = lanes * laneW / 2f;
        var root = new Node3D { Name = "Markings" };
        holder.AddChild(root);

        foreach (var m in road.Markings)
        {
            var acc = new MeshAccum();
            float start = Math.Max(0, m.StartDist);
            float end = m.EndDist > 0 ? Math.Min(m.EndDist, roadLen) : roadLen;
            float w = Math.Max(0.05f, m.Width);
            var sides = m.Side switch
            {
                "Left" => new[] { -1f },
                "Right" => new[] { 1f },
                _ => new[] { -1f, 1f },
            };
            if (IsDecalType(m.Type))
            {
                BuildDecalEntry(acc, road, frames, m, roadLen);
            }
            else switch (m.Type)
            {
                case "CenterSolid": case "CenterBroken":
                    MarkingRibbon(acc, frames, m.Offset, w, start, end,
                        m.DashOn, m.DashOff);
                    break;
                case "DoubleYellow": case "DoubleWhite":
                    MarkingRibbon(acc, frames, m.Offset - 0.22f, w, start, end, 0, 0);
                    MarkingRibbon(acc, frames, m.Offset + 0.22f, w, start, end, 0, 0);
                    break;
                case "SolidBroken":
                {
                    float solidSide = m.Reverse ? 0.22f : -0.22f;
                    MarkingRibbon(acc, frames, m.Offset + solidSide, w, start, end, 0, 0);
                    MarkingRibbon(acc, frames, m.Offset - solidSide, w, start, end,
                        m.DashOn, m.DashOff);
                    break;
                }
                case "NoPassing":
                    MarkingRibbon(acc, frames, m.Offset - 0.22f, w, start, end, 0, 0);
                    MarkingRibbon(acc, frames, m.Offset + 0.22f, w, start, end, 0, 0);
                    // diagonal hatch ticks between the pair
                    for (float d = start + 2f; d < end; d += 4f)
                    {
                        var f0 = FrameAt(frames, d);
                        var f1 = FrameAt(frames, d + 1.6f);
                        acc.Quad(
                            f0.Point(m.Offset - 0.3f, MarkingSurfaceOffset),
                            f0.Point(m.Offset - 0.14f, MarkingSurfaceOffset),
                            f1.Point(m.Offset + 0.3f, MarkingSurfaceOffset),
                            f1.Point(m.Offset + 0.14f, MarkingSurfaceOffset));
                    }
                    break;
                case "EdgeLine":
                    foreach (float s in sides)
                        MarkingRibbon(acc, frames,
                            m.Offset != 0 ? s * Math.Abs(m.Offset)
                                          : s * (carriageHalf - 0.35f),
                            w, start, end, m.DashOn, m.DashOff);
                    break;
                case "ShoulderLine":
                    foreach (float s in sides)
                        MarkingRibbon(acc, frames,
                            m.Offset != 0 ? s * Math.Abs(m.Offset)
                                          : s * (carriageHalf + road.ShoulderWidth * 0.6f),
                            w, start, end, m.DashOn, m.DashOff);
                    break;
                case "EmergencyLane":
                    foreach (float s in sides)
                    {
                        float o = s * (carriageHalf + w / 2f + 0.1f);
                        MarkingRibbon(acc, frames, o, w, start, end, 0, 0);
                    }
                    break;
                case "LaneDivider":
                    if (m.Offset != 0)
                        MarkingRibbon(acc, frames, m.Offset, w, start, end,
                            m.DashOn, m.DashOff);
                    else
                        for (int i = 1; i < lanes; i++)
                        {
                            float o = -carriageHalf + i * laneW;
                            if (Math.Abs(o) < 0.3f) continue;
                            MarkingRibbon(acc, frames, o, w, start, end,
                                m.DashOn, m.DashOff);
                        }
                    break;
                case "BusLane": case "CycleLane":
                {
                    float s = m.Side == "Right" ? 1f : -1f;
                    float o = m.Offset != 0 ? m.Offset
                        : s * (carriageHalf - w / 2f);
                    MarkingRibbon(acc, frames, o, w, start, end, 0, 0);
                    // white border line on the traffic side
                    var border = new MeshAccum();
                    MarkingRibbon(border, frames, o - s * (w / 2f + 0.1f),
                        0.15f, start, end, 0, 0);
                    var bm = border.Build();
                    if (bm != null)
                        root.AddChild(new MeshInstance3D
                        {
                            Name = "Marking_" + m.Type + "Border_" + m.Id,
                            Mesh = bm,
                            MaterialOverride = MarkingMat(
                                new MarkingEntry { Color = "White", Worn = m.Worn }),
                        });
                    // simple symbol: diamond every 25 m (text-less)
                    for (float d = start + 12f; d < end; d += 25f)
                    {
                        var f = FrameAt(frames, d);
                        MarkingDecal(acc, f, o,
                            new[] { new Vector2(0f, -1.4f), new Vector2(0.8f, 0f),
                                    new Vector2(0f, 1.4f), new Vector2(-0.8f, 0f) },
                            new[] { 0, 1, 2, 0, 2, 3 }, 1f, m.Reverse);
                    }
                    break;
                }
            }
            var mesh = acc.Build();
            if (mesh != null)
                root.AddChild(new MeshInstance3D
                {
                    Name = "Marking_" + m.Type + "_" + m.Id,
                    Mesh = mesh,
                    MaterialOverride = MarkingMat(m),
                });
        }
        if (road.MarkStopLine) BuildStopLines(root, road);
    }

    // ------------------------------------------------ intersection
    // Auto markings per prefab approach: zebra + stop line (or
    // give-way on roundabout) + turn arrow. Toggle per prefab;
    // manual zebra crossings remain separate editable items.
    void BuildIntersectionMarkings(Node3D holder, PrefabData pf)
    {
        if (!pf.IntersectionMarkings) return;
        var root = new Node3D { Name = "IntersectionMarkings" };
        holder.AddChild(root);
        var acc = new MeshAccum();
        float hw = pf.RoadWidth / 2f;
        foreach (float a in PrefabAngles(pf.Type))
        {
            float rad = Mathf.DegToRad(a + pf.RotationY);
            var dir = new Vector3(Mathf.Sin(rad), 0, Mathf.Cos(rad));
            var side = new Vector3(-dir.Z, 0, dir.X);
            // approach frame: at arm, facing centre (travel = -dir)
            Vector3 P(float distFromCentre, float lateral) =>
                pf.Center + dir * distFromCentre + side * lateral
                + Vector3.Up * (MarkingSurfaceOffset + 0.01f);
            float zebraD = Math.Max(hw + 2.2f, pf.ArmLength * 0.42f);
            // zebra stripes across arm
            int stripes = Math.Max(2, (int)(pf.RoadWidth / 1.2f));
            for (int i = 0; i < stripes; i++)
            {
                float o = -hw + (i + 0.5f) * (pf.RoadWidth / stripes);
                float sw = pf.RoadWidth / stripes * 0.28f;
                acc.Quad(P(zebraD - 1.4f, o - sw), P(zebraD - 1.4f, o + sw),
                         P(zebraD + 1.4f, o + sw), P(zebraD + 1.4f, o - sw));
            }
            // entry half (left-hand traffic: entry on +side when
            // travelling toward centre)
            float stopD = zebraD + 2.2f;
            if (pf.Type == "Roundabout")
            {
                // give-way double dashed line across entry half
                foreach (float dd in new[] { stopD, stopD + 0.7f })
                    for (int i = 0; i < 3; i++)
                    {
                        float o0 = 0.2f + i * (hw / 3f);
                        acc.Quad(P(dd - 0.18f, o0), P(dd - 0.18f, o0 + hw / 4.5f),
                                 P(dd + 0.18f, o0 + hw / 4.5f), P(dd + 0.18f, o0));
                    }
            }
            else
            {
                acc.Quad(P(stopD - 0.25f, 0.15f), P(stopD - 0.25f, hw - 0.3f),
                         P(stopD + 0.25f, hw - 0.3f), P(stopD + 0.25f, 0.15f));
            }
            // straight+turn arrow on entry lane, pointing to centre
            float arrowD = Math.Min(pf.ArmLength - 3f, stopD + 6f);
            var centre = P(arrowD, hw / 2f);
            // local x -> -side (mirror), local z -> -dir (to centre)
            var poly = ArrowPoly.Select(p =>
                centre - side * p.X - dir * p.Y).ToArray();
            for (int i = 0; i + 2 < ArrowTris.Length; i += 3)
                acc.Tri(poly[ArrowTris[i]], poly[ArrowTris[i + 1]],
                        poly[ArrowTris[i + 2]], Vector3.Up);
        }
        var mesh = acc.Build();
        if (mesh != null)
            root.AddChild(new MeshInstance3D
            {
                Name = "IntersectionMarkingMesh",
                Mesh = mesh,
                MaterialOverride = MarkingMat(new MarkingEntry
                    { Color = "White", Worn = 0.2f }),
            });
    }
}
