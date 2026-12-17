using Godot;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

// v2.16: AI / MCP bridge. The editor listens on 127.0.0.1:28765
// (localhost only). Any AI tool sends newline-delimited JSON commands,
// e.g. {"command":"create_road","params":{"points":[[0,0,0],[500,0,0]]}}
// and gets one JSON reply line back. Commands are queued from the socket
// thread and executed on the main thread in _Process, with undo.
// The standalone MCP server (mcp/bdmap_mcp.py) forwards MCP tool calls
// here when the editor is running, and edits .bdmap files headless when
// it is not - so ANY MCP-capable AI can build maps either way.
public partial class Main
{
    public const int McpPort = 28765;
    TcpListener _mcpListener;
    Thread _mcpThread;
    volatile bool _mcpListening;
    readonly ConcurrentQueue<(string Line, TaskCompletionSource<string> Reply)> _mcpQueue = new();

    public static readonly string[] McpCommands =
    {
        "get_map_info", "list_assets", "create_road", "add_prefab", "add_patch",
        "place_model", "add_sign", "add_trigger", "add_water",
        "set_road_texture", "set_model_texture", "move_object", "delete_object",
        "list_objects", "validate_map", "save_map", "load_map", "export_map",
        "screenshot", "generate_highway", "set_quality", "set_streaming",
        "set_camera", "set_road_markings", "add_zebra_crossing",
        "set_object_flags", "select_objects",
        "set_road_lanes", "set_road_bank", "split_road", "merge_roads",
        "add_terrain", "sculpt_terrain", "paint_terrain",
        // professional aliases (same implementations, clearer AI names)
        "modify_road", "create_bridge", "create_junction", "place_asset",
        "modify_terrain", "create_water", "get_selected_objects",
        "get_map_statistics", "undo_action", "redo_action",
        // Marking/Roadside Pro
        "add_marking", "list_markings", "set_roadside",
        "apply_bd_preset",
        // Roadside Infrastructure Pro
        "paint_scatter", "place_building_row", "add_sign_template",
        // Road Type & Lane Type Pro
        "set_road_type", "set_lane_config",
        // Road Connection & Interchange
        "create_connection", "list_connections", "create_interchange",
        "connect_endpoints", "connect_points",
        "get_network_graph",
    };

    // ---- MCP security: permission levels (persisted in Settings) ----
    // ReadOnly: query tools only. Edit (default): create/modify allowed,
    // destructive tools (delete, save/export overwrite, load replace)
    // blocked unless confirm:true. Full: everything allowed.
    // Bridge binds 127.0.0.1 only - never a LAN/public interface.
    string _mcpPermission = "Edit"; // ReadOnly / Edit / Full
    static readonly HashSet<string> McpReadOnlyCommands = new()
    {
        "get_map_info", "list_assets", "list_objects", "validate_map",
        "get_selected_objects", "get_map_statistics", "screenshot",
        "list_markings", "list_connections", "get_network_graph",
    };
    static readonly HashSet<string> McpDestructiveCommands = new()
    {
        "delete_object", "load_map",
    };

    string McpAuditPath =>
        ProjectSettings.GlobalizePath("user://mcp_audit.log");

