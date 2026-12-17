using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Md's rule: "2 ti Road Point ba Road End Point connect korle
// majhkhane continuous road mesh toiri korte hoy" - when two road
// points/endpoints are connected, a continuous road mesh must be
// generated between them. EndpointBridge connection: cubic Hermite
// ribbon from point A to point B, tangent-aligned with both roads,
// width + elevation interpolated, edge lines + dashed centreline
// continuous across, curb-return flare at a T (middle-node) end.
// Stored in DTO (from/to road+node), undoable via snapshot,
// exported with the other connection meshes.
public partial class Main
{
    bool IsEndpointBridge(RoadConnection c) =>
        c != null && (c.BridgeMesh || c.Type == "EndpointBridge");

    // Outward direction at a node: endpoint = continuing past the
    // end; middle node = along-road tangent (T-junction leg).
    static Vector3 NodeOutDir(RoadData r, int i, out bool isEnd)
    {
        isEnd = i <= 0 || i >= r.Nodes.Count - 1;
        Vector3 d;
        if (r.Nodes.Count < 2) d = Vector3.Forward;
        else if (i <= 0) d = r.Nodes[0] - r.Nodes[1];
        else if (i >= r.Nodes.Count - 1)
            d = r.Nodes[^1] - r.Nodes[^2];
        else d = r.Nodes[i + 1] - r.Nodes[i - 1];
        d.Y = 0;
        return d.Length() > 0.001f ? d.Normalized() : Vector3.Forward;
    }

    bool ResolveBridgeEnds(RoadConnection c,
        out RoadData ra, out int ia, out RoadData rb, out int ib)
    {
        ra = RoadByName(c.FromRoad); rb = RoadByName(c.ToRoad);
        ia = ib = -1;
        if (ra == null || rb == null ||
            ra.Nodes.Count == 0 || rb.Nodes.Count == 0) return false;
        ia = Math.Clamp(c.FromNode, 0, ra.Nodes.Count - 1);
        ib = Math.Clamp(c.ToNode, 0, rb.Nodes.Count - 1);
        return true;
    }

    // Hermite centreline samples A->B. Endpoints are EXACTLY the
    // two node positions (elevation delta 0.000 by construction).
    List<Vector3> BridgeCentreline(RoadConnection c,
        out RoadData ra, out RoadData rb, out bool aEnd, out bool bEnd)
    {
        ra = rb = null; aEnd = bEnd = true;
        var pts = new List<Vector3>();
        if (!ResolveBridgeEnds(c, out ra, out int ia, out rb, out int ib))
            return pts;
        var a = ra.Nodes[ia]; var b = rb.Nodes[ib];
        var dirA = NodeOutDir(ra, ia, out aEnd);
        var dirB = NodeOutDir(rb, ib, out bEnd);
        var ab = b - a; ab.Y = 0;
        float len = Math.Max(0.01f, ab.Length());
        var abDir = ab.Length() > 0.01f ? ab.Normalized() : dirA;
        // Tangent into the bridge at A / arriving at B. Middle-node
        // (T) end: arrive along A->B so the mouth flares into the
        // through road instead of twisting along it.
        var tanA = aEnd ? dirA : abDir;
        var tanB = bEnd ? -dirB : abDir;
        float k = Math.Clamp(len * 0.45f, 2f, 60f);
        var c1 = a + tanA * k; c1.Y = a.Y + (b.Y - a.Y) * 0.25f;
        var c2 = b - tanB * k; c2.Y = a.Y + (b.Y - a.Y) * 0.75f;
        int segs = Math.Clamp((int)(len / 1.5f), 8, 96);
        for (int i = 0; i <= segs; i++)
        {
            float t = i / (float)segs, u = 1f - t;
            pts.Add(u * u * u * a + 3f * u * u * t * c1 +
                    3f * u * t * t * c2 + t * t * t * b);
        }
        return pts;
    }

    // Per-side customize: left = -side, right = +side (travel A->B).
    // SideMode Both/LeftOnly/RightOnly/None gates flare+width-add.
    static bool SideOn(RoadConnection c, bool left) =>
        c.BridgeSideMode switch
        {
            "LeftOnly" => left, "RightOnly" => !left,
            "None" => false, _ => true,
        };
    static float FlareOf(RoadConnection c, bool left) =>
        Math.Clamp((left ? c.LeftFlare : c.RightFlare) >= 0
            ? (left ? c.LeftFlare : c.RightFlare)
            : c.BridgeCornerRadius, 0f, 25f) * 0.45f;

