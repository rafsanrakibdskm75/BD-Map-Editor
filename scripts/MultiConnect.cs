using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Md: "2-3 or more point connect, all middle continuous road
// mesh, customize option". MultiPoint connection: select 2,3,4,5+
// road points/endpoints -> ONE continuous road mesh in the middle
// connecting ALL of them: a shared junction-pavement hub at the
// centroid, one tangent-aligned arm bridge from every point into
// the hub, curb-return fillet arcs between adjacent arms, lane
// guides + zebra/stop markings, flush elevation interpolated,
// width per arm from its own road. Per-arm/side customize (flare
// left/right, width add, side mode), hub radius + corner radius
// sliders, markings toggle. Stored in DTO, undoable via snapshot,
// exported with the other connection meshes.
public partial class Main
{
    bool IsMultiPoint(RoadConnection c) =>
        c != null && (c.MultiMesh || c.Type == "MultiPoint");

    class ArmGeom
    {
        public MultiArm Arm;
        public RoadData Road;
        public int Idx;
        public Vector3 P;          // the selected road point (exact)
        public bool IsEnd;
        public float Angle;        // hub -> point, atan2(z,x)
        public List<Vector3> Pts;  // centreline point -> hub centre
        public float Length;
    }

    // Resolve arms + hub centre. Centre = centroid of the points
    // (XZ), elevation = mean (arms interpolate flush into it).
    List<ArmGeom> ResolveMultiArms(RoadConnection c, out Vector3 hub)
    {
        hub = Vector3.Zero;
        var list = new List<ArmGeom>();
        if (c.Arms == null) return list;
        foreach (var arm in c.Arms)
        {
            var road = RoadByName(arm.Road);
            if (road == null || road.Nodes.Count == 0) continue;
            int idx = Math.Clamp(arm.Node, 0, road.Nodes.Count - 1);
            NodeOutDir(road, idx, out bool isEnd);
            list.Add(new ArmGeom
            {
                Arm = arm, Road = road, Idx = idx,
                P = road.Nodes[idx], IsEnd = isEnd,
            });
        }
        if (list.Count == 0) return list;
        hub = list.Aggregate(Vector3.Zero, (a, g) => a + g.P)
              / list.Count;
        foreach (var g in list)
        {
            var d = g.P - hub;
            g.Angle = Mathf.Atan2(d.Z, d.X);
            g.Pts = MultiArmCentreline(c, g, hub);
            g.Length = 0f;
            for (int i = 1; i < g.Pts.Count; i++)
                g.Length += g.Pts[i].DistanceTo(g.Pts[i - 1]);
        }
        return list;
    }

    // Hermite centreline selected-point -> hub centre. First sample
    // is EXACTLY the node position (gap 0.000 by construction),
    // last sample is the hub centre (flush elevation).
    List<Vector3> MultiArmCentreline(RoadConnection c, ArmGeom g,
        Vector3 hub)
    {
        var a = g.P; var b = hub;
        var ab = b - a; ab.Y = 0;
        float len = Math.Max(0.01f, ab.Length());
        var toHub = ab.Length() > 0.01f ? ab.Normalized()
                                         : Vector3.Forward;
        var outDir = NodeOutDir(g.Road, g.Idx, out _);
        // End point: leave tangent-aligned with its road, blended
        // toward the hub so a mis-aimed end never loops back.
        // Middle node (through road): head straight for the hub.
        Vector3 tanA;
        if (!g.IsEnd) tanA = toHub;
        else if (outDir.Dot(toHub) > 0.25f)
            tanA = (outDir * 0.65f + toHub * 0.65f).Normalized();
        else tanA = toHub;
        float k = Math.Clamp(len * 0.4f, 2f, 50f);
        var c1 = a + tanA * k; c1.Y = a.Y + (b.Y - a.Y) * 0.3f;
        var c2 = b - toHub * k; c2.Y = a.Y + (b.Y - a.Y) * 0.7f;
        int segs = Math.Clamp((int)(len / 1.5f), 8, 80);
        var pts = new List<Vector3>();
        for (int i = 0; i <= segs; i++)
        {
            float t = i / (float)segs, u = 1f - t;
            pts.Add(u * u * u * a + 3f * u * u * t * c1 +
                    3f * u * t * t * c2 + t * t * t * b);
        }
        return pts;
    }

    static bool ArmSideOn(MultiArm arm, bool left) =>
        arm.SideMode switch
        {
            "LeftOnly" => left, "RightOnly" => !left,
            "None" => false, _ => true,
        };

    float ArmFlare(RoadConnection c, MultiArm arm, bool left) =>
        Math.Clamp((left ? arm.LeftFlare : arm.RightFlare) >= 0
            ? (left ? arm.LeftFlare : arm.RightFlare)
            : c.BridgeCornerRadius, 0f, 25f) * 0.45f;

