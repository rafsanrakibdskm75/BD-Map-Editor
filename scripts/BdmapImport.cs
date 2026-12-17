using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

// File > Import .bdmap (Md, 2026-12-17: "import bdmap missing on file").
// The File menu only had Open/Load, so there was no visible way to bring
// an existing .bdmap in. This adds:
//   * File > Import .bdmap...            (replace current map)
//   * File > Import Map (merge into current)...
//        offset (auto-east or manual X/Z) + rename-conflicts option
//   * drag-and-drop a .bdmap onto the window (replace / merge / cancel,
//     with an unsaved-changes warning when the map is dirty)
// Packed .bdmap and old plain-JSON .bdmap both work (ReadBdmapOrJson);
// invalid files / checksum mismatch show an error dialog and leave the
// current map untouched. Imported files join Recent Maps.
public partial class Main
{
    FileDialog _importBdmapDialog, _importMergeDialog;
    bool _bdmapDropConnected;
    string _pendingMergePath = "";

    void BuildBdmapImportUi(Control root)
    {
        _importBdmapDialog = new FileDialog
        {
            Title = "Import .bdmap (replace current map)",
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            UseNativeDialog = true, // local disk: Windows file picker
            Filters = new[]
            {
                "*.bdmap ; BD Map (packed or plain JSON)",
                "*.json ; Map JSON (old plain format)"
            }
        };
        _importBdmapDialog.FileSelected += path =>
        {
            if (_dirty) ConfirmImportReplace(path);
            else ImportBdmapFile(path);
        };
        AddChild(_importBdmapDialog);

        _importMergeDialog = new FileDialog
        {
            Title = "Import Map (merge into current)",
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            UseNativeDialog = true, // local disk: Windows file picker
            Filters = new[]
            {
                "*.bdmap ; BD Map (packed or plain JSON)",
                "*.json ; Map JSON (old plain format)"
            }
        };
        _importMergeDialog.FileSelected += ShowMergeOptions;
        AddChild(_importMergeDialog);

        // Drag-and-drop .bdmap onto the editor window.
        GetWindow().FilesDropped += OnBdmapFilesDropped;
        _bdmapDropConnected = true;
    }

    // One-shot dialogs must not leak a node per import attempt.
    static void FreeOnClose(Window dlg)
    {
        dlg.CloseRequested += () => dlg.QueueFree();
        if (dlg is ConfirmationDialog cd)
        {
            cd.Canceled += () => cd.QueueFree();
            cd.Confirmed += () => cd.CallDeferred("queue_free");
            cd.CustomAction += _ => cd.CallDeferred("queue_free");
        }
        else if (dlg is AcceptDialog ad)
            ad.Confirmed += () => ad.CallDeferred("queue_free");
    }

    void ShowImportBdmapDialog() =>
        _importBdmapDialog?.PopupCentered(new Vector2I(860, 540));

    void ShowImportMergeDialog() =>
        _importMergeDialog?.PopupCentered(new Vector2I(860, 540));

    // Screenshot hook: --show-file-menu opens the File menu so the
    // Import items are visible in the capture.
    void ShowFileMenuDemo()
    {
        if (_topMenus.TryGetValue("File", out var popup))
            popup.Popup(new Rect2I(44, 38, 340, 0));
        SetStatus("File menu: Import .bdmap / Import Map (merge into current).");
    }

