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
        MakeButton("Validate", new Vector2(1152, 4), top, ShowValidation, "Validate Map (error/warning/suggestion, double-click focus)", "check");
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
            "*.json ; Map Data JSON",
            "*.collision.glb ; Collision-only GLB (*_collision meshes)",
            "*.collision.obj ; Collision-only OBJ (*_collision meshes)" };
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
            else if (lower.EndsWith(".collision.glb")) ExportCollisionGlb(path);
            else if (lower.EndsWith(".collision.obj")) ExportCollisionObj(path);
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

    // Legacy string view of Validator Pro issues (self-tests / status).
    List<string> ValidateMap() =>
        ValidateMapPro().Select(i => i.Line).ToList();

    void ShowValidation() => ShowValidatorPro();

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
            if (n.StartsWith("Node_") || n.StartsWith("Center") || n.StartsWith("Ctrl_") || n.StartsWith("Arrow") || n.StartsWith("EntryPoint") || n.StartsWith("ExitPoint") || n == "CollisionPreviewBox" || n == "CenterMarker" || n == "MissingLabel" || n.StartsWith("Preview_") || n.StartsWith("RampLabel") || n.StartsWith("RampDraw"))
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
        // Test-profile guard: a persisted Streaming=Off (e.g. left by a
        // --streaming-off screenshot run + SaveSettings) makes
        // ApplyQuality keep radius 0, failing quality-presets /
        // sector-streaming-5km / terrain-chunk-streaming even though
        // the code is fine. Force Medium for the test, restore the
        // profile value before the final SaveSettings below.
        string profileStreaming = _streamingMode;
        if (_streamingMode == "Off") SetStreamingMode("Medium");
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
                _quickButtons.Count == 17 && _quickButtons.TrueForAll(b =>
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
            // Built-in update server (update.json) fixtures:
            // newer detected, same = up-to-date, bad/empty = fallback.
            bool srvNew = TryParseUpdateJson(
                "{\"version\":\"2.19.0\",\"download_url\":\"https://example.com/update/download.php?f=x.zip\",\"notes\":\"new\",\"sha256\":\"ABC123\"}",
                "https://example.com/update",
                out string srvVer, out _, out string srvZip, out string srvSha);
            bool srvSame = TryParseUpdateJson(
                "{\"version\":\"" + AppVersion + "\",\"download_url\":\"download.php?f=x.zip\",\"notes\":\"\"}",
                "example.com/update/",
                out string sameVer, out _, out string sameZip, out _);
            bool srvBad = TryParseUpdateJson("not json", "https://example.com",
                out _, out _, out _, out _);
            bool srvEmpty = TryParseUpdateJson(
                "{\"version\":\"\",\"download_url\":\"\"}", "https://example.com",
                out _, out _, out _, out _);
            Check("update-server-newer", srvNew && IsNewer(srvVer, AppVersion)
                && srvZip.EndsWith("x.zip") && srvSha == "abc123",
                $"{srvVer} vs {AppVersion}");
            Check("update-server-uptodate", srvSame && !IsNewer(sameVer, AppVersion)
                && sameZip == "https://example.com/update/download.php?f=x.zip",
                sameZip);
            Check("update-server-fallback", !srvBad && !srvEmpty
                && NormalizeUpdateServerUrl("") == ""
                && UpdateJsonUrl("example.com/update/")
                    == "https://example.com/update/update.json"
                && UpdateJsonUrl("https://example.com/update/update.json")
                    == "https://example.com/update/update.json",
                "bad/empty -> GitHub fallback");
            // Built-in update server: address is obfuscated in code;
            // verify by length + SHA256 only (never plain in tests).
            string hiddenBase = BuiltInUpdateBase();
            string hiddenSha;
            using (var sha = System.Security.Cryptography.SHA256.Create())
                hiddenSha = Convert.ToHexString(sha.ComputeHash(
                    System.Text.Encoding.UTF8.GetBytes(hiddenBase)))
                    .ToLowerInvariant();
            string scrubbed = ScrubHidden(
                "see " + hiddenBase + "/update.json and " +
                new Uri(hiddenBase).Host + " end");
            Check("update-hidden-server",
                hiddenBase.Length == 24 && hiddenBase.StartsWith("https://")
                && hiddenSha == "6ce2e91f1be6844fd00175f933755e45922fe603cdd00fdcd43c88702302b38b"
                && UpdateJsonUrl(hiddenBase) == hiddenBase + "/update.json"
                && !scrubbed.Contains(new Uri(hiddenBase).Host)
                && !scrubbed.Contains("https://"),
                $"len={hiddenBase.Length} sha={hiddenSha[..8]}");
            // Bot-check solver: known AES-128-CBC vector.
            string challengeHtml =
                "<script src=\"aes.js\"></script><script>" +
                "var a=toNumbers(\"f655ba9d09a112d4968c63579db590b4\")," +
                "b=toNumbers(\"98344c2eee86c3994890592585b49f80\")," +
                "c=toNumbers(\"03e946cb3d2648f1117b6839e479a83a\");" +
                "document.cookie=\"__test=\"+toHex(slowAES.decrypt(c,2,a,b));" +
                "</script>";
            bool solved = TrySolveBotChallenge(challengeHtml, out string botCookie);
            bool rejected = !TrySolveBotChallenge("<html>hello</html>", out _)
                && !TrySolveBotChallenge(
                    "toNumbers(\"00\") toNumbers(\"11\")", out _);
            Check("update-bot-challenge", solved
                && botCookie == "__test=a4ab21be42c5ca6d5fd36f5acf1e2be0"
                && LooksLikeBotChallenge(challengeHtml) && rejected,
                botCookie);
            // Update dialog as users see it: version + notes +
            // Download & Install, no address / external-site button.
            ShowUpdateDialogDemo();
            var dlgButtons = _updatePanel.GetChildren()
                .OfType<Button>().Select(b => b.Text).ToList();
            Check("update-dialog-hidden",
                _updatePanel.Visible
                && _updateTitle.Text.Contains("2.19.0")
                && !_updateTitle.Text.Contains("http")
                && !_updateNotes.Text.Contains("http")
                && !_updateProgress.Text.Contains("http")
                && dlgButtons.Contains("Download & Install")
                && dlgButtons.Contains("Rollback to Previous Version")
                && !dlgButtons.Any(t => t.Contains("GitHub")
                    || t.Contains("http")),
                string.Join("|", dlgButtons));
            _updatePanel.Visible = false;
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
            SetViewMode("Editing", announce: false); // hover marker = editing aid
            UpdateHover(nodeScreen);
            Check("point-picking", hoverHit && _hoverMarker.Visible && PointPickPx >= 28f,
                $"pickPx={PointPickPx}");
            _hoverMarker.Visible = false;
            SetViewMode("Realistic", announce: false);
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
                && mcpList.Contains("McpRoad") && mcpInfo.Contains("\"version\":\"2.18.1\"")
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

            // ---- v2.17.0 Phase 1+2 pro features ----
            string proSnap2 = Snapshot();
            var proCamTarget = _camTarget;
            float proCamYaw = _camYaw, proCamPitch = _camPitch, proCamDist = _camDist;
            // 1. multi-select: Shift+click toggle + rubber-band box select
            var pa0 = _placedAssets[0];
            var pa1 = _placedAssets[1];
            var pa2 = _placedAssets[2];
            SetMultiSelection(new[] { SelModel(pa0) }, announce: false);
            var pa1Screen = _camera.UnprojectPosition(pa1.Pos + Vector3.Up * 2f);
            bool shiftAdd = TryShiftTogglePick(pa1Screen);
            bool shiftCount2 = _multiSel.Count == 2
                && _multiPropsPanel.Visible && _multiMarkers.Count == 2;
            bool shiftRemove = TryShiftTogglePick(pa1Screen)
                && _multiSel.Count == 1;
            var boxPts = new[] { pa0, pa1, pa2 }
                .Select(a => _camera.UnprojectPosition(a.Pos + Vector3.Up * 2f))
                .ToList();
            var boxRect = new Rect2(
                boxPts.Min(q => q.X) - 70, boxPts.Min(q => q.Y) - 70,
                boxPts.Max(q => q.X) - boxPts.Min(q => q.X) + 140,
                boxPts.Max(q => q.Y) - boxPts.Min(q => q.Y) + 140);
            int boxCount = SelectInScreenRect(boxRect, false);
            bool boxOk = boxCount >= 3
                && _multiSel.Contains(SelModel(pa0))
                && _multiSel.Contains(SelModel(pa1))
                && _multiSel.Contains(SelModel(pa2));
            BeginBand(boxRect.Position);
            UpdateBand(boxRect.End);
            bool bandOk = FinishBand(boxRect.End) && !_bandActive
                && _multiSel.Count >= 3;
            Check("multi-select-shift-box",
                shiftAdd && shiftCount2 && shiftRemove && boxOk && bandOk,
                $"shift={shiftAdd}/{shiftRemove} box={boxCount}");
            // 2. multi move (one undo) + duplicate + delete
            SetMultiSelection(new[] { SelModel(pa0), SelModel(pa1), SelModel(pa2) },
                announce: false);
            var moveStarts = new[] { pa0.Pos, pa1.Pos, pa2.Pos };
            int undoBeforeMove = _undo.Count;
            var centroidScreen = _camera.UnprojectPosition(MultiCentroid());
            BeginMultiDrag(centroidScreen);
            ToolDragMotion(centroidScreen + new Vector2(60, -30));
            EndDrag();
            var delta0 = pa0.Pos - moveStarts[0];
            bool multiMoved = delta0.Length() > 0.5f
                && (pa1.Pos - moveStarts[1]).DistanceTo(delta0) < 0.01f
                && (pa2.Pos - moveStarts[2]).DistanceTo(delta0) < 0.01f
                && _undo.Count == undoBeforeMove + 1;
            int placedBeforeMulti = _placedAssets.Count;
            DuplicateMultiSelection();
            bool multiDup = _placedAssets.Count == placedBeforeMulti + 3
                && _multiSel.Count == 3;
            DeleteMultiSelection();
            bool multiDel = _placedAssets.Count == placedBeforeMulti
                && _multiSel.Count == 0;
            Check("multi-move-duplicate-delete",
                multiMoved && multiDup && multiDel,
                $"delta={delta0} placed={_placedAssets.Count}");
            Restore(proSnap2);
            // 3. hierarchy search / hide / lock / layer + DTO roundtrip
            pa0 = _placedAssets[0]; pa1 = _placedAssets[1]; pa2 = _placedAssets[2];
            ToggleHierarchy(true);
            _hierarchySearch.Text = "bd_house";
            RefreshHierarchy();
            bool searchOk = _hierarchyRowCount >= 1
                && _hierarchyRowCount < AllSelItems().Count;
            _hierarchySearch.Text = "";
            RefreshHierarchy();
            bool rowsOk = _hierarchyRowCount == AllSelItems().Count;
            SetItemFlags(SelModel(pa0), hidden: true);
            SetItemFlags(SelModel(pa1), locked: true);
            SetItemFlags(SelModel(pa2), layer: "Buildings");
            _layerVisible["Buildings"] = false;
            UpdateStreaming(true);
            bool hiddenOk = pa0.Node != null && !pa0.Node.Visible;
            bool layerHiddenOk = pa2.Node != null && !pa2.Node.Visible;
            _layerVisible["Buildings"] = true;
            UpdateStreaming(true);
            bool layerBackOk = pa2.Node != null && pa2.Node.Visible;
            _selectedAsset = null; DetachGizmo();
            TryPickEditable(_camera.UnprojectPosition(pa1.Pos + Vector3.Up * 2f));
            bool lockPickOk = _selectedAsset != pa1;
            EndDrag();
            string flagJson = Snapshot();
            Restore(flagJson);
            bool flagRoundtrip = _placedAssets[0].Hidden
                && _placedAssets[1].Locked
                && _placedAssets[2].Layer == "Buildings";
            bool oldDtoDefaults = NormLayer(null) == "Default"
                && new PlacedAssetDto().Layer == "Default"
                && !new PlacedAssetDto().Hidden
                && new RoadDto().GroupId == "";
            Check("hierarchy-search-hide-lock-layer",
                searchOk && rowsOk && hiddenOk && layerHiddenOk && layerBackOk
                && lockPickOk && flagRoundtrip && oldDtoDefaults,
                $"rows={_hierarchyRowCount} hidden={hiddenOk} lock={lockPickOk}");
            Restore(proSnap2);
            ToggleHierarchy(false);
            // 4. group / ungroup, member click selects whole group
            pa0 = _placedAssets[0]; pa1 = _placedAssets[1]; pa2 = _placedAssets[2];
            SetMultiSelection(new[] { SelModel(pa0), SelModel(pa1), SelModel(pa2) },
                announce: false);
            GroupSelection();
            string gid = pa0.GroupId;
            bool grouped = gid != "" && pa1.GroupId == gid && pa2.GroupId == gid;
            bool groupPersisted = Snapshot().Contains(gid);
            ClearMultiSelection(silent: true);
            DetachGizmo();
            bool groupPick = TryMultiMemberPick(SelModel(pa1),
                _camera.UnprojectPosition(pa1.Pos));
            bool groupSelected = _multiSel.Count == 3;
            EndDrag();
            UngroupSelection();
            bool ungrouped = pa0.GroupId == "" && pa1.GroupId == ""
                && pa2.GroupId == "";
            Check("group-ungroup-select",
                grouped && groupPersisted && groupPick && groupSelected
                && ungrouped, $"gid={gid} sel={_multiSel.Count}");
            // 5. align / distribute math (undoable)
            SetItemPos(SelModel(pa0), new Vector3(0, 0, 0));
            SetItemPos(SelModel(pa1), new Vector3(10, 0, 6));
            SetItemPos(SelModel(pa2), new Vector3(4, 0, 18));
            SetMultiSelection(new[] { SelModel(pa0), SelModel(pa1), SelModel(pa2) },
                announce: false);
            int undoBeforeAlign = _undo.Count;
            AlignSelection("left");
            bool alignLeft = pa0.Pos.X == 0 && pa1.Pos.X == 0 && pa2.Pos.X == 0;
            AlignSelection("centerZ");
            bool alignCenterZ = pa0.Pos.Z == 8f && pa1.Pos.Z == 8f
                && pa2.Pos.Z == 8f;
            SetItemPos(SelModel(pa0), new Vector3(0, 0, 0));
            SetItemPos(SelModel(pa1), new Vector3(3, 0, 0));
            SetItemPos(SelModel(pa2), new Vector3(10, 0, 0));
            DistributeSelection(true);
            bool distributeOk = pa1.Pos.X == 5f;
            Check("align-distribute-math",
                alignLeft && alignCenterZ && distributeOk
                && _undo.Count >= undoBeforeAlign + 3,
                $"left={alignLeft} cz={alignCenterZ} distX={pa1.Pos.X}");
            Restore(proSnap2);
            // 6. clipboard across maps (file-backed)
            pa0 = _placedAssets[0]; pa1 = _placedAssets[1];
            var clipOrigPos = pa0.Pos;
            string clipDef = pa0.DefName;
            SetMultiSelection(new SelItem[]
                { SelModel(pa0), SelModel(pa1), SelSign(_signs[0]) },
                announce: false);
            bool copied = CopySelectionToClipboard()
                && System.IO.File.Exists(ClipboardPath);
            var emptyDto = System.Text.Json.JsonSerializer
                .Deserialize<MapDto>(Snapshot());
            emptyDto.PlacedAssets.Clear(); emptyDto.Signs.Clear();
            emptyDto.Roads.Clear(); emptyDto.Prefabs.Clear();
            emptyDto.Patches.Clear(); emptyDto.Triggers.Clear();
            emptyDto.Waters.Clear(); emptyDto.Crossings.Clear();
            emptyDto.Objects.Clear();
            Restore(System.Text.Json.JsonSerializer.Serialize(emptyDto));
            bool otherMap = _placedAssets.Count == 0 && _signs.Count == 0;
            var pastedModel = PasteClipboard();
            bool pasteOk = pastedModel != null && _placedAssets.Count == 2
                && _signs.Count == 1 && _multiSel.Count == 3;
            bool pasteOffset = _placedAssets.Any(a => a.DefName == clipDef
                && a.Pos.DistanceTo(clipOrigPos + new Vector3(5, 0, 5)) < 0.01f);
            Check("clipboard-across-maps",
                copied && otherMap && pasteOk && pasteOffset,
                $"placed={_placedAssets.Count} signs={_signs.Count}");
            Restore(proSnap2);
            // 7. camera: ortho / views / focus / Alt+1 / bookmark intact
            pa0 = _placedAssets[0];
            SetMultiSelection(new[] { SelModel(pa0) }, announce: false);
            bool focusOk = FocusSelected()
                && _camTarget.DistanceTo(pa0.Pos) < 0.01f;
            ToggleOrtho();
            bool orthoOk = _ortho
                && _camera.Projection == Camera3D.ProjectionType.Orthogonal
                && _camera.Size > 0;
            ToggleOrtho();
            bool perspOk = !_ortho
                && _camera.Projection == Camera3D.ProjectionType.Perspective;
            SetCameraView("Top");
            bool topOk = _camPitch < -1.4f;
            SetCameraView("Front");
            bool frontOk = Mathf.Abs(_camYaw) < 0.01f
                && Mathf.Abs(_camPitch) < 0.01f;
            SetCameraView("Side");
            bool sideOk = Mathf.Abs(_camYaw - Mathf.Pi / 2f) < 0.01f;
            SetCameraView("Bottom");
            bool bottomOk = _camPitch > 1.4f;
            _UnhandledInput(new InputEventKey
                { Keycode = Key.Key1, AltPressed = true, Pressed = true });
            bool altViewOk = _camPitch < -1.4f;
            _camTarget = new Vector3(11, 0, 22);
            SaveBookmark(0);
            _camTarget = Vector3.Zero;
            bool bookmarkIntact = RecallBookmark(0)
                && _camTarget == new Vector3(11, 0, 22);
            Check("camera-ortho-views-focus",
                focusOk && orthoOk && perspOk && topOk && frontOk && sideOk
                && bottomOk && altViewOk && bookmarkIntact,
                $"pitch={_camPitch:0.00} ortho={_ortho}");
            // 8. camera speed persisted + Shift/Alt factors
            _camSpeed = 2.5f;
            SaveSettings();
            _camSpeed = 1f;
            LoadSettings();
            bool speedOk = Mathf.Abs(_camSpeed - 2.5f) < 0.01f
                && Mathf.Abs(CameraSpeedFactor(true, false) - 7.5f) < 0.01f
                && Mathf.Abs(CameraSpeedFactor(false, true) - 0.75f) < 0.01f
                && Mathf.Abs(CameraSpeedFactor(false, false) - 2.5f) < 0.01f;
            _camSpeed = 1f;
            SaveSettings();
            Check("camera-speed-persisted", speedOk, $"speed={_camSpeed}");
            // 9. MCP set_object_flags + list_objects flags + select_objects
            string flagReply = DispatchMcpCommand(
                "{\"command\":\"set_object_flags\",\"params\":{\"kind\":\"model\",\"index\":0,\"hidden\":true,\"layer\":\"Buildings\",\"group\":\"grp-mcp\"}}");
            string listReply = DispatchMcpCommand(
                "{\"command\":\"list_objects\",\"params\":{}}");
            string selReply = DispatchMcpCommand(
                "{\"command\":\"select_objects\",\"params\":{\"items\":[{\"kind\":\"model\",\"index\":1},{\"kind\":\"sign\",\"index\":0}]}}");
            bool mcpFlagsOk = flagReply.Contains("\"ok\":true")
                && listReply.Contains("\"layer\":\"Buildings\"")
                && listReply.Contains("\"group\":\"grp-mcp\"")
                && listReply.Contains("\"hidden\":true")
                && selReply.Contains("\"count\":2")
                && _multiSel.Count == 2
                && McpCommands.Contains("set_object_flags")
                && McpCommands.Contains("select_objects");
            Check("mcp-object-flags-select", mcpFlagsOk, flagReply);
            Restore(proSnap2);
            foreach (var layer in LayerNames) _layerVisible[layer] = true;
            _ortho = false;
            _camTarget = proCamTarget; _camYaw = proCamYaw;
            _camPitch = proCamPitch; _camDist = proCamDist;
            UpdateCamera();
            UpdateStreaming(true);
            if (_hierarchyPanel.Visible) ToggleHierarchy(false);


            // ---- v2.17.0 Phase 3 road-pro ----
            string rpSnap = Snapshot();
            var rpRoad = _roads[0];
            rpRoad.LaneCount = 4; rpRoad.LaneWidth = 3.2f;
            rpRoad.ShoulderWidth = 1f; rpRoad.WidthFromLanes = true;
            rpRoad.LaneArrowsPerLane = true; rpRoad.MarkArrows = "Straight";
            NormalizeRoadWidth(rpRoad);
            bool laneWidthOk = Math.Abs(rpRoad.Width - 14.8f) < 0.01f
                && RoadLanes(rpRoad) == 4
                && Math.Abs(EffectiveLaneWidth(rpRoad) - 3.2f) < 0.01f;
            string rpJson = Snapshot();
            Restore(rpJson);
            bool laneRoundtrip = _roads[0].LaneCount == 4
                && _roads[0].WidthFromLanes && _roads[0].LaneArrowsPerLane
                && Math.Abs(_roads[0].Width - 14.8f) < 0.01f;
            Check("road-lanes-width-from-lanes", laneWidthOk && laneRoundtrip,
                $"width={_roads[0].Width:0.0} lanes={RoadLanes(_roads[0])}");
            rpRoad = _roads[0];
            rpRoad.BankAngleDeg = 10f; rpRoad.AutoBank = false;
            var rpPts = SampleSpline(rpRoad.Nodes);
            var bankMesh = RibbonMesh(rpPts, rpRoad.Width, 0.05f, 0f, rpRoad);
            var bankVerts = bankMesh.SurfaceGetArrays(0)
                [(int)Mesh.ArrayType.Vertex].AsVector3Array();
            bool bankTilt = bankVerts.Length >= 2
                && bankVerts[1].Y - bankVerts[0].Y > 1f;
            var curve = new RoadData
            {
                Name = "BankCurve", Width = 14f, AutoBank = true,
                Nodes = new() { new(0,0,0), new(40,0,0), new(70,0,25),
                    new(80,0,65), new(70,0,105) }
            };
            var curvePts = SampleSpline(curve.Nodes);
            var bankAngles = RoadBankAngles(curve, curvePts);
            float maxBank = bankAngles.Max(a => Math.Abs(a));
            float maxStep = 0f;
            for (int i = 1; i < bankAngles.Count; i++)
                maxStep = Math.Max(maxStep, Math.Abs(bankAngles[i] - bankAngles[i - 1]));
            Check("road-banking-manual-auto",
                bankTilt && maxBank > 1f && maxStep < 3f,
                $"tiltY={bankVerts[1].Y - bankVerts[0].Y:0.00} maxBank={maxBank:0.0} step={maxStep:0.00}");
            var rpUvs = bankMesh.SurfaceGetArrays(0)
                [(int)Mesh.ArrayType.TexUV].AsVector2Array();
            bool uvOk = rpUvs.Length >= 4 && rpUvs[0].X == 0f && rpUvs[1].X == 1f
                && rpUvs[^1].Y > rpUvs[0].Y + 1f;
            Check("road-uv-contract", uvOk,
                $"u={rpUvs[0].X}/{rpUvs[1].X} vEnd={rpUvs[^1].Y:0.0}");
            Restore(rpSnap);
            var jRoad = new RoadData
            {
                Name = "JMain", Width = 7f,
                Nodes = new() { new(200,0,200), new(260,0,200), new(320,0,200) }
            };
            _roads.Add(jRoad);
            bool jSnapOk = TryNearestRoadSpline(new Vector3(262, 0, 204),
                    null, 7f, out var hitRoad, out int hitSeg, out var hitPt)
                && hitRoad == jRoad && hitPt.DistanceTo(new Vector3(262,0,204)) < 6f;
            var junctionPt = InsertJunctionNode(jRoad, hitSeg, hitPt);
            var branchRoad = new RoadData
            {
                Name = "JBranch", Width = 7f,
                Nodes = new() { junctionPt, junctionPt + new Vector3(0, 0, 60) }
            };
            _roads.Add(branchRoad);
            RebuildRoads();
            bool seamOk = _roadsRoot.GetChildren().OfType<Node3D>()
                .Any(h => h.GetChildren().Any(c => c.Name == "JunctionPatch"));
            Check("junction-spline-snap-seam",
                jSnapOk && seamOk && jRoad.Nodes.Count == 4,
                $"hit={hitPt} nodes={jRoad.Nodes.Count} seam={seamOk}");
            Restore(rpSnap);
            var gRoad = new RoadData
            {
                Name = "GradeRoad", Width = 7f,
                Nodes = new() { new(400,0,0), new(420,10,0), new(440,0,0),
                    new(460,10,0), new(480,0,0) }
            };
            _roads.Add(gRoad);
            float gradeBefore = MaxRoadGrade(gRoad);
            bool gradeWarn = ValidateMap().Any(i => i.Contains("max grade"));
            SmoothRoadHeights(gRoad, pushUndo: false);
            float gradeAfter = MaxRoadGrade(gRoad);
            Check("elevation-smooth-grade",
                gradeBefore > 12f && gradeWarn && gradeAfter < gradeBefore,
                $"grade {gradeBefore:0}% -> {gradeAfter:0}%");
            Restore(rpSnap);
            var cRoad = new RoadData
            {
                Name = "CutRoad", Width = 7f,
                Nodes = new() { new(500,0,0), new(530,0,0), new(560,0,0),
                    new(590,0,0), new(620,0,0) }
            };
            _roads.Add(cRoad);
            int roadsBeforeCut = _roads.Count;
            bool splitOk = SplitRoadAtNode(cRoad, 2, pushUndo: false)
                && _roads.Count == roadsBeforeCut + 1
                && cRoad.Nodes.Count == 3 && _currentRoad.Nodes.Count == 3;
            var tailRoad = _currentRoad;
            bool mergeOk = MergeRoads(cRoad, tailRoad, pushUndo: false)
                && _roads.Count == roadsBeforeCut && cRoad.Nodes.Count == 5;
            bool delSegOk = DeleteRoadSegment(cRoad, 1, pushUndo: false)
                && _roads.Count == roadsBeforeCut + 1
                && cRoad.Nodes.Count == 2;
            Check("road-split-merge-delete-segment",
                splitOk && mergeOk && delSegOk,
                $"split={splitOk} merge={mergeOk} del={delSegOk} roads={_roads.Count}");
            Restore(rpSnap);
            string colGlb = ProjectSettings.GlobalizePath("user://selftest_collision.glb");
            string colObj = ProjectSettings.GlobalizePath("user://selftest_collision.obj");
            ExportCollisionGlb(colGlb);
            ExportCollisionObj(colObj);
            bool colOk = System.IO.File.Exists(colGlb)
                && new System.IO.FileInfo(colGlb).Length > 500
                && System.IO.File.Exists(colObj)
                && System.IO.File.ReadAllText(colObj).Contains("_collision");
            ToggleCollisionPreview();
            bool previewOn = _collisionPreview && _collisionRoot != null
                && _collisionRoot.GetChildCount() >= _roads.Count;
            ToggleCollisionPreview();
            Check("collision-export-preview",
                colOk && previewOn && !_collisionPreview,
                $"glb={(System.IO.File.Exists(colGlb) ? new System.IO.FileInfo(colGlb).Length : 0)}");
            string lanesReply = DispatchMcpCommand(
                "{\"command\":\"set_road_lanes\",\"params\":{\"index\":0,\"lanes\":4,\"laneWidth\":3.2,\"shoulderWidth\":1,\"widthFromLanes\":true,\"arrowsPerLane\":true}}");
            string bankReply = DispatchMcpCommand(
                "{\"command\":\"set_road_bank\",\"params\":{\"index\":0,\"bank\":8,\"autoBank\":true}}");
            bool mcpLanesBank = lanesReply.Contains("\"ok\":true")
                && bankReply.Contains("\"ok\":true")
                && _roads[0].LaneCount == 4
                && Math.Abs(_roads[0].Width - 14.8f) < 0.01f
                && _roads[0].BankAngleDeg == 8f && _roads[0].AutoBank
                && McpCommands.Contains("set_road_lanes")
                && McpCommands.Contains("merge_roads");
            int rpRoadsBefore = _roads.Count;
            string splitReply = DispatchMcpCommand(
                "{\"command\":\"split_road\",\"params\":{\"index\":0,\"nodeIndex\":2}}");
            bool mcpSplit = splitReply.Contains("\"ok\":true")
                && _roads.Count == rpRoadsBefore + 1;
            string mergeReply = DispatchMcpCommand(
                "{\"command\":\"merge_roads\",\"params\":{\"index\":0,\"otherIndex\":1}}");
            bool mcpMerge = mergeReply.Contains("\"ok\":true")
                && _roads.Count == rpRoadsBefore;
            Check("mcp-road-pro-tools",
                mcpLanesBank && mcpSplit && mcpMerge,
                $"lanesBank={mcpLanesBank} split={mcpSplit} merge={mcpMerge}");
            Restore(rpSnap);
            UpdateStreaming(true);

            // ---- Realistic graphics overhaul (Unreleased) ----
            SetViewMode("Realistic", announce: false);
            bool realisticOk = _viewMode == "Realistic"
                && (_gridNode == null || !_gridNode.Visible);
            SetViewMode("Editing", announce: false);
            bool editingOk = _gridNode != null && _gridNode.Visible;
            SetViewMode("Debug", announce: false);
            bool debugOk = _debugOverlay != null && _debugOverlay.Visible
                && _sectorBoundsNode != null && _collisionPreview;
            SetViewMode("Realistic", announce: false);
            Check("viewport-modes-realistic-editing-debug",
                realisticOk && editingOk && debugOk && !_collisionPreview,
                $"r={realisticOk} e={editingOk} d={debugOk}");
            var terrainMat = TerrainMat("Grass", "") as ShaderMaterial;
            var asphaltMat = AsphaltMat(Colors.White) as ShaderMaterial;
            var concreteMat = ConcreteMat(Colors.White) as ShaderMaterial;
            bool shaderOk = terrainMat?.Shader != null
                && asphaltMat?.Shader != null && concreteMat?.Shader != null
                && GD.Load<Shader>("res://shaders/water.gdshader") != null
                && GD.Load<Shader>("res://shaders/sky.gdshader") != null
                && GD.Load<Shader>("res://shaders/vegetation_wind.gdshader") != null;
            Check("realistic-shaders-terrain-asphalt-concrete-water-sky", shaderOk);
            var treeHolder = new Node3D();
            AddChild(treeHolder);
            var testTrees = new List<(Vector3, float)>();
            var treeRng = new Random(42);
            for (int i = 0; i < 40; i++)
                testTrees.Add((new Vector3(i * 7f, 0, 300), 1f));
            BuildTreeScatter(treeHolder, testTrees, treeRng,
                new Aabb(new Vector3(0, 0, 280), new Vector3(300, 30, 60)));
            int treeMeshes = 0;
            void CountMm(Node n)
            {
                if (n is MultiMeshInstance3D) treeMeshes++;
                foreach (var c in n.GetChildren()) CountMm(c);
            }
            CountMm(treeHolder);
            treeHolder.Free();
            Check("tree-species-procedural-scatter",
                TreeSpecies.Length == 5 && treeMeshes >= 4,
                $"species={TreeSpecies.Length} multimesh={treeMeshes}");
            var (pondShallow, pondDeep, _, _) = WaterPreset("Pond");
            Check("water-natural-no-cyan",
                pondShallow.G > pondShallow.B && pondDeep.B < 0.2f,
                $"shallow={pondShallow} deep={pondDeep}");
            ApplyQuality("Low", false);
            bool qLow = !_env.SsilEnabled && !_env.SsaoEnabled
                && GetViewport().Msaa3D == Viewport.Msaa.Disabled
                && WindStrength == 0f;
            ApplyQuality("High", false);
            bool qHigh = _env.SsilEnabled && !_env.VolumetricFogEnabled
                && _env.SsaoEnabled
                && GetViewport().Msaa3D == Viewport.Msaa.Msaa4X
                && GetViewport().Scaling3DScale == 1.0f;
            ApplyQuality("Medium", false);
            Check("quality-realistic-presets", qLow && qHigh,
                $"low={qLow} high={qHigh}");
            ApplyQuality("Low", false);
            bool scaleLow = GetViewport().Scaling3DScale == 0.75f
                && AnisoLevelFor("Low") == 2 && AnisoLevelFor("Medium") == 3
                && AnisoLevelFor("High") == 4;
            ApplyQuality("Medium", false);
            Check("anti-cartoon-resolution-aniso-volumetric",
                scaleLow && GetViewport().Scaling3DScale == 0.9f
                && !_volumetricFog && !_env.VolumetricFogEnabled
                && _env.AmbientLightEnergy < 0.4f
                && _env.AdjustmentSaturation <= 0.92f,
                $"scaleLow={scaleLow} ambient={_env.AmbientLightEnergy}");
            bool propsOk = new[] { "bd_concrete_building", "bd_brick_house",
                    "bd_tin_house", "bd_market_stall", "bd_electric_pole",
                    "bd_boundary_wall", "bd_drainage_ditch" }
                .All(n => _assetDefs.Any(d => d.Name == n)
                    && DefaultAssetFiles.Contains(n + ".obj"));
            Check("bd-environment-props-seeded", propsOk,
                $"library={_assetDefs.Count}");
            bool roadExtras = false;
            void FindExtras(Node n)
            {
                if (n.Name.ToString() is "Drainage" or "ElectricWires" or "EdgeDirt")
                    roadExtras = true;
                foreach (var c in n.GetChildren()) FindExtras(c);
            }
            if (_roadsRoot != null) FindExtras(_roadsRoot);
            Check("road-edge-dirt-drainage-poles", roadExtras);
            Check("material-library-pbr-presets",
                MaterialLibrary.Count >= 8
                && MaterialLibrary["Tin"].Metallic > 0.4f
                && PbrMat(MaterialLibrary["Brick"], "", Colors.White, 1f) != null);
            // MCP console: simulated AI command -> log entry; Clean empties.
            ClearMcpConsole();
            McpClientConnected("127.0.0.1:9999");
            var mcpTcs = new System.Threading.Tasks.TaskCompletionSource<string>();
            _mcpQueue.Enqueue(("{\"command\":\"get_map_info\"}", mcpTcs));
            DrainMcpQueue();
            TickMcpConsole();
            bool consoleLogOk = _mcpLogLines.Any(l => l.Contains("AI CONNECTED"))
                && _mcpLogLines.Any(l => l.Contains("get_map_info")
                    && l.Contains("OK"))
                && _mcpConsolePanel != null && _mcpConsolePanel.Visible
                && _mcpClientCount >= 1;
            McpClientDisconnected("127.0.0.1:9999");
            TickMcpConsole();
            bool consoleDiscOk = _mcpLogLines.Any(l => l.Contains("DISCONNECTED"));
            ClearMcpConsole();
            Check("mcp-console-log-clean-autopen",
                consoleLogOk && consoleDiscOk && _mcpLogLines.Count == 0,
                $"log={consoleLogOk} disc={consoleDiscOk} lines={_mcpLogLines.Count}");
            if (_mcpConsolePanel != null) _mcpConsolePanel.Visible = false;

            // ---- Phase 4: Terrain Pro + Asset Pro (Unreleased) ----
            string phase4Snap = Snapshot();
            var phase4CamTarget = _camTarget;
            float phase4CamDist = _camDist;
            try
            {
                var terr = AddTerrain(new Vector3(400, 0, 400), 120f, 120f, 65, 65,
                    "Terrain_Test");
                bool terrChunks = terr.ChunkNodes.Count == 16
                    && terr.Heights.Length == 65 * 65
                    && terr.Paint.Length == 65 * 65 * 5
                    && terr.Paint[32 * 65 + 32] == 255
                    && GD.Load<Shader>("res://shaders/terrain_paint.gdshader") != null;
                Check("terrain-create-chunks", terrChunks,
                    $"chunks={terr.ChunkNodes.Count} verts={terr.Heights.Length}");

                ApplyTerrainBrush(terr, terr.Center, "Raise", 24f, 3f);
                float centerH = terr.HeightAtWorld(terr.Center);
                float edgeH = terr.HeightAtWorld(terr.Center + new Vector3(58, 0, 58));
                ApplyTerrainBrush(terr, terr.Center, "Lower", 24f, 1f);
                float loweredH = terr.HeightAtWorld(terr.Center);
                ApplyTerrainBrush(terr, terr.Center, "Flatten", 30f, 5f, 0, 1f);
                float flatH = terr.HeightAtWorld(terr.Center);
                float maxBeforeSmooth = terr.Heights.Max();
                ApplyTerrainBrush(terr, terr.Center + new Vector3(20, 0, 0),
                    "Raise", 6f, 4f);
                float spikeH = terr.Heights.Max();
                ApplyTerrainBrush(terr, terr.Center + new Vector3(20, 0, 0),
                    "Smooth", 16f, 3f);
                bool sculptOk = centerH > 2.5f && Math.Abs(edgeH) < 0.01f
                    && loweredH < centerH - 0.5f && Math.Abs(flatH - 1f) < 0.05f
                    && spikeH > maxBeforeSmooth + 2f
                    && terr.Heights.Max() < spikeH;
                RebuildTerrain(terr);
                Check("terrain-sculpt-raise-lower-flatten-smooth", sculptOk,
                    $"raise={centerH:0.0} lower={loweredH:0.0} flat={flatH:0.0} spike={spikeH:0.0}->{terr.Heights.Max():0.0}");

                ApplyTerrainBrush(terr, terr.Center, "Paint", 20f, 5f, 3); // sand
                int cIdx = 32 * 65 + 32;
                int sandW = terr.Paint[3 * terr.VertCount + cIdx];
                int grassW = terr.Paint[cIdx];
                ApplyTerrainBrush(terr, terr.Center + new Vector3(30, 0, 30),
                    "Hole", 10f, 1f);
                int holeCells = terr.Holes.Count(h => h);
                RebuildTerrain(terr);
                ApplyTerrainBrush(terr, terr.Center + new Vector3(30, 0, 30),
                    "Restore", 12f, 1f);
                Check("terrain-paint-hole-restore",
                    sandW > 150 && grassW < 100 && holeCells > 10
                    && terr.Holes.Count(h => h) == 0,
                    $"sand={sandW} grass={grassW} holes={holeCells}");

                string hmPath = ProjectSettings.GlobalizePath(
                    "user://selftest_heightmap.png");
                bool hmExport = ExportHeightmapPng(terr, hmPath);
                var terr2 = AddTerrain(new Vector3(700, 0, 400), 120f, 120f,
                    65, 65, "Terrain_Heightmap");
                bool hmImport = ImportHeightmapPng(terr2, hmPath);
                float hmDiff = Math.Abs(terr2.HeightAtWorld(terr2.Center)
                                        - terr.HeightAtWorld(terr.Center));
                Check("terrain-heightmap-roundtrip",
                    hmExport && hmImport && hmDiff < 0.25f
                    && System.IO.File.Exists(hmPath),
                    $"diff={hmDiff:0.00}");

                var blendRoad = new RoadData { Name = "BlendRoad", Width = 7f };
                blendRoad.Nodes.AddRange(new[]
                {
                    new Vector3(340, 2, 400), new Vector3(400, 2, 400),
                    new Vector3(460, 2, 400)
                });
                _roads.Add(blendRoad);
                int blended = BlendTerrainToRoad(terr, blendRoad);
                float blendH = terr.HeightAtWorld(terr.Center);
                var bridgeRoad = new RoadData
                {
                    Name = "EmbankBridge", Width = 7f, Bridge = true,
                    BridgeHeight = 6f
                };
                bridgeRoad.Nodes.AddRange(new[]
                {
                    new Vector3(660, 0, 400), new Vector3(690, 3.5f, 400),
                    new Vector3(720, 6, 400), new Vector3(750, 3.5f, 400),
                    new Vector3(780, 0, 400)
                });
                _roads.Add(bridgeRoad);
                RebuildRoads();
                int embanked = BridgeEmbankment(terr2, bridgeRoad);
                float embH = terr2.HeightAtWorld(new Vector3(665, 0, 400));
                Check("terrain-road-blend-bridge-embankment",
                    blended > 50 && Math.Abs(blendH - 1.95f) < 0.1f
                    && embanked > 10 && embH > 0.3f,
                    $"blended={blended} h={blendH:0.00} embanked={embanked} embH={embH:0.00}");

                string terrJson = Snapshot();
                float savedCenterH = terr.HeightAtWorld(terr.Center);
                int savedSand = terr.Paint[3 * terr.VertCount + cIdx];
                Restore(terrJson);
                var terrBack = _terrains.FirstOrDefault(t => t.Name == "Terrain_Test");
                bool dtoOk = terrJson.Contains("\"Terrains\"")
                    && terrJson.Contains("HeightsB64")
                    && terrBack != null
                    && Math.Abs(terrBack.HeightAtWorld(terrBack.Center)
                                - savedCenterH) < 0.001f
                    && terrBack.Paint[3 * terrBack.VertCount + cIdx] == savedSand;
                var oldDto = System.Text.Json.JsonSerializer
                    .Deserialize<MapDto>(terrJson);
                oldDto.Terrains = null; // pre-Phase-4 map shape
                int roadsBeforeOld = _roads.Count;
                Restore(System.Text.Json.JsonSerializer.Serialize(oldDto));
                bool oldMapOk = _terrains.Count == 0
                    && _roads.Count == roadsBeforeOld;
                Check("terrain-dto-roundtrip-oldmap-safe", dtoOk && oldMapOk,
                    $"dto={dtoOk} old={oldMapOk}");
                Restore(terrJson);

                string mcpTerr = DispatchMcpCommand(
                    "{\"command\":\"add_terrain\",\"params\":{\"pos\":[900,0,900],\"size\":100,\"resolution\":33,\"name\":\"Terrain_Mcp\"}}");
                string mcpSculpt = DispatchMcpCommand(
                    "{\"command\":\"sculpt_terrain\",\"params\":{\"name\":\"Terrain_Mcp\",\"mode\":\"Raise\",\"center\":[900,0,900],\"radius\":20,\"strength\":3}}");
                string mcpPaint = DispatchMcpCommand(
                    "{\"command\":\"paint_terrain\",\"params\":{\"name\":\"Terrain_Mcp\",\"layerName\":\"Mud\",\"center\":[900,0,900],\"radius\":18,\"strength\":4}}");
                var mcpTerrData = _terrains.FirstOrDefault(t => t.Name == "Terrain_Mcp");
                Check("mcp-terrain-tools",
                    mcpTerr.Contains("\"ok\":true")
                    && mcpSculpt.Contains("\"ok\":true")
                    && mcpPaint.Contains("\"ok\":true")
                    && McpCommands.Contains("add_terrain")
                    && mcpTerrData != null
                    && mcpTerrData.HeightAtWorld(mcpTerrData.Center) > 2f
                    && mcpTerrData.Paint[2 * mcpTerrData.VertCount + 16 * 33 + 16] > 100,
                    mcpSculpt);

                // Streaming: far terrain chunks hide, near stay.
                var farTerr = AddTerrain(new Vector3(4000, 0, 4000), 120f, 120f,
                    33, 33, "Terrain_Far");
                _camTarget = Vector3.Zero;
                _selectedTerrain = null;
                UpdateStreaming(true);
                bool terrFarHidden = farTerr.ChunkNodes.All(c => !c.Visible)
                    && farTerr.ChunkNodes.All(c => c.VisibilityRangeEnd > 0);
                _camTarget = farTerr.Center;
                UpdateStreaming(true);
                bool nearShown = farTerr.ChunkNodes.Any(c => c.Visible);
                _camTarget = phase4CamTarget;
                UpdateStreaming(true);
                Check("terrain-chunk-streaming-visibilityrange",
                    terrFarHidden && nearShown,
                    $"terrFarHidden={terrFarHidden} nearShown={nearShown}");

                // ---- Asset Pro ----
                var ghost = new AssetDef
                {
                    Name = "ghost_test_house", Category = "Building",
                    RelPath = "ghost_test_house.glb", Format = "GLB", Scale = 1f
                };
                _assetDefs.Add(ghost);
                var ghostPlaced = PlaceAsset(ghost, new Vector3(30, 0, 60), 10f, 1f);
                var (missingDefs, missingPlaced) = ScanMissingAssets();
                Check("asset-missing-placeholder",
                    ghostPlaced != null && ghostPlaced.IsPlaceholder
                    && ghostPlaced.Node.GetNodeOrNull<Node3D>("MissingPlaceholder") != null
                    && missingDefs.Contains(ghost)
                    && missingPlaced.Contains(ghostPlaced),
                    $"missingDefs={missingDefs.Count}");

                var coneDef4 = _assetDefs.FirstOrDefault(d => d.Name == "bd_cone");
                string dupRel = "bd_cone_dup_test.glb";
                System.IO.File.Copy(AssetFullPath(coneDef4),
                    System.IO.Path.Combine(AssetsDir(), dupRel), true);
                _assetDefs.Add(new AssetDef
                {
                    Name = "bd_cone_dup_test", Category = "Roadside",
                    RelPath = dupRel, Format = "GLB", Scale = 1f
                });
                var dupGroups = DuplicateAssetGroups();
                var demoDef = _assetDefs.FirstOrDefault(d => d.Name == "demo_house");
                var demoDeps = AssetDependencies(demoDef);
                var krailDef = _assetDefs.FirstOrDefault(d => d.Name == "ra_krail");
                var krailDeps = AssetDependencies(krailDef);
                Check("asset-duplicate-dependencies",
                    dupGroups.Any(g => g.Contains("bd_cone.glb")
                                       && g.Contains(dupRel))
                    && demoDeps.Any(d => d.Rel.EndsWith(".mtl") && d.Exists)
                    && krailDeps.Any(d => d.Rel.EndsWith(".png") && d.Exists),
                    $"groups={dupGroups.Count} demoDeps={demoDeps.Count} krailDeps={krailDeps.Count}");

                string batchDir = ProjectSettings.GlobalizePath("user://batchtest");
                System.IO.Directory.CreateDirectory(
                    System.IO.Path.Combine(batchDir, "sub"));
                System.IO.File.Copy(AssetFullPath(coneDef4),
                    System.IO.Path.Combine(batchDir, "batch_a.glb"), true);
                System.IO.File.Copy(AssetFullPath(coneDef4),
                    System.IO.Path.Combine(batchDir, "sub", "batch_b.glb"), true);
                int batchCount = BatchImportFolder(batchDir);
                bool batchOk = batchCount == 2
                    && _assetDefs.Any(d => d.Name == "batch_a")
                    && _assetDefs.Any(d => d.Name == "batch_b");
                var conePlacements = _placedAssets
                    .Where(pa => pa.DefName == "bd_cone").ToList();
                var conePos = conePlacements.Select(pa => pa.Pos).ToList();
                var barrelDef = _assetDefs.FirstOrDefault(d => d.Name == "ra_barrel");
                int replaced = BatchReplaceAsset("bd_cone", barrelDef);
                bool replaceOk = replaced == conePlacements.Count
                    && replaced > 0
                    && conePlacements.All(pa => pa.DefName == "ra_barrel")
                    && conePlacements.Select(pa => pa.Pos).SequenceEqual(conePos);
                Check("asset-batch-import-replace", batchOk && replaceOk,
                    $"batch={batchCount} replaced={replaced}");

                var relinkDef = new AssetDef
                {
                    Name = "relink_test", Category = "Prop",
                    RelPath = "relink_test.glb", Format = "GLB", Scale = 1f
                };
                _assetDefs.Add(relinkDef);
                string relinkSrc = ProjectSettings.GlobalizePath(
                    "user://relink_src.glb");
                System.IO.File.Copy(AssetFullPath(coneDef4), relinkSrc, true);
                bool relinkOk = RelinkAsset(relinkDef, relinkSrc)
                    && AssetFileExists(relinkDef)
                    && AssetVersionState(relinkDef) == "ok";
                System.IO.File.AppendAllText(AssetFullPath(relinkDef), "x");
                bool changedOk = AssetVersionState(relinkDef) == "changed";
                System.IO.File.Copy(relinkSrc, AssetFullPath(relinkDef), true);
                StampAssetVersion(relinkDef);
                Check("asset-relink-version-tracking",
                    relinkOk && changedOk
                    && AssetVersionState(relinkDef) == "ok"
                    && relinkDef.FileHash.Length == 64,
                    $"relink={relinkOk} changed={changedOk}");

                var houseDef = _assetDefs.FirstOrDefault(d => d.Name == "bd_house");
                var shopDef = _assetDefs.FirstOrDefault(d => d.Name == "bd_shop");
                houseDef.Lod1Name = shopDef.Name;
                houseDef.Lod1Dist = 50f;
                houseDef.PivotOffset = new Vector3(1f, 0.5f, 0f);
                GetOrCreateSlot(houseDef, 0).TintHex = "#ff0000";
                var lodPlaced = PlaceAsset(houseDef, new Vector3(0, 0, 120), 0f, 1f);
                _camera.GlobalPosition = new Vector3(0, 30, 320);
                _lodTimer = 1.0;
                TickAssetLod(0.1);
                var lod0 = lodPlaced.Node.GetNodeOrNull<Node3D>("Lod0");
                var lod1 = lodPlaced.Node.GetNodeOrNull<Node3D>("Lod1");
                bool lodOk = lodPlaced.LodLevel == 1
                    && lod1 != null && lod1.Visible
                    && lod0 != null && !lod0.Visible;
                var lod0Model = lod0?.GetChild(0) as Node3D;
                bool pivotOk = lod0Model != null
                    && lod0Model.Position.DistanceTo(-houseDef.PivotOffset) < 0.001f;
                bool slotOk = false;
                void FindSlot(Node n)
                {
                    if (n is MeshInstance3D mi && mi.Mesh != null
                        && mi.Mesh.GetSurfaceCount() > 0)
                    {
                        var mat = mi.GetSurfaceOverrideMaterial(0)
                            as StandardMaterial3D;
                        if (mat != null && mat.AlbedoColor.R > 0.9f
                            && mat.AlbedoColor.G < 0.1f) slotOk = true;
                    }
                    foreach (var c in n.GetChildren()) FindSlot(c);
                }
                FindSlot(lodPlaced.Node);
                SetAssetCollisionPreview(true);
                var colBox = lodPlaced.Node
                    .GetNodeOrNull<Node3D>("CollisionPreviewBox");
                bool collisionOk = colBox != null && colBox.Visible;
                SetAssetCollisionPreview(false);
                Check("asset-lod-pivot-material-slot-collision",
                    lodOk && pivotOk && slotOk && collisionOk,
                    $"lod={lodOk} pivot={pivotOk} slot={slotOk} col={collisionOk}");

                ToggleAssetManager(true);
                bool managerOk = _assetManagerPanel.Visible
                    && _managerReport.Text.Contains("MISSING")
                    && _managerList.ItemCount == _assetDefs.Count;
                int houseIdx = _assetDefs.IndexOf(houseDef);
                _assetList.Select(houseIdx);
                RefreshConfigure();
                ToggleConfigurePro(true);
                bool configureOk = _configureProPanel.Visible
                    && _slotList.ItemCount > 0
                    && _lod1Opt.ItemCount == _assetDefs.Count + 1;
                _assetManagerPanel.Visible = false;
                _configureProPanel.Visible = false;
                Check("asset-manager-configure-pro-ui",
                    managerOk && configureOk,
                    $"manager={managerOk} configure={configureOk} slots={_slotList.ItemCount}");
            }
            finally
            {
                Restore(phase4Snap);
                _camTarget = phase4CamTarget;
                _camDist = phase4CamDist;
                UpdateCamera();
                UpdateStreaming(true);
            }

            // ---- Validator Pro + MCP security + production hardening ----
            {
                string snap0 = Snapshot();
                string perm0 = _mcpPermission;
                try
                {
                    // Validator: duplicate name + near-miss + missing texture
                    var end0 = _roads[0].Nodes[^1];
                    _roads.Add(new RoadData
                    {
                        Name = _roads[0].Name, Width = 7f,
                        CustomTexture = "textures_user/__missing_selftest.png",
                        Nodes = new List<Vector3>
                            { end0 + new Vector3(8, 0, 6),
                              end0 + new Vector3(90, 0, 40) },
                    });
                    var vIssues = ValidateMapPro();
                    bool validatorOk =
                        vIssues.Any(i => i.Category == "Duplicate ID") &&
                        vIssues.Any(i => i.Category == "Missing texture" &&
                                         i.Severity == "Error") &&
                        vIssues.Any(i => i.Category == "Broken connection");
                    ShowValidatorPro();
                    int focusIdx = _validatorIssues.FindIndex(
                        i => i.Kind == "road" && i.Index >= 0);
                    bool vFocusOk = focusIdx >= 0 &&
                        FocusValidationIssue(focusIdx) &&
                        _multiSel.Count == 1;
                    string reportTxt = ValidationReportText(vIssues);
                    string reportJson = System.Text.Json.JsonSerializer
                        .Serialize(ValidationReportDict(vIssues));
                    Check("validator-pro-issues-focus-report",
                        validatorOk && vFocusOk &&
                        _validatorPanel.Visible &&
                        reportTxt.Contains("BD Map Validator") &&
                        reportJson.Contains("\"errors\""),
                        $"issues={vIssues.Count} focus={vFocusOk}");
                    _validatorPanel.Visible = false;
                    Restore(snap0);

                    // MCP security: permission, schema, traversal, aliases
                    _mcpPermission = "Edit";
                    string deniedDelete = DispatchMcpCommand(
                        "{\"command\":\"delete_object\",\"params\":{\"kind\":\"water\",\"index\":0}}");
                    string schemaBad = DispatchMcpCommand(
                        "{\"command\":\"create_road\",\"params\":{\"points\":[[0,0,0]]}}");
                    string traversal = DispatchMcpCommand(
                        "{\"command\":\"save_map\",\"params\":{\"path\":\"/etc/bdmap-evil.bdmap\"}}");
                    _mcpPermission = "ReadOnly";
                    string readonlyDenied = DispatchMcpCommand(
                        "{\"command\":\"create_road\",\"params\":{\"points\":[[0,0,0],[10,0,0]]}}");
                    string readonlyOk = DispatchMcpCommand(
                        "{\"command\":\"get_map_statistics\"}");
                    _mcpPermission = "Edit";
                    string bridgeRes = DispatchMcpCommand(
                        "{\"command\":\"create_bridge\",\"params\":{\"points\":[[0,6,300],[120,6,300]],\"name\":\"SelfBridge\",\"bridgeType\":\"Arch\",\"bridgeHeight\":7}}");
                    string modifyRes = DispatchMcpCommand(
                        "{\"command\":\"modify_road\",\"params\":{\"road\":\"SelfBridge\",\"lanes\":2}}");
                    string selRes = DispatchMcpCommand(
                        "{\"command\":\"get_selected_objects\"}");
                    string undoRes = DispatchMcpCommand(
                        "{\"command\":\"undo_action\"}");
                    string redoRes = DispatchMcpCommand(
                        "{\"command\":\"redo_action\"}");
                    McpAudit("selftest", true, 1);
                    Check("mcp-security-permission-schema-traversal",
                        deniedDelete.Contains("permission denied") &&
                        schemaBad.Contains("schema") &&
                        traversal.Contains("allowed root") &&
                        readonlyDenied.Contains("ReadOnly") &&
                        readonlyOk.Contains("\"ok\":true") &&
                        bridgeRes.Contains("Arch") &&
                        modifyRes.Contains("\"ok\":true") &&
                        selRes.Contains("selected") &&
                        undoRes.Contains("undone") &&
                        redoRes.Contains("redone") &&
                        System.IO.File.Exists(McpAuditPath) &&
                        McpCommands.Length == 59,
                        $"tools={McpCommands.Length}");
                    Restore(snap0);

                    // ZIP traversal protection (asset zip + .bdmap pack)
                    string zipPath = ProjectSettings.GlobalizePath(
                        "user://selftest_evil.zip");
                    using (var fs = new System.IO.FileStream(
                               zipPath, System.IO.FileMode.Create))
                    using (var zip = new System.IO.Compression.ZipArchive(
                               fs, System.IO.Compression.ZipArchiveMode.Create))
                    {
                        void Entry(string name, string text, int extAttrs = 0)
                        {
                            var e = zip.CreateEntry(name);
                            if (extAttrs != 0) e.ExternalAttributes = extAttrs;
                            using var w = new System.IO.StreamWriter(e.Open());
                            w.Write(text);
                        }
                        Entry("../evil_traversal.txt", "evil");
                        Entry("/abs_evil.txt", "evil");
                        Entry("link_evil", "evil", unchecked((int)(0xA1FFu << 16)));
                        Entry("ok/good.txt", "good");
                    }
                    string zipDest = ProjectSettings.GlobalizePath(
                        "user://selftest_zipdest");
                    var (zipOkCount, zipSkipped) =
                        ExtractZipSafely(zipPath, zipDest);
                    bool zipSafe = zipOkCount == 1 && zipSkipped >= 3 &&
                        System.IO.File.Exists(System.IO.Path.Combine(
                            zipDest, "ok", "good.txt")) &&
                        !System.IO.File.Exists(ProjectSettings.GlobalizePath(
                            "user://evil_traversal.txt"));
                    string evilPack = ProjectSettings.GlobalizePath(
                        "user://selftest_evil.bdmap");
                    using (var fs = new System.IO.FileStream(
                               evilPack, System.IO.FileMode.Create))
                    using (var zip = new System.IO.Compression.ZipArchive(
                               fs, System.IO.Compression.ZipArchiveMode.Create))
                    {
                        void Entry2(string name, string text)
                        {
                            var e = zip.CreateEntry(name);
                            using var w = new System.IO.StreamWriter(e.Open());
                            w.Write(text);
                        }
                        Entry2("map.json", snap0);
                        Entry2("assets/../../evil_bdmap.txt", "evil");
                        Entry2("assets/validator_good.txt", "good");
                    }
                    string evilJson = ReadBdmapOrJson(evilPack);
                    bool bdmapSafe = evilJson.Contains("Road_01") &&
                        System.IO.File.Exists(System.IO.Path.Combine(
                            AssetsDir(), "validator_good.txt")) &&
                        !System.IO.File.Exists(ProjectSettings.GlobalizePath(
                            "user://evil_bdmap.txt"));
                    Check("zip-traversal-protection", zipSafe && bdmapSafe,
                        $"zip ok={zipOkCount} skipped={zipSkipped} bdmap={bdmapSafe}");

                    // Crash guard + tutorial + licensing + rollback bits
                    bool crashedBefore = _previousSessionCrashed;
                    WriteSessionLock("selftest-crash-sim");
                    InitSessionGuard();
                    bool crashOk = _previousSessionCrashed &&
                        System.IO.File.Exists(CrashLogPath) &&
                        System.IO.File.ReadAllText(CrashLogPath)
                            .Contains("selftest-crash-sim");
                    _previousSessionCrashed = crashedBefore;
                    ShowTutorial();
                    bool tutorialOk = _tutorialPanel.Visible &&
                        _tutorialDontShow != null;
                    _tutorialPanel.Visible = false;
                    Check("crash-recovery-tutorial-licensing-rollback",
                        crashOk && tutorialOk &&
                        LicensingText.Contains("RoadArchitect") &&
                        LicensingText.Contains("MIT License") &&
                        BackupBatLines("C:\\BDMap", "C:\\BDMap\\BDMapEditor.exe")
                            .Contains("bdmap-backup-previous"),
                        $"crash={crashOk} tutorial={tutorialOk}");

                    // Sector streaming NEVER deletes map data (render-only)
                    int countBefore = AllSelItems().Count;
                    string streamModeBefore = _streamingMode;
                    var streamCamBefore = _camTarget;
                    _camTarget = new Vector3(50000, 0, 50000);
                    SetStreamingMode("Low");
                    UpdateStreaming(true);
                    int countHidden = AllSelItems().Count;
                    SetStreamingMode("Off");
                    UpdateStreaming(true);
                    _camTarget = streamCamBefore;
                    SetStreamingMode(streamModeBefore);
                    UpdateStreaming(true);
                    Check("sector-streaming-data-safe",
                        countBefore == countHidden &&
                        AllSelItems().Count == countBefore,
                        $"objects={countBefore}->{countHidden}");

                    // Export/import round-trip: counts + hash stable
                    string rtPath = ProjectSettings.GlobalizePath(
                        "user://selftest_roundtrip.bdmap");
                    WriteBdmap(rtPath);
                    string rtJson = ReadBdmapOrJson(rtPath);
                    var rtDto = System.Text.Json.JsonSerializer
                        .Deserialize<MapDto>(rtJson);
                    int roadsRt = _roads.Count, placedRt = _placedAssets.Count;
                    Restore(rtJson);
                    string rtGlb = ProjectSettings.GlobalizePath(
                        "user://selftest_roundtrip.glb");
                    string rtObj = ProjectSettings.GlobalizePath(
                        "user://selftest_roundtrip.obj");
                    ExportGlb(rtGlb); ExportObj(rtObj);
                    Check("export-import-roundtrip",
                        rtDto != null && rtDto.Roads.Count == roadsRt &&
                        _roads.Count == roadsRt &&
                        _placedAssets.Count == placedRt &&
                        System.IO.File.Exists(rtGlb) &&
                        new System.IO.FileInfo(rtGlb).Length > 1000 &&
                        System.IO.File.Exists(rtObj) &&
                        new System.IO.FileInfo(rtObj).Length > 100,
                        $"roads={_roads.Count} placed={_placedAssets.Count}");
                    Restore(snap0);

                    // Large-map stress: 20km roads + 2000 objects,
                    // save/load/streaming timing, data intact.
                    var swStress = System.Diagnostics.Stopwatch.StartNew();
                    int baseRoads = _roads.Count;
                    int basePlaced = _placedAssets.Count;
                    for (int i = 0; i < 100; i++)
                    {
                        var nodes = new List<Vector3>();
                        for (int n = 0; n <= 4; n++)
                            nodes.Add(new Vector3(i * 200 + n * 50, 0,
                                                  20000 + i * 30));
                        _roads.Add(new RoadData
                        {
                            Name = $"StressRoad_{i:000}", Width = 7f,
                            Nodes = nodes, VegetationDensity = 0,
                        });
                    }
                    string stressDef = _assetDefs.FirstOrDefault()?.Name
                                       ?? "bd_house";
                    for (int i = 0; i < 2000; i++)
                        _placedAssets.Add(new PlacedAsset
                        {
                            DefName = stressDef,
                            Pos = new Vector3(i * 10, 0, 30000 + (i % 50) * 10),
                            Scale = 1f, Node = null,
                        });
                    float stressKm = _roads.Skip(baseRoads)
                        .Sum(r => RoadLength(r)) / 1000f;
                    string stressPath = ProjectSettings.GlobalizePath(
                        "user://selftest_stress.bdmap");
                    WriteBdmap(stressPath);
                    long saveMs = swStress.ElapsedMilliseconds;
                    string stressJson = ReadBdmapOrJson(stressPath);
                    var stressDto = System.Text.Json.JsonSerializer
                        .Deserialize<MapDto>(stressJson);
                    long loadMs = swStress.ElapsedMilliseconds - saveMs;
                    string stressStreamBefore = _streamingMode;
                    SetStreamingMode("Low"); UpdateStreaming(true);
                    SetStreamingMode("Off"); UpdateStreaming(true);
                    SetStreamingMode(stressStreamBefore);
                    UpdateStreaming(true);
                    long streamMs = swStress.ElapsedMilliseconds - saveMs - loadMs;
                    bool stressOk = stressKm >= 19.9f &&
                        stressDto != null &&
                        stressDto.Roads.Count == baseRoads + 100 &&
                        stressDto.PlacedAssets.Count == basePlaced + 2000 &&
                        _roads.Count == baseRoads + 100 &&
                        _placedAssets.Count == basePlaced + 2000;
                    _roads.RemoveRange(baseRoads, 100);
                    _placedAssets.RemoveRange(basePlaced, 2000);
                    UpdateStreaming(true);
                    Check("large-map-stress-20km-2000obj", stressOk,
                        $"{stressKm:0.0}km save={saveMs}ms load={loadMs}ms " +
                        $"streamToggle={streamMs}ms");
                    Restore(snap0);

                    // MCP headless integration: python server creates
                    // road+bridge+junction+terrain+water, validates,
                    // exports - same file the editor then loads.
                    string pyScript = ProjectSettings.GlobalizePath(
                        "res://mcp/bdmap_mcp.py");
                    string pyMap = ProjectSettings.GlobalizePath(
                        "user://selftest_mcp_headless.bdmap");
                    string pyExport = ProjectSettings.GlobalizePath(
                        "user://selftest_mcp_export.json");
                    string pyCode =
                        "import importlib.util,json,os,sys;" +
                        "os.environ['BDMAP_ALLOWED_ROOTS']=os.path.dirname(sys.argv[2]);" +
                        "spec=importlib.util.spec_from_file_location('m',sys.argv[1]);" +
                        "m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);" +
                        "mp=sys.argv[2];" +
                        "m.headless('create_road',{'points':[[0,0,0],[300,0,0]],'name':'PyRoad','map_path':mp});" +
                        "m.headless('create_bridge',{'points':[[300,6,0],[420,6,0]],'name':'PyBridge','bridgeType':'Arch','map_path':mp});" +
                        "m.headless('create_junction',{'pos':[460,0,0],'type':'Cross','name':'PyJunction','map_path':mp});" +
                        "m.headless('add_terrain',{'pos':[100,0,140],'size':160,'name':'PyTerrain','map_path':mp});" +
                        "m.headless('create_water',{'pos':[360,0,90],'preset':'River','name':'PyRiver','map_path':mp});" +
                        "v=m.headless('validate_map',{'map_path':mp});" +
                        "assert v['errors']==0, v;" +
                        "m.headless('export_map',{'format':'json','path':sys.argv[3],'confirm':True,'map_path':mp});" +
                        "print('PY_MCP_OK',v['warnings'],v['suggestions'])";
                    var pyOut = new Godot.Collections.Array();
                    int pyExit = -1;
                    try
                    {
                        pyExit = OS.Execute("python3",
                            new[] { "-c", pyCode, pyScript, pyMap, pyExport },
                            pyOut, true);
                    }
                    catch { pyExit = -1; }
                    bool pyOk = pyExit == 0 &&
                        string.Join("", pyOut.Select(o => o.ToString()))
                            .Contains("PY_MCP_OK") &&
                        System.IO.File.Exists(pyMap) &&
                        System.IO.File.Exists(pyExport);
                    bool pyLoadOk = false;
                    if (pyOk)
                    {
                        Restore(ReadBdmapOrJson(pyMap));
                        pyLoadOk = _roads.Any(r => r.Name == "PyBridge" && r.Bridge) &&
                            _prefabs.Any(pf => pf.Name == "PyJunction") &&
                            _terrains.Any(t => t.Name == "PyTerrain") &&
                            _waters.Any(w => w.Name == "PyRiver");
                    }
                    Check("mcp-headless-integration", pyOk && pyLoadOk,
                        $"exit={pyExit} load={pyLoadOk} " +
                        string.Join("", pyOut.Select(o => o.ToString()))
                            .Replace("\n", " ")[..Math.Min(120,
                                string.Join("", pyOut.Select(o => o.ToString())).Length)]);
                    Restore(snap0);
                }
                finally
                {
                    _mcpPermission = perm0;
                    Restore(snap0);
                    UpdateStreaming(true);
                }
            }

            // ---- Realistic-gap fill: weather/leaf/bridge/occlusion ----
            {
                ApplyWeatherPreset("Afternoon Golden", announce: false);
                bool goldenOk = _weatherPreset == "Afternoon Golden"
                    && _sun.LightColor.R > 0.95f && _sun.LightColor.B < 0.45f
                    && _sun.RotationDegrees.X > -25f && _wetRoad == 0f
                    && (_rain == null || !_rain.Visible);
                ApplyWeatherPreset("Monsoon Rain", announce: false);
                bool monsoonOk = _wetRoad > 0.9f && _rain != null
                    && _rain.Visible && _rain.Emitting
                    && _rain.Amount == RainAmount
                    && _env.FogDensity > _fogBaseDensity * 2f
                    && _env.AdjustmentSaturation <= 0.82f;
                ApplyWeatherPreset("Noon", announce: false);
                bool noonOk = _wetRoad == 0f && !_rain.Visible
                    && Mathf.Abs(_sun.LightEnergy - 1.28f) < 0.01f
                    && Mathf.Abs(_env.AmbientLightEnergy - 0.32f) < 0.01f;
                Check("weather-presets-golden-monsoon-noon",
                    goldenOk && monsoonOk && noonOk
                    && WeatherPresets.Length == 6,
                    $"golden={goldenOk} monsoon={monsoonOk} noon={noonOk} rainAmt={RainAmount}");
            }
            Check("texture-quality-mipmap-bias-levels",
                TextureMipmapBiasFor("Low") == 0.75f
                && TextureMipmapBiasFor("Medium") == 0.25f
                && TextureMipmapBiasFor("High") == 0f
                && AnisoLevelFor("Low") < AnisoLevelFor("High"));
            {
                int occluders = 0;
                void CountOcc(Node n)
                {
                    if (n is OccluderInstance3D) occluders++;
                    foreach (var c in n.GetChildren()) CountOcc(c);
                }
                if (_assetsRoot != null) CountOcc(_assetsRoot);
                bool occSetting = ProjectSettings.GetSetting(
                    "rendering/occlusion_culling/use_occlusion_culling",
                    false).AsBool();
                Check("occlusion-culling-auto-occluders",
                    occSetting && occluders >= 1, $"occluders={occluders}");
            }
            {
                var leafHolder = new Node3D();
                AddChild(leafHolder);
                var leafTrees = new List<(Vector3, float)>();
                for (int i = 0; i < 12; i++)
                    leafTrees.Add((new Vector3(i * 9f, 0, 420), 1f));
                BuildTreeScatter(leafHolder, leafTrees, new Random(7),
                    new Aabb(new Vector3(0, 0, 400), new Vector3(140, 30, 60)));
                int cardInstances = 0;
                void CountCards(Node n)
                {
                    if (n.Name.ToString() == "LeafCards"
                        && n is MultiMeshInstance3D mmi)
                        cardInstances += mmi.Multimesh.InstanceCount;
                    foreach (var c in n.GetChildren()) CountCards(c);
                }
                CountCards(leafHolder);
                leafHolder.Free();
                Check("leaf-alpha-cards-canopy",
                    cardInstances > 0 && LeafCardTexture() != null
                    && LeafCardsPerTree >= 4,
                    $"cardInstances={cardInstances} perTree={LeafCardsPerTree}");
            }
            {
                var names = new HashSet<string>();
                void CollectNames(Node n)
                {
                    names.Add(n.Name.ToString());
                    foreach (var c in n.GetChildren()) CollectNames(c);
                }
                if (_roadsRoot != null) CollectNames(_roadsRoot);
                Check("bridge-structural-detail",
                    names.Contains("BridgeBeam")
                    && names.Contains("BridgeBracing")
                    && names.Contains("BearingBlock")
                    && names.Contains("ExpansionJoint"),
                    string.Join(",", names.Where(n =>
                        n.StartsWith("Bridge") || n.StartsWith("Bearing")
                        || n.StartsWith("Expansion"))));
            }
            {
                string q0 = _quality;
                ApplyQuality("High", false);
                _reflectionProbeEnabled = true;
                ApplyReflectionProbe();
                bool probeOn = _reflProbe != null && _reflProbe.Visible
                    && _reflProbe.BoxProjection;
                _reflectionProbeEnabled = false;
                ApplyReflectionProbe();
                bool probeOff = _reflProbe == null || !_reflProbe.Visible;
                ApplyQuality(q0, false);
                ApplyWeatherPreset("Noon", announce: false);
                Check("reflection-probe-high-toggle", probeOn && probeOff);
            }
            {
                string bench = BuildBenchmarkJson(16.7, 33.3, 30);
                Check("benchmark-cpu-gpu-split",
                    bench.Contains("\"cpu_process_ms\"")
                    && bench.Contains("\"cpu_physics_ms\"")
                    && bench.Contains("\"gpu_frame_ms\":0")
                    && bench.Contains("not exposed")
                    && bench.Contains("\"video_mem_mb\""));
            }
            Check("contact-shadow-quality-bias",
                _sun.ShadowNormalBias >= 0.45f && _sun.ShadowBias > 0f
                && _sun.ShadowBlur >= 0.8f,
                $"normalBias={_sun.ShadowNormalBias} bias={_sun.ShadowBias} blur={_sun.ShadowBlur}");


            // ---- Marking/Roadside Pro acceptance tests
            {
                string beforeMarks = Snapshot();
                var markCurve = new RoadData
                {
                    Name = "MarkTest", Width = 7f, LaneCount = 2,
                    Nodes = new() { new(-60, 0, 120), new(-20, 0, 100),
                        new(25, 0, 108), new(60, 0, 140) },
                };
                _roads.Add(markCurve); _currentRoad = markCurve;
                ApplyBdPreset(markCurve, "Regional", pushUndo: false);
                RebuildRoads();
                var holder = _roadsRoot.GetChild(_roads.IndexOf(markCurve)) as Node3D;
                var names = new HashSet<string>();
                void Collect(Node n)
                {
                    names.Add(n.Name.ToString());
                    foreach (var c in n.GetChildren()) Collect(c);
                }
                if (holder != null) Collect(holder);
                Check("marking-entry-layer",
                    markCurve.Markings != null && markCurve.Markings.Count >= 4
                    && markCurve.Roadside != null && markCurve.Roadside.Count >= 4
                    && names.Contains("Markings")
                    && names.Any(n => n.StartsWith("Marking_CenterBroken"))
                    && names.Any(n => n.StartsWith("Roadside_GuardrailWBeam")),
                    $"marks={markCurve.Markings?.Count} side={markCurve.Roadside?.Count}");

                // dash spacing consistent on markCurve (by travelled distance)
                var frames = RoadFrames(markCurve, SampleSpline(markCurve.Nodes));
                var dashAcc = new MeshAccum();
                MarkingRibbon(dashAcc, frames, 0f, 0.16f, 0f,
                    frames[^1].Dist, 3f, 3f);
                var centres = new List<Vector3>();
                for (int i = 0; i + 3 < dashAcc.V.Count; i += 4)
                    centres.Add((dashAcc.V[i] + dashAcc.V[i + 2]) / 2f);
                var runs = new List<float>(); var gaps = new List<float>();
                float runLen = 0f;
                for (int i = 1; i < centres.Count; i++)
                {
                    float stepD = centres[i].DistanceTo(centres[i - 1]);
                    if (stepD < 1.6f) runLen += stepD;
                    else { runs.Add(runLen); gaps.Add(stepD); runLen = 0f; }
                }
                if (runLen > 0) runs.Add(runLen);
                Check("marking-dash-spacing-markCurved",
                    runs.Count >= 5 && gaps.Count >= 4
                    && runs.All(r => r > 1.2f && r < 4.4f)
                    && gaps.All(g => g > 1.8f && g < 5.2f),
                    $"runs={runs.Count} avgRun={(runs.Count > 0 ? runs.Average() : 0):0.00} " +
                    $"avgGap={(gaps.Count > 0 ? gaps.Average() : 0):0.00}");

                // edge line follows carriageway boundary
                var edgeAcc = new MeshAccum();
                float carriageHalf = RoadLanes(markCurve)
                    * EffectiveLaneWidth(markCurve) / 2f;
                MarkingRibbon(edgeAcc, frames, carriageHalf - 0.35f,
                    0.18f, 0f, frames[^1].Dist, 0f, 0f);
                float maxLatErr = 0f;
                for (int i = 0; i < edgeAcc.V.Count; i += 16)
                {
                    var v = edgeAcc.V[i];
                    var nearest = frames.OrderBy(f =>
                        f.Pos.DistanceSquaredTo(v)).First();
                    float lat = (v - nearest.Pos).Dot(nearest.Lateral);
                    maxLatErr = Math.Max(maxLatErr,
                        Math.Abs(Math.Abs(lat) - (carriageHalf - 0.35f)));
                }
                Check("marking-edge-follows-boundary",
                    edgeAcc.V.Count > 100 && maxLatErr < 0.35f,
                    $"verts={edgeAcc.V.Count} maxLatErr={maxLatErr:0.00}");

                Check("marking-zfight-offset",
                    MarkingSurfaceOffset > RoadSurfaceY
                    && MarkingSurfaceOffset - RoadSurfaceY >= 0.02f
                    && MarkingSurfaceOffset - RoadSurfaceY <= 0.05f,
                    $"offset={MarkingSurfaceOffset} roadY={RoadSurfaceY}");

                // roadside left/right placement
                float SideFraction(string side)
                {
                    var r2 = new RoadData
                    {
                        Name = "SideTest", Width = 7f,
                        Nodes = new() { new(0, 0, 220), new(90, 0, 220) },
                        Roadside = new List<RoadsideEntry>
                        {
                            new() { Type = "Delineator", Side = side,
                                    Offset = 1f, Spacing = 10f },
                        },
                    };
                    var h = new Node3D(); AddChild(h);
                    BuildRoadsideInfra(h, r2, SampleSpline(r2.Nodes));
                    int neg = 0, pos = 0;
                    void Walk(Node n)
                    {
                        if (n is MeshInstance3D mi && mi.Mesh is ArrayMesh am
                            && am.GetSurfaceCount() > 0)
                        {
                            var vs = am.SurfaceGetArrays(0)
                                [(int)Mesh.ArrayType.Vertex].AsVector3Array();
                            foreach (var v in vs)
                                if (v.Z < 220f) neg++; else if (v.Z > 220f) pos++;
                        }
                        foreach (var c in n.GetChildren()) Walk(c);
                    }
                    Walk(h); h.Free();
                    // road runs +X, lateral +side = +Z (right)
                    return side == "Left"
                        ? (float)neg / Math.Max(1, neg + pos)
                        : (float)pos / Math.Max(1, neg + pos);
                }
                Check("roadside-left-right-placement",
                    SideFraction("Left") > 0.9f && SideFraction("Right") > 0.9f,
                    $"left={SideFraction("Left"):0.00} right={SideFraction("Right"):0.00}");

                // save/load round-trip of entries
                string markSnapJson = Snapshot();
                Restore(markSnapJson);
                var restored = _roads.FirstOrDefault(r => r.Name == "MarkTest");
                Check("marking-save-load-roundtrip",
                    restored?.Markings != null
                    && restored.Markings.Any(m => m.Type == "CenterBroken"
                        && Math.Abs(m.DashOff - 4.5f) < 0.01f)
                    && restored.Roadside != null
                    && restored.Roadside.Any(e => e.Type == "GuardrailWBeam"),
                    $"marks={restored?.Markings?.Count} side={restored?.Roadside?.Count}");

                // undo/redo of a marking edit
                var ur = _roads.First(r => r.Name == "MarkTest");
                int countBefore = ur.Markings.Count;
                PushUndo();
                ur.Markings.Add(DefaultMarking("DoubleYellow"));
                Undo();
                var afterUndo = _roads.First(r => r.Name == "MarkTest");
                bool undoOk = afterUndo.Markings.Count == countBefore;
                Redo();
                var afterRedo = _roads.First(r => r.Name == "MarkTest");
                Check("marking-undo-redo",
                    undoOk && afterRedo.Markings.Count == countBefore + 1
                    && afterRedo.Markings.Any(m => m.Type == "DoubleYellow"),
                    $"before={countBefore} undo={afterUndo.Markings.Count} redo={afterRedo.Markings.Count}");

                // export contains marking + roadside geometry
                string markObj = ProjectSettings.GlobalizePath(
                    "user://selftest_markings.obj");
                ExportObj(markObj);
                string objText = System.IO.File.Exists(markObj)
                    ? System.IO.File.ReadAllText(markObj) : "";
                Check("export-contains-marking-roadside",
                    objText.Contains("Marking_CenterBroken")
                    && objText.Contains("Roadside_GuardrailWBeam"),
                    $"objBytes={objText.Length}");

                // all BD presets apply
                bool presetsOk = true; string presetDetail = "";
                foreach (var preset in BdRoadPresets)
                {
                    var pr = _roads.First(r => r.Name == "MarkTest");
                    ApplyBdPreset(pr, preset, pushUndo: false);
                    bool ok = pr.Markings.Count > 0 && pr.Roadside.Count > 0
                        && (preset != "National" || RoadLanes(pr) == 4);
                    presetsOk &= ok;
                    presetDetail += $"{preset}:{pr.Markings.Count}/{pr.Roadside.Count} ";
                }
                Check("bd-presets-apply", presetsOk, presetDetail);

                // intersection markings toggle
                var pf = _prefabs[0];
                bool pfWas = pf.IntersectionMarkings;
                pf.IntersectionMarkings = true; RebuildPrefabs();
                bool hasInter = false;
                void FindInter(Node n)
                {
                    if (n.Name.ToString() == "IntersectionMarkingMesh")
                        hasInter = true;
                    foreach (var c in n.GetChildren()) FindInter(c);
                }
                FindInter(_prefabsRoot);
                pf.IntersectionMarkings = false; RebuildPrefabs();
                bool goneInter = true;
                void FindGone(Node n)
                {
                    if (n.Name.ToString() == "IntersectionMarkingMesh")
                        goneInter = false;
                    foreach (var c in n.GetChildren()) FindGone(c);
                }
                FindGone(_prefabsRoot);
                pf.IntersectionMarkings = pfWas; RebuildPrefabs();
                Check("intersection-markings-toggle", hasInter && goneInter);

                // large-map marking regen time (5 km national highway)
                var big = new RoadData
                {
                    Name = "BigMark", Width = 14f,
                    Nodes = new() { new(0, 0, 600), new(1700, 0, 640),
                        new(3400, 0, 590), new(5000, 0, 660) },
                };
                _roads.Add(big);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                ApplyBdPreset(big, "National", pushUndo: false);
                sw.Stop();
                Check("large-map-marking-regen",
                    big.Markings.Count >= 5 && sw.ElapsedMilliseconds < 8000,
                    $"5km regen {sw.ElapsedMilliseconds}ms marks={big.Markings.Count}");

                Check("mcp-marking-tools-registered",
                    McpCommands.Contains("add_marking")
                    && McpCommands.Contains("list_markings")
                    && McpCommands.Contains("set_roadside")
                    && McpCommands.Contains("apply_bd_preset")
                    && McpReadOnlyCommands.Contains("list_markings")
                    && MarkingTypes.Length == 25
                    && RoadsideTypes.Length == 20,
                    $"tools={McpCommands.Length}");
                Restore(beforeMarks);

                // ---- Roadside Infrastructure Pro gap-fill ----
                string beforePro = Snapshot();
                {
                    // transformer roadside type + library model
                    var tr = new RoadData
                    {
                        Name = "TransTest", Width = 7f,
                        Nodes = new() { new(0, 0, 320), new(160, 0, 320) },
                        Roadside = new List<RoadsideEntry>
                        {
                            DefaultRoadside("Transformer"),
                            DefaultRoadside("ServiceDropCable"),
                        },
                    };
                    _roads.Add(tr);
                    var houseDef = FindDef("bd_brick_house");
                    if (houseDef != null)
                        PlaceAsset(houseDef, new Vector3(60, 0, 338), 180f, 1f);
                    var th = new Node3D(); AddChild(th);
                    BuildRoadsideInfra(th, tr, SampleSpline(tr.Nodes));
                    bool hasTank = false, hasDrop = false;
                    void WalkT(Node n)
                    {
                        if (n.Name.ToString().Contains("TransformerTank"))
                            hasTank = true;
                        if (n.Name.ToString().Contains("ServiceDropCable"))
                            hasDrop = true;
                        foreach (var c in n.GetChildren()) WalkT(c);
                    }
                    WalkT(th); th.Free();
                    Check("transformer-roadside-and-library",
                        hasTank && hasDrop
                        && FindDef("bd_transformer") != null
                        && RoadsideTypes.Contains("Transformer"),
                        $"tank={hasTank} drop={hasDrop} lib={FindDef("bd_transformer") != null}");

                    // sign templates + Bangla text round-trip
                    var sgn = AddSignTemplate("DirectionBoard",
                        new Vector3(10, 0, 300), 15f,
                        "ঢাকা ১০ কিমি", "Dhaka 10 km", 1.2f, 3.4f);
                    AddSignTemplate("SpeedLimit",
                        new Vector3(20, 0, 300), 0f, "40", "");
                    string signSnap = Snapshot();
                    Restore(signSnap);
                    var sgnBack = _signs.FirstOrDefault(
                        s => s.Template == "DirectionBoard");
                    Check("sign-template-text-roundtrip",
                        sgnBack != null
                        && sgnBack.Text == "ঢাকা ১০ কিমি"
                        && sgnBack.Text2 == "Dhaka 10 km"
                        && Math.Abs(sgnBack.Size - 1.2f) < 0.01f
                        && SignTemplates.Length == 10,
                        $"text={sgnBack?.Text} tpl={sgnBack?.Template}");

                    // paint/scatter spacing + count
                    var treeDef = FindDef("bd_tree");
                    int placedBefore = _placedAssets.Count;
                    int scattered = treeDef == null ? 0 : ScatterAssets(
                        treeDef, new Vector3(300, 0, 300), 20f, 12, 6f,
                        4242, true);
                    var newPts = _placedAssets.Skip(placedBefore)
                        .Select(a => a.Pos).ToList();
                    float minGap = 1e9f;
                    for (int i = 0; i < newPts.Count; i++)
                        for (int j = i + 1; j < newPts.Count; j++)
                            minGap = Math.Min(minGap, new Vector2(
                                newPts[i].X - newPts[j].X,
                                newPts[i].Z - newPts[j].Z).Length());
                    Check("paint-scatter-spacing-count",
                        scattered >= 8 && minGap >= 5.9f,
                        $"placed={scattered} minGap={minGap:0.0}");

                    // array tool count
                    _selectedAsset = _placedAssets.LastOrDefault();
                    int arr = ArraySelected(12, 8f);
                    Check("array-tool-count", arr == 12, $"copies={arr}");

                    // building row count + side
                    var rowRoad = new RoadData
                    {
                        Name = "RowTest", Width = 7.5f,
                        Nodes = new() { new(0, 0, 420), new(170, 0, 420) },
                    };
                    _roads.Add(rowRoad);
                    int rowN = PlaceBuildingRow(rowRoad,
                        new[] { "bd_brick_house", "bd_shop" },
                        "Right", 17f, 7f, 0f, 99);
                    var rowPlaced = _placedAssets
                        .Where(a => Math.Abs(a.Pos.Z - 420f) < 25f
                                 && a.Pos.X > -5f && a.Pos.X < 175f)
                        .ToList();
                    bool allRight = rowPlaced.All(a => a.Pos.Z > 420f);
                    Check("building-row-count-side",
                        rowN >= 8 && allRight,
                        $"row={rowN} rightSide={allRight}");

                    // vegetation paint areas + erase
                    PaintVegArea("Tree", new Vector3(500, 0, 500),
                        16f, 1f, "Mango", 777);
                    PaintVegArea("Grass", new Vector3(500, 0, 500),
                        20f, 1f, "Mix", 778);
                    int vegBefore = _vegAreas.Count;
                    int vegInstances = _vegAreas
                        .Where(a => a.Center.X == 500f)
                        .Sum(VegAreaCount);
                    int erasedVeg = EraseVegAreas(
                        new Vector3(500, 0, 500), 6f);
                    Check("vegetation-paint-erase",
                        vegBefore >= 2 && vegInstances > 100
                        && erasedVeg == 2
                        && _vegAreas.Count == vegBefore - 2,
                        $"areas={vegBefore} instances={vegInstances} erased={erasedVeg}");

                    // erase tool removes assets in radius
                    int beforeErase = _placedAssets.Count;
                    int erased = EraseAssetsInRadius(
                        new Vector3(300, 0, 300), 25f, includeVeg: false);
                    Check("erase-tool-removes",
                        erased >= 8
                        && _placedAssets.Count == beforeErase - erased,
                        $"erased={erased}");

                    // workspace switch filters item grid
                    SetWorkspace("Road");
                    int roadItems = WorkspaceVisibleItemCount();
                    SetWorkspace("Environment");
                    int envItems = WorkspaceVisibleItemCount();
                    SetWorkspace("Infrastructure");
                    int infraItems = WorkspaceVisibleItemCount();
                    SetWorkspace("Road");
                    Check("workspace-switch-filters",
                        roadItems == 6 && envItems == 5 && infraItems == 4,
                        $"road={roadItems} env={envItems} infra={infraItems}");

                    // save/load round-trip new DTOs + streaming compat
                    PaintVegArea("Bush", new Vector3(600, 0, 600),
                        10f, 1.5f, "Mix", 555);
                    string infraSnap = Snapshot();
                    Restore(infraSnap);
                    bool vegBack = _vegAreas.Any(a => a.Kind == "Bush"
                        && Math.Abs(a.Density - 1.5f) < 0.01f);
                    int countBeforeStream = _placedAssets.Count
                        + _vegAreas.Count + _signs.Count;
                    string streamWas = _streamingMode;
                    SetStreamingMode("Low");
                    _camTarget = new Vector3(5000, 0, 5000);
                    UpdateStreaming(true);
                    SetStreamingMode("Off");
                    UpdateStreaming(true);
                    int countAfterStream = _placedAssets.Count
                        + _vegAreas.Count + _signs.Count;
                    SetStreamingMode(streamWas);
                    _camTarget = Vector3.Zero;
                    UpdateStreaming(true);
                    Check("pro-dto-roundtrip-streaming-compat",
                        vegBack
                        && countBeforeStream == countAfterStream
                        && McpCommands.Contains("paint_scatter")
                        && McpCommands.Contains("place_building_row")
                        && McpCommands.Contains("add_sign_template"),
                        $"veg={vegBack} counts {countBeforeStream}->{countAfterStream}");
                }
                Restore(beforePro);
            }


            // ---- Road Type & Lane Type Pro ----
            {
                string beforeRt = Snapshot();
                var nat = new RoadData
                {
                    Name = "NatTest", Width = 14f,
                    Nodes = new() { new(0, 0, 520), new(120, 0, 520) },
                };
                _roads.Add(nat); _currentRoad = nat;
                ApplyRoadClass(nat, "National", pushUndo: false);
                // demo: 4x3.5 lanes + 2 median + 2x2 shoulder = 20 m
                Check("road-class-national-20m",
                    nat.RoadClass == "National" && nat.LaneConfig == "2+2"
                    && nat.Divided && nat.Lanes.Count == 4
                    && Math.Abs(CrossCarriageWidth(nat) - 20f) < 0.01f
                    && Math.Abs(nat.Width - 20f) < 0.01f,
                    $"class={nat.RoadClass} cfg={nat.LaneConfig} w={nat.Width:0.0}");
                // lane config counts
                bool cfgOk = true; string cfgDetail = "";
                foreach (var (cfg, expect) in new[]
                    { ("Single", 1), ("TwoWaySingle", 1), ("1+1", 2),
                      ("2+1", 3), ("2+2", 4), ("3+3", 6), ("4+4", 8),
                      ("6+6", 12) })
                {
                    ApplyLaneConfig(nat, cfg, pushUndo: false);
                    cfgOk &= nat.Lanes.Count == expect;
                    cfgDetail += $"{cfg}={nat.Lanes.Count} ";
                }
                Check("lane-config-counts", cfgOk
                    && LaneTypes.Length == 18 && RoadClasses.Length == 14,
                    cfgDetail);
                // independent lane width changes total
                ApplyRoadClass(nat, "National", pushUndo: false);
                float wBefore = CrossTotalWidth(nat);
                nat.Lanes[0].Width = 5f;
                NormalizeRoadWidth(nat);
                Check("independent-lane-width",
                    Math.Abs(CrossTotalWidth(nat) - wBefore - 1.5f) < 0.01f
                    && Math.Abs(nat.Width - 21.5f) < 0.01f,
                    $"total {wBefore:0.0}->{CrossTotalWidth(nat):0.0}");
                nat.Lanes[0].Width = 3.5f; NormalizeRoadWidth(nat);
                // divided median geometry + special lane tint + export
                nat.MedianBarrier = true;
                nat.Lanes[0].Type = "Bus";
                RebuildRoads();
                var holder = _roadsRoot.GetChildren()
                    .FirstOrDefault(c => c.Name == "NatTest");
                bool hasMedian = false, hasBarrier = false, hasTint = false;
                void WalkRt(Node n)
                {
                    if (n.Name == "Median") hasMedian = true;
                    if (n.Name == "MedianBarrier") hasBarrier = true;
                    if (n.Name.ToString().StartsWith("LaneTint_Bus"))
                        hasTint = true;
                    foreach (var c in n.GetChildren()) WalkRt(c);
                }
                if (holder != null) WalkRt(holder);
                string rtObj = ProjectSettings.GlobalizePath(
                    "user://selftest_roadtype.obj");
                ExportObj(rtObj);
                string rtObjText = System.IO.File.Exists(rtObj)
                    ? System.IO.File.ReadAllText(rtObj) : "";
                Check("median-geometry-tint-export",
                    hasMedian && hasBarrier && hasTint
                    && rtObjText.Contains("Median"),
                    $"median={hasMedian} barrier={hasBarrier} tint={hasTint} exportMedian={rtObjText.Contains("Median")}");
                // auto markings from lane config
                AutoMarkingsFromLanes(nat);
                Check("auto-markings-from-lanes",
                    nat.Markings.Any(m => m.Type == "EdgeLine")
                    && nat.Markings.Any(m => m.Type == "LaneDivider")
                    && nat.Markings.Any(m => m.Type == "ArrowStraight"
                        && m.Reverse)
                    && nat.Markings.Any(m => m.Type == "ArrowStraight"
                        && !m.Reverse),
                    $"marks={nat.Markings.Count}");
                // save/load round-trip class + lanes + cross elements
                nat.CurbWidth = 0.25f; nat.BusBayWidth = 3f;
                nat.NodeWidthScales = new[] { 1f, 1.3f };
                string rtSnap = Snapshot();
                Restore(rtSnap);
                var natBack = _roads.FirstOrDefault(r => r.Name == "NatTest");
                Check("road-type-dto-roundtrip",
                    natBack != null && natBack.RoadClass == "National"
                    && natBack.Divided && natBack.Lanes != null
                    && natBack.Lanes.Count == 4
                    && natBack.Lanes[0].Type == "Bus"
                    && Math.Abs(natBack.MedianWidth - 2f) < 0.01f
                    && Math.Abs(natBack.CurbWidth - 0.25f) < 0.01f
                    && natBack.NodeWidthScales != null
                    && Math.Abs(natBack.NodeWidthScales[1] - 1.3f) < 0.01f
                    && McpCommands.Contains("set_road_type")
                    && McpCommands.Contains("set_lane_config"),
                    $"class={natBack?.RoadClass} lanes={natBack?.Lanes?.Count}");
                // old map (no class/lanes fields) loads + derives class
                string oldJson = "{\"Roads\":[{\"Name\":\"OldRoad\","
                    + "\"Width\":7,\"Nodes\":[[0,0,600],[80,0,600]]}]}";
                Restore(oldJson);
                var oldRoad = _roads.FirstOrDefault(r => r.Name == "OldRoad");
                Check("old-map-road-class-derive",
                    oldRoad != null && oldRoad.Lanes == null
                    && DeriveRoadClass(oldRoad) == "District",
                    $"derived={oldRoad?.RoadClass}/{DeriveRoadClass(oldRoad)}");
                Restore(beforeRt);
            }


            // ---- Road Connection & Interchange ----
            {
                string beforeConn = Snapshot();
                var hw = new RoadData
                {
                    Name = "ConnHighway", Width = 20f,
                    Nodes = new() { new(-200, 0, 900), new(0, 0, 900),
                                    new(220, 0, 900) },
                };
                _roads.Add(hw);
                ApplyRoadClass(hw, "National", pushUndo: false);
                var ramp = new RoadData
                {
                    Name = "ConnRamp", Width = 7f,
                    Nodes = new() { new(-160, 0, 975), new(-90, 0, 945),
                                    new(-30, 0, 922) },
                };
                _roads.Add(ramp);
                ApplyRoadClass(ramp, "Ramp", pushUndo: false);
                float hwLen = RoadLength(hw);
                var accel = CreateConnection("Acceleration", hw.Name,
                    ramp.Name, "Right", 120f, 90f, 45f, 3.5f,
                    pushUndo: false);
                // width profile: taper 0 -> full -> merge 0
                float wStart = ConnWidthAt(accel, 0f);
                float wMid = ConnWidthAt(accel, 45f + 45f);
                float wEnd = ConnWidthAt(accel, accel.TotalLength);
                bool hasLane = false, hasGore = false, hasMark = false;
                void WalkConn(Node n)
                {
                    string nm = n.Name.ToString();
                    if (nm.StartsWith("ConnectionLane_Acceleration")) hasLane = true;
                    if (nm.StartsWith("ConnectionGore_")) hasGore = true;
                    if (nm.StartsWith("ConnectionMarking_")) hasMark = true;
                    foreach (var c in n.GetChildren()) WalkConn(c);
                }
                if (_connectionsRoot != null) WalkConn(_connectionsRoot);
                Check("accel-lane-geometry",
                    accel != null && wStart < 0.01f
                    && Math.Abs(wMid - 3.5f) < 0.01f && wEnd < 0.01f
                    && Math.Abs(accel.TotalLength - 180f) < 0.01f
                    && accel.MergePoint < hwLen
                    && hasLane && hasGore && hasMark,
                    $"w {wStart:0.0}/{wMid:0.0}/{wEnd:0.0} lane={hasLane} gore={hasGore} mark={hasMark}");
                // exit / deceleration lane
                var exit = CreateConnection("Deceleration", hw.Name,
                    ramp.Name, "Right", 240f, 80f, 40f, 3.5f,
                    pushUndo: false);
                Check("exit-lane-geometry",
                    exit != null && ConnWidthAt(exit, 40f + 40f) > 3.4f
                    && _connections.Count >= 2,
                    $"conns={_connections.Count}");
                // lane drop: node width scales transition down
                var dropRoad = new RoadData
                {
                    Name = "DropRoad", Width = 14f,
                    Nodes = new() { new(0, 0, 1050), new(120, 0, 1050),
                                    new(240, 0, 1050), new(360, 0, 1050) },
                };
                _roads.Add(dropRoad);
                var drop = CreateConnection("LaneDrop", dropRoad.Name, "",
                    "Right", 100f, 80f, 60f, 3.5f, pushUndo: false);
                Check("lane-drop-transition",
                    drop != null && dropRoad.NodeWidthScales != null
                    && dropRoad.NodeWidthScales.Length == 4
                    && dropRoad.NodeWidthScales[1] >
                       dropRoad.NodeWidthScales[3]
                    && dropRoad.NodeWidthScales[0] >= 1f,
                    dropRoad.NodeWidthScales == null ? "null"
                        : string.Join(",", dropRoad.NodeWidthScales
                            .Select(v => v.ToString("0.00"))));
                // interchange presets: cloverleaf + diamond counts
                int roadsB = _roads.Count, connB = _connections.Count;
                var (cr, cc) = CreateInterchange("Cloverleaf",
                    new Vector3(600, 0, 900), 300f, pushUndo: false);
                var (dr, dc) = CreateInterchange("Diamond",
                    new Vector3(1100, 0, 900), 260f, pushUndo: false);
                Check("interchange-presets",
                    cr >= 10 && cc >= 8 && dr >= 6 && dc >= 4
                    && InterchangeTypes.Length == 6
                    && ConnectionTypes.Length == 17,
                    $"clover roads={cr} conn={cc}; diamond roads={dr} conn={dc}");
                // --- critical geometry repair checks ---
                var cloverRoads = _roads.Skip(roadsB).Take(cr).ToList();
                var cloverRamps = cloverRoads.Where(r =>
                    r.Name.Contains("Loop") || r.Name.Contains("Outer"))
                    .ToList();
                int rampEndsOk = 0, rampEnds = 0;
                foreach (var rr in cloverRamps)
                    foreach (bool atS in new[] { true, false })
                    {
                        rampEnds++;
                        if (EndpointConnectivity(rr, atS).Ok) rampEndsOk++;
                    }
                var cloverMain = cloverRoads.First(r =>
                    r.Name.EndsWith("_Main"));
                var cloverCross = cloverRoads.First(r =>
                    r.Name.EndsWith("_Cross"));
                float elevSep = cloverCross.Nodes.Max(n => n.Y)
                                - cloverMain.Nodes.Max(n => n.Y);
                Check("cloverleaf-connected-elevation",
                    cloverRamps.Count == 8 && rampEndsOk == rampEnds
                    && elevSep >= 5f && cloverCross.Bridge,
                    $"ramps={cloverRamps.Count} ends={rampEndsOk}/{rampEnds} sep={elevSep:0.0}m");
                // taper monotonic + gore area + mesh QA
                bool mono = true; float prevW = 999f;
                for (float d = accel.TaperLength + accel.LaneLength;
                     d <= accel.TotalLength; d += 3f)
                {
                    float w = ConnWidthAt(accel, d);
                    if (w > prevW + 0.001f) mono = false;
                    prevW = w;
                }
                float goreArea = GoreAreaEstimate(accel);
                var qa = MeshQa(_connectionsRoot, "Connection");
                var graph = NetworkGraphSummary();
                Check("merge-gore-meshqa-graph",
                    mono && goreArea > 10f && qa.Tris > 100
                    && qa.Degenerate == 0 && qa.DownNormals == 0
                    && qa.UpNormals > 100
                    && (int)graph["edgeCount"] >= _roads.Count - 1
                    && McpCommands.Contains("get_network_graph"),
                    $"mono={mono} gore={goreArea:0}m2 tris={qa.Tris} degen={qa.Degenerate} down={qa.DownNormals} up={qa.UpNormals} edges={graph["edgeCount"]}");
                // validator catches bad merge point + duplicate
                _connections.Add(new RoadConnection
                {
                    Type = "Acceleration", MainRoad = hw.Name,
                    ConnectingRoad = ramp.Name, Side = "Right",
                    StartDistance = hwLen + 500f, LaneLength = 90f,
                    TaperLength = 45f,
                });
                _connections.Add(accel.Clone());
                var connIssues = ValidateMapPro()
                    .Where(i => i.Category == "Connection").ToList();
                Check("connection-validator",
                    connIssues.Any(i => i.Severity == "Error"
                        && i.Message.Contains("baire"))
                    && connIssues.Any(i =>
                        i.Message.Contains("Duplicate")),
                    string.Join(" | ", connIssues.Select(i => i.Line)
                        .Take(3)));
                _connections.RemoveAt(_connections.Count - 1);
                _connections.RemoveAt(_connections.Count - 1);
                // save/load round-trip + export contains geometry
                string connSnap = Snapshot();
                string connObj = ProjectSettings.GlobalizePath(
                    "user://selftest_connection.obj");
                RebuildConnections();
                ExportObj(connObj);
                string connObjText = System.IO.File.Exists(connObj)
                    ? System.IO.File.ReadAllText(connObj) : "";
                Restore(connSnap);
                Check("connection-dto-export",
                    _connections.Count >= 2 + cc + dc
                    && _connections.Any(c => c.Type == "Acceleration"
                        && c.MainRoad == "ConnHighway")
                    && connObjText.Contains("ConnectionLane_")
                    && connObjText.Contains("ConnectionGore_")
                    && McpCommands.Contains("create_connection")
                    && McpCommands.Contains("list_connections")
                    && McpCommands.Contains("create_interchange"),
                    $"conns={_connections.Count} exportLane={connObjText.Contains("ConnectionLane_")}");
                // --- lane alignment config + live regenerate ---
                var laneConn = CreateConnection("Acceleration", hw.Name,
                    ramp.Name, "Right", 60f, 80f, 40f, 3.5f,
                    pushUndo: false, mainLaneCount: 4, rampLaneCount: 2,
                    mergeTargetLane: 1, accelLaneWidth: 7f,
                    shoulderWidth: 2f, mergeStart: 70f, mergeEnd: 230f);
                bool hasShoulder = false;
                void WalkSh(Node n)
                {
                    if (n.Name.ToString().StartsWith(
                        "ConnectionShoulder_")) hasShoulder = true;
                    foreach (var c in n.GetChildren()) WalkSh(c);
                }
                if (_connectionsRoot != null) WalkSh(_connectionsRoot);
                string laneSnap = Snapshot();
                Restore(laneSnap);
                var laneBack = _connections.FirstOrDefault(
                    c => c.Id == laneConn.Id);
                Check("lane-alignment-config",
                    laneBack != null && laneBack.MainLaneCount == 4
                    && laneBack.RampLaneCount == 2
                    && laneBack.MergeTargetLane == 1
                    && Math.Abs(EffectiveLaneWidth(laneBack) - 7f) < 0.01f
                    && Math.Abs(ConnStart(laneBack) - 70f) < 0.01f
                    && Math.Abs(ConnEnd(laneBack) - 230f) < 0.01f
                    && Math.Abs(ConnInnerBase(laneBack,
                        RoadByName(hw.Name), 1f, 0f)
                        - (hw.Width / 2f - 3.5f)) < 0.01f
                    && hasShoulder
                    && RegenerateConnection(laneBack)
                    && ConnectionStatusText(laneBack)
                        .Contains("Status:"),
                    $"effW={EffectiveLaneWidth(laneBack)} shoulder={hasShoulder} status={ConnectionStatusText(laneBack)}");
                // --- validator extra: dup ID / target lane / no mesh /
                // endpoint outside merge region, all with IDs ---
                var dupConn = laneBack.Clone();
                _connections.Add(dupConn);
                var badTarget = new RoadConnection
                {
                    Type = "Acceleration", MainRoad = hw.Name,
                    ConnectingRoad = ramp.Name, Side = "Right",
                    StartDistance = 300f, LaneLength = 60f,
                    TaperLength = 30f, MainLaneCount = 2,
                    MergeTargetLane = 5,
                };
                _connections.Add(badTarget); // no holder -> missing mesh
                var extraIssues = ValidateMapPro()
                    .Where(i => i.Category == "Connection").ToList();
                Check("connection-validator-extra",
                    extraIssues.Any(i => i.Message.Contains(
                        "Duplicate connection ID")
                        && i.Message.Contains(laneBack.Id))
                    && extraIssues.Any(i => i.Message.Contains(
                        "lane boundary mismatch")
                        && i.Message.Contains(badTarget.Id))
                    && extraIssues.Any(i => i.Message.Contains(
                        "transition mesh nai")
                        && i.Message.Contains(badTarget.Id)),
                    string.Join(" | ", extraIssues.Select(i => i.Line)
                        .Take(4)));
                _connections.Remove(dupConn);
                _connections.Remove(badTarget);
                RebuildConnections();
                // --- exact-edge endpoints: all interchange presets ---
                bool allExact = true; string exactDetail = "";
                string beforeExact = Snapshot();
                float xOff = 2000f;
                foreach (string itype in InterchangeTypes)
                {
                    int rb = _roads.Count;
                    var (ir, ic) = CreateInterchange(itype,
                        new Vector3(xOff, 0, 900), 300f,
                        pushUndo: false);
                    xOff += 700f;
                    var iRoads = _roads.Skip(rb).Take(ir).ToList();
                    var iRamps = iRoads.Where(r => IsRampLike(r))
                        .ToList();
                    int okEnds = 0, ends = 0; float maxGap = 0f;
                    foreach (var rr in iRamps)
                        foreach (bool atS in new[] { true, false })
                        {
                            ends++;
                            if (EndpointConnectivity(rr, atS).Ok)
                                okEnds++;
                            // numeric gap to nearest road edge
                            var ep = atS ? rr.Nodes[0] : rr.Nodes[^1];
                            float best = float.MaxValue;
                            foreach (var o in iRoads.Where(
                                         o => o != rr))
                                foreach (var pt in SampleSpline(
                                             o.Nodes, 8))
                                {
                                    float d = new Vector2(
                                        pt.X - ep.X, pt.Z - ep.Z)
                                        .Length();
                                    best = Math.Min(best,
                                        Math.Abs(d - o.Width / 2f));
                                }
                            maxGap = Math.Max(maxGap, best);
                        }
                    exactDetail += $"{itype}:{okEnds}/{ends} " +
                                   $"gap{maxGap:0.0} ";
                    if (okEnds != ends || maxGap > 3.5f)
                        allExact = false;
                    Restore(beforeExact); // keep road count low/fast
                }
                Check("interchange-exact-endpoints", allExact,
                    exactDetail);
                // --- visual test scenes A-F build + numeric checks ---
                string beforeScenes = Snapshot();
                bool scenesOk = true; string sceneDetail = "";
                foreach (string letter in new[]
                         { "A", "B", "C", "D", "E", "F" })
                {
                    ShowTestScene(letter); // clears map first
                    int addedR = _roads.Count;
                    int addedC = _connections.Count;
                    sceneDetail += $"{letter}:{addedR}r/{addedC}c ";
                    if (addedR < 2 || addedC < 1) scenesOk = false;
                    // taper monotonic on newest accel connection
                    var nc = _connections.LastOrDefault();
                    if (nc != null && IsAccelType(nc.Type))
                    {
                        float pw = 999f;
                        for (float d = nc.TaperLength + nc.LaneLength;
                             d <= nc.TotalLength; d += 3f)
                        {
                            float w = ConnWidthAt(nc, d);
                            if (w > pw + 0.001f) scenesOk = false;
                            pw = w;
                        }
                    }
                    Restore(beforeScenes);
                }
                Check("ramp-test-scenes-af", scenesOk, sceneDetail);
                Restore(beforeConn);
                Check("connection-undo-restore",
                    !_connections.Any(c => c.MainRoad == "ConnHighway"),
                    $"conns={_connections.Count}");
            }

            // --- Ramp Connect tool (reference UI workflow) ---
            {
                string beforeRamp = Snapshot();
                var hw = new RoadData
                {
                    Name = "RampTestHighway", Width = 20f,
                    VegetationDensity = 0f, TerrainSize = 8f,
                    Nodes = new() { new(-320, 0, 420), new(-120, 0, 412),
                                    new(140, 0, 412), new(360, 0, 424) },
                };
                _roads.Add(hw);
                ApplyRoadClass(hw, "National", pushUndo: false);
                hw.Width = 20f;
                _rcMain = hw; _currentRoad = hw;
                _rcNodes.Clear();
                _rcNodes.AddRange(new[]
                {
                    new Vector3(-300, 0, 535), new Vector3(-215, 0, 495),
                    new Vector3(-130, 0, 458), new Vector3(-45, 0, 438),
                });
                _rcRefreshing = true;
                ApplyRampPresetValues(BdRampPresets[0]);
                RcSet("StartDistance", 190);
                _rcRefreshing = false;
                SetRampSide("Right");
                int marksBefore = hw.Markings?.Count ?? 0;
                var rc = ApplyRampConnect(pushUndo: false);
                var rampRoad = rc != null
                    ? RoadByName(rc.ConnectingRoad) : null;
                bool graphOk = rampRoad != null &&
                    (EndpointConnectivity(rampRoad, true).Ok ||
                     EndpointConnectivity(rampRoad, false).Ok);
                Check("ramp-connect-workflow",
                    rc != null && rampRoad != null && graphOk &&
                    rc.ConnectKind == "Entrance (Merge)" &&
                    rc.LaneLength == 250f && rc.TaperLength == 80f,
                    rc == null ? "null" :
                    $"{rc.ConnectingRoad} graph={graphOk}");
                var cont = rc != null ? MergeContinuity(rc)
                    : (InnerGap: 999f, EndWidth: 999f,
                       ElevDelta: 999f);
                Check("merge-unified-surface",
                    cont.InnerGap < 0.01f && cont.EndWidth < 0.01f &&
                    cont.ElevDelta < 0.02f && rc != null &&
                    !rc.AutoMarkings &&
                    (hw.Markings?.Count ?? 0) == marksBefore,
                    $"gap={cont.InnerGap:0.000} endW={cont.EndWidth:0.000} " +
                    $"dElev={cont.ElevDelta:0.000} autoMark={rc?.AutoMarkings}");
                int chev = rc != null ? CountGoreChevrons(rc) : 0;
                Check("gore-chevron-count", chev >= 8 && chev <= 20,
                    $"chevrons={chev} spacing={rc?.ChevronSpacing}");
                var exp = BdRampPresets.First(
                    p => p.Name == "Bangladesh Expressway");
                Check("bd-ramp-presets",
                    BdRampPresets.Count == 8 &&
                    exp.V["AccelLength"] == 300f &&
                    BdRampPresets[0].V["TaperLength"] == 80f,
                    string.Join(",", BdRampPresets.Select(p => p.Name)));
                // blue preview + labels must not export
                GenerateRampPreview(quiet: true);
                string rcObj = ProjectSettings.GlobalizePath(
                    "user://selftest_ramp.obj");
                ExportObj(rcObj);
                string rcObjText = System.IO.File.Exists(rcObj)
                    ? System.IO.File.ReadAllText(rcObj) : "";
                Check("ramp-preview-not-exported",
                    rcObjText.Contains("ConnectionLane") &&
                    !rcObjText.Contains("Preview_") &&
                    !rcObjText.Contains("RampLabel"),
                    $"obj {rcObjText.Length} chars");
                ClearRampPreview();
                // round-trip new fields
                string snap = Snapshot();
                Restore(snap);
                var rc2 = _connections.FirstOrDefault(
                    c => c.ConnectKind == "Entrance (Merge)");
                Check("ramp-fields-roundtrip",
                    rc2 != null && rc2.RampWidth == 7f &&
                    rc2.ChevronAngle == 45f &&
                    rc2.ChevronSpacing == 6f && rc2.GoreEnabled &&
                    rc2.PresetName.Length > 0,
                    rc2 == null ? "missing" :
                    $"{rc2.PresetName} chev={rc2.ChevronSpacing}");
                Restore(beforeRamp);
            }


            // Road Pro tools: geometry/profile/ops on a scratch road
            {
                string beforeRp = Snapshot();
                var rp = new RoadData { Name = "RpTest", Width = 7f };
                rp.Nodes.AddRange(new[]
                {
                    new Vector3(0, 0, 300), new Vector3(50, 1, 302),
                    new Vector3(100, 3, 310), new Vector3(102, 3.2f, 360),
                    new Vector3(150, 5, 365),
                });
                _roads.Add(rp); _currentRoad = rp;
                int n0 = rp.Nodes.Count;
                bool ins = RpInsertNodeMidpoint(rp, 1, pushUndo: false);
                Check("rp-insert-node", ins && rp.Nodes.Count == n0 + 1,
                    $"nodes={rp.Nodes.Count}");
                bool del = RpDeleteNode(rp, 2, pushUndo: false);
                Check("rp-delete-node", del && rp.Nodes.Count == n0,
                    $"nodes={rp.Nodes.Count}");
                var firstBefore = rp.Nodes[0];
                RpReverseRoad(rp, pushUndo: false);
                Check("rp-reverse", rp.Nodes[^1] == firstBefore);
                RpReverseRoad(rp, pushUndo: false);
                var par = RpParallelOffset(rp, 18f, 1, pushUndo: false);
                float offD = par != null
                    ? par.Nodes[2].DistanceTo(rp.Nodes[2]) : 0f;
                Check("rp-parallel-offset", par != null &&
                    Math.Abs(offD - 18f) < 0.6f, $"offset={offD:0.0}m");
                _roads.Remove(par); _currentRoad = rp;
                float len0 = RoadLength(rp);
                RpExtendRoad(rp, false, 40f, pushUndo: false);
                Check("rp-extend", RoadLength(rp) > len0 + 30f,
                    $"len {len0:0}->{RoadLength(rp):0}m");
                RpTrimRoad(rp, false, 40f, pushUndo: false);
                // simplify: add near-collinear nodes then reduce
                for (int i = 0; i < 6; i++)
                    rp.Nodes.Insert(2, rp.Nodes[1].Lerp(rp.Nodes[2], 0.5f));
                int nSimp0 = rp.Nodes.Count;
                bool simp = RpSimplifyNodes(rp, 2f, pushUndo: false);
                Check("rp-simplify", simp && rp.Nodes.Count < nSimp0,
                    $"{nSimp0}->{rp.Nodes.Count}");
                RpSetGrade(rp, 2f, pushUndo: false);
                var prof = RpProfile(rp);
                Check("rp-grade-profile", prof.Count == rp.Nodes.Count &&
                    Math.Abs(MaxRoadGrade(rp) - 2f) < 0.3f &&
                    prof[^1].Height > prof[0].Height,
                    $"grade={MaxRoadGrade(rp):0.0}% h={prof[0].Height:0.0}->{prof[^1].Height:0.0}");
                rp.Wetness = 0.6f; rp.WornAmount = 0.8f;
                RpCopySettings(rp);
                bool pasteAll = RpPasteSettings(rp, allRoads: true,
                    pushUndo: false);
                Check("rp-settings-apply-all", pasteAll &&
                    _roads.All(r => Math.Abs(r.Wetness - 0.6f) < 0.01f),
                    $"roads={_roads.Count}");
                var st = RpStatistics(rp);
                Check("rp-statistics", st.Length > 100f && st.Area > 700f &&
                    st.Nodes == rp.Nodes.Count && st.MinRadius > 0f,
                    $"len={st.Length:0} area={st.Area:0} minR={st.MinRadius:0}");
                Restore(beforeRp);
            }


            // Railing continuity (Md screenshot bug: Steel Tube
            // stepped i += 2, skipping alternate segments).
            {
                var rr = new RoadData { Name = "RailTest", Width = 7f,
                    Railing = true, RailingType = "Steel Tube",
                    BankAngleDeg = 6f };
                rr.Nodes.AddRange(new[]
                {
                    new Vector3(0, 0, 500), new Vector3(40, 1, 512),
                    new Vector3(80, 3, 500), new Vector3(120, 2, 478),
                });
                var rpts = SampleSpline(rr.Nodes);
                var holder = new Node3D();
                BuildRailingVariant(holder, rr, rpts);
                int rails = 0, terminals = 0, posts = 0;
                void Scan(Node n)
                {
                    if (n.Name.ToString().Contains("RailingRail")) rails++;
                    if (n.Name.ToString().Contains("RailingTerminal")) terminals++;
                    if (n is MultiMeshInstance3D mmi &&
                        n.Name.ToString().Contains("RailingPosts"))
                        posts += mmi.Multimesh.InstanceCount;
                    foreach (var c in n.GetChildren()) Scan(c);
                }
                Scan(holder);
                var met = RailingMetrics(rr, rpts, rr.Width / 2f + 0.6f);
                Check("railing-continuity",
                    rails >= 6 && terminals >= 4 && posts >= 20 &&
                    met.Coverage >= 0.98f && met.MaxGap < 4f &&
                    met.PostGapMax <= 4.05f,
                    $"rails={rails} terminals={terminals} posts={posts} " +
                    $"coverage={met.Coverage:P1} maxGap={met.MaxGap:0.00}m " +
                    $"postGap={met.PostGapMax:0.00}m");
                holder.Free();
            }


            // Endpoint connect (Md rule): two road points connect
            // -> continuous mesh between them, 100% gap coverage,
            // elevation delta 0.000, DTO + undo + export.
            {
                string beforeE = Snapshot();
                var ea = new RoadData { Name = "EndA", Width = 14f,
                    Railing = false };
                ea.Nodes.AddRange(new[] { new Vector3(-60, 0, 700),
                    new Vector3(-16, 0, 700) });
                var eb = new RoadData { Name = "EndB", Width = 7f,
                    Railing = false };
                eb.Nodes.AddRange(new[] { new Vector3(18, 2.5f, 694),
                    new Vector3(60, 2.5f, 690) });
                var em = new RoadData { Name = "EndMain", Width = 7f,
                    Railing = false };
                em.Nodes.AddRange(new[] { new Vector3(-55, 0, 760),
                    new Vector3(0, 0, 760), new Vector3(55, 0, 760) });
                var et = new RoadData { Name = "EndBranch", Width = 7f,
                    Railing = false };
                et.Nodes.AddRange(new[] { new Vector3(0, 0, 705),
                    new Vector3(0, 0, 746) });
                _roads.Add(ea); _roads.Add(eb);
                _roads.Add(em); _roads.Add(et);
                var bc = ConnectEndpoints(ea, 1, eb, 0);
                var bm = BridgeGapMetric(bc);
                var holder = BuildEndpointBridgeHolder(bc, false);
                bool meshOk = holder != null && holder.GetChildren()
                    .Any(ch => ch.Name.ToString()
                        .StartsWith("ConnectionBridge_"));
                bool marksOk = holder != null && holder.GetChildren()
                    .Count(ch => ch.Name.ToString()
                        .Contains("BridgeEdge") ||
                        ch.Name.ToString().Contains("BridgeCentre")) == 2;
                Check("endpoint-bridge-mesh",
                    bc != null && meshOk && marksOk &&
                    bm.Coverage >= 0.999f && bm.ElevDelta <= 0.0005f,
                    $"coverage={bm.Coverage:P1} " +
                    $"elevDelta={bm.ElevDelta:0.000} len={bm.Length:0.0} " +
                    $"mesh={meshOk} marks={marksOk}");
                holder?.Free();
                var tc = ConnectEndpoints(et, 1, em, 1,
                    pushUndo: false);
                var tm = BridgeGapMetric(tc);
                float flareW = BridgeWidthAt(tc, et, em, true, false, 1f);
                Check("endpoint-bridge-tjunction",
                    tc != null && tm.Coverage >= 0.999f &&
                    tm.ElevDelta <= 0.0005f && flareW > em.Width,
                    $"coverage={tm.Coverage:P1} " +
                    $"elevDelta={tm.ElevDelta:0.000} flareW={flareW:0.0}");
                string eJson = Snapshot();
                bool dtoOk = eJson.Contains("EndpointBridge") &&
                    eJson.Contains("\"FromRoad\": \"EndA\"");
                Restore(eJson);
                var back = _connections.FirstOrDefault(
                    c => c.Type == "EndpointBridge" &&
                         c.FromRoad == "EndA");
                Check("endpoint-bridge-dto",
                    dtoOk && back != null && back.BridgeMesh &&
                    back.FromNode == 1 && back.ToRoad == "EndB" &&
                    BridgeGapMetric(back).Coverage >= 0.999f,
                    $"dto={dtoOk} back={back != null}");
                var bridgeIssues = new List<string>();
                ValidateEndpointBridges((sev, cat, msg, kind, idx,
                    name, pos) => bridgeIssues.Add(sev + ": " + msg));
                Check("endpoint-bridge-validator",
                    bridgeIssues.Count == 0 &&
                    McpCommands.Contains("connect_endpoints"),
                    string.Join(";", bridgeIssues));
                // Per-side customize + T-crossing markings (Md).
                tc.LeftFlare = 18f; tc.RightFlare = 4f;
                tc.LeftWidthAdd = 2.5f; tc.RightWidthAdd = -1f;
                var (hl2, hr2) = BridgeHalfWidths(tc, et, em,
                    true, false, 0.85f);
                var tholder = BuildEndpointBridgeHolder(tc, false);
                bool crossOk = tholder != null &&
                    tholder.GetChildren().Any(ch => ch.Name
                        .ToString().Contains("TCrossing"));
                string cJson = Snapshot();
                bool cDto = cJson.Contains("LeftFlare") &&
                    cJson.Contains("BridgeSideMode") &&
                    cJson.Contains("CrossingMarkings");
                Check("bridge-per-side-customize",
                    hl2 - hr2 > 4f && crossOk && cDto,
                    $"leftHalf={hl2:0.0} rightHalf={hr2:0.0} " +
                    $"asym={hl2 - hr2:0.0} crossing={crossOk} dto={cDto}");
                tholder?.Free();
                tc.BridgeSideMode = "LeftOnly";
                var (hl3, hr3) = BridgeHalfWidths(tc, et, em,
                    true, false, 1f);
                Check("bridge-side-mode-leftonly",
                    hl3 > em.Width / 2f + 4f &&
                    Math.Abs(hr3 - em.Width / 2f) < 0.01f,
                    $"leftHalf={hl3:0.0} rightHalf={hr3:0.0}");
                tc.BridgeSideMode = "Both";
                string eObj = ProjectSettings.GlobalizePath(
                    "user://selftest_bridge.obj");
                ExportObj(eObj);
                Check("endpoint-bridge-export",
                    System.IO.File.Exists(eObj) &&
                    System.IO.File.ReadAllText(eObj)
                        .Contains("ConnectionBridge_"),
                    eObj);
                Restore(beforeE);
                Check("endpoint-bridge-undo-restore",
                    !_connections.Any(c => c.FromRoad == "EndA") &&
                    RoadByName("EndA") == null, "clean");
            }


            // Multi-point connect (Md): 2-3+ points -> ONE
            // continuous mesh in the middle (hub + arms), per-arm
            // customize, coverage 100% + gap 0.000 every arm.
            {
                string beforeM = Snapshot();
                RoadData MArm(string name, float angDeg, float width,
                    float y = 0f)
                {
                    float a = Mathf.DegToRad(angDeg);
                    var u = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
                    var r = new RoadData { Name = name, Width = width,
                        Railing = false };
                    r.Nodes.Add(u * 62f + new Vector3(0, y, 900));
                    r.Nodes.Add(u * 30f + new Vector3(0, y, 900));
                    _roads.Add(r);
                    return r;
                }
                // 3-point Y, mixed widths/elevation
                var m1 = MArm("MultiA", -90, 7f);
                var m2 = MArm("MultiB", 30, 14f, 1.5f);
                var m3 = MArm("MultiC", 150, 5f);
                var mc3 = ConnectPoints(new List<(RoadData, int)>
                    { (m1, 1), (m2, 1), (m3, 1) });
                var arms3 = ResolveMultiArms(mc3, out var hub3);
                var mets3 = arms3.Select(g =>
                    MultiArmMetric(mc3, g, hub3)).ToList();
                var holder3 = BuildMultiPointHolder(mc3, false);
                bool hubOk = holder3 != null && holder3.GetChildren()
                    .Any(ch => ch.Name.ToString()
                        .StartsWith("ConnectionMultiHub_"));
                bool armMeshOk = holder3 != null &&
                    holder3.GetChildren().Any(ch => ch.Name.ToString()
                        .StartsWith("ConnectionMultiArm_"));
                bool markOk = holder3 != null &&
                    holder3.GetChildren().Any(ch => ch.Name.ToString()
                        .Contains("Marking_Multi"));
                Check("multi-connect-3point",
                    mc3 != null && arms3.Count == 3 && hubOk &&
                    armMeshOk && markOk &&
                    mets3.All(m => m.Coverage >= 0.999f &&
                        m.Gap <= 0.0005f && m.ElevDelta <= 0.0005f),
                    $"arms={arms3.Count} hub={hubOk} mesh={armMeshOk} " +
                    $"marks={markOk} covMin=" +
                    $"{mets3.Min(m => m.Coverage):P1} gapMax=" +
                    $"{mets3.Max(m => m.Gap):0.000}");
                holder3?.Free();
                // 4-point cross + 5-point star
                var m4 = MArm("MultiD", 90, 7f);
                var mc4 = ConnectPoints(new List<(RoadData, int)>
                    { (m1, 1), (m2, 1), (m3, 1), (m4, 1) },
                    pushUndo: false);
                var arms4 = ResolveMultiArms(mc4, out var hub4);
                Check("multi-connect-4point",
                    mc4 != null && arms4.Count == 4 &&
                    arms4.All(g => MultiArmMetric(mc4, g, hub4)
                        .Coverage >= 0.999f),
                    $"arms={arms4.Count} hubR=" +
                    $"{MultiHubRadius(mc4, arms4, hub4):0.0}");
                var m5 = MArm("MultiE", 210, 7f);
                var mc5 = ConnectPoints(new List<(RoadData, int)>
                    { (m1, 1), (m2, 1), (m3, 1), (m4, 1), (m5, 1) },
                    pushUndo: false);
                var arms5 = ResolveMultiArms(mc5, out var hub5);
                Check("multi-connect-5point",
                    mc5 != null && arms5.Count == 5 &&
                    arms5.All(g =>
                    {
                        var mm = MultiArmMetric(mc5, g, hub5);
                        return mm.Coverage >= 0.999f &&
                               mm.Gap <= 0.0005f;
                    }),
                    $"arms={arms5.Count}");
                // Per-arm customize: asymmetric flare/width + hub
                mc3.Arms[0].LeftFlare = 20f;
                mc3.Arms[0].RightFlare = 3f;
                mc3.Arms[0].LeftWidthAdd = 2.5f;
                mc3.Arms[0].RightWidthAdd = -1f;
                mc3.Arms[1].SideMode = "LeftOnly";
                mc3.Arms[1].LeftFlare = 18f;
                mc3.HubRadius = 13f;
                var g0 = arms3[0];
                var (mhl, mhr) = MultiArmHalfWidths(mc3, g0, 1f);
                float hubR3 = MultiHubRadius(mc3, arms3, hub3);
                string mJson = Snapshot();
                bool mDto = mJson.Contains("MultiPoint") &&
                    mJson.Contains("\"HubRadius\": 13") &&
                    mJson.Contains("\"Arms\"");
                Restore(mJson);
                var mBack = _connections.FirstOrDefault(c =>
                    c.Type == "MultiPoint" && c.Arms.Count == 3);
                Check("multi-customize-dto",
                    mhl - mhr > 4f && Math.Abs(hubR3 - 13f) < 0.01f &&
                    mDto && mBack != null && mBack.MultiMesh &&
                    Math.Abs(mBack.HubRadius - 13f) < 0.01f &&
                    mBack.Arms[0].LeftFlare == 20f &&
                    mBack.Arms[1].SideMode == "LeftOnly",
                    $"leftHalf={mhl:0.0} rightHalf={mhr:0.0} " +
                    $"hubR={hubR3:0.0} dto={mDto} back={mBack != null}");
                var multiIssues = new List<string>();
                ValidateMultiPoints((sev, cat, msg, kind, idx,
                    name, pos) => multiIssues.Add(sev + ": " + msg));
                Check("multi-validator",
                    multiIssues.Count == 0 &&
                    McpCommands.Contains("connect_points"),
                    string.Join(";", multiIssues));
                string mObj = ProjectSettings.GlobalizePath(
                    "user://selftest_multi.obj");
                ExportObj(mObj);
                string mObjText = System.IO.File.Exists(mObj)
                    ? System.IO.File.ReadAllText(mObj) : "";
                Check("multi-export",
                    mObjText.Contains("ConnectionMultiHub_") &&
                    mObjText.Contains("ConnectionMultiArm_"), mObj);
                Restore(beforeM);
                Check("multi-undo-restore",
                    !_connections.Any(c => c.Type == "MultiPoint") &&
                    RoadByName("MultiA") == null, "clean");
            }

            // Junction flush join (different width/material) +
            // every road point marker visible/selectable.
            {
                string beforeJ = Snapshot();
                var ja = new RoadData { Name = "JMain", Width = 14f,
                    Surface = "Asphalt", Railing = false };
                ja.Nodes.AddRange(new[]
                {
                    new Vector3(-40, 0, 600), new Vector3(0, 0, 600),
                    new Vector3(40, 0, 600),
                });
                var jb = new RoadData { Name = "JSide", Width = 5f,
                    Surface = "Concrete", Railing = false };
                jb.Nodes.AddRange(new[]
                {
                    new Vector3(0, 0, 600), new Vector3(10, 0, 640),
                });
                _roads.Add(ja); _roads.Add(jb);
                var jholder = new Node3D();
                BuildJunctionPatches(jholder, ja, SampleSpline(ja.Nodes));
                bool patch = jholder.GetChildren().Any(c =>
                    c.Name.ToString().Contains("JunctionPatch"));
                var gm = JunctionGapMetric(new Vector3(0, 0, 600),
                    new List<RoadData> { ja, jb });
                Check("junction-flush",
                    patch && gm.Coverage >= 0.98f &&
                    gm.ElevDelta <= 0.01f && gm.BoundaryPts >= 6,
                    $"patch={patch} coverage={gm.Coverage:P1} " +
                    $"elevDelta={gm.ElevDelta:0.000}m pts={gm.BoundaryPts}");
                jholder.Free();
                _roads.Remove(ja); _roads.Remove(jb);
                Restore(beforeJ);
            }
            {
                RebuildRoads();
                int totalNodes = _roads.Sum(r => r.Nodes.Count);
                int markers = _nodeMarkers.Count(m =>
                    IsInstanceValid(m.Mi));
                SetViewMode("Editing", announce: false);
                var r0 = _roads.First(r => r.Nodes.Count >= 2);
                var sp = _camera.UnprojectPosition(
                    r0.Nodes[1] + Vector3.Up * 0.4f);
                bool hoverInfo = TryHoverPoint(sp, out _, out var hInfo)
                    && hInfo.Contains("node");
                Check("points-all-visible",
                    markers >= totalNodes && PointPickPx >= 40f &&
                    hoverInfo,
                    $"markers={markers}/{totalNodes} pickPx={PointPickPx} " +
                    $"hover={hInfo}");
                SetViewMode("Realistic", announce: false);
            }

            Check("production-version", AppVersion == "2.18.1", AppVersion);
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
            // File > Import .bdmap (replace) + merge into current +
            // drag-drop wiring. Uses the real dhaka-city.bdmap.
            {
                Check("file-menu-import-items",
                    _menuActions.ContainsKey("File|Import .bdmap...") &&
                    _menuActions.ContainsKey(
                        "File|Import Map (merge into current)...") &&
                    _importBdmapDialog != null &&
                    _importMergeDialog != null &&
                    _bdmapDropConnected,
                    $"drop={_bdmapDropConnected}");
                string dhakaPath = FindDhakaCityMapPath();
                MapDto dhakaDto = null;
                bool haveDhaka = dhakaPath != "" &&
                    TryReadImportedDto(dhakaPath, out dhakaDto,
                        out string dhakaErr);
                Check("import-dhaka-city-found", haveDhaka,
                    haveDhaka ? dhakaPath : "dhaka-city.bdmap not found");
                if (haveDhaka)
                {
                    string beforeImport = Snapshot();
                    bool imported = ImportBdmapFile(dhakaPath,
                        showError: false);
                    Check("import-bdmap-replace",
                        imported &&
                        _roads.Count == dhakaDto.Roads.Count &&
                        _prefabs.Count == dhakaDto.Prefabs.Count &&
                        _placedAssets.Count ==
                            dhakaDto.PlacedAssets.Count &&
                        _signs.Count == dhakaDto.Signs.Count &&
                        _recentFiles.Contains(dhakaPath) && !_dirty,
                        $"roads={_roads.Count}/{dhakaDto.Roads.Count} " +
                        $"prefabs={_prefabs.Count} " +
                        $"placed={_placedAssets.Count} " +
                        $"signs={_signs.Count} recent=" +
                        $"{_recentFiles.Contains(dhakaPath)}");
                    float maxXBefore = _roads
                        .SelectMany(r => r.Nodes).Max(n => n.X);
                    int defsBefore = _assetDefs.Count;
                    bool mergedImport = MergeBdmapFile(dhakaPath,
                        new Vector2(5000, 0), renameConflicts: true,
                        showError: false);
                    float maxXAfter = _roads
                        .SelectMany(r => r.Nodes).Max(n => n.X);
                    bool uniqueRoads = _roads
                        .Select(r => r.Name)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count() == _roads.Count;
                    Check("import-bdmap-merge",
                        mergedImport &&
                        _roads.Count == dhakaDto.Roads.Count * 2 &&
                        _prefabs.Count == dhakaDto.Prefabs.Count * 2 &&
                        _placedAssets.Count ==
                            dhakaDto.PlacedAssets.Count * 2 &&
                        _connections.Count ==
                            dhakaDto.Connections.Count * 2 &&
                        uniqueRoads &&
                        _assetDefs.Count <=
                            defsBefore + dhakaDto.AssetDefs.Count &&
                        maxXAfter > maxXBefore + 4000f && _dirty,
                        $"roads={_roads.Count} prefabs={_prefabs.Count} " +
                        $"placed={_placedAssets.Count} " +
                        $"connections={_connections.Count} " +
                        $"uniqueRoads={uniqueRoads} " +
                        $"defs={_assetDefs.Count} (was {defsBefore}) " +
                        $"maxX {maxXBefore:0}->{maxXAfter:0}");
                    string badPath = ProjectSettings.GlobalizePath(
                        "user://selftest_bad.bdmap");
                    System.IO.File.WriteAllText(badPath,
                        "this is not a bdmap {{{");
                    int roadsBeforeBad = _roads.Count;
                    bool badImported = ImportBdmapFile(badPath,
                        showError: false);
                    Check("import-bdmap-invalid-rejected",
                        !badImported && _roads.Count == roadsBeforeBad,
                        $"roads={_roads.Count}");
                    Restore(beforeImport);
                }
            }
            // v2.18.1 debugging audit: every menu item wired, every
            // local-disk maps/*.bdmap imports, dirty warning + drop.
            {
                int popupItems = 0;
                foreach (var popup in _topMenus.Values)
                    for (int i = 0; i < popup.ItemCount; i++)
                        if (!popup.IsItemSeparator(i)) popupItems++;
                Check("menu-actions-all-wired",
                    popupItems == _menuActions.Count &&
                    _menuActions.Values.All(a => a != null),
                    $"items={popupItems} actions={_menuActions.Count}");
                string mapsDir = FindLocalMapsDir();
                string[] localMaps = mapsDir == "" ? Array.Empty<string>()
                    : System.IO.Directory.GetFiles(mapsDir, "*.bdmap")
                        .Where(f => !f.EndsWith("-backup.bdmap"))
                        .OrderBy(f => f).ToArray();
                string beforeAll = Snapshot();
                bool wasDirtyAll = _dirty;
                string prevPathAll = _currentMapPath;
                var importResults = new List<string>();
                bool allImported = localMaps.Length >= 4;
                // Read/validate each shipped map here; the full
                // replace-import of each runs in a fresh process via
                // --import-test (sequential full imports in one frame
                // OOM the VM suite - geometry of every map at once).
                foreach (string mapPath in localMaps)
                {
                    bool ok = TryReadImportedDto(mapPath, out var dto,
                                  out string err)
                              && dto.Roads.Count > 0;
                    importResults.Add(
                        System.IO.Path.GetFileName(mapPath) + "=" +
                        (ok ? dto.Roads.Count + "r" : "FAIL " + err));
                    allImported &= ok;
                }
                Check("import-all-local-maps", allImported,
                    string.Join(" ", importResults));
                // Dirty warning dialog + drag-drop rejection, and a
                // failed import must not dirty/pollute undo.
                _dirty = true;
                int undoCountBefore = _undo.Count;
                string badPath2 = ProjectSettings.GlobalizePath(
                    "user://selftest_bad2.bdmap");
                System.IO.File.WriteAllText(badPath2, "{broken");
                bool badOk = !ImportBdmapFile(badPath2, showError: false)
                    && _dirty && _undo.Count == undoCountBefore;
                ConfirmImportReplace(localMaps.Length > 0
                    ? localMaps[0] : badPath2);
                var warnDlg = GetChildren().OfType<ConfirmationDialog>()
                    .LastOrDefault(d => d.Visible &&
                        d.DialogText.Contains("UNSAVED"));
                bool warnOk = warnDlg != null;
                if (warnDlg != null) { warnDlg.Hide(); warnDlg.QueueFree(); }
                OnBdmapFilesDropped(new[] { "notes.txt" });
                bool dropOk = _status.Text.Contains(".bdmap na");
                Check("import-dirty-warning-drop",
                    badOk && warnOk && dropOk,
                    $"badPreserves={badOk} warn={warnOk} dropReject={dropOk}");
                Restore(beforeAll);
                _dirty = wasDirtyAll;
                _currentMapPath = prevPathAll;
                UpdateTitle();
            }
            _streamingMode = profileStreaming; // don't rewrite profile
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
