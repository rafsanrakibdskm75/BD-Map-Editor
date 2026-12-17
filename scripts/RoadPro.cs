using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

// v2.17.0 Phase 3 - Road Pro (v2.17.0):
// lane system (count/width/shoulders/width-from-lanes/per-lane arrows),
// banking/superelevation (manual + auto from curvature, smooth along
// spline, markings/terrain/railings/dividers/side objects follow),
// intersection auto-connect (snap to other road spline + Alt+click
// T-junction split + seam fan patches), elevation smoothing + grade,
// road split/merge/delete-segment, collision mesh export + preview,
// MCP set_road_lanes / set_road_bank / split_road / merge_roads.
public partial class Main
{
    // ---------------------------------------------------------- lanes
    float EffectiveLaneWidth(RoadData road)
    {
        float lw = road.LaneWidth > 0 ? Mathf.Clamp(road.LaneWidth, 2.5f, 4f) : 3.5f;
        if (road.WidthFromLanes) return lw;
        int lanes = RoadLanes(road);
        float carriage = Math.Max(1f, road.Width - 2f * road.ShoulderWidth);
        // Manual lane count on a fixed width: lanes share the carriageway.
        return road.LaneCount > 0 || road.MarkLanes > 0
            ? carriage / Math.Max(1, lanes) : lw;
    }

    static void NormalizeRoadWidth(RoadData road)
    {
        if (road == null) return;
        road.LaneWidth = road.LaneWidth <= 0 ? 3.5f
            : Mathf.Clamp(road.LaneWidth, 2.5f, 4f);
        road.ShoulderWidth = Mathf.Clamp(road.ShoulderWidth, 0f, 5f);
        road.BankAngleDeg = Mathf.Clamp(road.BankAngleDeg, -15f, 15f);
        if (road.Lanes != null && road.Lanes.Count > 0)
        {
            // Cross-section drives ribbon width (lanes+median+shoulders)
            road.Width = CrossCarriageWidth(road);
            road.LaneCount = road.Lanes.Count(l => l.Enabled);
            road.MarkLanes = Math.Clamp(road.LaneCount, 1, 12);
            road.WidthFromLanes = true;
            return;
        }
        if (road.LaneCount > 0) road.MarkLanes = Math.Clamp(road.LaneCount, 1, 12);
        if (road.WidthFromLanes)
        {
            int lanes = road.LaneCount > 0 ? Math.Clamp(road.LaneCount, 1, 12)
                : road.MarkLanes > 0 ? Math.Clamp(road.MarkLanes, 1, 12) : 2;
            road.LaneCount = lanes;
            road.MarkLanes = lanes;
            road.Width = lanes * road.LaneWidth + 2f * road.ShoulderWidth;
        }
    }

    string RoadGradeText(RoadData road)
    {
        float maxGrade = MaxRoadGrade(road);
        return $"lanes {RoadLanes(road)} bank {road.BankAngleDeg:0.#}{(road.AutoBank ? "+auto" : "")} grade {maxGrade:0.0}%";
    }

    float MaxRoadGrade(RoadData road)
    {
        float max = 0f;
        for (int i = 1; i < road.Nodes.Count; i++)
        {
            var a = road.Nodes[i - 1]; var b = road.Nodes[i];
            float run = new Vector2(b.X - a.X, b.Z - a.Z).Length();
            if (run > 0.01f) max = Math.Max(max, Math.Abs(b.Y - a.Y) / run * 100f);
        }
        return max;
    }

    // ---------------------------------------------------------- banking
    // Signed bank per spline sample (degrees). Manual angle plus, when
    // AutoBank, a curvature term: turning left (dir rotates toward
    // +side) banks the outside edge up. Smoothed over neighbours so the
    // transition along the spline is gradual, ends taper to manual.
    List<float> RoadBankAngles(RoadData road, List<Vector3> pts)
    {
        var angles = new List<float>(pts.Count);
        float manual = Mathf.Clamp(road.BankAngleDeg, -15f, 15f);
        if (pts.Count < 3 || !road.AutoBank)
        {
            for (int i = 0; i < pts.Count; i++) angles.Add(manual);
            return angles;
        }
        var raw = new float[pts.Count];
        for (int i = 0; i < pts.Count; i++)
        {
            var d0 = pts[Math.Max(i - 1, 0)] - pts[Math.Max(i - 2, 0)];
            var d1 = pts[Math.Min(i + 1, pts.Count - 1)] - pts[i];
            d0.Y = 0; d1.Y = 0;
            if (d0.Length() < 0.01f || d1.Length() < 0.01f) { raw[i] = manual; continue; }
            d0 = d0.Normalized(); d1 = d1.Normalized();
            float crossY = d0.Z * d1.X - d0.X * d1.Z; // signed turn
            float segLen = Math.Max(1f, pts[Math.Min(i + 1, pts.Count - 1)]
                .DistanceTo(pts[Math.Max(i - 1, 0)]));
            float curvature = crossY / segLen; // ~1/radius, signed
            float auto = Mathf.Clamp(curvature * 900f, -12f, 12f);
            raw[i] = Mathf.Clamp(manual + auto, -15f, 15f);
        }
        for (int i = 0; i < pts.Count; i++)
        {
            float sum = 0f; int n = 0;
            for (int k = -4; k <= 4; k++)
            {
                int j = i + k;
                if (j < 0 || j >= pts.Count) continue;
                float w = 5 - Math.Abs(k);
                sum += raw[j] * w; n += (int)w;
            }
            float taper = Math.Min(1f,
                Math.Min(i, pts.Count - 1 - i) / 6f);
            angles.Add(Mathf.Lerp(manual, sum / Math.Max(1, n), taper));
        }
        return angles;
    }

