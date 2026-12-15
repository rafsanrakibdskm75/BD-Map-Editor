using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// v2.17.0 ramp / acceleration-lane geometry fix, remaining gaps
// (v2.17.0):
// 1) Lane alignment config on connections (main/ramp lane counts,
//    merge target lane, accel width, shoulder, merge start/end) -
//    fields live on RoadConnection, geometry in RoadConnectionPro.
// 2) Live preview: panel edits rebuild ONLY the preview holder;
//    Regenerate / Rebuild Merge / Preview Merge / Validate Ramp /
//    Reset Geometry buttons + graph connection status line.
// 3) Validator extra: duplicate connection IDs, ramp endpoint
//    outside merge region, lane boundary mismatch, same-level
//    surface intersection on a connection pair, missing transition
//    mesh, broken spline references - all with object IDs.
// 4) Diamond/Trumpet/Directional/Stack ramps land exactly on
//    main/cross road edges (same repair as Cloverleaf).
// 5) Visual test scenes A-F (--show-testscene=A..F).
public partial class Main
{
    // ------------------------------------------------ 2) live preview
    // Rebuild only the teal preview holder, not every connection.
    void LivePreviewConnection()
    {
        _previewConnection = ConnectionFromPanel();
        EnsureConnectionsRoot();
        foreach (var ch in _connectionsRoot.GetChildren())
            if (ch.Name.ToString().StartsWith("ConnectionPreview_"))
            { _connectionsRoot.RemoveChild(ch); ch.Free(); }
        var h = BuildConnectionHolder(_previewConnection, true);
        if (h != null) _connectionsRoot.AddChild(h);
        if (_connStatus != null)
            _connStatus.Text = ConnectionStatusText(_previewConnection);
    }

    // Rebuild one existing connection holder in place.
    bool RegenerateConnection(RoadConnection conn)
    {
        if (conn == null) return false;
        EnsureConnectionsRoot();
        string suffix = "_" + conn.Id;
        foreach (var ch in _connectionsRoot.GetChildren())
            if (ch.Name.ToString().EndsWith(suffix)
                && !ch.Name.ToString().StartsWith("ConnectionPreview_"))
            { _connectionsRoot.RemoveChild(ch); ch.Free(); }
        var h = BuildConnectionHolder(conn, false);
        if (h == null) return false;
        _connectionsRoot.AddChild(h);
        return true;
    }

    RoadConnection SelectedPanelConnection()
    {
        int i = _connList != null
            ? _connList.GetSelectedItems().FirstOrDefault(-1) : -1;
        return i >= 0 && i < _connections.Count ? _connections[i] : null;
    }

    void RegenerateSelectedConnection(bool mergeOnly)
    {
        var conn = SelectedPanelConnection();
        if (conn == null)
        {
            // nothing selected: apply panel values to a preview instead
            PreviewConnectionFromPanel();
            SetStatus("List theke connection select koro, ba Preview " +
                      "merge dekho.");
            return;
        }
        // panel lane-alignment values win when the panel targets it
        var panel = ConnectionFromPanel();
        if (panel.MainRoad == conn.MainRoad)
        {
            conn.MainLaneCount = panel.MainLaneCount;
            conn.RampLaneCount = panel.RampLaneCount;
            conn.MergeTargetLane = panel.MergeTargetLane;
            conn.AccelLaneWidth = panel.AccelLaneWidth;
            conn.ShoulderWidth = panel.ShoulderWidth;
            conn.MergeStart = panel.MergeStart;
            conn.MergeEnd = panel.MergeEnd;
            conn.LaneLength = panel.LaneLength;
            conn.TaperLength = panel.TaperLength;
            conn.LaneWidth = panel.LaneWidth;
            conn.Side = panel.Side;
        }
        bool ok = RegenerateConnection(conn);
        MarkDirty();
        if (_connStatus != null)
            _connStatus.Text = ConnectionStatusText(conn);
        SetStatus(ok
            ? $"{(mergeOnly ? "Merge geometry" : "Connection")} " +
              $"{conn.Id} rebuilt ({conn.Type} on {conn.MainRoad})."
            : $"Connection {conn.Id} rebuild hoy nai - main road nai.");
        RefreshConnectionsPanel();
    }

