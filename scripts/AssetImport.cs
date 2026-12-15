using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;

// Part 7: Import all formats + configure + library.
// GLB/glTF direct (GltfDocument), OBJ+MTL built-in parser, ZIP extract,
// FBX/DAE/3DS/STL/PLY via Assimp/FBX2glTF converter if present,
// BLEND via Blender headless if present. Internal placed format = scene node.
public partial class Main
{
    public class ConnectionPoint
    {
        public string Name = "";
        public string Kind = "entry"; // entry=green, exit=red
        public Vector3 Pos;
    }

    public class AssetDef
    {
        public string Name = "";
        public string Category = "Building";
        public string RelPath = "";   // relative to project assets_imported/
        public string Format = "";
        public float Scale = 1f;
        public Vector3 EntryPoint;   // green connection point (local)
        public Vector3 ExitPoint;    // red connection point (local)
        public bool HasEntry, HasExit;
        public readonly List<ConnectionPoint> Points = new();
        public int Vertices = -1, Faces = -1, Surfaces = -1;
        // v2.14 library default texture (applies to placements w/o own override)
        public string TexturePath = "", TintHex = "";
        public float TexScale = 1f;
        public Vector3 BoundsSize;
        public Vector3 BoundsMin;
        // Phase 4 Asset Pro (DTO-persisted, old-map defaults)
        public string Lod1Name = "", Lod2Name = "";
        public float Lod1Dist = 120f, Lod2Dist = 300f;
        public Vector3 PivotOffset;
        public readonly List<MaterialSlot> MaterialSlots = new();
        public string FileHash = "", FileModifiedUtc = "";
        public long FileSize;
    }

    public class PlacedAsset
    {
        public string DefName = "";
        public Vector3 Pos;
        public float RotY;
        public float Scale = 1f;
        public Node3D Node;
        // v2.14 per-placement texture override (empty/0 = inherit def)
        public string TexturePath = "", TintHex = "";
        public float TexScale = 0f;
        // v2.17.0 pro: hierarchy flags (persisted in DTO)
        public bool Hidden, Locked;
        public string Layer = "Default", GroupId = "";
        // Phase 4 runtime state (not saved)
        public int LodLevel;
        public bool IsPlaceholder;
    }

    readonly List<AssetDef> _assetDefs = new();
    readonly List<PlacedAsset> _placedAssets = new();
    Node3D _assetsRoot;
    PlacedAsset _selectedAsset;
    bool _dragAsset;
    bool _batchPlacing; // suppress per-place Content Browser rebuild (load/undo speed)

    Panel _assetPanel;
    ItemList _assetList;
    OptionButton _assetCategory;
    SpinBox _assetScaleSpin;
    Label _assetInfo;
    Label _assetStats;
    Label _assetSuggest;
    readonly SpinBox[] _entrySpins = new SpinBox[3];
    readonly SpinBox[] _exitSpins = new SpinBox[3];
    SubViewport _previewViewport;
    Node3D _previewRoot;
    Node3D _previewModel;
    Camera3D _previewCamera;
    string _pointMode = ""; // "entry" / "exit" / ""
    float _previewYaw = 35f;
    Label _pointModeLabel;
    ItemList _pointList;
    FileDialog _importDialog;

    // v2.13.1: explicit manifest. In the exported .exe, DirAccess listing of
    // res://assets_imported returns only .import/remap entries (imported GLBs
    // live as .scn in the PCK), so directory-listing seeding produced an EMPTY
    // library on Md's PC. Seed by name instead; export preset include_filter
    // ships the raw .glb/.obj/.mtl/.png files inside the PCK.
    public static readonly string[] DefaultAssetFiles =
    {
        // Realistic BD environment props (Unreleased)
        "bd_boundary_wall.mtl",
        "bd_boundary_wall.obj",
        "bd_brick_house.mtl",
        "bd_brick_house.obj",
        "bd_busstop.glb",
        "bd_concrete_building.mtl",
        "bd_concrete_building.obj",
        "bd_cone.glb",
        "bd_divider.glb",
        "bd_drainage_ditch.mtl",
        "bd_drainage_ditch.obj",
        "bd_electric_pole.mtl",
        "bd_electric_pole.obj",
        "bd_market_stall.mtl",
        "bd_market_stall.obj",
        "bd_tin_house.mtl",
        "bd_tin_house.obj",
        "bd_transformer.mtl",
        "bd_transformer.obj",
        "bd_fuelpump.glb",
        "bd_house.glb",
        "bd_lamp.glb",
        "bd_mosque.glb",
        "bd_rickshaw.glb",
        "bd_shop.glb",
        "bd_sign.glb",
        "bd_teastall.glb",
        "bd_tree.glb",
        "demo_house.mtl",
        "demo_house.obj",
        "ra_atten.glb",
        "ra_barrel.glb",
        "ra_barrel3.glb",
        "ra_bridge_base.glb",
        "ra_bridge_pillar.glb",
        "ra_cable_barrier.glb",
        "ra_cone.glb",
        "ra_green_blinder.glb",
        "ra_krail.glb",
        "ra_krail_GSDConcrete2_Diffuse.png",
        "ra_krail_cap.glb",
        "ra_railing1.glb",
        "ra_railing2.glb",
        "ra_railing3.glb",
        "ra_railing4.glb",
        "ra_railing5.glb",
        "ra_railing6.glb",
        "ra_railing7.glb",
        "ra_railing8.glb",
        "ra_railing9.glb",
        "ra_railing9_GSDGalv1_Diffuse.png",
        "ra_road_reflector.glb",
        "ra_rumble_strip.glb",
        "ra_sidewalk.glb",
        "ra_sidewalk_cap.glb",
        "ra_sign_stop.glb",
        "ra_streetlight_double.glb",
        "ra_streetlight_single.glb",
        "ra_streetlight_traffic.glb",
        "ra_suspension_pillar.glb",
        "ra_traffic_light.glb",
        "ra_tunnel_2l.glb",
        "ra_tunnel_2l_cap.glb",
        "ra_warning_sign.glb",
        "ra_warning_sign2.glb",
        "ra_wbeam.glb"
    };

    bool _assetsSeeded;
    string AssetsDir()
    {
        // user:// so imports also work in the exported .exe (res:// is read-only there)
        var dir = ProjectSettings.GlobalizePath("user://assets_imported");
        Directory.CreateDirectory(dir);
        if (!_assetsSeeded)
        {
            _assetsSeeded = true;
            SeedDefaultAssets(dir, overwrite: false);
        }
        return dir;
    }