    // Half widths along an arm (t: 0 = road point, 1 = hub).
    // Width-add + flare grow toward the hub so the road point
    // itself stays flush with its road.
    (float L, float R) MultiArmHalfWidths(RoadConnection c,
        ArmGeom g, float t)
    {
        float h = g.Road.Width / 2f;
        float env = Smooth01(t / 0.55f);
        float flareEnv = Smooth01((t - 0.45f) / 0.55f);
        float Half(bool left)
        {
            float v = h;
            if (ArmSideOn(g.Arm, left))
                v += Math.Clamp(left ? g.Arm.LeftWidthAdd
                    : g.Arm.RightWidthAdd, -3f, 8f) * env
                     + ArmFlare(c, g.Arm, left) * flareEnv;
            return Math.Max(0.6f, v);
        }
        return (Half(true), Half(false));
    }

    float MultiHubRadius(RoadConnection c, List<ArmGeom> arms,
        Vector3 hub)
    {
        float maxHalf = arms.Max(g =>
        {
            var (l, r) = MultiArmHalfWidths(c, g, 1f);
            return Math.Max(l, r);
        });
        float auto = maxHalf + Math.Clamp(
            c.BridgeCornerRadius * 0.35f, 2f, 6f);
        float minArm = arms.Min(g =>
        {
            var d = g.P - hub; d.Y = 0; return d.Length();
        });
        float r = c.HubRadius > 0f
            ? Math.Clamp(c.HubRadius, 3f, 60f) : auto;
        // Hub must contain the arm mouths but not swallow a point.
        return Math.Clamp(r, Math.Max(3f, maxHalf * 0.85f),
            Math.Max(4f, minArm * 0.8f));
    }

    // Numeric metric per arm: coverage of point->hub gap, gap at
    // the selected point, elevation delta at both ends.
    (float Coverage, float Gap, float ElevDelta, float Length)
        MultiArmMetric(RoadConnection c, ArmGeom g, Vector3 hub)
    {
        float maxStep = 0f;
        for (int i = 1; i < g.Pts.Count; i++)
            maxStep = Math.Max(maxStep,
                g.Pts[i].DistanceTo(g.Pts[i - 1]));
        var straight = g.P.DistanceTo(hub);
        float coverage = straight < 0.01f ? 1f
            : Mathf.Clamp(g.Length / straight, 0f, 1f) *
              (maxStep <= 2.01f ? 1f : 2.01f / maxStep);
        float gap = g.Pts[0].DistanceTo(g.P);
        float elev = Math.Max(Math.Abs(g.Pts[0].Y - g.P.Y),
                              Math.Abs(g.Pts[^1].Y - hub.Y));
        return (coverage, gap, elev, g.Length);
    }

    RoadConnection ConnectPoints(
        List<(RoadData Road, int Node)> points,
        bool pushUndo = true, float cornerRadius = 10f,
        float hubRadius = 0f, bool crossingMarkings = true,
        List<MultiArm> armCustomize = null)
    {
        var clean = new List<(RoadData, int)>();
        foreach (var (road, node) in points ?? new())
        {
            if (road == null || road.Nodes.Count == 0) continue;
            int idx = Math.Clamp(node, 0, road.Nodes.Count - 1);
            if (!clean.Any(x => x.Item1 == road && x.Item2 == idx))
                clean.Add((road, idx));
        }
        if (clean.Count < 2) return null;
        // Replace an identical existing point set.
        string Key(IEnumerable<(RoadData, int)> ps) => string.Join("|",
            ps.Select(x => x.Item1.Name + ":" + x.Item2)
              .OrderBy(x => x));
        var dup = _connections.FirstOrDefault(x => IsMultiPoint(x) &&
            Key(x.Arms.Select(a =>
                (RoadByName(a.Road), a.Node))
                .Where(t => t.Item1 != null)) == Key(clean));
        if (dup != null) return dup;
        if (pushUndo) PushUndo();
        var conn = new RoadConnection
        {
            Type = "MultiPoint", MultiMesh = true,
            MainRoad = clean[0].Item1.Name,
            ConnectingRoad = clean.Count > 1
                ? clean[1].Item1.Name : "",
            BridgeCornerRadius = Mathf.Clamp(cornerRadius, 0f, 20f),
            HubRadius = hubRadius,
            CrossingMarkings = crossingMarkings,
            LaneWidth = 3.5f, AutoMarkings = true,
            Arms = clean.Select((x, i) =>
            {
                var a = armCustomize != null && i < armCustomize.Count
                    ? armCustomize[i].Clone() : new MultiArm();
                a.Road = x.Item1.Name; a.Node = x.Item2;
                return a;
            }).ToList(),
        };
        _connections.Add(conn);
        RebuildRoads(); // also rebuilds connections
        MarkDirty();
        var arms = ResolveMultiArms(conn, out var hub);
        float cov = arms.Count > 0
            ? arms.Min(g => MultiArmMetric(conn, g, hub).Coverage)
            : 0f;
        SetStatus($"Multi connect: {clean.Count} point, majhkhane " +
                  $"continuous mesh (hub + {clean.Count} arm), " +
                  $"coverage {cov:P0}.");
        return conn;
    }