    void ValidateRampFromPanel()
    {
        var issues = ValidateMapPro().Where(i =>
            i.Category is "Connection" or "Network").ToList();
        string status = ConnectionStatusText(ConnectionFromPanel());
        if (_connStatus != null)
            _connStatus.Text = status + $" | issues: {issues.Count}" +
                (issues.Count > 0 ? " - " + issues[0].Message : " (clean)");
        SetStatus(issues.Count == 0
            ? "Validate Ramp: connection/network issue nai."
            : $"Validate Ramp: {issues.Count} issue, prothom: " +
              issues[0].Message);
    }

    void ResetConnectionGeometry()
    {
        ClearConnPreview();
        RebuildConnections();
        if (_connStatus != null)
            _connStatus.Text = ConnectionStatusText(ConnectionFromPanel());
        SetStatus("Connection geometry reset/rebuilt from saved data.");
    }

    // Graph status for one connection: is the ramp endpoint actually
    // connected, and does the merge footprint fit the main road?
    string ConnectionStatusText(RoadConnection c)
    {
        if (c == null) return "";
        var main = RoadByName(c.MainRoad);
        if (main == null) return $"Status: main road '{c.MainRoad}' nai.";
        float len = RoadLength(main);
        string fit = ConnEnd(c) <= len + 1f ? "merge fits"
            : $"merge end {ConnEnd(c):0}m > road {len:0}m";
        var ramp = RoadByName(c.ConnectingRoad);
        if (ramp == null || ramp.Nodes.Count < 2)
            return $"Status: {c.Type} on {main.Name}, {fit}, " +
                   "connecting road nai (lane-only).";
        var a = EndpointConnectivity(ramp, true);
        var b = EndpointConnectivity(ramp, false);
        string Conn((bool Ok, string Via, float Dist, float AngleDeg) e) =>
            e.Ok ? $"connected via {e.Via} ({e.Dist:0.0}m)"
                 : "DISCONNECTED";
        return $"Status: {c.Type} {main.Name}<-{ramp.Name} {fit}; " +
               $"ramp start {Conn(a)}; ramp end {Conn(b)}.";
    }