    float RoadBankAt(RoadData road, List<Vector3> pts, int i)
    {
        if (road == null || pts.Count == 0) return 0f;
        var angles = RoadBankAngles(road, pts);
        return angles[Math.Clamp(i, 0, angles.Count - 1)];
    }

    static Vector3 RoadDirAt(List<Vector3> pts, int i)
    {
        var dir = pts[Math.Min(i + 1, pts.Count - 1)] - pts[Math.Max(i - 1, 0)];
        dir.Y = 0;
        return dir.Length() > 0.001f ? dir.Normalized() : Vector3.Forward;
    }

    // Cross-section point: offset along the banked lateral axis,
    // y along the banked surface normal. Positive bank raises +side.
    static Vector3 RoadPointAt(List<Vector3> pts, int i, float offset,
        float y, float bankDeg)
    {
        var dir = RoadDirAt(pts, i);
        var side = new Vector3(-dir.Z, 0, dir.X);
        float b = Mathf.DegToRad(bankDeg);
        var lateral = side * Mathf.Cos(b) + Vector3.Up * Mathf.Sin(b);
        var normal = -side * Mathf.Sin(b) + Vector3.Up * Mathf.Cos(b);
        return pts[i] + lateral * offset + normal * y;
    }

    static Vector3 RoadNormalAt(List<Vector3> pts, int i, float bankDeg)
    {
        var dir = RoadDirAt(pts, i);
        var side = new Vector3(-dir.Z, 0, dir.X);
        float b = Mathf.DegToRad(bankDeg);
        return (-side * Mathf.Sin(b) + Vector3.Up * Mathf.Cos(b)).Normalized();
    }

    // ------------------------------------------------- junction seams
    // Flat fan disc at connected nodes so road ribbons meeting at an
    // angle / T-junction / prefab arm leave no wedge gap. Only the
    // earliest road touching the point builds it (no duplicates).
    // Boundary polygon for a junction: edge points of every
    // touching road at reach along each approach direction,
    // angle-sorted. Covers the wedge between roads of different
    // widths/angles flush (old flat disc sat BELOW the ribbon at
    // y=0.045 vs road 0.05, leaving a black gap strip).
    // Approaches at a junction node: (dir, halfWidth) per road leg,
    // dir = spline tangent leaving the junction.
    List<(Vector3 Dir, float Half)> JunctionApproaches(Vector3 node,
        List<RoadData> touching)
    {
        var list = new List<(Vector3, float)>();
        foreach (var r in touching)
            for (int i = 0; i < r.Nodes.Count; i++)
            {
                if (r.Nodes[i].DistanceTo(node) >= 0.6f) continue;
                foreach (int j in new[] { i - 1, i + 1 })
                {
                    if (j < 0 || j >= r.Nodes.Count) continue;
                    Vector3 tan;
                    if (i == 0) tan = r.Nodes[1] - r.Nodes[0];
                    else if (i == r.Nodes.Count - 1)
                        tan = r.Nodes[i] - r.Nodes[i - 1];
                    else tan = r.Nodes[i + 1] - r.Nodes[i - 1];
                    var dir = j > i ? tan : -tan;
                    dir.Y = 0;
                    if (dir.Length() < 0.01f) continue;
                    dir = dir.Normalized();
                    int dup = list.FindIndex(a => a.Item1.Dot(dir) > 0.94f);
                    if (dup >= 0)
                    {
                        if (r.Width / 2f > list[dup].Item2)
                            list[dup] = (list[dup].Item1, r.Width / 2f);
                    }
                    else list.Add((dir, r.Width / 2f));
                }
            }
        return list.OrderBy(a => Mathf.Atan2(a.Item1.Z, a.Item1.X))
                   .ToList();
    }

    // ONE shared junction pavement bounded by curb returns (not
    // overlapping streets): boundary = approach edge lines joined
    // by fillet arcs at corners. Corner radius by widest approach:
    // arterial/bus-truck ~9-12m, collector ~7.6m, local ~4.5-6m
    // (BD RHD T-junction 8-12m compound curve). Approaches are
    // trimmed at `reach`; the pavement covers the interior flush.
    List<Vector3> JunctionPatchPolygon(Vector3 node,
        List<RoadData> touching)
    {
        var apps = JunctionApproaches(node, touching);
        if (apps.Count < 2) return new List<Vector3>();
        float maxHalf = apps.Max(a => a.Half);
        float reach = maxHalf * 1.7f + 4f;
        float cornerR = maxHalf >= 10f ? 10f
            : maxHalf >= 7f ? 7.6f : 5f;
        // edge point pairs per approach, CCW order
        var corners = new List<(Vector3 P, Vector3 Dir)>();
        foreach (var (dir, half) in apps)
        {
            var side = new Vector3(-dir.Z, 0, dir.X).Normalized();
            var c = node + dir * reach;
            // CCW: right edge then left edge (angle order)
            corners.Add((c - side * (half + 0.15f), dir));
            corners.Add((c + side * (half + 0.15f), dir));
        }
        corners = corners
            .OrderBy(q => Mathf.Atan2(q.P.Z - node.Z, q.P.X - node.X))
            .ToList();
        var pts = new List<Vector3>();
        for (int i = 0; i < corners.Count; i++)
        {
            var (a, dirA) = corners[i];
            var (b, dirB) = corners[(i + 1) % corners.Count];
            pts.Add(a + Vector3.Up * 0.058f);
            if (dirA.Dot(dirB) > 0.94f) continue; // same approach mouth
            // curb return: quadratic bezier A -> edge-line
            // intersection -> B, pulled in by corner radius
            var ctrl = EdgeLineIntersect(a, dirA, b, dirB);
            if (ctrl == null) continue;
            var c = ctrl.Value;
            float pull = Math.Min(cornerR,
                Math.Min(a.DistanceTo(c), b.DistanceTo(c)) * 0.8f);
            var a2 = a + (c - a).Normalized() * pull;
            var b2 = b + (c - b).Normalized() * pull;
            pts.Add(a2 + Vector3.Up * 0.058f);
            for (int k = 1; k < 6; k++)
            {
                float t = k / 6f;
                var q = a2.Lerp(c, t).Lerp(c.Lerp(b2, t), t);
                pts.Add(q + Vector3.Up * 0.058f);
            }
            pts.Add(b2 + Vector3.Up * 0.058f);
        }
        var dedup = new List<Vector3>();
        foreach (var q in pts)
            if (dedup.Count == 0 || dedup[^1].DistanceTo(q) > 0.05f)
                dedup.Add(q);
        return dedup;
    }