    Node3D BuildMultiPointHolder(RoadConnection c, bool preview)
    {
        var arms = ResolveMultiArms(c, out var hub);
        if (arms.Count < 2) return null;
        float hubR = MultiHubRadius(c, arms, hub);
        var holder = new Node3D
        {
            Name = (preview ? "Preview_Connection_" : "Connection_") +
                   "MultiPoint_" + c.Id,
        };
        Material surfMat = preview
            ? new StandardMaterial3D
            {
                AlbedoColor = new Color(0.08f, 0.42f, 1f, 0.55f),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            }
            : BridgeSurfaceMat(arms.OrderByDescending(
                g => g.Road.Width).First().Road);
        var paint = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.92f, 0.92f, 0.9f),
            Roughness = 0.8f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
        var allPts = arms.SelectMany(g => g.Pts).ToList();
        void Add(ArrayMesh mesh, Material mat, string name)
        {
            if (mesh == null) return;
            holder.AddChild(new MeshInstance3D
            {
                Name = name, Mesh = mesh, MaterialOverride = mat,
                CustomAabb = RoadAabb(allPts, 30f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            });
        }

        // ---- arm ribbons point -> hub centre (under hub pavement)
        var surfStrips = new List<List<(Vector3, Vector3, float)>>();
        var markQuads = new List<(Vector3 Ctr, Vector3 Dir,
            Vector3 Side, float Len, float Wid, float Y)>();
        foreach (var g in arms)
        {
            var rows = new List<(Vector3, Vector3, float)>();
            float dist = 0f;
            for (int i = 0; i < g.Pts.Count; i++)
            {
                if (i > 0) dist += g.Pts[i].DistanceTo(g.Pts[i - 1]);
                float t = g.Length > 0.01f ? dist / g.Length : 0f;
                var side = ArmSideAt(g, i);
                var (hl, hr) = MultiArmHalfWidths(c, g, t);
                var p = g.Pts[i] + Vector3.Up * 0.054f;
                rows.Add((p - side * hl, p + side * hr, dist / 10f));
            }
            surfStrips.Add(rows);
            if (c.AutoMarkings)
                AddArmMarkings(c, g, hub, hubR, markQuads);
        }
        Add(StripMesh(surfStrips), surfMat,
            "ConnectionMultiArm_" + c.Id);

        // ---- shared hub pavement: boundary = arm mouths joined by
        // curb-return fillet arcs between adjacent arms.
        var boundary = MultiHubBoundary(c, arms, hub, hubR,
            out var arcSegs);
        Add(FanMesh(hub + Vector3.Up * 0.058f, boundary), surfMat,
            "ConnectionMultiHub_" + c.Id);

        if (c.AutoMarkings)
        {
            // Edge line follows the fillet arcs (continuous around
            // every corner), inset from the pavement boundary.
            foreach (var (a, b) in arcSegs)
            {
                var dir = b - a; dir.Y = 0;
                if (dir.Length() < 0.05f) continue;
                dir = dir.Normalized();
                var ctr = (a + b) / 2f;
                var inward = hub - ctr; inward.Y = 0;
                inward = inward.Length() > 0.01f
                    ? inward.Normalized() : Vector3.Forward;
                markQuads.Add((ctr + inward * 0.3f, dir,
                    new Vector3(-dir.Z, 0, dir.X),
                    a.DistanceTo(b) + 0.05f, 0.16f, hub.Y + 0.082f));
            }
            if (c.CrossingMarkings)
                AddHubGuideMarkings(c, arms, hub, hubR, markQuads);
            Add(QuadMesh(markQuads), paint,
                "ConnectionMarking_Multi_" + c.Id);
        }
        return holder;
    }

    static Vector3 ArmSideAt(ArmGeom g, int i)
    {
        var d = g.Pts[Math.Min(i + 1, g.Pts.Count - 1)] -
                g.Pts[Math.Max(i - 1, 0)];
        d.Y = 0;
        d = d.Length() > 0.001f ? d.Normalized() : Vector3.Forward;
        return new Vector3(-d.Z, 0, d.X);
    }

    // Sample on an arm at a given distance from the hub centre
    // (for zebra/stop/arrow placement on the real centreline).
    (Vector3 Pos, Vector3 Dir, Vector3 Side, float HL, float HR)
        ArmSampleNearHub(RoadConnection c, ArmGeom g, Vector3 hub,
            float distFromHub)
    {
        int best = 0; float bestErr = 1e9f, dist = 0f, bestDist = 0f;
        for (int i = 0; i < g.Pts.Count; i++)
        {
            if (i > 0) dist += g.Pts[i].DistanceTo(g.Pts[i - 1]);
            var d = g.Pts[i] - hub; d.Y = 0;
            float err = Math.Abs(d.Length() - distFromHub);
            if (err < bestErr) { bestErr = err; best = i; bestDist = dist; }
        }
        var dir = g.Pts[Math.Min(best + 1, g.Pts.Count - 1)] -
                  g.Pts[Math.Max(best - 1, 0)];
        dir.Y = 0;
        dir = dir.Length() > 0.001f ? dir.Normalized()
                                    : Vector3.Forward;
        float t = g.Length > 0.01f ? bestDist / g.Length : 0f;
        var (hl, hr) = MultiArmHalfWidths(c, g, t);
        return (g.Pts[best], dir, new Vector3(-dir.Z, 0, dir.X),
                hl, hr);
    }