    // ------------------------------------------------ 3) validator extra
    void ValidateConnectionsExtra(
        Action<string, string, string, string, int, string, Vector3?> add)
    {
        // duplicate connection IDs
        foreach (var g in _connections.GroupBy(c => c.Id)
                     .Where(g => g.Count() > 1))
            add("Error", "Connection",
                $"Duplicate connection ID '{g.Key}' ({g.Count()}x) - " +
                "ID unique hote hobe.",
                "", -1, g.Key, null);

        foreach (var conn in _connections)
        {
            var main = RoadByName(conn.MainRoad);
            var ramp = RoadByName(conn.ConnectingRoad);
            int mainIdx = main != null ? _roads.IndexOf(main) : -1;
            Vector3? pos = main?.Nodes.FirstOrDefault();

            // broken spline references
            if (main != null && main.Nodes.Count < 2)
                add("Error", "Connection",
                    $"Connection {conn.Id}: main road {main.Name} spline " +
                    $"broken ({main.Nodes.Count} node).",
                    "road", mainIdx, main.Name, pos);
            if (ramp != null && ramp.Nodes.Count < 2)
                add("Error", "Connection",
                    $"Connection {conn.Id}: connecting road {ramp.Name} " +
                    $"spline broken ({ramp.Nodes.Count} node).",
                    "road", _roads.IndexOf(ramp), ramp.Name,
                    ramp.Nodes.FirstOrDefault());
            if (main == null || main.Nodes.Count < 2) continue;

            float len = RoadLength(main);
            var frames = RoadFrames(main, SampleSpline(main.Nodes), 4f);

            // lane boundary mismatch
            float mainLanes = EffectiveMainLanes(conn, main);
            if (conn.MergeTargetLane >= mainLanes)
                add("Error", "Connection",
                    $"Connection {conn.Id} on {main.Name}: merge target " +
                    $"lane {conn.MergeTargetLane} kintu main road-e " +
                    $"{mainLanes:0} lane - lane boundary mismatch.",
                    "road", mainIdx, main.Name, pos);
            if (conn.MainLaneCount > 0 && main.Lanes != null
                && conn.MainLaneCount != main.Lanes.Count(l => l.Enabled))
                add("Warning", "Connection",
                    $"Connection {conn.Id} on {main.Name}: configured " +
                    $"mainLaneCount {conn.MainLaneCount}, road-e ache " +
                    $"{main.Lanes.Count(l => l.Enabled)} lane.",
                    "road", mainIdx, main.Name, pos);
            float effW = EffectiveLaneWidth(conn);
            if (ramp != null && ramp.Width + 0.5f < effW)
                add("Warning", "Connection",
                    $"Connection {conn.Id} on {main.Name}: accel lane " +
                    $"width {effW:0.0}m, ramp {ramp.Name} width " +
                    $"{ramp.Width:0.0}m - lane boundary mismatch.",
                    "road", mainIdx, main.Name, pos);
            if (conn.MergeEnd > 0f && conn.MergeEnd <= ConnStart(conn))
                add("Error", "Connection",
                    $"Connection {conn.Id} on {main.Name}: mergeEnd " +
                    $"{conn.MergeEnd:0}m mergeStart {ConnStart(conn):0}m " +
                    "theke boro na.",
                    "road", mainIdx, main.Name, pos);

            // ramp endpoint outside merge region
            if (ramp != null && ramp.Nodes.Count >= 2
                && conn.Type is not ("Flyover" or "Underpass"
                    or "TJunction" or "YJunction" or "Cross"))
            {
                float bestAlong = -1f, bestLat = float.MaxValue;
                foreach (var ep in new[] { ramp.Nodes[0], ramp.Nodes[^1] })
                    foreach (var f in frames)
                    {
                        float lat = new Vector2(f.Pos.X - ep.X,
                            f.Pos.Z - ep.Z).Length();
                        if (lat < bestLat) { bestLat = lat; bestAlong = f.Dist; }
                    }
                float lo = ConnStart(conn) - 40f, hi = ConnEnd(conn) + 40f;
                if (bestAlong < lo || bestAlong > hi
                    || bestLat > main.Width / 2f + effW + 45f)
                    add("Warning", "Connection",
                        $"Connection {conn.Id} on {main.Name}: ramp " +
                        $"{ramp.Name} endpoint merge region " +
                        $"({ConnStart(conn):0}-{ConnEnd(conn):0}m) er baire " +
                        $"(nearest {bestAlong:0}m, lateral {bestLat:0}m).",
                        "road", _roads.IndexOf(ramp), ramp.Name,
                        ramp.Nodes[0]);
            }

            // same-level surface intersection of the pair, away from
            // the merge footprint (intentional join is inside it)
            if (ramp != null && ramp.Nodes.Count >= 2
                && conn.Type is not ("Flyover" or "Underpass"
                    or "TJunction" or "YJunction" or "Cross"))
            {
                var rampPts = SampleSpline(ramp.Nodes, 8);
                bool hit = false; Vector3 at = Vector3.Zero;
                foreach (var rp in rampPts)
                {
                    // nearest main station
                    float bd = float.MaxValue; RoadFrame bf = frames[0];
                    foreach (var f in frames)
                    {
                        float d = new Vector2(f.Pos.X - rp.X,
                            f.Pos.Z - rp.Z).Length();
                        if (d < bd) { bd = d; bf = f; }
                    }
                    bool inFootprint = bf.Dist >= ConnStart(conn) - 15f
                        && bf.Dist <= ConnEnd(conn) + 15f;
                    if (!inFootprint && bd < main.Width / 2f
                        && Math.Abs(bf.Pos.Y - rp.Y) < 1.2f)
                    { hit = true; at = rp; break; }
                }
                if (hit)
                    add("Warning", "Connection",
                        $"Connection {conn.Id}: {ramp.Name} surface " +
                        $"{main.Name} ke merge region-er baire same " +
                        "level-e intersect kore - overlap hote pare.",
                        "road", _roads.IndexOf(ramp), ramp.Name, at);
            }

            // missing transition mesh: holder absent / no geometry
            bool hasMesh = false;
            if (_connectionsRoot != null)
                foreach (var ch in _connectionsRoot.GetChildren())
                {
                    if (!ch.Name.ToString().EndsWith("_" + conn.Id)
                        || ch.Name.ToString()
                            .StartsWith("ConnectionPreview_")) continue;
                    foreach (var sub in ch.GetChildren())
                        if (sub is MeshInstance3D) hasMesh = true;
                }
            if (!hasMesh)
                add("Error", "Connection",
                    $"Connection {conn.Id} ({conn.Type} on {main.Name}): " +
                    "transition mesh nai - Regenerate Connection koro.",
                    "road", mainIdx, main.Name, pos);
        }
    }