    (float L, float R) BridgeHalfWidths(RoadConnection c,
        RoadData ra, RoadData rb, bool aEnd, bool bEnd, float t)
    {
        float h = Mathf.Lerp(ra.Width, rb.Width, Smooth01(t)) / 2f;
        float env = Math.Min(Smooth01(t / 0.18f),
                             Smooth01((1f - t) / 0.18f));
        float Half(bool left)
        {
            float v = h;
            if (SideOn(c, left))
            {
                v += Math.Clamp(left ? c.LeftWidthAdd
                    : c.RightWidthAdd, -3f, 8f) * env;
                float f = FlareOf(c, left);
                if (!bEnd) v += f * Smooth01((t - 0.5f) / 0.5f);
                if (!aEnd) v += f * Smooth01((0.5f - t) / 0.5f);
            }
            return Math.Max(0.6f, v);
        }
        return (Half(true), Half(false));
    }

    float BridgeWidthAt(RoadConnection c, RoadData ra, RoadData rb,
        bool aEnd, bool bEnd, float t)
    {
        var (l, r) = BridgeHalfWidths(c, ra, rb, aEnd, bEnd, t);
        return l + r;
    }

    // Numeric validator metric: centreline coverage of the gap
    // (sampled polyline spans A..B with no step > 2m) and the
    // elevation delta at both ends vs the node positions.
    (float Coverage, float ElevDelta, float Length) BridgeGapMetric(
        RoadConnection c)
    {
        var pts = BridgeCentreline(c, out _, out _, out _, out _);
        if (pts.Count < 2 || !ResolveBridgeEnds(c, out var ra,
                out int ia, out var rb, out int ib))
            return (0f, 999f, 0f);
        float len = 0f, maxStep = 0f;
        for (int i = 1; i < pts.Count; i++)
        {
            float s = pts[i].DistanceTo(pts[i - 1]);
            len += s; maxStep = Math.Max(maxStep, s);
        }
        float gap = ra.Nodes[ia].DistanceTo(rb.Nodes[ib]);
        float coverage = gap < 0.01f ? 1f
            : Mathf.Clamp(len / gap, 0f, 1f) *
              (maxStep <= 2.01f ? 1f : 2.01f / maxStep);
        float elev = Math.Max(Math.Abs(pts[0].Y - ra.Nodes[ia].Y),
                              Math.Abs(pts[^1].Y - rb.Nodes[ib].Y));
        return (coverage, elev, len);
    }

    RoadConnection ConnectEndpoints(RoadData from, int fromNode,
        RoadData to, int toNode, bool pushUndo = true,
        float cornerRadius = 10f, float leftFlare = -1f,
        float rightFlare = -1f, float leftWidth = 0f,
        float rightWidth = 0f, string sideMode = "Both",
        bool crossingMarkings = true)
    {
        if (from == null || to == null || from.Nodes.Count == 0 ||
            to.Nodes.Count == 0) return null;
        fromNode = Math.Clamp(fromNode, 0, from.Nodes.Count - 1);
        toNode = Math.Clamp(toNode, 0, to.Nodes.Count - 1);
        if (from == to && fromNode == toNode) return null;
        // Replace an identical existing link instead of stacking.
        var dup = _connections.FirstOrDefault(x => IsEndpointBridge(x) &&
            ((x.FromRoad == from.Name && x.FromNode == fromNode &&
              x.ToRoad == to.Name && x.ToNode == toNode) ||
             (x.FromRoad == to.Name && x.FromNode == toNode &&
              x.ToRoad == from.Name && x.ToNode == fromNode)));
        if (dup != null) return dup;
        if (pushUndo) PushUndo();
        var conn = new RoadConnection
        {
            Type = "EndpointBridge", BridgeMesh = true,
            MainRoad = from.Name, ConnectingRoad = to.Name,
            FromRoad = from.Name, FromNode = fromNode,
            ToRoad = to.Name, ToNode = toNode,
            BridgeCornerRadius = Mathf.Clamp(cornerRadius, 0f, 20f),
            LeftFlare = leftFlare, RightFlare = rightFlare,
            LeftWidthAdd = leftWidth, RightWidthAdd = rightWidth,
            BridgeSideMode = sideMode,
            CrossingMarkings = crossingMarkings,
            LaneWidth = 3.5f, AutoMarkings = true,
        };
        _connections.Add(conn);
        RebuildRoads(); // also rebuilds connections
        MarkDirty();
        var m = BridgeGapMetric(conn);
        SetStatus($"Road point connect: {from.Name} node {fromNode} -> " +
                  $"{to.Name} node {toNode}, continuous mesh " +
                  $"{m.Length:0.0}m, coverage {m.Coverage:P0}.");
        return conn;
    }