    void AddArmMarkings(RoadConnection c, ArmGeom g, Vector3 hub,
        float hubR,
        List<(Vector3, Vector3, Vector3, float, float, float)> quads)
    {
        float dist = 0f;
        for (int i = 1; i < g.Pts.Count; i++)
        {
            float seg = g.Pts[i].DistanceTo(g.Pts[i - 1]);
            dist += seg;
            var mid = (g.Pts[i] + g.Pts[i - 1]) / 2f;
            var toHub = mid - hub; toHub.Y = 0;
            float dHub = toHub.Length();
            var dir = g.Pts[i] - g.Pts[i - 1]; dir.Y = 0;
            if (dir.Length() < 0.01f) continue;
            dir = dir.Normalized();
            var side = new Vector3(-dir.Z, 0, dir.X);
            float t = g.Length > 0.01f ? dist / g.Length : 0f;
            var (hl, hr) = MultiArmHalfWidths(c, g, t);
            float y = mid.Y + 0.07f;
            // Edge lines stop at the hub boundary (arc line takes
            // over around the corner).
            if (dHub > hubR * 0.98f)
                foreach (var (sgn, half) in new[] { (-1f, hl),
                             (1f, hr) })
                    quads.Add((mid + side * sgn *
                               Math.Max(0.3f, half - 0.28f),
                        dir, side, seg + 0.05f, 0.16f, y));
            // Dashed centreline stops before zebra/junction.
            float stopAt = c.CrossingMarkings ? hubR + 7f
                                               : hubR + 1f;
            if (dHub > stopAt && dist % 6f < 3f)
                quads.Add((mid, dir, side, seg + 0.05f, 0.18f, y));
        }
        if (!c.CrossingMarkings) return;
        // Zebra + stop line + give-way + arrow on this approach
        // (also where the arm meets a through road).
        var (zp, zd, zs, zhl, zhr) = ArmSampleNearHub(c, g, hub,
            hubR + 2.2f);
        float zy = zp.Y + 0.075f;
        for (float s = -zhl + 0.45f; s < zhr - 0.2f; s += 0.95f)
            quads.Add((zp + zs * s, zd, zs, 2.6f, 0.5f, zy));
        var (sp, sd, ss, shl, shr) = ArmSampleNearHub(c, g, hub,
            hubR + 4.2f);
        quads.Add((sp + ss * (shr - shl) / 2f, sd, ss, 0.5f,
            shl + shr - 0.8f, sp.Y + 0.075f)); // stop line
        var (gp, gd, gs, _, _) = ArmSampleNearHub(c, g, hub,
            hubR + 5.6f);
        for (int i = -1; i <= 1; i++)
            quads.Add((gp + gs * i * 1.6f, gd, gs, 1.0f, 0.9f,
                gp.Y + 0.075f)); // give-way blocks
        var (ap, ad, aSide, ahl, _) = ArmSampleNearHub(c, g, hub,
            hubR + 9f);
        if ((g.P - hub).Length() > hubR + 13f)
        {
            var ac = ap - aSide * ahl * 0.45f; // entry lane (left)
            quads.Add((ac, ad, aSide, 3.2f, 0.45f, ap.Y + 0.075f));
            quads.Add((ac + ad * 2.4f, ad, aSide, 1.5f, 1.6f,
                ap.Y + 0.075f)); // arrow head block
        }
    }

    // Lane-guide dashes: arc guides between adjacent arms +
    // straight guides between opposite arm pairs.
    void AddHubGuideMarkings(RoadConnection c, List<ArmGeom> arms,
        Vector3 hub, float hubR,
        List<(Vector3, Vector3, Vector3, float, float, float)> quads)
    {
        var sorted = arms.OrderBy(g => g.Angle).ToList();
        float guideR = Math.Max(2.2f, hubR * 0.58f);
        float y = hub.Y + 0.082f;
        for (int i = 0; i < sorted.Count; i++)
        {
            var a = sorted[i];
            var b = sorted[(i + 1) % sorted.Count];
            float a0 = a.Angle, a1 = b.Angle;
            while (a1 <= a0) a1 += Mathf.Tau;
            int steps = Math.Max(2,
                (int)((a1 - a0) * guideR / 1.6f));
            for (int sIdx = 0; sIdx < steps; sIdx++)
            {
                if (sIdx % 2 == 1) continue; // dashed
                float ang = a0 + (a1 - a0) * (sIdx + 0.5f) / steps;
                var pos = hub + new Vector3(Mathf.Cos(ang), 0,
                    Mathf.Sin(ang)) * guideR;
                var dir = new Vector3(-Mathf.Sin(ang), 0,
                    Mathf.Cos(ang));
                quads.Add((pos, dir,
                    new Vector3(-dir.Z, 0, dir.X), 1.1f, 0.2f, y));
            }
        }
        // Opposite pairs: straight guide through the hub, offset
        // to the entry lane so opposing guides never overlap.
        for (int i = 0; i < sorted.Count; i++)
            for (int j = i + 1; j < sorted.Count; j++)
            {
                float diff = Math.Abs(Mathf.AngleDifference(
                    sorted[i].Angle, sorted[j].Angle));
                if (Math.Abs(diff - Mathf.Pi) > 0.45f) continue;
                var u = new Vector3(Mathf.Cos(sorted[i].Angle), 0,
                    Mathf.Sin(sorted[i].Angle));
                var side = new Vector3(-u.Z, 0, u.X);
                for (float d = -hubR * 0.8f; d < hubR * 0.8f;
                     d += 2.4f)
                    quads.Add((hub + u * (d + 0.6f) + side * 1.75f,
                        u, side, 1.2f, 0.2f, y));
            }
    }

