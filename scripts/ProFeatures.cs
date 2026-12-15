using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

// v2.17.0: Phase 1+2 pro editor features.
// Phase 1: multi-select (Shift+click toggle, rubber-band box select,
// multi-move via centroid gizmo / ground drag, multi delete/duplicate),
// hierarchy panel (grouped list, search, eye/lock/layer per row, layer
// visibility), group/ungroup (Ctrl+G / Ctrl+Shift+G), align + distribute,
// multi-object properties panel, clipboard across maps (user://clipboard.json).
// Phase 2 camera: orthographic toggle (O), Top/Front/Side/Bottom views
// (Alt+1/2/3/4, bookmarks 1/2/3 + Ctrl+1/2/3 unchanged), focus selected (F),
// camera speed slider in Settings (Shift = fast x3, Alt = slow x0.3 while
// flying), world-origin RGB axes indicator (View menu, not exported).
// Hidden/Locked/Layer/GroupId persist in every relevant DTO; old .bdmap
// files load visible / unlocked / Default layer / no group.
public partial class Main
{
    public static readonly string[] LayerNames =
        { "Default", "Roads", "Buildings", "Vegetation", "Props", "Custom1", "Custom2" };

    static string NormLayer(string layer) =>
        LayerNames.Contains(layer) ? layer : "Default";

    // ---- box flags live in node meta (boxes have no data class) ----
    static bool BoxFlag(StaticBody3D o, string key) =>
        o.HasMeta(key) && (bool)o.GetMeta(key);
    static string BoxLayer(StaticBody3D o) =>
        NormLayer(o.HasMeta("layer") ? (string)o.GetMeta("layer") : "Default");
    static string BoxGroup(StaticBody3D o) =>
        o.HasMeta("group") ? (string)o.GetMeta("group") : "";
    static void SetBoxFlags(StaticBody3D o, bool hidden, bool locked,
        string layer, string group)
    {
        o.SetMeta("hidden", hidden);
        o.SetMeta("locked", locked);
        o.SetMeta("layer", NormLayer(layer));
        o.SetMeta("group", group ?? "");
    }

    // ------------------------------------------------------------ SelItem
    // One selectable map item of any kind. Obj is the data object
    // (RoadData/PrefabData/PatchData/PlacedAsset/SignData/TriggerData/
    // WaterData/CrossingData) or the StaticBody3D for boxes.
    public class SelItem
    {
        public string Kind;
        public object Obj;
        public SelItem(string kind, object obj) { Kind = kind; Obj = obj; }
        public override bool Equals(object other) =>
            other is SelItem s && s.Kind == Kind && ReferenceEquals(s.Obj, Obj);
        public override int GetHashCode() =>
            HashCode.Combine(Kind, System.Runtime.CompilerServices
                .RuntimeHelpers.GetHashCode(Obj));
    }

    static SelItem SelRoad(RoadData r) => new("road", r);
    static SelItem SelPrefab(PrefabData p) => new("prefab", p);
    static SelItem SelPatch(PatchData p) => new("patch", p);
    static SelItem SelModel(PlacedAsset a) => new("model", a);
    static SelItem SelSign(SignData s) => new("sign", s);
    static SelItem SelTrigger(TriggerData t) => new("trigger", t);
    static SelItem SelWater(WaterData w) => new("water", w);
    static SelItem SelCrossing(CrossingData c) => new("crossing", c);
    static SelItem SelTerrain(TerrainData t) => new("terrain", t);
    TerrainData _selectedTerrain;
    static SelItem SelBox(StaticBody3D b) => new("box", b);

    // Hierarchy order: Roads/Prefabs/Patches/Models/Signs/Triggers/Water/
    // Crossings/Boxes.
    List<SelItem> AllSelItems()
    {
        var list = new List<SelItem>();
        foreach (var r in _roads) list.Add(SelRoad(r));
        foreach (var p in _prefabs) list.Add(SelPrefab(p));
        foreach (var p in _patches) list.Add(SelPatch(p));
        foreach (var a in _placedAssets) list.Add(SelModel(a));
        foreach (var s in _signs) list.Add(SelSign(s));
        foreach (var t in _triggers) list.Add(SelTrigger(t));
        foreach (var w in _waters) list.Add(SelWater(w));
        foreach (var c in _crossings) list.Add(SelCrossing(c));
        foreach (var t in _terrains) list.Add(SelTerrain(t));
        if (_objectsRoot != null)
            foreach (var c in _objectsRoot.GetChildren())
                if (c is StaticBody3D b && !b.IsQueuedForDeletion())
                    list.Add(SelBox(b));
        return list;
    }

    static string ItemGroupTitle(string kind) => kind switch
    {
        "road" => "Roads", "prefab" => "Prefabs", "patch" => "Patches",
        "model" => "Models", "sign" => "Signs", "trigger" => "Triggers",
        "water" => "Water", "crossing" => "Crossings",
        "terrain" => "Terrains", _ => "Boxes"
    };

    string ItemName(SelItem it) => it.Kind switch
    {
        "road" => ((RoadData)it.Obj).Name,
        "prefab" => ((PrefabData)it.Obj).Name,
        "patch" => ((PatchData)it.Obj).Name,
        "model" => ((PlacedAsset)it.Obj).DefName,
        "sign" => ((SignData)it.Obj).Text,
        "trigger" => ((TriggerData)it.Obj).Name,
        "water" => ((WaterData)it.Obj).Name,
        "crossing" => "Zebra crossing",
        "terrain" => ((TerrainData)it.Obj).Name,
        _ => ((StaticBody3D)it.Obj).Name,
    };

    Vector3 ItemPos(SelItem it) => it.Kind switch
    {
        "road" => RoadCentroid((RoadData)it.Obj),
        "prefab" => ((PrefabData)it.Obj).Center,
        "patch" => ((PatchData)it.Obj).Center,
        "model" => ((PlacedAsset)it.Obj).Pos,
        "sign" => ((SignData)it.Obj).Pos,
        "trigger" => ((TriggerData)it.Obj).Pos,
        "water" => ((WaterData)it.Obj).Pos,
        "crossing" => ((CrossingData)it.Obj).Pos,
        "terrain" => ((TerrainData)it.Obj).Center,
        _ => ((StaticBody3D)it.Obj).GlobalPosition,
    };

    static Vector3 RoadCentroid(RoadData r) =>
        r.Nodes.Count == 0 ? Vector3.Zero
            : r.Nodes.Aggregate(Vector3.Zero, (a, n) => a + n) / r.Nodes.Count;

    // Screen-pick anchor offset (mirrors MoveTool pick points).
    static Vector3 ItemPickOffset(string kind) => kind switch
    {
        "model" => Vector3.Up * 2f, "sign" => Vector3.Up * 3f,
        "trigger" => Vector3.Up * 4f, "water" => Vector3.Up,
        "prefab" => Vector3.Up * 0.8f, "patch" => Vector3.Up,
        "crossing" => Vector3.Up * 0.5f, "road" => Vector3.Up * 0.4f,
        "terrain" => Vector3.Up,
        _ => Vector3.Zero,
    };

    // Move one item (node position updated; road/patch/prefab geometry is
    // rebuilt by RebuildForItems).
    void SetItemPos(SelItem it, Vector3 pos)
    {
        switch (it.Kind)
        {
            case "road":
            {
                var r = (RoadData)it.Obj;
                var delta = pos - RoadCentroid(r);
                for (int i = 0; i < r.Nodes.Count; i++) r.Nodes[i] += delta;
                break;
            }
            case "prefab": ((PrefabData)it.Obj).Center = pos; break;
            case "patch": ((PatchData)it.Obj).Center = pos; break;
            case "model":
                var a = (PlacedAsset)it.Obj; a.Pos = pos;
                if (a.Node != null) a.Node.Position = pos; break;
            case "sign":
                var s = (SignData)it.Obj; s.Pos = pos;
                if (s.Node != null) s.Node.Position = pos; break;
            case "trigger":
                var t = (TriggerData)it.Obj; t.Pos = pos;
                if (t.Node != null) t.Node.Position = pos; break;
            case "water":
                var w = (WaterData)it.Obj; w.Pos = pos;
                if (w.Node != null) w.Node.Position = pos; break;
            case "crossing":
                var c = (CrossingData)it.Obj; c.Pos = pos;
                if (c.Node != null) c.Node.Position = pos; break;
            case "terrain":
            {
                var terr = (TerrainData)it.Obj; terr.Center = pos;
                if (terr.Node != null) terr.Node.Position = pos;
                terr.ChunkCenters.Clear();
                for (int i = 0; i < terr.ChunkNodes.Count; i++)
                    terr.ChunkCenters.Add(terr.LocalToWorld(new Vector3(
                        terr.ChunkNodes[i].CustomAabb.Position.X
                            + terr.ChunkNodes[i].CustomAabb.Size.X / 2f, 0,
                        terr.ChunkNodes[i].CustomAabb.Position.Z
                            + terr.ChunkNodes[i].CustomAabb.Size.Z / 2f)));
                break;
            }
            default:
                ((StaticBody3D)it.Obj).GlobalPosition = pos; break;
        }
    }

    void RebuildForItems(IEnumerable<SelItem> items)
    {
        var list = items.ToList();
        foreach (var it in list.Where(i => i.Kind == "road"))
            RebuildRoadOnly((RoadData)it.Obj);
        if (list.Any(i => i.Kind == "patch")) RebuildPatches();
        if (list.Any(i => i.Kind == "prefab")) RebuildPrefabs();
        UpdateMultiMarkers();
    }

