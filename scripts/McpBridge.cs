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
    };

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
        }
        catch (Exception ex)
        {
            _mcpListening = false;
            Log("MCP bridge start FAILED: " + ex.Message);
            SetStatus($"AI/MCP bridge start hoy nai (port {McpPort} busy?): {ex.Message}");
        }
        UpdatePerfHud(true);
    }

    public override void _ExitTree() => StopMcpBridge(updateHud: false);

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
        finally { try { client.Close(); } catch { } }
    }

    // Called every frame from _Process (main thread).
    void DrainMcpQueue()
    {
        while (_mcpQueue.TryDequeue(out var item))
        {
            string result;
            try { result = DispatchMcpCommand(item.Line); }
            catch (Exception ex) { result = McpError(ex.Message); }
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
                var issues = ValidateMap();
                return McpOk(new Dictionary<string, object>
                    { ["issues"] = issues, ["valid"] = !issues.Any(i => i.StartsWith("[ERROR]")) });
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
                string path = PStr(p, "path");
                if (path == "") return McpError("path lagbe");
                SaveMap(path);
                return File.Exists(path)
                    ? McpOk(new Dictionary<string, object>
                        { ["path"] = path, ["bytes"] = new FileInfo(path).Length })
                    : McpError("save failed: " + path);
            }
            case "load_map":
            {
                string path = PStr(p, "path");
                if (path == "" || !File.Exists(path)) return McpError("file nai: " + path);
                LoadMap(path);
                UpdateStreaming(true);
                return McpOk(MapInfo());
            }
            case "export_map":
            {
                string format = PStr(p, "format", "bdmap").ToLowerInvariant();
                string path = PStr(p, "path");
                if (path == "") return McpError("path lagbe");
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
                string path = PStr(p, "path",
                    ProjectSettings.GlobalizePath("user://mcp_screenshot.png"));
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
                if (PStr(p, "center") != "") road.MarkCenter = PStr(p, "center");
                if (PStr(p, "centerColor") != "") road.MarkCenterColor = PStr(p, "centerColor");
                if (p.TryGetProperty("edge", out _)) road.MarkEdge = PBool(p, "edge", true);
                if (PStr(p, "edgeColor") != "") road.MarkEdgeColor = PStr(p, "edgeColor");
                if (p.TryGetProperty("lanes", out _)) road.MarkLanes = (int)PFloat(p, "lanes");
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
            case "set_quality":
                ApplyQuality(PStr(p, "quality", "Medium"));
                RebuildRoads(); RebuildPatches(); SaveSettings();
                return McpOk(MapInfo());
            case "set_streaming":
                SetStreamingMode(PStr(p, "mode", "Medium"));
                SaveSettings();
                return McpOk(MapInfo());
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
        ["waters"] = _waters.Count, ["crossings"] = _crossings.Count, ["libraryAssets"] = _assetDefs.Count,
        ["quality"] = _quality, ["streaming"] = _streamingMode,
        ["streamingRadius"] = StreamingRadius,
        ["sectorsLoaded"] = _sectorsLoaded, ["sectorsTotal"] = _sectorsTotal,
        ["cameraTarget"] = Arr(_camTarget),
        ["currentMapPath"] = _currentMapPath,
    };

    Dictionary<string, object> RoadInfo(RoadData r) => new()
    {
        ["name"] = r.Name, ["index"] = _roads.IndexOf(r), ["width"] = r.Width,
        ["surface"] = r.Surface, ["nodes"] = r.Nodes.Count,
        ["length"] = Math.Round(RoadLength(r), 1),
        ["points"] = r.Nodes.Select(Arr).ToList(),
    };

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
                ["length"] = Math.Round(RoadLength(_roads[i]), 1) });
        for (int i = 0; i < _prefabs.Count; i++)
            list.Add(new() { ["kind"] = "prefab", ["index"] = i, ["name"] = _prefabs[i].Name,
                ["type"] = _prefabs[i].Type, ["pos"] = Arr(_prefabs[i].Center) });
        for (int i = 0; i < _patches.Count; i++)
            list.Add(new() { ["kind"] = "patch", ["index"] = i, ["name"] = _patches[i].Name,
                ["pos"] = Arr(_patches[i].Center) });
        for (int i = 0; i < _placedAssets.Count; i++)
            list.Add(new() { ["kind"] = "model", ["index"] = i, ["name"] = _placedAssets[i].DefName,
                ["pos"] = Arr(_placedAssets[i].Pos), ["rot"] = _placedAssets[i].RotY,
                ["scale"] = _placedAssets[i].Scale });
        for (int i = 0; i < _signs.Count; i++)
            list.Add(new() { ["kind"] = "sign", ["index"] = i, ["name"] = _signs[i].Text,
                ["pos"] = Arr(_signs[i].Pos) });
        for (int i = 0; i < _triggers.Count; i++)
            list.Add(new() { ["kind"] = "trigger", ["index"] = i, ["name"] = _triggers[i].Name,
                ["type"] = _triggers[i].Type, ["pos"] = Arr(_triggers[i].Pos) });
        for (int i = 0; i < _waters.Count; i++)
            list.Add(new() { ["kind"] = "water", ["index"] = i, ["name"] = _waters[i].Name,
                ["preset"] = _waters[i].Preset, ["pos"] = Arr(_waters[i].Pos) });
        for (int i = 0; i < _crossings.Count; i++)
            list.Add(new() { ["kind"] = "crossing", ["index"] = i, ["name"] = "Zebra crossing",
                ["pos"] = Arr(_crossings[i].Pos), ["rot"] = _crossings[i].RotY });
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
            default:
                return McpError("kind: road/model/sign/trigger/water/prefab/patch/crossing");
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
            default:
                return McpError("kind: road/model/sign/trigger/water/prefab/patch/crossing");
        }
        UpdateStreaming(true); MarkDirty();
        return McpOk(new Dictionary<string, object>
            { ["deleted"] = removed, ["kind"] = kind, ["index"] = idx });
    }
}