    // Hub boundary polygon (CCW by angle): each arm mouth chord +
    // curb-return fillet arc to the next arm. Corner radius
    // controls how full/round the fillet arc is.
    List<Vector3> MultiHubBoundary(RoadConnection c,
        List<ArmGeom> arms, Vector3 hub, float hubR,
        out List<(Vector3, Vector3)> arcSegs)
    {
        arcSegs = new List<(Vector3, Vector3)>();
        var sorted = arms.OrderBy(g => g.Angle).ToList();
        var mouths = new List<(Vector3 Right, Vector3 Left,
            float RightAng, float LeftAng)>();
        foreach (var g in sorted)
        {
            var u = g.P - hub; u.Y = 0;
            u = u.Length() > 0.01f ? u.Normalized() : Vector3.Forward;
            var s = new Vector3(-u.Z, 0, u.X); // angle +90deg side
            var (hl, hr) = MultiArmHalfWidths(c, g, 1f);
            // Travel point->hub: left edge sits on +s side.
            Vector3 Mouth(float half, float sgn)
            {
                float h = Math.Min(half, hubR * 0.92f);
                float d = Mathf.Sqrt(Math.Max(0.09f * hubR * hubR,
                    hubR * hubR - h * h));
                var p = hub + u * d + s * sgn * h;
                p.Y = hub.Y + 0.058f;
                return p;
            }
            var right = Mouth(hr, -1f);
            var left = Mouth(hl, 1f);
            mouths.Add((right, left,
                Mathf.Atan2(right.Z - hub.Z, right.X - hub.X),
                Mathf.Atan2(left.Z - hub.Z, left.X - hub.X)));
        }
        float cut = Mathf.Lerp(0.22f, 0.02f,
            Math.Clamp(c.BridgeCornerRadius, 0f, 25f) / 25f);
        var boundary = new List<Vector3>();
        for (int i = 0; i < sorted.Count; i++)
        {
            var m = mouths[i];
            var next = mouths[(i + 1) % sorted.Count];
            boundary.Add(m.Right);
            boundary.Add(m.Left);
            float a0 = m.LeftAng, a1 = next.RightAng;
            while (a1 <= a0) a1 += Mathf.Tau;
            int steps = Math.Max(1, (int)((a1 - a0) / 0.21f));
            var prev = m.Left;
            for (int sIdx = 1; sIdx <= steps; sIdx++)
            {
                float frac = sIdx / (float)steps;
                float ang = a0 + (a1 - a0) * frac;
                float r = hubR * (1f - cut * Mathf.Sin(
                    Mathf.Pi * frac));
                var p = hub + new Vector3(Mathf.Cos(ang), 0,
                    Mathf.Sin(ang)) * r;
                p.Y = hub.Y + 0.058f;
                if (sIdx < steps) boundary.Add(p);
                arcSegs.Add((prev, sIdx < steps ? p : next.Right));
                prev = p;
            }
        }
        return boundary;
    }