    void OnBdmapFilesDropped(string[] files)
    {
        var maps = (files ?? Array.Empty<string>())
            .Where(f => f.EndsWith(".bdmap", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (maps.Count == 0)
        {
            SetStatus("Drop kora file .bdmap na - import hoilo na.");
            return;
        }
        if (maps.Count > 1)
            SetStatus($"{maps.Count}ta .bdmap drop hoiche - prothomta nicchi: " +
                      Path.GetFileName(maps[0]));
        ConfirmImportReplace(maps[0], dropped: true);
    }

    // Replace-vs-merge choice. Shown on drop always, and from the
    // Import dialog when there are unsaved changes.
    void ConfirmImportReplace(string path, bool dropped = false)
    {
        var dlg = new ConfirmationDialog
        {
            Title = "Import .bdmap",
            DialogText =
                Path.GetFileName(path) + "\n\n" +
                (_dirty
                    ? "Current map-e UNSAVED change ache (*).\n" +
                      "Import (replace) korle segulo hariye jabe " +
                      "(Undo diye ferot ana jabe).\n\n"
                    : "") +
                "Import = current map replace hobe.\n" +
                "Merge = current map-er pashe jog hobe (offset + rename).",
            OkButtonText = "Import (replace)",
            CancelButtonText = "Cancel"
        };
        dlg.Theme = _uiTheme;
        dlg.AddButton("Merge into current", false, "merge");
        AddChild(dlg);
        FreeOnClose(dlg);
        dlg.Confirmed += () => ImportBdmapFile(path);
        dlg.CustomAction += action =>
        {
            if (action == "merge") { dlg.Hide(); ShowMergeOptions(path); }
        };
        dlg.PopupCentered(new Vector2I(560, 300));
    }

    void ShowMergeOptions(string path)
    {
        _pendingMergePath = path;
        var dlg = new ConfirmationDialog
        {
            Title = "Import Map (merge into current)",
            OkButtonText = "Merge",
            CancelButtonText = "Cancel"
        };
        dlg.Theme = _uiTheme;
        var vb = new VBoxContainer();
        vb.AddThemeConstantOverride("separation", 8);
        vb.AddChild(new Label
        {
            Text = Path.GetFileName(path) +
                   "\nCurrent map-er sathe merge hobe. Current file path " +
                   "bodlabe na;\nmerge-er por Save Map diye save kore nio."
        });
        var autoOffset = new CheckBox
        {
            Text = "Auto offset: current map-er purbe (east) 50m gap diye boshao",
            ButtonPressed = true
        };
        vb.AddChild(autoOffset);
        SpinBox OffsetRow(string label)
        {
            var hb = new HBoxContainer();
            hb.AddChild(new Label
            {
                Text = label, CustomMinimumSize = new Vector2(150, 0)
            });
            var sp = new SpinBox
            {
                MinValue = -100000, MaxValue = 100000, Step = 10,
                Value = 0, Editable = false,
                CustomMinimumSize = new Vector2(180, 0)
            };
            hb.AddChild(sp);
            vb.AddChild(hb);
            return sp;
        }
        var offsetX = OffsetRow("Manual offset X (m)");
        var offsetZ = OffsetRow("Manual offset Z (m)");
        autoOffset.Toggled += on =>
        {
            offsetX.Editable = !on;
            offsetZ.Editable = !on;
        };
        var rename = new CheckBox
        {
            Text = "Rename conflicts (ek name thakle _imp jog hobe)",
            ButtonPressed = true
        };
        vb.AddChild(rename);
        dlg.AddChild(vb);
        AddChild(dlg);
        FreeOnClose(dlg);
        dlg.Confirmed += () => MergeBdmapFile(
            _pendingMergePath,
            autoOffset.ButtonPressed
                ? (Vector2?)null
                : new Vector2((float)offsetX.Value, (float)offsetZ.Value),
            rename.ButtonPressed);
        dlg.PopupCentered(new Vector2I(600, 380));
    }

    void ShowImportError(string path, string message)
    {
        SetStatus("Import FAILED: " + message);
        Log($"Import failed {path}: {message}");
        var dlg = new AcceptDialog
        {
            Title = "Import .bdmap failed",
            DialogText =
                Path.GetFileName(path) + " import hoilo na.\n\n" + message +
                "\n\nCurrent map untouched ache.",
            OkButtonText = "OK"
        };
        dlg.Theme = _uiTheme;
        AddChild(dlg);
        FreeOnClose(dlg);
        dlg.PopupCentered(new Vector2I(560, 280));
    }

    // ------------------------------------------------------------ core
    static void NormalizeDto(MapDto dto)
    {
        dto.Objects ??= new(); dto.Roads ??= new(); dto.Patches ??= new();
        dto.Prefabs ??= new(); dto.AssetDefs ??= new();
        dto.PlacedAssets ??= new(); dto.Signs ??= new();
        dto.Triggers ??= new(); dto.Waters ??= new();
        dto.Crossings ??= new(); dto.Terrains ??= new();
        dto.VegAreas ??= new(); dto.Connections ??= new();
        dto.Objects.RemoveAll(x => x == null);
        dto.Roads.RemoveAll(x => x == null);
        dto.Patches.RemoveAll(x => x == null);
        dto.Prefabs.RemoveAll(x => x == null);
        dto.AssetDefs.RemoveAll(x => x == null);
        dto.PlacedAssets.RemoveAll(x => x == null);
        dto.Signs.RemoveAll(x => x == null);
        dto.Triggers.RemoveAll(x => x == null);
        dto.Waters.RemoveAll(x => x == null);
        dto.Crossings.RemoveAll(x => x == null);
        dto.Terrains.RemoveAll(x => x == null);
        dto.VegAreas.RemoveAll(x => x == null);
        dto.Connections.RemoveAll(x => x == null);
        foreach (var r in dto.Roads)
        {
            r.Nodes ??= new();
            r.Nodes.RemoveAll(n => n == null || n.Length < 3);
            r.Markings ??= new();
            r.Markings.RemoveAll(m => m == null);
            r.Roadside ??= new();
            r.Roadside.RemoveAll(e => e == null);
        }
        foreach (var c in dto.Connections)
        {
            c.Arms ??= new();
            c.Arms.RemoveAll(a => a == null);
        }
    }

    // Read + validate a .bdmap (packed or plain) WITHOUT touching the
    // current map. Checksum / format errors come from ReadBdmapOrJson.
    bool TryReadImportedDto(string path, out MapDto dto, out string error)
    {
        dto = null; error = "";
        try
        {
            if (!File.Exists(path))
                throw new FileNotFoundException("File pawa gelo na: " + path);
            string json = ReadBdmapOrJson(path);
            dto = JsonSerializer.Deserialize<MapDto>(json)
                ?? throw new InvalidDataException(
                    "Invalid .bdmap: map data faka / pora gelo na.");
            if (dto.Version > 2)
                throw new InvalidDataException(
                    $"Map data version {dto.Version} ei editor-er cheye notun. " +
                    "BD Map Editor update koro.");
            NormalizeDto(dto);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            dto = null;
            return false;
        }
    }

    static string DtoCounts(MapDto d) =>
        $"roads={d.Roads.Count} prefabs={d.Prefabs.Count} " +
        $"objects={d.Objects.Count} placed={d.PlacedAssets.Count} " +
        $"signs={d.Signs.Count} connections={d.Connections.Count}";

    // Import = replace current map with the .bdmap file.
    bool ImportBdmapFile(string path, bool showError = true)
    {
        if (!TryReadImportedDto(path, out var dto, out string error))
        {
            if (showError) ShowImportError(path, error);
            else SetStatus("Import FAILED: " + error);
            return false;
        }
        string before = Snapshot();
        bool wasDirty = _dirty;
        string prevPath = _currentMapPath;
        int undoBefore = _undo.Count;
        try
        {
            PushUndo();
            Restore(JsonSerializer.Serialize(dto));
            MarkClean(path); // current path + Recent + dirty off
            SetStatus($"Imported .bdmap: {Path.GetFileName(path)} " +
                      $"({DtoCounts(dto)})");
            Log("Imported .bdmap " + path);
            return true;
        }
        catch (Exception ex)
        {
            try { Restore(before); } catch { /* keep editor alive */ }
            while (_undo.Count > undoBefore) _undo.RemoveAt(_undo.Count - 1);
            _dirty = wasDirty; _currentMapPath = prevPath; UpdateTitle();
            if (showError) ShowImportError(path, ex.Message);
            else SetStatus("Import FAILED: " + ex.Message);
            return false;
        }
    }

    static IEnumerable<float[]> DtoPositions(MapDto d)
    {
        foreach (var o in d.Objects) if (o.Pos?.Length >= 3) yield return o.Pos;
        foreach (var r in d.Roads)
            foreach (var n in r.Nodes ?? new List<float[]>())
                if (n?.Length >= 3) yield return n;
        foreach (var p in d.Patches) if (p.Center?.Length >= 3) yield return p.Center;
        foreach (var p in d.Prefabs) if (p.Center?.Length >= 3) yield return p.Center;
        foreach (var p in d.PlacedAssets) if (p.Pos?.Length >= 3) yield return p.Pos;
        foreach (var s in d.Signs) if (s.Pos?.Length >= 3) yield return s.Pos;
        foreach (var t in d.Triggers) if (t.Pos?.Length >= 3) yield return t.Pos;
        foreach (var w in d.Waters) if (w.Pos?.Length >= 3) yield return w.Pos;
        foreach (var c in d.Crossings) if (c.Pos?.Length >= 3) yield return c.Pos;
        foreach (var t in d.Terrains) if (t.Center?.Length >= 3) yield return t.Center;
        foreach (var v in d.VegAreas) if (v.Center?.Length >= 3) yield return v.Center;
    }

    static bool DtoBounds(MapDto d, out float minX, out float maxX,
        out float minZ, out float maxZ)
    {
        minX = maxX = minZ = maxZ = 0;
        bool any = false;
        foreach (var p in DtoPositions(d))
        {
            if (!any) { minX = maxX = p[0]; minZ = maxZ = p[2]; any = true; }
            else
            {
                minX = Mathf.Min(minX, p[0]); maxX = Mathf.Max(maxX, p[0]);
                minZ = Mathf.Min(minZ, p[2]); maxZ = Mathf.Max(maxZ, p[2]);
            }
        }
        return any;
    }

    static void OffsetDto(MapDto d, float dx, float dz)
    {
        if (dx == 0 && dz == 0) return;
        foreach (var p in DtoPositions(d)) { p[0] += dx; p[2] += dz; }
    }

    static string UniqueImportName(string name, HashSet<string> used,
        string fallback)
    {
        if (string.IsNullOrWhiteSpace(name)) name = fallback;
        if (used.Add(name)) return name;
        for (int i = 1; ; i++)
        {
            string candidate = i == 1 ? name + "_imp" : $"{name}_imp{i}";
            if (used.Add(candidate)) return candidate;
        }
    }

    // Merge = append the .bdmap into the current map with an offset,
    // renaming name/id conflicts so references stay unambiguous.
    // offset null = auto (east of current map, 50m gap).
    bool MergeBdmapFile(string path, Vector2? offset = null,
        bool renameConflicts = true, bool showError = true)
    {
        if (!TryReadImportedDto(path, out var imp, out string error))
        {
            if (showError) ShowImportError(path, error);
            else SetStatus("Import merge FAILED: " + error);
            return false;
        }
        string before = Snapshot();
        bool wasDirty = _dirty;
        string prevPath = _currentMapPath;
        int undoBefore = _undo.Count;
        try
        {
            var cur = JsonSerializer.Deserialize<MapDto>(before);
            NormalizeDto(cur);

            Vector2 off = offset ?? Vector2.Zero;
            if (offset == null &&
                DtoBounds(cur, out _, out float curMaxX,
                    out float curMinZ, out float curMaxZ) &&
                DtoBounds(imp, out float impMinX, out _,
                    out float impMinZ, out float impMaxZ))
            {
                off = new Vector2(
                    curMaxX + 50f - impMinX,
                    ((curMinZ + curMaxZ) - (impMinZ + impMaxZ)) / 2f);
            }
            OffsetDto(imp, off.X, off.Y);

            // ---- asset defs: dedupe same name+file, rename conflicts
            var defByName = new Dictionary<string, AssetDefDto>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var d in cur.AssetDefs)
                if (!string.IsNullOrEmpty(d.Name)) defByName[d.Name] = d;
            var usedDefNames = new HashSet<string>(
                defByName.Keys, StringComparer.OrdinalIgnoreCase);
            var defMap = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
            var defsToAdd = new List<AssetDefDto>();
            foreach (var d in imp.AssetDefs)
            {
                string old = d.Name ?? "";
                if (defByName.TryGetValue(old, out var existing) &&
                    string.Equals(existing.RelPath ?? "", d.RelPath ?? "",
                        StringComparison.OrdinalIgnoreCase))
                {
                    defMap[old] = existing.Name; // same model: reuse
                    continue;
                }
                string renamed = renameConflicts || defByName.ContainsKey(old)
                    ? UniqueImportName(old, usedDefNames, "imported_model")
                    : old;
                if (string.IsNullOrEmpty(renamed))
                    renamed = UniqueImportName(old, usedDefNames,
                        "imported_model");
                d.Name = renamed;
                if (!defMap.ContainsKey(old)) defMap[old] = renamed;
                defByName[renamed] = d;
                defsToAdd.Add(d);
            }
            foreach (var d in defsToAdd)
            {
                if (!string.IsNullOrEmpty(d.Lod1Name) &&
                    defMap.TryGetValue(d.Lod1Name, out string lod1))
                    d.Lod1Name = lod1;
                if (!string.IsNullOrEmpty(d.Lod2Name) &&
                    defMap.TryGetValue(d.Lod2Name, out string lod2))
                    d.Lod2Name = lod2;
            }
            foreach (var p in imp.PlacedAssets)
                if (!string.IsNullOrEmpty(p.DefName) &&
                    defMap.TryGetValue(p.DefName, out string defName))
                    p.DefName = defName;

            // ---- roads: unique names, references remapped
            var usedRoadNames = new HashSet<string>(
                cur.Roads.Select(r => r.Name ?? ""),
                StringComparer.OrdinalIgnoreCase);
            var roadMap = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var r in imp.Roads)
            {
                string old = r.Name ?? "";
                r.Name = UniqueImportName(old, usedRoadNames,
                    "ImportedRoad");
                if (!roadMap.ContainsKey(old)) roadMap[old] = r.Name;
                if (!string.IsNullOrEmpty(r.SideObjectName) &&
                    defMap.TryGetValue(r.SideObjectName, out string side))
                    r.SideObjectName = side;
            }
            string RemapRoad(string name) =>
                !string.IsNullOrEmpty(name) &&
                roadMap.TryGetValue(name, out string mapped) ? mapped : name;
            foreach (var c in imp.Connections)
            {
                c.MainRoad = RemapRoad(c.MainRoad);
                c.ConnectingRoad = RemapRoad(c.ConnectingRoad);
                c.FromRoad = RemapRoad(c.FromRoad);
                c.ToRoad = RemapRoad(c.ToRoad);
                foreach (var arm in c.Arms) arm.Road = RemapRoad(arm.Road);
            }

            // ---- other named items
            if (renameConflicts)
            {
                void RenameAll<T>(List<T> curList, List<T> impList,
                    Func<T, string> get, Action<T, string> set,
                    string fallback)
                {
                    var used = new HashSet<string>(
                        curList.Select(x => get(x) ?? ""),
                        StringComparer.OrdinalIgnoreCase);
                    foreach (var item in impList)
                        set(item, UniqueImportName(get(item), used, fallback));
                }
                RenameAll(cur.Objects, imp.Objects,
                    o => o.Name, (o, n) => o.Name = n, "ImportedObject");
                RenameAll(cur.Patches, imp.Patches,
                    p => p.Name, (p, n) => p.Name = n, "ImportedPatch");
                RenameAll(cur.Prefabs, imp.Prefabs,
                    p => p.Name, (p, n) => p.Name = n, "ImportedPrefab");
                RenameAll(cur.Terrains, imp.Terrains,
                    t => t.Name, (t, n) => t.Name = n, "ImportedTerrain");
                RenameAll(cur.Triggers, imp.Triggers,
                    t => t.Name, (t, n) => t.Name = n, "ImportedTrigger");
                RenameAll(cur.Waters, imp.Waters,
                    w => w.Name, (w, n) => w.Name = n, "ImportedWater");
            }

            // ---- group ids: keep imported groups separate on conflict
            if (renameConflicts)
            {
                var curGroups = new HashSet<string>(
                    AllGroupIds(cur), StringComparer.OrdinalIgnoreCase);
                var impGroups = AllGroupIds(imp).Distinct(
                    StringComparer.OrdinalIgnoreCase).ToList();
                if (impGroups.Any(g => curGroups.Contains(g)))
                {
                    var used = new HashSet<string>(curGroups,
                        StringComparer.OrdinalIgnoreCase);
                    var groupMap = impGroups.ToDictionary(
                        g => g,
                        g => UniqueImportName(g, used, "imported_group"),
                        StringComparer.OrdinalIgnoreCase);
                    RemapGroupIds(imp, groupMap);
                }
            }

            // ---- ids: connections / markings / roadside / veg areas
            var usedIds = new HashSet<string>(
                cur.Connections.Select(c => c.Id ?? "")
                    .Concat(cur.Roads.SelectMany(r =>
                        r.Markings.Select(m => m.Id ?? "")))
                    .Concat(cur.Roads.SelectMany(r =>
                        r.Roadside.Select(e => e.Id ?? "")))
                    .Concat(cur.VegAreas.Select(v => v.Id ?? "")),
                StringComparer.OrdinalIgnoreCase);
            string UniqueId(string id) =>
                !string.IsNullOrEmpty(id) && usedIds.Add(id)
                    ? id
                    : Guid.NewGuid().ToString("N")[..8];
            foreach (var c in imp.Connections) c.Id = UniqueId(c.Id);
            foreach (var r in imp.Roads)
            {
                foreach (var m in r.Markings) m.Id = UniqueId(m.Id);
                foreach (var e in r.Roadside) e.Id = UniqueId(e.Id);
            }
            foreach (var v in imp.VegAreas) v.Id = UniqueId(v.Id);

            // ---- append everything
            cur.Objects.AddRange(imp.Objects);
            cur.Roads.AddRange(imp.Roads);
            cur.Patches.AddRange(imp.Patches);
            cur.Prefabs.AddRange(imp.Prefabs);
            cur.AssetDefs.AddRange(defsToAdd);
            cur.PlacedAssets.AddRange(imp.PlacedAssets);
            cur.Signs.AddRange(imp.Signs);
            cur.Triggers.AddRange(imp.Triggers);
            cur.Waters.AddRange(imp.Waters);
            cur.Crossings.AddRange(imp.Crossings);
            cur.Terrains.AddRange(imp.Terrains);
            cur.VegAreas.AddRange(imp.VegAreas);
            cur.Connections.AddRange(imp.Connections);

            PushUndo();
            Restore(JsonSerializer.Serialize(cur));
            AddRecent(path);
            MarkDirty(); // merged map is unsaved; current path unchanged
            SetStatus($"Imported (merged) {Path.GetFileName(path)} " +
                      $"offset=({off.X:0},{off.Y:0})m - ekhon {DtoCounts(cur)}. " +
                      "Save Map diye save kore nao.");
            Log($"Imported merge {path} offset=({off.X:0},{off.Y:0})");
            return true;
        }
        catch (Exception ex)
        {
            try { Restore(before); } catch { /* keep editor alive */ }
            while (_undo.Count > undoBefore) _undo.RemoveAt(_undo.Count - 1);
            _dirty = wasDirty; _currentMapPath = prevPath; UpdateTitle();
            if (showError) ShowImportError(path, ex.Message);
            else SetStatus("Import merge FAILED: " + ex.Message);
            return false;
        }
    }