    void McpAudit(string cmd, bool ok, long ms, string note = "")
    {
        try
        {
            File.AppendAllText(McpAuditPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] perm={_mcpPermission} " +
                $"tool={cmd} ok={ok} ms={ms} {note}\n");
        }
        catch { /* audit must never break a tool call */ }
    }

    void SetMcpPermission(string level)
    {
        _mcpPermission = level is "ReadOnly" or "Full" ? level : "Edit";
        SaveSettings();
        McpLog($"AI permission = {_mcpPermission} " +
               (_mcpPermission == "ReadOnly" ? "(AI shudhu dekhte parbe)"
                : _mcpPermission == "Full" ? "(AI delete/overwrite-o parbe)"
                : "(create/modify parbe, delete/overwrite confirm lagbe)"));
        RefreshMcpConsole();
        SetStatus($"AI/MCP permission: {_mcpPermission}");
    }

    // Schema validation: required args, types, numeric ranges.
    // Returns "" when valid, else a clear error for the AI.
    static string McpValidateSchema(string cmd, JsonElement p)
    {
        string Req(string key)
        {
            return p.TryGetProperty(key, out var v) &&
                   v.ValueKind != JsonValueKind.Null &&
                   !(v.ValueKind == JsonValueKind.String && v.GetString() == "")
                ? "" : $"{cmd}: '{key}' required";
        }
        string Num(string key, double min, double max)
        {
            if (!p.TryGetProperty(key, out var v)) return "";
            if (v.ValueKind != JsonValueKind.Number)
                return $"{cmd}: '{key}' number hote hobe";
            double d = v.GetDouble();
            return double.IsNaN(d) || double.IsInfinity(d) || d < min || d > max
                ? $"{cmd}: '{key}' {min}..{max} range-e thakte hobe (got {d})" : "";
        }
        string Pos(string key)
        {
            if (!p.TryGetProperty(key, out var v)) return $"{cmd}: '{key}' required [x,y,z]";
            if (v.ValueKind == JsonValueKind.Object) return "";
            if (v.ValueKind != JsonValueKind.Array) return $"{cmd}: '{key}' [x,y,z] array lagbe";
            var a = v.EnumerateArray().ToList();
            if (a.Count < 2 || a.Count > 3 ||
                a.Any(e => e.ValueKind != JsonValueKind.Number ||
                           double.IsNaN(e.GetDouble()) ||
                           Math.Abs(e.GetDouble()) > 1_000_000))
                return $"{cmd}: '{key}' [x,y,z] numbers lagbe (|value| <= 1000000)";
            return "";
        }
        string First(params string[] errs) =>
            errs.FirstOrDefault(e => e != "") ?? "";
        return cmd switch
        {
            "create_road" or "create_bridge" => First(
                p.TryGetProperty("points", out var pts) &&
                pts.ValueKind == JsonValueKind.Array && pts.GetArrayLength() >= 2
                    ? "" : $"{cmd}: 'points' kompokkhe 2 ta [x,y,z] lagbe",
                Num("width", 1, 60), Num("bridgeHeight", 1, 80),
                Num("terrainSize", 0, 200), Num("vegetation", 0, 100)),
            "generate_highway" => First(Pos("from"), Pos("to"), Num("width", 1, 60)),
            "add_prefab" or "create_junction" => First(Pos("pos"),
                Num("armLength", 4, 200), Num("roadWidth", 1, 60), Num("rot", -360, 360)),
            "add_patch" => First(Pos("pos"), Num("sizeX", 2, 2000),
                Num("sizeZ", 2, 2000), Num("vegetation", 0, 100)),
            "add_terrain" => First(Pos("pos"), Num("size", 10, 5000),
                Num("sizeX", 10, 5000), Num("sizeZ", 10, 5000),
                Num("resolution", 5, 513), Num("resX", 5, 513), Num("resZ", 5, 513)),
            "sculpt_terrain" or "paint_terrain" or "modify_terrain" => First(
                Num("radius", 0.5, 500), Num("strength", -50, 50), Num("layer", 0, 4)),
            "place_model" or "place_asset" => First(
                PStr(p, "asset", PStr(p, "name")) == ""
                    ? $"{cmd}: 'asset' required (list_assets diye naam dekho)" : "",
                Pos("pos"), Num("scale", 0.01, 100), Num("rot", -360, 360)),
            "add_sign" => First(Pos("pos")),
            "add_trigger" => First(Pos("pos")),
            "add_water" or "create_water" => First(Pos("pos"),
                Num("sizeX", 1, 5000), Num("sizeZ", 1, 5000)),
            "move_object" or "delete_object" or "set_object_flags" =>
                First(Req("kind")),
            "save_map" or "load_map" or "export_map" => First(Req("path")),
            "set_road_lanes" => First(Num("lanes", 0, 8), Num("laneCount", 0, 8),
                Num("laneWidth", 2.5, 4), Num("shoulder", 0, 5),
                Num("shoulderWidth", 0, 5)),
            "set_road_bank" => First(Num("bank", -15, 15),
                Num("bankAngleDeg", -15, 15)),
            "add_marking" => First(Req("type"),
                Num("width", 0.05, 4), Num("dashOn", 0, 30),
                Num("dashOff", 0, 30), Num("offset", -30, 30),
                Num("startDist", 0, 100000), Num("endDist", 0, 100000),
                Num("interval", 0, 2000), Num("opacity", 0.05, 1),
                Num("worn", 0, 1)),
            "set_roadside" => First(Req("type"),
                Num("offset", -5, 30), Num("spacing", 0, 2000),
                Num("density", 0.05, 1), Num("jitter", 0, 20),
                Num("startDist", 0, 100000), Num("endDist", 0, 100000)),
            "apply_bd_preset" => First(Req("preset")),
            "paint_scatter" => First(Pos("pos"),
                Num("radius", 1, 500), Num("count", 1, 500),
                Num("spacing", 0, 100), Num("density", 0.1, 3)),
            "place_building_row" => First(
                Num("spacing", 4, 200), Num("setback", 0, 60),
                Num("jitter", 0, 20)),
            "set_road_type" => First(Req("roadClass")),
            "set_lane_config" => First(Num("medianWidth", 0, 12),
                Num("shoulderLeft", 0, 6), Num("shoulderRight", 0, 6),
                Num("laneWidth", 0.8, 6), Num("laneIndex", 0, 20),
                Num("speedLimit", 0, 140)),
            "create_connection" => First(Req("type"),
                Num("startDistance", 0, 100000),
                Num("laneLength", 5, 2000), Num("taperLength", 5, 1000),
                Num("laneWidth", 1.5, 7), Num("lateralOffset", 0, 30),
                Num("mergeAngle", 0, 30), Num("mainLaneCount", 0, 12),
                Num("rampLaneCount", 1, 6), Num("mergeTargetLane", 0, 11),
                Num("accelLaneWidth", 0, 14), Num("shoulderWidth", 0, 6),
                Num("mergeStart", 0, 100000),
                Num("mergeEnd", 0, 100000)),
            "connect_points" => First(
                p.TryGetProperty("points", out var mpts) &&
                mpts.ValueKind == JsonValueKind.Array &&
                mpts.GetArrayLength() >= 2
                    ? "" : "connect_points: 'points' kompokkhe 2 ta " +
                           "{road,node} lagbe (2-3+ point)",
                Num("cornerRadius", 0, 20), Num("hubRadius", 0, 60)),
            "create_interchange" => First(Req("type"),
                Num("size", 120, 900), Num("rot", -360, 360)),
            "add_sign_template" => First(Req("template"), Pos("pos"),
                Num("size", 0.2, 5), Num("poleHeight", 1, 12),
                Num("rot", -360, 360)),
            "modify_road" => First(Num("width", 1, 60), Num("lanes", 0, 8),
                Num("laneWidth", 2.5, 4), Num("bank", -15, 15),
                Num("terrainSize", 0, 200), Num("vegetation", 0, 100)),
            _ => "",
        };
    }

    // Permission gate. Returns "" when allowed.
    string McpPermissionCheck(string cmd, JsonElement p)
    {
        bool confirm = PBool(p, "confirm");
        if (_mcpPermission == "ReadOnly" && !McpReadOnlyCommands.Contains(cmd))
            return $"permission denied: MCP permission ReadOnly - '{cmd}' cholbe na. " +
                   "User-ke AI Console theke Edit/Full korte bolo.";
        if (_mcpPermission == "Edit" && !confirm &&
            McpDestructiveCommands.Contains(cmd))
            return $"permission denied: '{cmd}' destructive - MCP permission Edit-e " +
                   "confirm:true lagbe, ba user Full permission dibe. " +
                   "AI onumoti chara map delete/replace korte parbe na.";
        return "";
    }


    void InitMcpBridge()
    {
        if (_mcpBridgeEnabled) StartMcpBridge();
        UpdatePerfHud(true);
    }

    void StartMcpBridge()
    {
        if (_mcpListening) return;
        try
        {
            _mcpListener = new TcpListener(IPAddress.Loopback, McpPort);
            _mcpListener.Start();
            _mcpListening = true;
            _mcpThread = new Thread(McpAcceptLoop) { IsBackground = true, Name = "BdmapMcpBridge" };
            _mcpThread.Start();
            Log($"MCP bridge listening on 127.0.0.1:{McpPort}");
            McpLog($"bridge listening 127.0.0.1:{McpPort} - AI connect hole console auto-open hobe.");
        }
        catch (Exception ex)
        {
            _mcpListening = false;
            Log("MCP bridge start FAILED: " + ex.Message);
            SetStatus($"AI/MCP bridge start hoy nai (port {McpPort} busy?): {ex.Message}");
        }
        UpdatePerfHud(true);
    }

    public override void _ExitTree()
    {
        MarkSessionClean(); // clean exit: no crash recovery next start
        StopMcpBridge(updateHud: false);
    }

    void StopMcpBridge(bool updateHud = true)
    {
        _mcpListening = false;
        while (_mcpQueue.TryDequeue(out var pending))
            pending.Reply.TrySetResult(McpError("editor closing"));
        try { _mcpListener?.Stop(); } catch { }
        _mcpListener = null;
        if (updateHud) UpdatePerfHud(true);
    }

    void ToggleMcpBridge()
    {
        _mcpBridgeEnabled = !_mcpBridgeEnabled;
        if (_mcpBridgeEnabled) StartMcpBridge(); else StopMcpBridge();
        SaveSettings();
        SetStatus(_mcpListening
            ? $"AI / MCP Bridge ON - 127.0.0.1:{McpPort}, jekono AI (Claude/Cursor/VS Code) map banate parbe. mcp/README.md dekho."
            : "AI / MCP Bridge OFF.");
    }

    void McpAcceptLoop()
    {
        while (_mcpListening)
        {
            TcpClient client;
            try { client = _mcpListener.AcceptTcpClient(); }
            catch { break; } // listener stopped
            var t = new Thread(() => McpClientLoop(client)) { IsBackground = true };
            t.Start();
        }
    }

    void McpClientLoop(TcpClient client)
    {
        string remote = client.Client.RemoteEndPoint?.ToString() ?? "?";
        McpClientConnected(remote);
        try
        {
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            string line;
            while (_mcpListening && (line = reader.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var reply = new TaskCompletionSource<string>();
                _mcpQueue.Enqueue((line, reply));
                // Main thread executes in _Process; wait for its reply.
                string result = reply.Task.Wait(TimeSpan.FromSeconds(30))
                    ? reply.Task.Result
                    : McpError("editor busy / timeout (30s)");
                writer.WriteLine(result);
            }
        }
        catch { /* client went away */ }
        finally
        {
            try { client.Close(); } catch { }
            McpClientDisconnected(remote);
        }
    }

    // Called every frame from _Process (main thread).
    void DrainMcpQueue()
    {
        while (_mcpQueue.TryDequeue(out var item))
        {
            string result;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { result = DispatchMcpCommand(item.Line); }
            catch (Exception ex) { result = McpError(ex.Message); }
            sw.Stop();
            bool ok = result.Contains("\"ok\":true");
            McpLog($"AI > {McpCommandName(item.Line)}{McpArgsSummary(item.Line)}" +
                   $" -> {(ok ? "OK" : "ERROR")} ({sw.ElapsedMilliseconds}ms)");
            McpAudit(McpCommandName(item.Line), ok, sw.ElapsedMilliseconds);
            item.Reply.TrySetResult(result);
        }
    }

    static string McpOk(object result) => JsonSerializer.Serialize(
        new Dictionary<string, object> { ["ok"] = true, ["result"] = result });
    static string McpError(string msg) => JsonSerializer.Serialize(
        new Dictionary<string, object> { ["ok"] = false, ["error"] = msg });

    // ---- parameter helpers (accept flat or nested "params") ----
    static JsonElement McpParams(JsonElement root) =>
        root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object
            ? p : root;
    static string PStr(JsonElement p, string key, string def = "") =>
        p.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : def;
    static float PFloat(JsonElement p, string key, float def = 0f) =>
        p.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number
            ? (float)v.GetDouble() : def;
    static bool PBool(JsonElement p, string key, bool def = false) =>
        p.TryGetProperty(key, out var v) &&
        (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? v.GetBoolean() : def;
    static Vector3 PVec(JsonElement p, string key, Vector3 def = default)
    {
        if (!p.TryGetProperty(key, out var v)) return def;
        return ParseVec(v, def);
    }
    static Vector3 ParseVec(JsonElement v, Vector3 def = default)
    {
        if (v.ValueKind == JsonValueKind.Array)
        {
            var a = v.EnumerateArray().Select(e =>
                e.ValueKind == JsonValueKind.Number ? (float)e.GetDouble() : 0f).ToArray();
            if (a.Length >= 3) return new Vector3(a[0], a[1], a[2]);
            if (a.Length == 2) return new Vector3(a[0], 0, a[1]);
            return def;
        }
        if (v.ValueKind == JsonValueKind.Object)
            return new Vector3(PFloat(v, "x"), PFloat(v, "y"), PFloat(v, "z"));
        return def;
    }
    static float[] Arr(Vector3 v) => new[] { v.X, v.Y, v.Z };

    string DispatchMcpCommand(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string cmd = PStr(root, "command");
        if (cmd == "") cmd = PStr(root, "cmd");
        if (cmd == "") cmd = PStr(root, "method");
        var p = McpParams(root);
        // professional aliases -> canonical implementations
        cmd = cmd switch
        {
            "place_asset" => "place_model",
            "create_water" => "add_water",
            "create_junction" => "add_prefab",
            "modify_terrain" => PStr(p, "mode") == "Paint" ||
                                p.TryGetProperty("layerName", out _) ||
                                p.TryGetProperty("layer", out _)
                ? "paint_terrain" : "sculpt_terrain",
            _ => cmd,
        };
        if (!McpCommands.Contains(cmd) && cmd is not
            ("place_model" or "add_water" or "add_prefab" or
             "sculpt_terrain" or "paint_terrain"))
            return McpError($"unknown command '{cmd}'. Commands: {string.Join(", ", McpCommands)}");
        string schemaError = McpValidateSchema(cmd, p);
        if (schemaError != "") return McpError("schema: " + schemaError);
        string permError = McpPermissionCheck(cmd, p);
        if (permError != "")
        {
            McpLog($"AI > {cmd} -> PERMISSION DENIED ({_mcpPermission})");
            return McpError(permError);
        }
        Breadcrumb("mcp:" + cmd);
        switch (cmd)
        {
            case "get_map_info": return McpOk(MapInfo());
            case "list_assets":
                return McpOk(_assetDefs.Select(d => new Dictionary<string, object>
                {
                    ["name"] = d.Name, ["category"] = d.Category,
                    ["format"] = d.Format, ["scale"] = d.Scale,
                }).ToList());
            case "list_objects": return McpOk(ListObjects());
            case "validate_map":
            {
                var issues = ValidateMapPro();
                var report = ValidationReportDict(issues);
                report["issuesText"] = issues.Select(i => i.Line).ToList();
                return McpOk(report);
            }
            case "get_selected_objects":
            {
                var items = EffectiveSelection();
                return McpOk(new Dictionary<string, object>
                {
                    ["selected"] = items.Select(it => new Dictionary<string, object>
                    {
                        ["kind"] = it.Kind, ["index"] = IndexOfSelItem(it),
                        ["name"] = ItemName(it), ["pos"] = Arr(ItemPos(it)),
                        ["layer"] = ItemLayer(it), ["hidden"] = ItemHidden(it),
                        ["locked"] = ItemLocked(it), ["group"] = ItemGroup(it),
                    }).ToList(),
                    ["count"] = items.Count,
                });
            }
            case "get_map_statistics":
            {
                var stats = MapInfo();
                stats["totalRoadKm"] = Math.Round(
                    _roads.Sum(r => RoadLength(r)) / 1000.0, 3);
                stats["totalObjects"] = AllSelItems().Count;
                stats["statisticsText"] = MapStatisticsText();
                stats["mcpPermission"] = _mcpPermission;
                stats["mcpBind"] = $"127.0.0.1:{McpPort} (localhost only)";
                return McpOk(stats);
            }
            case "undo_action":
            {
                if (_undo.Count == 0) return McpError("undo: history faka");
                Undo();
                return McpOk(new Dictionary<string, object>
                    { ["undone"] = true, ["undoDepth"] = _undo.Count,
                      ["redoDepth"] = _redo.Count, ["map"] = MapInfo() });
            }
            case "redo_action":
            {
                if (_redo.Count == 0) return McpError("redo: history faka");
                Redo();
                return McpOk(new Dictionary<string, object>
                    { ["redone"] = true, ["undoDepth"] = _undo.Count,
                      ["redoDepth"] = _redo.Count, ["map"] = MapInfo() });
            }
            case "create_bridge":
            {
                // Bridge = road segment with Bridge=true (deck/railings/
                // piers from Bridge Wizard types Beam/Causeway/Arch/Suspension)
                string created = McpCreateRoad(p);
                if (!created.Contains("\"ok\":true")) return created;
                var bridge = _currentRoad;
                PushUndo();
                bridge.Bridge = true;
                bridge.BridgeHeight = PFloat(p, "bridgeHeight", PFloat(p, "height", 6f));
                string btype = PStr(p, "bridgeType", PStr(p, "type", "Beam"));
                bridge.BridgeType = BridgeTypes.FirstOrDefault(t =>
                    string.Equals(t, btype, StringComparison.OrdinalIgnoreCase)) ?? "Beam";
                bridge.RailingType = PStr(p, "railingType", bridge.RailingType);
                bridge.DividerType = PStr(p, "dividerType", bridge.DividerType);
                bridge.TerrainSize = 0;
                if (PStr(p, "surface") == "") bridge.Surface = "Concrete";
                RebuildRoads(); MarkDirty();
                var info = RoadInfo(bridge);
                info["bridge"] = true;
                info["bridgeType"] = bridge.BridgeType;
                info["bridgeHeight"] = bridge.BridgeHeight;
                SetStatus($"AI/MCP: {bridge.Name} {bridge.BridgeType} bridge created.");
                return McpOk(info);
            }
            case "modify_road":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found (name ba index dao)");
                PushUndo();
                if (PStr(p, "newName") != "") road.Name = PStr(p, "newName");
                if (p.TryGetProperty("width", out _)) road.Width = PFloat(p, "width", road.Width);
                if (PStr(p, "surface") != "") road.Surface = PStr(p, "surface");
                if (p.TryGetProperty("terrainSize", out _)) road.TerrainSize = PFloat(p, "terrainSize");
                if (p.TryGetProperty("vegetation", out _)) road.VegetationDensity = PFloat(p, "vegetation");
                if (p.TryGetProperty("railing", out _)) road.Railing = PBool(p, "railing");
                if (p.TryGetProperty("bridge", out _)) road.Bridge = PBool(p, "bridge");
                if (p.TryGetProperty("bridgeHeight", out _)) road.BridgeHeight = PFloat(p, "bridgeHeight");
                if (PStr(p, "bridgeType") != "") road.BridgeType = PStr(p, "bridgeType");
                if (p.TryGetProperty("lanes", out _) || p.TryGetProperty("laneCount", out _))
                    road.LaneCount = (int)PFloat(p, "laneCount", PFloat(p, "lanes"));
                if (p.TryGetProperty("laneWidth", out _)) road.LaneWidth = PFloat(p, "laneWidth", 3.5f);
                if (p.TryGetProperty("bank", out _)) road.BankAngleDeg = PFloat(p, "bank");
                if (p.TryGetProperty("points", out var newPts) &&
                    newPts.ValueKind == JsonValueKind.Array &&
                    newPts.GetArrayLength() >= 2)
                    road.Nodes = newPts.EnumerateArray().Select(e => ParseVec(e)).ToList();
                NormalizeRoadWidth(road);
                RebuildRoadOnly(road); MarkDirty();
                return McpOk(RoadInfo(road));
            }
            case "create_road": return McpCreateRoad(p);
            case "generate_highway":
            {
                var from = PVec(p, "from");
                var to = PVec(p, "to", from + new Vector3(5000, 0, 0));
                var road = GenerateHighway(from, to,
                    PFloat(p, "width", 14f), PStr(p, "surface", "Asphalt HD"),
                    PStr(p, "name") == "" ? null : PStr(p, "name"));
                SetStatus($"AI/MCP: {road.Name} generated ({RoadLength(road):0}m).");
                return McpOk(RoadInfo(road));
            }
            case "add_prefab":
            {
                PushUndo();
                var pf = new PrefabData
                {
                    Name = PStr(p, "name", $"Prefab_{_prefabs.Count + 1:00}"),
                    Type = PStr(p, "type", "Cross"),
                    Center = PVec(p, "pos", PVec(p, "center")),
                    RotationY = PFloat(p, "rot", PFloat(p, "rotationY")),
                    ArmLength = PFloat(p, "armLength", 22f),
                    RoadWidth = PFloat(p, "roadWidth", 7f),
                    Semaphores = PBool(p, "semaphores"),
                    Surface = PStr(p, "surface", "Asphalt"),
                };
                _prefabs.Add(pf); _currentPrefab = pf;
                RebuildPrefabs(); UpdateStreaming(true); MarkDirty();
                return McpOk(new Dictionary<string, object>
                    { ["name"] = pf.Name, ["index"] = _prefabs.Count - 1, ["pos"] = Arr(pf.Center) });
            }
            case "add_patch":
            {
                PushUndo();
                var pa = new PatchData
                {
                    Name = PStr(p, "name", $"Patch_{_patches.Count + 1:00}"),
                    Center = PVec(p, "pos", PVec(p, "center")),
                    SizeX = PFloat(p, "sizeX", 40f), SizeZ = PFloat(p, "sizeZ", 30f),
                    RotationY = PFloat(p, "rot", PFloat(p, "rotationY")),
                    MaterialName = PStr(p, "material", "Grass"),
                    VegetationDensity = PFloat(p, "vegetation", 40f),
                };
                if (p.TryGetProperty("heights", out var h) && h.ValueKind == JsonValueKind.Array)
                {
                    var hs = h.EnumerateArray().Select(e => (float)e.GetDouble()).ToArray();
                    if (hs.Length == 9) pa.Heights = hs;
                }
                _patches.Add(pa); _currentPatch = pa;
                RebuildPatches(); UpdateStreaming(true); MarkDirty();
                return McpOk(new Dictionary<string, object>
                    { ["name"] = pa.Name, ["index"] = _patches.Count - 1, ["pos"] = Arr(pa.Center) });
            }
            case "add_terrain":
            {
                PushUndo();
                var t = AddTerrain(PVec(p, "pos", PVec(p, "center")),
                    PFloat(p, "sizeX", PFloat(p, "size", 120f)),
                    PFloat(p, "sizeZ", PFloat(p, "size", 120f)),
                    (int)PFloat(p, "resX", PFloat(p, "resolution", 65f)),
                    (int)PFloat(p, "resZ", PFloat(p, "resolution", 65f)),
                    PStr(p, "name") == "" ? null : PStr(p, "name"));
                if (p.TryGetProperty("rot", out _))
                {
                    t.RotationY = PFloat(p, "rot");
                    RebuildTerrain(t);
                }
                UpdateStreaming(true); MarkDirty(); MarkHierarchyDirty();
                SetStatus($"AI/MCP: {t.Name} terrain added ({t.SizeX:0}x{t.SizeZ:0}m, {t.ResX}x{t.ResZ}).");
                return McpOk(TerrainInfo(t));
            }
            case "sculpt_terrain":
            case "paint_terrain":
            {
                var t = FindTerrain(p);
                if (t == null)
                    return McpError("terrain not found (add_terrain age, ba index/name dao)");
                PushUndo();
                string mode = cmd == "paint_terrain" ? "Paint"
                    : PStr(p, "mode", "Raise");
                int layer = (int)PFloat(p, "layer", -1);
                if (layer < 0)
                {
                    string layerName = PStr(p, "layerName", PStr(p, "paint", "Grass"));
                    layer = Math.Max(0, Array.FindIndex(TerrainPaintLayers,
                        l => string.Equals(l, layerName,
                            StringComparison.OrdinalIgnoreCase)));
                }
                var center = PVec(p, "center", PVec(p, "pos", t.Center));
                float flatten = p.TryGetProperty("flattenHeight", out _)
                    ? PFloat(p, "flattenHeight") - t.Center.Y : float.NaN;
                int changed = ApplyTerrainBrush(t, center, mode,
                    PFloat(p, "radius", 14f), PFloat(p, "strength", 1.2f),
                    layer, flatten);
                RebuildTerrain(t);
                UpdateStreaming(true); MarkDirty();
                var info = TerrainInfo(t);
                info["mode"] = mode;
                info["changed"] = changed;
                info["center"] = Arr(center);
                SetStatus($"AI/MCP: {t.Name} {mode} brush, {changed} vertices/cells changed.");
                return McpOk(info);
            }
            case "place_model":
            {
                string asset = PStr(p, "asset", PStr(p, "name"));
                var def = _assetDefs.FirstOrDefault(d =>
                    string.Equals(d.Name, asset, StringComparison.OrdinalIgnoreCase));
                if (def == null)
                    return McpError($"unknown asset '{asset}'. list_assets diye naam dekho " +
                                    $"(e.g. {string.Join(", ", _assetDefs.Take(5).Select(d => d.Name))}...)");
                PushUndo();
                var placed = PlaceAsset(def, PVec(p, "pos"),
                    PFloat(p, "rot", PFloat(p, "rotationY")),
                    PFloat(p, "scale", def.Scale));
                if (placed == null) return McpError("asset load failed: " + def.Name);
                UpdateStreaming(true); MarkDirty();
                return McpOk(new Dictionary<string, object>
                {
                    ["asset"] = def.Name, ["index"] = _placedAssets.Count - 1,
                    ["pos"] = Arr(placed.Pos),
                    ["missing"] = placed.IsPlaceholder,
                });
            }
            case "add_sign":
            {
                PushUndo();
                var sign = new SignData
                {
                    Pos = PVec(p, "pos"), RotY = PFloat(p, "rot"),
                    Text = PStr(p, "text", "Sign"),
                };
                _signs.Add(sign); RebuildSign(sign);
                UpdateStreaming(true); MarkDirty();
                return McpOk(new Dictionary<string, object>
                    { ["index"] = _signs.Count - 1, ["text"] = sign.Text, ["pos"] = Arr(sign.Pos) });
            }
            case "add_trigger":
            {
                PushUndo();
                var t = new TriggerData
                {
                    Name = PStr(p, "name", $"Trigger_{_triggers.Count + 1:00}"),
                    Type = PStr(p, "type", "Area"), Pos = PVec(p, "pos"),
                    Size = PVec(p, "size", new Vector3(20, 6, 20)),
                    RotY = PFloat(p, "rot"),
                };
                _triggers.Add(t); RebuildTrigger(t);
                UpdateStreaming(true); MarkDirty();
                return McpOk(new Dictionary<string, object>
                    { ["name"] = t.Name, ["index"] = _triggers.Count - 1, ["pos"] = Arr(t.Pos) });
            }
            case "add_water":
            {
                PushUndo();
                var w = new WaterData
                {
                    Name = PStr(p, "name", $"Water_{_waters.Count + 1:00}"),
                    Preset = PStr(p, "preset", "Pond"), Pos = PVec(p, "pos"),
                    SizeX = PFloat(p, "sizeX", 40f), SizeZ = PFloat(p, "sizeZ", 30f),
                    RotY = PFloat(p, "rot"),
                };
                _waters.Add(w); RebuildWater(w);
                UpdateStreaming(true); MarkDirty();
                return McpOk(new Dictionary<string, object>
                    { ["name"] = w.Name, ["index"] = _waters.Count - 1, ["pos"] = Arr(w.Pos) });
            }
            case "set_road_texture":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found (name ba index dao)");
                PushUndo();
                if (PStr(p, "surface") != "") road.Surface = PStr(p, "surface");
                if (p.TryGetProperty("customTexture", out _)) road.CustomTexture = PStr(p, "customTexture");
                if (p.TryGetProperty("tint", out _)) road.TintHex = PStr(p, "tint");
                if (p.TryGetProperty("texScale", out _)) road.TexScale = PFloat(p, "texScale", 1f);
                RebuildRoadOnly(road); MarkDirty();
                return McpOk(RoadInfo(road));
            }
            case "set_model_texture":
            case "set_model_tint":
            {
                int idx = (int)PFloat(p, "index", -1);
                PlacedAsset placed = idx >= 0 && idx < _placedAssets.Count
                    ? _placedAssets[idx]
                    : _placedAssets.FirstOrDefault(a =>
                        string.Equals(a.DefName, PStr(p, "asset"),
                            StringComparison.OrdinalIgnoreCase));
                if (placed == null) return McpError("placed model not found (index ba asset dao)");
                PushUndo();
                if (p.TryGetProperty("texturePath", out _)) placed.TexturePath = PStr(p, "texturePath");
                if (p.TryGetProperty("customTexture", out _)) placed.TexturePath = PStr(p, "customTexture");
                if (p.TryGetProperty("tint", out _)) placed.TintHex = PStr(p, "tint");
                if (p.TryGetProperty("texScale", out _)) placed.TexScale = PFloat(p, "texScale", 1f);
                RebuildPlacedNode(placed); UpdateStreaming(true); MarkDirty();
                return McpOk(new Dictionary<string, object>
                {
                    ["asset"] = placed.DefName, ["index"] = _placedAssets.IndexOf(placed),
                    ["tint"] = placed.TintHex, ["texturePath"] = placed.TexturePath,
                });
            }
            case "move_object": return McpMoveObject(p);
            case "delete_object": return McpDeleteObject(p);
            case "save_map":
            {
                var (pathOk, path, pathErr) = McpCheckPath(
                    PStr(p, "path"), new[] { ".bdmap" }, PBool(p, "confirm"));
                if (!pathOk) return McpError(pathErr);
                if (File.Exists(path) && _mcpPermission == "Edit" &&
                    !PBool(p, "confirm"))
                    return McpError("permission denied: file already ache, " +
                        "overwrite korte confirm:true lagbe ba Full permission: " + path);
                SaveMap(path);
                return File.Exists(path)
                    ? McpOk(new Dictionary<string, object>
                        { ["path"] = path, ["bytes"] = new FileInfo(path).Length })
                    : McpError("save failed: " + path);
            }
            case "load_map":
            {
                var (pathOk, path, pathErr) = McpCheckPath(
                    PStr(p, "path"), new[] { ".bdmap" }, PBool(p, "confirm"));
                if (!pathOk) return McpError(pathErr);
                if (!File.Exists(path)) return McpError("file nai: " + path);
                LoadMap(path);
                UpdateStreaming(true);
                return McpOk(MapInfo());
            }
            case "export_map":
            {
                string format = PStr(p, "format", "bdmap").ToLowerInvariant();
                var exts = format switch
                {
                    "glb" or "collision-glb" => new[] { ".glb" },
                    "obj" or "collision-obj" => new[] { ".obj" },
                    "png" => new[] { ".png" },
                    "json" => new[] { ".json" },
                    "sectorpack" => new[] { ".sectorpack" },
                    "unitypack" => new[] { ".unitypack" },
                    "unrealpack" => new[] { ".unrealpack" },
                    "godotpack" => new[] { ".godotpack" },
                    _ => new[] { ".bdmap" },
                };
                var (pathOk, path, pathErr) = McpCheckPath(
                    PStr(p, "path"), exts, PBool(p, "confirm"));
                if (!pathOk) return McpError(pathErr);
                if (File.Exists(path) && _mcpPermission == "Edit" &&
                    !PBool(p, "confirm"))
                    return McpError("permission denied: export file already ache, " +
                        "overwrite korte confirm:true lagbe ba Full permission: " + path);
                WithAllVisible(() =>
                {
                    switch (format)
                    {
                        case "glb": ExportGlb(path); break;
                        case "obj": ExportObj(path); break;
                        case "png": ExportTopPng(path); break;
                        case "json": File.WriteAllText(path, Snapshot()); break;
                        case "sectorpack": ExportSectors(path); break;
                        case "unitypack": ExportUnityPack(path); break;
                        case "unrealpack": ExportUnrealPack(path); break;
                        case "godotpack": ExportGodotPack(path); break;
                        case "collision-glb": ExportCollisionGlb(path); break;
                        case "collision-obj": ExportCollisionObj(path); break;
                        default: ExportBdmap(path); break;
                    }
                });
                return File.Exists(path)
                    ? McpOk(new Dictionary<string, object>
                        { ["format"] = format, ["path"] = path, ["bytes"] = new FileInfo(path).Length })
                    : McpError("export failed: " + path);
            }
            case "screenshot":
            {
                var (pathOk, path, pathErr) = McpCheckPath(
                    PStr(p, "path", "user://mcp_screenshot.png"),
                    new[] { ".png" }, PBool(p, "confirm"));
                if (!pathOk) return McpError(pathErr);
                var img = GetViewport().GetTexture()?.GetImage();
                if (img == null) return McpError("screenshot unavailable (headless?)");
                var err = img.SavePng(path);
                return err == Error.Ok
                    ? McpOk(new Dictionary<string, object>
                        { ["path"] = path, ["width"] = img.GetWidth(), ["height"] = img.GetHeight() })
                    : McpError("screenshot save failed: " + err);
            }
            case "set_road_markings":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found (name ba index dao)");
                PushUndo();
                road.Markings = null; // legacy settings override pro entries
                if (PStr(p, "center") != "") road.MarkCenter = PStr(p, "center");
                if (PStr(p, "centerColor") != "") road.MarkCenterColor = PStr(p, "centerColor");
                if (p.TryGetProperty("edge", out _)) road.MarkEdge = PBool(p, "edge", true);
                if (PStr(p, "edgeColor") != "") road.MarkEdgeColor = PStr(p, "edgeColor");
                if (p.TryGetProperty("lanes", out _))
                { road.MarkLanes = (int)PFloat(p, "lanes"); road.LaneCount = road.MarkLanes; NormalizeRoadWidth(road); }
                if (PStr(p, "arrows") != "") road.MarkArrows = PStr(p, "arrows");
                if (p.TryGetProperty("arrowInterval", out _))
                    road.MarkArrowInterval = PFloat(p, "arrowInterval", 50f);
                if (p.TryGetProperty("stopLine", out _)) road.MarkStopLine = PBool(p, "stopLine", true);
                RebuildRoadOnly(road); MarkDirty();
                var info = RoadInfo(road);
                info["markings"] = new Dictionary<string, object>
                {
                    ["center"] = road.MarkCenter, ["centerColor"] = road.MarkCenterColor,
                    ["edge"] = road.MarkEdge, ["edgeColor"] = road.MarkEdgeColor,
                    ["lanes"] = RoadLanes(road), ["arrows"] = road.MarkArrows,
                    ["arrowInterval"] = road.MarkArrowInterval,
                    ["stopLine"] = road.MarkStopLine,
                };
                return McpOk(info);
            }
            case "add_zebra_crossing":
            {
                var crossing = AddCrossing(PVec(p, "pos"), PFloat(p, "rot"),
                    PFloat(p, "width", 7f), PFloat(p, "length", 3f));
                return McpOk(new Dictionary<string, object>
                {
                    ["index"] = _crossings.Count - 1, ["pos"] = Arr(crossing.Pos),
                    ["rot"] = crossing.RotY, ["width"] = crossing.Width,
                });
            }
            case "add_marking":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found (name ba index dao)");
                string type = PStr(p, "type");
                if (!MarkingTypes.Contains(type))
                    return McpError($"unknown marking type '{type}'. Types: {string.Join(", ", MarkingTypes)}");
                PushUndo();
                var m = DefaultMarking(type);
                if (PStr(p, "color") != "") m.Color = PStr(p, "color");
                if (PStr(p, "side") != "") m.Side = PStr(p, "side");
                if (p.TryGetProperty("width", out _)) m.Width = PFloat(p, "width", m.Width);
                if (p.TryGetProperty("dashOn", out _)) m.DashOn = PFloat(p, "dashOn", m.DashOn);
                if (p.TryGetProperty("dashOff", out _)) m.DashOff = PFloat(p, "dashOff", m.DashOff);
                if (p.TryGetProperty("offset", out _)) m.Offset = PFloat(p, "offset");
                if (p.TryGetProperty("startDist", out _)) m.StartDist = PFloat(p, "startDist");
                if (p.TryGetProperty("endDist", out _)) m.EndDist = PFloat(p, "endDist");
                if (p.TryGetProperty("interval", out _)) m.Interval = PFloat(p, "interval", m.Interval);
                if (p.TryGetProperty("opacity", out _)) m.Opacity = PFloat(p, "opacity", 1f);
                if (p.TryGetProperty("worn", out _)) m.Worn = PFloat(p, "worn", m.Worn);
                if (p.TryGetProperty("reflective", out _)) m.Reflective = PBool(p, "reflective");
                if (p.TryGetProperty("reverse", out _)) m.Reverse = PBool(p, "reverse");
                EnsureMarkings(road).Add(m);
                RebuildRoadOnly(road); MarkDirty();
                return McpOk(new Dictionary<string, object>
                {
                    ["road"] = road.Name, ["markingId"] = m.Id,
                    ["type"] = m.Type, ["count"] = road.Markings.Count,
                });
            }
            case "list_markings":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found (name ba index dao)");
                return McpOk(new Dictionary<string, object>
                {
                    ["road"] = road.Name,
                    ["markings"] = (road.Markings ?? new List<MarkingEntry>())
                        .Select(m => new Dictionary<string, object>
                        {
                            ["id"] = m.Id, ["type"] = m.Type,
                            ["color"] = m.Color, ["side"] = m.Side,
                            ["width"] = m.Width, ["dashOn"] = m.DashOn,
                            ["dashOff"] = m.DashOff, ["offset"] = m.Offset,
                            ["startDist"] = m.StartDist, ["endDist"] = m.EndDist,
                            ["interval"] = m.Interval, ["opacity"] = m.Opacity,
                            ["worn"] = m.Worn, ["reflective"] = m.Reflective,
                            ["reverse"] = m.Reverse,
                        }).ToList(),
                    ["roadside"] = (road.Roadside ?? new List<RoadsideEntry>())
                        .Select(e => new Dictionary<string, object>
                        {
                            ["id"] = e.Id, ["type"] = e.Type,
                            ["side"] = e.Side, ["offset"] = e.Offset,
                            ["spacing"] = e.Spacing, ["density"] = e.Density,
                            ["startDist"] = e.StartDist, ["endDist"] = e.EndDist,
                        }).ToList(),
                    ["legacy"] = road.Markings == null,
                });
            }
            case "set_roadside":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found (name ba index dao)");
                string type = PStr(p, "type");
                if (!RoadsideTypes.Contains(type))
                    return McpError($"unknown roadside type '{type}'. Types: {string.Join(", ", RoadsideTypes)}");
                PushUndo();
                var e = DefaultRoadside(type);
                if (PStr(p, "side") != "") e.Side = PStr(p, "side");
                if (p.TryGetProperty("offset", out _)) e.Offset = PFloat(p, "offset", e.Offset);
                if (p.TryGetProperty("spacing", out _)) e.Spacing = PFloat(p, "spacing", e.Spacing);
                if (p.TryGetProperty("density", out _)) e.Density = PFloat(p, "density", 1f);
                if (p.TryGetProperty("jitter", out _)) e.Jitter = PFloat(p, "jitter");
                if (p.TryGetProperty("startDist", out _)) e.StartDist = PFloat(p, "startDist");
                if (p.TryGetProperty("endDist", out _)) e.EndDist = PFloat(p, "endDist");
                if (PBool(p, "replace"))
                    EnsureRoadside(road).RemoveAll(x => x.Type == type);
                EnsureRoadside(road).Add(e);
                RebuildRoadOnly(road); MarkDirty();
                return McpOk(new Dictionary<string, object>
                {
                    ["road"] = road.Name, ["roadsideId"] = e.Id,
                    ["type"] = e.Type, ["count"] = road.Roadside.Count,
                });
            }
            case "apply_bd_preset":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found (name ba index dao)");
                string preset = PStr(p, "preset");
                if (!BdRoadPresets.Contains(preset))
                    return McpError($"unknown preset '{preset}'. Presets: {string.Join(", ", BdRoadPresets)}");
                ApplyBdPreset(road, preset);
                return McpOk(new Dictionary<string, object>
                {
                    ["road"] = road.Name, ["preset"] = preset,
                    ["markings"] = road.Markings.Count,
                    ["roadside"] = road.Roadside.Count,
                });
            }
            case "paint_scatter":
            {
                // mode: asset (default) / Tree / Bush / Grass / village
                string mode = PStr(p, "mode", "asset");
                var center = PVec(p, "pos");
                float radius = PFloat(p, "radius", 14f);
                int count = (int)PFloat(p, "count", 24f);
                int seed = (int)PFloat(p, "seed", 1234f);
                PushUndo();
                if (mode is "Tree" or "Bush" or "Grass")
                {
                    var a = PaintVegArea(mode, center, radius,
                        PFloat(p, "density", 1f),
                        PStr(p, "species", "Mix"), seed);
                    MarkDirty();
                    return McpOk(new Dictionary<string, object>
                    {
                        ["mode"] = mode, ["areaId"] = a.Id,
                        ["instances"] = VegAreaCount(a),
                        ["areas"] = _vegAreas.Count,
                    });
                }
                if (mode == "village")
                {
                    int nv = PlaceVillageCluster(center, radius, count, seed);
                    MarkDirty();
                    return McpOk(new Dictionary<string, object>
                        { ["mode"] = mode, ["placed"] = nv });
                }
                string asset = PStr(p, "asset", PStr(p, "name", "bd_tree"));
                var def = FindDef(asset);
                if (def == null)
                    return McpError($"unknown asset '{asset}'. list_assets diye naam dekho");
                int n = ScatterAssets(def, center, radius, count,
                    PFloat(p, "spacing", 4f), seed,
                    !p.TryGetProperty("alignSurface", out _)
                        || PBool(p, "alignSurface", true));
                MarkDirty();
                return McpOk(new Dictionary<string, object>
                {
                    ["mode"] = "asset", ["asset"] = def.Name,
                    ["placed"] = n, ["totalPlaced"] = _placedAssets.Count,
                });
            }
            case "place_building_row":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found (name ba index dao)");
                string[] names = PStr(p, "assets") != ""
                    ? PStr(p, "assets").Split(',',
                        StringSplitOptions.RemoveEmptyEntries |
                        StringSplitOptions.TrimEntries)
                    : new[] { "bd_concrete_building", "bd_brick_house",
                              "bd_shop", "bd_market_stall", "bd_tin_house" };
                PushUndo();
                int n = PlaceBuildingRow(road, names,
                    PStr(p, "side", "Both"),
                    PFloat(p, "spacing", 17f), PFloat(p, "setback", 7f),
                    PFloat(p, "jitter", 2f), (int)PFloat(p, "seed", 99f));
                MarkDirty();
                return McpOk(new Dictionary<string, object>
                {
                    ["road"] = road.Name, ["placed"] = n,
                    ["totalPlaced"] = _placedAssets.Count,
                });
            }
            case "set_road_type":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found (name ba index dao)");
                string cls = PStr(p, "roadClass", PStr(p, "class"));
                if (!RoadClasses.Contains(cls))
                    return McpError($"unknown road class '{cls}'. Classes: {string.Join(", ", RoadClasses)}");
                ApplyRoadClass(road, cls);
                return McpOk(new Dictionary<string, object>
                {
                    ["road"] = road.Name, ["roadClass"] = road.RoadClass,
                    ["laneConfig"] = road.LaneConfig,
                    ["divided"] = road.Divided,
                    ["lanes"] = road.Lanes.Count,
                    ["width"] = Math.Round(road.Width, 2),
                    ["totalWidth"] = Math.Round(CrossTotalWidth(road), 2),
                });
            }
            case "set_lane_config":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found (name ba index dao)");
                PushUndo(); EnsureLanes(road);
                string cfg = PStr(p, "config", PStr(p, "laneConfig"));
                if (cfg != "")
                {
                    if (!LaneConfigs.Contains(cfg))
                        return McpError($"unknown lane config '{cfg}'. Configs: {string.Join(", ", LaneConfigs)}");
                    if (cfg != "Custom")
                        road.Lanes = LanesForConfig(cfg,
                            road.Lanes.FirstOrDefault()?.SpeedLimit ?? 60);
                    road.LaneConfig = cfg;
                }
                if (p.TryGetProperty("divided", out _))
                    road.Divided = PBool(p, "divided");
                if (p.TryGetProperty("medianWidth", out _))
                    road.MedianWidth = PFloat(p, "medianWidth");
                if (p.TryGetProperty("medianBarrier", out _))
                    road.MedianBarrier = PBool(p, "medianBarrier");
                if (p.TryGetProperty("shoulderLeft", out _))
                    road.ShoulderLeft = PFloat(p, "shoulderLeft");
                if (p.TryGetProperty("shoulderRight", out _))
                    road.ShoulderRight = PFloat(p, "shoulderRight");
                // per-lane edit: laneIndex + laneType/laneWidth/direction
                if (p.TryGetProperty("laneIndex", out _))
                {
                    int li = (int)PFloat(p, "laneIndex");
                    if (li < 0 || li >= road.Lanes.Count)
                        return McpError($"laneIndex {li} out of range 0..{road.Lanes.Count - 1}");
                    var lane = road.Lanes[li];
                    string lt = PStr(p, "laneType");
                    if (lt != "")
                    {
                        if (!LaneTypes.Contains(lt))
                            return McpError($"unknown lane type '{lt}'. Types: {string.Join(", ", LaneTypes)}");
                        lane.Type = lt;
                    }
                    if (p.TryGetProperty("laneWidth", out _))
                        lane.Width = PFloat(p, "laneWidth");
                    if (PStr(p, "direction") != "")
                        lane.Direction = PStr(p, "direction");
                    if (p.TryGetProperty("speedLimit", out _))
                        lane.SpeedLimit = (int)PFloat(p, "speedLimit");
                    if (p.TryGetProperty("enabled", out _))
                        lane.Enabled = PBool(p, "enabled");
                    road.LaneConfig = "Custom";
                }
                if (PBool(p, "autoMarkings")) AutoMarkingsFromLanes(road);
                NormalizeRoadWidth(road); RebuildRoadOnly(road); MarkDirty();
                return McpOk(new Dictionary<string, object>
                {
                    ["road"] = road.Name, ["laneConfig"] = road.LaneConfig,
                    ["divided"] = road.Divided, ["lanes"] = road.Lanes.Count,
                    ["width"] = Math.Round(road.Width, 2),
                    ["totalWidth"] = Math.Round(CrossTotalWidth(road), 2),
                });
            }

            case "connect_endpoints":
            case "connect_points":
            case "create_connection":
            {
                string ctype = cmd == "connect_endpoints"
                    ? "EndpointBridge"
                    : cmd == "connect_points" ? "MultiPoint"
                    : PStr(p, "type");
                if (ctype == "MultiPoint")
                {
                    var mpoints = new List<(RoadData, int)>();
                    var marms = new List<MultiArm>();
                    if (p.TryGetProperty("points", out var parr) &&
                        parr.ValueKind == JsonValueKind.Array)
                        foreach (var el in parr.EnumerateArray())
                        {
                            if (el.ValueKind != JsonValueKind.Object)
                                continue;
                            var rd = RoadByName(PStr(el, "road",
                                PStr(el, "name")));
                            if (rd == null) continue;
                            int nd = (int)PFloat(el, "node",
                                PFloat(el, "index",
                                    rd.Nodes.Count - 1));
                            mpoints.Add((rd, nd));
                            marms.Add(new MultiArm
                            {
                                LeftFlare = PFloat(el, "leftFlare",
                                    PFloat(p, "leftFlare", -1f)),
                                RightFlare = PFloat(el, "rightFlare",
                                    PFloat(p, "rightFlare", -1f)),
                                LeftWidthAdd = PFloat(el, "leftWidth",
                                    PFloat(p, "leftWidth", 0f)),
                                RightWidthAdd = PFloat(el,
                                    "rightWidth",
                                    PFloat(p, "rightWidth", 0f)),
                                SideMode = PStr(el, "sideMode",
                                    PStr(p, "sideMode", "Both")),
                            });
                        }
                    var mc = ConnectPoints(mpoints, pushUndo: true,
                        PFloat(p, "cornerRadius", 10f),
                        PFloat(p, "hubRadius", 0f),
                        PBool(p, "crossingMarkings", true), marms);
                    if (mc == null)
                        return McpError("connect_points: kompokkhe " +
                            "2 ta valid {road,node} point dao");
                    var mArms = ResolveMultiArms(mc, out var mHub);
                    return McpOk(new Dictionary<string, object>
                    {
                        ["id"] = mc.Id, ["type"] = mc.Type,
                        ["points"] = mc.Arms.Count,
                        ["hub"] = new[] { Math.Round(mHub.X, 2),
                            Math.Round(mHub.Y, 2),
                            Math.Round(mHub.Z, 2) },
                        ["hubRadius"] = Math.Round(
                            MultiHubRadius(mc, mArms, mHub), 2),
                        ["arms"] = mArms.Select(g =>
                        {
                            var mm = MultiArmMetric(mc, g, mHub);
                            return new Dictionary<string, object>
                            {
                                ["road"] = g.Road.Name,
                                ["node"] = g.Idx,
                                ["length"] = Math.Round(mm.Length, 2),
                                ["coverage"] = Math.Round(
                                    mm.Coverage, 4),
                                ["gap"] = Math.Round(mm.Gap, 4),
                                ["elevDelta"] = Math.Round(
                                    mm.ElevDelta, 4),
                            };
                        }).ToList(),
                        ["connections"] = _connections.Count,
                    });
                }
                if (ctype == "EndpointBridge")
                {
                    var fromR = RoadByName(PStr(p, "fromRoad",
                        PStr(p, "road", PStr(p, "name"))));
                    var toR = RoadByName(PStr(p, "toRoad",
                        PStr(p, "connectingRoad", PStr(p, "connecting"))));
                    if (fromR == null || toR == null)
                        return McpError("connect_endpoints: fromRoad/toRoad dao (road name)");
                    int fn = (int)PFloat(p, "fromNode",
                        fromR.Nodes.Count - 1);
                    int tn = (int)PFloat(p, "toNode", 0);
                    var bc = ConnectEndpoints(fromR, fn, toR, tn,
                        pushUndo: true,
                        PFloat(p, "cornerRadius", 10f),
                        PFloat(p, "leftFlare", -1f),
                        PFloat(p, "rightFlare", -1f),
                        PFloat(p, "leftWidth", 0f),
                        PFloat(p, "rightWidth", 0f),
                        PStr(p, "sideMode", "Both"),
                        PBool(p, "crossingMarkings", true));
                    if (bc == null)
                        return McpError("connect_endpoints: same point / invalid node");
                    var bm = BridgeGapMetric(bc);
                    return McpOk(new Dictionary<string, object>
                    {
                        ["id"] = bc.Id, ["type"] = bc.Type,
                        ["fromRoad"] = bc.FromRoad,
                        ["fromNode"] = bc.FromNode,
                        ["toRoad"] = bc.ToRoad, ["toNode"] = bc.ToNode,
                        ["bridgeLength"] = Math.Round(bm.Length, 2),
                        ["coverage"] = Math.Round(bm.Coverage, 4),
                        ["elevDelta"] = Math.Round(bm.ElevDelta, 4),
                        ["leftFlare"] = bc.LeftFlare,
                        ["rightFlare"] = bc.RightFlare,
                        ["leftWidth"] = bc.LeftWidthAdd,
                        ["rightWidth"] = bc.RightWidthAdd,
                        ["sideMode"] = bc.BridgeSideMode,
                        ["connections"] = _connections.Count,
                    });
                }
                if (!ConnectionTypes.Contains(ctype))
                    return McpError($"unknown connection type '{ctype}'. Types: {string.Join(", ", ConnectionTypes)}");
                var main = FindRoad(p);
                if (main == null)
                    return McpError("main road not found (road/name/index dao)");
                string connecting = PStr(p, "connectingRoad",
                    PStr(p, "connecting"));
                if (connecting != "" && RoadByName(connecting) == null)
                    return McpError($"connecting road '{connecting}' nai");
                var conn = CreateConnection(ctype, main.Name, connecting,
                    PStr(p, "side", "Right"),
                    PFloat(p, "startDistance", 60f),
                    PFloat(p, "laneLength", 90f),
                    PFloat(p, "taperLength", 45f),
                    PFloat(p, "laneWidth", 3.5f),
                    PFloat(p, "lateralOffset"), pushUndo: true,
                    mainLaneCount: (int)PFloat(p, "mainLaneCount"),
                    rampLaneCount: Math.Max(1,
                        (int)PFloat(p, "rampLaneCount", 1f)),
                    mergeTargetLane: (int)PFloat(p, "mergeTargetLane"),
                    accelLaneWidth: PFloat(p, "accelLaneWidth"),
                    shoulderWidth: PFloat(p, "shoulderWidth"),
                    mergeStart: PFloat(p, "mergeStart"),
                    mergeEnd: PFloat(p, "mergeEnd"));
                if (conn == null) return McpError("connection banano jay nai");
                conn.MergeAngle = PFloat(p, "mergeAngle", 4f);
                return McpOk(new Dictionary<string, object>
                {
                    ["id"] = conn.Id, ["type"] = conn.Type,
                    ["mainRoad"] = conn.MainRoad,
                    ["connectingRoad"] = conn.ConnectingRoad,
                    ["side"] = conn.Side,
                    ["startDistance"] = conn.StartDistance,
                    ["mergePoint"] = conn.MergePoint,
                    ["mainLaneCount"] = conn.MainLaneCount,
                    ["rampLaneCount"] = conn.RampLaneCount,
                    ["mergeTargetLane"] = conn.MergeTargetLane,
                    ["accelLaneWidth"] = conn.AccelLaneWidth,
                    ["shoulderWidth"] = conn.ShoulderWidth,
                    ["mergeStart"] = conn.MergeStart,
                    ["mergeEnd"] = conn.MergeEnd,
                    ["connections"] = _connections.Count,
                });
            }
            case "list_connections":
            {
                return McpOk(new Dictionary<string, object>
                {
                    ["connections"] = _connections.Select(c =>
                        new Dictionary<string, object>
                        {
                            ["id"] = c.Id, ["type"] = c.Type,
                            ["mainRoad"] = c.MainRoad,
                            ["connectingRoad"] = c.ConnectingRoad,
                            ["side"] = c.Side,
                            ["startDistance"] = c.StartDistance,
                            ["laneLength"] = c.LaneLength,
                            ["taperLength"] = c.TaperLength,
                            ["mergePoint"] = c.MergePoint,
                            ["laneWidth"] = c.LaneWidth,
                            ["mainLaneCount"] = c.MainLaneCount,
                            ["rampLaneCount"] = c.RampLaneCount,
                            ["mergeTargetLane"] = c.MergeTargetLane,
                            ["accelLaneWidth"] = c.AccelLaneWidth,
                            ["shoulderWidth"] = c.ShoulderWidth,
                            ["mergeStart"] = c.MergeStart,
                            ["mergeEnd"] = c.MergeEnd,
                            ["bridgeMesh"] = c.BridgeMesh,
                            ["fromRoad"] = c.FromRoad,
                            ["fromNode"] = c.FromNode,
                            ["toRoad"] = c.ToRoad,
                            ["toNode"] = c.ToNode,
                            ["multiMesh"] = c.MultiMesh,
                            ["hubRadius"] = c.HubRadius,
                            ["arms"] = (c.Arms ?? new List<MultiArm>())
                                .Select(a =>
                                    new Dictionary<string, object>
                                    {
                                        ["road"] = a.Road,
                                        ["node"] = a.Node,
                                        ["leftFlare"] = a.LeftFlare,
                                        ["rightFlare"] = a.RightFlare,
                                        ["leftWidth"] = a.LeftWidthAdd,
                                        ["rightWidth"] =
                                            a.RightWidthAdd,
                                        ["sideMode"] = a.SideMode,
                                    }).ToList(),
                        }).ToList(),
                    ["count"] = _connections.Count,
                });
            }
            case "create_interchange":
            {
                string itype = PStr(p, "type");
                if (!InterchangeTypes.Contains(itype))
                    return McpError($"unknown interchange '{itype}'. Types: {string.Join(", ", InterchangeTypes)}");
                var centre = p.TryGetProperty("pos", out _)
                    ? PVec(p, "pos") : _camTarget;
                var (nr, nc) = CreateInterchange(itype, centre,
                    PFloat(p, "size", 260f), PFloat(p, "rot"));
                return McpOk(new Dictionary<string, object>
                {
                    ["type"] = itype, ["roadsAdded"] = nr,
                    ["connectionsAdded"] = nc,
                    ["totalRoads"] = _roads.Count,
                    ["totalConnections"] = _connections.Count,
                });
            }
            case "get_network_graph":
                return McpOk(NetworkGraphSummary());
            case "add_sign_template":
            {
                string tpl = PStr(p, "template");
                if (!SignTemplates.Contains(tpl))
                    return McpError($"unknown sign template '{tpl}'. Templates: {string.Join(", ", SignTemplates)}");
                PushUndo();
                var sign = AddSignTemplate(tpl, PVec(p, "pos"),
                    PFloat(p, "rot"), PStr(p, "text"), PStr(p, "text2"),
                    PFloat(p, "size", 1f), PFloat(p, "poleHeight", 3f));
                UpdateStreaming(true); MarkDirty();
                return McpOk(new Dictionary<string, object>
                {
                    ["template"] = tpl, ["index"] = _signs.Count - 1,
                    ["text"] = sign.Text, ["text2"] = sign.Text2,
                    ["pos"] = Arr(sign.Pos),
                });
            }
            case "set_road_lanes":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found (name ba index dao)");
                PushUndo();
                if (p.TryGetProperty("lanes", out _)) road.LaneCount = (int)PFloat(p, "lanes");
                if (p.TryGetProperty("laneCount", out _)) road.LaneCount = (int)PFloat(p, "laneCount");
                if (p.TryGetProperty("laneWidth", out _)) road.LaneWidth = PFloat(p, "laneWidth", 3.5f);
                if (p.TryGetProperty("shoulder", out _)) road.ShoulderWidth = PFloat(p, "shoulder");
                if (p.TryGetProperty("shoulderWidth", out _)) road.ShoulderWidth = PFloat(p, "shoulderWidth");
                if (p.TryGetProperty("widthFromLanes", out _)) road.WidthFromLanes = PBool(p, "widthFromLanes");
                if (p.TryGetProperty("arrowsPerLane", out _)) road.LaneArrowsPerLane = PBool(p, "arrowsPerLane");
                NormalizeRoadWidth(road);
                RebuildRoadOnly(road); MarkDirty();
                var info = RoadInfo(road);
                info["lanes"] = RoadLanes(road);
                info["laneWidth"] = EffectiveLaneWidth(road);
                info["shoulderWidth"] = road.ShoulderWidth;
                info["widthFromLanes"] = road.WidthFromLanes;
                return McpOk(info);
            }
            case "set_road_bank":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found (name ba index dao)");
                PushUndo();
                if (p.TryGetProperty("bank", out _)) road.BankAngleDeg = PFloat(p, "bank");
                if (p.TryGetProperty("bankAngleDeg", out _)) road.BankAngleDeg = PFloat(p, "bankAngleDeg");
                if (p.TryGetProperty("autoBank", out _)) road.AutoBank = PBool(p, "autoBank");
                NormalizeRoadWidth(road);
                RebuildRoadOnly(road); MarkDirty();
                var info = RoadInfo(road);
                info["bankAngleDeg"] = road.BankAngleDeg;
                info["autoBank"] = road.AutoBank;
                return McpOk(info);
            }
            case "split_road":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found (name ba index dao)");
                int nodeIndex = (int)PFloat(p, "nodeIndex", road.Nodes.Count / 2);
                if (!SplitRoadAtNode(road, nodeIndex))
                    return McpError("split hobe na: majher node index dao (1..nodes-2)");
                return McpOk(new Dictionary<string, object>
                {
                    ["roads"] = _roads.Count,
                    ["first"] = RoadInfo(road),
                    ["second"] = RoadInfo(_currentRoad),
                });
            }
            case "merge_roads":
            {
                var a = FindRoad(p);
                RoadData b = null;
                int bi = (int)PFloat(p, "otherIndex", -1);
                if (bi >= 0 && bi < _roads.Count) b = _roads[bi];
                else if (PStr(p, "other") != "")
                    b = _roads.FirstOrDefault(r => string.Equals(
                        r.Name, PStr(p, "other"), StringComparison.OrdinalIgnoreCase));
                if (a == null || b == null)
                    return McpError("merge: index/name + otherIndex/other dao");
                if (!MergeRoads(a, b))
                    return McpError("merge hobe na: road matha 30m-er moddhe thakte hobe");
                return McpOk(RoadInfo(a));
            }
            case "set_quality":
                ApplyQuality(PStr(p, "quality", "Medium"));
                RebuildRoads(); RebuildPatches(); SaveSettings();
                return McpOk(MapInfo());
            case "set_streaming":
                SetStreamingMode(PStr(p, "mode", "Medium"));
                SaveSettings();
                return McpOk(MapInfo());
            case "set_object_flags":
            {
                var it = SelItemByKindIndex(PStr(p, "kind", "model"),
                    (int)PFloat(p, "index", -1));
                if (it == null)
                    return McpError("object not found (kind + index from list_objects dao)");
                PushUndo();
                SetItemFlags(it,
                    hidden: p.TryGetProperty("hidden", out _)
                        ? PBool(p, "hidden") : null,
                    locked: p.TryGetProperty("locked", out _)
                        ? PBool(p, "locked") : null,
                    layer: p.TryGetProperty("layer", out _)
                        ? PStr(p, "layer") : null,
                    group: p.TryGetProperty("group", out _)
                        ? PStr(p, "group") : null);
                if (ItemLocked(it) && _multiSel.Contains(it))
                    SetMultiSelection(_multiSel.Where(x => !x.Equals(it)),
                        announce: false);
                UpdateStreaming(true); MarkDirty(); MarkHierarchyDirty();
                SetStatus($"AI/MCP: {ItemName(it)} flags layer={ItemLayer(it)} " +
                          $"hidden={ItemHidden(it)} locked={ItemLocked(it)}.");
                return McpOk(ItemFlagsInfo(it));
            }
            case "select_objects":
            {
                var items = new List<SelItem>();
                int skippedLocked = 0;
                void AddSel(string kind, int index)
                {
                    var it = SelItemByKindIndex(kind, index);
                    if (it == null) return;
                    if (ItemLocked(it)) { skippedLocked++; return; }
                    if (!items.Contains(it)) items.Add(it);
                }
                if (p.TryGetProperty("items", out var arr)
                    && arr.ValueKind == JsonValueKind.Array)
                    foreach (var e in arr.EnumerateArray())
                        AddSel(PStr(e, "kind", "model"),
                            (int)PFloat(e, "index", -1));
                else if (p.TryGetProperty("indices", out var idxArr)
                    && idxArr.ValueKind == JsonValueKind.Array)
                    foreach (var e in idxArr.EnumerateArray())
                        if (e.ValueKind == JsonValueKind.Number)
                            AddSel(PStr(p, "kind", "model"), (int)e.GetDouble());
                SetMultiSelection(items);
                return McpOk(new Dictionary<string, object>
                {
                    ["selected"] = items.Select(ItemFlagsInfo).ToList(),
                    ["count"] = items.Count,
                    ["skippedLocked"] = skippedLocked,
                });
            }
            case "set_camera":
                _camTarget = PVec(p, "target", _camTarget);
                if (p.TryGetProperty("dist", out _))
                    _camDist = Mathf.Clamp(PFloat(p, "dist", _camDist), 4f, 2000f);
                UpdateCamera(); UpdateStreaming(true);
                return McpOk(MapInfo());
            default:
                return McpError($"unknown command '{cmd}'. Commands: {string.Join(", ", McpCommands)}");
        }
    }

    Dictionary<string, object> MapInfo() => new()
    {
        ["editor"] = "BD Map Editor", ["version"] = AppVersion,
        ["roads"] = _roads.Count, ["prefabs"] = _prefabs.Count,
        ["patches"] = _patches.Count, ["placedModels"] = _placedAssets.Count,
        ["signs"] = _signs.Count, ["triggers"] = _triggers.Count,
        ["waters"] = _waters.Count, ["crossings"] = _crossings.Count,
        ["terrains"] = _terrains.Count, ["libraryAssets"] = _assetDefs.Count,
        ["quality"] = _quality, ["streaming"] = _streamingMode,
        ["streamingRadius"] = StreamingRadius,
        ["sectorsLoaded"] = _sectorsLoaded, ["sectorsTotal"] = _sectorsTotal,
        ["cameraTarget"] = Arr(_camTarget),
        ["currentMapPath"] = _currentMapPath,
        ["mcpPermission"] = _mcpPermission,
        ["mcpBind"] = $"127.0.0.1:{McpPort} (localhost only)",
    };

    Dictionary<string, object> RoadInfo(RoadData r) => new()
    {
        ["name"] = r.Name, ["index"] = _roads.IndexOf(r), ["width"] = r.Width,
        ["surface"] = r.Surface, ["nodes"] = r.Nodes.Count,
        ["length"] = Math.Round(RoadLength(r), 1),
        ["points"] = r.Nodes.Select(Arr).ToList(),
        ["lanes"] = RoadLanes(r), ["laneWidth"] = EffectiveLaneWidth(r),
        ["bankAngleDeg"] = r.BankAngleDeg, ["autoBank"] = r.AutoBank,
        ["maxGradePercent"] = Math.Round(MaxRoadGrade(r), 1),
    };

    Dictionary<string, object> TerrainInfo(TerrainData t)
    {
        t.EnsureArrays();
        return new Dictionary<string, object>
        {
            ["name"] = t.Name, ["index"] = _terrains.IndexOf(t),
            ["pos"] = Arr(t.Center), ["sizeX"] = t.SizeX, ["sizeZ"] = t.SizeZ,
            ["resX"] = t.ResX, ["resZ"] = t.ResZ, ["rot"] = t.RotationY,
            ["chunks"] = t.ChunkNodes.Count,
            ["holes"] = t.Holes.Count(h => h),
            ["minHeight"] = Math.Round(t.Heights.Min(), 2),
            ["maxHeight"] = Math.Round(t.Heights.Max(), 2),
            ["layer"] = t.Layer, ["hidden"] = t.Hidden,
            ["locked"] = t.Locked, ["group"] = t.GroupId,
        };
    }

    TerrainData FindTerrain(JsonElement p)
    {
        int idx = (int)PFloat(p, "index", -1);
        if (idx >= 0 && idx < _terrains.Count) return _terrains[idx];
        string name = PStr(p, "terrain", PStr(p, "name"));
        if (name != "")
        {
            var byName = _terrains.FirstOrDefault(t =>
                string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (byName != null) return byName;
        }
        return _currentTerrain ?? _terrains.LastOrDefault();
    }

    RoadData FindRoad(JsonElement p)
    {
        int idx = (int)PFloat(p, "index", -1);
        if (idx >= 0 && idx < _roads.Count) return _roads[idx];
        string name = PStr(p, "road", PStr(p, "name"));
        return _roads.FirstOrDefault(r =>
            string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    string McpCreateRoad(JsonElement p)
    {
        var points = new List<Vector3>();
        if (p.TryGetProperty("points", out var pts) && pts.ValueKind == JsonValueKind.Array)
            foreach (var e in pts.EnumerateArray()) points.Add(ParseVec(e));
        if (points.Count < 2)
            return McpError("create_road: points-e kompokkhe 2 ta [x,y,z] lagbe");
        float width = PFloat(p, "width", 0f);
        string preset = PStr(p, "preset");
        if (width <= 0 && preset != "")
        {
            var match = RoadPresets.FirstOrDefault(r =>
                r.Name.StartsWith(preset, StringComparison.OrdinalIgnoreCase));
            if (match.Name != null) width = match.Width;
        }
        if (width <= 0) width = 7f;
        PushUndo();
        var road = new RoadData
        {
            Name = PStr(p, "name", $"Road_{_roads.Count + 1:00}"),
            Width = width,
            Nodes = points,
            Surface = PStr(p, "surface", "Asphalt"),
            TerrainSize = PFloat(p, "terrainSize", 18f),
            VegetationDensity = PFloat(p, "vegetation", 50f),
            Railing = PBool(p, "railing", true),
            SideObjectName = PStr(p, "sideObject"),
            SideSpacing = PFloat(p, "sideSpacing", 25f),
        };
        if (!RoadSurfaces.Contains(road.Surface)) road.Surface = "Asphalt";
        _roads.Add(road); _currentRoad = road;
        RebuildRoads(); MarkDirty();
        SetStatus($"AI/MCP: {road.Name} created ({RoadLength(road):0}m, {road.Width}m wide).");
        return McpOk(RoadInfo(road));
    }

    List<Dictionary<string, object>> ListObjects()
    {
        var list = new List<Dictionary<string, object>>();
        for (int i = 0; i < _roads.Count; i++)
            list.Add(new() { ["kind"] = "road", ["index"] = i, ["name"] = _roads[i].Name,
                ["pos"] = _roads[i].Nodes.Count > 0 ? Arr(_roads[i].Nodes[0]) : Arr(Vector3.Zero),
                ["length"] = Math.Round(RoadLength(_roads[i]), 1),
                ["layer"] = _roads[i].Layer, ["hidden"] = _roads[i].Hidden,
                ["locked"] = _roads[i].Locked, ["group"] = _roads[i].GroupId,
                ["roadClass"] = DeriveRoadClass(_roads[i]),
                ["laneConfig"] = _roads[i].LaneConfig,
                ["divided"] = _roads[i].Divided,
                ["medianWidth"] = _roads[i].MedianWidth,
                ["totalWidth"] = Math.Round(CrossTotalWidth(_roads[i]), 2),
                ["lanes"] = (_roads[i].Lanes ?? new List<LaneDef>())
                    .Select(l => new Dictionary<string, object>
                    {
                        ["type"] = l.Type, ["width"] = l.Width,
                        ["direction"] = l.Direction,
                        ["speedLimit"] = l.SpeedLimit,
                        ["enabled"] = l.Enabled,
                    }).ToList() });
        for (int i = 0; i < _prefabs.Count; i++)
            list.Add(new() { ["kind"] = "prefab", ["index"] = i, ["name"] = _prefabs[i].Name,
                ["type"] = _prefabs[i].Type, ["pos"] = Arr(_prefabs[i].Center),
                ["layer"] = _prefabs[i].Layer, ["hidden"] = _prefabs[i].Hidden,
                ["locked"] = _prefabs[i].Locked, ["group"] = _prefabs[i].GroupId });
        for (int i = 0; i < _patches.Count; i++)
            list.Add(new() { ["kind"] = "patch", ["index"] = i, ["name"] = _patches[i].Name,
                ["pos"] = Arr(_patches[i].Center),
                ["layer"] = _patches[i].Layer, ["hidden"] = _patches[i].Hidden,
                ["locked"] = _patches[i].Locked, ["group"] = _patches[i].GroupId });
        for (int i = 0; i < _placedAssets.Count; i++)
            list.Add(new() { ["kind"] = "model", ["index"] = i, ["name"] = _placedAssets[i].DefName,
                ["pos"] = Arr(_placedAssets[i].Pos), ["rot"] = _placedAssets[i].RotY,
                ["scale"] = _placedAssets[i].Scale,
                ["layer"] = _placedAssets[i].Layer, ["hidden"] = _placedAssets[i].Hidden,
                ["locked"] = _placedAssets[i].Locked, ["group"] = _placedAssets[i].GroupId });
        for (int i = 0; i < _signs.Count; i++)
            list.Add(new() { ["kind"] = "sign", ["index"] = i, ["name"] = _signs[i].Text,
                ["pos"] = Arr(_signs[i].Pos),
                ["layer"] = _signs[i].Layer, ["hidden"] = _signs[i].Hidden,
                ["locked"] = _signs[i].Locked, ["group"] = _signs[i].GroupId });
        for (int i = 0; i < _triggers.Count; i++)
            list.Add(new() { ["kind"] = "trigger", ["index"] = i, ["name"] = _triggers[i].Name,
                ["type"] = _triggers[i].Type, ["pos"] = Arr(_triggers[i].Pos),
                ["layer"] = _triggers[i].Layer, ["hidden"] = _triggers[i].Hidden,
                ["locked"] = _triggers[i].Locked, ["group"] = _triggers[i].GroupId });
        for (int i = 0; i < _waters.Count; i++)
            list.Add(new() { ["kind"] = "water", ["index"] = i, ["name"] = _waters[i].Name,
                ["preset"] = _waters[i].Preset, ["pos"] = Arr(_waters[i].Pos),
                ["layer"] = _waters[i].Layer, ["hidden"] = _waters[i].Hidden,
                ["locked"] = _waters[i].Locked, ["group"] = _waters[i].GroupId });
        for (int i = 0; i < _crossings.Count; i++)
            list.Add(new() { ["kind"] = "crossing", ["index"] = i, ["name"] = "Zebra crossing",
                ["pos"] = Arr(_crossings[i].Pos), ["rot"] = _crossings[i].RotY,
                ["layer"] = _crossings[i].Layer, ["hidden"] = _crossings[i].Hidden,
                ["locked"] = _crossings[i].Locked, ["group"] = _crossings[i].GroupId });
        for (int i = 0; i < _terrains.Count; i++)
            list.Add(new() { ["kind"] = "terrain", ["index"] = i,
                ["name"] = _terrains[i].Name, ["pos"] = Arr(_terrains[i].Center),
                ["sizeX"] = _terrains[i].SizeX, ["sizeZ"] = _terrains[i].SizeZ,
                ["layer"] = _terrains[i].Layer, ["hidden"] = _terrains[i].Hidden,
                ["locked"] = _terrains[i].Locked, ["group"] = _terrains[i].GroupId });
        var boxes = AllSelItems().Where(i => i.Kind == "box").ToList();
        for (int i = 0; i < boxes.Count; i++)
            list.Add(new() { ["kind"] = "box", ["index"] = i,
                ["name"] = ItemName(boxes[i]), ["pos"] = Arr(ItemPos(boxes[i])),
                ["layer"] = ItemLayer(boxes[i]), ["hidden"] = ItemHidden(boxes[i]),
                ["locked"] = ItemLocked(boxes[i]), ["group"] = ItemGroup(boxes[i]) });
        return list;
    }

    string McpMoveObject(JsonElement p)
    {
        string kind = PStr(p, "kind", "model").ToLowerInvariant();
        int idx = (int)PFloat(p, "index", -1);
        var pos = PVec(p, "pos");
        bool hasPos = p.TryGetProperty("pos", out _);
        PushUndo();
        switch (kind)
        {
            case "road":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found");
                int nodeIdx = (int)PFloat(p, "nodeIndex", -1);
                if (nodeIdx >= 0 && nodeIdx < road.Nodes.Count && hasPos)
                    road.Nodes[nodeIdx] = pos;
                else if (hasPos && road.Nodes.Count > 0)
                {
                    var delta = pos - road.Nodes[0];
                    for (int i = 0; i < road.Nodes.Count; i++) road.Nodes[i] += delta;
                }
                RebuildRoadOnly(road);
                break;
            }
            case "model":
                if (idx < 0 || idx >= _placedAssets.Count) return McpError("model index invalid");
                if (hasPos) { _placedAssets[idx].Pos = pos; _placedAssets[idx].Node.Position = pos; }
                if (p.TryGetProperty("rot", out _))
                {
                    _placedAssets[idx].RotY = PFloat(p, "rot");
                    _placedAssets[idx].Node.RotationDegrees = new Vector3(0, _placedAssets[idx].RotY, 0);
                }
                if (p.TryGetProperty("scale", out _))
                {
                    _placedAssets[idx].Scale = PFloat(p, "scale", 1f);
                    _placedAssets[idx].Node.Scale = Vector3.One * _placedAssets[idx].Scale;
                }
                break;
            case "sign":
                if (idx < 0 || idx >= _signs.Count) return McpError("sign index invalid");
                if (hasPos) _signs[idx].Pos = pos;
                if (p.TryGetProperty("rot", out _)) _signs[idx].RotY = PFloat(p, "rot");
                RebuildSign(_signs[idx]);
                break;
            case "trigger":
                if (idx < 0 || idx >= _triggers.Count) return McpError("trigger index invalid");
                if (hasPos) _triggers[idx].Pos = pos;
                if (p.TryGetProperty("rot", out _)) _triggers[idx].RotY = PFloat(p, "rot");
                RebuildTrigger(_triggers[idx]);
                break;
            case "water":
                if (idx < 0 || idx >= _waters.Count) return McpError("water index invalid");
                if (hasPos) _waters[idx].Pos = pos;
                if (p.TryGetProperty("rot", out _)) _waters[idx].RotY = PFloat(p, "rot");
                RebuildWater(_waters[idx]);
                break;
            case "prefab":
                if (idx < 0 || idx >= _prefabs.Count) return McpError("prefab index invalid");
                if (hasPos) _prefabs[idx].Center = pos;
                if (p.TryGetProperty("rot", out _)) _prefabs[idx].RotationY = PFloat(p, "rot");
                RebuildPrefabs();
                break;
            case "patch":
                if (idx < 0 || idx >= _patches.Count) return McpError("patch index invalid");
                if (hasPos) _patches[idx].Center = pos;
                if (p.TryGetProperty("rot", out _)) _patches[idx].RotationY = PFloat(p, "rot");
                RebuildPatches();
                break;
            case "crossing":
                if (idx < 0 || idx >= _crossings.Count) return McpError("crossing index invalid");
                if (hasPos) { _crossings[idx].Pos = pos; _crossings[idx].Node.Position = pos; }
                if (p.TryGetProperty("rot", out _))
                {
                    _crossings[idx].RotY = PFloat(p, "rot");
                    _crossings[idx].Node.RotationDegrees = new Vector3(0, _crossings[idx].RotY, 0);
                }
                break;
            case "terrain":
                if (idx < 0 || idx >= _terrains.Count) return McpError("terrain index invalid");
                if (hasPos) SetItemPos(SelTerrain(_terrains[idx]), pos);
                if (p.TryGetProperty("rot", out _))
                {
                    _terrains[idx].RotationY = PFloat(p, "rot");
                    RebuildTerrain(_terrains[idx]);
                }
                break;
            default:
                return McpError("kind: road/model/sign/trigger/water/prefab/patch/crossing/terrain");
        }
        UpdateStreaming(true); MarkDirty();
        return McpOk(new Dictionary<string, object>
            { ["kind"] = kind, ["index"] = idx, ["pos"] = Arr(pos) });
    }

    string McpDeleteObject(JsonElement p)
    {
        string kind = PStr(p, "kind", "model").ToLowerInvariant();
        int idx = (int)PFloat(p, "index", -1);
        PushUndo();
        string removed;
        switch (kind)
        {
            case "road":
            {
                var road = FindRoad(p);
                if (road == null) return McpError("road not found");
                removed = road.Name; _roads.Remove(road);
                if (_currentRoad == road) _currentRoad = _roads.LastOrDefault();
                RebuildRoads();
                break;
            }
            case "model":
                if (idx < 0 || idx >= _placedAssets.Count) return McpError("model index invalid");
                removed = _placedAssets[idx].DefName;
                _placedAssets[idx].Node?.QueueFree(); _placedAssets.RemoveAt(idx);
                break;
            case "sign":
                if (idx < 0 || idx >= _signs.Count) return McpError("sign index invalid");
                removed = _signs[idx].Text;
                _signs[idx].Node?.QueueFree(); _signs.RemoveAt(idx);
                break;
            case "trigger":
                if (idx < 0 || idx >= _triggers.Count) return McpError("trigger index invalid");
                removed = _triggers[idx].Name;
                _triggers[idx].Node?.QueueFree(); _triggers.RemoveAt(idx);
                break;
            case "water":
                if (idx < 0 || idx >= _waters.Count) return McpError("water index invalid");
                removed = _waters[idx].Name;
                _waters[idx].Node?.QueueFree(); _waters.RemoveAt(idx);
                break;
            case "prefab":
                if (idx < 0 || idx >= _prefabs.Count) return McpError("prefab index invalid");
                removed = _prefabs[idx].Name; _prefabs.RemoveAt(idx);
                RebuildPrefabs();
                break;
            case "patch":
                if (idx < 0 || idx >= _patches.Count) return McpError("patch index invalid");
                removed = _patches[idx].Name; _patches.RemoveAt(idx);
                RebuildPatches();
                break;
            case "crossing":
                if (idx < 0 || idx >= _crossings.Count) return McpError("crossing index invalid");
                removed = "Zebra crossing";
                _crossings[idx].Node?.QueueFree(); _crossings.RemoveAt(idx);
                break;
            case "terrain":
                if (idx < 0 || idx >= _terrains.Count) return McpError("terrain index invalid");
                removed = _terrains[idx].Name;
                _terrains[idx].Node?.QueueFree(); _terrains.RemoveAt(idx);
                if (_currentTerrain != null && !_terrains.Contains(_currentTerrain))
                    _currentTerrain = _terrains.LastOrDefault();
                break;
            default:
                return McpError("kind: road/model/sign/trigger/water/prefab/patch/crossing/terrain");
        }
        UpdateStreaming(true); MarkDirty();
        return McpOk(new Dictionary<string, object>
            { ["deleted"] = removed, ["kind"] = kind, ["index"] = idx });
    }
}
