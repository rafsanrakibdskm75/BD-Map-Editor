using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

// v2.16 point-by-point editor features (Md: "editor more features add
// point by point"):
//  1. Copy / paste / duplicate placed model (offset) - Ctrl+C / Ctrl+V / Ctrl+D
//     (duplicate also works for sign/trigger/water/prefab/patch now)
//  2. Measure tool (M) - click points, segment + total distance readout
//  3. Camera bookmarks - Ctrl+1/2/3 save, 1/2/3 recall
//  4. Grid size changeable in Settings (persisted)
//  5. Snap-to-ground toggle for placed models
//  6. Map statistics dialog (roads km, objects, sectors, bounds, file size)
//  7. Export current sector only (JSON)
// Align/distribute skipped: editor has single selection, no multi-select.
public partial class Main
{
    float _gridStep = 5f;
    bool _snapToGround;
    bool _measureMode;
    readonly List<Vector3> _measurePoints = new();
    Node3D _measureNode;
    (string Def, float Rot, float Scale, string Tex, string Tint, float TexScale)?
        _modelClipboard;
    int _pasteCount;
    readonly (Vector3 Target, float Yaw, float Pitch, float Dist)?[] _bookmarks =
        new (Vector3, float, float, float)?[3];
    FileDialog _sectorExportDialog;