    int SeedDefaultAssets(string dir, bool overwrite)
    {
        int copied = 0;
        foreach (var file in DefaultAssetFiles)
        {
            try
            {
                string dest = Path.Combine(dir, file);
                if (!overwrite && File.Exists(dest)) continue;
                var bytes = Godot.FileAccess.GetFileAsBytes("res://assets_imported/" + file);
                if (bytes == null || bytes.Length == 0) continue;
                File.WriteAllBytes(dest, bytes);
                copied++;
            }
            catch { /* one bad file must not block the rest */ }
        }
        return copied;
    }

    void RestoreDefaultModels()
    {
        var dir = ProjectSettings.GlobalizePath("user://assets_imported");
        Directory.CreateDirectory(dir);
        int n = SeedDefaultAssets(dir, overwrite: true);
        ScanAssetLibrary();
        RefreshAssetList();
        SetStatus($"Default models restored: {n} files, library-e {_assetDefs.Count} models.");
        Log($"RestoreDefaultModels copied={n} library={_assetDefs.Count}");
    }

    void InitAssets()
    {
        _assetsRoot = new Node3D { Name = "ImportedAssets" };
        AddChild(_assetsRoot);
        ScanAssetLibrary();
        // demo: place demo_house.obj if present (proves OBJ import on first run)
        RefreshSideAssetOptions();
        RebuildRoads(); // side objects need library loaded
        var demo = _assetDefs.FirstOrDefault(d => d.Name == "demo_house");
        if (demo != null && !demo.HasEntry)
        {
            ComputeAssetStats(demo);
            demo.EntryPoint = new Vector3(0, 0, demo.BoundsMin.Z);
            demo.ExitPoint = new Vector3(0, 0, demo.BoundsMin.Z + demo.BoundsSize.Z);
            demo.HasEntry = demo.HasExit = true;
            SyncLegacyPoints(demo);
        }
        if (_placedAssets.Count == 0)
        {
            _batchPlacing = true;
            // Sculta starter pack: detailed BD models instead of boxes
            void PlaceStarter(string name, Vector3 pos, float rot, string category)
            {
                var def = _assetDefs.FirstOrDefault(d => d.Name == name);
                if (def == null) return;
                def.Category = category;
                ComputeAssetStats(def);
                PlaceAsset(def, pos, rot, 1f);
            }
            PlaceStarter("bd_house", new Vector3(24, 0, 20), 20f, "Building");
            PlaceStarter("bd_shop", new Vector3(-20, 0, -16), 160f, "Building");
            PlaceStarter("bd_lamp", new Vector3(8, 0, -6), 90f, "Roadside");
            PlaceStarter("bd_lamp", new Vector3(-14, 0, 14), -90f, "Roadside");
            PlaceStarter("bd_sign", new Vector3(16, 0, -20), 180f, "Sign");
            PlaceStarter("bd_busstop", new Vector3(-26, 0, 6), 35f, "Roadside");
            PlaceStarter("bd_teastall", new Vector3(30, 0, 34), -25f, "Building");
            PlaceStarter("bd_mosque", new Vector3(-38, 0, -30), 20f, "Building");
            PlaceStarter("bd_fuelpump", new Vector3(42, 0, -28), -15f, "Building");
            PlaceStarter("bd_rickshaw", new Vector3(6, 0, 16), 120f, "Vehicle");
            // Realistic BD environment props (new defaults)
            PlaceStarter("bd_concrete_building", new Vector3(-52, 0, -42), 15f, "Building");
            PlaceStarter("bd_brick_house", new Vector3(58, 0, 44), -140f, "Building");
            PlaceStarter("bd_tin_house", new Vector3(-46, 0, 38), 70f, "Building");
            PlaceStarter("bd_market_stall", new Vector3(24, 0, -26), 180f, "Building");
            PlaceStarter("bd_market_stall", new Vector3(31, 0, -26), 175f, "Building");
            PlaceStarter("bd_boundary_wall", new Vector3(-52, 0, -30), 15f, "Roadside");
            PlaceStarter("bd_boundary_wall", new Vector3(-40, 0, -30), 15f, "Roadside");
            PlaceStarter("bd_electric_pole", new Vector3(-20, 0, 16), 90f, "Roadside");
            PlaceStarter("bd_electric_pole", new Vector3(20, 0, 16), 90f, "Roadside");
            PlaceStarter("bd_cone", new Vector3(3, 0, -3), 0f, "Roadside");
            PlaceStarter("bd_cone", new Vector3(5.5f, 0, -3), 0f, "Roadside");
            PlaceStarter("bd_divider", new Vector3(-4, 0, -8), 90f, "Roadside");
            PlaceStarter("bd_divider", new Vector3(-4, 0, -5.8f), 90f, "Roadside");
            PlaceStarter("ra_krail", new Vector3(12, 0, 6), 90f, "RoadArchitect");
            PlaceStarter("ra_barrel", new Vector3(9, 0, 2), 0f, "RoadArchitect");
            PlaceStarter("ra_warning_sign", new Vector3(-12, 0, -4), 30f, "RoadArchitect");
            // v2.13 RoadArchitect defaults in demo (kept light, rest in Content Browser)
            PlaceStarter("ra_streetlight_single", new Vector3(20, 0, -7), 180f, "RoadArchitect");
            PlaceStarter("ra_streetlight_single", new Vector3(-6, 0, 12), 0f, "RoadArchitect");
            PlaceStarter("ra_streetlight_traffic", new Vector3(-31, 0, -27), 45f, "RoadArchitect");
            PlaceStarter("ra_sign_stop", new Vector3(26, 0, 3), -60f, "RoadArchitect");
            PlaceStarter("ra_railing5", new Vector3(-2, 0, -13), 90f, "RoadArchitect");
            PlaceStarter("ra_barrel3", new Vector3(10.5f, 0, 3.5f), 20f, "RoadArchitect");
            if (_placedAssets.Count == 0 && demo != null)
                PlaceAsset(demo, new Vector3(24, 0, 20), 20f, 1f);
            _batchPlacing = false;
            RefreshAssetList();
        }
    }

