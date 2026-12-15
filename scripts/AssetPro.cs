using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

// v2.17.0 Phase 4 - Asset Pro (v2.17.0):
// Asset Manager dialog (missing scan + placeholder boxes, duplicate
// detection by SHA256 / name+size, batch multi-file + folder import,
// batch replace placements, relink moved files, dependency list,
// file hash+mtime version tracking with changed-on-disk warning) and
// Configure extensions (LOD1/LOD2 assignment with camera-distance swap
// on placed instances, collision AABB wire preview, per-surface
// material slot texture/tint, pivot offset + center/base reset).
// All new def fields persist in AssetDefDto with old-map defaults.
public partial class Main
{
    public class MaterialSlot
    {
        public int Index;
        public string TexturePath = "";
        public string TintHex = "";
    }

    bool _assetCollisionPreview;
    double _lodTimer;

    string AssetFullPath(AssetDef def) =>
        Path.Combine(AssetsDir(), (def.RelPath ?? "").Replace('/', Path.DirectorySeparatorChar));

    bool AssetFileExists(AssetDef def) =>
        !string.IsNullOrEmpty(def.RelPath) && File.Exists(AssetFullPath(def));

    // ------------------------------------------------------------ version
    void StampAssetVersion(AssetDef def)
    {
        var full = AssetFullPath(def);
        if (!File.Exists(full)) return;
        var info = new FileInfo(full);
        def.FileHash = Sha256Hex(File.ReadAllBytes(full));
        def.FileModifiedUtc = info.LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ");
        def.FileSize = info.Length;
    }

    // "missing" / "unstamped" / "ok" / "changed"
    string AssetVersionState(AssetDef def)
    {
        var full = AssetFullPath(def);
        if (!File.Exists(full)) return "missing";
        if (string.IsNullOrEmpty(def.FileHash)) return "unstamped";
        var info = new FileInfo(full);
        if (info.Length != def.FileSize) return "changed";
        return Sha256Hex(File.ReadAllBytes(full)) == def.FileHash
            ? "ok" : "changed";
    }

    int StampAllAssetVersions(bool onlyUnstamped = false)
    {
        int n = 0;
        foreach (var def in _assetDefs)
        {
            if (onlyUnstamped && !string.IsNullOrEmpty(def.FileHash)) continue;
            if (!AssetFileExists(def)) continue;
            StampAssetVersion(def);
            n++;
        }
        return n;
    }

    // ------------------------------------------------------------ missing
    (List<AssetDef> Defs, List<PlacedAsset> Placed) ScanMissingAssets()
    {
        var defs = _assetDefs.Where(d => !AssetFileExists(d)).ToList();
        var placed = _placedAssets.Where(p =>
        {
            var def = _assetDefs.FirstOrDefault(d => d.Name == p.DefName);
            return def == null || !AssetFileExists(def);
        }).ToList();
        return (defs, placed);
    }

