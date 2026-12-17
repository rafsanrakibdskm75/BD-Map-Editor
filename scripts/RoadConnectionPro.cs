using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// v2.17.0 Road Connection & Interchange System (v2.17.0, no
// version change). Third system beside Road Type and Lane Type:
// connections (merge/diverge/accel/decel/ramps/lane add-drop/slip/
// collector-distributor/flyover/underpass/T/Y/cross) are separate
// editable data referencing roads by name, persisted in the .bdmap
// DTO, undoable via snapshot. Geometry is generated from the existing
// spline frames (RoadFrames) - no second road generator. Interchange
// presets generate editable roads + bridges + ramps + connections.
public partial class Main
{
    public class RoadConnection
    {
        public string Id = Guid.NewGuid().ToString("N")[..8];
        public string Type = "Acceleration";
        public string MainRoad = "";
        public string ConnectingRoad = "";
        public string Side = "Right"; // Left/Right (main road travel dir)
        public float StartDistance = 40f; // along main road (m)
        public float LaneLength = 90f;    // parallel lane length (m)
        public float TaperLength = 45f;   // entry/exit taper (m)
        public float MergeAngle = 4f;     // degrees, metadata/preview
        public float LateralOffset = 0f;  // extra gap from main edge (m)
        public float LaneWidth = 3.5f;
        public float GoreWidth = 1.6f;   // neutral gore strip width
        public float GoreLength = 0f;    // 0 = taper length
        // Lane alignment config (0 = auto / legacy behaviour)
        public int MainLaneCount = 0;    // 0 = from main road lanes
        public int RampLaneCount = 1;
        public int MergeTargetLane = 0;  // 0 = new lane beside edge,
                                         // 1 = outermost existing lane...
        public float AccelLaneWidth = 0f; // 0 = LaneWidth x ramp lanes
        public float ShoulderWidth = 0f;  // outer shoulder strip (m)
        public float MergeStart = 0f;     // 0 = StartDistance
        public float MergeEnd = 0f;       // 0 = StartDistance+Total
        // Ramp Connect tool (reference UI): ramp geometry + gore
        // chevron config. Defaults = old .bdmap behaviour.
        public string ConnectKind = "";   // Entrance/Exit/Auxiliary/...
        public string PresetName = "";
        public float RampWidth = 7f;
        public float RampRadius = 120f;
        public float EntryCurveLength = 150f;
        public float ExitCurveLength = 150f;
        public float RampGradient = 2.5f;    // %
        public float RampElevation = 0f;     // m at ramp far end
        public float Superelevation = 6f;    // % -> ramp banking
        public float SidewalkWidth = 0f;
        public bool AccelEnabled = true;
        public float AccelOffset = 0f;       // extra lateral offset
        public float ParallelDistance = 0f;  // 0 = LaneLength
        public bool GoreEnabled = true;
        public float ChevronAngle = 45f;     // deg from road direction
        public float ChevronSpacing = 6f;    // m along gore
        public float ChevronWidth = 0.45f;   // stripe width (m)
        public bool AutoMarkings = true; // false = user adds own marks
        // EndpointBridge: two road points connected -> continuous
        // mesh between them (EndpointConnect.cs). Defaults = off.
        public bool BridgeMesh = false;
        public string FromRoad = "", ToRoad = "";
        public int FromNode = -1, ToNode = -1;
        public float BridgeCornerRadius = 10f;
        // Per-side customize (Md): -1 flare = use BridgeCornerRadius.
        public float LeftFlare = -1f, RightFlare = -1f;
        public float LeftWidthAdd = 0f, RightWidthAdd = 0f;
        public string BridgeSideMode = "Both"; // Both/LeftOnly/RightOnly/None
        public bool CrossingMarkings = true;
        // MultiPoint: 2-3+ road points -> ONE continuous mesh in
        // the middle (shared hub pavement + arm bridges,
        // MultiConnect.cs). Defaults = off / auto hub.
        public bool MultiMesh = false;
        public float HubRadius = 0f; // 0 = auto from arm widths
        public List<MultiArm> Arms = new();
        public RoadConnection Clone()
        {
            var c = (RoadConnection)MemberwiseClone();
            c.Arms = Arms?.Select(a => a.Clone()).ToList()
                     ?? new List<MultiArm>();
            return c;
        }
        // total footprint along main road
        public float TotalLength => LaneLength + 2f * TaperLength;
        public float MergePoint => StartDistance + TotalLength;
    }

    // One arm of a MultiPoint connection: a road point plus its
    // per-side customize (flare/width/side mode, Md).
    public class MultiArm
    {
        public string Road = "";
        public int Node = -1;
        public float LeftFlare = -1f, RightFlare = -1f; // -1 = corner
        public float LeftWidthAdd = 0f, RightWidthAdd = 0f;
        public string SideMode = "Both"; // Both/LeftOnly/RightOnly/None
        public MultiArm Clone() => (MultiArm)MemberwiseClone();
    }

    public static readonly string[] ConnectionTypes =
    {
        "Merge", "Diverge", "Acceleration", "Deceleration",
        "EntryRamp", "ExitRamp", "LaneAdd", "LaneDrop", "SlipRoad",
        "CollectorDistributor", "Flyover", "Underpass",
        "TJunction", "YJunction", "Cross", "EndpointBridge",
        "MultiPoint",
    };

    public static readonly string[] InterchangeTypes =
    {
        "Diamond", "Trumpet", "Cloverleaf", "PartialCloverleaf",
        "Directional", "Stack",
    };

    readonly List<RoadConnection> _connections = new();
    Node3D _connectionsRoot;
    RoadConnection _previewConnection;