    Node3D BuildEndpointBridgeHolder(RoadConnection c, bool preview)
    {
        var pts = BridgeCentreline(c, out var ra, out var rb,
            out bool aEnd, out bool bEnd);
        if (pts.Count < 2) return null;
        var holder = new Node3D
        {
            Name = (preview ? "Preview_Connection_" : "Connection_") +
                   "EndpointBridge_" + c.Id,
        };
        float total = 0f;
        var dists = new float[pts.Count];
        for (int i = 1; i < pts.Count; i++)
        {
            total += pts[i].DistanceTo(pts[i - 1]);
            dists[i] = total;
        }
        Vector3 SideAt(int i)
        {
            var d = pts[Math.Min(i + 1, pts.Count - 1)] -
                    pts[Math.Max(i - 1, 0)];
            d.Y = 0;
            d = d.Length() > 0.001f ? d.Normalized() : Vector3.Forward;
            return new Vector3(-d.Z, 0, d.X);
        }
        float TAt(int i) => total > 0.01f ? dists[i] / total : 0f;
        // Asphalt ribbon, flush with road ribbons (0.05 + 4mm so
        // the overlap at the mouths never z-fights; centreline
        // elevation itself is exact at both ends). Built as a
        // vertex strip with up normals exactly like RibbonMesh -
        // MeshAccum quads rendered near-black here (screenshot QA).
        var surfRows = new List<(Vector3 L, Vector3 R, float V)>();
        var edgeRows = new[]
        {
            new List<(Vector3 L, Vector3 R, float V)>(),
            new List<(Vector3 L, Vector3 R, float V)>(),
        };
        var centreSegs = new List<List<(Vector3 L, Vector3 R, float V)>>();
        List<(Vector3 L, Vector3 R, float V)> dash = null;
        for (int i = 0; i < pts.Count; i++)
        {
            float t = TAt(i);
            var side = SideAt(i);
            var (hl, hr) = BridgeHalfWidths(c, ra, rb, aEnd, bEnd, t);
            var p = pts[i] + Vector3.Up * 0.054f;
            surfRows.Add((p - side * hl, p + side * hr, dists[i] / 10f));
            if (!c.AutoMarkings) continue;
            for (int k = 0; k < 2; k++)
            {
                float sgn = k == 0 ? -1f : 1f;
                float e = Math.Max(0.3f, (k == 0 ? hl : hr) - 0.28f);
                var c0 = p + side * sgn * e + Vector3.Up * 0.012f;
                edgeRows[k].Add((c0 - side * 0.08f, c0 + side * 0.08f,
                    dists[i] / 10f));
            }
            bool nearJunction = (!bEnd && t > 0.72f) ||
                                (!aEnd && t < 0.28f);
            bool on = !nearJunction && dists[i] % 6f < 3f;
            if (on)
            {
                dash ??= new List<(Vector3, Vector3, float)>();
                var c0 = p + Vector3.Up * 0.012f;
                dash.Add((c0 - side * 0.09f, c0 + side * 0.09f,
                    dists[i] / 10f));
            }
            else if (dash != null)
            {
                if (dash.Count >= 2) centreSegs.Add(dash);
                dash = null;
            }
        }
        if (dash != null && dash.Count >= 2) centreSegs.Add(dash);
        Material surfMat = preview
            ? new StandardMaterial3D
            {
                AlbedoColor = new Color(0.08f, 0.42f, 1f, 0.55f),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            }
            : BridgeSurfaceMat(ra.Width >= rb.Width ? ra : rb);
        void Add(ArrayMesh mesh, Material mat, string name)
        {
            if (mesh == null) return;
            holder.AddChild(new MeshInstance3D
            {
                Name = name, Mesh = mesh, MaterialOverride = mat,
                CustomAabb = RoadAabb(pts, 30f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            });
        }
        Add(StripMesh(new[] { surfRows }), surfMat,
            "ConnectionBridge_" + c.Id);
        var paint = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.92f, 0.92f, 0.9f),
            Roughness = 0.8f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
        Add(StripMesh(edgeRows), paint,
            "ConnectionMarking_BridgeEdge_" + c.Id);
        Add(StripMesh(centreSegs), paint,
            "ConnectionMarking_BridgeCentre_" + c.Id);
        if (c.AutoMarkings && c.CrossingMarkings && (!aEnd || !bEnd))
            Add(BuildCrossingMarkings(c, pts, ra, rb, aEnd, bEnd),
                paint, "ConnectionMarking_TCrossing_" + c.Id);
        return holder;
    }

