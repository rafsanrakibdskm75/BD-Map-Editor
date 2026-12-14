using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// Part 8: sectors, validation, export (JSON + GLB), autosave.
public partial class Main
{
    Panel _reportPanel;
    RichTextLabel _reportText;
    Label _sectorLabel;
    FileDialog _exportDialog;
    double _autosaveTimer;

    void BuildMapToolsUi(Control root, Panel top)
    {
        MakeButton("Check", new Vector2(1168, 4), top, ShowValidation, "Validate map", "check");
        MakeButton("Export", new Vector2(1240, 4), top,
            () => _exportDialog.PopupCentered(new Vector2I(900, 560)), "Export map", "export");
        _sectorLabel = MakeLabel("", new Vector2(1345, 8), top, 14);

        _reportPanel = MakePanel(new Rect2(420, 110, 700, 580));
        _reportPanel.Visible = false;
        root.AddChild(_reportPanel);
        MakeLabel("MAP VALIDATION (Part 8)", new Vector2(16, 12), _reportPanel, 16);
        MakeButton("Close", new Vector2(610, 10), _reportPanel, () => _reportPanel.Visible = false);
        _reportText = new RichTextLabel { Position = new Vector2(16, 52), Size = new Vector2(668, 505), ScrollActive = true };
        _reportPanel.AddChild(_reportText);

        _exportDialog = new FileDialog { FileMode = FileDialog.FileModeEnum.SaveFile, Access = FileDialog.AccessEnum.Filesystem };
        _exportDialog.Filters = new[] {
            "*.bdmap ; BD Map Custom Format (map + assets packed)",
            "*.glb ; 3D Map GLB (Blender/Unity/Unreal)",
            "*.obj ; 3D Map OBJ + MTL",
            "*.png ; Top-down Map PNG (UI map)",
            "*.sectorpack ; Sector Pack (sector folder + index, size Settings-e)",
            "*.unitypack ; Unity Pack (URP / Built-in / HDRP)",
            "*.unrealpack ; Unreal Engine Pack",
            "*.godotpack ; Godot Pack",
            "*.json ; Map Data JSON" };
        _exportDialog.CurrentFile = "map_export.glb";
        _exportDialog.FileSelected += path =>
        {
            string lower = path.ToLowerInvariant();
            if (lower.EndsWith(".bdmap")) ExportBdmap(path);
            else if (lower.EndsWith(".obj")) ExportObj(path);
            else if (lower.EndsWith(".png")) ExportTopPng(path);
            else if (lower.EndsWith(".sectorpack")) ExportSectors(path);
            else if (lower.EndsWith(".unitypack")) ExportUnityPack(path);
            else if (lower.EndsWith(".unrealpack")) ExportUnrealPack(path);
            else if (lower.EndsWith(".godotpack")) ExportGodotPack(path);
            else if (lower.EndsWith(".json"))
            {
                File.WriteAllText(path, Snapshot());
                SetStatus("Exported map JSON: " + path);
            }
            else ExportGlb(path);
        };
        AddChild(_exportDialog);
    }

    // sector cell size is changeable in Settings (default 200m, ETS2 style)
    void UpdateSectorLabel()
    {
        if (_sectorLabel == null) return;
        int sx = Mathf.FloorToInt(_camTarget.X / _sectorSize);
        int sz = Mathf.FloorToInt(_camTarget.Z / _sectorSize);
        _sectorLabel.Text = $"Sector [{sx},{sz}]  ({_camTarget.X:0},{_camTarget.Z:0})  " +
            $"R:{_roads.Count} P:{_prefabs.Count} A:{_placedAssets.Count}";
    }

    void TickAutosave(double delta)
    {
        _autosaveTimer += delta;
        if (_autosaveTimer < _autosaveSeconds) return;
        _autosaveTimer = 0;
        try
        {
            var path = ProjectSettings.GlobalizePath("user://autosave.bdmap");
            File.WriteAllText(path, Snapshot());
        }
        catch { /* autosave must never crash the editor */ }
    }