    RoadData RoadByName(string name) => _roads.FirstOrDefault(r =>
        string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));

    static bool IsAccelType(string t) => t is "Acceleration" or "Merge"
        or "EntryRamp" or "LaneAdd";
    static bool IsDecelType(string t) => t is "Deceleration" or "Diverge"
        or "ExitRamp" or "LaneDrop";

    // Lane width profile along the connection (d from StartDistance):
    // entry taper 0->full, parallel full, exit taper full->0 (merge).
    // LaneAdd: grows and stays; LaneDrop: full then tapers away.
    static float ConnWidthAt(RoadConnection c, float d)
    {
        float taper = Math.Max(1f, c.TaperLength);
        float w = EffectiveLaneWidth(c);
        if (c.Type == "LaneAdd")
            return w * Mathf.Clamp(d / taper, 0f, 1f);
        if (c.Type == "LaneDrop")
            return w * Mathf.Clamp(1f - (d - c.LaneLength) / taper, 0f, 1f);
        if (d < taper) return w * Smooth01(d / taper);
        if (d < taper + c.LaneLength) return w;
        return w * (1f - Smooth01((d - taper - c.LaneLength) / taper));
    }

    static float Smooth01(float t)
    {
        t = Mathf.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    // Effective parallel-lane width from lane alignment config.
    static float EffectiveLaneWidth(RoadConnection c) =>
        c.AccelLaneWidth > 0f ? Mathf.Clamp(c.AccelLaneWidth, 1.5f, 14f)
        : c.LaneWidth * Math.Max(1, c.RampLaneCount);

    float EffectiveMainLanes(RoadConnection c, RoadData main) =>
        c.MainLaneCount > 0 ? c.MainLaneCount
        : Math.Max(1, main.Lanes?.Count(l => l.Enabled)
                      ?? Math.Max(1, main.LaneCount));

    // Inner boundary offset (signed): accel lane inner edge aligns to
    // the merge target lane boundary. Target 0 = main road edge;
    // target N steps N lane widths in from that edge.
    float ConnInnerBase(RoadConnection c, RoadData main, float side,
        float gap)
    {
        float halfW = main.Width / 2f;
        float inward = Math.Max(0, c.MergeTargetLane) * c.LaneWidth;
        return side * Math.Max(halfW - c.LaneWidth,
                               halfW + gap - inward);
    }

    static float ConnStart(RoadConnection c) =>
        c.MergeStart > 0f ? c.MergeStart : c.StartDistance;
    static float ConnEnd(RoadConnection c) =>
        c.MergeEnd > ConnStart(c) ? c.MergeEnd
                                  : ConnStart(c) + c.TotalLength;

    void EnsureConnectionsRoot()
    {
        if (_connectionsRoot != null && IsInstanceValid(_connectionsRoot))
            return;
        _connectionsRoot = new Node3D { Name = "Connections" };
        AddChild(_connectionsRoot);
    }

    void RebuildConnections()
    {
        EnsureConnectionsRoot();
        foreach (var c in _connectionsRoot.GetChildren())
        { _connectionsRoot.RemoveChild(c); c.Free(); }
        foreach (var conn in _connections)
        {
            var h = BuildConnectionHolder(conn, false);
            if (h != null) _connectionsRoot.AddChild(h);
        }
        if (_previewConnection != null)
        {
            var h = BuildConnectionHolder(_previewConnection, true);
            if (h != null) _connectionsRoot.AddChild(h);
        }
        ApplyConnectionVisibility();
    }

    // Ramp Connect show/hide toggles (editor only, data untouched)
    bool _showConnMarkings = true, _showLaneBounds = true,
         _showGore = true, _showAccelLane = true;
    void ApplyConnectionVisibility()
    {
        if (_connectionsRoot == null) return;
        void Walk(Node n)
        {
            string nm = n.Name.ToString();
            if (n is Node3D n3)
            {
                if (nm.Contains("ConnectionMarking") ||
                    nm.Contains("ConnectionArrows") ||
                    nm.Contains("ConnectionYield"))
                    n3.Visible = _showConnMarkings && _showLaneBounds;
                else if (nm.Contains("ConnectionGore"))
                    n3.Visible = _showGore;
                else if (nm.Contains("ConnectionLane"))
                    n3.Visible = _showAccelLane;
            }
            foreach (var c in n.GetChildren()) Walk(c);
        }
        Walk(_connectionsRoot);
    }

    // ------------------------------------------------------------ create
    RoadConnection CreateConnection(string type, string mainRoad,
        string connectingRoad, string side, float start, float laneLen,
        float taper, float laneWidth, float lateral = 0f,
        bool pushUndo = true, int mainLaneCount = 0,
        int rampLaneCount = 1, int mergeTargetLane = 0,
        float accelLaneWidth = 0f, float shoulderWidth = 0f,
        float mergeStart = 0f, float mergeEnd = 0f)
    {
        if (!ConnectionTypes.Contains(type)) return null;
        var main = RoadByName(mainRoad);
        if (main == null) return null;
        if (pushUndo) PushUndo();
        var conn = new RoadConnection
        {
            Type = type, MainRoad = main.Name,
            ConnectingRoad = connectingRoad ?? "",
            Side = side == "Left" ? "Left" : "Right",
            StartDistance = Math.Max(0f, start),
            LaneLength = Mathf.Clamp(laneLen, 5f, 2000f),
            TaperLength = Mathf.Clamp(taper, 5f, 1000f),
            LaneWidth = Mathf.Clamp(laneWidth, 1.5f, 7f),
            LateralOffset = Mathf.Clamp(lateral, 0f, 30f),
            MainLaneCount = Mathf.Clamp(mainLaneCount, 0, 12),
            RampLaneCount = Mathf.Clamp(rampLaneCount, 1, 6),
            MergeTargetLane = Mathf.Clamp(mergeTargetLane, 0, 11),
            AccelLaneWidth = Mathf.Clamp(accelLaneWidth, 0f, 14f),
            ShoulderWidth = Mathf.Clamp(shoulderWidth, 0f, 6f),
            MergeStart = Math.Max(0f, mergeStart),
            MergeEnd = Math.Max(0f, mergeEnd),
        };
        _connections.Add(conn);
        if (type is "LaneAdd" or "LaneDrop")
            ApplyLaneAddDrop(main, conn);
        if (type is "Flyover" or "Underpass")
            ApplyGradeSeparation(conn);
        RebuildRoads();
        RebuildConnections();
        MarkDirty();
        SetStatus($"Connection {type}: {conn.MainRoad} " +
                  $"({conn.Side}, start {conn.StartDistance:0}m, " +
                  $"lane {conn.LaneLength:0}m, taper {conn.TaperLength:0}m).");
        return conn;
    }

    bool DisconnectConnection(string id, bool pushUndo = true)
    {
        var conn = _connections.FirstOrDefault(c => c.Id == id);
        if (conn == null) return false;
        if (pushUndo) PushUndo();
        _connections.Remove(conn);
        RebuildConnections();
        MarkDirty();
        SetStatus($"Connection {conn.Type} on {conn.MainRoad} removed " +
                  "(roads themselves untouched).");
        return true;
    }

    // Lane add/drop: widen/narrow the main ribbon via node width
    // scales so geometry transitions gradually (no abrupt end).
    void ApplyLaneAddDrop(RoadData road, RoadConnection conn)
    {
        int n = road.Nodes.Count;
        if (n < 2) return;
        var pts = SampleSpline(road.Nodes);
        float total = RoadLength(road);
        // distance of each node along spline (approx by polyline)
        var nodeDist = new float[n];
        for (int i = 1; i < n; i++)
            nodeDist[i] = nodeDist[i - 1] +
                road.Nodes[i].DistanceTo(road.Nodes[i - 1]);
        float polyTotal = Math.Max(1f, nodeDist[n - 1]);
        float extra = conn.LaneWidth / Math.Max(1f, road.Width);
        var scales = road.NodeWidthScales != null &&
                     road.NodeWidthScales.Length == n
            ? road.NodeWidthScales.ToArray() : Enumerable.Repeat(1f, n).ToArray();
        for (int i = 0; i < n; i++)
        {
            float d = nodeDist[i] / polyTotal * total;
            float f = ConnWidthAt(conn, d - conn.StartDistance)
                      / Math.Max(0.1f, conn.LaneWidth);
            scales[i] = 1f + extra * Mathf.Clamp(f, 0f, 1f);
        }
        road.NodeWidthScales = scales;
    }

    // Flyover/underpass: raise/lower the connecting road smoothly
    // where it crosses the main road; flyover becomes a bridge.
    void ApplyGradeSeparation(RoadConnection conn)
    {
        var main = RoadByName(conn.MainRoad);
        var cross = RoadByName(conn.ConnectingRoad);
        if (main == null || cross == null || cross.Nodes.Count < 2) return;
        var mainPts = SampleSpline(main.Nodes);
        // closest approach point on connecting road
        int bestNode = 0; float bestD = float.MaxValue;
        for (int i = 0; i < cross.Nodes.Count; i++)
            foreach (var p in mainPts)
            {
                float d = cross.Nodes[i].DistanceSquaredTo(p);
                if (d < bestD) { bestD = d; bestNode = i; }
            }
        float lift = conn.Type == "Flyover" ? 6.5f : -4.8f;
        float radius = Math.Max(30f, conn.LaneLength * 0.6f);
        var centre = cross.Nodes[bestNode];
        for (int i = 0; i < cross.Nodes.Count; i++)
        {
            float d = new Vector2(cross.Nodes[i].X - centre.X,
                                  cross.Nodes[i].Z - centre.Z).Length();
            float f = Smooth01(1f - d / radius);
            var node = cross.Nodes[i];
            node.Y += lift * f;
            cross.Nodes[i] = node;
        }
        if (conn.Type == "Flyover")
        {
            cross.Bridge = true;
            cross.BridgeHeight = 6.5f;
            if (string.IsNullOrEmpty(cross.RoadClass))
                cross.RoadClass = "Flyover";
        }
        else if (string.IsNullOrEmpty(cross.RoadClass))
            cross.RoadClass = "Tunnel";
    }

    // ------------------------------------------------------------ geometry
    Node3D BuildConnectionHolder(RoadConnection conn, bool preview)
    {
        if (IsMultiPoint(conn))
            return BuildMultiPointHolder(conn, preview);
        if (IsEndpointBridge(conn))
            return BuildEndpointBridgeHolder(conn, preview);
        var main = RoadByName(conn.MainRoad);
        if (main == null || main.Nodes.Count < 2) return null;
        var holder = new Node3D
        {
            Name = (preview ? "Preview_Connection_" : "Connection_") +
                   conn.Type + "_" + conn.Id,
        };
        var frames = RoadFrames(main, SampleSpline(main.Nodes), 1.5f);
        if (frames.Count < 2) return holder;
        float roadLen = frames[^1].Dist;
        float side = conn.Side == "Left" ? -1f : 1f;
        float halfW = main.Width / 2f;

        Material surfMat = preview
            ? new StandardMaterial3D
            {
                AlbedoColor = new Color(0.08f, 0.42f, 1f, 0.55f),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            }
            : RoadSurfaceMat(main);
        var paintWhite = MarkingMat(new MarkingEntry { Color = "White" });
        var paintYellow = MarkingMat(new MarkingEntry { Color = "Yellow" });
        var concrete = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.52f, 0.53f, 0.52f), Roughness = 0.92f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };

        void AddMesh(MeshAccum acc, Material mat, string name)
        {
            var mesh = acc.Build();
            if (mesh == null) return;
            holder.AddChild(new MeshInstance3D
            {
                Name = name, Mesh = mesh, MaterialOverride = mat,
                CustomAabb = RoadAabb(frames.Select(f => f.Pos).ToList(), 60f),
            });
        }

        if (conn.Type is "TJunction" or "YJunction" or "Cross")
        {
            BuildJunctionConnection(holder, conn, main, frames, side,
                surfMat, paintWhite, AddMesh);
            return holder;
        }
        if (conn.Type is "Flyover" or "Underpass")
        {
            BuildGradeConnection(holder, conn, main, concrete, AddMesh);
            return holder;
        }

        // ---- parallel lane family (accel/decel/merge/diverge/ramps/
        // lane add-drop/slip/collector-distributor)
        bool slip = conn.Type is "SlipRoad" or "CollectorDistributor";
        float gap = slip
            ? Math.Max(2.5f, conn.LateralOffset)
            : conn.LateralOffset;
        float laneW = conn.Type == "CollectorDistributor"
            ? EffectiveLaneWidth(conn) * 2f
            : EffectiveLaneWidth(conn);
        float start = Mathf.Clamp(ConnStart(conn), 0f,
            Math.Max(0f, roadLen - 5f));
        float end = Math.Min(roadLen, ConnEnd(conn));
        if (end <= start + 5f) end = Math.Min(roadLen,
            start + conn.TotalLength);
        // width profile is defined over TotalLength; scale it onto
        // the merge start/end footprint when those are configured
        float profileScale = conn.TotalLength /
            Math.Max(5f, end - start);

        float WidthAt(float d)
        {
            float local = d - start;
            if (slip)
            {
                float t = conn.TaperLength;
                float f = Math.Min(Smooth01(local / t),
                    Smooth01((end - d) / t));
                return laneW * f;
            }
            return ConnWidthAt(conn, local * profileScale) *
                   (conn.Type == "CollectorDistributor" ? 2f : 1f);
        }
        bool unified = conn.ConnectKind != "";
        float innerBase = unified && !slip
            ? side * (halfW + gap + conn.AccelOffset)
            : ConnInnerBase(conn, main, side, gap);
        float InnerOff(float d) => slip
            ? side * (halfW + gap * Smooth01(Math.Min(
                (d - start) / conn.TaperLength,
                (end - d) / conn.TaperLength)))
            : innerBase;
        // Unified ramp merge: total paved width = gore neutral area
        // + driving lane, so the gore triangle can grow to its full
        // configured width (reference photo) while the driving lane
        // tapers into the main road - one continuous surface.
        float GoreAtRaw(float d) => slip || !conn.GoreEnabled ? 0f
            : GoreStripWidth(conn, (d - start) * profileScale);
        // Per-side customize (same fields as EndpointBridge):
        // outer side width +/- + flare near merge end; gore side
        // flare scales gore strip. SideMode gates each side.
        bool outerLeft = side < 0;
        float SideExtra(float d)
        {
            if (!SideOn(conn, outerLeft)) return 0f;
            float tt = Mathf.Clamp((d - start) /
                Math.Max(1f, end - start), 0f, 1f);
            float env = Math.Min(Smooth01(tt / 0.2f),
                                 Smooth01((1f - tt) / 0.2f));
            return Math.Clamp(outerLeft ? conn.LeftWidthAdd
                    : conn.RightWidthAdd, -3f, 8f) * env
                + FlareOf(conn, outerLeft) * 0.5f *
                  Smooth01((tt - 0.6f) / 0.4f)
                  * ((conn.LeftFlare >= 0 || conn.RightFlare >= 0)
                      ? 1f : 0f);
        }
        float OuterOff(float d) => InnerOff(d) + side *
            (WidthAt(d) + (unified ? GoreAtRaw(d) : 0f)
             + SideExtra(d));

        var surf = new MeshAccum();
        var paint = new MeshAccum();
        var gore = new MeshAccum();
        var goreSurf = new MeshAccum();
        var shoulder = new MeshAccum();
        float step = 1.5f;
        // Gore strip split out of the taper surface (accel entry /
        // decel exit): paved neutral area, no overlap with lane.
        float GoreAt(float d) => unified ? GoreAtRaw(d)
            : Math.Min(GoreAtRaw(d), WidthAt(d) * 0.85f);
        for (float d = start; d < end; d += step)
        {
            float d2 = Math.Min(end, d + step);
            var fa = FrameAt(frames, d);
            var fb = FrameAt(frames, d2);
            float y = preview ? RoadSurfaceY + 0.07f
                : unified ? RoadSurfaceY : RoadSurfaceY + 0.01f;
            // ONE continuous boundary-curve surface: inner boundary =
            // main edge + gore strip, outer = width profile; cross
            // subdivided so curvature/banking follow, UV u across,
            // v = travelled distance / 10 (road UV contract).
            float gA = GoreAt(d), gB = GoreAt(d2);
            float inA = InnerOff(d) + side * gA;
            float inB = InnerOff(d2) + side * gB;
            const int crossSeg = 4;
            for (int k = 0; k < crossSeg; k++)
            {
                float t0 = k / (float)crossSeg, t1 = (k + 1) / (float)crossSeg;
                float oA0 = inA + (OuterOff(d) - inA) * t0;
                float oA1 = inA + (OuterOff(d) - inA) * t1;
                float oB0 = inB + (OuterOff(d2) - inB) * t0;
                float oB1 = inB + (OuterOff(d2) - inB) * t1;
                surf.QuadUvUp(fa.Point(oA0, y), fa.Point(oA1, y),
                    fb.Point(oB1, y), fb.Point(oB0, y),
                    new Vector2(t0, d / 10f), new Vector2(t1, d / 10f),
                    new Vector2(t1, d2 / 10f), new Vector2(t0, d2 / 10f));
            }
            // gore paved surface (slightly below lane, above road)
            if (gA > 0.03f || gB > 0.03f)
            {
                float gy = unified ? RoadSurfaceY
                                   : RoadSurfaceY + 0.006f;
                goreSurf.QuadUvUp(
                    fa.Point(InnerOff(d), gy),
                    fa.Point(InnerOff(d) + side * gA, gy),
                    fb.Point(InnerOff(d2) + side * gB, gy),
                    fb.Point(InnerOff(d2), gy),
                    new Vector2(0, d / 10f), new Vector2(1, d / 10f),
                    new Vector2(1, d2 / 10f), new Vector2(0, d2 / 10f));
                // solid channelizing line on gore outer boundary
                float io = InnerOff(d) + side * gA;
                float io2 = InnerOff(d2) + side * gB;
                paint.QuadUp(
                    fa.Point(io - side * 0.09f, MarkingSurfaceOffset),
                    fa.Point(io + side * 0.09f, MarkingSurfaceOffset),
                    fb.Point(io2 + side * 0.09f, MarkingSurfaceOffset),
                    fb.Point(io2 - side * 0.09f, MarkingSurfaceOffset));
            }
            // shoulder edge line on outer boundary
            float eo = OuterOff(d), eo2 = OuterOff(d2);
            paint.QuadUp(
                fa.Point(eo - side * 0.09f, MarkingSurfaceOffset),
                fa.Point(eo + side * 0.09f, MarkingSurfaceOffset),
                fb.Point(eo2 + side * 0.09f, MarkingSurfaceOffset),
                fb.Point(eo2 - side * 0.09f, MarkingSurfaceOffset));
            // outer shoulder strip (lane alignment config)
            if (conn.ShoulderWidth > 0.05f && WidthAt(d) > 0.3f)
            {
                float so = eo + side * conn.ShoulderWidth;
                float so2 = eo2 + side * conn.ShoulderWidth;
                shoulder.QuadUvUp(fa.Point(eo, RoadSurfaceY + 0.004f),
                    fa.Point(so, RoadSurfaceY + 0.004f),
                    fb.Point(so2, RoadSurfaceY + 0.004f),
                    fb.Point(eo2, RoadSurfaceY + 0.004f),
                    new Vector2(0, d / 10f), new Vector2(1, d / 10f),
                    new Vector2(1, d2 / 10f), new Vector2(0, d2 / 10f));
            }
            // inner separation: solid in tapers, broken in parallel run
            float local = (d - start) * profileScale;
            bool parallel = local > conn.TaperLength &&
                            local < conn.TaperLength + conn.LaneLength;
            bool dashOn = !parallel ||
                          (local % 7.5f) < 3f;
            if (dashOn && WidthAt(d) > 0.6f)
            {
                float io = InnerOff(d) + side * 0.1f;
                float io2 = InnerOff(d2) + side * 0.1f;
                paint.QuadUp(
                    fa.Point(io - side * 0.08f, MarkingSurfaceOffset),
                    fa.Point(io + side * 0.08f, MarkingSurfaceOffset),
                    fb.Point(io2 + side * 0.08f, MarkingSurfaceOffset),
                    fb.Point(io2 - side * 0.08f, MarkingSurfaceOffset));
            }
            // collector-distributor barrier between carriageways
            if (conn.Type == "CollectorDistributor" && parallel)
            {
                var conc = new MeshAccum();
                var pa = fa.Point(InnerOff(d) - side * 0.3f, 0f);
                var pb = fb.Point(InnerOff(d2) - side * 0.3f, 0f);
                conc.Box((pa + pb) / 2f + Vector3.Up * 0.45f,
                    fa.Lateral, Vector3.Up, fa.Dir,
                    new Vector3(0.25f, 0.45f, step / 2f));
                AddMesh(conc, concrete, "ConnectionBarrier_" + conn.Id);
            }
        }
        AddMesh(surf, surfMat, "ConnectionLane_" + conn.Type + "_" + conn.Id);
        if (conn.AutoMarkings)
            AddMesh(paint, paintWhite, "ConnectionMarking_" + conn.Id);

        AddMesh(goreSurf, surfMat, "ConnectionGoreSurface_" + conn.Id);
        AddMesh(shoulder, concrete, "ConnectionShoulder_" + conn.Id);
        // Gore chevrons like the reference photo: long triangular
        // neutral area, white V stripes whose apex points toward
        // approaching traffic, arms running downstream to both
        // boundaries. Angle/spacing/width adjustable; no lane
        // markings are generated inside the gore.
        float goreLen = conn.GoreLength > 0 ? conn.GoreLength
                                            : conn.TaperLength;
        float goreStart = IsDecelType(conn.Type)
            ? end - goreLen : start;
        float chevSpacing = Mathf.Clamp(conn.ChevronSpacing, 2f, 30f);
        float chevHalfW = Mathf.Clamp(conn.ChevronWidth, 0.1f, 1.2f) / 2f;
        float chevTan = Mathf.Tan(Mathf.DegToRad(
            Mathf.Clamp(conn.ChevronAngle, 15f, 80f)));
        for (float d = goreStart + chevSpacing * 0.5f;
             d < goreStart + goreLen; d += chevSpacing)
        {
            var f = FrameAt(frames, d);
            float wHere = GoreAt(d);
            if (wHere < 0.7f) continue;
            float io = InnerOff(d);
            float midOff = io + side * wHere * 0.5f;
            // apex upstream (toward approaching traffic); for decel
            // the gore nose is downstream, apex still faces traffic
            var apex = f.Point(midOff, MarkingSurfaceOffset + 0.07f);
            float armRun = Math.Max(0.8f,
                (wHere * 0.5f) / Math.Max(0.2f, chevTan));
            foreach (float sgn in new[] { -1f, 1f })
            {
                var tip = f.Point(midOff + sgn * side * wHere * 0.46f,
                    MarkingSurfaceOffset + 0.07f) + f.Dir * armRun;
                var dirv = (tip - apex);
                dirv.Y = 0;
                if (dirv.Length() < 0.1f) continue;
                var perp = new Vector3(-dirv.Normalized().Z, 0,
                    dirv.Normalized().X) * chevHalfW;
                gore.QuadUp(apex - perp, apex + perp,
                    tip + perp, tip - perp);
            }
        }
        AddMesh(gore, new StandardMaterial3D
        {
            AlbedoColor = new Color(0.96f, 0.96f, 0.94f),
            Roughness = 0.8f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        }, "ConnectionGore_" + conn.Id);

        // merge / exit direction arrows on the parallel lane
        var arrows = new MeshAccum();
        float arrowD = start + conn.TaperLength + conn.LaneLength * 0.5f;
        if (arrowD < roadLen)
        {
            var f = FrameAt(frames, arrowD);
            float off = InnerOff(arrowD) + side * laneW * 0.5f;
            MarkingDecal(arrows, f, off, ArrowPoly, ArrowTris, 1.1f,
                side < 0);
            // second arrow angled toward merge (accel) / exit (decel)
            float arrow2 = IsDecelType(conn.Type)
                ? end - conn.TaperLength * 0.6f
                : start + conn.TaperLength * 0.8f;
            var f2 = FrameAt(frames, Mathf.Clamp(arrow2, 0, roadLen));
            MarkingDecal(arrows, f2, off, ArrowPoly, ArrowTris, 0.9f,
                side < 0);
        }
        if (conn.AutoMarkings)
            AddMesh(arrows, paintWhite, "ConnectionArrows_" + conn.Id);

        // yield triangle at merge point for entry types
        if (IsAccelType(conn.Type) && conn.AutoMarkings)
        {
            var yieldAcc = new MeshAccum();
            var f = FrameAt(frames, Math.Min(end - 2f, roadLen));
            MarkingDecal(yieldAcc, f, InnerOff(end) + side * 1.2f,
                new Vector2[] { new(-0.9f, -1f), new(0.9f, -1f),
                                new(0f, 1.2f) },
                new[] { 0, 1, 2 }, 1f, side < 0);
            AddMesh(yieldAcc, paintWhite, "ConnectionYield_" + conn.Id);
        }

        // connector blend from connecting (ramp) road endpoint to the
        // lane start/end so ramp geometry visually joins the lane
        var ramp = RoadByName(conn.ConnectingRoad);
        if (ramp != null && ramp.Nodes.Count >= 2 && !slip)
        {
            bool atStart = !IsDecelType(conn.Type);
            float joinD = atStart ? start + conn.TaperLength * 0.5f
                                  : end - conn.TaperLength * 0.5f;
            var jf = FrameAt(frames, Mathf.Clamp(joinD, 0, roadLen));
            var joinPt = jf.Point(InnerOff(joinD) + side * laneW * 0.5f,
                RoadSurfaceY);
            var endA = ramp.Nodes[0];
            var endB = ramp.Nodes[^1];
            var rampEnd = endA.DistanceTo(joinPt) < endB.DistanceTo(joinPt)
                ? endA : endB;
            if (rampEnd.DistanceTo(joinPt) < 160f)
            {
                var blend = new MeshAccum();
                var dirv = (joinPt - rampEnd);
                dirv.Y = 0;
                var perp = dirv.Length() > 0.1f
                    ? new Vector3(-dirv.Normalized().Z, 0,
                                  dirv.Normalized().X) * (ramp.Width / 2f)
                    : Vector3.Right * 3f;
                var jp = joinPt; jp.Y = rampEnd.Y + RoadSurfaceY;
                blend.Quad(rampEnd - perp + Vector3.Up * RoadSurfaceY,
                           rampEnd + perp + Vector3.Up * RoadSurfaceY,
                           jp + perp * 0.8f, jp - perp * 0.8f);
                AddMesh(blend, surfMat, "ConnectionBlend_" + conn.Id);
            }
        }
        return holder;
    }

    void BuildJunctionConnection(Node3D holder, RoadConnection conn,
        RoadData main, List<RoadFrame> frames, float side,
        Material surfMat, Material paintWhite,
        Action<MeshAccum, Material, string> addMesh)
    {
        float roadLen = frames[^1].Dist;
        float d = Mathf.Clamp(conn.StartDistance, 0f, roadLen);
        var f = FrameAt(frames, d);
        var centre = f.Point(0f, RoadSurfaceY + 0.01f);
        var connecting = RoadByName(conn.ConnectingRoad);
        if (connecting != null && connecting.Nodes.Count >= 2)
        {
            var e0 = connecting.Nodes[0];
            var e1 = connecting.Nodes[^1];
            centre = (e0.DistanceTo(centre) < e1.DistanceTo(centre)
                ? e0 : e1) + Vector3.Up * (RoadSurfaceY + 0.01f);
            centre = centre.Lerp(f.Point(0f, RoadSurfaceY + 0.01f), 0.35f);
        }
        // junction surface from approach boundary polygon: edge
        // points of main + connecting roads, angle-sorted fan
        float radius = Math.Max(main.Width,
            connecting?.Width ?? 7f) * 0.85f;
        var disc = new MeshAccum();
        var boundary = new List<Vector3>();
        foreach (float dd in new[] { d - radius, d + radius })
        {
            var bf = FrameAt(frames, Mathf.Clamp(dd, 0f, roadLen));
            boundary.Add(bf.Point(-main.Width / 2f,
                RoadSurfaceY + 0.01f));
            boundary.Add(bf.Point(main.Width / 2f,
                RoadSurfaceY + 0.01f));
        }
        if (connecting != null && connecting.Nodes.Count >= 2)
        {
            var cpts = SampleSpline(connecting.Nodes, 8);
            // two stations nearest the junction centre
            var near = cpts.OrderBy(p => p.DistanceSquaredTo(centre))
                           .Take(2).ToList();
            foreach (var p in near)
            {
                int i = cpts.IndexOf(p);
                var dirv = cpts[Math.Min(i + 1, cpts.Count - 1)]
                           - cpts[Math.Max(i - 1, 0)];
                dirv.Y = 0;
                dirv = dirv.Length() > 0.001f ? dirv.Normalized()
                                              : Vector3.Forward;
                var perp = new Vector3(-dirv.Z, 0, dirv.X);
                boundary.Add(p + perp * (connecting.Width / 2f)
                    + Vector3.Up * (RoadSurfaceY + 0.01f - p.Y
                                    + centre.Y - RoadSurfaceY));
                boundary.Add(p - perp * (connecting.Width / 2f)
                    + Vector3.Up * (RoadSurfaceY + 0.01f - p.Y
                                    + centre.Y - RoadSurfaceY));
            }
        }
        if (conn.Type == "Cross")
        {
            // cross arms: boundary points on both axes
            foreach (float sgn in new[] { -1f, 1f })
            {
                boundary.Add(centre + f.Lateral * (sgn * radius));
                boundary.Add(centre + f.Dir * (sgn * radius));
            }
        }
        boundary = boundary
            .OrderBy(p => Mathf.Atan2(p.Z - centre.Z, p.X - centre.X))
            .ToList();
        for (int i = 0; i < boundary.Count; i++)
        {
            var p0 = boundary[i];
            var p1 = boundary[(i + 1) % boundary.Count];
            // ensure up-facing winding
            if ((p0 - centre).Cross(p1 - centre).Y < 0)
                (p0, p1) = (p1, p0);
            disc.Tri(centre, p0, p1, Vector3.Up);
        }
        addMesh(disc, surfMat, "ConnectionJunction_" + conn.Id);
        // stop line + yield on main approach, zebra for Cross
        var paint = new MeshAccum();
        var sf = FrameAt(frames, Math.Max(0f, d - radius - 1.5f));
        MarkingQuadDecal(paint, sf, side * main.Width * 0.25f,
            main.Width * 0.25f, 0f, 0.45f, 1f, false);
        if (conn.Type == "Cross")
        {
            var zf = FrameAt(frames, Math.Max(0f, d - radius - 4f));
            for (float x = -main.Width / 2f + 0.6f;
                 x < main.Width / 2f - 0.4f; x += 1.1f)
                MarkingQuadDecal(paint, zf, x, 0.3f, 0f, 2.6f, 1f, false);
        }
        addMesh(paint, paintWhite, "ConnectionMarking_" + conn.Id);
    }

    void BuildGradeConnection(Node3D holder, RoadConnection conn,
        RoadData main, Material concrete,
        Action<MeshAccum, Material, string> addMesh)
    {
        var cross = RoadByName(conn.ConnectingRoad);
        if (cross == null || cross.Nodes.Count < 2) return;
        var acc = new MeshAccum();
        var pts = SampleSpline(cross.Nodes);
        // abutments (flyover) / retaining walls (underpass) along the
        // grade-separated stretch near the main road
        var mainPts = SampleSpline(main.Nodes);
        foreach (var p in pts)
        {
            float nearest = mainPts.Min(mp =>
                new Vector2(mp.X - p.X, mp.Z - p.Z).Length());
            if (nearest > main.Width / 2f + 14f) continue;
            float wallH = conn.Type == "Flyover"
                ? Math.Max(1f, p.Y) : Math.Max(1f, -p.Y + 1f);
            foreach (float s in new[] { -1f, 1f })
            {
                var sidePt = p + Vector3.Right * s * (cross.Width / 2f + 0.4f);
                acc.Box(sidePt + Vector3.Up * (wallH / 2f - p.Y * 0f),
                    Vector3.Right, Vector3.Up, Vector3.Forward,
                    new Vector3(0.35f, wallH / 2f, 1.6f));
            }
        }
        addMesh(acc, concrete,
            (conn.Type == "Flyover" ? "ConnectionAbutment_"
                                    : "ConnectionRetainingWall_") + conn.Id);
    }

    // ------------------------------------------------------------ interchange
    RoadData AddInterchangeRoad(string name, List<Vector3> nodes,
        float width, string cls, bool bridge = false)
    {
        var road = new RoadData
        {
            Name = name, Width = width, Nodes = nodes,
            Bridge = bridge, BridgeHeight = bridge ? 6.5f : 6f,
            TerrainSize = bridge ? 0f : 14f,
            VegetationDensity = 25f,
        };
        _roads.Add(road);
        ApplyRoadClass(road, cls, pushUndo: false);
        road.Width = width; // class preset must not move ramp endpoints
        if (bridge) road.Bridge = true;
        return road;
    }

    static List<Vector3> ArcPoints(Vector3 centre, float radius,
        float startDeg, float sweepDeg, float y0, float y1, int steps = 10)
    {
        var pts = new List<Vector3>();
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps;
            float a = Mathf.DegToRad(startDeg + sweepDeg * t);
            pts.Add(centre + new Vector3(Mathf.Cos(a) * radius,
                y0 + (y1 - y0) * t, Mathf.Sin(a) * radius));
        }
        return pts;
    }

    static Vector3 Rot(Vector3 p, float deg)
    {
        float a = Mathf.DegToRad(deg);
        return new Vector3(p.X * Mathf.Cos(a) - p.Z * Mathf.Sin(a), p.Y,
                           p.X * Mathf.Sin(a) + p.Z * Mathf.Cos(a));
    }

    // Generate an interchange at centre. All roads/connections remain
    // individually editable afterwards; one undo removes everything.
    (int Roads, int Connections) CreateInterchange(string type,
        Vector3 centre, float size = 220f, float rotDeg = 0f,
        bool pushUndo = true)
    {
        if (!InterchangeTypes.Contains(type)) return (0, 0);
        if (pushUndo) PushUndo();
        float s = Mathf.Clamp(size, 120f, 900f);
        float half = s / 2f;
        string tag = type + "_" + Guid.NewGuid().ToString("N")[..4];
        Vector3 P(float x, float y, float z) => centre + Rot(new Vector3(x, y, z), rotDeg);
        int roadsBefore = _roads.Count, connBefore = _connections.Count;

        var main = AddInterchangeRoad(tag + "_Main",
            new() { P(-half, 0, 0), P(0, 0, 0), P(half, 0, 0) },
            20f, "National");
        bool crossBridge = type is "Diamond" or "Cloverleaf"
            or "PartialCloverleaf" or "Directional" or "Stack";
        float crossY = type == "Stack" ? 13f : crossBridge ? 6.5f : 0f;
        var crossNodes = type == "Trumpet"
            ? new List<Vector3> { P(0, 6.5f, -half * 0.15f),
                                  P(0, 6.5f, -half * 0.55f),
                                  P(0, 0, -half) }
            : new List<Vector3> { P(0, 0, -half), P(0, crossY, -s * 0.18f),
                                  P(0, crossY, 0), P(0, crossY, s * 0.18f),
                                  P(0, 0, half) };
        var cross = AddInterchangeRoad(tag + "_Cross", crossNodes,
            14f, type == "Stack" ? "Expressway" : "Regional",
            bridge: crossBridge);
        if (type == "Trumpet") cross.Bridge = true;

        void Ramp(string suffix, List<Vector3> nodes, string connType,
            RoadData connMain, string side, float startDist,
            bool bridge = false)
        {
            var ramp = AddInterchangeRoad(tag + "_" + suffix, nodes,
                7f, "Ramp", bridge);
            ramp.TerrainSize = 5f; // narrow shoulder, less overlap
            _connections.Add(new RoadConnection
            {
                Type = connType, MainRoad = connMain.Name,
                ConnectingRoad = ramp.Name, Side = side,
                StartDistance = Math.Max(0f, startDist),
                LaneLength = 50f,
                TaperLength = 30f, LaneWidth = 3.5f,
            });
        }

        float q = s * 0.32f; // ramp reach along main
        switch (type)
        {
            case "Diamond":
            case "Trumpet":
            case "Directional":
            case "Stack":
                // exact-edge landing ramps (same repair as cloverleaf)
                BuildExactInterchangeRamps(type, s, half, P, main,
                    cross, crossY,
                    (suffix, nodes, connType, connMain, sideName,
                     startDist, bridge) =>
                        Ramp(suffix, nodes, connType, connMain, sideName,
                             startDist, bridge));
                break;
            case "Cloverleaf":
            case "PartialCloverleaf":
                // repaired: endpoints exact on road edges, continuous
                // loop geometry, cross grade-separated over main
                NormalizeRoadWidth(main);
                NormalizeRoadWidth(cross);
                BuildCloverleafRamps(type, s, half, P, main, cross,
                    main.Width / 2f, cross.Width / 2f,
                    (suffix, nodes, connType, connMain, sideName,
                     startDist, bridge) =>
                        Ramp(suffix, nodes, connType, connMain, sideName,
                             startDist, bridge));
                break;
        }

        _currentRoad = main;
        RebuildRoads();
        RebuildConnections();
        MarkDirty();
        int nr = _roads.Count - roadsBefore;
        int nc = _connections.Count - connBefore;
        SetStatus($"{type} interchange: {nr} roads, {nc} connections " +
                  "(sob editable, ek undo-te sob jabe).");
        return (nr, nc);
    }

    // ------------------------------------------------------------ validator
    void ValidateConnections(
        Action<string, string, string, string, int, string, Vector3?> add)
    {
        var seen = new HashSet<string>();
        ValidateEndpointBridges(add);
        ValidateMultiPoints(add);
        foreach (var conn in _connections)
        {
            if (IsEndpointBridge(conn) || IsMultiPoint(conn)) continue;
            var main = RoadByName(conn.MainRoad);
            int mainIdx = main != null ? _roads.IndexOf(main) : -1;
            Vector3? pos = main?.Nodes.FirstOrDefault();
            if (main == null)
            {
                add("Error", "Connection",
                    $"{conn.Type} connection {conn.Id}: main road " +
                    $"'{conn.MainRoad}' map-e nai (disconnected reference).",
                    "", -1, conn.MainRoad, null);
                continue;
            }
            if (!string.IsNullOrEmpty(conn.ConnectingRoad) &&
                RoadByName(conn.ConnectingRoad) == null)
                add("Error", "Connection",
                    $"{conn.Type} on {main.Name}: connecting road " +
                    $"'{conn.ConnectingRoad}' nai.",
                    "road", mainIdx, main.Name, pos);
            float len = RoadLength(main);
            if (conn.StartDistance < 0 || conn.StartDistance > len)
                add("Error", "Connection",
                    $"{conn.Type} on {main.Name}: start/merge point " +
                    $"{conn.StartDistance:0}m road length {len:0}m-er baire.",
                    "road", mainIdx, main.Name, pos);
            else if (conn.MergePoint > len + 1f &&
                     conn.Type is not ("LaneAdd" or "Flyover" or "Underpass"
                         or "TJunction" or "YJunction" or "Cross"))
                add("Warning", "Connection",
                    $"{conn.Type} on {main.Name}: merge point " +
                    $"{conn.MergePoint:0}m road shesh ({len:0}m) chariye jay - " +
                    "lane/taper choto koro.",
                    "road", mainIdx, main.Name, pos);
            string key = $"{conn.Type}|{conn.MainRoad}|{conn.ConnectingRoad}|" +
                         $"{conn.Side}|{conn.StartDistance:0}";
            if (!seen.Add(key))
                add("Warning", "Connection",
                    $"Duplicate {conn.Type} connection on {main.Name} " +
                    $"({conn.Side}, {conn.StartDistance:0}m).",
                    "road", mainIdx, main.Name, pos);
            // lane mismatch: connecting road much wider than lane
            var ramp = RoadByName(conn.ConnectingRoad);
            if (ramp != null && ramp.Width > conn.LaneWidth * 2.6f &&
                IsAccelType(conn.Type) || ramp != null &&
                ramp.Width > conn.LaneWidth * 2.6f && IsDecelType(conn.Type))
                add("Warning", "Connection",
                    $"{conn.Type} on {main.Name}: connecting road " +
                    $"{ramp.Name} width {ramp.Width:0.0}m, kintu lane " +
                    $"{conn.LaneWidth:0.0}m - lane mismatch hote pare.",
                    "road", mainIdx, main.Name, pos);
            // elevation jump at join
            if (ramp != null && ramp.Nodes.Count >= 2 &&
                conn.Type is not ("Flyover" or "Underpass"))
            {
                var frames = RoadFrames(main, SampleSpline(main.Nodes), 4f);
                var jf = FrameAt(frames,
                    Mathf.Clamp(conn.StartDistance, 0, len));
                float rampY = Math.Min(
                    Math.Abs(ramp.Nodes[0].Y - jf.Pos.Y),
                    Math.Abs(ramp.Nodes[^1].Y - jf.Pos.Y));
                if (rampY > 2.5f)
                    add("Warning", "Connection",
                        $"{conn.Type} on {main.Name}: ramp endpoint height " +
                        $"main road theke {rampY:0.0}m alada - elevation jump.",
                        "road", mainIdx, main.Name, jf.Pos);
            }
            if (conn.TaperLength < 15f && (IsAccelType(conn.Type) ||
                                           IsDecelType(conn.Type)))
                add("Suggestion", "Connection",
                    $"{conn.Type} on {main.Name}: taper matro " +
                    $"{conn.TaperLength:0}m - highway merge-e 40m+ bhalo.",
                    "road", mainIdx, main.Name, pos);
        }
    }

    // ------------------------------------------------------------ UI
    Panel _connPanel;
    OptionButton _connMainOpt, _connRampOpt, _connTypeOpt, _connSideOpt,
        _connInterchangeOpt;
    SpinBox _connStart, _connLaneLen, _connTaper, _connLaneW, _connOffset,
        _connAngle, _connInterSize, _connMainLanes, _connRampLanes,
        _connTargetLane, _connAccelW, _connShoulderW, _connMergeStart,
        _connMergeEnd;
    ItemList _connList;
    Label _connInfo, _connStatus;
    bool _connRefreshing;

    void BuildConnectionsUi(Control root, Panel left)
    {
        MakeButton("Connect", new Vector2(1090, 4), root, () =>
        {
            RefreshConnectionsPanel();
            _connPanel.Visible = !_connPanel.Visible;
        }, "Road connections, merge/diverge, interchange");
        _connPanel = MakePanel(new Rect2(400, 84, 760, 772));
        _connPanel.Visible = false;
        root.AddChild(_connPanel);
        MakeHeader("ROAD CONNECTIONS - merge / diverge / interchange",
            new Vector2(16, 10), _connPanel);
        MakeButton("Close", new Vector2(690, 8), _connPanel,
            () => { _connPanel.Visible = false; ClearConnPreview(); });
        _connInfo = MakeLabel("", new Vector2(16, 36), _connPanel, 13);

        MakeLabel("Main road:", new Vector2(16, 66), _connPanel);
        _connMainOpt = new OptionButton
            { Position = new Vector2(110, 62), Size = new Vector2(190, 30) };
        _connPanel.AddChild(_connMainOpt);
        MakeLabel("Connecting:", new Vector2(316, 66), _connPanel);
        _connRampOpt = new OptionButton
            { Position = new Vector2(410, 62), Size = new Vector2(190, 30) };
        _connPanel.AddChild(_connRampOpt);
        MakeButton("Use Selected", new Vector2(616, 62), _connPanel, () =>
        {
            if (_currentRoad == null) return;
            SelectOptByText(_connMainOpt, _currentRoad.Name);
            RefreshConnInfo();
        }, "Current road = main road");

        MakeLabel("Type:", new Vector2(16, 106), _connPanel);
        _connTypeOpt = new OptionButton
            { Position = new Vector2(110, 102), Size = new Vector2(190, 30) };
        foreach (var t in ConnectionTypes) _connTypeOpt.AddItem(t);
        _connTypeOpt.Selected = 2; // Acceleration
        _connPanel.AddChild(_connTypeOpt);
        MakeLabel("Side:", new Vector2(316, 106), _connPanel);
        _connSideOpt = new OptionButton
            { Position = new Vector2(410, 102), Size = new Vector2(120, 30) };
        _connSideOpt.AddItem("Right");
        _connSideOpt.AddItem("Left");
        _connPanel.AddChild(_connSideOpt);

        SpinBox Spin(string label, float x, float y, float min, float max,
            float val, float step = 1f)
        {
            MakeLabel(label, new Vector2(x, y), _connPanel, 13);
            var sp = new SpinBox
            {
                MinValue = min, MaxValue = max, Step = step, Value = val,
                Position = new Vector2(x + 118, y - 4),
                Size = new Vector2(96, 28),
            };
            sp.ValueChanged += _ =>
            {
                RefreshConnInfo();
                if (_connPanel != null && _connPanel.Visible
                    && _previewConnection != null)
                    LivePreviewConnection();
            };
            _connPanel.AddChild(sp);
            return sp;
        }
        _connStart = Spin("Start dist (m):", 16, 150, 0, 100000, 60);
        _connLaneLen = Spin("Lane length (m):", 300, 150, 5, 2000, 90);
        _connTaper = Spin("Taper (m):", 16, 188, 5, 1000, 45);
        _connLaneW = Spin("Lane width (m):", 300, 188, 1.5f, 7, 3.5f, 0.1f);
        _connOffset = Spin("Lateral gap (m):", 16, 226, 0, 30, 0, 0.5f);
        _connAngle = Spin("Merge angle:", 300, 226, 0, 30, 4, 0.5f);
        _connMainLanes = Spin("Main lanes (0=auto):", 530, 150, 0, 12, 0);
        _connRampLanes = Spin("Ramp lanes:", 530, 188, 1, 6, 1);
        _connTargetLane = Spin("Merge target lane:", 530, 226, 0, 11, 0);
        _connAccelW = Spin("Accel width (0=auto):", 16, 264, 0, 14, 0, 0.1f);
        _connShoulderW = Spin("Shoulder width (m):", 300, 264, 0, 6, 0, 0.1f);
        _connMergeStart = Spin("Merge start (0=auto):", 530, 264, 0, 100000, 0);
        _connMergeEnd = Spin("Merge end (0=auto):", 530, 302, 0, 100000, 0);

        MakeButton("Preview", new Vector2(16, 302), _connPanel,
            PreviewConnectionFromPanel,
            "Teal preview - apply na kore dekho");
        MakeButton("Apply Connection", new Vector2(110, 302), _connPanel,
            ApplyConnectionFromPanel);
        MakeButton("Reverse Side", new Vector2(270, 302), _connPanel, () =>
        {
            _connSideOpt.Selected = _connSideOpt.Selected == 0 ? 1 : 0;
            PreviewConnectionFromPanel();
        });

        MakeHeader("EXISTING CONNECTIONS", new Vector2(16, 348), _connPanel);
        _connList = new ItemList
            { Position = new Vector2(16, 374), Size = new Vector2(560, 150) };
        _connPanel.AddChild(_connList);
        MakeButton("Delete / Disconnect", new Vector2(592, 374), _connPanel,
            () =>
            {
                int i = _connList.GetSelectedItems().FirstOrDefault(-1);
                if (i >= 0 && i < _connections.Count)
                {
                    DisconnectConnection(_connections[i].Id);
                    RefreshConnectionsPanel();
                }
            });
        MakeButton("Focus", new Vector2(592, 410), _connPanel, () =>
        {
            int i = _connList.GetSelectedItems().FirstOrDefault(-1);
            if (i < 0 || i >= _connections.Count) return;
            var conn = _connections[i];
            var main = RoadByName(conn.MainRoad);
            if (main == null) return;
            var frames = RoadFrames(main, SampleSpline(main.Nodes), 4f);
            _camTarget = FrameAt(frames, Mathf.Clamp(
                conn.StartDistance + conn.TotalLength / 2f,
                0, frames[^1].Dist)).Pos;
            _camDist = 130f;
            UpdateCamera();
        });

        MakeButton("Regenerate Connection", new Vector2(592, 446),
            _connPanel, () => RegenerateSelectedConnection(false),
            "Selected connection geometry abar banao");
        MakeButton("Rebuild Merge Geometry", new Vector2(592, 482),
            _connPanel, () => RegenerateSelectedConnection(true),
            "Merge surface + gore + markings rebuild");
        MakeButton("Preview Merge", new Vector2(16, 530), _connPanel,
            PreviewConnectionFromPanel);
        MakeButton("Validate Ramp", new Vector2(150, 530), _connPanel,
            ValidateRampFromPanel);
        MakeButton("Reset Geometry", new Vector2(270, 530), _connPanel,
            ResetConnectionGeometry);
        _connStatus = MakeLabel("", new Vector2(16, 706), _connPanel, 12);

        MakeHeader("INTERCHANGE PRESET (camera target-e bosbe)",
            new Vector2(16, 566), _connPanel);
        _connInterchangeOpt = new OptionButton
            { Position = new Vector2(16, 594), Size = new Vector2(210, 30) };
        foreach (var t in InterchangeTypes) _connInterchangeOpt.AddItem(t);
        _connInterchangeOpt.Selected = 2; // Cloverleaf
        _connPanel.AddChild(_connInterchangeOpt);
        _connInterSize = Spin("Size (m):", 246, 598, 120, 900, 260, 10);
        MakeButton("Create Interchange", new Vector2(500, 594), _connPanel,
            () =>
            {
                CreateInterchange(
                    InterchangeTypes[_connInterchangeOpt.Selected],
                    _camTarget, (float)_connInterSize.Value);
                RefreshConnectionsPanel();
            });
        MakeLabel("Diamond/Trumpet/Cloverleaf/Partial/Directional/Stack - " +
                  "sob road+ramp pore alada edit kora jay.",
            new Vector2(16, 638), _connPanel, 12);
        MakeLabel("Accel lane: entry taper + parallel lane + merge taper + " +
                  "gore chevron + broken divider + yield.",
            new Vector2(16, 662), _connPanel, 12);
    }

    static void SelectOptByText(OptionButton opt, string text)
    {
        for (int i = 0; i < opt.ItemCount; i++)
            if (opt.GetItemText(i) == text) { opt.Selected = i; return; }
    }

    string OptText(OptionButton opt) =>
        opt.Selected >= 0 && opt.Selected < opt.ItemCount
            ? opt.GetItemText(opt.Selected) : "";

    RoadConnection ConnectionFromPanel() => new()
    {
        Type = ConnectionTypes[Math.Max(0, _connTypeOpt.Selected)],
        MainRoad = OptText(_connMainOpt),
        ConnectingRoad = OptText(_connRampOpt),
        Side = _connSideOpt.Selected == 1 ? "Left" : "Right",
        StartDistance = (float)_connStart.Value,
        LaneLength = (float)_connLaneLen.Value,
        TaperLength = (float)_connTaper.Value,
        LaneWidth = (float)_connLaneW.Value,
        LateralOffset = (float)_connOffset.Value,
        MergeAngle = (float)_connAngle.Value,
        MainLaneCount = (int)_connMainLanes.Value,
        RampLaneCount = Math.Max(1, (int)_connRampLanes.Value),
        MergeTargetLane = (int)_connTargetLane.Value,
        AccelLaneWidth = (float)_connAccelW.Value,
        ShoulderWidth = (float)_connShoulderW.Value,
        MergeStart = (float)_connMergeStart.Value,
        MergeEnd = (float)_connMergeEnd.Value,
    };

    void PreviewConnectionFromPanel()
    {
        _previewConnection = ConnectionFromPanel();
        RebuildConnections();
        RefreshConnInfo();
        SetStatus("Connection preview (teal) - Apply dile save hobe.");
    }

    void ClearConnPreview()
    {
        if (_previewConnection == null) return;
        _previewConnection = null;
        RebuildConnections();
    }

    void ApplyConnectionFromPanel()
    {
        var c = ConnectionFromPanel();
        ClearConnPreview();
        var made = CreateConnection(c.Type, c.MainRoad, c.ConnectingRoad,
            c.Side, c.StartDistance, c.LaneLength, c.TaperLength,
            c.LaneWidth, c.LateralOffset, pushUndo: true,
            mainLaneCount: c.MainLaneCount,
            rampLaneCount: c.RampLaneCount,
            mergeTargetLane: c.MergeTargetLane,
            accelLaneWidth: c.AccelLaneWidth,
            shoulderWidth: c.ShoulderWidth,
            mergeStart: c.MergeStart, mergeEnd: c.MergeEnd);
        if (made != null) made.MergeAngle = c.MergeAngle;
        RefreshConnectionsPanel();
    }

    void RefreshConnInfo()
    {
        if (_connInfo == null) return;
        var main = RoadByName(OptText(_connMainOpt));
        float len = main != null ? RoadLength(main) : 0;
        float total = (float)(_connLaneLen.Value + 2 * _connTaper.Value);
        _connInfo.Text = main == null
            ? "Main road select koro."
            : $"{main.Name}: length {len:0}m, width {main.Width:0.0}m | " +
              $"connection footprint {total:0}m, merge point " +
              $"{_connStart.Value + total:0}m" +
              (_connStart.Value + total > len
                  ? "  (WARNING: road shesh chariye jabe)" : "");
        if (_connStatus != null)
            _connStatus.Text = ConnectionStatusText(ConnectionFromPanel());
    }

    void RefreshConnectionsPanel()
    {
        if (_connPanel == null || _connRefreshing) return;
        _connRefreshing = true;
        string mainSel = OptText(_connMainOpt);
        string rampSel = OptText(_connRampOpt);
        _connMainOpt.Clear();
        _connRampOpt.Clear();
        _connRampOpt.AddItem("");
        foreach (var r in _roads)
        {
            _connMainOpt.AddItem(r.Name);
            _connRampOpt.AddItem(r.Name);
        }
        if (mainSel != "") SelectOptByText(_connMainOpt, mainSel);
        else if (_currentRoad != null)
            SelectOptByText(_connMainOpt, _currentRoad.Name);
        if (rampSel != "") SelectOptByText(_connRampOpt, rampSel);
        _connList.Clear();
        foreach (var c in _connections)
            _connList.AddItem(
                $"{c.Type} | {c.MainRoad} <- {c.ConnectingRoad} | " +
                $"{c.Side} @{c.StartDistance:0}m lane {c.LaneLength:0}m " +
                $"taper {c.TaperLength:0}m");
        _connRefreshing = false;
        RefreshConnInfo();
    }

    // ------------------------------------------------------------ demos
    void ShowAccelMergeDemo()
    {
        var main = new RoadData
        {
            Name = "HighwayMain", Width = 20f, VegetationDensity = 0f,
            TerrainSize = 8f,
            Nodes = new() { new(-170, 0, 150), new(-60, 0, 142),
                            new(60, 0, 142), new(180, 0, 154) },
        };
        _roads.Add(main);
        ApplyRoadClass(main, "National", pushUndo: false);
        var ramp = new RoadData
        {
            Name = "EntryRampRoad", Width = 7f, VegetationDensity = 0f,
            TerrainSize = 6f,
            Nodes = new() { new(-150, 0, 215), new(-95, 0, 186),
                            new(-40, 0, 162), new(15, 0, 154.5f) },
        };
        _roads.Add(ramp);
        ApplyRoadClass(ramp, "Ramp", pushUndo: false);
        _currentRoad = main;
        RebuildRoads();
        CreateConnection("Acceleration", main.Name, ramp.Name, "Right",
            150f, 95f, 45f, 3.5f, pushUndo: false);
        _camTarget = new Vector3(25, 0, 152);
        _camDist = 135f; _camYaw = -0.3f; _camPitch = -0.66f;
        UpdateCamera();
        SetStatus("Acceleration lane: ramp -> parallel lane -> merge " +
                  "taper + gore chevron.");
    }

    void ShowInterchangeDemo()
    {
        CreateInterchange("Cloverleaf", new Vector3(0, 0, 40), 300f,
            pushUndo: false);
        _camTarget = new Vector3(0, 0, 40);
        _camDist = 330f; _camYaw = 0.0f; _camPitch = -1.25f;
        UpdateCamera();
    }

    void ShowConnectionsPanelDemo()
    {
        ShowAccelMergeDemo();
        RefreshConnectionsPanel();
        SelectOptByText(_connMainOpt, "HighwayMain");
        SelectOptByText(_connRampOpt, "EntryRampRoad");
        _connPanel.Position = new Vector2(305, 116);
        _connPanel.Visible = true;
        _camTarget = new Vector3(70, 0, 150);
        _camDist = 170f; _camYaw = -0.35f; _camPitch = -0.6f;
        UpdateCamera();
    }
}