    // Elevation of a road's spline at the station nearest (XZ) to a
    // world point - ramp endpoints match the real profile, not a
    // linear approximation of it.
    static float SplineElevNear(RoadData road, Vector3 world)
    {
        float best = float.MaxValue, y = world.Y;
        foreach (var pt in SampleSpline(road.Nodes, 16))
        {
            float d = new Vector2(pt.X - world.X, pt.Z - world.Z)
                .LengthSquared();
            if (d < best) { best = d; y = pt.Y; }
        }
        return y;
    }

    // --------------------------------- 4) exact-edge interchange ramps
    // Diamond / Trumpet / Directional / Stack: every ramp endpoint
    // lands exactly on a main/cross carriageway edge at matching
    // elevation, tangent-aligned (same repair as Cloverleaf).
    void BuildExactInterchangeRamps(string type, float s, float half,
        Func<float, float, float, Vector3> P, RoadData main,
        RoadData cross, float crossY,
        Action<string, List<Vector3>, string, RoadData, string, float, bool>
            ramp)
    {
        NormalizeRoadWidth(main);
        NormalizeRoadWidth(cross);
        float mh = main.Width / 2f, ch = cross.Width / 2f;
        float reach = Math.Min(half - 25f, s * 0.35f);
        // tangent-aligned bezier main edge -> cross edge in a quadrant
        List<Vector3> QuadrantRamp(float sx, float sz, float yMid)
        {
            var a = P(sx * reach, 0, sz * mh);
            float yb = SplineElevNear(cross, P(sx * ch, 0, sz * reach));
            var b = P(sx * ch, yb, sz * reach);
            var c1 = P(sx * (reach + 34f), yMid * 0.4f, sz * 34f);
            var c2 = P(sx * 34f, yb + (yMid - yb) * 0.4f,
                       sz * (reach + 34f));
            var pts = BezierPts(a, c1, c2, b, 10, 0f, yb);
            if (yMid > Math.Max(0f, yb) + 0.5f)
                for (int i = 0; i < pts.Count; i++)
                {
                    float t = i / (float)(pts.Count - 1);
                    var p = pts[i];
                    p.Y += (yMid - Math.Max(0f, yb))
                           * MathF.Sin(MathF.PI * t) * 0.55f;
                    pts[i] = p;
                }
            pts[0] = a; pts[^1] = b;
            return pts;
        }

        if (type == "Diamond")
        {
            var corners = new[]
            {
                (1f, -1f, "Left", "Deceleration"),
                (-1f, -1f, "Left", "Acceleration"),
                (1f, 1f, "Right", "Acceleration"),
                (-1f, 1f, "Right", "Deceleration"),
            };
            for (int i = 0; i < 4; i++)
            {
                var (sx, sz, sideName, ct) = corners[i];
                ramp("Ramp" + i, QuadrantRamp(sx, sz, 3f), ct, main,
                    sideName,
                    Math.Max(0f, half + sx * reach - 110f), false);
            }
            return;
        }
        if (type == "Trumpet")
        {
            // loop: cross edge (elevated stub side) -> arc -> main edge
            {
                float aDist = reach * 0.8f;
                float ya = SplineElevNear(cross, P(ch, 0, -aDist));
                var a = P(ch, ya, -aDist);
                var b = P(aDist, 0, -mh);
                float cu = s * 0.17f, cv = s * 0.17f, r = s * 0.115f;
                var local = new List<Vector2>();
                var arcStart = new Vector2(
                    cu + r * Mathf.Cos(Mathf.DegToRad(120f)),
                    cv + r * Mathf.Sin(Mathf.DegToRad(120f)));
                var aL = new Vector2(ch, aDist);
                for (int k = 0; k <= 4; k++)
                {
                    float t = k / 4f, u = 1f - t;
                    var c1 = new Vector2(ch + 3f, aDist - 30f);
                    var c2 = new Vector2(arcStart.X - 14f,
                                         arcStart.Y + 4f);
                    local.Add(u * u * u * aL + 3f * u * u * t * c1
                              + 3f * u * t * t * c2
                              + t * t * t * arcStart);
                }
                for (int k = 1; k <= 14; k++)
                {
                    float ang = Mathf.DegToRad(120f + 210f * k / 14f);
                    local.Add(new Vector2(cu + r * Mathf.Cos(ang),
                                          cv + r * Mathf.Sin(ang)));
                }
                var arcEnd = local[^1];
                var bL = new Vector2(aDist, mh);
                for (int k = 1; k <= 4; k++)
                {
                    float t = k / 4f, u = 1f - t;
                    var c1 = new Vector2(arcEnd.X + 4f, arcEnd.Y - 14f);
                    var c2 = new Vector2(aDist - 30f, mh + 3f);
                    local.Add(u * u * u * arcEnd + 3f * u * u * t * c1
                              + 3f * u * t * t * c2 + t * t * t * bL);
                }
                var pts = new List<Vector3>();
                for (int k = 0; k < local.Count; k++)
                {
                    float t = k / (float)(local.Count - 1);
                    pts.Add(P(local[k].X, ya * (1f - Smooth01(t)),
                              -local[k].Y));
                }
                pts[0] = a; pts[^1] = b;
                ramp("Loop", pts, "Acceleration", main, "Left",
                    Math.Max(0f, half + aDist - 110f), true);
            }
            ramp("RampIn", QuadrantRamp(-1f, -1f, 3f), "Deceleration",
                main, "Left", Math.Max(0f, half - reach - 0f), false);
            ramp("RampOut", QuadrantRamp(1f, -1f, 3f), "Acceleration",
                main, "Left", Math.Max(0f, half + reach - 110f), false);
            return;
        }
        // Directional / Stack: sweeping flyovers, endpoints exact on
        // edges; stack mid-span heights differ (multi-level look)
        float[] heights = type == "Stack"
            ? new[] { 6.5f, 13f, 19.5f, 26f }
            : new[] { 6.5f, 9f, 6.5f, 9f };
        var quads = new[]
        {
            (1f, -1f, "Left"), (-1f, 1f, "Right"),
            (-1f, -1f, "Left"), (1f, 1f, "Right"),
        };
        for (int i = 0; i < 4; i++)
        {
            var (sx, sz, sideName) = quads[i];
            ramp("Fly" + i, QuadrantRamp(sx, sz, heights[i]),
                i % 2 == 0 ? "Deceleration" : "Acceleration",
                main, sideName,
                Math.Max(0f, half + sx * reach - 110f), true);
        }
        if (type == "Stack")
            _connections.Add(new RoadConnection
            {
                Type = "Flyover", MainRoad = main.Name,
                ConnectingRoad = cross.Name, Side = "Right",
                StartDistance = half, LaneLength = 80f,
                TaperLength = 40f, LaneWidth = 3.5f,
            });
    }

