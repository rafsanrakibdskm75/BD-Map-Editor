using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// v2.17.0 CRITICAL road geometry repair (v2.17.0).
// A) Road Network Graph with geometric connectivity validation.
// B) Cloverleaf ramps rebuilt: Bezier/arc ramps whose endpoints land
//    exactly on main/cross road edges (no floating loop circles),
//    cross highway grade-separated over main.
// C/D/E) Acceleration lane = one continuous boundary-curve surface
//    with a paved gore strip split out of the taper (no overlap).
// F) Mesh QA (weld/degenerate/normal audit in MeshAccum.Build).
// G) Junction surface from approach boundary polygon, not a disc.
public partial class Main
{
    // ------------------------------------------------ A) network graph
    public class NetNode
    {
        public int Id;
        public Vector3 Pos;
        public string Kind = "Endpoint"; // Endpoint/Junction/Prefab
        public List<string> Roads = new();
    }

    public class NetEdge
    {
        public string Road = "";
        public int From, To;
        public float Length, Width;
        public int Lanes;
        public string Direction = "TwoWay";
        public float ElevationStart, ElevationEnd;
        public bool Bridge;
    }

    static Vector3 RoadEndDir(RoadData r, bool atStart)
    {
        if (r.Nodes.Count < 2) return Vector3.Forward;
        var d = atStart ? r.Nodes[1] - r.Nodes[0]
                        : r.Nodes[^1] - r.Nodes[^2];
        d.Y = 0;
        return d.Length() > 0.001f ? d.Normalized() : Vector3.Forward;
    }