    // ---- flags ----
    bool ItemHidden(SelItem it) => it.Kind switch
    {
        "road" => ((RoadData)it.Obj).Hidden,
        "prefab" => ((PrefabData)it.Obj).Hidden,
        "patch" => ((PatchData)it.Obj).Hidden,
        "model" => ((PlacedAsset)it.Obj).Hidden,
        "sign" => ((SignData)it.Obj).Hidden,
        "trigger" => ((TriggerData)it.Obj).Hidden,
        "water" => ((WaterData)it.Obj).Hidden,
        "crossing" => ((CrossingData)it.Obj).Hidden,
        "terrain" => ((TerrainData)it.Obj).Hidden,
        _ => BoxFlag((StaticBody3D)it.Obj, "hidden"),
    };
    bool ItemLocked(SelItem it) => it.Kind switch
    {
        "road" => ((RoadData)it.Obj).Locked,
        "prefab" => ((PrefabData)it.Obj).Locked,
        "patch" => ((PatchData)it.Obj).Locked,
        "model" => ((PlacedAsset)it.Obj).Locked,
        "sign" => ((SignData)it.Obj).Locked,
        "trigger" => ((TriggerData)it.Obj).Locked,
        "water" => ((WaterData)it.Obj).Locked,
        "crossing" => ((CrossingData)it.Obj).Locked,
        "terrain" => ((TerrainData)it.Obj).Locked,
        _ => BoxFlag((StaticBody3D)it.Obj, "locked"),
    };
    string ItemLayer(SelItem it) => NormLayer(it.Kind switch
    {
        "road" => ((RoadData)it.Obj).Layer,
        "prefab" => ((PrefabData)it.Obj).Layer,
        "patch" => ((PatchData)it.Obj).Layer,
        "model" => ((PlacedAsset)it.Obj).Layer,
        "sign" => ((SignData)it.Obj).Layer,
        "trigger" => ((TriggerData)it.Obj).Layer,
        "water" => ((WaterData)it.Obj).Layer,
        "crossing" => ((CrossingData)it.Obj).Layer,
        "terrain" => ((TerrainData)it.Obj).Layer,
        _ => BoxLayer((StaticBody3D)it.Obj),
    });
    string ItemGroup(SelItem it) => it.Kind switch
    {
        "road" => ((RoadData)it.Obj).GroupId ?? "",
        "prefab" => ((PrefabData)it.Obj).GroupId ?? "",
        "patch" => ((PatchData)it.Obj).GroupId ?? "",
        "model" => ((PlacedAsset)it.Obj).GroupId ?? "",
        "sign" => ((SignData)it.Obj).GroupId ?? "",
        "trigger" => ((TriggerData)it.Obj).GroupId ?? "",
        "water" => ((WaterData)it.Obj).GroupId ?? "",
        "crossing" => ((CrossingData)it.Obj).GroupId ?? "",
        "terrain" => ((TerrainData)it.Obj).GroupId ?? "",
        _ => BoxGroup((StaticBody3D)it.Obj),
    };

    void SetItemFlags(SelItem it, bool? hidden = null, bool? locked = null,
        string layer = null, string group = null)
    {
        void Apply(ref bool h, ref bool l, ref string lay, ref string grp)
        {
            if (hidden.HasValue) h = hidden.Value;
            if (locked.HasValue) l = locked.Value;
            if (layer != null) lay = NormLayer(layer);
            if (group != null) grp = group;
        }
        switch (it.Kind)
        {
            case "road": var r = (RoadData)it.Obj;
                Apply(ref r.Hidden, ref r.Locked, ref r.Layer, ref r.GroupId); break;
            case "prefab": var pf = (PrefabData)it.Obj;
                Apply(ref pf.Hidden, ref pf.Locked, ref pf.Layer, ref pf.GroupId); break;
            case "patch": var pa = (PatchData)it.Obj;
                Apply(ref pa.Hidden, ref pa.Locked, ref pa.Layer, ref pa.GroupId); break;
            case "model": var a = (PlacedAsset)it.Obj;
                Apply(ref a.Hidden, ref a.Locked, ref a.Layer, ref a.GroupId); break;
            case "sign": var s = (SignData)it.Obj;
                Apply(ref s.Hidden, ref s.Locked, ref s.Layer, ref s.GroupId); break;
            case "trigger": var t = (TriggerData)it.Obj;
                Apply(ref t.Hidden, ref t.Locked, ref t.Layer, ref t.GroupId); break;
            case "water": var w = (WaterData)it.Obj;
                Apply(ref w.Hidden, ref w.Locked, ref w.Layer, ref w.GroupId); break;
            case "crossing": var c = (CrossingData)it.Obj;
                Apply(ref c.Hidden, ref c.Locked, ref c.Layer, ref c.GroupId); break;
            case "terrain": var terr2 = (TerrainData)it.Obj;
                Apply(ref terr2.Hidden, ref terr2.Locked, ref terr2.Layer, ref terr2.GroupId); break;
            default:
                var b = (StaticBody3D)it.Obj;
                SetBoxFlags(b, hidden ?? BoxFlag(b, "hidden"),
                    locked ?? BoxFlag(b, "locked"),
                    layer ?? BoxLayer(b), group ?? BoxGroup(b));
                break;
        }
    }

    // Layer visibility (editor-only, not saved in the map).
    readonly Dictionary<string, bool> _layerVisible =
        LayerNames.ToDictionary(n => n, _ => true);

    bool ItemEditorVisible(SelItem it) =>
        !ItemHidden(it) &&
        (!_layerVisible.TryGetValue(ItemLayer(it), out var v) || v);

    // ------------------------------------------------------------ selection
    readonly List<SelItem> _multiSel = new();
    Node3D _multiMarkersRoot;
    readonly List<MeshInstance3D> _multiMarkers = new();
    Vector3 _multiGizmoLast;

    List<SelItem> EffectiveSelection()
    {
        if (_multiSel.Count > 0) return new List<SelItem>(_multiSel);
        if (_selectedAsset != null) return new() { SelModel(_selectedAsset) };
        if (_selectedSign != null) return new() { SelSign(_selectedSign) };
        if (_selectedTrigger != null) return new() { SelTrigger(_selectedTrigger) };
        if (_selectedWater != null) return new() { SelWater(_selectedWater) };
        if (_selectedCrossing != null) return new() { SelCrossing(_selectedCrossing) };
        if (_selectedTerrain != null) return new() { SelTerrain(_selectedTerrain) };
        if (_selected != null) return new() { SelBox(_selected) };
        return new List<SelItem>();
    }

    Vector3 MultiCentroid() => _multiSel.Count == 0 ? Vector3.Zero
        : _multiSel.Aggregate(Vector3.Zero, (a, it) => a + ItemPos(it))
          / _multiSel.Count;

    void SetMultiSelection(IEnumerable<SelItem> items, bool announce = true)
    {
        _multiSel.Clear();
        foreach (var it in items)
            if (!_multiSel.Contains(it)) _multiSel.Add(it);
        SyncSingleFromMulti();
        RebuildMultiMarkers();
        RefreshMultiProps();
        MarkHierarchyDirty();
        if (announce)
            SetStatus(_multiSel.Count == 0 ? "Deselected."
                : _multiSel.Count == 1
                    ? $"{ItemName(_multiSel[0])} selected (Shift+click = add, drag = move, F = focus)."
                    : $"Selected {_multiSel.Count} items: " +
                      string.Join(", ", _multiSel.Take(5).Select(ItemName)) +
                      (_multiSel.Count > 5 ? ", ..." : "") +
                      " - drag / RGB arrow = move all, Ctrl+G group, Del delete.");
    }

    void ClearMultiSelection(bool silent = false)
    {
        if (_multiSel.Count == 0 && silent) { RefreshMultiProps(); return; }
        _multiSel.Clear();
        RebuildMultiMarkers();
        RefreshMultiProps();
        MarkHierarchyDirty();
        if (!silent) SetStatus("Deselected.");
    }

    // Keep the legacy single-selection fields in sync: exactly one item ->
    // its single field + gizmo; many -> centroid gizmo, singles cleared so
    // per-type key handlers (R/Del) cannot act on just one member.
    void SyncSingleFromMulti()
    {
        _selectedAsset = null; _selectedSign = null;
        _selectedTrigger = null; _selectedWater = null;
        _selectedCrossing = null; _selected = null;
        _selectedTerrain = null;
        if (_selectionBox != null) _selectionBox.Visible = false;
        if (_multiSel.Count == 1)
        {
            var it = _multiSel[0];
            switch (it.Kind)
            {
                case "model": _selectedAsset = (PlacedAsset)it.Obj; break;
                case "sign": _selectedSign = (SignData)it.Obj; break;
                case "trigger": _selectedTrigger = (TriggerData)it.Obj; break;
                case "water": _selectedWater = (WaterData)it.Obj; break;
                case "crossing": _selectedCrossing = (CrossingData)it.Obj; break;
                case "box":
                    _selected = (StaticBody3D)it.Obj;
                    if (_selectionBox != null) _selectionBox.Visible = true;
                    break;
                case "prefab": _currentPrefab = (PrefabData)it.Obj; break;
                case "patch": _currentPatch = (PatchData)it.Obj; break;
                case "road": _currentRoad = (RoadData)it.Obj; break;
                case "terrain":
                    _selectedTerrain = (TerrainData)it.Obj;
                    _currentTerrain = _selectedTerrain;
                    RefreshTerrainPanel();
                    break;
            }
            AttachGizmo(() => ItemPos(it),
                p => { SetItemPos(it, p); RebuildForItems(new[] { it }); },
                ItemName(it));
        }
        else if (_multiSel.Count > 1) AttachMultiGizmo();
        else DetachGizmo();
        RefreshProps();
    }

    void AttachMultiGizmo()
    {
        _multiGizmoLast = MultiCentroid();
        AttachGizmo(
            () => { var c = MultiCentroid(); _multiGizmoLast = c; return c; },
            p =>
            {
                var delta = p - _multiGizmoLast;
                if (delta.LengthSquared() < 0.000001f) return;
                foreach (var it in _multiSel)
                    if (!ItemLocked(it)) SetItemPos(it, ItemPos(it) + delta);
                _multiGizmoLast = p;
                RebuildForItems(_multiSel);
            },
            $"{_multiSel.Count} items");
    }