    // Asphalt matching the adjoining ribbons. The textured PBR
    // road material renders near-black on MeshAccum geometry
    // (no tangents; screenshot QA), so the bridge uses a plain
    // asphalt-grey material tinted from the wider road instead -
    // same tone as Md's reference image, no black slab.
    Material BridgeSurfaceMat(RoadData road)
    {
        var tint = ParseTint(road.TintHex, new Color(0.92f, 0.92f, 0.92f));
        var baseCol = road.Surface == "Concrete"
            ? new Color(0.42f, 0.42f, 0.41f)
            : new Color(0.24f, 0.24f, 0.25f);
        return new StandardMaterial3D
        {
            AlbedoColor = baseCol * (tint / 0.92f),
            Roughness = 0.95f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
    }

    // Vertex-strip mesh (left/right rows, up normals, road UV
    // contract u 0..1 across, v = distance/10) - same winding as
    // RibbonMesh so lighting matches the adjoining roads.
    static ArrayMesh StripMesh(
        IEnumerable<List<(Vector3 L, Vector3 R, float V)>> strips)
    {
        var verts = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var idx = new List<int>();
        foreach (var rows in strips)
        {
            int baseIdx = verts.Count;
            for (int i = 0; i < rows.Count; i++)
            {
                verts.Add(rows[i].L); verts.Add(rows[i].R);
                normals.Add(Vector3.Up); normals.Add(Vector3.Up);
                uvs.Add(new Vector2(0, rows[i].V));
                uvs.Add(new Vector2(1, rows[i].V));
                if (i > 0)
                {
                    int a = baseIdx + (i - 1) * 2;
                    idx.AddRange(new[]
                        { a, a + 2, a + 1, a + 1, a + 2, a + 3 });
                }
            }
        }
        if (idx.Count == 0) return null;
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = idx.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    // T-crossing markings (Md: beautiful + clearly visible):
    // zebra on all 3 approaches, stop line, give-way triangles,
    // lane-guide dashes through junction, turn arrows. High
    // contrast white, slightly wider than normal paint.
    ArrayMesh BuildCrossingMarkings(RoadConnection c,
        List<Vector3> pts, RoadData ra, RoadData rb,
        bool aEnd, bool bEnd)
    {
        // Junction centre = middle node; approach dir = into it.
        Vector3 centre; Vector3 inDir; RoadData through, branch;
        if (!bEnd && ResolveBridgeEnds(c, out _, out _, out _,
                out int ib))
        {
            centre = rb.Nodes[ib]; through = rb; branch = ra;
            inDir = pts[^1] - pts[^2];
        }
        else if (!aEnd && ResolveBridgeEnds(c, out _, out int ia,
                     out _, out _))
        {
            centre = ra.Nodes[ia]; through = ra; branch = rb;
            inDir = pts[0] - pts[1];
        }
        else return null;
        inDir.Y = 0;
        if (inDir.Length() < 0.01f) return null;
        inDir = inDir.Normalized();
        var tDir = NodeOutDir(through,
            through.Nodes.IndexOf(centre), out _);
        var bSide = new Vector3(-inDir.Z, 0, inDir.X);
        var tSide = new Vector3(-tDir.Z, 0, tDir.X);
        float y = centre.Y + 0.075f;
        var verts = new List<Vector3>(); var idx = new List<int>();
        void Quad(Vector3 ctr, Vector3 dir, Vector3 side,
                  float len, float wid)
        {
            int b0 = verts.Count;
            foreach (var (sd, dd) in new[] { (-1f, -1f), (-1f, 1f),
                         (1f, 1f), (1f, -1f) })
            {
                var v = ctr + side * sd * wid / 2f + dir * dd * len / 2f;
                v.Y = y; verts.Add(v);
            }
            idx.AddRange(new[] { b0, b0 + 1, b0 + 2, b0, b0 + 2, b0 + 3 });
        }
        void Tri(Vector3 apex, Vector3 dir, Vector3 side,
                 float len, float wid)
        {
            int b0 = verts.Count;
            var a = apex; a.Y = y;
            var l = apex - dir * len - side * wid / 2f; l.Y = y;
            var r = apex - dir * len + side * wid / 2f; r.Y = y;
            verts.AddRange(new[] { a, l, r });
            idx.AddRange(new[] { b0, b0 + 1, b0 + 2 });
        }
        // Zebra: stripes parallel to travel, across approach.
        void Zebra(Vector3 ctr, Vector3 dir, Vector3 side, float wid)
        {
            for (float s = -wid / 2f + 0.45f; s < wid / 2f - 0.2f;
                 s += 0.95f)
                Quad(ctr + side * s, dir, side, 2.6f, 0.5f);
        }
        float th = through.Width / 2f, bh = branch.Width / 2f;
        // Branch approach zebra + stop line + give-way + arrows.
        var bz = centre - inDir * (th + 2.0f);
        Zebra(bz, inDir, bSide, branch.Width - 0.6f);
        Quad(centre - inDir * (th + 4.0f), inDir, bSide, 0.5f,
             branch.Width - 0.8f); // stop line
        for (int i = -1; i <= 1; i++)
            Tri(centre - inDir * (th + 5.2f) + bSide * i * 1.6f,
                inDir, bSide, 1.1f, 1.0f); // give-way triangles
        foreach (float off in new[] { -bh / 2f, bh / 2f })
        {
            var ac = centre - inDir * (th + 8.5f) + bSide * off;
            Quad(ac, inDir, bSide, 3.2f, 0.45f);          // shaft
            Tri(ac + inDir * 2.6f, inDir, bSide, 1.6f, 1.7f); // head
        }
        // Through-road zebras both sides of the branch mouth.
        foreach (float sgn in new[] { -1f, 1f })
            Zebra(centre + tDir * sgn * (bh + 3.2f), tDir, tSide,
                  through.Width - 0.6f);
        // Lane-guide dashes: branch lanes curve into through lanes.
        foreach (float sgn in new[] { -1f, 1f })
        {
            var p0 = centre - inDir * (th + 3.4f) +
                     bSide * sgn * bh * 0.5f;
            var p2 = centre + tDir * sgn * (bh + 6.5f) +
                     tSide * (sgn > 0 ? -th * 0.5f : th * 0.5f);
            var p1 = centre + bSide * sgn * bh * 0.5f;
            for (int i = 0; i < 7; i++)
            {
                if (i % 2 == 1) continue;
                float tt = i / 7f, uu = 1f - tt;
                var pos = uu * uu * p0 + 2f * uu * tt * p1 +
                          tt * tt * p2;
                var tan = (2f * uu * (p1 - p0) +
                           2f * tt * (p2 - p1));
                tan.Y = 0;
                if (tan.Length() < 0.01f) continue;
                tan = tan.Normalized();
                Quad(pos, tan, new Vector3(-tan.Z, 0, tan.X),
                     1.1f, 0.22f);
            }
        }
        if (idx.Count == 0) return null;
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

    // ---- Bridge customize panel (per-side, Md) ----
    Panel _bridgePanel; RoadConnection _bridgeSel;
    readonly Dictionary<string, SpinBox> _bridgeSpins = new();
    OptionButton _bridgeSideOpt; CheckBox _bridgeMarksChk;
    bool _bridgeUndoPushed;

    void BuildBridgeCustomizeUi(Control root, Panel left)
    {
        if (_connPanel != null)
            MakeButton("Bridge Customize", new Vector2(430, 530),
                _connPanel, () => ShowBridgeCustomize(null),
                "Endpoint bridge per-side flare/width customize");
        _bridgePanel = MakePanel(new Rect2(790, 84, 470, 430));
        _bridgePanel.Visible = false;
        root.AddChild(_bridgePanel);
        MakeHeader("BRIDGE CUSTOMIZE - per side design",
            new Vector2(16, 10), _bridgePanel);
        MakeButton("Close", new Vector2(386, 8), _bridgePanel,
            () => _bridgePanel.Visible = false);
        MakeLabel("Side mode:", new Vector2(16, 46), _bridgePanel);
        _bridgeSideOpt = new OptionButton
            { Position = new Vector2(120, 42), Size = new Vector2(170, 30) };
        foreach (var s in new[] { "Both", "LeftOnly", "RightOnly", "None" })
            _bridgeSideOpt.AddItem(s);
        _bridgeSideOpt.ItemSelected += _ => ApplyBridgePanel();
        _bridgePanel.AddChild(_bridgeSideOpt);
        void Row(string key, string label, float y, float min,
                 float max, float val)
        {
            MakeLabel(label, new Vector2(16, y), _bridgePanel, 13);
            var slider = new HSlider
            {
                MinValue = min, MaxValue = max, Step = 0.1, Value = val,
                Position = new Vector2(150, y), Size = new Vector2(180, 24),
            };
            var spin = new SpinBox
            {
                MinValue = min, MaxValue = max, Step = 0.1, Value = val,
                Position = new Vector2(342, y - 3),
                Size = new Vector2(104, 28),
            };
            slider.ValueChanged += v =>
            { spin.Value = v; ApplyBridgePanel(); };
            spin.ValueChanged += v =>
            { slider.Value = v; ApplyBridgePanel(); };
            _bridgePanel.AddChild(slider); _bridgePanel.AddChild(spin);
            _bridgeSpins[key] = spin;
            _bridgeSpins[key + "Slider"] = null;
            slider.SetMeta("key", key);
            _bridgeSliders[key] = slider;
        }
        Row("LeftFlare", "Left flare (m):", 92, 0, 25, 10);
        Row("RightFlare", "Right flare (m):", 132, 0, 25, 10);
        Row("LeftWidth", "Left width +/-:", 172, -3, 8, 0);
        Row("RightWidth", "Right width +/-:", 212, -3, 8, 0);
        _bridgeMarksChk = new CheckBox
        {
            Text = "T-crossing markings (zebra/stop/arrows)",
            Position = new Vector2(16, 256), ButtonPressed = true,
        };
        _bridgeMarksChk.Toggled += _ => ApplyBridgePanel();
        _bridgePanel.AddChild(_bridgeMarksChk);
        MakeLabel("LeftOnly/RightOnly = ek side design, onno side " +
                  "normal.\nWidth +/- diye side barano/komano jay.",
            new Vector2(16, 296), _bridgePanel, 12);
        MakeButton("Reset Sides", new Vector2(16, 352), _bridgePanel,
            () =>
            {
                if (_bridgeSel == null) return;
                _bridgeSel.LeftFlare = _bridgeSel.RightFlare = -1f;
                _bridgeSel.LeftWidthAdd = _bridgeSel.RightWidthAdd = 0f;
                _bridgeSel.BridgeSideMode = "Both";
                ShowBridgeCustomize(_bridgeSel);
                RebuildConnections(); MarkDirty();
            });
    }
    readonly Dictionary<string, HSlider> _bridgeSliders = new();

    void ShowBridgeCustomize(RoadConnection conn)
    {
        _bridgeSel = conn ?? _connections.LastOrDefault(IsEndpointBridge);
        if (_bridgeSel == null)
        { SetStatus("Age road point connect koro, tarpor customize."); return; }
        _bridgeUndoPushed = false;
        var c = _bridgeSel;
        void Set(string k, float v)
        {
            _bridgeSpins[k].SetValueNoSignal(v);
            _bridgeSliders[k].SetValueNoSignal(v);
        }
        Set("LeftFlare", c.LeftFlare >= 0 ? c.LeftFlare
            : c.BridgeCornerRadius);
        Set("RightFlare", c.RightFlare >= 0 ? c.RightFlare
            : c.BridgeCornerRadius);
        Set("LeftWidth", c.LeftWidthAdd);
        Set("RightWidth", c.RightWidthAdd);
        _bridgeSideOpt.Selected = c.BridgeSideMode switch
        { "LeftOnly" => 1, "RightOnly" => 2, "None" => 3, _ => 0 };
        _bridgeMarksChk.SetPressedNoSignal(c.CrossingMarkings);
        _bridgePanel.Visible = true;
    }

    void ApplyBridgePanel()
    {
        if (_bridgeSel == null || _bridgePanel == null ||
            !_bridgePanel.Visible) return;
        if (!_bridgeUndoPushed) { PushUndo(); _bridgeUndoPushed = true; }
        var c = _bridgeSel;
        c.LeftFlare = (float)_bridgeSpins["LeftFlare"].Value;
        c.RightFlare = (float)_bridgeSpins["RightFlare"].Value;
        c.LeftWidthAdd = (float)_bridgeSpins["LeftWidth"].Value;
        c.RightWidthAdd = (float)_bridgeSpins["RightWidth"].Value;
        c.BridgeSideMode = _bridgeSideOpt.GetItemText(
            Math.Max(0, _bridgeSideOpt.Selected));
        c.CrossingMarkings = _bridgeMarksChk.ButtonPressed;
        RebuildConnections(); MarkDirty();
    }

    void ValidateEndpointBridges(
        Action<string, string, string, string, int, string, Vector3?> add)
    {
        foreach (var c in _connections.Where(IsEndpointBridge))
        {
            if (!ResolveBridgeEnds(c, out var ra, out int ia,
                    out var rb, out int ib))
            {
                add("Error", "Connection",
                    $"EndpointBridge {c.Id}: road '{c.FromRoad}' ba " +
                    $"'{c.ToRoad}' map-e nai (disconnected reference).",
                    "", -1, c.FromRoad, null);
                continue;
            }
            var m = BridgeGapMetric(c);
            if (m.Coverage < 0.999f)
                add("Error", "Connection",
                    $"EndpointBridge {ra.Name} node {ia} -> {rb.Name} " +
                    $"node {ib}: gap coverage {m.Coverage:P1} (<100%) - " +
                    "continuous mesh gap puron kore nai.",
                    "road", _roads.IndexOf(ra), ra.Name, ra.Nodes[ia]);
            if (m.ElevDelta > 0.0005f)
                add("Error", "Connection",
                    $"EndpointBridge {ra.Name} -> {rb.Name}: elevation " +
                    $"delta {m.ElevDelta:0.000}m (0.000 howa uchit).",
                    "road", _roads.IndexOf(ra), ra.Name, ra.Nodes[ia]);
        }
    }

    // Screenshot demo (Md image): straight main road + T branch
    // whose endpoint stops short of the main centre node; the
    // endpoint connect fills the gap with one continuous mesh.
    // Blue endpoint markers + yellow centre like the reference.
    public void ShowEndpointTJunctionDemo(bool angled = false)
    {
        ClearDemoScene();
        var main = new RoadData { Name = "TMain", Width = 7f,
            Surface = "Asphalt", Railing = false, TerrainSize = 0,
            VegetationDensity = 0, SidewalkWidth = 0 };
        main.Nodes.AddRange(new[]
        {
            new Vector3(-55, 0, 0), new Vector3(0, 0, 0),
            new Vector3(55, 0, 0),
        });
        var branch = new RoadData { Name = "TBranch", Width = 7f,
            Surface = "Asphalt", Railing = false, TerrainSize = 0,
            VegetationDensity = 0, SidewalkWidth = 0 };
        branch.Nodes.AddRange(new[]
        {
            new Vector3(0, 0, -55), new Vector3(0, 0, -14),
        });
        _roads.Add(main); _roads.Add(branch);
        _currentRoad = main;
        ConnectEndpoints(branch, 1, main, 1, pushUndo: false);
        AddDemoPointMarkers(new[]
        {
            (new Vector3(-55, 0, 0), new Color(0.25f, 0.5f, 1f)),
            (new Vector3(55, 0, 0), new Color(0.25f, 0.5f, 1f)),
            (new Vector3(0, 0, -55), new Color(0.25f, 0.5f, 1f)),
            (new Vector3(-14, 0, 0), new Color(0.25f, 0.5f, 1f)),
            (new Vector3(14, 0, 0), new Color(0.25f, 0.5f, 1f)),
            (new Vector3(0, 0, -14), new Color(0.25f, 0.5f, 1f)),
            (new Vector3(0, 0, 0), new Color(1f, 0.85f, 0.1f)),
        });
        SetViewMode("Realistic", announce: false);
        RebuildRoads();
        _camTarget = new Vector3(0, 0, -8);
        _camDist = 95f;
        _camYaw = angled ? 0.6f : 0f;
        _camPitch = angled ? -0.95f : -1.35f;
        UpdateCamera();
        SetStatus("T-junction: endpoint connect = continuous mesh, " +
                  "dashed centreline + rounded corner.");
    }

    public void ShowBridgeCustomizeDemo()
    {
        ShowEndpointTJunctionDemo(false);
        var c = _connections.LastOrDefault(IsEndpointBridge);
        if (c != null)
        {
            c.LeftFlare = 18f; c.RightFlare = 4f;
            c.LeftWidthAdd = 2.5f; c.RightWidthAdd = -1f;
            c.BridgeSideMode = "Both"; c.CrossingMarkings = true;
            RebuildRoads();
            ShowBridgeCustomize(c);
        }
        _camTarget = new Vector3(-38, 0, -8);
        _camDist = 115f; _camYaw = 0.35f; _camPitch = -1.05f;
        UpdateCamera();
        SetStatus("Bridge customize: left flare 18 + width +2.5, " +
                  "right flare 4 - asymmetric per-side design.");
    }

    // Screenshot demo: two separate roads, ends apart + different
    // widths/elevations, connected end-to-end by bridge mesh.
    public void ShowEndpointBridgeDemo()
    {
        ClearDemoScene();
        var a = new RoadData { Name = "BridgeA", Width = 14f,
            Surface = "Asphalt", Railing = false, TerrainSize = 0,
            VegetationDensity = 0, SidewalkWidth = 0 };
        a.Nodes.AddRange(new[]
        {
            new Vector3(-70, 0, 25), new Vector3(-38, 0, 8),
            new Vector3(-16, 0, 0),
        });
        var b = new RoadData { Name = "BridgeB", Width = 7f,
            Surface = "Asphalt", Railing = false, TerrainSize = 0,
            VegetationDensity = 0, SidewalkWidth = 0 };
        b.Nodes.AddRange(new[]
        {
            new Vector3(18, 2.5f, -6), new Vector3(44, 2.5f, -14),
            new Vector3(72, 2.5f, -10),
        });
        _roads.Add(a); _roads.Add(b);
        _currentRoad = a;
        ConnectEndpoints(a, 2, b, 0, pushUndo: false);
        AddDemoPointMarkers(new[]
        {
            (new Vector3(-16, 0, 0), new Color(0.25f, 0.5f, 1f)),
            (new Vector3(18, 2.5f, -6), new Color(0.25f, 0.5f, 1f)),
        });
        SetViewMode("Realistic", announce: false);
        RebuildRoads();
        _camTarget = new Vector3(0, 0, 0);
        _camDist = 105f; _camYaw = 0.5f; _camPitch = -0.85f;
        UpdateCamera();
        SetStatus("End-to-end connect: width 14->7 + elevation " +
                  "interpolated continuous mesh.");
    }

    void ClearDemoScene()
    {
        _roads.Clear(); _connections.Clear(); _prefabs.Clear();
        _patches.Clear(); _placedAssets.Clear(); _signs.Clear();
        _triggers.Clear(); _waters.Clear(); _crossings.Clear();
        _vegAreas.Clear(); _terrains.Clear();
        foreach (var root in new[] { _objectsRoot, _assetsRoot,
                     _signsRoot, _triggersRoot, _watersRoot,
                     _crossingsRoot, _terrainsRoot })
            if (root != null)
                foreach (var c in root.GetChildren())
                { root.RemoveChild(c); c.Free(); }
        RebuildPatches(); RebuildPrefabs(); RebuildTerrains();
    }

    void AddDemoPointMarkers(
        IEnumerable<(Vector3 Pos, Color Col)> markers)
    {
        foreach (var (pos, col) in markers)
            _objectsRoot.AddChild(new MeshInstance3D
            {
                Name = "EditorMarker",
                Mesh = new SphereMesh { Radius = 1.1f, Height = 2.2f,
                    RadialSegments = 20, Rings = 10 },
                MaterialOverride = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    AlbedoColor = col, NoDepthTest = true,
                },
                Position = pos + Vector3.Up * 0.8f,
            });
    }
}