    static IEnumerable<string> AllGroupIds(MapDto d) =>
        d.Objects.Select(o => o.GroupId)
            .Concat(d.Roads.Select(r => r.GroupId))
            .Concat(d.Patches.Select(p => p.GroupId))
            .Concat(d.Prefabs.Select(p => p.GroupId))
            .Concat(d.PlacedAssets.Select(p => p.GroupId))
            .Concat(d.Signs.Select(s => s.GroupId))
            .Concat(d.Triggers.Select(t => t.GroupId))
            .Concat(d.Waters.Select(w => w.GroupId))
            .Concat(d.Crossings.Select(c => c.GroupId))
            .Concat(d.Terrains.Select(t => t.GroupId))
            .Where(g => !string.IsNullOrEmpty(g));

    static void RemapGroupIds(MapDto d, Dictionary<string, string> map)
    {
        string M(string g) =>
            !string.IsNullOrEmpty(g) && map.TryGetValue(g, out string n)
                ? n : g;
        foreach (var o in d.Objects) o.GroupId = M(o.GroupId);
        foreach (var r in d.Roads) r.GroupId = M(r.GroupId);
        foreach (var p in d.Patches) p.GroupId = M(p.GroupId);
        foreach (var p in d.Prefabs) p.GroupId = M(p.GroupId);
        foreach (var p in d.PlacedAssets) p.GroupId = M(p.GroupId);
        foreach (var s in d.Signs) s.GroupId = M(s.GroupId);
        foreach (var t in d.Triggers) t.GroupId = M(t.GroupId);
        foreach (var w in d.Waters) w.GroupId = M(w.GroupId);
        foreach (var c in d.Crossings) c.GroupId = M(c.GroupId);
        foreach (var t in d.Terrains) t.GroupId = M(t.GroupId);
    }