    void ScanAssetLibrary()
    {
        // Phase 4: keep existing def objects (category/scale/points/
        // texture/LOD/pivot/slots/hash) for files still present - a
        // rescan or batch import must not wipe Configure work.
        var old = _assetDefs
            .GroupBy(d => d.RelPath ?? "")
            .ToDictionary(g => g.Key, g => g.First());
        _assetDefs.Clear();
        var dir = AssetsDir();
        foreach (var file in Directory.GetFiles(dir))
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is ".glb" or ".gltf" or ".obj")
            {
                string rel = Path.GetFileName(file);
                if (old.TryGetValue(rel, out var def))
                {
                    def.Name = Path.GetFileNameWithoutExtension(file);
                    def.Format = ext.TrimStart('.').ToUpperInvariant();
                    _assetDefs.Add(def);
                }
                else
                    _assetDefs.Add(new AssetDef
                    {
                        Name = Path.GetFileNameWithoutExtension(file),
                        RelPath = rel,
                        Format = ext.TrimStart('.').ToUpperInvariant()
                    });
            }
        }
        // Defs whose file vanished stay in the library (missing state,
        // relinkable) instead of silently dropping placements' defs.
        foreach (var def in old.Values)
            if (!_assetDefs.Contains(def)
                && _placedAssets.Any(pa => pa.DefName == def.Name))
                _assetDefs.Add(def);
        RefreshAssetList();
    }

    void RefreshAssetList()
    {
        if (_assetList == null || _batchPlacing) return;
        _assetList.Clear();
        foreach (var d in _assetDefs)
            _assetList.AddItem($"{d.Name}  [{d.Format}]  {d.Category}");
        if (_assetInfo != null)
            _assetInfo.Text = $"{_assetDefs.Count} assets in library, {_placedAssets.Count} placed in map.";
        RefreshContentBrowser();
        RefreshProAssetOptions();
    }

    void BuildAssetUi(Control root, Panel top)
    {
        MakeButton("Assets", new Vector2(1088, 4), top, () =>
        {
            _browserPanel.Visible = !_browserPanel.Visible;
            if (_browserPanel.Visible)
            {
                RefreshAssetList();
                var def = SelectedDef() ?? _assetDefs.FirstOrDefault();
                if (def != null) SelectBrowserAsset(_assetDefs.IndexOf(def));
            }
        }, "Assets / Content Browser", "assets");
        _assetPanel = MakePanel(new Rect2(290, 46, 980, 806));
        _assetPanel.Visible = false;
        root.AddChild(_assetPanel);
        MakeLabel("ASSET LIBRARY - Import + Configure (Part 7)", new Vector2(16, 12), _assetPanel, 16);
        MakeLabel("Formats: GLB glTF OBJ+MTL ZIP direct.\nFBX DAE 3DS STL PLY via Assimp converter.\nBLEND via Blender. PMD: convert in Blender first.",
            new Vector2(16, 44), _assetPanel, 13);
        MakeButton("Import Model...", new Vector2(16, 112), _assetPanel,
            () => _importDialog.PopupCentered(new Vector2I(900, 560)));
        MakeButton("Rescan Library", new Vector2(170, 112), _assetPanel, ScanAssetLibrary);
        MakeButton("Asset Manager", new Vector2(310, 112), _assetPanel,
            () => ToggleAssetManager(true), "Missing/duplicate/batch/relink/dependencies");
        MakeButton("Configure Pro", new Vector2(452, 112), _assetPanel,
            () => ToggleConfigurePro(true), "LOD / pivot / material slots / collision");
        MakeButton("Close", new Vector2(900, 8), _assetPanel, () => _assetPanel.Visible = false);

        _assetList = new ItemList { Position = new Vector2(16, 152), Size = new Vector2(608, 176) };
        _assetPanel.AddChild(_assetList);
        _assetList.ItemSelected += _ => RefreshConfigure();
        BuildContentBrowser(root);

        MakeLabel("Category:", new Vector2(16, 340), _assetPanel);
        _assetCategory = new OptionButton { Position = new Vector2(110, 336), Size = new Vector2(160, 30) };
        foreach (var c in new[] { "Building", "Vegetation", "Sign", "Vehicle", "Prop", "Roadside" })
            _assetCategory.AddItem(c);
        _assetPanel.AddChild(_assetCategory);
        MakeLabel("Scale:", new Vector2(300, 340), _assetPanel);
        _assetScaleSpin = new SpinBox { MinValue = 0.01, MaxValue = 100, Step = 0.1, Value = 1,
            Position = new Vector2(360, 336), Size = new Vector2(100, 28) };
        _assetPanel.AddChild(_assetScaleSpin);

        MakeButton("Apply Configure", new Vector2(16, 380), _assetPanel, () =>
        {
            var def = SelectedDef();
            if (def == null) return;
            def.Category = _assetCategory.GetItemText(_assetCategory.Selected);
            def.Scale = (float)_assetScaleSpin.Value;
            SetFirstPoint(def, "entry", ReadSpins(_entrySpins));
            SetFirstPoint(def, "exit", ReadSpins(_exitSpins));
            RefreshPointList(def);
            RefreshPlacedMarkers(def);
            RefreshAssetList();
            SetStatus($"Configured {def.Name}: {def.Category}, scale {def.Scale}");
        });
        MakeButton("Place in Map", new Vector2(180, 380), _assetPanel, () =>
        {
            var def = SelectedDef();
            if (def == null) { SetStatus("Select an asset first."); return; }
            PushUndo();
            var placed = PlaceAsset(def, new Vector3(_camTarget.X, 0, _camTarget.Z), 0f, def.Scale);
            _selectedAsset = placed; AttachGizmo(() => placed.Pos, p => { placed.Pos = p; placed.Node.Position = p; }, placed.DefName);
            _assetPanel.Visible = false;
            SetStatus($"Placed {def.Name} - drag to move, R rotate 15°, Del delete.");
        });
        MakeButton("Texture (default)...", new Vector2(300, 380), _assetPanel, () =>
        {
            var def = SelectedDef();
            if (def == null) { SetStatus("Select an asset first."); return; }
            _texClosedKey = "";
            _texContextKey = ""; // force texture panel refresh for this def
            SetStatus($"Texture panel: {def.Name} default texture change koro (sob placement-e lagbe).");
        });
        _assetInfo = MakeLabel("", new Vector2(16, 772), _assetPanel, 13);
        BuildConfigureExtras();
        BuildModelPreview();

        _importDialog = new FileDialog { FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem };
        _importDialog.Filters = new[]
        {
            "*.glb,*.gltf,*.obj,*.fbx,*.dae,*.3ds,*.stl,*.ply,*.blend,*.zip ; 3D Models (all formats)"
        };
        _importDialog.FileSelected += ImportModelFile;
        AddChild(_importDialog);
        RefreshAssetList();
    }

    AssetDef SelectedDef()
    {
        var sel = _assetList.GetSelectedItems();
        return sel.Length > 0 && sel[0] < _assetDefs.Count ? _assetDefs[sel[0]] : null;
    }

    void ImportModelFile(string path)
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            string dir = AssetsDir();
            if (ext == ".zip")
            {
                var extractDir = Path.Combine(dir, Path.GetFileNameWithoutExtension(path));
                Directory.CreateDirectory(extractDir);
                // Traversal-safe extract: ../, absolute, symlink entries
                // are rejected, never written outside the library.
                var (extractedCount, skippedUnsafe) =
                    ExtractZipSafely(path, extractDir);
                if (skippedUnsafe > 0)
                    SetStatus($"ZIP safety: {skippedUnsafe} unsafe entry reject " +
                              $"(traversal/symlink), {extractedCount} file extract holo.");
                var model = Directory.GetFiles(extractDir, "*.*", SearchOption.AllDirectories)
                    .FirstOrDefault(f => Path.GetExtension(f).ToLowerInvariant() is ".glb" or ".gltf" or ".obj" or ".fbx");
                if (model == null) { SetStatus("ZIP e model pawa jay nai."); return; }
                ImportModelFile(model);
                return;
            }
            if (ext is ".fbx" or ".dae" or ".3ds" or ".stl" or ".ply")
            {
                var converted = ConvertWithAssimp(path, dir);
                if (converted == null)
                {
                    SetStatus("Converter nai: assimp.exe / FBX2glTF tools folder-e rakho, ba Blender diye GLB export koro. File copy rakha holo.");
                    File.Copy(path, Path.Combine(dir, Path.GetFileName(path)), true);
                    return;
                }
                path = converted;
                ext = ".glb";
            }
            else if (ext == ".blend")
            {
                var converted = ConvertWithBlender(path, dir);
                if (converted == null)
                {
                    SetStatus("Blender pawa jay nai PATH-e. Blender install kore abar try koro.");
                    return;
                }
                path = converted;
                ext = ".glb";
            }
            // copy model (+ obj mtl/textures beside it) into library
            string dest = Path.Combine(dir, Path.GetFileName(path));
            if (Path.GetFullPath(path) != Path.GetFullPath(dest))
                File.Copy(path, dest, true);
            if (ext is ".obj" or ".gltf")
                foreach (var side in Directory.GetFiles(Path.GetDirectoryName(path)))
                {
                    var se = Path.GetExtension(side).ToLowerInvariant();
                    if (se is ".mtl" or ".bin" or ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" or ".webp")
                        File.Copy(side, Path.Combine(dir, Path.GetFileName(side)), true);
                }
            ScanAssetLibrary();
            var importedDef = _assetDefs.FirstOrDefault(
                d => d.RelPath == Path.GetFileName(dest));
            if (importedDef != null) StampAssetVersion(importedDef);
            if (_importAsRoadside)
            {
                _importAsRoadside = false;
                var newDef = _assetDefs.FirstOrDefault(d => d.RelPath == Path.GetFileName(dest));
                if (newDef != null) newDef.Category = "Roadside";
                RefreshAssetList();
                RefreshSideAssetOptions();
                SetStatus($"Side object imported: {Path.GetFileName(dest)} - Side Objects panel theke Apply koro.");
            }
            else SetStatus($"Imported: {Path.GetFileName(dest)} - library theke configure kore Place koro.");
            _assetPanel.Visible = true;
        }
        catch (Exception ex)
        {
            SetStatus("Import FAILED: " + ex.Message);
        }
    }

    string FindTool(params string[] names)
    {
        var search = new List<string>
        {
            ProjectSettings.GlobalizePath("res://tools"),
            AppDomain.CurrentDomain.BaseDirectory
        };
        search.AddRange((System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        foreach (var d in search)
            foreach (var n in names)
            {
                var candidate = Path.Combine(d, n);
                if (File.Exists(candidate)) return candidate;
                if (File.Exists(candidate + ".exe")) return candidate + ".exe";
            }
        return null;
    }

    string ConvertWithAssimp(string path, string dir)
    {
        string outGlb = Path.Combine(dir, Path.GetFileNameWithoutExtension(path) + ".glb");
        var assimp = FindTool("assimp");
        if (assimp != null)
        {
            RunProcess(assimp, $"export \"{path}\" \"{outGlb}\"");
            if (File.Exists(outGlb)) return outGlb;
        }
        var fbx2gltf = FindTool("FBX2glTF", "fbx2gltf");
        if (fbx2gltf != null)
        {
            RunProcess(fbx2gltf, $"-i \"{path}\" -o \"{Path.Combine(dir, Path.GetFileNameWithoutExtension(path))}\" -b");
            if (File.Exists(outGlb)) return outGlb;
        }
        return null;
    }

    string ConvertWithBlender(string path, string dir)
    {
        var blender = FindTool("blender");
        if (blender == null) return null;
        string outGlb = Path.Combine(dir, Path.GetFileNameWithoutExtension(path) + ".glb");
        string script = Path.Combine(dir, "_export_glb.py");
        File.WriteAllText(script,
            "import bpy,sys\nbpy.ops.export_scene.gltf(filepath=sys.argv[-1], export_format='GLB')\n");
        RunProcess(blender, $"-b \"{path}\" --python \"{script}\" -- \"{outGlb}\"");
        return File.Exists(outGlb) ? outGlb : null;
    }

    static void RunProcess(string exe, string args)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var proc = Process.Start(psi);
        proc.WaitForExit(120000);
    }

    PlacedAsset PlaceAsset(AssetDef def, Vector3 pos, float rotY, float scale,
        string texturePath = "", string tintHex = "", float texScale = 0f)
    {
        var placed = new PlacedAsset
        {
            DefName = def.Name, Pos = pos, RotY = rotY, Scale = scale,
            TexturePath = texturePath ?? "", TintHex = tintHex ?? "", TexScale = texScale
        };
        // Phase 4: missing file -> magenta placeholder box (never null),
        // LOD holders + pivot offset built in.
        var node = BuildPlacedNode(def, placed);
        node.Position = pos;
        node.RotationDegrees = new Vector3(0, rotY, 0);
        node.Scale = Vector3.One * scale;
        placed.Node = node;
        _assetsRoot.AddChild(node);
        _placedAssets.Add(placed);
        FinishPlacedNode(placed);
        if (placed.IsPlaceholder)
            SetStatus($"Asset file MISSING: {def.Name} ({def.RelPath}) - placeholder box boslo, Asset Manager theke Relink koro.");
        RefreshAssetList();
        return placed;
    }

    Node3D LoadAssetNode(AssetDef def)
    {
        string full = Path.Combine(AssetsDir(), def.RelPath);
        if (!File.Exists(full)) return null;
        var ext = Path.GetExtension(full).ToLowerInvariant();
        Node3D node = null;
        if (ext is ".glb" or ".gltf")
        {
            var doc = new GltfDocument();
            var state = new GltfState();
            if (doc.AppendFromFile(full, state) != Error.Ok) return null;
            node = doc.GenerateScene(state) as Node3D;
        }
        else if (ext == ".obj") node = LoadObj(full);
        if (node != null && (!string.IsNullOrEmpty(def.TexturePath) ||
            !string.IsNullOrEmpty(def.TintHex) || def.TexScale != 1f))
            ApplyModelTexture(node, def.TexturePath, def.TintHex, def.TexScale);
        return node;
    }

    // Basic OBJ+MTL parser (v/vt/vn/f, fan triangulation, Kd + map_Kd)
    Node3D LoadObj(string path)
    {
        var positions = new List<Vector3>();
        var uvs = new List<Vector2>();
        var normals = new List<Vector3>();
        var materials = new Dictionary<string, (Color Kd, string Map)>();
        string currentMtl = "";
        var surfaces = new Dictionary<string, (List<Vector3> V, List<Vector3> N, List<Vector2> U)>();

        string mtlFile = null;
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.StartsWith("mtllib ")) mtlFile = line[7..].Trim();
        }
        if (mtlFile != null)
        {
            string mtlPath = Path.Combine(Path.GetDirectoryName(path), mtlFile);
            if (File.Exists(mtlPath))
            {
                string name = ""; var kd = Colors.White; string map = null;
                void Flush() { if (name != "") materials[name] = (kd, map); }
                foreach (var raw in File.ReadAllLines(mtlPath))
                {
                    var parts = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 0) continue;
                    if (parts[0] == "newmtl" && parts.Length > 1) { Flush(); name = parts[1]; kd = Colors.White; map = null; }
                    else if (parts[0] == "Kd" && parts.Length >= 4)
                        kd = new Color(F(parts[1]), F(parts[2]), F(parts[3]));
                    else if (parts[0] == "map_Kd") map = parts[^1];
                }
                Flush();
            }
        }

        foreach (var raw in File.ReadAllLines(path))
        {
            var parts = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            switch (parts[0])
            {
                case "v" when parts.Length >= 4: positions.Add(new Vector3(F(parts[1]), F(parts[2]), F(parts[3]))); break;
                case "vt" when parts.Length >= 3: uvs.Add(new Vector2(F(parts[1]), 1f - F(parts[2]))); break;
                case "vn" when parts.Length >= 4: normals.Add(new Vector3(F(parts[1]), F(parts[2]), F(parts[3]))); break;
                case "usemtl": currentMtl = parts.Length > 1 ? parts[1] : ""; break;
                case "f":
                    if (!surfaces.TryGetValue(currentMtl, out var surf))
                        surfaces[currentMtl] = surf = (new(), new(), new());
                    var face = parts.Skip(1).Select(tok =>
                    {
                        var idx = tok.Split('/');
                        int vi = int.Parse(idx[0]); if (vi < 0) vi = positions.Count + vi + 1;
                        int ti = idx.Length > 1 && idx[1] != "" ? int.Parse(idx[1]) : 0;
                        int ni = idx.Length > 2 && idx[2] != "" ? int.Parse(idx[2]) : 0;
                        return (vi - 1, ti - 1, ni - 1);
                    }).ToList();
                    for (int i = 1; i + 1 < face.Count; i++)
                        foreach (var corner in new[] { face[0], face[i], face[i + 1] })
                        {
                            surf.V.Add(positions[corner.Item1]);
                            surf.N.Add(corner.Item3 >= 0 && corner.Item3 < normals.Count
                                ? normals[corner.Item3] : Vector3.Up);
                            surf.U.Add(corner.Item2 >= 0 && corner.Item2 < uvs.Count
                                ? uvs[corner.Item2] : Vector2.Zero);
                        }
                    break;
            }
        }

        var rootNode = new Node3D { Name = Path.GetFileNameWithoutExtension(path) };
        foreach (var (mtlName, surf) in surfaces)
        {
            if (surf.V.Count == 0) continue;
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = surf.V.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = surf.N.ToArray();
            arrays[(int)Mesh.ArrayType.TexUV] = surf.U.ToArray();
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            var mat = new StandardMaterial3D { Roughness = 0.9f };
            if (materials.TryGetValue(mtlName, out var m))
            {
                mat.AlbedoColor = m.Kd;
                if (m.Map != null)
                {
                    string texPath = Path.Combine(Path.GetDirectoryName(path), m.Map);
                    if (File.Exists(texPath))
                    {
                        var img = Image.LoadFromFile(texPath);
                        if (img != null) mat.AlbedoTexture = ImageTexture.CreateFromImage(img);
                    }
                }
            }
            rootNode.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = mat });
        }
        return rootNode;
    }

    static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    // placed-asset interaction hooks (called from Main input)
    bool TryAssetPress(Vector2 mouse)
    {
        foreach (var placed in _placedAssets)
        {
            if (placed.Node == null) continue;
            if (ScreenDist(placed.Pos + Vector3.Up * 2f, mouse) < ObjectPickPx)
            {
                PushUndo();
                _selectedAsset = placed; AttachGizmo(() => placed.Pos, p => { placed.Pos = p; placed.Node.Position = p; }, placed.DefName);
                _dragAsset = true;
                SetStatus($"Asset {placed.DefName} selected - drag move, R rotate, Del delete.");
                return true;
            }
        }
        return false;
    }

    bool DragAssetMotion(Vector2 mouse)
    {
        if (!_dragAsset || _selectedAsset == null) return false;
        var gp = GroundPoint(mouse, _selectedAsset.Pos.Y);
        _selectedAsset.Pos = new Vector3(Mathf.Snapped(gp.X, _gridSnap), _selectedAsset.Pos.Y, Mathf.Snapped(gp.Z, _gridSnap));
        _selectedAsset.Node.Position = _selectedAsset.Pos;
        return true;
    }

    // ---- Configure window extras: stats, suggestions, connection points ----
    void BuildConfigureExtras()
    {
        _assetStats = MakeLabel("Select asset: vertices / faces / size ekhane dekhabe.",
            new Vector2(16, 424), _assetPanel, 14);
        MakeLabel("CONNECTION POINTS (local X / Y / Z)", new Vector2(16, 494), _assetPanel, 15);
        MakeLabel("Entry (green):", new Vector2(16, 526), _assetPanel);
        MakeLabel("Exit (red):", new Vector2(16, 564), _assetPanel);
        for (int i = 0; i < 3; i++)
        {
            _entrySpins[i] = new SpinBox { MinValue = -500, MaxValue = 500, Step = 0.1,
                Position = new Vector2(150 + i * 120, 522), Size = new Vector2(110, 28) };
            _assetPanel.AddChild(_entrySpins[i]);
            _exitSpins[i] = new SpinBox { MinValue = -500, MaxValue = 500, Step = 0.1,
                Position = new Vector2(150 + i * 120, 560), Size = new Vector2(110, 28) };
            _assetPanel.AddChild(_exitSpins[i]);
        }
        MakeButton("Auto Suggest Points", new Vector2(16, 604), _assetPanel, () =>
        {
            var def = SelectedDef(); if (def == null) return;
            ComputeAssetStats(def);
            AutoSuggestPoints(def);
            WriteSpins(_entrySpins, def.EntryPoint);
            WriteSpins(_exitSpins, def.ExitPoint);
            RefreshPointList(def);
            ShowModelPreview(def);
            RefreshPlacedMarkers(def);
            SetStatus("Entry green = front, Exit red = back (auto). X/Y/Z change kore Apply Configure.");
        });
        MakeButton("Swap Entry/Exit", new Vector2(220, 604), _assetPanel, () =>
        {
            var def = SelectedDef(); if (def == null) return;
            foreach (var pt in def.Points) pt.Kind = pt.Kind == "entry" ? "exit" : "entry";
            SyncFromPoints(def);
            WriteSpins(_entrySpins, def.EntryPoint);
            WriteSpins(_exitSpins, def.ExitPoint);
            RefreshPointList(def);
            ShowModelPreview(def);
            RefreshPlacedMarkers(def);
        });
        MakeHeader("SUGGESTIONS", new Vector2(16, 648), _assetPanel);
        _assetSuggest = MakeLabel("-", new Vector2(16, 674), _assetPanel, 13);
        _assetSuggest.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _assetSuggest.Size = new Vector2(608, 108);
    }

    static Vector3 ReadSpins(SpinBox[] spins) =>
        new((float)spins[0].Value, (float)spins[1].Value, (float)spins[2].Value);

    static void WriteSpins(SpinBox[] spins, Vector3 v)
    {
        spins[0].Value = v.X; spins[1].Value = v.Y; spins[2].Value = v.Z;
    }

    void RefreshConfigure()
    {
        var def = SelectedDef();
        if (def == null || _assetStats == null) return;
        ComputeAssetStats(def);
        _assetScaleSpin.Value = def.Scale;
        for (int i = 0; i < _assetCategory.ItemCount; i++)
            if (_assetCategory.GetItemText(i) == def.Category) _assetCategory.Selected = i;
        WriteSpins(_entrySpins, def.EntryPoint);
        WriteSpins(_exitSpins, def.ExitPoint);
        _assetStats.Text =
            $"{def.Name} [{def.Format}]\n" +
            $"Vertices: {def.Vertices:N0}   Faces (triangles): {def.Faces:N0}   Surfaces/materials: {def.Surfaces}\n" +
            $"Size: {def.BoundsSize.X:0.0} x {def.BoundsSize.Y:0.0} x {def.BoundsSize.Z:0.0} m   " +
            $"Points: {def.Points.Count} (green entry {def.Points.Count(pt => pt.Kind == "entry")}, red exit {def.Points.Count(pt => pt.Kind == "exit")})";
        _assetSuggest.Text = string.Join("\n", AssetSuggestions(def));
        RefreshPointList(def);
        ShowModelPreview(def);
        RefreshConfigurePro();
    }

    void ComputeAssetStats(AssetDef def)
    {
        if (def.Vertices >= 0) return;
        var node = LoadAssetNode(def);
        if (node == null) { def.Vertices = def.Faces = def.Surfaces = 0; return; }
        int verts = 0, faces = 0, surfaces = 0;
        var bounds = new Aabb();
        bool first = true;
        void Walk(Node n, Transform3D parent)
        {
            var xf = parent;
            if (n is Node3D n3) xf = parent * n3.Transform;
            if (n is MeshInstance3D mi && mi.Mesh != null)
            {
                for (int si = 0; si < mi.Mesh.GetSurfaceCount(); si++)
                {
                    surfaces++;
                    var arrays = mi.Mesh.SurfaceGetArrays(si);
                    var v = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var idx = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
                    verts += v.Length;
                    faces += (idx.Length > 0 ? idx.Length : v.Length) / 3;
                }
                var world = xf * mi.GetAabb();
                bounds = first ? world : bounds.Merge(world);
                first = false;
            }
            foreach (var child in n.GetChildren()) Walk(child, xf);
        }
        Walk(node, Transform3D.Identity);
        node.Free();
        def.Vertices = verts; def.Faces = faces; def.Surfaces = surfaces;
        def.BoundsSize = bounds.Size; def.BoundsMin = bounds.Position;
    }

    List<string> AssetSuggestions(AssetDef def)
    {
        var list = new List<string>();
        if (def.Faces > 100000) list.Add("• Faces onek beshi (100k+): LOD banano suggest kori, na hole map slow hobe.");
        else if (def.Faces > 30000) list.Add("• Faces beshi (30k+): kom use koro ba LOD rakho.");
        else if (def.Faces > 0) list.Add("• Face count thik ache, map-e freely use kora jabe.");
        if (def.Surfaces > 8) list.Add($"• {def.Surfaces} surface/material: texture atlas korle draw call kombe.");
        float maxSize = Mathf.Max(def.BoundsSize.X, Mathf.Max(def.BoundsSize.Y, def.BoundsSize.Z));
        if (maxSize > 60) list.Add($"• Model boro ({maxSize:0}m): scale thik ache kina check koro (cm hole scale 0.01).");
        else if (maxSize > 0 && maxSize < 0.5f) list.Add("• Model khub choto: scale barano lagte pare (cm export hole 100x).");
        if (Mathf.Abs(def.BoundsMin.Y) > 0.5f)
            list.Add($"• Pivot ground-e nai (min Y {def.BoundsMin.Y:0.0}m): place korle vasbe/dubbe, Blender-e origin ground-e nao.");
        string n = def.Name.ToLowerInvariant();
        string guess = n.Contains("tree") || n.Contains("gach") ? "Vegetation"
            : n.Contains("sign") || n.Contains("board") ? "Sign"
            : n.Contains("bus") || n.Contains("truck") || n.Contains("car") ? "Vehicle"
            : n.Contains("house") || n.Contains("shop") || n.Contains("building") ? "Building" : null;
        if (guess != null && guess != def.Category) list.Add($"• Name dekhe category suggest: {guess}.");
        if (!def.HasEntry || !def.HasExit)
            list.Add("• Connection point set koro: Entry green (dhuka), Exit red (ber howa) - Auto Suggest Points chap dao.");
        else list.Add($"• {def.Points.Count} connection point set ache. Road/bridge/T/roundabout model-e prottek arm-e ekta kore point rakho.");
        return list;
    }

    static void AddConnectionMarkers(Node3D node, AssetDef def)
    {
        foreach (var pt in def.Points)
            node.AddChild(MakePointMarker(
                (pt.Kind == "entry" ? "EntryPoint_" : "ExitPoint_") + pt.Name, pt.Pos,
                pt.Kind == "entry" ? new Color(0.1f, 1f, 0.2f) : new Color(1f, 0.15f, 0.15f)));
    }

    static MeshInstance3D MakePointMarker(string name, Vector3 pos, Color color) => new()
    {
        Name = name,
        Mesh = new SphereMesh { Radius = 0.75f, Height = 1.5f },
        Position = pos + Vector3.Up * 0.6f,
        MaterialOverride = new StandardMaterial3D
        {
            AlbedoColor = color, EmissionEnabled = true, Emission = color, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
        }
    };

    void RefreshPlacedMarkers(AssetDef def)
    {
        // Markers live on the placed outer node (pivot-adjusted), so a
        // point edit rebuilds the placed node.
        foreach (var placed in _placedAssets
                     .Where(pa => pa.DefName == def.Name && pa.Node != null).ToList())
            RebuildPlacedNode(placed);
    }


    // ---- 3D model preview: click model to add entry/exit points ----
    void BuildModelPreview()
    {
        MakeHeader("MODEL PREVIEW", new Vector2(656, 12), _assetPanel);
        var container = new SubViewportContainer
        {
            Position = new Vector2(656, 44), Size = new Vector2(308, 400),
            Stretch = true, MouseFilter = Control.MouseFilterEnum.Stop
        };
        _assetPanel.AddChild(container);
        _previewViewport = new SubViewport
        {
            Size = new Vector2I(308, 400), OwnWorld3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always
        };
        container.AddChild(_previewViewport);
        _previewRoot = new Node3D();
        _previewViewport.AddChild(_previewRoot);
        var env = new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color,
                BackgroundColor = new Color(0.12f, 0.14f, 0.18f),
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color(0.7f, 0.75f, 0.85f),
                AmbientLightEnergy = 0.9f
            }
        };
        _previewViewport.AddChild(env);
        var sun = new DirectionalLight3D { RotationDegrees = new Vector3(-50, -35, 0), LightEnergy = 1.2f };
        _previewViewport.AddChild(sun);
        _previewCamera = new Camera3D { Fov = 45 };
        _previewViewport.AddChild(_previewCamera);

        MakeButton("Add Entry Point (green)", new Vector2(656, 458), _assetPanel, () => SetPointMode("entry"));
        MakeButton("Add Exit Point (red)", new Vector2(656, 496), _assetPanel, () => SetPointMode("exit"));
        _pointModeLabel = MakeLabel("Drag preview = rotate model.\nButton chap diye model-e click\nkorlei point boshe jabe.",
            new Vector2(656, 538), _assetPanel, 13);

        MakeLabel("POINTS LIST (multiple)", new Vector2(656, 600), _assetPanel, 14);
        _pointList = new ItemList { Position = new Vector2(656, 626), Size = new Vector2(308, 104) };
        _assetPanel.AddChild(_pointList);
        MakeButton("Delete Point", new Vector2(656, 740), _assetPanel, () =>
        {
            var def = SelectedDef(); if (def == null) return;
            var sel = _pointList.GetSelectedItems();
            if (sel.Length == 0 || sel[0] >= def.Points.Count) return;
            def.Points.RemoveAt(sel[0]);
            SyncFromPoints(def);
            RefreshPointList(def); ShowModelPreview(def); RefreshPlacedMarkers(def);
            RefreshConfigureStatsOnly(def);
        });
        MakeButton("Clear All", new Vector2(790, 740), _assetPanel, () =>
        {
            var def = SelectedDef(); if (def == null) return;
            def.Points.Clear();
            SyncFromPoints(def);
            RefreshPointList(def); ShowModelPreview(def); RefreshPlacedMarkers(def);
            RefreshConfigureStatsOnly(def);
        });
        MakeButton("Done Points", new Vector2(890, 740), _assetPanel, () =>
        {
            _pointMode = "";
            _pointModeLabel.Text = "Drag preview = rotate model.";
        });

        container.GuiInput += ev =>
        {
            if (ev is InputEventMouseButton mb && mb.Pressed && mb.ButtonIndex == MouseButton.Left)
            {
                if (_pointMode != "") PlacePointFromPreviewClick(mb.Position, container.Size);
            }
            else if (ev is InputEventMouseMotion mm && _pointMode == "" &&
                     (mm.ButtonMask & MouseButtonMask.Left) != 0)
            {
                _previewYaw += mm.Relative.X * 0.6f;
                UpdatePreviewCamera();
            }
        };
    }

    void SetPointMode(string mode)
    {
        _pointMode = mode;
        _pointModeLabel.Text = mode == "entry"
            ? "ENTRY mode: model-er jekhane\ndhukbe sekhane click koro (green)."
            : "EXIT mode: model-er jekhan diye\nber hobe sekhane click koro (red).";
        SetStatus(mode == "entry" ? "Preview model-e click kore ENTRY (green) point boshao."
                                  : "Preview model-e click kore EXIT (red) point boshao.");
    }

    void ShowModelPreview(AssetDef def)
    {
        if (_previewRoot == null) return;
        foreach (var child in _previewRoot.GetChildren().ToArray())
        {
            _previewRoot.RemoveChild(child);
            child.QueueFree();
        }
        _previewModel = LoadAssetNode(def);
        if (_previewModel == null)
        {
            _previewModel = MakePlaceholderNode(def.Name);
            _previewRoot.AddChild(_previewModel);
            return;
        }
        AddConnectionMarkers(_previewModel, def);
        ApplyMaterialSlots(_previewModel, def);
        if (_assetCollisionPreview) AddCollisionPreviewBox(_previewModel, def);
        _previewRoot.AddChild(_previewModel);
        UpdatePreviewCamera();
    }

    void UpdatePreviewCamera()
    {
        var def = SelectedDef();
        if (def == null || _previewCamera == null) return;
        ComputeAssetStats(def);
        var center = def.BoundsMin + def.BoundsSize / 2f;
        float radius = Mathf.Max(def.BoundsSize.Length() / 2f, 1f);
        float dist = radius * 2.6f;
        float yaw = Mathf.DegToRad(_previewYaw);
        _previewCamera.Position = center + new Vector3(Mathf.Sin(yaw), 0.55f, Mathf.Cos(yaw)) * dist;
        _previewCamera.LookAt(center, Vector3.Up);
    }

    void PlacePointFromPreviewClick(Vector2 localPos, Vector2 containerSize)
    {
        var def = SelectedDef();
        if (def == null || _previewModel == null) return;
        var vpPos = localPos / containerSize * new Vector2(_previewViewport.Size.X, _previewViewport.Size.Y);
        var origin = _previewCamera.ProjectRayOrigin(vpPos);
        var dir = _previewCamera.ProjectRayNormal(vpPos);
        if (!RaycastPreviewModel(origin, dir, out var hit)) 
        {
            SetStatus("Model-e click porlo na, abar model-er upor click koro.");
            return;
        }
        string kind = _pointMode;
        int num = def.Points.Count(pt => pt.Kind == kind) + 1;
        def.Points.Add(new ConnectionPoint
        {
            Name = (kind == "entry" ? "Entry" : "Exit") + num,
            Kind = kind, Pos = hit
        });
        SyncFromPoints(def);
        if (kind == "entry") WriteSpins(_entrySpins, hit); else WriteSpins(_exitSpins, hit);
        RefreshPointList(def);
        _pointModeLabel.Text = $"{kind} point add holo ({def.Points.Count} total).\nAro click korle aro point bosbe.\nRotate korte onno button/drag off: Esc mode button abar.";
        // stay in mode so multiple points can be added one after another
        ShowModelPreview(def);
        RefreshPlacedMarkers(def);
        RefreshConfigureStatsOnly(def);
        SetStatus($"Point set: ({hit.X:0.0}, {hit.Y:0.0}, {hit.Z:0.0})");
    }

    void RefreshConfigureStatsOnly(AssetDef def)
    {
        _assetStats.Text =
            $"{def.Name} [{def.Format}]\n" +
            $"Vertices: {def.Vertices:N0}   Faces (triangles): {def.Faces:N0}   Surfaces/materials: {def.Surfaces}\n" +
            $"Size: {def.BoundsSize.X:0.0} x {def.BoundsSize.Y:0.0} x {def.BoundsSize.Z:0.0} m   " +
            $"Points: {def.Points.Count} (green entry {def.Points.Count(pt => pt.Kind == "entry")}, red exit {def.Points.Count(pt => pt.Kind == "exit")})";
        _assetSuggest.Text = string.Join("\n", AssetSuggestions(def));
    }

    bool RaycastPreviewModel(Vector3 origin, Vector3 dir, out Vector3 hit)
    {
        hit = Vector3.Zero;
        var bestHit = Vector3.Zero;
        float best = float.MaxValue;
        bool found = false;
        void Walk(Node n, Transform3D parent)
        {
            var xf = parent;
            if (n is Node3D n3) xf = parent * n3.Transform;
            if (n is MeshInstance3D mi && mi.Mesh != null &&
                !mi.Name.ToString().StartsWith("EntryPoint") && !mi.Name.ToString().StartsWith("ExitPoint"))
            {
                for (int si = 0; si < mi.Mesh.GetSurfaceCount(); si++)
                {
                    var arrays = mi.Mesh.SurfaceGetArrays(si);
                    var v = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var idx = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
                    int count = idx.Length > 0 ? idx.Length : v.Length;
                    for (int i = 0; i + 2 < count; i += 3)
                    {
                        var a = xf * v[idx.Length > 0 ? idx[i] : i];
                        var b = xf * v[idx.Length > 0 ? idx[i + 1] : i + 1];
                        var c = xf * v[idx.Length > 0 ? idx[i + 2] : i + 2];
                        if (RayTriangle(origin, dir, a, b, c, out float t) && t < best)
                        {
                            best = t;
                            bestHit = origin + dir * t;
                            found = true;
                        }
                    }
                }
            }
            foreach (var child in n.GetChildren()) Walk(child, xf);
        }
        Walk(_previewModel, Transform3D.Identity);
        hit = bestHit;
        return found;
    }

    static bool RayTriangle(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t)
    {
        t = 0;
        var e1 = b - a; var e2 = c - a;
        var p = d.Cross(e2);
        float det = e1.Dot(p);
        if (Mathf.Abs(det) < 1e-8f) return false;
        float inv = 1f / det;
        var tv = o - a;
        float u = tv.Dot(p) * inv;
        if (u < 0 || u > 1) return false;
        var q = tv.Cross(e1);
        float v = d.Dot(q) * inv;
        if (v < 0 || u + v > 1) return false;
        t = e2.Dot(q) * inv;
        return t > 0.001f;
    }


    // ---- multiple connection points helpers ----
    static void SyncLegacyPoints(AssetDef def)
    {
        def.Points.Clear();
        if (def.HasEntry) def.Points.Add(new ConnectionPoint { Name = "Entry1", Kind = "entry", Pos = def.EntryPoint });
        if (def.HasExit) def.Points.Add(new ConnectionPoint { Name = "Exit1", Kind = "exit", Pos = def.ExitPoint });
    }

    static void SyncFromPoints(AssetDef def)
    {
        var entry = def.Points.FirstOrDefault(pt => pt.Kind == "entry");
        var exit = def.Points.FirstOrDefault(pt => pt.Kind == "exit");
        def.HasEntry = entry != null;
        def.HasExit = exit != null;
        if (entry != null) def.EntryPoint = entry.Pos;
        if (exit != null) def.ExitPoint = exit.Pos;
    }

    static void SetFirstPoint(AssetDef def, string kind, Vector3 pos)
    {
        var pt = def.Points.FirstOrDefault(x => x.Kind == kind);
        if (pt == null)
            def.Points.Add(new ConnectionPoint { Name = (kind == "entry" ? "Entry" : "Exit") + "1", Kind = kind, Pos = pos });
        else pt.Pos = pos;
        SyncFromPoints(def);
    }

    void RefreshPointList(AssetDef def)
    {
        if (_pointList == null) return;
        _pointList.Clear();
        foreach (var pt in def.Points)
            _pointList.AddItem($"{(pt.Kind == "entry" ? "[GREEN]" : "[RED]")} {pt.Name}  ({pt.Pos.X:0.0}, {pt.Pos.Y:0.0}, {pt.Pos.Z:0.0})");
    }

    void AutoSuggestPoints(AssetDef def)
    {
        ComputeAssetStats(def);
        var min = def.BoundsMin; var size = def.BoundsSize;
        float cx = min.X + size.X / 2f, cz = min.Z + size.Z / 2f;
        string n = def.Name.ToLowerInvariant();
        def.Points.Clear();
        void Add(string name, string kind, Vector3 pos) =>
            def.Points.Add(new ConnectionPoint { Name = name, Kind = kind, Pos = pos });
        if (n.Contains("t_") || n.Contains("_t") || n.Contains("tjunction") || n.Contains("t-junction"))
        {
            // T junction: 3 arms
            Add("Entry1", "entry", new Vector3(cx, 0, min.Z));
            Add("Exit1", "exit", new Vector3(min.X, 0, cz));
            Add("Exit2", "exit", new Vector3(min.X + size.X, 0, cz));
        }
        else if (n.Contains("round") || n.Contains("cross") || n.Contains("junction") || n.Contains("chourasta"))
        {
            // Cross / roundabout: 4 arms
            Add("Entry1", "entry", new Vector3(cx, 0, min.Z));
            Add("Exit1", "exit", new Vector3(cx, 0, min.Z + size.Z));
            Add("Entry2", "entry", new Vector3(min.X, 0, cz));
            Add("Exit2", "exit", new Vector3(min.X + size.X, 0, cz));
        }
        else
        {
            // Road / bridge / straight model: 2 ends
            Add("Entry1", "entry", new Vector3(cx, 0, min.Z));
            Add("Exit1", "exit", new Vector3(cx, 0, min.Z + size.Z));
        }
        SyncFromPoints(def);
    }

}