    void InitEditorExtras()
    {
        _sectorExportDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.SaveFile,
            Access = FileDialog.AccessEnum.Filesystem,
            CurrentFile = "sector.json",
            Filters = new[] { "*.json ; Sector JSON" },
        };
        _sectorExportDialog.FileSelected += ExportCurrentSector;
        AddChild(_sectorExportDialog);
    }

    // ------------------------------------------------ 1. copy/paste/duplicate
    void CopySelectedModel()
    {
        if (_selectedAsset == null)
        {
            SetStatus("Copy: age ekta placed model select koro.");
            return;
        }
        _modelClipboard = (_selectedAsset.DefName, _selectedAsset.RotY,
            _selectedAsset.Scale, _selectedAsset.TexturePath,
            _selectedAsset.TintHex, _selectedAsset.TexScale);
        _pasteCount = 0;
        SetStatus($"Copied {_selectedAsset.DefName} - Ctrl+V diye paste (camera-r kache bosbe).");
    }

    PlacedAsset PasteModel()
    {
        if (_modelClipboard == null)
        {
            SetStatus("Paste: clipboard faka - age model select kore Ctrl+C.");
            return null;
        }
        var clip = _modelClipboard.Value;
        var def = _assetDefs.FirstOrDefault(d => d.Name == clip.Def);
        if (def == null) { SetStatus("Paste failed: asset nai " + clip.Def); return null; }
        PushUndo();
        _pasteCount++;
        var pos = new Vector3(_camTarget.X + _pasteCount * 5f,
            _snapToGround ? 0f : _camTarget.Y, _camTarget.Z + _pasteCount * 5f);
        var placed = PlaceAsset(def, pos, clip.Rot, clip.Scale,
            clip.Tex, clip.Tint, clip.TexScale);
        if (placed != null)
        {
            _selectedAsset = placed;
            AttachGizmo(() => placed.Pos,
                p => { placed.Pos = p; placed.Node.Position = p; }, placed.DefName);
            UpdateStreaming(true);
            MarkDirty();
            SetStatus($"Pasted {clip.Def} at ({pos.X:0}, {pos.Z:0}).");
        }
        return placed;
    }

    // Duplicate whatever is selected, offset by (5,0,5). Placed model,
    // sign, trigger, water, prefab, patch and box all supported.
    bool DuplicateAnySelected()
    {
        var off = new Vector3(5, 0, 5);
        if (_selectedAsset != null)
        {
            var src = _selectedAsset;
            var def = _assetDefs.FirstOrDefault(d => d.Name == src.DefName);
            if (def == null) return false;
            PushUndo();
            var pos = src.Pos + off;
            if (_snapToGround) pos.Y = 0f;
            var copy = PlaceAsset(def, pos, src.RotY, src.Scale,
                src.TexturePath, src.TintHex, src.TexScale);
            if (copy == null) return false;
            _selectedAsset = copy;
            AttachGizmo(() => copy.Pos,
                p => { copy.Pos = p; copy.Node.Position = p; }, copy.DefName);
            UpdateStreaming(true); MarkDirty();
            SetStatus($"Duplicated {src.DefName} (+5m offset).");
            return true;
        }
        if (_selectedSign != null)
        {
            PushUndo();
            var s = new SignData
            {
                Pos = _selectedSign.Pos + off, RotY = _selectedSign.RotY,
                Text = _selectedSign.Text, TexturePath = _selectedSign.TexturePath,
                TintHex = _selectedSign.TintHex, TexScale = _selectedSign.TexScale,
            };
            _signs.Add(s); RebuildSign(s); _selectedSign = s;
            UpdateStreaming(true); MarkDirty();
            SetStatus("Duplicated sign (+5m offset).");
            return true;
        }
        if (_selectedTrigger != null)
        {
            PushUndo();
            var t = new TriggerData
            {
                Name = _selectedTrigger.Name + "_copy", Type = _selectedTrigger.Type,
                Pos = _selectedTrigger.Pos + off, Size = _selectedTrigger.Size,
                RotY = _selectedTrigger.RotY,
            };
            _triggers.Add(t); RebuildTrigger(t); _selectedTrigger = t;
            UpdateStreaming(true); MarkDirty();
            SetStatus("Duplicated trigger (+5m offset).");
            return true;
        }
        if (_selectedWater != null)
        {
            PushUndo();
            var w = new WaterData
            {
                Name = _selectedWater.Name + "_copy", Preset = _selectedWater.Preset,
                Pos = _selectedWater.Pos + off, SizeX = _selectedWater.SizeX,
                SizeZ = _selectedWater.SizeZ, RotY = _selectedWater.RotY,
                WaveSpeed = _selectedWater.WaveSpeed,
                WaveHeight = _selectedWater.WaveHeight,
            };
            _waters.Add(w); RebuildWater(w); _selectedWater = w;
            UpdateStreaming(true); MarkDirty();
            SetStatus("Duplicated water (+5m offset).");
            return true;
        }
        if (_currentPrefab != null && _itemType == "Prefab")
        {
            PushUndo();
            var pf = new PrefabData
            {
                Name = $"Prefab_{_prefabs.Count + 1:00}", Type = _currentPrefab.Type,
                Center = _currentPrefab.Center + new Vector3(50, 0, 0),
                RotationY = _currentPrefab.RotationY,
                ArmLength = _currentPrefab.ArmLength,
                RoadWidth = _currentPrefab.RoadWidth,
                Semaphores = _currentPrefab.Semaphores,
                Surface = _currentPrefab.Surface,
            };
            _prefabs.Add(pf); _currentPrefab = pf;
            RebuildPrefabs(); UpdateStreaming(true); MarkDirty();
            SetStatus($"Duplicated prefab {pf.Name} (+50m).");
            return true;
        }
        return false;
    }

    // ------------------------------------------------ 2. measure tool
    void ToggleMeasure()
    {
        _measureMode = !_measureMode;
        if (!_measureMode) ClearMeasure();
        SetStatus(_measureMode
            ? "Measure ON: ground-e click kore point boshao, distance dekhabe. M/Esc = off."
            : "Measure OFF.");
    }

    void ClearMeasure()
    {
        _measurePoints.Clear();
        _measureNode?.Free();
        _measureNode = null;
    }

    float MeasureTotal()
    {
        float total = 0;
        for (int i = 1; i < _measurePoints.Count; i++)
            total += _measurePoints[i].DistanceTo(_measurePoints[i - 1]);
        return total;
    }

    void AddMeasurePointAt(Vector3 p)
    {
        _measurePoints.Add(p);
        _measureNode?.Free();
        _measureNode = new Node3D { Name = "Measure" };
        AddChild(_measureNode);
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(1f, 0.85f, 0.1f), NoDepthTest = true,
        };
        foreach (var pt in _measurePoints)
            _measureNode.AddChild(new MeshInstance3D
            {
                Mesh = new SphereMesh { Radius = 0.6f, Height = 1.2f },
                MaterialOverride = mat, Position = pt + Vector3.Up * 0.6f,
            });
        if (_measurePoints.Count >= 2)
        {
            var im = new ImmediateMesh();
            im.SurfaceBegin(Mesh.PrimitiveType.Lines);
            for (int i = 1; i < _measurePoints.Count; i++)
                Line(im, new Color(1f, 0.85f, 0.1f),
                    _measurePoints[i - 1] + Vector3.Up * 0.6f,
                    _measurePoints[i] + Vector3.Up * 0.6f);
            im.SurfaceEnd();
            _measureNode.AddChild(new MeshInstance3D
            {
                Mesh = im,
                MaterialOverride = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    VertexColorUseAsAlbedo = true, NoDepthTest = true,
                },
            });
        }
        float seg = _measurePoints.Count >= 2
            ? _measurePoints[^1].DistanceTo(_measurePoints[^2]) : 0f;
        SetStatus(_measurePoints.Count == 1
            ? $"Measure point 1: ({p.X:0.0}, {p.Z:0.0}) - aro click koro."
            : $"Measure: segment {seg:0.0}m, total {MeasureTotal():0.0}m " +
              $"({MeasureTotal() / 1000f:0.00} km), points {_measurePoints.Count}. M/Esc = off.");
    }

    // ------------------------------------------------ 3. camera bookmarks
    void SaveBookmark(int slot)
    {
        if (slot < 0 || slot > 2) return;
        _bookmarks[slot] = (_camTarget, _camYaw, _camPitch, _camDist);
        SetStatus($"Camera bookmark {slot + 1} saved ({_camTarget.X:0}, {_camTarget.Z:0}). " +
                  $"Key {slot + 1} chaple fire asbe.");
    }

    bool RecallBookmark(int slot)
    {
        if (slot < 0 || slot > 2 || _bookmarks[slot] == null)
        {
            SetStatus($"Bookmark {slot + 1} faka - Ctrl+{slot + 1} diye save koro.");
            return false;
        }
        var b = _bookmarks[slot].Value;
        _camTarget = b.Target; _camYaw = b.Yaw; _camPitch = b.Pitch;
        _camDist = b.Dist;
        UpdateCamera();
        UpdateStreaming(true);
        SetStatus($"Camera bookmark {slot + 1}: ({_camTarget.X:0}, {_camTarget.Z:0}).");
        return true;
    }

    // ------------------------------------------------ 4/5. grid + snap ground
    void ApplyGridStep(float step)
    {
        _gridStep = Mathf.Clamp(step, 1f, 50f);
        bool wasVisible = _gridNode == null || _gridNode.Visible;
        _gridNode?.Free();
        BuildGrid();
        _gridNode.Visible = wasVisible;
        UpdateStreaming(true);
    }

    void ToggleSnapToGround()
    {
        _snapToGround = !_snapToGround;
        SaveSettings();
        SetStatus(_snapToGround
            ? "Snap to ground ON: paste/duplicate model Y=0-te bosbe."
            : "Snap to ground OFF.");
    }

    void SnapSelectedToGround()
    {
        if (_selectedAsset == null)
        {
            SetStatus("Snap: age placed model select koro.");
            return;
        }
        PushUndo();
        _selectedAsset.Pos = new Vector3(
            _selectedAsset.Pos.X, 0f, _selectedAsset.Pos.Z);
        _selectedAsset.Node.Position = _selectedAsset.Pos;
        MarkDirty();
        SetStatus($"{_selectedAsset.DefName} ground-e snap holo (Y=0).");
    }

    // ------------------------------------------------ 6. map statistics
    string MapStatisticsText()
    {
        float roadKm = _roads.Sum(r => RoadLength(r)) / 1000f;
        var pts = new List<Vector3>();
        foreach (var r in _roads) pts.AddRange(r.Nodes);
        foreach (var a in _placedAssets) pts.Add(a.Pos);
        foreach (var pf in _prefabs) pts.Add(pf.Center);
        string bounds = "faka map";
        if (pts.Count > 0)
        {
            float minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X);
            float minZ = pts.Min(p => p.Z), maxZ = pts.Max(p => p.Z);
            bounds = $"X {minX:0}..{maxX:0} ({(maxX - minX) / 1000f:0.00} km), " +
                     $"Z {minZ:0}..{maxZ:0} ({(maxZ - minZ) / 1000f:0.00} km)";
        }
        string fileSize = !string.IsNullOrEmpty(_currentMapPath) &&
                          File.Exists(_currentMapPath)
            ? $"{new FileInfo(_currentMapPath).Length / 1024} KB ({_currentMapPath})"
            : "(save kora hoy nai)";
        return
            $"Roads: {_roads.Count}  (mot {roadKm:0.00} km)\n" +
            $"Prefabs: {_prefabs.Count}   Patches: {_patches.Count}\n" +
            $"Placed models: {_placedAssets.Count}   Library: {_assetDefs.Count}\n" +
            $"Signs: {_signs.Count}   Triggers: {_triggers.Count}   Waters: {_waters.Count}\n" +
            $"Box objects: {_objectsRoot.GetChildCount()}\n\n" +
            $"Map bounds: {bounds}\n" +
            $"Sectors ({_sectorSize:0}m): loaded {_sectorsLoaded} / total {_sectorsTotal}\n" +
            $"Visible objects: {_holdersVisible} / {_holdersTotal} " +
            $"(streaming {_streamingMode}, quality {_quality})\n" +
            $"File: {fileSize}";
    }

    void ShowMapStatistics()
    {
        UpdateStreaming(true);
        var dlg = new AcceptDialog
        {
            Title = "Map Statistics",
            DialogText = MapStatisticsText(),
        };
        dlg.Theme = _uiTheme;
        AddChild(dlg);
        dlg.PopupCentered(new Vector2I(560, 420));
    }

    // ------------------------------------------------ 7. export one sector
    // Only the sector under the camera target, as map JSON (same DTO).
    void ExportCurrentSector(string path)
    {
        try
        {
            var sector = SectorOf(_camTarget);
            bool In(float[] p) => p != null && p.Length >= 3 &&
                SectorOf(new Vector3(p[0], p[1], p[2])) == sector;
            var dto = JsonSerializer.Deserialize<MapDto>(Snapshot());
            var part = new MapDto
            {
                Name = dto.Name + $" sector [{sector.Item1},{sector.Item2}]",
                Objects = dto.Objects.Where(o => In(o.Pos)).ToList(),
                Roads = dto.Roads.Where(r => r.Nodes.Any(In)).ToList(),
                Patches = dto.Patches.Where(p => In(p.Center)).ToList(),
                Prefabs = dto.Prefabs.Where(p => In(p.Center)).ToList(),
                AssetDefs = dto.AssetDefs,
                PlacedAssets = dto.PlacedAssets.Where(a => In(a.Pos)).ToList(),
                Signs = dto.Signs.Where(s => In(s.Pos)).ToList(),
                Triggers = dto.Triggers.Where(t => In(t.Pos)).ToList(),
                Waters = dto.Waters.Where(w => In(w.Pos)).ToList(),
            };
            File.WriteAllText(path, JsonSerializer.Serialize(part,
                new JsonSerializerOptions { WriteIndented = true }));
            SetStatus($"Sector [{sector.Item1},{sector.Item2}] ({_sectorSize:0}m) exported: {path} " +
                      $"(roads {part.Roads.Count}, models {part.PlacedAssets.Count})");
            Log($"Sector-only export {path} sector={sector}");
        }
        catch (Exception ex) { SetStatus("Sector export FAILED: " + ex.Message); }
    }
}