    Node3D MakePlaceholderNode(string defName)
    {
        var holder = new Node3D { Name = "MissingPlaceholder" };
        holder.AddChild(new MeshInstance3D
        {
            Name = "MissingBox",
            Mesh = new BoxMesh { Size = new Vector3(3, 3, 3) },
            Position = new Vector3(0, 1.5f, 0),
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = new Color(0.95f, 0.2f, 0.85f, 0.75f),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            },
        });
        holder.AddChild(new Label3D
        {
            Name = "MissingLabel",
            Text = "MISSING\n" + defName,
            Position = new Vector3(0, 4.2f, 0),
            FontSize = 96,
            PixelSize = 0.01f,
            Modulate = new Color(1f, 0.35f, 0.9f),
            OutlineSize = 12,
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            NoDepthTest = true,
        });
        return holder;
    }

    // ------------------------------------------------------------ duplicates
    // Groups by identical SHA256, plus same name+size groups whose hashes
    // differ (same-looking file, different content). Each entry is a
    // human-readable group description.
    List<string> DuplicateAssetGroups()
    {
        var groups = new List<string>();
        var existing = _assetDefs.Where(AssetFileExists).ToList();
        var hashes = existing.ToDictionary(d => d,
            d => Sha256Hex(File.ReadAllBytes(AssetFullPath(d))));
        foreach (var g in existing.GroupBy(d => hashes[d]).Where(g => g.Count() > 1))
            groups.Add($"[same SHA256 {g.Key[..12]}...] " +
                       string.Join(", ", g.Select(d => d.RelPath)));
        foreach (var g in existing
                     .GroupBy(d => (d.Name.ToLowerInvariant(),
                                    new FileInfo(AssetFullPath(d)).Length))
                     .Where(g => g.Count() > 1
                                 && g.Select(d => hashes[d]).Distinct().Count() > 1))
            groups.Add($"[same name+size {g.Key.Item1} {g.Key.Item2}B, different content] " +
                       string.Join(", ", g.Select(d => d.RelPath)));
        return groups;
    }

    // ------------------------------------------------------------ dependencies
    // Model file + sidecars (.mtl/.bin, mtl map_Kd, glTF uri refs,
    // <name>_*.png/jpg beside the model) + custom/slot textures.
    List<(string Rel, bool Exists, string Kind)> AssetDependencies(AssetDef def)
    {
        var deps = new List<(string, bool, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string rel, string kind)
        {
            if (string.IsNullOrEmpty(rel)) return;
            rel = rel.Replace('\\', '/');
            if (!seen.Add(rel)) return;
            deps.Add((rel,
                File.Exists(Path.Combine(AssetsDir(),
                    rel.Replace('/', Path.DirectorySeparatorChar))), kind));
        }
        Add(def.RelPath, "model");
        string dir = AssetsDir();
        string baseName = Path.GetFileNameWithoutExtension(def.RelPath ?? def.Name);
        foreach (var ext in new[] { ".mtl", ".bin" })
            if (File.Exists(Path.Combine(dir, baseName + ext)))
                Add(baseName + ext, "sidecar");
        // textures beside the model named <model>_*.(png|jpg|...)
        if (Directory.Exists(dir))
            foreach (var f in Directory.GetFiles(dir))
            {
                var fn = Path.GetFileName(f);
                var fe = Path.GetExtension(fn).ToLowerInvariant();
                if (fn.StartsWith(baseName + "_", StringComparison.OrdinalIgnoreCase)
                    && fe is ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" or ".webp")
                    Add(fn, "texture (beside model)");
            }
        // MTL map_Kd references
        string mtlPath = Path.Combine(dir, baseName + ".mtl");
        if (File.Exists(mtlPath))
            foreach (var line in File.ReadAllLines(mtlPath))
            {
                var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1 && parts[0].StartsWith("map_"))
                    Add(parts[^1], "texture (mtl " + parts[0] + ")");
            }
        // glTF JSON uri references (buffers + images)
        if ((def.Format ?? "").Equals("GLTF", StringComparison.OrdinalIgnoreCase)
            && AssetFileExists(def))
        {
            try
            {
                string text = File.ReadAllText(AssetFullPath(def));
                foreach (Match m in Regex.Matches(text, "\"uri\"\\s*:\\s*\"([^\"]+)\""))
                {
                    string uri = m.Groups[1].Value;
                    if (!uri.StartsWith("data:"))
                        Add(Uri.UnescapeDataString(uri), "glTF uri");
                }
            }
            catch { /* dependency scan must never crash the manager */ }
        }
        Add(def.TexturePath, "custom texture (library default)");
        foreach (var slot in def.MaterialSlots)
            Add(slot.TexturePath, $"material slot {slot.Index} texture");
        return deps;
    }

    // ------------------------------------------------------------ batch ops
    static readonly string[] BatchModelExts =
        { ".glb", ".gltf", ".obj", ".fbx", ".dae", ".3ds", ".stl", ".ply", ".blend", ".zip" };

    int BatchImportFiles(IEnumerable<string> paths)
    {
        var files = paths.Where(p =>
            BatchModelExts.Contains(Path.GetExtension(p).ToLowerInvariant())).ToList();
        int before = _assetDefs.Count;
        foreach (var file in files) ImportModelFile(file);
        int added = Math.Max(0, _assetDefs.Count - before);
        RefreshAssetList();
        SetStatus($"Batch import: {files.Count} file(s) processed, library now " +
                  $"{_assetDefs.Count} models (+{added} new). Configure theke check koro.");
        Log($"BatchImport files={files.Count} added={added} library={_assetDefs.Count}");
        return files.Count;
    }

    int BatchImportFolder(string folder)
    {
        if (!Directory.Exists(folder)) { SetStatus("Folder nai: " + folder); return 0; }
        var files = Directory.GetFiles(folder, "*.*", SearchOption.AllDirectories)
            .Where(p => BatchModelExts.Contains(
                Path.GetExtension(p).ToLowerInvariant()))
            .OrderBy(p => p).ToList();
        if (files.Count == 0)
        {
            SetStatus("Folder-e model file pawa jay nai (glb/gltf/obj/fbx/...).");
            return 0;
        }
        return BatchImportFiles(files);
    }

    // Replace every placement of fromName with toDef, transforms kept.
    int BatchReplaceAsset(string fromName, AssetDef toDef)
    {
        if (toDef == null || fromName == toDef.Name) return 0;
        int n = 0;
        foreach (var placed in _placedAssets.Where(p => p.DefName == fromName).ToList())
        {
            placed.DefName = toDef.Name;
            RebuildPlacedNode(placed); // keeps Pos/RotY/Scale/flags/overrides
            n++;
        }
        RefreshAssetList();
        UpdateStreaming(true);
        MarkDirty(); MarkHierarchyDirty();
        return n;
    }

    // Point a def at a new file (moved/renamed on disk). The def NAME is
    // kept so existing placements keep working; file is copied into the
    // library (with sidecars), stats/version refreshed, placements rebuilt.
    bool RelinkAsset(AssetDef def, string newPath)
    {
        try
        {
            if (!File.Exists(newPath)) { SetStatus("Relink file nai: " + newPath); return false; }
            string dir = AssetsDir();
            string destName = Path.GetFileName(newPath);
            string dest = Path.Combine(dir, destName);
            if (Path.GetFullPath(newPath) != Path.GetFullPath(dest))
                File.Copy(newPath, dest, true);
            var ext = Path.GetExtension(newPath).ToLowerInvariant();
            if (ext is ".obj" or ".gltf")
                foreach (var side in Directory.GetFiles(Path.GetDirectoryName(newPath)))
                {
                    var se = Path.GetExtension(side).ToLowerInvariant();
                    if (se is ".mtl" or ".bin" or ".png" or ".jpg" or ".jpeg"
                        or ".tga" or ".bmp" or ".webp")
                        File.Copy(side, Path.Combine(dir, Path.GetFileName(side)), true);
                }
            def.RelPath = destName;
            def.Format = ext.TrimStart('.').ToUpperInvariant();
            def.Vertices = def.Faces = def.Surfaces = -1; // force rescan
            ComputeAssetStats(def);
            StampAssetVersion(def);
            foreach (var placed in _placedAssets
                         .Where(p => p.DefName == def.Name).ToList())
                RebuildPlacedNode(placed);
            RefreshAssetList();
            RefreshConfigure();
            UpdateStreaming(true);
            MarkDirty();
            SetStatus($"Relinked {def.Name} -> {destName} (placements rebuilt, hash recorded).");
            Log($"Relink {def.Name} -> {destName}");
            return true;
        }
        catch (Exception ex)
        {
            SetStatus("Relink FAILED: " + ex.Message);
            return false;
        }
    }

    // ------------------------------------------------------------ placed node
    // Outer node (placed transform) -> Lod0/Lod1/Lod2 holders -> model
    // offset by -pivot. Missing file = magenta placeholder, never null.
    Node3D BuildPlacedNode(AssetDef def, PlacedAsset placed)
    {
        var outer = new Node3D { Name = def.Name };
        placed.IsPlaceholder = !AssetFileExists(def);
        placed.LodLevel = 0;
        if (placed.IsPlaceholder)
        {
            outer.AddChild(MakePlaceholderNode(def.Name));
            return outer;
        }
        Node3D MakeLod(string holderName, AssetDef lodDef)
        {
            var holder = new Node3D { Name = holderName };
            var model = lodDef != null && AssetFileExists(lodDef)
                ? LoadAssetNode(lodDef) : null;
            if (model == null) return null;
            model.Position = -def.PivotOffset;
            holder.AddChild(model);
            outer.AddChild(holder);
            return holder;
        }
        MakeLod("Lod0", def);
        var lod1 = _assetDefs.FirstOrDefault(d => d.Name == def.Lod1Name);
        var lod2 = _assetDefs.FirstOrDefault(d => d.Name == def.Lod2Name);
        if (lod1 != null) MakeLod("Lod1", lod1);
        if (lod2 != null) MakeLod("Lod2", lod2);
        // Occlusion culling: large buildings get an auto box occluder
        // so geometry behind them is skipped (project setting
        // occlusion_culling/use_occlusion_culling=true). Small props
        // skip it - occluder cost would exceed the saving.
        if (def.BoundsSize.X >= 6f && def.BoundsSize.Y >= 3.5f
            && def.BoundsSize.Z >= 6f)
            outer.AddChild(new OccluderInstance3D
            {
                Name = "AutoOccluder",
                Occluder = new BoxOccluder3D
                    { Size = def.BoundsSize * 0.92f },
                Position = def.BoundsMin + def.BoundsSize / 2f
                           - def.PivotOffset,
            });
        // Connection markers ride the outer node, pivot-adjusted.
        foreach (var pt in def.Points)
            outer.AddChild(MakePointMarker(
                (pt.Kind == "entry" ? "EntryPoint_" : "ExitPoint_") + pt.Name,
                pt.Pos - def.PivotOffset,
                pt.Kind == "entry" ? new Color(0.1f, 1f, 0.2f)
                                   : new Color(1f, 0.15f, 0.15f)));
        return outer;
    }

    // After (re)building a placed node: own texture override, material
    // slots (win over global texture), collision box, LOD visibility.
    void FinishPlacedNode(PlacedAsset placed)
    {
        var def = _assetDefs.FirstOrDefault(d => d.Name == placed.DefName);
        if (def == null || placed.Node == null) return;
        if (!placed.IsPlaceholder)
        {
            if (PlacedHasOwnTex(placed))
            {
                var eff = EffectivePlacedTex(placed);
                ApplyModelTexture(placed.Node, eff.Path, eff.Tint, eff.Scale);
            }
            ApplyMaterialSlots(placed.Node, def);
        }
        AddCollisionPreviewBox(placed.Node, def);
        ApplyLodVisibility(placed);
    }

    void RebuildAllPlacementsOf(AssetDef def)
    {
        foreach (var placed in _placedAssets
                     .Where(p => p.DefName == def.Name).ToList())
            RebuildPlacedNode(placed);
        if (_assetPanel != null && _assetPanel.Visible && SelectedDef() == def)
            ShowModelPreview(def);
        UpdateStreaming(true);
    }

    // ------------------------------------------------------------ LOD swap
    int DesiredLodLevel(AssetDef def, float dist)
    {
        if (!string.IsNullOrEmpty(def.Lod2Name) && dist >= def.Lod2Dist) return 2;
        if (!string.IsNullOrEmpty(def.Lod1Name) && dist >= def.Lod1Dist) return 1;
        return 0;
    }

    void ApplyLodVisibility(PlacedAsset placed)
    {
        if (placed.Node == null) return;
        foreach (var child in placed.Node.GetChildren())
        {
            string n = child.Name.ToString();
            if (n is "Lod0" or "Lod1" or "Lod2" && child is Node3D holder)
            {
                int level = n[3] - '0';
                // Fall back to the highest available level <= desired.
                holder.Visible = level == placed.LodLevel
                    || (level < placed.LodLevel
                        && placed.Node.GetNodeOrNull<Node3D>(
                               "Lod" + placed.LodLevel) == null
                        && level == HighestLodHolder(placed));
            }
        }
    }

    int HighestLodHolder(PlacedAsset placed)
    {
        int best = 0;
        foreach (var child in placed.Node.GetChildren())
        {
            string n = child.Name.ToString();
            if (n.StartsWith("Lod") && n.Length == 4)
                best = Math.Max(best, n[3] - '0');
        }
        return best;
    }

    // Camera-distance LOD swap, throttled (called from _Process).
    void TickAssetLod(double delta)
    {
        _lodTimer += delta;
        if (_lodTimer < 0.3) return;
        _lodTimer = 0;
        foreach (var placed in _placedAssets)
        {
            if (placed.Node == null || placed.IsPlaceholder) continue;
            var def = _assetDefs.FirstOrDefault(d => d.Name == placed.DefName);
            if (def == null || (string.IsNullOrEmpty(def.Lod1Name)
                                && string.IsNullOrEmpty(def.Lod2Name))) continue;
            float dist = _camera != null
                ? _camera.GlobalPosition.DistanceTo(placed.Pos)
                : _camTarget.DistanceTo(placed.Pos);
            int want = DesiredLodLevel(def, dist);
            if (want != placed.LodLevel)
            {
                placed.LodLevel = want;
                ApplyLodVisibility(placed);
            }
        }
    }

    // ------------------------------------------------------------ collision
    // AABB wire box (12 edges) + translucent fill, pivot-adjusted.
    void AddCollisionPreviewBox(Node3D parent, AssetDef def)
    {
        foreach (var child in parent.GetChildren().ToArray())
            if (child.Name.ToString() == "CollisionPreviewBox")
            {
                parent.RemoveChild(child);
                child.Free();
            }
        ComputeAssetStats(def);
        var min = def.BoundsMin - def.PivotOffset;
        var size = def.BoundsSize;
        if (size.LengthSquared() < 0.0001f) size = new Vector3(2, 2, 2);
        var holder = new Node3D
        {
            Name = "CollisionPreviewBox",
            Visible = _assetCollisionPreview,
        };
        var corners = new Vector3[8];
        for (int i = 0; i < 8; i++)
            corners[i] = min + new Vector3(
                (i & 1) != 0 ? size.X : 0,
                (i & 2) != 0 ? size.Y : 0,
                (i & 4) != 0 ? size.Z : 0);
        int[,] edges = { {0,1},{2,3},{4,5},{6,7},{0,2},{1,3},
                         {4,6},{5,7},{0,4},{1,5},{2,6},{3,7} };
        var im = new ImmediateMesh();
        im.SurfaceBegin(Mesh.PrimitiveType.Lines);
        for (int e = 0; e < 12; e++)
        {
            im.SurfaceAddVertex(corners[edges[e, 0]]);
            im.SurfaceAddVertex(corners[edges[e, 1]]);
        }
        im.SurfaceEnd();
        holder.AddChild(new MeshInstance3D
        {
            Name = "CollisionWire",
            Mesh = im,
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoColor = new Color(1f, 0.55f, 0.1f),
                NoDepthTest = true,
            },
            CustomAabb = new Aabb(min - Vector3.One, size + Vector3.One * 2f),
        });
        holder.AddChild(new MeshInstance3D
        {
            Name = "CollisionFill",
            Mesh = new BoxMesh { Size = size },
            Position = min + size / 2f,
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = new Color(1f, 0.55f, 0.1f, 0.13f),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                NoDepthTest = true,
            },
        });
        parent.AddChild(holder);
    }

    void SetAssetCollisionPreview(bool on)
    {
        _assetCollisionPreview = on;
        foreach (var placed in _placedAssets)
        {
            var box = placed.Node?.GetNodeOrNull<Node3D>("CollisionPreviewBox");
            if (box != null) box.Visible = on;
        }
        var def = SelectedDef();
        if (def != null && _assetPanel != null && _assetPanel.Visible)
            ShowModelPreview(def);
        SetStatus($"Asset collision preview (AABB wire box): {(on ? "ON" : "OFF")}.");
    }

    // ------------------------------------------------------------ material slots
    // Surface list in walk order (same order ApplyMaterialSlots uses).
    List<string> AssetSurfaceList(AssetDef def)
    {
        var list = new List<string>();
        var node = LoadAssetNode(def);
        if (node == null) return list;
        int idx = 0;
        void Walk(Node n)
        {
            string nm = n.Name.ToString();
            if (nm.StartsWith("EntryPoint") || nm.StartsWith("ExitPoint")) return;
            if (n is MeshInstance3D mi && mi.Mesh != null)
                for (int si = 0; si < mi.Mesh.GetSurfaceCount(); si++)
                {
                    var mat = mi.Mesh.SurfaceGetMaterial(si);
                    string matName = mat is StandardMaterial3D sm
                        ? (sm.ResourceName != "" ? sm.ResourceName
                           : "#" + sm.AlbedoColor.ToHtml(false))
                        : mat?.GetType().Name ?? "none";
                    var slot = def.MaterialSlots.FirstOrDefault(s => s.Index == idx);
                    string slotInfo = slot == null ? ""
                        : $"  [slot: tex={slot.TexturePath} tint={slot.TintHex}]";
                    list.Add($"Surface {idx}: {mi.Name} / {matName}{slotInfo}");
                    idx++;
                }
            foreach (var child in n.GetChildren()) Walk(child);
        }
        Walk(node);
        node.Free();
        return list;
    }

    void ApplyMaterialSlots(Node3D node, AssetDef def)
    {
        if (node == null || def.MaterialSlots.Count == 0) return;
        int idx = 0;
        void Walk(Node n)
        {
            string nm = n.Name.ToString();
            if (nm.StartsWith("EntryPoint") || nm.StartsWith("ExitPoint")
                || nm == "CollisionPreviewBox" || nm == "MissingPlaceholder")
                return;
            if (n is MeshInstance3D mi && mi.Mesh != null)
                for (int si = 0; si < mi.Mesh.GetSurfaceCount(); si++, idx++)
                {
                    var slot = def.MaterialSlots.FirstOrDefault(s => s.Index == idx);
                    if (slot == null) continue;
                    if (string.IsNullOrEmpty(slot.TexturePath)
                        && string.IsNullOrEmpty(slot.TintHex)) continue;
                    var src = mi.GetSurfaceOverrideMaterial(si)
                              ?? mi.MaterialOverride
                              ?? mi.Mesh.SurfaceGetMaterial(si);
                    var dup = src is StandardMaterial3D sm
                        ? (StandardMaterial3D)sm.Duplicate()
                        : new StandardMaterial3D { Roughness = 0.9f };
                    var tex = LoadUserTexture(slot.TexturePath);
                    if (tex != null) dup.AlbedoTexture = tex;
                    if (!string.IsNullOrEmpty(slot.TintHex))
                        dup.AlbedoColor = ParseTint(slot.TintHex, Colors.White);
                    mi.SetSurfaceOverrideMaterial(si, dup);
                    mi.MaterialOverride = null;
                }
            foreach (var child in n.GetChildren()) Walk(child);
        }
        Walk(node);
    }

    MaterialSlot GetOrCreateSlot(AssetDef def, int index)
    {
        var slot = def.MaterialSlots.FirstOrDefault(s => s.Index == index);
        if (slot == null)
        {
            slot = new MaterialSlot { Index = index };
            def.MaterialSlots.Add(slot);
        }
        return slot;
    }

    // ------------------------------------------------------------ pivot
    void SetAssetPivot(AssetDef def, Vector3 pivot, string label)
    {
        PushUndo();
        def.PivotOffset = pivot;
        RebuildAllPlacementsOf(def);
        RefreshConfigurePro();
        MarkDirty();
        SetStatus($"{def.Name} pivot {label}: ({pivot.X:0.00}, {pivot.Y:0.00}, {pivot.Z:0.00}) - placements updated (Ctrl+Z undo).");
    }

    // ------------------------------------------------------------ manager UI
    Panel _assetManagerPanel;
    ItemList _managerList;
    RichTextLabel _managerReport;
    Label _managerSummary;
    OptionButton _replaceTargetOpt;
    FileDialog _batchFilesDialog, _batchFolderDialog, _relinkDialog;

    AssetDef ManagerSelectedDef()
    {
        var sel = _managerList?.GetSelectedItems();
        return sel is { Length: > 0 } && sel[0] < _assetDefs.Count
            ? _assetDefs[sel[0]] : SelectedDef();
    }

    void BuildAssetManagerUi(Control root)
    {
        _assetManagerPanel = MakePanel(new Rect2(360, 84, 880, 700));
        _assetManagerPanel.Visible = false;
        root.AddChild(_assetManagerPanel);
        MakeHeader("ASSET MANAGER - missing / duplicate / batch / relink",
            new Vector2(16, 12), _assetManagerPanel);
        MakeButton("Close", new Vector2(796, 10), _assetManagerPanel,
            () => _assetManagerPanel.Visible = false);
        _managerSummary = MakeLabel("", new Vector2(16, 40), _assetManagerPanel, 13);
        _managerList = new ItemList { Position = new Vector2(16, 68), Size = new Vector2(272, 430) };
        _assetManagerPanel.AddChild(_managerList);
        _managerList.ItemSelected += i =>
        {
            if (i >= 0 && i < _assetDefs.Count && _assetList != null)
                _assetList.Select((int)i);
            ShowAssetManagerDeps();
        };
        _managerReport = new RichTextLabel
        {
            Position = new Vector2(300, 68), Size = new Vector2(564, 430),
            ScrollActive = true,
        };
        _assetManagerPanel.AddChild(_managerReport);

        MakeButton("Scan Missing", new Vector2(16, 512), _assetManagerPanel,
            ShowAssetManagerMissing);
        MakeButton("Duplicates", new Vector2(150, 512), _assetManagerPanel,
            ShowAssetManagerDuplicates);
        MakeButton("Dependencies", new Vector2(272, 512), _assetManagerPanel,
            ShowAssetManagerDeps);
        MakeButton("Record Hashes", new Vector2(410, 512), _assetManagerPanel, () =>
        {
            int n = StampAllAssetVersions();
            MarkDirty();
            RefreshAssetManager();
            SetStatus($"Recorded file hash+mtime for {n} assets - file change hole manager-e CHANGED dekhabe.");
        });
        MakeButton("Batch Import Files...", new Vector2(16, 552), _assetManagerPanel,
            () => _batchFilesDialog.PopupCentered(new Vector2I(900, 560)));
        MakeButton("Import Folder...", new Vector2(206, 552), _assetManagerPanel,
            () => _batchFolderDialog.PopupCentered(new Vector2I(900, 560)));
        MakeButton("Relink Selected...", new Vector2(356, 552), _assetManagerPanel, () =>
        {
            if (ManagerSelectedDef() == null) { SetStatus("Age asset select koro."); return; }
            _relinkDialog.PopupCentered(new Vector2I(900, 560));
        });
        MakeButton("Configure Pro...", new Vector2(526, 552), _assetManagerPanel,
            () => ToggleConfigurePro(true));

        MakeLabel("Batch replace selected ->", new Vector2(16, 600), _assetManagerPanel);
        _replaceTargetOpt = new OptionButton
        {
            Position = new Vector2(210, 596), Size = new Vector2(240, 30),
        };
        _assetManagerPanel.AddChild(_replaceTargetOpt);
        MakeButton("Replace All Placements", new Vector2(462, 596), _assetManagerPanel, () =>
        {
            var from = ManagerSelectedDef();
            if (from == null || _replaceTargetOpt.Selected < 0) return;
            var to = _assetDefs.FirstOrDefault(d =>
                d.Name == _replaceTargetOpt.GetItemText(_replaceTargetOpt.Selected));
            if (to == null || to == from)
            {
                SetStatus("Replace target alada asset select koro.");
                return;
            }
            PushUndo();
            int n = BatchReplaceAsset(from.Name, to);
            RefreshAssetManager();
            SetStatus($"Batch replace: {n} placement(s) {from.Name} -> {to.Name} (transform kept, Ctrl+Z undo).");
        });
        var hint = MakeLabel(
            "Missing placed model = magenta placeholder box map-e dekhabe. Relink = moved file abar point koro (name/placements thakbe).",
            new Vector2(16, 640), _assetManagerPanel, 12);
        hint.AddThemeColorOverride("font_color", UiMuted);

        _batchFilesDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFiles,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = new[] { "*.glb,*.gltf,*.obj,*.fbx,*.dae,*.3ds,*.stl,*.ply,*.blend,*.zip ; 3D Models (multi-select)" },
        };
        _batchFilesDialog.FilesSelected += paths =>
        {
            BatchImportFiles(paths);
            RefreshAssetManager();
        };
        AddChild(_batchFilesDialog);
        _batchFolderDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenDir,
            Access = FileDialog.AccessEnum.Filesystem,
        };
        _batchFolderDialog.DirSelected += folder =>
        {
            BatchImportFolder(folder);
            RefreshAssetManager();
        };
        AddChild(_batchFolderDialog);
        _relinkDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = new[] { "*.glb,*.gltf,*.obj ; Model file (new location)" },
        };
        _relinkDialog.FileSelected += path =>
        {
            var def = ManagerSelectedDef();
            if (def == null) return;
            PushUndo();
            if (!RelinkAsset(def, path)) _undo.RemoveAt(_undo.Count - 1);
            RefreshAssetManager();
        };
        AddChild(_relinkDialog);
    }

    void ToggleAssetManager(bool? force = null)
    {
        if (_assetManagerPanel == null) return;
        _assetManagerPanel.Visible = force ?? !_assetManagerPanel.Visible;
        if (_assetManagerPanel.Visible)
        {
            RefreshAssetManager();
            ShowAssetManagerMissing();
        }
        SetStatus(_assetManagerPanel.Visible
            ? "Asset Manager open - missing/duplicate scan, batch import/replace, relink, dependencies."
            : "Asset Manager closed.");
    }

    void RefreshAssetManager()
    {
        if (_managerList == null) return;
        int keep = _managerList.GetSelectedItems().FirstOrDefault(-1);
        _managerList.Clear();
        foreach (var d in _assetDefs)
        {
            string state = AssetVersionState(d);
            string tag = state switch
            {
                "missing" => "  [MISSING]",
                "changed" => "  [CHANGED on disk]",
                "unstamped" => "  [no hash]",
                _ => "",
            };
            int placedCount = _placedAssets.Count(p => p.DefName == d.Name);
            _managerList.AddItem($"{d.Name}  [{d.Format}]  x{placedCount}{tag}");
        }
        if (keep >= 0 && keep < _assetDefs.Count) _managerList.Select(keep);
        else if (_assetList != null && _assetList.GetSelectedItems().Length > 0)
            _managerList.Select(_assetList.GetSelectedItems()[0]);
        _replaceTargetOpt.Clear();
        foreach (var d in _assetDefs) _replaceTargetOpt.AddItem(d.Name);
        var (missingDefs, missingPlaced) = ScanMissingAssets();
        int changed = _assetDefs.Count(d => AssetVersionState(d) == "changed");
        _managerSummary.Text =
            $"Library {_assetDefs.Count} assets, {_placedAssets.Count} placed. " +
            $"Missing files: {missingDefs.Count} def(s), {missingPlaced.Count} placement(s). " +
            $"Changed on disk: {changed}.";
    }

    void ShowAssetManagerMissing()
    {
        RefreshAssetManager();
        var (defs, placed) = ScanMissingAssets();
        var lines = new List<string> { "MISSING ASSET SCAN", "" };
        if (defs.Count == 0 && placed.Count == 0)
            lines.Add("✓ Kono missing asset nai - sob file library-te ache.");
        foreach (var d in defs)
            lines.Add($"[MISSING FILE] {d.Name} -> {d.RelPath} " +
                      $"({_placedAssets.Count(p => p.DefName == d.Name)} placement) - Relink koro ba file ferot ano.");
        foreach (var p in placed)
            lines.Add($"[MISSING PLACED] {p.DefName} at ({p.Pos.X:0}, {p.Pos.Z:0}) - magenta placeholder box dekhabe.");
        var changed = _assetDefs.Where(d => AssetVersionState(d) == "changed").ToList();
        if (changed.Count > 0)
        {
            lines.Add("");
            lines.Add("CHANGED ON DISK (hash mismatch - file edit/replace hoyeche):");
            foreach (var d in changed)
                lines.Add($"[CHANGED] {d.Name} ({d.RelPath}) recorded {d.FileModifiedUtc}, size {d.FileSize}B. " +
                          "Thik thakle Record Hashes chap dao.");
        }
        _managerReport.Text = string.Join("\n", lines);
    }

    void ShowAssetManagerDuplicates()
    {
        RefreshAssetManager();
        var groups = DuplicateAssetGroups();
        var lines = new List<string> { "DUPLICATE SCAN (SHA256 / name+size)", "" };
        if (groups.Count == 0) lines.Add("✓ Duplicate nai - sob file alada.");
        else lines.AddRange(groups.Select(g => "• " + g));
        _managerReport.Text = string.Join("\n", lines);
        SetStatus($"Duplicate scan: {groups.Count} group(s) pawa geche.");
    }

    void ShowAssetManagerDeps()
    {
        var def = ManagerSelectedDef();
        if (def == null || _managerReport == null) return;
        var deps = AssetDependencies(def);
        var lines = new List<string>
        {
            $"DEPENDENCIES: {def.Name} [{def.Format}] {def.RelPath}",
            $"Version: {AssetVersionState(def)}" +
            (string.IsNullOrEmpty(def.FileHash) ? ""
                : $"  hash {def.FileHash[..Math.Min(16, def.FileHash.Length)]}...  modified {def.FileModifiedUtc}  {def.FileSize}B"),
            $"LOD: 1={def.Lod1Name} @{def.Lod1Dist:0}m  2={def.Lod2Name} @{def.Lod2Dist:0}m" +
            $"   Pivot: ({def.PivotOffset.X:0.00}, {def.PivotOffset.Y:0.00}, {def.PivotOffset.Z:0.00})" +
            $"   Material slots: {def.MaterialSlots.Count}",
            "",
        };
        foreach (var (rel, exists, kind) in deps)
            lines.Add($"{(exists ? "✓" : "✗ MISSING")} {rel}  ({kind})");
        _managerReport.Text = string.Join("\n", lines);
    }

    // ------------------------------------------------------------ configure pro UI
    Panel _configureProPanel;
    Label _configureProTitle, _configureProInfo;
    OptionButton _lod1Opt, _lod2Opt;
    SpinBox _lod1DistSpin, _lod2DistSpin;
    readonly SpinBox[] _pivotSpins = new SpinBox[3];
    ItemList _slotList;
    ColorPickerButton _slotTintBtn;
    CheckBox _collisionCheck;
    FileDialog _slotTextureDialog;

    void BuildConfigureProUi(Control root)
    {
        _configureProPanel = MakePanel(new Rect2(420, 84, 760, 700));
        _configureProPanel.Visible = false;
        root.AddChild(_configureProPanel);
        _configureProTitle = MakeLabel("CONFIGURE PRO", new Vector2(16, 12), _configureProPanel, 16);
        MakeButton("Close", new Vector2(676, 10), _configureProPanel,
            () => _configureProPanel.Visible = false);
        _configureProInfo = MakeLabel("", new Vector2(16, 40), _configureProPanel, 12);
        _configureProInfo.Size = new Vector2(728, 32);
        _configureProInfo.AutowrapMode = TextServer.AutowrapMode.WordSmart;

        MakeHeader("LOD (camera distance swap on placements)", new Vector2(16, 80), _configureProPanel);
        MakeLabel("LOD1 asset:", new Vector2(16, 112), _configureProPanel);
        _lod1Opt = new OptionButton { Position = new Vector2(120, 108), Size = new Vector2(220, 30) };
        _configureProPanel.AddChild(_lod1Opt);
        MakeLabel("from (m):", new Vector2(356, 112), _configureProPanel);
        _lod1DistSpin = new SpinBox { MinValue = 10, MaxValue = 5000, Step = 10, Value = 120,
            Position = new Vector2(440, 108), Size = new Vector2(100, 28) };
        _configureProPanel.AddChild(_lod1DistSpin);
        MakeLabel("LOD2 asset:", new Vector2(16, 148), _configureProPanel);
        _lod2Opt = new OptionButton { Position = new Vector2(120, 144), Size = new Vector2(220, 30) };
        _configureProPanel.AddChild(_lod2Opt);
        MakeLabel("from (m):", new Vector2(356, 148), _configureProPanel);
        _lod2DistSpin = new SpinBox { MinValue = 20, MaxValue = 8000, Step = 10, Value = 300,
            Position = new Vector2(440, 144), Size = new Vector2(100, 28) };
        _configureProPanel.AddChild(_lod2DistSpin);
        MakeButton("Apply LOD", new Vector2(560, 124), _configureProPanel, () =>
        {
            var def = SelectedDef();
            if (def == null) { SetStatus("Age asset select koro."); return; }
            PushUndo();
            def.Lod1Name = _lod1Opt.Selected <= 0 ? "" : _lod1Opt.GetItemText(_lod1Opt.Selected);
            def.Lod2Name = _lod2Opt.Selected <= 0 ? "" : _lod2Opt.GetItemText(_lod2Opt.Selected);
            def.Lod1Dist = (float)_lod1DistSpin.Value;
            def.Lod2Dist = Math.Max(def.Lod1Dist + 10f, (float)_lod2DistSpin.Value);
            RebuildAllPlacementsOf(def);
            RefreshConfigurePro();
            MarkDirty();
            SetStatus($"{def.Name} LOD: 1={def.Lod1Name} @{def.Lod1Dist:0}m, 2={def.Lod2Name} @{def.Lod2Dist:0}m (camera dur hole swap, Ctrl+Z undo).");
        });

        MakeHeader("PIVOT / ORIGIN OFFSET", new Vector2(16, 196), _configureProPanel);
        string[] axes = { "X", "Y", "Z" };
        for (int i = 0; i < 3; i++)
        {
            MakeLabel(axes[i] + ":", new Vector2(16 + i * 150, 228), _configureProPanel);
            _pivotSpins[i] = new SpinBox { MinValue = -500, MaxValue = 500, Step = 0.05,
                Position = new Vector2(44 + i * 150, 224), Size = new Vector2(110, 28) };
            _configureProPanel.AddChild(_pivotSpins[i]);
        }
        MakeButton("Apply Pivot", new Vector2(16, 262), _configureProPanel, () =>
        {
            var def = SelectedDef();
            if (def != null) SetAssetPivot(def, ReadSpins(_pivotSpins), "offset");
        });
        MakeButton("Origin = Center", new Vector2(150, 262), _configureProPanel, () =>
        {
            var def = SelectedDef();
            if (def == null) return;
            ComputeAssetStats(def);
            SetAssetPivot(def, def.BoundsMin + def.BoundsSize / 2f, "center");
        });
        MakeButton("Origin = Base (ground)", new Vector2(310, 262), _configureProPanel, () =>
        {
            var def = SelectedDef();
            if (def == null) return;
            ComputeAssetStats(def);
            SetAssetPivot(def, new Vector3(
                def.BoundsMin.X + def.BoundsSize.X / 2f,
                def.BoundsMin.Y,
                def.BoundsMin.Z + def.BoundsSize.Z / 2f), "base");
        });
        MakeButton("Reset Pivot (0,0,0)", new Vector2(520, 262), _configureProPanel, () =>
        {
            var def = SelectedDef();
            if (def != null) SetAssetPivot(def, Vector3.Zero, "reset");
        });

        _collisionCheck = new CheckBox
        {
            Text = "Collision preview (AABB wire box, preview + placed)",
            Position = new Vector2(16, 306),
        };
        _collisionCheck.Toggled += on => SetAssetCollisionPreview(on);
        _configureProPanel.AddChild(_collisionCheck);

        MakeHeader("MATERIAL SLOTS (per-surface texture / tint)", new Vector2(16, 344), _configureProPanel);
        _slotList = new ItemList { Position = new Vector2(16, 372), Size = new Vector2(728, 170) };
        _configureProPanel.AddChild(_slotList);
        MakeButton("Set Slot Texture...", new Vector2(16, 554), _configureProPanel, () =>
        {
            if (SelectedSlotIndex() < 0) { SetStatus("Age surface select koro."); return; }
            _slotTextureDialog.PopupCentered(new Vector2I(860, 540));
        });
        MakeLabel("Slot tint:", new Vector2(206, 560), _configureProPanel);
        _slotTintBtn = new ColorPickerButton
        {
            Position = new Vector2(282, 554), Size = new Vector2(70, 32),
            Color = Colors.White, EditAlpha = false,
        };
        _slotTintBtn.ColorChanged += c =>
        {
            var def = SelectedDef();
            int idx = SelectedSlotIndex();
            if (def == null || idx < 0) return;
            PushUndo();
            GetOrCreateSlot(def, idx).TintHex = TintHex(c);
            RebuildAllPlacementsOf(def);
            RefreshConfigurePro();
            MarkDirty();
            SetStatus($"{def.Name} surface {idx} tint {TintHex(c)} (Ctrl+Z undo).");
        };
        _configureProPanel.AddChild(_slotTintBtn);
        MakeButton("Reset Slot", new Vector2(372, 554), _configureProPanel, () =>
        {
            var def = SelectedDef();
            int idx = SelectedSlotIndex();
            if (def == null || idx < 0) return;
            PushUndo();
            def.MaterialSlots.RemoveAll(s => s.Index == idx);
            RebuildAllPlacementsOf(def);
            RefreshConfigurePro();
            MarkDirty();
            SetStatus($"{def.Name} surface {idx} slot reset.");
        });
        MakeButton("Record File Hash", new Vector2(492, 554), _configureProPanel, () =>
        {
            var def = SelectedDef();
            if (def == null) return;
            StampAssetVersion(def);
            RefreshConfigurePro();
            MarkDirty();
            SetStatus($"{def.Name} hash recorded ({def.FileModifiedUtc}). File change hole manager-e CHANGED dekhabe.");
        });
        var hint = MakeLabel(
            "LOD swap camera distance diye hoy (placed instance-e). Pivot change sob placement-e lage. Slot texture/tint global texture-er upor win kore.",
            new Vector2(16, 606), _configureProPanel, 12);
        hint.AddThemeColorOverride("font_color", UiMuted);
        hint.Size = new Vector2(728, 40);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;

        _slotTextureDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = new[] { "*.png,*.jpg,*.jpeg,*.webp,*.bmp ; Slot texture image" },
        };
        _slotTextureDialog.FileSelected += path =>
        {
            var def = SelectedDef();
            int idx = SelectedSlotIndex();
            if (def == null || idx < 0) return;
            PushUndo();
            string rel = ImportUserTexture(path);
            GetOrCreateSlot(def, idx).TexturePath = rel;
            RebuildAllPlacementsOf(def);
            RefreshConfigurePro();
            MarkDirty();
            SetStatus($"{def.Name} surface {idx} texture = {rel} (Ctrl+Z undo).");
        };
        AddChild(_slotTextureDialog);
    }

    int SelectedSlotIndex()
    {
        var sel = _slotList?.GetSelectedItems();
        return sel is { Length: > 0 } ? sel[0] : -1;
    }

    void ToggleConfigurePro(bool? force = null)
    {
        if (_configureProPanel == null) return;
        _configureProPanel.Visible = force ?? !_configureProPanel.Visible;
        if (_configureProPanel.Visible) RefreshConfigurePro();
    }

    void RefreshConfigurePro()
    {
        if (_configureProPanel == null || !_configureProPanel.Visible) return;
        var def = SelectedDef();
        _configureProTitle.Text = def == null
            ? "CONFIGURE PRO - asset select koro"
            : $"CONFIGURE PRO - {def.Name}";
        if (def == null) { _configureProInfo.Text = ""; return; }
        var deps = AssetDependencies(def);
        _configureProInfo.Text =
            $"{def.RelPath} [{def.Format}]  version: {AssetVersionState(def)}" +
            (string.IsNullOrEmpty(def.FileHash) ? ""
                : $"  hash {def.FileHash[..Math.Min(12, def.FileHash.Length)]}... {def.FileModifiedUtc}") +
            $"\nDependencies: {deps.Count(d => d.Exists)}/{deps.Count} present" +
            (deps.Any(d => !d.Exists)
                ? "  MISSING: " + string.Join(", ", deps.Where(d => !d.Exists).Select(d => d.Rel))
                : "");
        void FillLod(OptionButton opt, string current)
        {
            opt.Clear();
            opt.AddItem("(none)");
            foreach (var d in _assetDefs) opt.AddItem(d.Name);
            opt.Selected = 0;
            for (int i = 1; i < opt.ItemCount; i++)
                if (opt.GetItemText(i) == current) opt.Selected = i;
        }
        FillLod(_lod1Opt, def.Lod1Name);
        FillLod(_lod2Opt, def.Lod2Name);
        _lod1DistSpin.Value = def.Lod1Dist;
        _lod2DistSpin.Value = def.Lod2Dist;
        WriteSpins(_pivotSpins, def.PivotOffset);
        _collisionCheck.SetPressedNoSignal(_assetCollisionPreview);
        int keepSlot = SelectedSlotIndex();
        _slotList.Clear();
        foreach (var line in AssetSurfaceList(def)) _slotList.AddItem(line);
        if (keepSlot >= 0 && keepSlot < _slotList.ItemCount)
            _slotList.Select(keepSlot);
    }

    // Screenshot/demo hook: --show-asset-manager opens the manager with
    // a missing + duplicate + changed report visible.
    void ShowAssetManagerDemo()
    {
        StampAllAssetVersions();
        // Demo-only problems so the report is meaningful in the shot:
        var ghost = new AssetDef
        {
            Name = "bd_ghost_house", Category = "Building",
            RelPath = "bd_ghost_house.glb", Format = "GLB", Scale = 1f,
        };
        _assetDefs.Add(ghost);
        PlaceAsset(ghost, new Vector3(14, 0, 26), 15f, 1f);
        var cone = _assetDefs.FirstOrDefault(d => d.Name == "bd_cone");
        if (cone != null)
        {
            string dupPath = Path.Combine(AssetsDir(), "bd_cone_copy.glb");
            File.Copy(AssetFullPath(cone), dupPath, true);
            _assetDefs.Add(new AssetDef
            {
                Name = "bd_cone_copy", Category = "Roadside",
                RelPath = "bd_cone_copy.glb", Format = "GLB", Scale = 1f,
            });
        }
        var shop = _assetDefs.FirstOrDefault(d => d.Name == "bd_shop");
        if (shop != null) shop.FileHash = new string('0', 64); // demo CHANGED
        RefreshAssetList();
        ToggleAssetManager(true);
        ShowAssetManagerMissing();
        var groups = DuplicateAssetGroups();
        _managerReport.Text += "\n\nDUPLICATES:\n" +
            (groups.Count == 0 ? "none" : string.Join("\n", groups.Select(g => "• " + g)));
        _camTarget = new Vector3(10, 0, 16);
        _camDist = 85f;
        UpdateCamera();
        UpdateStreaming(true);
        SetStatus("Asset Manager: missing file + placeholder placement, duplicate SHA256, changed-on-disk warning.");
    }
}