    // Sample map lookup for the self-test (repo maps/ beside the
    // project, project maps/, or maps/ beside the exported exe).
    // CLI: --import-test=<path> imports ONE local .bdmap in a fresh
    // process (full replace path), prints counts, quits 0/1. Used to
    // test every shipped map without cumulative in-suite memory.
    void RunImportTest(string path)
    {
        bool ok = TryReadImportedDto(path, out var dto, out string err)
                  && ImportBdmapFile(path, showError: false)
                  && _roads.Count == dto.Roads.Count
                  && _prefabs.Count == dto.Prefabs.Count
                  && _placedAssets.Count == dto.PlacedAssets.Count
                  && !_dirty;
        GD.Print(ok
            ? $"IMPORT-TEST PASS {Path.GetFileName(path)} {DtoCounts(dto)}"
            : $"IMPORT-TEST FAIL {Path.GetFileName(path)} {err}");
        StopMcpBridge(updateHud: false);
        GetTree().Quit(ok ? 0 : 1);
    }

    string FindLocalMapsDir()
    {
        string resDir = ProjectSettings.GlobalizePath("res://");
        string exeDir = Path.GetDirectoryName(OS.GetExecutablePath()) ?? "";
        foreach (string candidate in new[]
        {
            Path.Combine(resDir, "maps"),
            Path.GetFullPath(Path.Combine(resDir, "..", "maps")),
            Path.Combine(exeDir, "maps"),
        })
            if (Directory.Exists(candidate) &&
                Directory.GetFiles(candidate, "*.bdmap").Length > 0)
                return candidate;
        return "";
    }

    string FindDhakaCityMapPath()
    {
        string resDir = ProjectSettings.GlobalizePath("res://");
        string exeDir = Path.GetDirectoryName(OS.GetExecutablePath()) ?? "";
        foreach (string candidate in new[]
        {
            Path.Combine(resDir, "maps", "dhaka-city.bdmap"),
            Path.GetFullPath(Path.Combine(resDir, "..", "maps",
                "dhaka-city.bdmap")),
            Path.Combine(exeDir, "maps", "dhaka-city.bdmap"),
        })
            if (File.Exists(candidate)) return candidate;
        return "";
    }
}