    static Vector3? EdgeLineIntersect(Vector3 a, Vector3 dirA,
        Vector3 b, Vector3 dirB)
    {
        float det = dirA.X * dirB.Z - dirA.Z * dirB.X;
        if (Math.Abs(det) < 0.001f) return null;
        var ab = b - a;
        float t = (ab.X * dirB.Z - ab.Z * dirB.X) / det;
        var p = a + dirA * t;
        // control must sit outside both edge points (corner side)
        if (p.DistanceTo(a) > 60f || p.DistanceTo(b) > 60f) return null;
        return p;
    }

    // Gap metric: min boundary radius vs widest half-width
    // (coverage >= 1 = no wedge gap), elevation delta vs ribbon.
    (float Coverage, float ElevDelta, int BoundaryPts)
        JunctionGapMetric(Vector3 node, List<RoadData> touching)
    {
        var poly = JunctionPatchPolygon(node, touching);
        float maxHalf = touching.Max(r => r.Width) / 2f;
        float minR = poly.Count > 0
            ? poly.Min(q => new Vector2(q.X - node.X, q.Z - node.Z).Length())
            : 0f;
        // edge-to-edge: distance from node to each polygon edge
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i]; var b = poly[(i + 1) % poly.Count];
            var ab = new Vector2(b.X - a.X, b.Z - a.Z);
            var ap = new Vector2(node.X - a.X, node.Z - a.Z);
            float t = ab.LengthSquared() > 0.0001f
                ? Mathf.Clamp(ap.Dot(ab) / ab.LengthSquared(), 0f, 1f) : 0f;
            minR = Math.Min(minR, (ap - ab * t).Length());
        }
        return (maxHalf > 0 ? minR / maxHalf : 0f, 0.058f - 0.05f,
                poly.Count);
    }

    void BuildJunctionPatches(Node3D holder, RoadData road, List<Vector3> pts)
    {
        foreach (var node in road.Nodes)
        {
            var touching = _roads.Where(r => r.Nodes.Any(n =>
                n.DistanceTo(node) < 0.6f)).ToList();
            // Endpoint landing on another road's spline (not on a
            // node) also needs a flush patch.
            if (touching.Count < 2 && TryNearestRoadSpline(node, road,
                    30f, out var nearRoad, out _, out var hitPt)
                && hitPt.DistanceTo(node) < nearRoad.Width / 2f + 1f)
                touching.Add(nearRoad);
            bool prefabTouch = _prefabs.Any(pf =>
                PrefabArmEnds(pf).Any(a => a.DistanceTo(node) < 3f));
            if (touching.Count < 2 && !prefabTouch) continue;
            if (touching.Count > 0 && touching[0] != road) continue;
            if (touching.Count == 0) touching.Add(road);
            var poly = JunctionPatchPolygon(node, touching);
            if (poly.Count < 3) continue;
            var widest = touching.OrderByDescending(r => r.Width).First();
            var centre = node + Vector3.Up * 0.058f;
            // Planar world UVs so asphalt texture matches the
            // adjoining ribbons (fixed 0..1 tri UVs sampled a
            // near-black texel -> black rectangle at the join).
            var verts = new List<Vector3> { centre };
            verts.AddRange(poly);
            var idx = new List<int>();
            for (int i = 0; i < poly.Count; i++)
                idx.AddRange(new[] { 0, 1 + i, 1 + (i + 1) % poly.Count });
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] =
                verts.Select(_ => Vector3.Up).ToArray();
            arrays[(int)Mesh.ArrayType.TexUV] = verts
                .Select(v => new Vector2(0.5f, (v.X + v.Z) / 10f)).ToArray();
            arrays[(int)Mesh.ArrayType.Index] = idx.ToArray();
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            if (mesh != null)
                holder.AddChild(new MeshInstance3D
                {
                    Name = "JunctionPatch",
                    Mesh = mesh,
                    MaterialOverride = RoadSurfaceMat(widest),
                });
            // White edge line around the junction boundary so edge
            // markings read continuous across the join.
            var edge = new MeshAccum();
            for (int i = 0; i < poly.Count; i++)
            {
                var a = poly[i]; var b = poly[(i + 1) % poly.Count];
                var ai = centre + (a - centre) * 0.965f + Vector3.Up * 0.008f;
                var bi = centre + (b - centre) * 0.965f + Vector3.Up * 0.008f;
                edge.QuadUp(a + Vector3.Up * 0.008f,
                    b + Vector3.Up * 0.008f, bi, ai);
            }
            // Lane continuity: dashed guide lines connecting
            // opposite approach centrelines through the pavement.
            var apps = JunctionApproaches(node, touching);
            var guide = new MeshAccum();
            float reach = apps.Max(a => a.Half) * 1.7f + 4f;
            for (int i = 0; i < apps.Count; i++)
                for (int j = i + 1; j < apps.Count; j++)
                {
                    if (apps[i].Dir.Dot(apps[j].Dir) > -0.55f) continue;
                    var a = node + apps[i].Dir * reach;
                    var b = node + apps[j].Dir * reach;
                    var side = new Vector3(-(b - a).Normalized().Z, 0,
                        (b - a).Normalized().X) * 0.09f;
                    int dashes = Math.Max(3, (int)(a.DistanceTo(b) / 3f));
                    for (int k = 0; k < dashes; k += 2)
                    {
                        var p0 = a.Lerp(b, k / (float)dashes)
                            + Vector3.Up * 0.07f;
                        var p1 = a.Lerp(b, (k + 1) / (float)dashes)
                            + Vector3.Up * 0.07f;
                        guide.QuadUp(p0 - side, p0 + side,
                            p1 + side, p1 - side);
                    }
                }
            var guideMesh = guide.Build();
            if (guideMesh != null)
                holder.AddChild(new MeshInstance3D
                {
                    Name = "JunctionLaneGuide",
                    Mesh = guideMesh,
                    MaterialOverride = new StandardMaterial3D
                    {
                        AlbedoColor = new Color(0.95f, 0.9f, 0.6f),
                        Roughness = 0.8f,
                        CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                    },
                });
            var edgeMesh = edge.Build();
            if (edgeMesh != null)
                holder.AddChild(new MeshInstance3D
                {
                    Name = "JunctionEdge",
                    Mesh = edgeMesh,
                    MaterialOverride = new StandardMaterial3D
                    {
                        AlbedoColor = new Color(0.95f, 0.95f, 0.92f),
                        Roughness = 0.8f,
                        CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                    },
                });
        }
    }

    // Nearest point on another road's spline (sampled segments).
    // Returns road + control-segment index + projected point.
    bool TryNearestRoadSpline(Vector3 pos, RoadData exclude, float maxDist,
        out RoadData hitRoad, out int segIndex, out Vector3 hitPoint)
    {
        hitRoad = null; segIndex = -1; hitPoint = pos;
        float best = maxDist;
        foreach (var r in _roads)
        {
            if (r == exclude || r.Nodes.Count < 2) continue;
            var pts = SampleSpline(r.Nodes);
            int per = Math.Max(1, (pts.Count - 1) / Math.Max(1, r.Nodes.Count - 1));
            for (int i = 1; i < pts.Count; i++)
            {
                var a = pts[i - 1]; var b = pts[i];
                var ab = b - a;
                float t = ab.LengthSquared() < 0.0001f ? 0f
                    : Mathf.Clamp((pos - a).Dot(ab) / ab.LengthSquared(), 0f, 1f);
                var proj = a + ab * t;
                float d = proj.DistanceTo(pos);
                if (d < best)
                {
                    best = d; hitRoad = r; hitPoint = proj;
                    segIndex = Math.Min((i - 1) / per, r.Nodes.Count - 2);
                }
            }
        }
        return hitRoad != null;
    }

    // Insert a junction node into `road` at the spline point nearest
    // `pos` (splitting its control segment). Returns the node position.
    Vector3 InsertJunctionNode(RoadData road, int segIndex, Vector3 pos)
    {
        segIndex = Math.Clamp(segIndex, 0, Math.Max(0, road.Nodes.Count - 2));
        // Avoid duplicate when the point is an existing node.
        foreach (var n in road.Nodes)
            if (n.DistanceTo(pos) < 0.6f) return n;
        road.Nodes.Insert(segIndex + 1, pos);
        return pos;
    }

    // Alt+click a road segment in Road mode: T-junction - split that
    // road at the clicked spline point and start a new road there.
    bool TryTJunctionPress(Vector2 mouse)
    {
        Vector3 ground = GroundPoint(mouse, 0f);
        // Screen-space nearest segment so it works at any zoom/height.
        RoadData bestRoad = null; int bestSeg = -1; Vector3 bestPt = ground;
        float bestPx = 28f;
        foreach (var r in _roads)
        {
            if (r.Nodes.Count < 2 || r.Locked) continue;
            var pts = SampleSpline(r.Nodes);
            int per = Math.Max(1, (pts.Count - 1) / Math.Max(1, r.Nodes.Count - 1));
            for (int i = 1; i < pts.Count; i++)
            {
                var a = _camera.UnprojectPosition(pts[i - 1]);
                var b = _camera.UnprojectPosition(pts[i]);
                var ab = b - a;
                float t = ab.LengthSquared() < 0.01f ? 0f
                    : Mathf.Clamp((mouse - a).Dot(ab) / ab.LengthSquared(), 0f, 1f);
                float d = (a + ab * t).DistanceTo(mouse);
                if (d < bestPx)
                {
                    bestPx = d; bestRoad = r;
                    bestSeg = Math.Min((i - 1) / per, r.Nodes.Count - 2);
                    bestPt = pts[i - 1].Lerp(pts[i], t);
                }
            }
        }
        if (bestRoad == null) return false;
        PushUndo();
        var junction = InsertJunctionNode(bestRoad, bestSeg, bestPt);
        var branch = CloneRoadSettings(bestRoad);
        branch.Name = $"Road_{_roads.Count + 1:00}";
        branch.Nodes = new List<Vector3> { junction };
        _roads.Add(branch);
        _currentRoad = branch;
        RebuildRoads();
        SetStatus($"T-junction: {bestRoad.Name} split at junction node, " +
                  $"notun {branch.Name} ekhan theke click kore baraw, Enter = finish.");
        return true;
    }

    // ------------------------------------------------ elevation / grade
    void SmoothRoadHeights(RoadData road, bool pushUndo = true)
    {
        if (road == null || road.Nodes.Count < 3) return;
        if (pushUndo) PushUndo();
        var ys = road.Nodes.Select(n => n.Y).ToArray();
        for (int pass = 0; pass < 2; pass++)
        {
            var src = (float[])ys.Clone();
            for (int i = 1; i < ys.Length - 1; i++)
                ys[i] = src[i] * 0.5f + (src[i - 1] + src[i + 1]) * 0.25f;
        }
        for (int i = 0; i < road.Nodes.Count; i++)
        {
            var n = road.Nodes[i]; n.Y = ys[i]; road.Nodes[i] = n;
        }
        RebuildRoads(); MarkDirty();
        SetStatus($"{road.Name}: node height smooth holo, max grade " +
                  $"{MaxRoadGrade(road):0.0}% (age chilo beshi).");
    }

    // ------------------------------------------------------ cut / merge
    RoadData _selNodeRoad;
    int _selNodeIndex = -1;

    bool SplitRoadAtNode(RoadData road, int nodeIndex, bool pushUndo = true)
    {
        if (road == null || nodeIndex <= 0 ||
            nodeIndex >= road.Nodes.Count - 1) return false;
        if (pushUndo) PushUndo();
        var tail = CloneRoadSettings(road);
        tail.Name = road.Name + "_B";
        tail.Nodes = road.Nodes.Skip(nodeIndex).ToList();
        tail.Hidden = road.Hidden; tail.Locked = road.Locked;
        tail.Layer = road.Layer; tail.GroupId = road.GroupId;
        tail.Bridge = road.Bridge; tail.BridgeHeight = road.BridgeHeight;
        tail.BridgeType = road.BridgeType; tail.RailingType = road.RailingType;
        tail.DividerType = road.DividerType; tail.Flags = road.Flags;
        tail.ViewDistance = road.ViewDistance;
        road.Nodes = road.Nodes.Take(nodeIndex + 1).ToList();
        _roads.Insert(_roads.IndexOf(road) + 1, tail);
        _currentRoad = tail;
        RebuildRoads(); MarkDirty();
        SetStatus($"{road.Name} split holo node {nodeIndex}-e: " +
                  $"{road.Name} ({road.Nodes.Count} node) + {tail.Name} ({tail.Nodes.Count} node).");
        return true;
    }

    bool MergeRoads(RoadData a, RoadData b, bool pushUndo = true)
    {
        if (a == null || b == null || a == b ||
            a.Nodes.Count < 2 || b.Nodes.Count < 2) return false;
        // Find closest endpoint pair; orient so a-end meets b-start.
        var combos = new[]
        {
            (aEnd: true, bStart: true, d: a.Nodes[^1].DistanceTo(b.Nodes[0])),
            (aEnd: true, bStart: false, d: a.Nodes[^1].DistanceTo(b.Nodes[^1])),
            (aEnd: false, bStart: true, d: a.Nodes[0].DistanceTo(b.Nodes[0])),
            (aEnd: false, bStart: false, d: a.Nodes[0].DistanceTo(b.Nodes[^1])),
        };
        var best = combos.OrderBy(c => c.d).First();
        if (best.d > 30f) return false;
        if (pushUndo) PushUndo();
        var aNodes = new List<Vector3>(a.Nodes);
        var bNodes = new List<Vector3>(b.Nodes);
        if (!best.aEnd) aNodes.Reverse();
        if (!best.bStart) bNodes.Reverse();
        if (aNodes[^1].DistanceTo(bNodes[0]) < 0.6f) bNodes.RemoveAt(0);
        aNodes.AddRange(bNodes);
        a.Nodes = aNodes;
        _roads.Remove(b);
        _currentRoad = a;
        RebuildRoads(); MarkDirty();
        SetStatus($"Road merge: {b.Name} -> {a.Name} ({a.Nodes.Count} node, " +
                  $"{RoadLength(a):0}m).");
        return true;
    }

    bool DeleteRoadSegment(RoadData road, int segIndex, bool pushUndo = true)
    {
        // Delete segment segIndex..segIndex+1: road becomes two roads
        // (or loses an end segment when seg is first/last).
        if (road == null || segIndex < 0 ||
            segIndex >= road.Nodes.Count - 1) return false;
        if (pushUndo) PushUndo();
        if (segIndex == 0)
        {
            road.Nodes.RemoveAt(0);
            if (road.Nodes.Count < 2) _roads.Remove(road);
        }
        else if (segIndex == road.Nodes.Count - 2)
        {
            road.Nodes.RemoveAt(road.Nodes.Count - 1);
            if (road.Nodes.Count < 2) _roads.Remove(road);
        }
        else
        {
            var tail = CloneRoadSettings(road);
            tail.Name = road.Name + "_B";
            tail.Nodes = road.Nodes.Skip(segIndex + 1).ToList();
            tail.Hidden = road.Hidden; tail.Locked = road.Locked;
            tail.Layer = road.Layer; tail.GroupId = road.GroupId;
            tail.Bridge = road.Bridge; tail.BridgeHeight = road.BridgeHeight;
            tail.BridgeType = road.BridgeType; tail.RailingType = road.RailingType;
            tail.DividerType = road.DividerType; tail.Flags = road.Flags;
            tail.ViewDistance = road.ViewDistance;
            road.Nodes = road.Nodes.Take(segIndex + 1).ToList();
            _roads.Insert(_roads.IndexOf(road) + 1, tail);
        }
        _currentRoad = _roads.LastOrDefault();
        RebuildRoads(); MarkDirty();
        SetStatus($"{road.Name}: segment {segIndex} delete holo.");
        return true;
    }

    // ------------------------------------------------------- collision
    bool _collisionPreview;
    Node3D _collisionRoot;

    // Simplified collision geometry: road carriageway ribbons (banked),
    // terrain side ribbons, prefab arm ribbons, patch grids. Named
    // "<name>_collision" so engines can auto-assign collision.
    Node3D BuildCollisionRoot()
    {
        var root = new Node3D { Name = "map_collision" };
        var mat = new StandardMaterial3D
        {
            AlbedoColor = new Color(1f, 0.45f, 0.1f, 0.55f),
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
        foreach (var road in _roads)
        {
            if (road.Nodes.Count < 2) continue;
            if (road.Flags.Contains("NoCollision")) continue;
            NormalizeRoadWidth(road);
            var pts = SampleSpline(road.Nodes, 4);
            root.AddChild(new MeshInstance3D
            {
                Name = road.Name + "_collision",
                Mesh = RibbonMesh(pts, road.Width, 0.03f, 0f, road),
                MaterialOverride = mat,
            });
            if (!road.Bridge && road.TerrainSize > 0)
                foreach (int sign in new[] { -1, 1 })
                {
                    float half = road.Width / 2f;
                    float outerY = road.TerrainProfile switch
                    {
                        "Hill" => 3.5f, "Down" => -2.5f,
                        "Embankment" => -1.8f, _ => 0f
                    };
                    root.AddChild(new MeshInstance3D
                    {
                        Name = road.Name + "_terrain_collision",
                        Mesh = SideRibbon(pts, sign * half,
                            sign * (half + road.SidewalkWidth + road.TerrainSize),
                            0.02f, outerY, road),
                        MaterialOverride = mat,
                    });
                }
        }
        foreach (var pf in _prefabs)
        {
            foreach (var (dir, armWidth) in PrefabApproaches(pf))
            {
                var pts = new List<Vector3>
                    { pf.Center, pf.Center + dir * PrefabArmReach(pf) };
                root.AddChild(new MeshInstance3D
                {
                    Name = pf.Name + "_collision",
                    Mesh = RibbonMesh(pts, armWidth, 0.04f),
                    MaterialOverride = mat,
                });
            }
        }
        foreach (var patch in _patches)
        {
            const int tess = 8;
            var verts = new List<Vector3>(); var normals = new List<Vector3>();
            var uvs = new List<Vector2>(); var idx = new List<int>();
            var basis = Basis.FromEuler(
                new Vector3(0, Mathf.DegToRad(patch.RotationY), 0));
            for (int j = 0; j <= tess; j++)
                for (int i = 0; i <= tess; i++)
                {
                    float u = i / (float)tess, v = j / (float)tess;
                    var local = new Vector3((u - 0.5f) * patch.SizeX,
                        PatchHeight(patch, u, v), (v - 0.5f) * patch.SizeZ);
                    verts.Add(patch.Center + basis * local);
                    normals.Add(Vector3.Up);
                    uvs.Add(new Vector2(u, v));
                    if (i > 0 && j > 0)
                    {
                        int a = (j - 1) * (tess + 1) + i - 1;
                        idx.AddRange(new[] { a, a + tess + 1, a + 1,
                            a + 1, a + tess + 1, a + tess + 2 });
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
            root.AddChild(new MeshInstance3D
            {
                Name = patch.Name + "_collision",
                Mesh = mesh, MaterialOverride = mat,
            });
        }
        return root;
    }

    void ToggleCollisionPreview()
    {
        _collisionPreview = !_collisionPreview;
        _collisionRoot?.Free();
        _collisionRoot = null;
        if (_collisionPreview)
        {
            _collisionRoot = BuildCollisionRoot();
            AddChild(_collisionRoot);
        }
        SetStatus(_collisionPreview
            ? "Collision preview ON (orange = collision mesh, NoCollision flag road bad)."
            : "Collision preview OFF.");
    }

    void ExportCollisionGlb(string path)
    {
        try
        {
            var root = BuildCollisionRoot();
            AddChild(root);
            var doc = new GltfDocument();
            var state = new GltfState();
            var err = doc.AppendFromScene(root, state);
            if (err == Error.Ok) err = doc.WriteToFilesystem(state, path);
            root.Free();
            SetStatus(err == Error.Ok
                ? "Exported collision GLB: " + path
                : "Collision GLB export FAILED: " + err);
            if (err == Error.Ok) GD.Print("COLLISION_GLB_OK " + path);
        }
        catch (Exception ex)
        {
            SetStatus("Collision GLB export FAILED: " + ex.Message);
        }
    }

    void ExportCollisionObj(string path)
    {
        try
        {
            var root = BuildCollisionRoot();
            var sb = new StringBuilder();
            sb.AppendLine("# BD Map Editor collision mesh (simplified ribbons)");
            int vBase = 1;
            foreach (var child in root.GetChildren().OfType<MeshInstance3D>())
            {
                if (child.Mesh == null || child.Mesh.GetSurfaceCount() == 0) continue;
                var arrays = child.Mesh.SurfaceGetArrays(0);
                var verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var idx = arrays.Count > (int)Mesh.ArrayType.Index
                    ? arrays[(int)Mesh.ArrayType.Index].AsInt32Array()
                    : Array.Empty<int>();
                if (verts.Length == 0) continue;
                sb.AppendLine("o " + child.Name);
                foreach (var v in verts)
                    sb.AppendLine(FormattableString.Invariant(
                        $"v {v.X:0.####} {v.Y:0.####} {v.Z:0.####}"));
                int tris = idx.Length > 0 ? idx.Length / 3 : verts.Length / 3;
                for (int t = 0; t < tris; t++)
                {
                    int a = idx.Length > 0 ? idx[t * 3] : t * 3;
                    int b = idx.Length > 0 ? idx[t * 3 + 1] : t * 3 + 1;
                    int c = idx.Length > 0 ? idx[t * 3 + 2] : t * 3 + 2;
                    sb.AppendLine($"f {vBase + a} {vBase + b} {vBase + c}");
                }
                vBase += verts.Length;
            }
            root.Free();
            File.WriteAllText(path, sb.ToString());
            SetStatus("Exported collision OBJ: " + path);
            GD.Print("COLLISION_OBJ_OK " + path);
        }
        catch (Exception ex)
        {
            SetStatus("Collision OBJ export FAILED: " + ex.Message);
        }
    }

    // -------------------------------------------------------------- UI
    Panel _roadProPanel;
    SpinBox _laneCountSpin, _laneWidthSpin, _shoulderSpin, _bankSpin;
    CheckBox _widthFromLanesCheck, _arrowsPerLaneCheck, _autoBankCheck;
    Label _roadProInfo;
    FileDialog _collisionDialog;

    void BuildRoadProUi(Control root, Panel left)
    {
        MakeButton("Road Pro (shob tools)...", new Vector2(10, 736), left, () =>
        {
            RefreshRoadProTools();
            _rpToolsPanel.Visible = !_rpToolsPanel.Visible;
        }, "Geometry/Profile/Cross/Surface/Markings/Roadside/Operations");
        _roadProPanel = MakePanel(new Rect2(815, 90, 470, 640));
        _roadProPanel.Visible = false;
        root.AddChild(_roadProPanel);
        MakeHeader("ROAD PRO - lanes / banking / junction", new Vector2(16, 12), _roadProPanel);
        MakeButton("Close", new Vector2(460, 10), _roadProPanel,
            () => _roadProPanel.Visible = false);
        _roadProInfo = MakeLabel("", new Vector2(16, 42), _roadProPanel, 13);

        SpinBox Spin(string label, float y, double min, double max,
            double step, double val)
        {
            MakeLabel(label, new Vector2(16, y + 4), _roadProPanel);
            var sp = new SpinBox
            {
                MinValue = min, MaxValue = max, Step = step, Value = val,
                Position = new Vector2(250, y), Size = new Vector2(110, 28),
            };
            _roadProPanel.AddChild(sp);
            return sp;
        }
        MakeHeader("LANES", new Vector2(16, 76), _roadProPanel);
        _laneCountSpin = Spin("Lane count (0 = auto):", 104, 0, 8, 1, 0);
        _laneWidthSpin = Spin("Lane width (m):", 138, 2.5, 4, 0.1, 3.5);
        _shoulderSpin = Spin("Shoulder each side (m):", 172, 0, 5, 0.5, 0);
        _widthFromLanesCheck = new CheckBox
        {
            Text = "Width from lanes (lanes x laneWidth + shoulders)",
            Position = new Vector2(16, 206),
        };
        _roadProPanel.AddChild(_widthFromLanesCheck);
        _arrowsPerLaneCheck = new CheckBox
        {
            Text = "Lane arrows per lane (left = opposite)",
            Position = new Vector2(16, 234),
        };
        _roadProPanel.AddChild(_arrowsPerLaneCheck);
        MakeHeader("BANKING / SUPERELEVATION", new Vector2(16, 268), _roadProPanel);
        _bankSpin = Spin("Bank angle (deg -15..15):", 296, -15, 15, 0.5, 0);
        _autoBankCheck = new CheckBox
        {
            Text = "Auto-bank from curvature (smooth transition)",
            Position = new Vector2(16, 330),
        };
        _roadProPanel.AddChild(_autoBankCheck);
        MakeButton("Apply Lanes + Banking", new Vector2(16, 362), _roadProPanel,
            () => ApplyRoadProPanel());
        MakeButton("Apply to ALL Roads", new Vector2(230, 362), _roadProPanel,
            () => ApplyRoadProPanel(allRoads: true));
        MakeHeader("ELEVATION / CUT / MERGE", new Vector2(16, 404), _roadProPanel);
        MakeButton("Smooth Node Heights", new Vector2(16, 432), _roadProPanel, () =>
        {
            if (_currentRoad != null) SmoothRoadHeights(_currentRoad);
            RefreshRoadProPanel();
        });
        MakeButton("Split at Selected Node", new Vector2(220, 432), _roadProPanel, () =>
        {
            var road = _selNodeRoad ?? _currentRoad;
            int idx = _selNodeRoad != null ? _selNodeIndex
                : road != null ? road.Nodes.Count / 2 : -1;
            if (road == null || !SplitRoadAtNode(road, idx))
                SetStatus("Split: majher ekta road node select koro age.");
            RefreshRoadProPanel();
        });
        MakeButton("Merge with Nearest Road", new Vector2(16, 468), _roadProPanel, () =>
        {
            if (_currentRoad == null) { SetStatus("Age road select koro."); return; }
            var other = _roads.Where(r => r != _currentRoad && r.Nodes.Count >= 2)
                .OrderBy(r => Math.Min(
                    r.Nodes[0].DistanceTo(_currentRoad.Nodes[^1]),
                    r.Nodes[^1].DistanceTo(_currentRoad.Nodes[^1])))
                .FirstOrDefault();
            if (other == null || !MergeRoads(_currentRoad, other))
                SetStatus("Merge: kachakachi (30m) onno road matha nai.");
            RefreshRoadProPanel();
        });
        MakeButton("Delete Selected Segment", new Vector2(260, 468), _roadProPanel, () =>
        {
            var road = _selNodeRoad ?? _currentRoad;
            int seg = _selNodeRoad != null
                ? Math.Min(_selNodeIndex, road.Nodes.Count - 2)
                : road != null ? road.Nodes.Count / 2 - 1 : -1;
            if (road == null || !DeleteRoadSegment(road, seg))
                SetStatus("Delete segment: road node select koro age.");
            RefreshRoadProPanel();
        });
        MakeLabel("Alt+click road segment = T-junction split + new branch road.\n" +
                  "Road end onno road spline-er kache click = auto-connect snap.",
            new Vector2(16, 506), _roadProPanel, 12);
        MakeHeader("COLLISION", new Vector2(16, 544), _roadProPanel);
        MakeButton("Collision Preview", new Vector2(16, 572), _roadProPanel,
            ToggleCollisionPreview);
        MakeButton("Export Collision GLB", new Vector2(168, 572), _roadProPanel, () =>
        {
            _collisionDialog.CurrentFile = "map_collision.glb";
            _collisionDialog.PopupCentered(new Vector2I(900, 560));
        });
        MakeButton("Export Collision OBJ", new Vector2(322, 572), _roadProPanel, () =>
        {
            _collisionDialog.CurrentFile = "map_collision.obj";
            _collisionDialog.PopupCentered(new Vector2I(900, 560));
        });
        _collisionDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.SaveFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = new[]
            {
                "*.glb ; Collision GLB (*_collision meshes)",
                "*.obj ; Collision OBJ (*_collision meshes)",
            },
        };
        _collisionDialog.FileSelected += path =>
        {
            if (path.ToLowerInvariant().EndsWith(".obj"))
                ExportCollisionObj(path);
            else ExportCollisionGlb(path);
        };
        AddChild(_collisionDialog);
        BuildRoadProToolsUi(root);
    }

    void RefreshRoadProPanel()
    {
        var road = _currentRoad ?? _roads.FirstOrDefault();
        if (road == null || _roadProInfo == null) return;
        _laneCountSpin.Value = road.LaneCount;
        _laneWidthSpin.Value = road.LaneWidth;
        _shoulderSpin.Value = road.ShoulderWidth;
        _widthFromLanesCheck.ButtonPressed = road.WidthFromLanes;
        _arrowsPerLaneCheck.ButtonPressed = road.LaneArrowsPerLane;
        _bankSpin.Value = road.BankAngleDeg;
        _autoBankCheck.ButtonPressed = road.AutoBank;
        _roadProInfo.Text = $"{road.Name}: width {road.Width:0.0}m, {RoadGradeText(road)}" +
            (MaxRoadGrade(road) > 12f ? "  [grade beshi!]" : "");
    }

    void ApplyRoadProPanel(bool allRoads = false)
    {
        var targets = allRoads ? _roads.ToList()
            : new List<RoadData> { _currentRoad ?? _roads.FirstOrDefault() };
        targets.RemoveAll(r => r == null);
        if (targets.Count == 0)
        {
            SetStatus("Road Pro: age road select/draw koro.");
            return;
        }
        PushUndo();
        foreach (var road in targets)
        {
            road.LaneCount = (int)_laneCountSpin.Value;
            road.LaneWidth = (float)_laneWidthSpin.Value;
            road.ShoulderWidth = (float)_shoulderSpin.Value;
            road.WidthFromLanes = _widthFromLanesCheck.ButtonPressed;
            road.LaneArrowsPerLane = _arrowsPerLaneCheck.ButtonPressed;
            road.BankAngleDeg = (float)_bankSpin.Value;
            road.AutoBank = _autoBankCheck.ButtonPressed;
            NormalizeRoadWidth(road);
        }
        RebuildRoads();
        MarkDirty();
        RefreshRoadProPanel();
        SetStatus($"Road Pro apply: {targets[0].Name} {RoadGradeText(targets[0])}, " +
                  $"width {targets[0].Width:0.0}m.");
    }
    // Screenshot demo: banked 4-lane curve + T-junction branch + panel.
    void ShowRoadProDemo()
    {
        var road = _roads.FirstOrDefault(r => !r.Bridge) ?? _roads.FirstOrDefault();
        if (road == null) return;
        road.LaneCount = 4; road.LaneWidth = 3.2f; road.ShoulderWidth = 1f;
        road.WidthFromLanes = true; road.LaneArrowsPerLane = true;
        road.MarkArrows = "Straight"; road.MarkArrowInterval = 30f;
        road.BankAngleDeg = 6f; road.AutoBank = true;
        NormalizeRoadWidth(road);
        _currentRoad = road;
        // T-junction branch off the spline middle.
        var mid = road.Nodes[road.Nodes.Count / 2];
        if (TryNearestRoadSpline(mid + new Vector3(2, 0, 2), null, 12f,
                out var hitRoad, out int hitSeg, out var hitPt))
        {
            var jp = InsertJunctionNode(hitRoad, hitSeg, hitPt);
            var branch = new RoadData { Name = "Branch_Road", Width = 7f };
            CopyRoadSettings(road, branch);
            branch.LaneCount = 2; branch.WidthFromLanes = false;
            branch.Width = 7f; branch.BankAngleDeg = 0f; branch.AutoBank = false;
            branch.Nodes.Add(jp);
            branch.Nodes.Add(jp + new Vector3(-8, 0, 45));
            branch.Nodes.Add(jp + new Vector3(-14, 0, 85));
            _roads.Add(branch);
        }
        RebuildRoads();
        SetItemType("Road");
        _rpToolsPanel.Visible = true;
        _texClosedKey = string.Join("|",
            CurrentTexTargets().Select(t => t.Key));
        _texPanel.Visible = false;
        RefreshRoadProPanel();
        _camTarget = mid;
        _camDist = 78f; _camYaw = -0.55f; _camPitch = -0.7f;
        UpdateCamera();
        UpdateStreaming(true);
        SetStatus("Road Pro: 4 lanes, auto-bank curve, T-junction branch.");
    }
}