    // Geometric connectivity: endpoint must lie on/near another road's
    // ribbon (distance to spline <= half width + tolerance, similar
    // elevation) with a plausible merge/join angle, or coincide with
    // another endpoint, or be linked by connection metadata whose
    // join point is geometrically close. Proximity alone is NOT
    // enough: a perpendicular same-level crossing without a junction
    // connection does not count as connected.
    (bool Ok, string Via, float Dist, float AngleDeg) EndpointConnectivity(
        RoadData road, bool atStart)
    {
        if (road.Nodes.Count < 2) return (false, "no-nodes", 999f, 0f);
        var p = atStart ? road.Nodes[0] : road.Nodes[^1];
        var dir = RoadEndDir(road, atStart);
        float bestDist = 999f; string bestVia = ""; float bestAngle = 0f;
        foreach (var other in _roads)
        {
            if (other == road || other.Nodes.Count < 2) continue;
            // fine sampling: long segments need <=~4m spacing or
            // the nearest sample sits metres from a true edge point
            var pts = SampleSpline(other.Nodes, 32);
            float dMin = float.MaxValue; Vector3 near = Vector3.Zero;
            int nearI = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                float d = new Vector2(pts[i].X - p.X, pts[i].Z - p.Z).Length();
                if (d < dMin) { dMin = d; near = pts[i]; nearI = i; }
            }
            float dy = Math.Abs(near.Y - p.Y);
            var oDir = pts[Math.Min(nearI + 1, pts.Count - 1)]
                       - pts[Math.Max(nearI - 1, 0)];
            oDir.Y = 0;
            oDir = oDir.Length() > 0.001f ? oDir.Normalized()
                                          : Vector3.Forward;
            float angle = Mathf.RadToDeg(Mathf.Acos(Mathf.Clamp(
                Math.Abs(dir.Dot(oDir)), 0f, 1f))); // 0=parallel 90=cross
            bool onRibbon = dMin <= other.Width / 2f + 1.5f && dy <= 2.2f;
            bool endCoincide = Math.Min(
                p.DistanceTo(other.Nodes[0]),
                p.DistanceTo(other.Nodes[^1])) <= 3.5f;
            if ((onRibbon && angle <= 65f) || endCoincide)
            {
                if (dMin < bestDist)
                { bestDist = dMin; bestVia = other.Name; bestAngle = angle; }
            }
        }
        // connection metadata: ramp linked to a main road, endpoint
        // near the connection footprint on that road
        foreach (var c in _connections)
        {
            if (!string.Equals(c.ConnectingRoad, road.Name,
                    StringComparison.OrdinalIgnoreCase)) continue;
            var main = RoadByName(c.MainRoad);
            if (main == null || main.Nodes.Count < 2) continue;
            var frames = RoadFrames(main, SampleSpline(main.Nodes), 4f);
            float len = frames[^1].Dist;
            for (float dd = c.StartDistance;
                 dd <= Math.Min(len,
                     c.StartDistance + c.TotalLength) + 0.1f;
                 dd += 16f)
            {
                var jp = FrameAt(frames, Mathf.Clamp(dd, 0, len)).Pos;
                float d = new Vector2(jp.X - p.X, jp.Z - p.Z).Length();
                if (d <= main.Width / 2f + c.LaneWidth + 26f &&
                    Math.Abs(jp.Y - p.Y) <= 7f && d < bestDist)
                { bestDist = d; bestVia = main.Name + " (connection)"; }
            }
        }
        // prefab junction centre
        foreach (var pf in _prefabs)
        {
            float d = new Vector2(pf.Center.X - p.X, pf.Center.Z - p.Z)
                .Length();
            if (d <= pf.ArmLength + 4f && d < bestDist)
            { bestDist = d; bestVia = "Prefab " + pf.Name; }
        }
        return (bestVia != "", bestVia, bestDist, bestAngle);
    }

    (List<NetNode> Nodes, List<NetEdge> Edges) BuildNetworkGraph()
    {
        var nodes = new List<NetNode>();
        NetNode NodeFor(Vector3 p, string roadName)
        {
            foreach (var n in nodes)
                if (new Vector2(n.Pos.X - p.X, n.Pos.Z - p.Z).Length() <= 3f
                    && Math.Abs(n.Pos.Y - p.Y) <= 2f)
                {
                    if (!n.Roads.Contains(roadName)) n.Roads.Add(roadName);
                    if (n.Roads.Count > 1) n.Kind = "Junction";
                    return n;
                }
            var node = new NetNode
            { Id = nodes.Count, Pos = p, Roads = { roadName } };
            nodes.Add(node);
            return node;
        }
        var edges = new List<NetEdge>();
        foreach (var r in _roads)
        {
            if (r.Nodes.Count < 2) continue;
            var a = NodeFor(r.Nodes[0], r.Name);
            var b = NodeFor(r.Nodes[^1], r.Name);
            edges.Add(new NetEdge
            {
                Road = r.Name, From = a.Id, To = b.Id,
                Length = RoadLength(r), Width = r.Width,
                Lanes = r.Lanes?.Count(l => l.Enabled)
                        ?? Math.Max(1, r.LaneCount),
                Direction = r.Divided ? "Divided"
                    : (r.LaneConfig == "Single" ? "OneWay" : "TwoWay"),
                ElevationStart = r.Nodes[0].Y,
                ElevationEnd = r.Nodes[^1].Y,
                Bridge = r.Bridge,
            });
        }
        foreach (var pf in _prefabs)
            nodes.Add(new NetNode
            {
                Id = nodes.Count, Pos = pf.Center, Kind = "Prefab",
                Roads = { pf.Name },
            });
        return (nodes, edges);
    }

    Dictionary<string, object> NetworkGraphSummary()
    {
        var (nodes, edges) = BuildNetworkGraph();
        var disconnected = new List<string>();
        foreach (var r in _roads)
        {
            if (!IsRampLike(r)) continue;
            foreach (bool atStart in new[] { true, false })
            {
                var (ok, _, _, _) = EndpointConnectivity(r, atStart);
                if (!ok) disconnected.Add(
                    r.Name + (atStart ? ":start" : ":end"));
            }
        }
        return new Dictionary<string, object>
        {
            ["nodes"] = nodes.Select(n => new Dictionary<string, object>
            {
                ["id"] = n.Id, ["kind"] = n.Kind,
                ["pos"] = new[] { Math.Round(n.Pos.X, 1),
                    Math.Round(n.Pos.Y, 1), Math.Round(n.Pos.Z, 1) },
                ["roads"] = n.Roads,
            }).ToList(),
            ["edges"] = edges.Select(e => new Dictionary<string, object>
            {
                ["road"] = e.Road, ["from"] = e.From, ["to"] = e.To,
                ["length"] = Math.Round(e.Length, 1),
                ["width"] = e.Width, ["lanes"] = e.Lanes,
                ["direction"] = e.Direction, ["bridge"] = e.Bridge,
                ["elevation"] = new[] { Math.Round(e.ElevationStart, 1),
                    Math.Round(e.ElevationEnd, 1) },
            }).ToList(),
            ["nodeCount"] = nodes.Count,
            ["edgeCount"] = edges.Count,
            ["connectionCount"] = _connections.Count,
            ["disconnectedRampEndpoints"] = disconnected,
        };
    }

    static bool IsRampLike(RoadData r) =>
        r.RoadClass == "Ramp" || r.Name.Contains("Ramp")
        || r.Name.Contains("Loop") || r.Name.Contains("Outer")
        || r.Name.Contains("Fly");

    void ValidateNetworkGraph(
        Action<string, string, string, string, int, string, Vector3?> add)
    {
        foreach (var r in _roads)
        {
            if (!IsRampLike(r) || r.Nodes.Count < 2) continue;
            int idx = _roads.IndexOf(r);
            foreach (bool atStart in new[] { true, false })
            {
                var (ok, via, dist, _) = EndpointConnectivity(r, atStart);
                if (!ok)
                    add("Error", "Network",
                        $"{r.Name} {(atStart ? "start" : "end")} endpoint " +
                        "kono road-er sathe geometrically connected na " +
                        "(floating ramp endpoint).",
                        "road", idx, r.Name,
                        atStart ? r.Nodes[0] : r.Nodes[^1]);
            }
        }
        // same-level crossing without junction = overlap risk
        for (int i = 0; i < _roads.Count; i++)
        for (int j = i + 1; j < _roads.Count; j++)
        {
            var a = _roads[i]; var b = _roads[j];
            if (a.Nodes.Count < 2 || b.Nodes.Count < 2) continue;
            var pa = SampleSpline(a.Nodes, 6);
            var pb = SampleSpline(b.Nodes, 6);
            bool crossSameLevel = false; Vector3 at = Vector3.Zero;
            foreach (var x in pa)
            {
                foreach (var y in pb)
                {
                    if (new Vector2(x.X - y.X, x.Z - y.Z).Length() < 3f
                        && Math.Abs(x.Y - y.Y) < 1.2f)
                    { crossSameLevel = true; at = x; break; }
                }
                if (crossSameLevel) break;
            }
            if (!crossSameLevel) continue;
            bool linked = _connections.Any(c =>
                (c.MainRoad == a.Name && c.ConnectingRoad == b.Name) ||
                (c.MainRoad == b.Name && c.ConnectingRoad == a.Name));
            bool endpointJoin =
                EndpointConnectivity(a, true).Via.StartsWith(b.Name) ||
                EndpointConnectivity(a, false).Via.StartsWith(b.Name) ||
                EndpointConnectivity(b, true).Via.StartsWith(a.Name) ||
                EndpointConnectivity(b, false).Via.StartsWith(a.Name);
            if (!linked && !endpointJoin)
                add("Warning", "Network",
                    $"{a.Name} o {b.Name} ek-i level-e cross kore kintu " +
                    "junction/connection nai - surface overlap hote pare.",
                    "road", i, a.Name, at);
        }
    }

    // ------------------------------------------------ B) cloverleaf
    static List<Vector3> BezierPts(Vector3 a, Vector3 c1, Vector3 c2,
        Vector3 b, int steps, float y0, float y1)
    {
        var pts = new List<Vector3>();
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps, u = 1f - t;
            var p = u * u * u * a + 3f * u * u * t * c1
                    + 3f * u * t * t * c2 + t * t * t * b;
            p.Y = y0 + (y1 - y0) * Smooth01(t);
            pts.Add(p);
        }
        pts[0] = new Vector3(a.X, y0, a.Z);
        pts[^1] = new Vector3(b.X, y1, b.Z);
        return pts;
    }

    // Repaired cloverleaf/partial: every ramp endpoint lands exactly
    // on a main/cross road edge at matching elevation; loops are
    // continuous entry-curve + arc + exit-curve geometry.
    void BuildCloverleafRamps(string type, float s, float half,
        Func<float, float, float, Vector3> P, RoadData main,
        RoadData cross,
        float mainHalfW, float crossHalfW,
        Action<string, List<Vector3>, string, RoadData, string, float, bool>
            ramp)
    {
        int loops = type == "Cloverleaf" ? 4 : 2;
        float CrossY(float az) => SplineElevNear(cross, P(0f, 0f, az));
        var corners = new[]
        {
            (1f, -1f, "Left"), (-1f, -1f, "Left"),
            (1f, 1f, "Right"), (-1f, 1f, "Right"),
        };
        float reach = Math.Min(half - 25f, s * 0.35f); // 105 @ s=300
        for (int i = 0; i < 4; i++)
        {
            var (sx, sz, sideName) = corners[i];
            // ---- outer (right-turn) ramp: main edge -> cross edge
            {
                var a = P(sx * reach, 0, sz * mainHalfW);
                float yb = CrossY(reach);
                var b = P(sx * crossHalfW, yb, sz * reach);
                var c1 = P(sx * (reach + 32f), 0, sz * 30f);
                var c2 = P(sx * 30f, yb, sz * (reach + 32f));
                var pts = BezierPts(a, c1, c2, b, 9, 0f, yb);
                float exitDist = half + sx * reach;
                ramp("Outer" + i, pts, "Deceleration", main, sideName,
                    Math.Max(0f, exitDist - 110f), false);
            }
            if (i < loops)
            {
                // ---- loop ramp: cross edge -> arc -> main edge
                float aDist = reach * 0.84f;          // 88 @ s=300
                float ya = CrossY(aDist);
                var a = P(sx * crossHalfW, ya, sz * aDist);
                var b = P(sx * aDist, 0, sz * mainHalfW);
                // arc in quadrant-local (u,v) coords
                float cu = s * 0.173f, cv = s * 0.173f, r = s * 0.12f;
                var local = new List<Vector2>();
                // entry curve A -> arc start (120 deg)
                var arcStart = new Vector2(
                    cu + r * Mathf.Cos(Mathf.DegToRad(120f)),
                    cv + r * Mathf.Sin(Mathf.DegToRad(120f)));
                var aL = new Vector2(crossHalfW, aDist);
                for (int k = 0; k <= 4; k++)
                {
                    float t = k / 4f, u = 1f - t;
                    var c1 = new Vector2(crossHalfW + 3f, aDist - 32f);
                    var c2 = new Vector2(arcStart.X - 14f, arcStart.Y + 4f);
                    local.Add(u * u * u * aL + 3f * u * u * t * c1
                              + 3f * u * t * t * c2
                              + t * t * t * arcStart);
                }
                // arc 120 -> 330 deg the long way (through 180/270)
                for (int k = 1; k <= 14; k++)
                {
                    float ang = Mathf.DegToRad(120f + 210f * k / 14f);
                    local.Add(new Vector2(cu + r * Mathf.Cos(ang),
                                          cv + r * Mathf.Sin(ang)));
                }
                // exit curve arc end (330 deg) -> B
                var arcEnd = local[^1];
                var bL = new Vector2(aDist, mainHalfW);
                for (int k = 1; k <= 4; k++)
                {
                    float t = k / 4f, u = 1f - t;
                    var c1 = new Vector2(arcEnd.X + 4f, arcEnd.Y - 14f);
                    var c2 = new Vector2(aDist - 32f, mainHalfW + 3f);
                    local.Add(u * u * u * arcEnd + 3f * u * u * t * c1
                              + 3f * u * t * t * c2 + t * t * t * bL);
                }
                var pts = new List<Vector3>();
                for (int k = 0; k < local.Count; k++)
                {
                    float t = k / (float)(local.Count - 1);
                    float y = ya * (1f - Smooth01(t));
                    pts.Add(P(sx * local[k].X, y, sz * local[k].Y));
                }
                pts[0] = a; pts[^1] = b;
                float mergeDist = half + sx * aDist;
                ramp("Loop" + i, pts, "Acceleration", main, sideName,
                    Math.Max(0f, mergeDist - 110f), false);
            }
            else
            {
                // partial cloverleaf: diagonal ramp, exact endpoints
                float aDist = reach * 0.8f;
                var a = P(sx * aDist, 0, sz * mainHalfW);
                float yb = CrossY(aDist);
                var b = P(sx * crossHalfW, yb, sz * aDist);
                var pts = BezierPts(a,
                    P(sx * (aDist + 30f), 0, sz * 28f),
                    P(sx * 28f, yb, sz * (aDist + 30f)),
                    b, 9, 0f, yb);
                ramp("Ramp" + i, pts, "Acceleration", main, sideName,
                    Math.Max(0f, half + sx * aDist - 110f), false);
            }
        }
    }

    // ------------------------------------------------ E) gore estimate
    float GoreStripWidth(RoadConnection c, float localD)
    {
        float goreLen = c.GoreLength > 0 ? c.GoreLength : c.TaperLength;
        float goreW = c.GoreWidth > 0 ? c.GoreWidth : 1.6f;
        bool decel = IsDecelType(c.Type);
        float zoneStart = decel
            ? c.TaperLength + c.LaneLength + (c.TaperLength - goreLen)
            : 0f;
        float t = (localD - zoneStart) / Math.Max(1f, goreLen);
        if (t < 0f || t > 1f) return 0f;
        float laneW = ConnWidthAt(c, localD);
        // triangular: widest at nose end of taper, zero at parallel run
        float tri = decel ? t : 1f - t;
        return Math.Min(goreW, goreW * tri + 0.15f * tri);
    }

    float GoreAreaEstimate(RoadConnection c)
    {
        float area = 0f;
        for (float d = 0; d < c.TotalLength; d += 1f)
            area += GoreStripWidth(c, d);
        return area;
    }

    // ------------------------------------------------ F) mesh QA
    (int Tris, int Degenerate, int DownNormals, int UpNormals)
        MeshQa(Node3D root, string nameContains)
    {
        int tris = 0, degen = 0, down = 0, up = 0;
        void Walk(Node n)
        {
            string nm = n.Name.ToString();
            if (n is MeshInstance3D mi && mi.Mesh is ArrayMesh am
                && nm.Contains(nameContains)
                && !nm.Contains("Barrier") && !nm.Contains("Abutment")
                && !nm.Contains("RetainingWall")
                && !nm.Contains("Marking") && !nm.Contains("Arrows")
                && !nm.Contains("Yield"))
            {
                for (int sIdx = 0; sIdx < am.GetSurfaceCount(); sIdx++)
                {
                    var arr = am.SurfaceGetArrays(sIdx);
                    var verts = (Vector3[])arr[(int)Mesh.ArrayType.Vertex];
                    var norms = (Vector3[])arr[(int)Mesh.ArrayType.Normal];
                    var idx = (int[])arr[(int)Mesh.ArrayType.Index];
                    if (idx == null) continue;
                    for (int k = 0; k + 2 < idx.Length; k += 3)
                    {
                        tris++;
                        var a = verts[idx[k]]; var b = verts[idx[k + 1]];
                        var cc = verts[idx[k + 2]];
                        if ((b - a).Cross(cc - a).Length() < 1e-5f)
                            degen++;
                    }
                    if (norms != null)
                        foreach (var nrm in norms)
                        {
                            if (nrm.Y > 0.5f) up++;
                            else if (nrm.Y < -0.5f) down++;
                        }
                }
            }
            foreach (var ch in n.GetChildren()) Walk(ch);
        }
        if (root != null) Walk(root);
        return (tris, degen, down, up);
    }

    // ------------------------------------------------ demos
    void ShowCloverleafFixedDemo()
    {
        CreateInterchange("Cloverleaf", new Vector3(0, 0, 40), 300f,
            pushUndo: false);
        _camTarget = new Vector3(0, 0, 40);
        _camDist = 340f; _camYaw = 0f; _camPitch = -1.3f;
        UpdateCamera();
        SetStatus("Cloverleaf repaired: loop/outer ramp endpoints " +
                  "main+cross road edge-e exact, cross bridge over main.");
    }

    void ShowCloverleafBridgeDemo()
    {
        CreateInterchange("Cloverleaf", new Vector3(0, 0, 40), 300f,
            pushUndo: false);
        _camTarget = new Vector3(0, 3, 40);
        _camDist = 190f; _camYaw = 0.85f; _camPitch = -0.32f;
        UpdateCamera();
        SetStatus("Cloverleaf bridge: cross highway 6.5m over main, " +
                  "supports + railings, grade-separated crossing.");
    }

    void ShowAccelFixedDemo()
    {
        ShowAccelMergeDemo();
        _camTarget = new Vector3(-18, 0, 155);
        _camDist = 68f; _camYaw = -0.45f; _camPitch = -0.85f;
        UpdateCamera();
        SetStatus("Accel lane repaired: continuous boundary surface, " +
                  "paved gore + chevrons, smooth merge taper.");
    }
}