    List<string> ValidateMap()
    {
        var issues = new List<string>();
        foreach (var road in _roads)
        {
            if (road.Nodes.Count < 2) issues.Add($"[ERROR] {road.Name}: 2 node-er kom.");
            foreach (var end in new[] { road.Nodes.FirstOrDefault(), road.Nodes.LastOrDefault() })
            {
                bool connected =
                    _prefabs.Any(p => PrefabArmEnds(p).Any(n => n.DistanceTo(end) < 3f)) ||
                    _roads.Where(r => r != road).Any(r => r.Nodes.Any(n => n.DistanceTo(end) < 3f));
                if (!connected)
                    issues.Add($"[WARN] {road.Name}: ek matha connect kora nai ({end.X:0},{end.Z:0}).");
            }
            if (road.Bridge && road.BridgeHeight < 3f)
                issues.Add($"[WARN] {road.Name}: bridge height {road.BridgeHeight}m kom, niche gari jabe na.");
            if (!road.Bridge && road.TerrainSize == 0)
                issues.Add($"[WARN] {road.Name}: terrain size 0 (bridge na hole pashe faka dekhabe).");
        }
        foreach (var prefab in _prefabs)
        {
            bool anyRoad = PrefabArmEnds(prefab).Any(n =>
                _roads.Any(r => r.Nodes.Any(rn => rn.DistanceTo(n) < 3f)));
            if (!anyRoad) issues.Add($"[WARN] Prefab ({prefab.Type}) at ({prefab.Center.X:0},{prefab.Center.Z:0}): kono road connect kora nai.");
        }
        foreach (var patch in _patches)
            if (patch.SizeX < 2 || patch.SizeZ < 2)
                issues.Add("[WARN] Bezier patch khub choto.");
        foreach (var placed in _placedAssets)
        {
            var def = _assetDefs.FirstOrDefault(d => d.Name == placed.DefName);
            if (def == null || !File.Exists(Path.Combine(AssetsDir(), def.RelPath)))
                issues.Add($"[ERROR] Placed asset {placed.DefName}: file missing.");
        }
        if (_roads.Count == 0)
            issues.Add("[WARN] Map faka.");
        return issues;
    }

    void ShowValidation()
    {
        var issues = ValidateMap();
        var lines = new List<string>
        {
            $"Roads: {_roads.Count}   Prefabs: {_prefabs.Count}   Patches: {_patches.Count}",
            $"Placed assets: {_placedAssets.Count}   Library: {_assetDefs.Count}   Objects: {_objectsRoot.GetChildCount()}",
            ""
        };
        if (issues.Count == 0) lines.Add("✓ Kono problem nai. Map export-ready.");
        else { lines.Add($"{issues.Count} problem pawa geche:"); lines.AddRange(issues); }
        _reportText.Text = string.Join("\n", lines);
        _reportPanel.Visible = true;
        SetStatus($"Validation: {issues.Count} issue(s).");
    }

    // GLB export always contains the FULL map (hidden sectors included).
    void ExportGlb(string path) => WithAllVisible(() => ExportGlbInner(path));

    void ExportGlbInner(string path)
    {
        try
        {
            var exportRoot = new Node3D { Name = "BDMapExport" };
            foreach (var holder in ExportRoots())
            {
                if (holder == null) continue;
                var copy = holder.Duplicate() as Node3D;
                StripMarkers(copy);
                exportRoot.AddChild(copy);
            }
            AddChild(exportRoot);
            var doc = new GltfDocument();
            var state = new GltfState();
            var err = doc.AppendFromScene(exportRoot, state);
            if (err == Error.Ok) err = doc.WriteToFilesystem(state, path);
            exportRoot.Free();
            SetStatus(err == Error.Ok ? "Exported GLB: " + path : "GLB export FAILED: " + err);
            if (err == Error.Ok) GD.Print("GLB_EXPORT_OK " + path);
        }
        catch (Exception ex)
        {
            SetStatus("GLB export FAILED: " + ex.Message);
        }
    }

    static void StripMarkers(Node node)
    {
        foreach (var child in node.GetChildren().ToArray())
        {
            string n = child.Name.ToString();
            if (n.StartsWith("Node_") || n.StartsWith("Center") || n.StartsWith("Ctrl_") || n.StartsWith("Arrow") || n.StartsWith("EntryPoint") || n.StartsWith("ExitPoint"))
            {
                node.RemoveChild(child); // immediate: export runs same frame
                child.Free();
            }
            else StripMarkers(child);
        }
    }
}