    // ------------------------------------------------ 5) test scenes
    RoadData TestRoad(string name, List<Vector3> nodes, float width,
        string cls, bool bridge = false)
    {
        var road = new RoadData
        {
            Name = name, Width = width, Nodes = nodes,
            VegetationDensity = 0f, TerrainSize = bridge ? 0f : 10f,
            Bridge = bridge, BridgeHeight = bridge ? 6.5f : 6f,
        };
        _roads.Add(road);
        ApplyRoadClass(road, cls, pushUndo: false);
        road.Width = width;
        if (bridge) road.Bridge = true;
        return road;
    }

    // A straight highway + curved ramp, B parallel accel + taper
    // close, C left+right merge, D 4-lane divided entrance,
    // E elevated highway + ground ramp, F full cloverleaf.
    void ShowTestScene(string which)
    {
        // clean slate so the default demo scene cannot overlap the
        // test geometry (visual verification must be unambiguous)
        Restore("{\"Name\":\"BD Map Editor Test\",\"Version\":1}");
        switch ((which ?? "A").ToUpperInvariant())
        {
            case "B":
            {
                ShowAccelMergeDemo();
                _camTarget = new Vector3(45, 0, 156);
                _camDist = 125f; _camYaw = -0.5f; _camPitch = -0.95f;
                UpdateCamera();
                SetStatus("Test B: parallel acceleration lane + " +
                          "gradual merge taper + gore.");
                break;
            }
            case "C":
            {
                var main = TestRoad("TestC_Highway", new()
                {
                    new(-220, 0, 60), new(0, 0, 60), new(220, 0, 60),
                }, 20f, "National");
                var rampR = TestRoad("TestC_RampRight", new()
                {
                    new(-190, 0, 135), new(-120, 0, 102),
                    new(-60, 0, 82), new(-25, 0, 72),
                }, 7f, "Ramp");
                var rampL = TestRoad("TestC_RampLeft", new()
                {
                    new(190, 0, -15), new(120, 0, 18),
                    new(60, 0, 38), new(30, 0, 48),
                }, 7f, "Ramp");
                _currentRoad = main;
                RebuildRoads();
                CreateConnection("Acceleration", main.Name, rampR.Name,
                    "Right", 150f, 90f, 45f, 3.5f, pushUndo: false,
                    shoulderWidth: 1.5f);
                CreateConnection("Acceleration", main.Name, rampL.Name,
                    "Left", 230f, 90f, 45f, 3.5f, pushUndo: false,
                    shoulderWidth: 1.5f);
                _camTarget = new Vector3(0, 0, 60);
                _camDist = 265f; _camYaw = 0f; _camPitch = -1.25f;
                UpdateCamera();
                SetStatus("Test C: right-side + left-side merge.");
                break;
            }
            case "D":
            {
                var main = TestRoad("TestD_Divided", new()
                {
                    new(-240, 0, 60), new(0, 0, 60), new(240, 0, 60),
                }, 20f, "National");
                var ramp = TestRoad("TestD_Ramp", new()
                {
                    new(-210, 0, 150), new(-140, 0, 110),
                    new(-75, 0, 86), new(-20, 0, 70),
                }, 7f, "Ramp");
                _currentRoad = main;
                RebuildRoads();
                CreateConnection("Acceleration", main.Name, ramp.Name,
                    "Right", 170f, 110f, 50f, 3.5f, pushUndo: false,
                    mainLaneCount: 4, rampLaneCount: 1,
                    mergeTargetLane: 1, shoulderWidth: 2f);
                _camTarget = new Vector3(30, 0, 68);
                _camDist = 190f; _camYaw = -0.35f; _camPitch = -0.85f;
                UpdateCamera();
                SetStatus("Test D: 4-lane divided highway entrance, " +
                          "merge target lane 1, shoulder strip.");
                break;
            }
            case "E":
            {
                var main = TestRoad("TestE_Elevated", new()
                {
                    new(-240, 6.5f, 60), new(0, 6.5f, 60),
                    new(240, 6.5f, 60),
                }, 20f, "Expressway", bridge: true);
                var ramp = TestRoad("TestE_Ramp", new()
                {
                    new(-220, 0, 165), new(-150, 1.5f, 122),
                    new(-85, 4.5f, 92), new(-15, 6.5f, 72),
                }, 7f, "Ramp");
                _currentRoad = main;
                RebuildRoads();
                CreateConnection("Acceleration", main.Name, ramp.Name,
                    "Right", 180f, 100f, 45f, 3.5f, pushUndo: false,
                    shoulderWidth: 1.5f);
                _camTarget = new Vector3(0, 3, 80);
                _camDist = 230f; _camYaw = -0.55f; _camPitch = -0.55f;
                UpdateCamera();
                SetStatus("Test E: elevated highway, ground ramp " +
                          "climbs to merge elevation.");
                break;
            }
            case "F":
                ShowCloverleafFixedDemo();
                SetStatus("Test F: complete cloverleaf, 4 loops + " +
                          "4 outer ramps, bridge separation.");
                break;
            default: // A
            {
                var main = TestRoad("TestA_Highway", new()
                {
                    new(-240, 0, 60), new(0, 0, 60), new(240, 0, 60),
                }, 20f, "National");
                var ramp = TestRoad("TestA_Ramp", new()
                {
                    new(-215, 0, 160), new(-155, 0, 118),
                    new(-95, 0, 92), new(-25, 0, 72),
                }, 7f, "Ramp");
                _currentRoad = main;
                RebuildRoads();
                CreateConnection("Acceleration", main.Name, ramp.Name,
                    "Right", 165f, 100f, 50f, 3.5f, pushUndo: false,
                    shoulderWidth: 1.5f);
                _camTarget = new Vector3(-10, 0, 78);
                _camDist = 240f; _camYaw = -0.3f; _camPitch = -0.9f;
                UpdateCamera();
                SetStatus("Test A: straight highway + curved " +
                          "entrance ramp + acceleration lane.");
                break;
            }
        }
    }

    // Quick diagnostic: --check-interchange-endpoints
    void CheckInterchangeEndpoints()
    {
        float xOff = 0f;
        foreach (string itype in InterchangeTypes)
        {
            string snap = Snapshot();
            int rb = _roads.Count;
            var (ir, ic) = CreateInterchange(itype,
                new Vector3(xOff, 0, 900), 300f, pushUndo: false);
            xOff += 700f;
            var iRoads = _roads.Skip(rb).Take(ir).ToList();
            foreach (var rr in iRoads.Where(r => IsRampLike(r)))
                foreach (bool atS in new[] { true, false })
                {
                    var e = EndpointConnectivity(rr, atS);
                    var ep = atS ? rr.Nodes[0] : rr.Nodes[^1];
                    GD.Print($"ENDPOINT {itype} {rr.Name} " +
                        $"{(atS ? "start" : "end")} ok={e.Ok} " +
                        $"via={e.Via} dist={e.Dist:0.0} " +
                        $"angle={e.AngleDeg:0} pos={ep}");
                }
            Restore(snap);
        }
        GetTree().Quit(0);
    }
}