    static ArrayMesh FanMesh(Vector3 centre, List<Vector3> boundary)
    {
        if (boundary.Count < 3) return null;
        var verts = new List<Vector3> { centre };
        verts.AddRange(boundary);
        var idx = new List<int>();
        for (int i = 0; i < boundary.Count; i++)
        {
            int cur = 1 + i;
            int nxt = 1 + (i + 1) % boundary.Count;
            idx.AddRange(new[] { 0, cur, nxt });
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] =
            verts.Select(_ => Vector3.Up).ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = verts.Select(v =>
            new Vector2(v.X / 10f, v.Z / 10f)).ToArray();
        arrays[(int)Mesh.ArrayType.Index] = idx.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    static ArrayMesh QuadMesh(
        List<(Vector3 Ctr, Vector3 Dir, Vector3 Side, float Len,
            float Wid, float Y)> quads)
    {
        if (quads.Count == 0) return null;
        var verts = new List<Vector3>();
        var idx = new List<int>();
        foreach (var (ctr, dir, side, len, wid, y) in quads)
        {
            int b0 = verts.Count;
            foreach (var (sd, dd) in new[] { (-1f, -1f), (-1f, 1f),
                         (1f, 1f), (1f, -1f) })
            {
                var v = ctr + side * sd * wid / 2f +
                        dir * dd * len / 2f;
                v.Y = y;
                verts.Add(v);
            }
            idx.AddRange(new[] { b0, b0 + 1, b0 + 2,
                                 b0, b0 + 2, b0 + 3 });
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] =
            verts.Select(_ => Vector3.Up).ToArray();
        arrays[(int)Mesh.ArrayType.Index] = idx.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    void ValidateMultiPoints(
        Action<string, string, string, string, int, string, Vector3?> add)
    {
        foreach (var c in _connections.Where(IsMultiPoint))
        {
            var arms = ResolveMultiArms(c, out var hub);
            if (c.Arms == null || c.Arms.Count < 2 ||
                arms.Count < c.Arms.Count)
            {
                add("Error", "Connection",
                    $"MultiPoint {c.Id}: {(c.Arms?.Count ?? 0)} point, " +
                    $"{arms.Count} resolve hoyeche - road nai ba " +
                    "2 point-er kom (disconnected).",
                    "", -1, c.MainRoad, null);
                continue;
            }
            foreach (var g in arms)
            {
                var m = MultiArmMetric(c, g, hub);
                if (m.Coverage < 0.999f || m.Gap > 0.0005f ||
                    m.ElevDelta > 0.0005f)
                    add("Error", "Connection",
                        $"MultiPoint arm {g.Road.Name} node {g.Idx}: " +
                        $"coverage {m.Coverage:P1}, gap " +
                        $"{m.Gap:0.000}m, elevDelta " +
                        $"{m.ElevDelta:0.000}m (100% / 0.000 uchit).",
                        "road", _roads.IndexOf(g.Road), g.Road.Name,
                        g.P);
            }
        }
    }

    // ---- UI: Ctrl+click points + Connect All + customize panel --
    readonly List<(RoadData Road, int Node)> _multiPoints = new();
    Panel _multiPanel;
    Label _multiInfo;
    OptionButton _multiArmOpt, _multiSideOpt;
    CheckBox _multiMarksChk;
    readonly Dictionary<string, SpinBox> _multiSpins = new();
    readonly Dictionary<string, HSlider> _multiSliders = new();
    RoadConnection _multiConnSel;
    bool _multiUndoPushed, _multiRefreshing;

    bool TryMultiPointPick(Vector2 mouse)
    {
        RoadData bestRoad = null; int bestIdx = -1;
        float bestD = PointPickPx;
        foreach (var road in _roads)
        {
            if (!ItemEditorVisible(SelRoad(road)) || road.Locked)
                continue;
            for (int i = 0; i < road.Nodes.Count; i++)
            {
                float d = ScreenDist(road.Nodes[i] +
                    Vector3.Up * 0.4f, mouse);
                if (d < bestD) { bestD = d; bestRoad = road; bestIdx = i; }
            }
        }
        if (bestRoad == null) return false;
        var hit = _multiPoints.FindIndex(x =>
            x.Road == bestRoad && x.Node == bestIdx);
        if (hit >= 0) _multiPoints.RemoveAt(hit);
        else _multiPoints.Add((bestRoad, bestIdx));
        _selNodeRoad = bestRoad; _selNodeIndex = bestIdx;
        _currentRoad = bestRoad;
        UpdateNodeMarkers();
        RefreshMultiPanel();
        SetStatus($"Multi connect point {_multiPoints.Count} ta: " +
                  string.Join(", ", _multiPoints.Select(x =>
                      $"{x.Road.Name}#{x.Node}")) +
                  " - Ctrl+click aro point, tarpor Connect All.");
        return true;
    }

    void BuildMultiConnectUi(Control root, Panel left)
    {
        if (_connPanel != null)
            MakeButton("Multi Connect", new Vector2(592, 530),
                _connPanel, () => ShowMultiPanel(null),
                "2-3+ road point connect: majhkhane continuous mesh");
        _multiPanel = MakePanel(new Rect2(790, 84, 470, 560));
        _multiPanel.Visible = false;
        root.AddChild(_multiPanel);
        MakeHeader("MULTI CONNECT - 2-3+ point continuous mesh",
            new Vector2(16, 10), _multiPanel);
        MakeButton("Close", new Vector2(386, 8), _multiPanel,
            () => _multiPanel.Visible = false);
        _multiInfo = MakeLabel("", new Vector2(16, 40), _multiPanel,
            12);
        MakeButton("Connect All Points", new Vector2(16, 108),
            _multiPanel, () =>
            {
                var conn = ConnectPoints(
                    new List<(RoadData, int)>(_multiPoints));
                if (conn == null)
                {
                    SetStatus("Age Ctrl+click diye 2+ road point " +
                              "select koro.");
                    return;
                }
                _multiPoints.Clear();
                ShowMultiPanel(conn);
            }, "Selected sob point ek continuous mesh-e connect");
        MakeButton("Clear Points", new Vector2(190, 108), _multiPanel,
            () => { _multiPoints.Clear(); RefreshMultiPanel(); });
        MakeLabel("Arm:", new Vector2(16, 152), _multiPanel);
        _multiArmOpt = new OptionButton
            { Position = new Vector2(70, 148),
              Size = new Vector2(240, 30) };
        _multiArmOpt.ItemSelected += _ => RefreshMultiPanel();
        _multiPanel.AddChild(_multiArmOpt);
        MakeLabel("Side:", new Vector2(322, 152), _multiPanel);
        _multiSideOpt = new OptionButton
            { Position = new Vector2(366, 148),
              Size = new Vector2(90, 30) };
        foreach (var s in new[] { "Both", "LeftOnly", "RightOnly",
                     "None" })
            _multiSideOpt.AddItem(s);
        _multiSideOpt.ItemSelected += _ => ApplyMultiPanel();
        _multiPanel.AddChild(_multiSideOpt);
        void Row(string key, string label, float y, float min,
                 float max, float val)
        {
            MakeLabel(label, new Vector2(16, y), _multiPanel, 13);
            var slider = new HSlider
            {
                MinValue = min, MaxValue = max, Step = 0.1,
                Value = val, Position = new Vector2(170, y),
                Size = new Vector2(170, 24),
            };
            var spin = new SpinBox
            {
                MinValue = min, MaxValue = max, Step = 0.1,
                Value = val, Position = new Vector2(352, y - 3),
                Size = new Vector2(104, 28),
            };
            slider.ValueChanged += v =>
            { spin.Value = v; ApplyMultiPanel(); };
            spin.ValueChanged += v =>
            { slider.Value = v; ApplyMultiPanel(); };
            _multiPanel.AddChild(slider);
            _multiPanel.AddChild(spin);
            _multiSpins[key] = spin;
            _multiSliders[key] = slider;
        }
        Row("LeftFlare", "Arm left flare (m):", 196, 0, 25, 10);
        Row("RightFlare", "Arm right flare (m):", 236, 0, 25, 10);
        Row("LeftWidth", "Arm left width +/-:", 276, -3, 8, 0);
        Row("RightWidth", "Arm right width +/-:", 316, -3, 8, 0);
        Row("HubRadius", "Hub radius (0=auto):", 356, 0, 40, 0);
        Row("Corner", "Corner radius (m):", 396, 0, 25, 10);
        _multiMarksChk = new CheckBox
        {
            Text = "Crossing markings (zebra/stop/guide)",
            Position = new Vector2(16, 436), ButtonPressed = true,
        };
        _multiMarksChk.Toggled += _ => ApplyMultiPanel();
        _multiPanel.AddChild(_multiMarksChk);
        MakeLabel("Ctrl+click road point = select. Prottek arm-er " +
                  "flare/width\n alada customize, hub size slider-e " +
                  "barano/komano jay.",
            new Vector2(16, 472), _multiPanel, 12);
        MakeButton("Reset Arm", new Vector2(16, 512), _multiPanel,
            () =>
            {
                var arm = SelectedMultiArm();
                if (arm == null) return;
                arm.LeftFlare = arm.RightFlare = -1f;
                arm.LeftWidthAdd = arm.RightWidthAdd = 0f;
                arm.SideMode = "Both";
                RefreshMultiPanel();
                RebuildConnections(); MarkDirty();
            });
    }

    MultiArm SelectedMultiArm()
    {
        if (_multiConnSel?.Arms == null || _multiConnSel.Arms.Count == 0)
            return null;
        int i = Math.Clamp(_multiArmOpt.Selected, 0,
            _multiConnSel.Arms.Count - 1);
        return _multiConnSel.Arms[i];
    }

    void ShowMultiPanel(RoadConnection conn)
    {
        _multiConnSel = conn ?? _connections.LastOrDefault(IsMultiPoint);
        _multiUndoPushed = false;
        _multiPanel.Visible = true;
        RefreshMultiPanel();
    }

    void RefreshMultiPanel()
    {
        if (_multiPanel == null) return;
        _multiRefreshing = true;
        string pts = _multiPoints.Count == 0
            ? "Ctrl+click diye road point select koro (2-3+)."
            : $"Selected {_multiPoints.Count} point: " +
              string.Join(", ", _multiPoints.Select(x =>
                  $"{x.Road.Name}#{x.Node}"));
        _multiInfo.Text = pts + (_multiConnSel != null
            ? $"\nCustomize: MultiPoint {_multiConnSel.Id} " +
              $"({_multiConnSel.Arms.Count} arm)"
            : "\nCustomize: age Connect All koro.");
        _multiArmOpt.Clear();
        if (_multiConnSel?.Arms != null)
            for (int i = 0; i < _multiConnSel.Arms.Count; i++)
                _multiArmOpt.AddItem(
                    $"{i + 1}. {_multiConnSel.Arms[i].Road}#" +
                    $"{_multiConnSel.Arms[i].Node}");
        var arm = SelectedMultiArm();
        void Set(string k, float v)
        {
            _multiSpins[k].SetValueNoSignal(v);
            _multiSliders[k].SetValueNoSignal(v);
        }
        if (arm != null && _multiConnSel != null)
        {
            Set("LeftFlare", arm.LeftFlare >= 0 ? arm.LeftFlare
                : _multiConnSel.BridgeCornerRadius);
            Set("RightFlare", arm.RightFlare >= 0 ? arm.RightFlare
                : _multiConnSel.BridgeCornerRadius);
            Set("LeftWidth", arm.LeftWidthAdd);
            Set("RightWidth", arm.RightWidthAdd);
            Set("HubRadius", _multiConnSel.HubRadius);
            Set("Corner", _multiConnSel.BridgeCornerRadius);
            _multiSideOpt.Selected = arm.SideMode switch
            { "LeftOnly" => 1, "RightOnly" => 2, "None" => 3,
              _ => 0 };
            _multiMarksChk.SetPressedNoSignal(
                _multiConnSel.CrossingMarkings);
        }
        _multiRefreshing = false;
    }

    void ApplyMultiPanel()
    {
        if (_multiRefreshing || _multiConnSel == null ||
            _multiPanel == null || !_multiPanel.Visible) return;
        var arm = SelectedMultiArm();
        if (arm == null) return;
        if (!_multiUndoPushed)
        { PushUndo(); _multiUndoPushed = true; }
        arm.LeftFlare = (float)_multiSpins["LeftFlare"].Value;
        arm.RightFlare = (float)_multiSpins["RightFlare"].Value;
        arm.LeftWidthAdd = (float)_multiSpins["LeftWidth"].Value;
        arm.RightWidthAdd = (float)_multiSpins["RightWidth"].Value;
        arm.SideMode = _multiSideOpt.GetItemText(
            Math.Max(0, _multiSideOpt.Selected));
        _multiConnSel.HubRadius =
            (float)_multiSpins["HubRadius"].Value;
        _multiConnSel.BridgeCornerRadius =
            (float)_multiSpins["Corner"].Value;
        _multiConnSel.CrossingMarkings = _multiMarksChk.ButtonPressed;
        RebuildConnections(); MarkDirty();
    }

    // ---- Screenshot demos: N road ends around a centre, all
    // connected by one continuous hub mesh. Blue point markers +
    // yellow hub centre like Md's reference image.
    public void ShowMultiConnectDemo(int count)
    {
        count = Math.Clamp(count, 2, 8);
        ClearDemoScene();
        var points = new List<(RoadData, int)>();
        var markers = new List<(Vector3, Color)>();
        float startAng = count == 3 ? -Mathf.Pi / 2f
            : count == 4 ? 0f : -Mathf.Pi / 2f;
        for (int i = 0; i < count; i++)
        {
            float ang = startAng + i * Mathf.Tau / count;
            var u = new Vector3(Mathf.Cos(ang), 0, Mathf.Sin(ang));
            var road = new RoadData
            {
                Name = $"MultiArm{i + 1}", Width = 7f,
                Surface = "Asphalt", Railing = false,
                TerrainSize = 0, VegetationDensity = 0,
                SidewalkWidth = 0,
            };
            // End point stops short of the centre; the multi
            // mesh fills the middle continuously.
            road.Nodes.Add(u * 62f);
            road.Nodes.Add(u * 30f);
            _roads.Add(road);
            points.Add((road, 1));
            markers.Add((u * 30f, new Color(0.25f, 0.5f, 1f)));
        }
        _currentRoad = _roads[0];
        ConnectPoints(points, pushUndo: false);
        markers.Add((Vector3.Zero, new Color(1f, 0.85f, 0.1f)));
        AddDemoPointMarkers(markers);
        SetViewMode("Realistic", announce: false);
        RebuildRoads();
        _camTarget = Vector3.Zero;
        _camDist = 118f; _camYaw = 0f; _camPitch = -1.32f;
        UpdateCamera();
        SetStatus($"{count}-point connect: majhkhane ONE continuous " +
                  "mesh (hub + arm), zebra/guide marking shoho.");
    }

    public void ShowMultiCustomizeDemo()
    {
        ShowMultiConnectDemo(4);
        var c = _connections.LastOrDefault(IsMultiPoint);
        if (c != null && c.Arms.Count >= 2)
        {
            c.Arms[0].LeftFlare = 20f; c.Arms[0].RightFlare = 3f;
            c.Arms[0].LeftWidthAdd = 2.5f;
            c.Arms[0].RightWidthAdd = -1f;
            c.Arms[1].SideMode = "LeftOnly";
            c.Arms[1].LeftFlare = 18f;
            c.HubRadius = 13f;
            c.BridgeCornerRadius = 16f;
            RebuildRoads();
            ShowMultiPanel(c);
        }
        _camTarget = new Vector3(48, 0, 10);
        _camDist = 140f; _camYaw = 0f; _camPitch = -1.15f;
        UpdateCamera();
        SetStatus("Multi customize: arm flare/width per side + " +
                  "hub radius slider.");
    }
}