public partial class Main
{
    // Debug self-test: run with -- --self-test ; prints PASS/FAIL lines, then quits.
    void RunSelfTest()
    {
        int pass = 0, fail = 0;
        void Check(string name, bool ok, string detail = "")
        {
            GD.Print($"SELFTEST {(ok ? "PASS" : "FAIL")} {name} {detail}");
            if (ok) pass++; else fail++;
        }
        try
        {
            Check("roads-loaded", _roads.Count >= 2, $"roads={_roads.Count}");
            Check("prefabs-loaded", _prefabs.Count >= 1, $"prefabs={_prefabs.Count}");
            Check("patches-loaded", _patches.Count >= 1, $"patches={_patches.Count}");
            Check("library-loaded", _assetDefs.Count >= 1, $"assets={_assetDefs.Count}");
            Check("placed-asset", _placedAssets.Count >= 1, $"placed={_placedAssets.Count}");
            Check("signs-loaded", _signs.Count >= 1, $"signs={_signs.Count}");
            Check("triggers-loaded", _triggers.Count >= 1, $"triggers={_triggers.Count}");

            var demo = _assetDefs.FirstOrDefault(d => d.Name == "demo_house");
            Check("demo-house-exists", demo != null);
            if (demo != null)
            {
                ComputeAssetStats(demo);
                Check("obj-stats", demo.Vertices > 0 && demo.Faces > 0,
                    $"verts={demo.Vertices} faces={demo.Faces}");
                Check("connection-points", demo.Points.Count >= 2, $"points={demo.Points.Count}");
                var node = LoadAssetNode(demo);
                Check("obj-load", node != null);
                node?.Free();
            }

            // spline + side objects
            var road = _roads[0];
            var pts = SampleSpline(road.Nodes);
            Check("spline-samples", pts.Count > road.Nodes.Count, $"pts={pts.Count}");
            Check("side-object-set", !string.IsNullOrEmpty(road.SideObjectName), road.SideObjectName);

            // snapshot roundtrip
            string json = Snapshot();
            Check("snapshot-json", json.Length > 100 && json.Contains("Road_01"), $"len={json.Length}");
            int roadsBefore = _roads.Count, signsBefore = _signs.Count, trigBefore = _triggers.Count;
            Restore(json);
            Check("restore-roundtrip",
                _roads.Count == roadsBefore && _signs.Count == signsBefore && _triggers.Count == trigBefore,
                $"roads={_roads.Count} signs={_signs.Count} triggers={_triggers.Count}");
            string json2 = Snapshot();
            Check("snapshot-stable", json2.Length == json.Length, $"len2={json2.Length}");

            // undo/redo
            PushUndo();
            _roads[0].TerrainSize = 99f;
            Undo();
            Check("undo-works", _roads[0].TerrainSize != 99f, $"terrain={_roads[0].TerrainSize}");

            // validation runs
            var issues = ValidateMap();
            Check("validation-runs", issues != null, $"issues={issues.Count}");

            // GLB export to temp
            string glbPath = ProjectSettings.GlobalizePath("user://selftest_export.glb");
            ExportGlb(glbPath);
            Check("glb-export", System.IO.File.Exists(glbPath) &&
                new System.IO.FileInfo(glbPath).Length > 1000,
                System.IO.File.Exists(glbPath) ? $"{new System.IO.FileInfo(glbPath).Length} bytes" : "missing");

            // prefab arms + semaphores
            Check("prefab-arms", PrefabArmEnds(_prefabs[0]).Count == 4);
            Check("patch-tessellation", _patches[0].Tessellation >= 2);
            Check("water-item", _waters.Count >= 1 && GD.Load<Shader>("res://shaders/water.gdshader") != null, _waters.Count.ToString());
            Check("unity-bdmap-import", UnityImporterScript.Contains("Import .bdmap") && UnityImporterScript.Contains("ZipFile"));
            Check("content-browser", _browserCards.Count >= 1, _browserCards.Count.ToString());
            // gizmo: attach to a point, drag X arrow in screen space
            var gizmoPos = new Vector3(10, 0, 10);
            AttachGizmo(() => gizmoPos, p => gizmoPos = p, "selftest");
            UpdateGizmo();
            var gOrigin = _camera.UnprojectPosition(gizmoPos);
            var gTip = _camera.UnprojectPosition(gizmoPos + Vector3.Right * _gizmoLength);
            bool gizmoPress = TryGizmoPress((gOrigin + gTip) / 2f);
            DragGizmoMotion((gOrigin + gTip) / 2f + (gTip - gOrigin) * 0.5f);
            _gizmoAxis = -1;
            Check("gizmo-arrows", gizmoPress && _gizmo.Visible && gizmoPos.X > 10f, gizmoPos.ToString());
            DetachGizmo();
            // road connect: merge two finished roads by clicking end node
            string beforeMerge = Snapshot();
            var roadA = new RoadData { Name = "MergeA", Width = 7, Nodes = new() { new(55,0,55), new(75,0,55) } };
            var roadB = new RoadData { Name = "MergeB", Width = 7, Nodes = new() { new(75,0,55), new(95,0,65), new(115,0,65) } };
            _roads.Add(roadA); _roads.Add(roadB); _currentRoad = roadA;
            var endScreen = _camera.UnprojectPosition(roadB.Nodes[0] + Vector3.Up * 0.4f);
            bool merged = TryRoadConnectPress(endScreen, false);
            Check("road-connect-merge", merged && roadA.Nodes.Count == 4 && !_roads.Contains(roadB),
                roadA.Nodes.Count.ToString());
            Restore(beforeMerge);
            Check("quick-tools", _quickButtons.Count >= 10, _quickButtons.Count.ToString());
            Check("quick-tool-icons",
                _quickButtons.Count == 16 && _quickButtons.TrueForAll(b =>
                    b.Icon != null && !string.IsNullOrEmpty(b.TooltipText)
                    && !string.IsNullOrEmpty(b.Text)),
                string.Join(",", _quickButtons.Select(b => b.Text)));
            Check("top-tool-icons",
                _toolButtons.Values.All(b => b.Icon != null)
                && _itemButtons.TrueForAll(t => t.Btn.Icon != null),
                $"tools={_toolButtons.Count} items={_itemButtons.Count}");
            Check("sculta-starter-assets",
                new[] { "bd_house", "bd_shop", "bd_lamp", "bd_sign", "bd_tree", "bd_busstop", "bd_teastall", "bd_mosque", "bd_fuelpump", "bd_cone", "bd_divider", "bd_rickshaw" }
                    .All(n => _assetDefs.Any(d => d.Name == n)),
                string.Join(",", _assetDefs.Select(d => d.Name)));
            UpdatePropertiesPanel();
            Check("contextual-properties",
                _patchControls.Count > 0 && _patchControls.TrueForAll(c => !c.Visible)
                && _bridgeControls.TrueForAll(c => !c.Visible),
                $"patch={_patchControls.Count} bridge={_bridgeControls.Count}");
            Check("bridge-wizard", _bridgeWizard != null && BridgeTypes.Length == 4
                && RailingTypes.Length == 5 && DividerTypes.Length == 6, "types ok");
            Check("updater", _updatePanel != null && IsNewer("v2.16.0", "2.15.0")
                && !IsNewer("v2.15.0", "2.15.0") && !IsNewer("v2.14.0", "2.15.0"), UpdateRepo);
            // v2.14: updater release-list parsing fixtures
            bool parseEmpty = TryParseReleases("[]", out _, out _, out _, out int relEmpty);
            bool parseZip = TryParseReleases(
                "[{\"tag_name\":\"v2.16.0\",\"draft\":false,\"body\":\"notes\",\"assets\":[{\"name\":\"BDMapEditor-Windows-v2.16.0.zip\",\"browser_download_url\":\"https://example.com/x.zip\"}]}]",
                out string relVer, out _, out string relZip, out int relCount);
            bool parseNoZip = TryParseReleases(
                "[{\"tag_name\":\"v2.16.0\",\"draft\":false,\"assets\":[]}]",
                out _, out _, out string noZip, out int noZipCount);
            bool parseDraft = TryParseReleases(
                "[{\"tag_name\":\"v9.9.9\",\"draft\":true,\"assets\":[{\"name\":\"x.zip\",\"browser_download_url\":\"u\"}]}]",
                out _, out _, out _, out int draftCount);
            Check("updater-parse", parseEmpty && relEmpty == 0
                && parseZip && relVer == "v2.16.0" && relZip.EndsWith("x.zip") && relCount == 1
                && parseNoZip && noZip == "" && noZipCount == 1
                && parseDraft && draftCount == 0,
                $"empty={relEmpty} zip={relVer} draft={draftCount}");
            Check("ra-default-models", _assetDefs.Count >= 30
                && _assetDefs.Count(d => d.Name.StartsWith("ra_")) >= 30,
                $"library={_assetDefs.Count} ra={_assetDefs.Count(d => d.Name.StartsWith("ra_"))}");
            _roads[0].Surface = "Brick";
            string surfJson = Snapshot();
            Restore(surfJson);
            Check("road-surface-roundtrip", surfJson.Contains("\"Surface\": \"Brick\"")
                && _roads[0].Surface == "Brick" && RoadSurfaces.Length == 6,
                _roads[0].Surface);
            _roads[0].Surface = "Asphalt";
            RebuildRoads();
            // v2.13.1: manifest seeding (exported-exe empty library fix)
            int manifestOnDisk = DefaultAssetFiles.Count(f =>
                Godot.FileAccess.FileExists("res://assets_imported/" + f));
            Check("default-asset-manifest", DefaultAssetFiles.Length >= 45
                && manifestOnDisk == DefaultAssetFiles.Length
                && _assetDefs.Count >= 45,
                $"manifest={DefaultAssetFiles.Length} onDisk={manifestOnDisk} library={_assetDefs.Count}");
            // v2.13.1: screen-space point picking + hover
            var nodeScreen = _camera.UnprojectPosition(_roads[0].Nodes[0] + Vector3.Up * 0.4f);
            bool hoverHit = TryHoverPoint(nodeScreen + new Vector2(20, 0), out _);
            UpdateHover(nodeScreen);
            Check("point-picking", hoverHit && _hoverMarker.Visible && PointPickPx >= 28f,
                $"pickPx={PointPickPx}");
            _hoverMarker.Visible = false;
            // v2.13.1: top menus wired (invoke real actions)
            float camBefore = _camDist; _camDist = 123f;
            bool menuOk = _topMenus.Count == 6
                && _topMenus.Values.All(m => m.ItemCount >= 3)
                && InvokeMenuAction("View", "Reset Camera") && _camDist == 60f
                && InvokeMenuAction("Selection", "Deselect");
            _camDist = camBefore; UpdateCamera();
            Check("top-menus", menuOk,
                string.Join(",", _topMenus.Select(kv => kv.Key + ":" + kv.Value.ItemCount)));
            // v2.14: changeable textures DTO roundtrip (placed + road + def + sign)
            string texRel = ImportUserTextureFromRes("GSDBrickRoad_Diffuse.png");
            var texHouse = _placedAssets.FirstOrDefault(pa => pa.DefName == "bd_house")
                           ?? _placedAssets[0];
            texHouse.TexturePath = texRel; texHouse.TintHex = "#ffcc88"; texHouse.TexScale = 2.5f;
            RebuildPlacedNode(texHouse);
            _roads[0].CustomTexture = texRel; _roads[0].TintHex = "#88ccff"; _roads[0].TexScale = 1.5f;
            _roads[0].TerrainTexture = texRel;
            if (_patches.Count > 0) _patches[0].CustomTexture = texRel;
            if (_prefabs.Count > 0) { _prefabs[0].Surface = "Brick"; _prefabs[0].CustomTexture = texRel; }
            if (_signs.Count > 0) _signs[0].TexturePath = texRel;
            var texDef = _assetDefs.FirstOrDefault(d => d.Name == "bd_shop");
            if (texDef != null) { texDef.TexturePath = texRel; texDef.TintHex = "#aaffaa"; }
            string texJson = Snapshot();
            Restore(texJson);
            var texHouse2 = _placedAssets.FirstOrDefault(pa => pa.DefName == texHouse.DefName
                && pa.TexturePath == texRel);
            var texDef2 = _assetDefs.FirstOrDefault(d => d.Name == "bd_shop");
            Check("texture-roundtrip",
                texJson.Contains("textures_user/GSDBrickRoad_Diffuse.png")
                && texHouse2 != null && texHouse2.TintHex == "#ffcc88"
                && Mathf.Abs(texHouse2.TexScale - 2.5f) < 0.01f
                && _roads[0].CustomTexture == texRel && _roads[0].TintHex == "#88ccff"
                && _roads[0].TerrainTexture == texRel
                && _patches[0].CustomTexture == texRel
                && _prefabs[0].CustomTexture == texRel && _prefabs[0].Surface == "Brick"
                && _signs[0].TexturePath == texRel
                && texDef2 != null && texDef2.TexturePath == texRel
                && LoadUserTexture(texRel) != null
                && _texPanel != null,
                $"placed={texHouse2?.TexturePath} road={_roads[0].CustomTexture}");
            // texture file packs into .bdmap under assets/textures_user/
            string texBdmap = ProjectSettings.GlobalizePath("user://selftest_tex.bdmap");
            WriteBdmap(texBdmap);
            bool texPacked;
            using (var z = System.IO.Compression.ZipFile.OpenRead(texBdmap))
                texPacked = z.Entries.Any(e =>
                    e.FullName == "assets/textures_user/GSDBrickRoad_Diffuse.png");
            Check("texture-bdmap-pack", texPacked);
            // v2.15 move-tool regression: click a finished-road node with
            // Select item + Move tool (Md's exact report), gizmo must
            // attach and dragging must move the node.
            string moveSnap = Snapshot();
            SetItemType("Select");
            SetTool("Move");
            var moveRoad = _roads[0];
            int moveIdx = System.Math.Min(1, moveRoad.Nodes.Count - 1);
            var nodeBefore = moveRoad.Nodes[moveIdx];
            var nodeClick = _camera.UnprojectPosition(nodeBefore + Vector3.Up * 0.4f);
            DetachGizmo();
            OnLeftPress(nodeClick);
            bool nodePicked = _gizmo.Visible && _gizmoLabel.Contains("node") && _toolDragging;
            ToolDragMotion(nodeClick + new Vector2(70, -25));
            bool nodeMoved = moveRoad.Nodes[moveIdx].DistanceTo(nodeBefore) > 0.5f;
            EndDrag();
            Check("move-tool-road-node", nodePicked && nodeMoved && !AnyDragActive,
                $"label={_gizmoLabel} before={nodeBefore} after={moveRoad.Nodes[moveIdx]}");
            // gizmo-axis drag on a placed asset
            var moveAsset = _placedAssets[0];
            var assetClick = _camera.UnprojectPosition(moveAsset.Pos + Vector3.Up * 2f);
            OnLeftPress(assetClick);
            EndDrag();
            UpdateGizmo();
            var axOrigin = _camera.UnprojectPosition(_gizmo.Position);
            var axTip = _camera.UnprojectPosition(_gizmo.Position + Vector3.Right * _gizmoLength);
            float assetXBefore = moveAsset.Pos.X;
            bool axisPress = TryGizmoPress((axOrigin + axTip) / 2f);
            DragGizmoMotion((axOrigin + axTip) / 2f + (axTip - axOrigin) * 0.6f);
            bool axisMoved = System.Math.Abs(moveAsset.Pos.X - assetXBefore) > 0.1f;
            EndDrag();
            Check("move-tool-gizmo-axis", axisPress && axisMoved && _gizmoAxis == -1,
                $"x {assetXBefore:0.0}->{moveAsset.Pos.X:0.0}");
            // body drag + Esc cancel restores
            var escBefore = moveAsset.Pos;
            var escClick = _camera.UnprojectPosition(moveAsset.Pos + Vector3.Up * 2f) + new Vector2(0, 45);
            OnLeftPress(escClick);
            ToolDragMotion(escClick + new Vector2(80, 0));
            bool escMoved = moveAsset.Pos.DistanceTo(escBefore) > 0.5f;
            bool escCancelled = CancelDrag();
            Check("move-tool-esc-cancel", escMoved && escCancelled
                && moveAsset.Pos.DistanceTo(escBefore) < 0.01f && !AnyDragActive,
                $"pos={moveAsset.Pos}");
            // rotate + scale tools on placed asset
            SetTool("Rotate");
            float rotBefore = moveAsset.RotY;
            var rotClick = _camera.UnprojectPosition(moveAsset.Pos + Vector3.Up * 2f) + new Vector2(0, 45);
            OnLeftPress(rotClick);
            ToolDragMotion(rotClick + new Vector2(60, 0));
            EndDrag();
            SetTool("Scale");
            float scaleBefore = moveAsset.Scale;
            var scaleClick = _camera.UnprojectPosition(moveAsset.Pos + Vector3.Up * 2f) + new Vector2(0, 45);
            OnLeftPress(scaleClick);
            ToolDragMotion(scaleClick + new Vector2(0, -80));
            EndDrag();
            Check("rotate-scale-tools",
                System.Math.Abs(moveAsset.RotY - rotBefore) > 1f
                && moveAsset.Scale > scaleBefore,
                $"rot {rotBefore:0}->{moveAsset.RotY:0} scale {scaleBefore:0.00}->{moveAsset.Scale:0.00}");
            // UI theme + active tool/item highlight state
            SetTool("Move");
            Check("ui-theme-active-tool", _uiTheme != null
                && _toolButtons.TryGetValue("Move", out var moveBtn) && moveBtn.ButtonPressed
                && _itemButtons.Count >= 9,
                $"tools={_toolButtons.Count} items={_itemButtons.Count}");
            Restore(moveSnap);
            DetachGizmo();

            // v2.16 MCP bridge dispatch (simulated bridge JSON, main thread)
            string mcpSnap = Snapshot();
            int roadsBeforeMcp = _roads.Count;
            string mcpReply = DispatchMcpCommand(
                "{\"command\":\"create_road\",\"params\":{\"name\":\"McpRoad\",\"points\":[[0,0,300],[400,0,300],[800,0,340]],\"preset\":\"National\",\"surface\":\"Brick\"}}");
            Check("mcp-create-road", mcpReply.Contains("\"ok\":true")
                && _roads.Count == roadsBeforeMcp + 1
                && _roads[^1].Name == "McpRoad" && _roads[^1].Width == 14f
                && _roads[^1].Surface == "Brick", mcpReply);
            string mcpPlace = DispatchMcpCommand(
                "{\"command\":\"place_model\",\"params\":{\"asset\":\"bd_house\",\"pos\":[50,0,320],\"rot\":30}}");
            string mcpList = DispatchMcpCommand("{\"command\":\"list_objects\"}");
            string mcpInfo = DispatchMcpCommand("{\"command\":\"get_map_info\"}");
            string mcpBad = DispatchMcpCommand(
                "{\"command\":\"place_model\",\"params\":{\"asset\":\"no_such_model\",\"pos\":[0,0,0]}}");
            Check("mcp-place-list-info", mcpPlace.Contains("\"ok\":true")
                && mcpList.Contains("McpRoad") && mcpInfo.Contains("\"version\":\"2.16.1\"")
                && mcpBad.Contains("\"ok\":false"), mcpPlace);
            string mcpHw = DispatchMcpCommand(
                "{\"command\":\"generate_highway\",\"params\":{\"from\":[0,0,600],\"to\":[5000,0,600],\"name\":\"McpHighway\"}}");
            var hwRoad = _roads.FirstOrDefault(r => r.Name == "McpHighway");
            Check("mcp-generate-highway", mcpHw.Contains("\"ok\":true") && hwRoad != null
                && RoadLength(hwRoad) > 4900f, hwRoad != null ? RoadLength(hwRoad).ToString("0") : "null");
            Restore(mcpSnap);
            // v2.16 quality presets apply (MSAA / SSAO / shadow / radius)
            ApplyQuality("Low", false);
            bool lowOk = GetViewport().Msaa3D == Viewport.Msaa.Disabled
                && _env != null && !_env.SsaoEnabled && !_env.GlowEnabled
                && _sun != null && !_sun.ShadowEnabled && StreamingRadius == 400f;
            ApplyQuality("High", false);
            bool highOk = GetViewport().Msaa3D == Viewport.Msaa.Msaa4X
                && _env.SsaoEnabled && _sun.ShadowEnabled && StreamingRadius == 1200f;
            ApplyQuality("Medium", false);
            Check("quality-presets", lowOk && highOk && StreamingRadius == 700f
                && VegCapRoad == 300, $"low={lowOk} high={highOk}");
            // v2.16 sector streaming: 5km highway + 200 models, camera
            // forward -> behind hides, return -> reappears (Md's ask).
            string streamSnap = Snapshot();
            var savedCamTarget = _camTarget;
            var highway = GenerateHighway(new Vector3(0, 0, 1000),
                new Vector3(5000, 0, 1000), 14f, "Asphalt HD", "StreamHighway", false);
            var coneDef = _assetDefs.FirstOrDefault(d => d.Name == "bd_cone")
                          ?? _assetDefs[0];
            _batchPlacing = true;
            var streamModels = new List<PlacedAsset>();
            for (int i = 0; i < 200; i++)
            {
                var placed = PlaceAsset(coneDef, new Vector3(i * 25f, 0, 1012), 0f, 1f);
                if (placed != null) streamModels.Add(placed);
            }
            _batchPlacing = false;
            _selectedAsset = null;
            ApplyQuality("Low", false); // 400m radius
            _camTarget = new Vector3(0, 0, 1000);
            UpdateStreaming(true);
            int nearVisible = streamModels.Count(m => m.Node.Visible);
            bool farHidden = streamModels.Count >= 200
                && !streamModels[^1].Node.Visible && streamModels[0].Node.Visible;
            int sectorsAtStart = _sectorsLoaded, sectorsTotalAll = _sectorsTotal;
            _camTarget = new Vector3(5000, 0, 1000); // fly to far end
            UpdateStreaming(true);
            bool farShownNearHidden = streamModels[^1].Node.Visible
                && !streamModels[0].Node.Visible;
            _camTarget = new Vector3(0, 0, 1000); // come back
            UpdateStreaming(true);
            bool backAgain = streamModels[0].Node.Visible && !streamModels[^1].Node.Visible;
            Check("sector-streaming-5km", farHidden && farShownNearHidden && backAgain
                && nearVisible > 0 && nearVisible < 100
                && sectorsAtStart < sectorsTotalAll,
                $"models={streamModels.Count} nearVisible={nearVisible} sectors={sectorsAtStart}/{sectorsTotalAll}");
            // selected model never hidden by streaming
            _selectedAsset = streamModels[^1];
            UpdateStreaming(true);
            Check("streaming-selected-kept", streamModels[^1].Node.Visible);
            _selectedAsset = null;
            // perf HUD text (FPS / draw / sectors / MCP)
            UpdatePerfHud(true);
            Check("perf-hud", _perfLabel != null && _perfLabel.Text.Contains("FPS")
                && _perfLabel.Text.Contains("Sec ") && _perfLabel.Text.Contains("MCP"),
                _perfLabel?.Text);
            Check("mcp-bridge-listening", _mcpListening && McpCommands.Length >= 20,
                $"listening={_mcpListening} commands={McpCommands.Length}");
            Restore(streamSnap);
            _camTarget = savedCamTarget;
            ApplyQuality("Medium", false);
            UpdateStreaming(true);
            UpdateCamera();

            // v2.16 point-by-point features + changeable sector size
            SetSectorSize(500f);
            bool sector500 = _sectorSize == 500f
                && SectorOf(new Vector3(600, 0, 0)) == (1, 0)
                && SectorOf(new Vector3(600, 0, 0)) != (3, 0);
            SetSectorSize(100f);
            bool sector100 = SectorOf(new Vector3(600, 0, 0)) == (6, 0);
            SetSectorSize(200f);
            Check("sector-size-changeable", sector500 && sector100
                && _sectorSize == 200f, $"500={sector500} 100={sector100}");
            string extraSnap = Snapshot();
            _selectedAsset = _placedAssets[0];
            int placedBeforeDup = _placedAssets.Count;
            bool dupOk = DuplicateAnySelected()
                && _placedAssets.Count == placedBeforeDup + 1;
            CopySelectedModel();
            var pasted = PasteModel();
            Check("copy-paste-duplicate-model", dupOk && pasted != null
                && _placedAssets.Count == placedBeforeDup + 2,
                $"placed {_placedAssets.Count}");
            ClearMeasure();
            AddMeasurePointAt(new Vector3(0, 0, 0));
            AddMeasurePointAt(new Vector3(300, 0, 400));
            AddMeasurePointAt(new Vector3(300, 0, 900));
            Check("measure-tool", Mathf.Abs(MeasureTotal() - 1000f) < 0.1f,
                $"total={MeasureTotal():0.0}m");
            ClearMeasure();
            var bmTarget = _camTarget;
            _camTarget = new Vector3(123, 0, 456);
            SaveBookmark(1);
            _camTarget = Vector3.Zero;
            bool bmOk = RecallBookmark(1) && _camTarget == new Vector3(123, 0, 456);
            _camTarget = bmTarget; UpdateCamera(); UpdateStreaming(true);
            Check("camera-bookmark", bmOk);
            ApplyGridStep(10f);
            bool gridOk = _gridStep == 10f && _gridNode != null;
            ApplyGridStep(5f);
            _snapToGround = true;
            _selectedAsset = _placedAssets[0];
            _selectedAsset.Pos = new Vector3(_selectedAsset.Pos.X, 7f, _selectedAsset.Pos.Z);
            SnapSelectedToGround();
            bool snapOk = _selectedAsset.Pos.Y == 0f;
            _snapToGround = false;
            Check("grid-and-snap-ground", gridOk && snapOk && _gridStep == 5f);
            string stats = MapStatisticsText();
            Check("map-statistics", stats.Contains("km") && stats.Contains("Sectors")
                && stats.Contains("Placed models"), stats.Split('\n')[0]);
            string sectorOnlyPath = ProjectSettings.GlobalizePath("user://selftest_sector_only.json");
            _camTarget = _roads[0].Nodes[0];
            ExportCurrentSector(sectorOnlyPath);
            bool sectorOnlyOk = System.IO.File.Exists(sectorOnlyPath)
                && System.IO.File.ReadAllText(sectorOnlyPath).Contains("sector [");
            _camTarget = bmTarget; UpdateCamera(); UpdateStreaming(true);
            Check("export-current-sector", sectorOnlyOk);
            Restore(extraSnap);
            _selectedAsset = null;
            UpdateStreaming(true);

            // v2.16 road markings + zebra crossing
            string markSnap = Snapshot();
            _roads[0].MarkCenter = "Double";
            _roads[0].MarkCenterColor = "White";
            _roads[0].MarkEdge = false;
            _roads[0].MarkLanes = 4;
            _roads[0].MarkArrows = "Straight";
            _roads[0].MarkArrowInterval = 40f;
            string markJson = Snapshot();
            Restore(markJson);
            Check("road-markings-roundtrip",
                _roads[0].MarkCenter == "Double" && !_roads[0].MarkEdge
                && _roads[0].MarkLanes == 4 && _roads[0].MarkArrows == "Straight"
                && RoadLanes(_roads[0]) == 4
                && markJson.Contains("\"MarkCenter\": \"Double\""),
                $"{_roads[0].MarkCenter} lanes={RoadLanes(_roads[0])}");
            int crossingsBefore = _crossings.Count;
            string crossReply = DispatchMcpCommand(
                "{\"command\":\"add_zebra_crossing\",\"params\":{\"pos\":[10,0,10],\"rot\":30,\"width\":14}}");
            string markReply = DispatchMcpCommand(
                "{\"command\":\"set_road_markings\",\"params\":{\"index\":0,\"center\":\"Dashed\",\"centerColor\":\"Yellow\",\"edge\":true,\"lanes\":0,\"arrows\":\"Left\"}}");
            string crossJson = Snapshot();
            Restore(crossJson);
            Check("zebra-crossing-mcp", crossReply.Contains("\"ok\":true")
                && markReply.Contains("\"ok\":true")
                && _crossings.Count == crossingsBefore + 1
                && _crossings[^1].Width == 14f
                && _roads[0].MarkCenter == "Dashed"
                && _roads[0].MarkArrows == "Left",
                $"crossings={_crossings.Count}");
            Restore(markSnap);
            UpdateStreaming(true);
            Check("production-version", AppVersion == "2.16.1", AppVersion);
            foreach (var (ext, fn) in new (string, System.Action<string>)[]
                { ("unitypack", ExportUnityPack), ("unrealpack", ExportUnrealPack), ("godotpack", ExportGodotPack) })
            {
                string packPath = ProjectSettings.GlobalizePath($"user://selftest.{ext}");
                fn(packPath);
                bool ok = System.IO.File.Exists(packPath);
                if (ok)
                {
                    using var z = System.IO.Compression.ZipFile.OpenRead(packPath);
                    ok = z.Entries.Any(e => e.FullName == "map.json") &&
                         z.Entries.Any(e => e.FullName.StartsWith("README"));
                }
                Check(ext + "-export", ok);
            }
            string bdmapPath = ProjectSettings.GlobalizePath("user://selftest_map.bdmap");
            WriteBdmap(bdmapPath);
            string roundtrip = ReadBdmapOrJson(bdmapPath);
            Check("bdmap-pack-roundtrip", roundtrip.Contains("Road_01"),
                $"{new System.IO.FileInfo(bdmapPath).Length} bytes");
            string plainPath = ProjectSettings.GlobalizePath("user://selftest_old.bdmap");
            System.IO.File.WriteAllText(plainPath, Snapshot());
            Check("bdmap-old-json-compat", ReadBdmapOrJson(plainPath).Contains("Road_01"));
            string objPath = ProjectSettings.GlobalizePath("user://selftest_export.obj");
            ExportObj(objPath);
            Check("obj-export", System.IO.File.Exists(objPath) &&
                System.IO.File.ReadAllText(objPath).Contains("\nf "),
                System.IO.File.Exists(objPath) ? $"{new System.IO.FileInfo(objPath).Length} bytes" : "missing");
            string pngPath = ProjectSettings.GlobalizePath("user://selftest_map.png");
            ExportTopPng(pngPath);
            Check("png-export", System.IO.File.Exists(pngPath) &&
                new System.IO.FileInfo(pngPath).Length > 5000);
            string sectorPath = ProjectSettings.GlobalizePath("user://selftest.sectorpack");
            ExportSectors(sectorPath);
            string sectorDir = ProjectSettings.GlobalizePath("user://selftest_sectors");
            Check("sector-export", System.IO.File.Exists(
                System.IO.Path.Combine(sectorDir, "index.json")));
            SaveSettings();
            Check("settings-saved", System.IO.File.Exists(SettingsPath));
            float snapBefore = _gridSnap;
            LoadSettings();
            Check("settings-roundtrip", _gridSnap == snapBefore);
        }
        catch (System.Exception ex)
        {
            Check("exception", false, ex.Message);
        }
        GD.Print($"SELFTEST DONE pass={pass} fail={fail}");
        StopMcpBridge(updateHud: false);
        GetTree().Quit(fail == 0 ? 0 : 1);
    }
}