    // Highlight marker (translucent accent sphere + ring) per selected item.
    void RebuildMultiMarkers()
    {
        if (_multiMarkersRoot == null) return;
        foreach (var m in _multiMarkers) m.Free();
        _multiMarkers.Clear();
        if (_multiSel.Count < 2) return; // single select keeps gizmo/box
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(0.10f, 0.85f, 0.72f, 0.50f),
            NoDepthTest = true
        };
        var ringMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(0.10f, 0.95f, 0.80f),
            NoDepthTest = true
        };
        foreach (var it in _multiSel)
        {
            var marker = new MeshInstance3D
            {
                Mesh = new SphereMesh { Radius = 1.6f, Height = 3.2f,
                    RadialSegments = 24, Rings = 12 },
                MaterialOverride = mat,
                Position = ItemPos(it) + ItemPickOffset(it.Kind),
                CustomAabb = new Aabb(-4, -4, -4, 8, 8, 8)
            };
            var ring = new MeshInstance3D
            {
                Mesh = new TorusMesh { InnerRadius = 2.0f, OuterRadius = 2.35f,
                    Rings = 32, RingSegments = 8 },
                MaterialOverride = ringMat,
                Position = new Vector3(0, -1.2f, 0),
                CustomAabb = new Aabb(-4, -4, -4, 8, 8, 8)
            };
            marker.AddChild(ring);
            _multiMarkersRoot.AddChild(marker);
            _multiMarkers.Add(marker);
        }
    }

    void UpdateMultiMarkers()
    {
        if (_multiMarkers.Count != _multiSel.Count || _multiSel.Count < 2)
        {
            if (_multiSel.Count >= 2 && _multiMarkersRoot != null)
                RebuildMultiMarkers();
            return;
        }
        float s = Mathf.Clamp(_camDist / 55f, 0.7f, 2.4f);
        for (int i = 0; i < _multiSel.Count; i++)
        {
            _multiMarkers[i].Position =
                ItemPos(_multiSel[i]) + ItemPickOffset(_multiSel[i].Kind);
            _multiMarkers[i].Scale = Vector3.One * s;
        }
    }

    // ------------------------------------------------------------ picking
    // Nearest multi-selectable item (models/signs/triggers/water/boxes/
    // prefabs/patches/crossings). Hidden + locked are skipped.
    SelItem NearestMultiKindItem(Vector2 mouse)
    {
        SelItem best = null;
        float bestScore = 1f;
        void Consider(SelItem it, float radius)
        {
            if (ItemHidden(it) || ItemLocked(it) || !ItemEditorVisible(it))
                return;
            float d = ScreenDist(ItemPos(it) + ItemPickOffset(it.Kind), mouse);
            if (d < radius && d / radius < bestScore)
            { bestScore = d / radius; best = it; }
        }
        foreach (var a in _placedAssets) Consider(SelModel(a), ObjectPickPx);
        foreach (var s in _signs) Consider(SelSign(s), ObjectPickPx);
        foreach (var t in _triggers) Consider(SelTrigger(t), ObjectPickPx + 8f);
        foreach (var w in _waters) Consider(SelWater(w), ObjectPickPx + 8f);
        foreach (var pf in _prefabs) Consider(SelPrefab(pf), 44f);
        foreach (var pa in _patches) Consider(SelPatch(pa), 44f);
        foreach (var c in _crossings) Consider(SelCrossing(c), ObjectPickPx);
        foreach (var t in _terrains) Consider(SelTerrain(t), 44f);
        if (_objectsRoot != null)
            foreach (var ch in _objectsRoot.GetChildren())
                if (ch is StaticBody3D b && !b.IsQueuedForDeletion())
                    Consider(SelBox(b), ObjectPickPx);
        return best;
    }

    // Shift+click: toggle item in/out of the multi-selection.
    bool TryShiftTogglePick(Vector2 mouse)
    {
        var it = NearestMultiKindItem(mouse);
        if (it == null) return false;
        var sel = EffectiveSelection();
        if (sel.Contains(it)) sel.Remove(it);
        else
        {
            sel.Add(it);
            // grouped item brings its whole group along
            string g = ItemGroup(it);
            if (g != "")
                foreach (var m in AllSelItems())
                    if (ItemGroup(m) == g && !ItemLocked(m) && !sel.Contains(m))
                        sel.Add(m);
        }
        SetMultiSelection(sel);
        return true;
    }

    // Normal click on a member of the current multi-selection or of a
    // group: keep/expand the selection and drag everything together.
    bool TryMultiMemberPick(SelItem it, Vector2 mouse)
    {
        if (_tool is not ("Select" or "Move")) return false;
        if (_multiSel.Count > 1 && _multiSel.Contains(it))
        {
            _selected = null;
            if (_selectionBox != null) _selectionBox.Visible = false;
            BeginMultiDrag(mouse);
            SetStatus($"Selected {_multiSel.Count} items - drag = move all, Esc cancel.");
            return true;
        }
        string g = ItemGroup(it);
        if (g == "") return false;
        var members = AllSelItems()
            .Where(m => ItemGroup(m) == g && !ItemLocked(m)).ToList();
        if (members.Count < 2) return false;
        SetMultiSelection(members, announce: false);
        BeginMultiDrag(mouse);
        SetStatus($"Group selected ({members.Count} items) - drag = move group, Ctrl+Shift+G ungroup.");
        return true;
    }

    // Ground drag of the whole selection; one undo step for all.
    void BeginMultiDrag(Vector2 mouse)
    {
        var items = new List<SelItem>(_multiSel);
        var starts = items.Select(ItemPos).ToList();
        var centroid = MultiCentroid();
        BeginToolDrag($"{items.Count} items", mouse,
            m =>
            {
                var delta = GroundDragPos(m, _toolDragStartMouse, centroid)
                            - centroid;
                for (int i = 0; i < items.Count; i++)
                    if (!ItemLocked(items[i]))
                        SetItemPos(items[i], starts[i] + delta);
                RebuildForItems(items);
            },
            () =>
            {
                for (int i = 0; i < items.Count; i++)
                    SetItemPos(items[i], starts[i]);
                RebuildForItems(items);
            });
    }

    // ------------------------------------------------------------ rubber band
    Panel _bandPanel;
    bool _bandActive;
    Vector2 _bandStart;

    void BeginBand(Vector2 mouse)
    {
        _bandActive = true;
        _bandStart = mouse;
        UpdateBand(mouse);
        if (_bandPanel != null) _bandPanel.Visible = true;
    }

    Rect2 BandRect(Vector2 mouse) => new(
        new Vector2(Mathf.Min(_bandStart.X, mouse.X),
                    Mathf.Min(_bandStart.Y, mouse.Y)),
        new Vector2(Mathf.Abs(mouse.X - _bandStart.X),
                    Mathf.Abs(mouse.Y - _bandStart.Y)));

    void UpdateBand(Vector2 mouse)
    {
        if (!_bandActive || _bandPanel == null) return;
        var r = BandRect(mouse);
        _bandPanel.Position = r.Position;
        _bandPanel.Size = r.Size;
    }

    // Release: tiny rect = plain click on empty ground (deselect, as
    // before); real rect = box-select everything whose screen position
    // is inside (Shift = add to current selection).
    bool FinishBand(Vector2 mouse)
    {
        if (!_bandActive) return false;
        _bandActive = false;
        if (_bandPanel != null) _bandPanel.Visible = false;
        var r = BandRect(mouse);
        if (r.Size.X < 6f && r.Size.Y < 6f) { DeselectAll(); return true; }
        SelectInScreenRect(r, Input.IsKeyPressed(Key.Shift));
        return true;
    }

    int SelectInScreenRect(Rect2 rect, bool additive)
    {
        var sel = additive ? EffectiveSelection() : new List<SelItem>();
        foreach (var it in AllSelItems())
        {
            if (ItemLocked(it) || !ItemEditorVisible(it)) continue;
            var world = ItemPos(it) + ItemPickOffset(it.Kind);
            if (_camera.IsPositionBehind(world)) continue;
            if (rect.HasPoint(_camera.UnprojectPosition(world))
                && !sel.Contains(it))
                sel.Add(it);
        }
        SetMultiSelection(sel);
        return sel.Count;
    }

    // ------------------------------------------------------------ delete / duplicate
    void DeleteItem(SelItem it)
    {
        switch (it.Kind)
        {
            case "road": _roads.Remove((RoadData)it.Obj); break;
            case "prefab": _prefabs.Remove((PrefabData)it.Obj); break;
            case "patch": _patches.Remove((PatchData)it.Obj); break;
            case "model":
                var a = (PlacedAsset)it.Obj;
                a.Node?.QueueFree(); _placedAssets.Remove(a); break;
            case "sign":
                var s = (SignData)it.Obj;
                s.Node?.QueueFree(); _signs.Remove(s); break;
            case "trigger":
                var t = (TriggerData)it.Obj;
                t.Node?.QueueFree(); _triggers.Remove(t); break;
            case "water":
                var w = (WaterData)it.Obj;
                w.Node?.QueueFree(); _waters.Remove(w); break;
            case "crossing":
                var c = (CrossingData)it.Obj;
                c.Node?.QueueFree(); _crossings.Remove(c); break;
            case "terrain":
            {
                var terr3 = (TerrainData)it.Obj;
                terr3.Node?.QueueFree(); _terrains.Remove(terr3);
                if (_currentTerrain == terr3) _currentTerrain = _terrains.LastOrDefault();
                if (_selectedTerrain == terr3) _selectedTerrain = null;
                break;
            }
            default:
                ((StaticBody3D)it.Obj).QueueFree(); break;
        }
    }

    void DeleteMultiSelection()
    {
        var items = EffectiveSelection();
        if (items.Count == 0) { SetStatus("Delete: age kichu select koro."); return; }
        PushUndo();
        foreach (var it in items) DeleteItem(it);
        _multiSel.Clear();
        _selectedAsset = null; _selectedSign = null; _selectedTrigger = null;
        _selectedWater = null; _selectedCrossing = null; _selected = null;
        _selectedTerrain = null;
        DetachGizmo();
        RebuildRoads(); RebuildPatches(); RebuildPrefabs();
        RefreshTerrainPanel();
        RefreshAssetList();
        RebuildMultiMarkers(); RefreshMultiProps();
        UpdateStreaming(true); MarkDirty(); MarkHierarchyDirty();
        SetStatus($"Deleted {items.Count} item(s) (Ctrl+Z undo).");
    }

    SelItem CloneItem(SelItem it, Vector3 offset, string newGroup)
    {
        SelItem clone = null;
        switch (it.Kind)
        {
            case "road":
            {
                var r = (RoadData)it.Obj;
                var copy = CloneRoadSettings(r);
                copy.Name = r.Name + "_copy";
                copy.Nodes = r.Nodes.Select(n => n + offset).ToList();
                copy.Bridge = r.Bridge; copy.BridgeHeight = r.BridgeHeight;
                copy.BridgeType = r.BridgeType; copy.RailingType = r.RailingType;
                copy.DividerType = r.DividerType; copy.Flags = r.Flags;
                copy.ViewDistance = r.ViewDistance;
                copy.MarkCenter = r.MarkCenter;
                copy.MarkCenterColor = r.MarkCenterColor;
                copy.MarkEdge = r.MarkEdge; copy.MarkEdgeColor = r.MarkEdgeColor;
                copy.MarkLanes = r.MarkLanes; copy.MarkArrows = r.MarkArrows;
                copy.MarkArrowInterval = r.MarkArrowInterval;
                copy.MarkStopLine = r.MarkStopLine;
                copy.LaneCount = r.LaneCount; copy.LaneWidth = r.LaneWidth;
                copy.ShoulderWidth = r.ShoulderWidth; copy.WidthFromLanes = r.WidthFromLanes;
                copy.LaneArrowsPerLane = r.LaneArrowsPerLane;
                copy.BankAngleDeg = r.BankAngleDeg; copy.AutoBank = r.AutoBank;
                _roads.Add(copy);
                clone = SelRoad(copy);
                break;
            }
            case "prefab":
            {
                var pf = (PrefabData)it.Obj;
                var copy = new PrefabData
                {
                    Name = $"Prefab_{_prefabs.Count + 1:00}", Type = pf.Type,
                    Center = pf.Center + offset, RotationY = pf.RotationY,
                    ArmLength = pf.ArmLength, RoadWidth = pf.RoadWidth,
                    Semaphores = pf.Semaphores,
                    NodeTerrainSize = (float[])pf.NodeTerrainSize.Clone(),
                    NodeTerrainMaterial = pf.NodeTerrainMaterial,
                    Surface = pf.Surface, CustomTexture = pf.CustomTexture,
                    TintHex = pf.TintHex, TexScale = pf.TexScale
                };
                _prefabs.Add(copy);
                clone = SelPrefab(copy);
                break;
            }
            case "patch":
            {
                var pa = (PatchData)it.Obj;
                var copy = new PatchData
                {
                    Name = $"Patch_{_patches.Count + 1:00}",
                    Center = pa.Center + offset, SizeX = pa.SizeX,
                    SizeZ = pa.SizeZ, RotationY = pa.RotationY,
                    Heights = (float[])pa.Heights.Clone(),
                    MaterialName = pa.MaterialName,
                    CustomTexture = pa.CustomTexture, TintHex = pa.TintHex,
                    TexScale = pa.TexScale,
                    VegetationDensity = pa.VegetationDensity,
                    Tessellation = pa.Tessellation, NoisePower = pa.NoisePower
                };
                _patches.Add(copy);
                clone = SelPatch(copy);
                break;
            }
            case "model":
            {
                var a = (PlacedAsset)it.Obj;
                var def = _assetDefs.FirstOrDefault(d => d.Name == a.DefName);
                if (def == null) return null;
                var placed = PlaceAsset(def, a.Pos + offset, a.RotY, a.Scale,
                    a.TexturePath, a.TintHex, a.TexScale);
                if (placed == null) return null;
                clone = SelModel(placed);
                break;
            }
            case "sign":
            {
                var s = (SignData)it.Obj;
                var copy = new SignData
                {
                    Pos = s.Pos + offset, RotY = s.RotY, Text = s.Text,
                    TexturePath = s.TexturePath, TintHex = s.TintHex,
                    TexScale = s.TexScale
                };
                _signs.Add(copy); RebuildSign(copy);
                clone = SelSign(copy);
                break;
            }
            case "trigger":
            {
                var t = (TriggerData)it.Obj;
                var copy = new TriggerData
                {
                    Name = t.Name + "_copy", Type = t.Type,
                    Pos = t.Pos + offset, Size = t.Size, RotY = t.RotY
                };
                _triggers.Add(copy); RebuildTrigger(copy);
                clone = SelTrigger(copy);
                break;
            }
            case "water":
            {
                var w = (WaterData)it.Obj;
                var copy = new WaterData
                {
                    Name = w.Name + "_copy", Preset = w.Preset,
                    Pos = w.Pos + offset, SizeX = w.SizeX, SizeZ = w.SizeZ,
                    RotY = w.RotY, WaveSpeed = w.WaveSpeed,
                    WaveHeight = w.WaveHeight
                };
                _waters.Add(copy); RebuildWater(copy);
                clone = SelWater(copy);
                break;
            }
            case "crossing":
            {
                var c = (CrossingData)it.Obj;
                var copy = new CrossingData
                {
                    Pos = c.Pos + offset, RotY = c.RotY,
                    Width = c.Width, Length = c.Length
                };
                _crossings.Add(copy); RebuildCrossing(copy);
                clone = SelCrossing(copy);
                break;
            }
            case "terrain":
            {
                var t = (TerrainData)it.Obj;
                var copy = t.CloneData(offset);
                _terrains.Add(copy);
                RebuildTerrain(copy);
                clone = SelTerrain(copy);
                break;
            }
            default:
            {
                var b = (StaticBody3D)it.Obj;
                var copy = MakeBox(b.Name + "_copy",
                    (Vector3)b.GetMeta("box_size"),
                    b.GlobalPosition + offset, (Color)b.GetMeta("color"),
                    (string)b.GetMeta("item_type"));
                copy.GlobalRotation = b.GlobalRotation;
                copy.Scale = b.Scale;
                clone = SelBox(copy);
                break;
            }
        }
        // Clones keep the layer, start visible + unlocked so they can be
        // seen/moved right away; group remaps to the new group id.
        SetItemFlags(clone, hidden: false, locked: false,
            layer: ItemLayer(it), group: newGroup);
        return clone;
    }

    void DuplicateMultiSelection()
    {
        var items = EffectiveSelection();
        if (items.Count == 0)
        {
            SetStatus("Duplicate: age kichu select koro.");
            return;
        }
        PushUndo();
        string sharedGroup = items.Select(ItemGroup).Distinct().Count() == 1
            && ItemGroup(items[0]) != "" ? NewGroupId() : "";
        var clones = new List<SelItem>();
        foreach (var it in items)
        {
            var clone = CloneItem(it, new Vector3(5, 0, 5),
                ItemGroup(it) != "" ? sharedGroup : "");
            if (clone != null) clones.Add(clone);
        }
        RebuildRoads(); RebuildPatches(); RebuildPrefabs();
        UpdateStreaming(true); MarkDirty(); MarkHierarchyDirty();
        SetMultiSelection(clones, announce: false);
        SetStatus($"Duplicated {clones.Count} item(s) (+5m offset).");
    }

    // ------------------------------------------------------------ group / align
    static string NewGroupId() =>
        "grp-" + Guid.NewGuid().ToString("N")[..8];

    void GroupSelection()
    {
        var items = EffectiveSelection();
        if (items.Count < 2)
        {
            SetStatus("Group: Shift+click / box-select diye 2+ item select koro, tarpor Ctrl+G.");
            return;
        }
        PushUndo();
        string id = NewGroupId();
        foreach (var it in items) SetItemFlags(it, group: id);
        MarkDirty(); MarkHierarchyDirty();
        SetStatus($"Grouped {items.Count} items ({id}). Member click = puro group select + move.");
    }

    void UngroupSelection()
    {
        var items = EffectiveSelection();
        var groups = items.Select(ItemGroup).Where(g => g != "").Distinct().ToList();
        if (groups.Count == 0)
        {
            SetStatus("Ungroup: selected item kono group-e nai.");
            return;
        }
        PushUndo();
        int n = 0;
        foreach (var it in AllSelItems())
            if (groups.Contains(ItemGroup(it)))
            { SetItemFlags(it, group: ""); n++; }
        MarkDirty(); MarkHierarchyDirty();
        SetStatus($"Ungrouped {n} item(s).");
    }

    // Align: left/centerX/right on X, top/centerZ/bottom on Z
    // (top = smallest Z = north in top view).
    void AlignSelection(string mode)
    {
        var items = EffectiveSelection().Where(i => !ItemLocked(i)).ToList();
        if (items.Count < 2)
        {
            SetStatus("Align: 2+ item select koro (Shift+click / box-select).");
            return;
        }
        PushUndo();
        var pos = items.Select(ItemPos).ToList();
        float target = mode switch
        {
            "left" => pos.Min(p => p.X),
            "right" => pos.Max(p => p.X),
            "centerX" => pos.Average(p => p.X),
            "top" => pos.Min(p => p.Z),
            "bottom" => pos.Max(p => p.Z),
            _ => pos.Average(p => p.Z), // centerZ
        };
        bool xAxis = mode is "left" or "right" or "centerX";
        for (int i = 0; i < items.Count; i++)
        {
            var p = pos[i];
            if (xAxis) p.X = target; else p.Z = target;
            SetItemPos(items[i], p);
        }
        RebuildForItems(items);
        MarkDirty(); MarkHierarchyDirty();
        SetStatus($"Aligned {items.Count} items: {mode} = {target:0.0}m (Ctrl+Z undo).");
    }

    // Distribute: equal spacing along X (horizontal) or Z (vertical),
    // first/last item stay fixed.
    void DistributeSelection(bool horizontal)
    {
        var items = EffectiveSelection().Where(i => !ItemLocked(i))
            .OrderBy(i => horizontal ? ItemPos(i).X : ItemPos(i).Z).ToList();
        if (items.Count < 3)
        {
            SetStatus("Distribute: 3+ item select koro.");
            return;
        }
        PushUndo();
        float first = horizontal ? ItemPos(items[0]).X : ItemPos(items[0]).Z;
        float last = horizontal ? ItemPos(items[^1]).X : ItemPos(items[^1]).Z;
        for (int i = 1; i < items.Count - 1; i++)
        {
            float v = first + (last - first) * i / (items.Count - 1);
            var p = ItemPos(items[i]);
            if (horizontal) p.X = v; else p.Z = v;
            SetItemPos(items[i], p);
        }
        RebuildForItems(items);
        MarkDirty(); MarkHierarchyDirty();
        SetStatus($"Distributed {items.Count} items {(horizontal ? "horizontally (X)" : "vertically (Z)")} - equal spacing (Ctrl+Z undo).");
    }

    // ------------------------------------------------------------ bulk flags
    void SetSelectionHidden(bool hidden)
    {
        var items = EffectiveSelection();
        if (items.Count == 0) return;
        PushUndo();
        foreach (var it in items) SetItemFlags(it, hidden: hidden);
        UpdateStreaming(true); MarkDirty(); MarkHierarchyDirty();
        SetStatus($"{(hidden ? "Hidden" : "Shown")} {items.Count} item(s) (Hierarchy eye diyeo toggle hoy).");
    }

    void SetSelectionLocked(bool locked)
    {
        var items = EffectiveSelection();
        if (items.Count == 0) return;
        PushUndo();
        foreach (var it in items) SetItemFlags(it, locked: locked);
        MarkDirty(); MarkHierarchyDirty();
        if (locked) SetMultiSelection(new List<SelItem>(), announce: false);
        SetStatus(locked
            ? $"Locked {items.Count} item(s) - pick/move hobe na (Hierarchy lock diye unlock)."
            : $"Unlocked {items.Count} item(s).");
    }

    void SetSelectionLayer(string layer)
    {
        var items = EffectiveSelection();
        if (items.Count == 0) return;
        PushUndo();
        foreach (var it in items) SetItemFlags(it, layer: layer);
        UpdateStreaming(true); MarkDirty(); MarkHierarchyDirty();
        SetStatus($"{items.Count} item(s) layer = {NormLayer(layer)}.");
    }

    // ------------------------------------------------------------ clipboard
    // Copy writes user://clipboard.json (selected items as DTO JSON +
    // asset defs), paste reads it back - works after loading another map
    // or restarting the editor. Paste is offset (+5m per paste).
    string ClipboardPath => ProjectSettings.GlobalizePath("user://clipboard.json");

    int ItemIndexInKind(SelItem it) => it.Kind switch
    {
        "road" => _roads.IndexOf((RoadData)it.Obj),
        "prefab" => _prefabs.IndexOf((PrefabData)it.Obj),
        "patch" => _patches.IndexOf((PatchData)it.Obj),
        "model" => _placedAssets.IndexOf((PlacedAsset)it.Obj),
        "sign" => _signs.IndexOf((SignData)it.Obj),
        "trigger" => _triggers.IndexOf((TriggerData)it.Obj),
        "water" => _waters.IndexOf((WaterData)it.Obj),
        "crossing" => _crossings.IndexOf((CrossingData)it.Obj),
        "terrain" => _terrains.IndexOf((TerrainData)it.Obj),
        _ => _objectsRoot.GetChildren().OfType<StaticBody3D>()
                 .ToList().IndexOf((StaticBody3D)it.Obj),
    };

    bool CopySelectionToClipboard()
    {
        var items = EffectiveSelection();
        if (items.Count == 0)
        {
            SetStatus("Copy: age kichu select koro (model/sign/trigger/water/box/prefab/patch).");
            return false;
        }
        var full = JsonSerializer.Deserialize<MapDto>(Snapshot());
        var clip = new MapDto { Name = "BD Map Clipboard", AssetDefs = full.AssetDefs };
        foreach (var it in items)
        {
            int i = ItemIndexInKind(it);
            if (i < 0) continue;
            switch (it.Kind)
            {
                case "road": clip.Roads.Add(full.Roads[i]); break;
                case "prefab": clip.Prefabs.Add(full.Prefabs[i]); break;
                case "patch": clip.Patches.Add(full.Patches[i]); break;
                case "model": clip.PlacedAssets.Add(full.PlacedAssets[i]); break;
                case "sign": clip.Signs.Add(full.Signs[i]); break;
                case "trigger": clip.Triggers.Add(full.Triggers[i]); break;
                case "water": clip.Waters.Add(full.Waters[i]); break;
                case "crossing": clip.Crossings.Add(full.Crossings[i]); break;
                case "terrain": clip.Terrains.Add(full.Terrains[i]); break;
                default: clip.Objects.Add(full.Objects[i]); break;
            }
        }
        File.WriteAllText(ClipboardPath, JsonSerializer.Serialize(clip,
            new JsonSerializerOptions { WriteIndented = true }));
        _pasteCount = 0;
        SetStatus($"Copied {items.Count} item(s) to clipboard - Ctrl+V paste (onno map / restart-er poreo kaj korbe).");
        return true;
    }

    PlacedAsset PasteClipboard()
    {
        if (!File.Exists(ClipboardPath))
        {
            SetStatus("Paste: clipboard faka - age select kore Ctrl+C.");
            return null;
        }
        MapDto clip;
        try { clip = JsonSerializer.Deserialize<MapDto>(File.ReadAllText(ClipboardPath)); }
        catch (Exception ex)
        {
            SetStatus("Paste FAILED (clipboard file kharap): " + ex.Message);
            return null;
        }
        if (clip == null) return null;
        clip.Objects ??= new(); clip.Roads ??= new(); clip.Patches ??= new();
        clip.Prefabs ??= new(); clip.AssetDefs ??= new();
        clip.PlacedAssets ??= new(); clip.Signs ??= new();
        clip.Triggers ??= new(); clip.Waters ??= new(); clip.Crossings ??= new();
        clip.Terrains ??= new();
        // Asset defs travel with the clipboard so models paste into a map
        // that never had them.
        foreach (var d in clip.AssetDefs)
            if (_assetDefs.All(x => x.Name != d.Name))
            {
                var def = new AssetDef
                {
                    Name = d.Name, Category = d.Category, RelPath = d.RelPath,
                    Format = d.Format, Scale = d.Scale,
                    TexturePath = d.TexturePath ?? "", TintHex = d.Tint ?? "",
                    TexScale = d.TexScale == 0 ? 1 : d.TexScale,
                    EntryPoint = d.Entry != null ? V(d.Entry) : Vector3.Zero,
                    ExitPoint = d.Exit != null ? V(d.Exit) : Vector3.Zero,
                    HasEntry = d.Entry != null, HasExit = d.Exit != null,
                    Lod1Name = d.Lod1Name ?? "", Lod2Name = d.Lod2Name ?? "",
                    Lod1Dist = d.Lod1Dist <= 0 ? 120f : d.Lod1Dist,
                    Lod2Dist = d.Lod2Dist <= 0 ? 300f : d.Lod2Dist,
                    PivotOffset = V(d.Pivot),
                    FileHash = d.FileHash ?? "",
                    FileModifiedUtc = d.FileModifiedUtc ?? "",
                    FileSize = d.FileSize
                };
                if (d.MaterialSlots != null)
                    foreach (var slot in d.MaterialSlots)
                        def.MaterialSlots.Add(new MaterialSlot
                        {
                            Index = slot.Index,
                            TexturePath = slot.TexturePath ?? "",
                            TintHex = slot.Tint ?? ""
                        });
                if (d.Points != null)
                    foreach (var pt in d.Points)
                        def.Points.Add(new ConnectionPoint
                            { Name = pt.Name, Kind = pt.Kind, Pos = V(pt.Pos) });
                if (def.Points.Count > 0) SyncFromPoints(def);
                else SyncLegacyPoints(def);
                _assetDefs.Add(def);
            }
        PushUndo();
        _pasteCount++;
        var off = new Vector3(5f * _pasteCount, 0, 5f * _pasteCount);
        var groupMap = new Dictionary<string, string>();
        string RemapGroup(string g)
        {
            if (string.IsNullOrEmpty(g)) return "";
            if (!groupMap.TryGetValue(g, out var ng))
                groupMap[g] = ng = NewGroupId();
            return ng;
        }
        var pasted = new List<SelItem>();
        PlacedAsset firstModel = null;
        foreach (var d in clip.Objects)
        {
            var col = d.Color != null && d.Color.Length >= 3
                ? new Color(d.Color[0], d.Color[1], d.Color[2])
                : new Color(0.6f, 0.65f, 0.75f);
            var o = MakeBox((d.Name ?? "Box") + "_copy", V(d.BoxSize),
                V(d.Pos) + off, col, d.ItemType ?? "Model");
            o.GlobalRotationDegrees = V(d.Rot);
            o.Scale = V(d.Scale);
            SetBoxFlags(o, false, false, d.Layer, RemapGroup(d.GroupId));
            pasted.Add(SelBox(o));
        }
        foreach (var d in clip.Roads)
        {
            var road = new RoadData
            {
                Name = (d.Name ?? "Road") + "_copy", Width = d.Width,
                Nodes = (d.Nodes ?? new()).Select(n => V(n) + off).ToList(),
                TerrainSize = d.TerrainSize,
                TerrainProfile = d.TerrainProfile ?? "Plain",
                TerrainMaterial = d.TerrainMaterial ?? "Grass",
                SidewalkWidth = d.SidewalkWidth,
                VegetationDensity = d.VegetationDensity, Railing = d.Railing,
                Bridge = d.Bridge, BridgeHeight = d.BridgeHeight,
                BridgeType = d.BridgeType ?? "Beam",
                RailingType = d.RailingType ?? "W-Beam",
                DividerType = d.DividerType ?? "None",
                Surface = d.Surface ?? "Asphalt",
                CustomTexture = d.CustomTexture ?? "", TintHex = d.Tint ?? "",
                TexScale = d.TexScale == 0 ? 1 : d.TexScale,
                TerrainTexture = d.TerrainTexture ?? "",
                TerrainTintHex = d.TerrainTint ?? "",
                TerrainTexScale = d.TerrainTexScale == 0 ? 1 : d.TerrainTexScale,
                SideObjectName = d.SideObjectName ?? "",
                SideSpacing = d.SideSpacing == 0 ? 25 : d.SideSpacing,
                SideOffset = d.SideOffset,
                SideScale = d.SideScale == 0 ? 1 : d.SideScale,
                SideRotation = d.SideRotation, SideMode = d.SideMode ?? "Both",
                SideFaceRoad = d.SideFaceRoad, SideJitter = d.SideJitter,
                Flags = d.Flags ?? "",
                ViewDistance = d.ViewDistance == 0 ? 800 : d.ViewDistance,
                MarkCenter = d.MarkCenter ?? "Solid",
                MarkCenterColor = d.MarkCenterColor ?? "Yellow",
                MarkEdge = d.MarkEdge, MarkEdgeColor = d.MarkEdgeColor ?? "White",
                MarkLanes = d.MarkLanes, MarkArrows = d.MarkArrows ?? "None",
                MarkArrowInterval = d.MarkArrowInterval == 0 ? 50 : d.MarkArrowInterval,
                MarkStopLine = d.MarkStopLine,
                LaneCount = d.LaneCount, LaneWidth = d.LaneWidth == 0 ? 3.5f : d.LaneWidth,
                ShoulderWidth = d.ShoulderWidth, WidthFromLanes = d.WidthFromLanes,
                LaneArrowsPerLane = d.LaneArrowsPerLane,
                BankAngleDeg = d.BankAngleDeg, AutoBank = d.AutoBank,
                Layer = NormLayer(d.Layer), GroupId = RemapGroup(d.GroupId)
            };
            _roads.Add(road);
            pasted.Add(SelRoad(road));
        }
        foreach (var d in clip.Patches)
        {
            var pa = new PatchData
            {
                Name = (d.Name ?? "Patch") + "_copy", Center = V(d.Center) + off,
                SizeX = d.SizeX, SizeZ = d.SizeZ, RotationY = d.RotationY,
                Heights = d.Heights != null && d.Heights.Length == 9
                    ? d.Heights : new float[9],
                MaterialName = d.MaterialName ?? "Grass",
                VegetationDensity = d.VegetationDensity,
                Tessellation = d.Tessellation == 0 ? 20 : d.Tessellation,
                NoisePower = d.NoisePower,
                CustomTexture = d.CustomTexture ?? "", TintHex = d.Tint ?? "",
                TexScale = d.TexScale == 0 ? 1 : d.TexScale,
                Layer = NormLayer(d.Layer), GroupId = RemapGroup(d.GroupId)
            };
            _patches.Add(pa);
            pasted.Add(SelPatch(pa));
        }
        foreach (var d in clip.Prefabs)
        {
            var pf = new PrefabData
            {
                Name = (d.Name ?? "Prefab") + "_copy", Type = d.Type ?? "Cross",
                Center = V(d.Center) + off, RotationY = d.RotationY,
                ArmLength = d.ArmLength, RoadWidth = d.RoadWidth,
                Semaphores = d.Semaphores,
                NodeTerrainSize = d.NodeTerrainSize != null
                    && d.NodeTerrainSize.Length == 4
                    ? d.NodeTerrainSize : new float[] { 10, 10, 10, 10 },
                Surface = d.Surface ?? "Asphalt",
                CustomTexture = d.CustomTexture ?? "", TintHex = d.Tint ?? "",
                TexScale = d.TexScale == 0 ? 1 : d.TexScale,
                Layer = NormLayer(d.Layer), GroupId = RemapGroup(d.GroupId)
            };
            _prefabs.Add(pf);
            pasted.Add(SelPrefab(pf));
        }
        foreach (var d in clip.PlacedAssets)
        {
            var def = _assetDefs.FirstOrDefault(x => x.Name == d.DefName);
            if (def == null) continue;
            var placed = PlaceAsset(def, V(d.Pos) + off, d.RotY, d.Scale,
                d.TexturePath ?? "", d.Tint ?? "", d.TexScale);
            if (placed == null) continue;
            placed.Layer = NormLayer(d.Layer);
            placed.GroupId = RemapGroup(d.GroupId);
            firstModel ??= placed;
            pasted.Add(SelModel(placed));
        }
        foreach (var d in clip.Signs)
        {
            var sign = new SignData
            {
                Pos = V(d.Pos) + off, RotY = d.RotY, Text = d.Text ?? "Sign",
                TexturePath = d.TexturePath ?? "", TintHex = d.Tint ?? "",
                TexScale = d.TexScale == 0 ? 1 : d.TexScale,
                Layer = NormLayer(d.Layer), GroupId = RemapGroup(d.GroupId)
            };
            _signs.Add(sign); RebuildSign(sign);
            pasted.Add(SelSign(sign));
        }
        foreach (var d in clip.Triggers)
        {
            var trigger = new TriggerData
            {
                Name = (d.Name ?? "Trigger") + "_copy", Type = d.Type ?? "Area",
                Pos = V(d.Pos) + off,
                Size = d.Size != null ? V(d.Size) : new Vector3(20, 6, 20),
                RotY = d.RotY, Layer = NormLayer(d.Layer),
                GroupId = RemapGroup(d.GroupId)
            };
            _triggers.Add(trigger); RebuildTrigger(trigger);
            pasted.Add(SelTrigger(trigger));
        }
        foreach (var d in clip.Waters)
        {
            var water = new WaterData
            {
                Name = (d.Name ?? "Water") + "_copy", Preset = d.Preset ?? "Pond",
                Pos = V(d.Pos) + off,
                SizeX = d.SizeX == 0 ? 40 : d.SizeX,
                SizeZ = d.SizeZ == 0 ? 30 : d.SizeZ,
                RotY = d.RotY, WaveSpeed = d.WaveSpeed,
                WaveHeight = d.WaveHeight, Layer = NormLayer(d.Layer),
                GroupId = RemapGroup(d.GroupId)
            };
            _waters.Add(water); RebuildWater(water);
            pasted.Add(SelWater(water));
        }
        foreach (var d in clip.Crossings)
        {
            var crossing = new CrossingData
            {
                Pos = V(d.Pos) + off, RotY = d.RotY,
                Width = d.Width == 0 ? 7 : d.Width,
                Length = d.Length == 0 ? 3 : d.Length,
                Layer = NormLayer(d.Layer), GroupId = RemapGroup(d.GroupId)
            };
            _crossings.Add(crossing); RebuildCrossing(crossing);
            pasted.Add(SelCrossing(crossing));
        }
        foreach (var d in clip.Terrains)
        {
            var terrain = TerrainFromDto(d);
            terrain.Name = (d.Name ?? "Terrain") + "_copy";
            terrain.Center += off;
            terrain.Layer = NormLayer(d.Layer);
            terrain.GroupId = RemapGroup(d.GroupId);
            terrain.Hidden = false; terrain.Locked = false;
            _terrains.Add(terrain);
            RebuildTerrain(terrain);
            pasted.Add(SelTerrain(terrain));
        }
        RebuildRoads(); RebuildPatches(); RebuildPrefabs();
        RefreshAssetList();
        UpdateStreaming(true); MarkDirty(); MarkHierarchyDirty();
        SetMultiSelection(pasted, announce: false);
        SetStatus($"Pasted {pasted.Count} item(s) from clipboard (+{off.X:0}m offset).");
        return firstModel;
    }

    // ------------------------------------------------------------ hierarchy UI
    Panel _hierarchyPanel;
    LineEdit _hierarchySearch;
    VBoxContainer _hierarchyList;
    Label _hierarchyCount;
    bool _hierarchyDirty = true;
    int _hierarchyRowCount;
    readonly List<Button> _layerButtons = new();

    void MarkHierarchyDirty() => _hierarchyDirty = true;

    void ToggleHierarchy(bool? force = null)
    {
        if (_hierarchyPanel == null) return;
        _hierarchyPanel.Visible = force ?? !_hierarchyPanel.Visible;
        if (_hierarchyPanel.Visible) RefreshHierarchy();
        SetStatus(_hierarchyPanel.Visible
            ? "Hierarchy open - click select, Shift+click multi, double-click focus, Eye/Lock/Layer per row."
            : "Hierarchy closed.");
    }

    Button SmallBtn(string text, Vector2 pos, Vector2 size, Node parent,
        Action act, string tip = null, int fontSize = 11)
    {
        var b = new Button
        {
            Text = text, Position = pos, Size = size,
            TooltipText = tip ?? text
        };
        b.AddThemeFontSizeOverride("font_size", fontSize);
        b.Pressed += act;
        parent.AddChild(b);
        return b;
    }

    void BuildHierarchyUi(Control root)
    {
        _hierarchyPanel = MakePanel(new Rect2(308, 84, 340, 640));
        _hierarchyPanel.Visible = false;
        root.AddChild(_hierarchyPanel);
        MakeHeader("HIERARCHY", new Vector2(10, 8), _hierarchyPanel);
        SmallBtn("X", new Vector2(300, 4), new Vector2(32, 28),
            _hierarchyPanel, () => ToggleHierarchy(false), "Close hierarchy");
        _hierarchySearch = new LineEdit
        {
            Position = new Vector2(10, 38), Size = new Vector2(320, 30),
            PlaceholderText = "Search hierarchy..."
        };
        _hierarchySearch.TextChanged += _ => RefreshHierarchy();
        _hierarchyPanel.AddChild(_hierarchySearch);

        MakeLabel("Layers (pressed = visible):", new Vector2(10, 74),
            _hierarchyPanel, 11);
        for (int i = 0; i < LayerNames.Length; i++)
        {
            string layer = LayerNames[i];
            var b = SmallBtn(layer,
                new Vector2(10 + (i % 4) * 81, 94 + (i / 4) * 28),
                new Vector2(78, 25), _hierarchyPanel, () =>
                {
                    _layerVisible[layer] = !_layerVisible[layer];
                    UpdateStreaming(true);
                    MarkHierarchyDirty();
                    SetStatus($"Layer {layer}: {(_layerVisible[layer] ? "visible" : "hidden")}.");
                }, $"Show/hide layer {layer}", 10);
            b.ToggleMode = true;
            b.SetPressedNoSignal(true);
            _layerButtons.Add(b);
        }

        MakeLabel("Align / distribute selected:", new Vector2(10, 154),
            _hierarchyPanel, 11);
        var aligns = new[] { ("Left", "left"), ("Cen X", "centerX"),
            ("Right", "right"), ("Top", "top"), ("Cen Z", "centerZ"),
            ("Bottom", "bottom") };
        for (int i = 0; i < aligns.Length; i++)
        {
            var (label, mode) = aligns[i];
            SmallBtn(label, new Vector2(10 + i * 54, 174),
                new Vector2(51, 25), _hierarchyPanel,
                () => AlignSelection(mode), $"Align {mode}", 10);
        }
        SmallBtn("Dist H", new Vector2(10, 203), new Vector2(78, 25),
            _hierarchyPanel, () => DistributeSelection(true),
            "Distribute horizontally (equal X spacing)", 10);
        SmallBtn("Dist V", new Vector2(91, 203), new Vector2(78, 25),
            _hierarchyPanel, () => DistributeSelection(false),
            "Distribute vertically (equal Z spacing)", 10);
        SmallBtn("Group", new Vector2(172, 203), new Vector2(78, 25),
            _hierarchyPanel, GroupSelection, "Group selected (Ctrl+G)", 10);
        SmallBtn("Ungroup", new Vector2(253, 203), new Vector2(78, 25),
            _hierarchyPanel, UngroupSelection,
            "Ungroup selected (Ctrl+Shift+G)", 10);

        var scroll = new ScrollContainer
        {
            Position = new Vector2(10, 234), Size = new Vector2(320, 372),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        _hierarchyPanel.AddChild(scroll);
        _hierarchyList = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        _hierarchyList.AddThemeConstantOverride("separation", 2);
        scroll.AddChild(_hierarchyList);
        _hierarchyCount = MakeLabel("", new Vector2(10, 612),
            _hierarchyPanel, 11);
    }

    void RefreshHierarchy()
    {
        if (_hierarchyList == null) return;
        _hierarchyDirty = false;
        foreach (var c in _hierarchyList.GetChildren())
        { _hierarchyList.RemoveChild(c); c.Free(); }
        for (int i = 0; i < _layerButtons.Count && i < LayerNames.Length; i++)
            _layerButtons[i].SetPressedNoSignal(_layerVisible[LayerNames[i]]);
        string filter = (_hierarchySearch?.Text ?? "").Trim();
        var all = AllSelItems();
        var selected = EffectiveSelection();
        _hierarchyRowCount = 0;
        foreach (var kind in new[] { "road", "prefab", "patch", "model",
                     "sign", "trigger", "water", "crossing", "box" })
        {
            var items = all.Where(i => i.Kind == kind).ToList();
            var shown = filter == "" ? items
                : items.Where(i => ItemName(i).Contains(filter,
                    StringComparison.OrdinalIgnoreCase)).ToList();
            if (shown.Count == 0) continue;
            var header = new Label
            {
                Text = $"{ItemGroupTitle(kind)} ({items.Count})"
            };
            header.AddThemeFontSizeOverride("font_size", 12);
            header.AddThemeColorOverride("font_color", UiAccent);
            _hierarchyList.AddChild(header);
            foreach (var it in shown)
            {
                _hierarchyRowCount++;
                _hierarchyList.AddChild(BuildHierarchyRow(it,
                    items.IndexOf(it), selected.Contains(it)));
            }
        }
        if (_hierarchyCount != null)
            _hierarchyCount.Text =
                $"{_hierarchyRowCount} shown / {all.Count} items, " +
                $"{selected.Count} selected";
    }

    Control BuildHierarchyRow(SelItem it, int indexInKind, bool isSelected)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 3);
        string suffix = ItemGroup(it) != "" ? " [grp]" : "";
        var nameBtn = new Button
        {
            Text = $"{ItemName(it)} #{indexInKind}{suffix}",
            TooltipText = $"{ItemGroupTitle(it.Kind)} - click select, " +
                "Shift+click multi, double-click focus camera",
            Alignment = HorizontalAlignment.Left,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(128, 24)
        };
        nameBtn.AddThemeFontSizeOverride("font_size", 11);
        if (isSelected)
        {
            nameBtn.AddThemeStyleboxOverride("normal",
                UiBox(UiAccentDark, UiAccent, 4, 6, 3));
            nameBtn.AddThemeColorOverride("font_color", Colors.White);
        }
        else if (ItemHidden(it) || !ItemEditorVisible(it))
            nameBtn.AddThemeColorOverride("font_color", UiMuted);
        nameBtn.Pressed += () => HierarchyRowClicked(it);
        nameBtn.GuiInput += ev =>
        {
            if (ev is InputEventMouseButton mb && mb.Pressed
                && mb.DoubleClick && mb.ButtonIndex == MouseButton.Left)
            {
                HierarchyRowClicked(it);
                FocusItem(it);
            }
        };
        row.AddChild(nameBtn);

        var eye = new Button
        {
            Text = "Eye", ToggleMode = true,
            TooltipText = "Show/hide in viewport (persisted)",
            CustomMinimumSize = new Vector2(40, 24)
        };
        eye.AddThemeFontSizeOverride("font_size", 10);
        eye.SetPressedNoSignal(!ItemHidden(it));
        eye.Pressed += () =>
        {
            PushUndo();
            SetItemFlags(it, hidden: !eye.ButtonPressed);
            UpdateStreaming(true); MarkDirty(); MarkHierarchyDirty();
            SetStatus($"{ItemName(it)}: {(ItemHidden(it) ? "hidden" : "visible")}.");
        };
        row.AddChild(eye);

        var lockBtn = new Button
        {
            Text = "Lock", ToggleMode = true,
            TooltipText = "Lock: not selectable/movable (persisted)",
            CustomMinimumSize = new Vector2(42, 24)
        };
        lockBtn.AddThemeFontSizeOverride("font_size", 10);
        lockBtn.SetPressedNoSignal(ItemLocked(it));
        lockBtn.Pressed += () =>
        {
            PushUndo();
            SetItemFlags(it, locked: lockBtn.ButtonPressed);
            if (lockBtn.ButtonPressed && _multiSel.Contains(it))
                SetMultiSelection(_multiSel.Where(x => !x.Equals(it)),
                    announce: false);
            MarkDirty(); MarkHierarchyDirty();
            SetStatus($"{ItemName(it)}: {(ItemLocked(it) ? "locked" : "unlocked")}.");
        };
        row.AddChild(lockBtn);

        var layerOpt = new OptionButton
        {
            TooltipText = "Layer",
            CustomMinimumSize = new Vector2(92, 24)
        };
        layerOpt.AddThemeFontSizeOverride("font_size", 10);
        foreach (var l in LayerNames) layerOpt.AddItem(l);
        layerOpt.Selected = Array.IndexOf(LayerNames, ItemLayer(it));
        layerOpt.ItemSelected += idx =>
        {
            PushUndo();
            SetItemFlags(it, layer: LayerNames[idx]);
            UpdateStreaming(true); MarkDirty(); MarkHierarchyDirty();
            SetStatus($"{ItemName(it)} layer = {LayerNames[idx]}.");
        };
        row.AddChild(layerOpt);
        return row;
    }

    void HierarchyRowClicked(SelItem it)
    {
        if (ItemLocked(it))
        {
            SetStatus($"{ItemName(it)} locked - Hierarchy Lock button diye unlock koro.");
            return;
        }
        if (Input.IsKeyPressed(Key.Shift))
        {
            var sel = EffectiveSelection();
            if (sel.Contains(it)) sel.Remove(it); else sel.Add(it);
            SetMultiSelection(sel);
            return;
        }
        string g = ItemGroup(it);
        if (g != "")
        {
            var members = AllSelItems()
                .Where(m => ItemGroup(m) == g && !ItemLocked(m)).ToList();
            if (members.Count > 1) { SetMultiSelection(members); return; }
        }
        SetMultiSelection(new[] { it });
    }

    // ------------------------------------------------------------ multi properties
    Panel _multiPropsPanel;
    Label _multiPropsCount;
    OptionButton _multiLayerOpt;

    void BuildMultiPropsUi(Control root)
    {
        _multiPropsPanel = MakePanel(new Rect2(1330, 74, 270, 792));
        _multiPropsPanel.Visible = false;
        root.AddChild(_multiPropsPanel);
        MakeHeader("MULTI-SELECTION", new Vector2(10, 8), _multiPropsPanel);
        _multiPropsCount = MakeLabel("", new Vector2(10, 38),
            _multiPropsPanel, 14);
        float y = 90;
        void RowPair(string a, Action actA, string b, Action actB)
        {
            SmallBtn(a, new Vector2(10, y), new Vector2(122, 30),
                _multiPropsPanel, actA, a, 12);
            SmallBtn(b, new Vector2(138, y), new Vector2(122, 30),
                _multiPropsPanel, actB, b, 12);
            y += 38;
        }
        RowPair("Delete", DeleteMultiSelection,
            "Duplicate", DuplicateMultiSelection);
        RowPair("Hide", () => SetSelectionHidden(true),
            "Show", () => SetSelectionHidden(false));
        RowPair("Lock", () => SetSelectionLocked(true),
            "Unlock", () => SetSelectionLocked(false));
        RowPair("Group", GroupSelection, "Ungroup", UngroupSelection);
        RowPair("Copy", () => CopySelectionToClipboard(),
            "Paste", () => PasteClipboard());
        MakeLabel("Layer:", new Vector2(10, y + 4), _multiPropsPanel, 12);
        _multiLayerOpt = new OptionButton
        {
            Position = new Vector2(70, y), Size = new Vector2(120, 30)
        };
        foreach (var l in LayerNames) _multiLayerOpt.AddItem(l);
        _multiPropsPanel.AddChild(_multiLayerOpt);
        SmallBtn("Apply", new Vector2(196, y), new Vector2(64, 30),
            _multiPropsPanel,
            () => SetSelectionLayer(LayerNames[_multiLayerOpt.Selected]),
            "Apply layer to all selected", 12);
        y += 44;
        MakeLabel("Align:", new Vector2(10, y), _multiPropsPanel, 12);
        y += 24;
        var aligns = new[] { ("Left", "left"), ("Cen X", "centerX"),
            ("Right", "right"), ("Top", "top"), ("Cen Z", "centerZ"),
            ("Bottom", "bottom") };
        for (int i = 0; i < aligns.Length; i++)
        {
            var (label, mode) = aligns[i];
            SmallBtn(label, new Vector2(10 + (i % 3) * 85, y + (i / 3) * 36),
                new Vector2(80, 30), _multiPropsPanel,
                () => AlignSelection(mode), $"Align {mode}", 11);
        }
        y += 80;
        RowPair("Dist H", () => DistributeSelection(true),
            "Dist V", () => DistributeSelection(false));
        MakeLabel("Drag / RGB arrow = move all\nF = focus  Esc = deselect\n" +
                  "Shift+click = add/remove",
            new Vector2(10, y + 6), _multiPropsPanel, 12);
    }

    void RefreshMultiProps()
    {
        if (_multiPropsPanel == null) return;
        _multiPropsPanel.Visible = _multiSel.Count > 1;
        if (_multiSel.Count > 1 && _multiPropsCount != null)
        {
            var kinds = _multiSel.GroupBy(i => ItemGroupTitle(i.Kind))
                .Select(g => $"{g.Key} {g.Count()}");
            _multiPropsCount.Text =
                $"{_multiSel.Count} items selected\n{string.Join(", ", kinds)}";
            var layers = _multiSel.Select(ItemLayer).Distinct().ToList();
            if (layers.Count == 1 && _multiLayerOpt != null)
                _multiLayerOpt.Selected =
                    Array.IndexOf(LayerNames, layers[0]);
        }
    }

    // ------------------------------------------------------------ camera (Phase 2)
    bool _ortho;
    float _camSpeed = 1f;
    bool _showOriginAxes = true;
    Node3D _originAxes;

    float CameraSpeedFactor(bool shift, bool alt) =>
        _camSpeed * (shift ? 3f : alt ? 0.3f : 1f);

    void ToggleOrtho()
    {
        _ortho = !_ortho;
        UpdateCamera();
        SetStatus(_ortho
            ? "Orthographic camera ON (O = perspective). Wheel zoom = size change."
            : "Perspective camera (O = orthographic).");
    }

    // Top/Front/Side/Bottom. Bookmarks (1/2/3, Ctrl+1/2/3) untouched:
    // these are Alt+1/2/3/4 + View menu.
    void SetCameraView(string view)
    {
        switch (view)
        {
            case "Top": _camYaw = 0f; _camPitch = -1.52f;
                _camDist = Mathf.Max(_camDist, 90f); break;
            case "Front": _camYaw = 0f; _camPitch = 0f; break;
            case "Side": _camYaw = Mathf.Pi / 2f; _camPitch = 0f; break;
            case "Bottom": _camYaw = 0f; _camPitch = 1.52f;
                _camDist = Mathf.Max(_camDist, 90f); break;
        }
        UpdateCamera();
        UpdateStreaming(true);
        SetStatus($"{view} view{(_ortho ? " (orthographic)" : "")} - RMB orbit, F focus selected.");
    }

    bool FramePositions(List<Vector3> positions)
    {
        if (positions.Count == 0) return false;
        var centroid = positions.Aggregate(Vector3.Zero, (a, p) => a + p)
                       / positions.Count;
        float spread = positions.Max(p => p.DistanceTo(centroid));
        _camTarget = centroid;
        _camDist = Mathf.Clamp(spread * 2.4f + 28f, 28f, 500f);
        UpdateCamera();
        UpdateStreaming(true);
        return true;
    }

    bool FocusSelected()
    {
        var items = EffectiveSelection();
        var positions = items.Select(ItemPos).ToList();
        if (positions.Count == 0 && _gizmoGet != null)
            positions.Add(_gizmoGet());
        if (!FramePositions(positions))
        {
            SetStatus("Focus: age kichu select koro, tarpor F.");
            return false;
        }
        SetStatus(items.Count > 1
            ? $"Focused {_multiSel.Count} items (centroid {_camTarget.X:0}, {_camTarget.Z:0})."
            : $"Focused {(_gizmoLabel != "" ? _gizmoLabel : "selection")} ({_camTarget.X:0}, {_camTarget.Z:0}).");
        return true;
    }

    void FocusItem(SelItem it)
    {
        FramePositions(new List<Vector3> { ItemPos(it) });
        SetStatus($"Focused {ItemName(it)} ({ItemPos(it).X:0}, {ItemPos(it).Z:0}).");
    }

    // World-origin RGB axes (X red / Y green / Z blue). Editor-only:
    // child of Main, never in an export root.
    void BuildOriginAxes()
    {
        _originAxes = new Node3D { Name = "OriginAxes", Visible = _showOriginAxes };
        AddChild(_originAxes);
        var axes = new[]
        {
            (Vector3.Right, new Color(0.95f, 0.15f, 0.15f), "X"),
            (Vector3.Up, new Color(0.2f, 0.9f, 0.25f), "Y"),
            (Vector3.Back, new Color(0.2f, 0.45f, 1f), "Z"),
        };
        foreach (var (dir, color, label) in axes)
        {
            var mat = new StandardMaterial3D
            {
                AlbedoColor = color,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                NoDepthTest = true
            };
            var holder = new Node3D();
            holder.Basis = dir == Vector3.Right
                ? Basis.FromEuler(new Vector3(0, 0, -Mathf.Pi / 2f))
                : dir == Vector3.Back
                    ? Basis.FromEuler(new Vector3(Mathf.Pi / 2f, 0, 0))
                    : Basis.Identity;
            holder.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.09f,
                    BottomRadius = 0.09f, Height = 13f },
                Position = new Vector3(0, 6.5f, 0), MaterialOverride = mat,
                CustomAabb = new Aabb(-16, -16, -16, 32, 32, 32)
            });
            holder.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0f,
                    BottomRadius = 0.42f, Height = 1.6f },
                Position = new Vector3(0, 13.8f, 0), MaterialOverride = mat,
                CustomAabb = new Aabb(-16, -16, -16, 32, 32, 32)
            });
            _originAxes.AddChild(holder);
            _originAxes.AddChild(new Label3D
            {
                Text = label, Position = dir * 15.5f + Vector3.Up * 0.6f,
                FontSize = 128, PixelSize = 0.012f, Modulate = color,
                OutlineSize = 10, NoDepthTest = true,
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled
            });
        }
        _originAxes.AddChild(new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.45f, Height = 0.9f },
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = Colors.White,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                NoDepthTest = true
            }
        });
    }

    void ToggleOriginAxes()
    {
        _showOriginAxes = !_showOriginAxes;
        if (_originAxes != null) _originAxes.Visible = _showOriginAxes;
        SaveSettings();
        SetStatus($"Origin axes (RGB at 0,0,0): {(_showOriginAxes ? "on" : "off")}.");
    }

    // ------------------------------------------------------------ init / tick
    void InitProFeatures(Control root)
    {
        _multiMarkersRoot = new Node3D { Name = "MultiMarkers" };
        AddChild(_multiMarkersRoot);
        BuildOriginAxes();
        BuildHierarchyUi(root);
        BuildMultiPropsUi(root);
        _bandPanel = new Panel
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false
        };
        _bandPanel.AddThemeStyleboxOverride("panel",
            UiBox(new Color(0.10f, 0.72f, 0.62f, 0.16f), UiAccent, 2, 0, 0, 2));
        root.AddChild(_bandPanel);
    }

    // Per-frame: batched hierarchy refresh (only when dirty + visible),
    // marker tracking. Called from _Process.
    void TickProFeatures()
    {
        if (_hierarchyDirty && _hierarchyPanel != null
            && _hierarchyPanel.Visible)
            RefreshHierarchy();
        UpdateMultiMarkers();
    }

    // Screenshot hook: --show-hierarchy opens the panel with 3 demo
    // objects multi-selected (markers + status count visible).
    void ShowHierarchyDemo()
    {
        var picks = new List<SelItem>();
        foreach (var name in new[] { "bd_house", "bd_teastall", "bd_shop" })
        {
            var a = _placedAssets.FirstOrDefault(p => p.DefName == name);
            if (a != null) picks.Add(SelModel(a));
        }
        if (picks.Count < 3)
            foreach (var a in _placedAssets.Take(3 - picks.Count))
                picks.Add(SelModel(a));
        ToggleHierarchy(true);
        SetMultiSelection(picks);
        _camTarget = MultiCentroid();
        _camDist = 95f;
        _camYaw = -0.7f;
        _camPitch = -0.55f;
        UpdateCamera();
        RefreshHierarchy();
        SetStatus($"Selected {_multiSel.Count} items: " +
                  string.Join(", ", picks.Select(ItemName)) +
                  " - Hierarchy open, Shift+click add/remove.");
    }

    // ------------------------------------------------------------ MCP helpers
    SelItem SelItemByKindIndex(string kind, int index)
    {
        kind = (kind ?? "").ToLowerInvariant();
        return kind switch
        {
            "road" => index >= 0 && index < _roads.Count
                ? SelRoad(_roads[index]) : null,
            "prefab" => index >= 0 && index < _prefabs.Count
                ? SelPrefab(_prefabs[index]) : null,
            "patch" => index >= 0 && index < _patches.Count
                ? SelPatch(_patches[index]) : null,
            "model" => index >= 0 && index < _placedAssets.Count
                ? SelModel(_placedAssets[index]) : null,
            "sign" => index >= 0 && index < _signs.Count
                ? SelSign(_signs[index]) : null,
            "trigger" => index >= 0 && index < _triggers.Count
                ? SelTrigger(_triggers[index]) : null,
            "water" => index >= 0 && index < _waters.Count
                ? SelWater(_waters[index]) : null,
            "crossing" => index >= 0 && index < _crossings.Count
                ? SelCrossing(_crossings[index]) : null,
            "terrain" => index >= 0 && index < _terrains.Count
                ? SelTerrain(_terrains[index]) : null,
            "box" => AllSelItems().Where(i => i.Kind == "box")
                .ElementAtOrDefault(index),
            _ => null,
        };
    }

    Dictionary<string, object> ItemFlagsInfo(SelItem it) => new()
    {
        ["kind"] = it.Kind, ["index"] = ItemIndexInKind(it),
        ["name"] = ItemName(it), ["pos"] = Arr(ItemPos(it)),
        ["layer"] = ItemLayer(it), ["hidden"] = ItemHidden(it),
        ["locked"] = ItemLocked(it), ["group"] = ItemGroup(it),
    };
}
