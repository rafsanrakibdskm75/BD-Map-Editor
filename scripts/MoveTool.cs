using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// v2.15.0: unified pick + drag for the Select/Move/Rotate/Scale tools.
//
// Root cause of "click dis but move tool kaj kora na": picking was split by
// item type. Road nodes were only draggable for the road currently being
// drawn and only in Road item mode; placed models only in Select/Model mode;
// prefabs/patches only in their own modes. With the default Select item +
// Move tool, clicking a (finished) road node fell through to the physics
// Pick(), roads have no collider, so nothing was selected, no gizmo arrows
// appeared and dragging did nothing. The Move/Rotate/Scale tools now pick
// ANY editable point/object regardless of item type, attach the RGB gizmo,
// and drag it; empty-ground clicks in those tools no longer fall through to
// item placement (e.g. adding road nodes while trying to move something).
public partial class Main
{
    // Active generic drag (tool drag). Legacy per-type drag flags below are
    // still used by placement-mode drags; EndDrag/CancelDrag clear ALL of
    // them (before v2.15 the release handler only cleared flags when one of
    // a subset was set, so a gizmo-only or asset-only drag stayed stuck on).
    bool _toolDragging;
    string _toolDragLabel = "";
    Vector2 _toolDragStartMouse;
    Action<Vector2> _toolDragMotion;
    Action _toolDragRestore;

    bool AnyDragActive =>
        _toolDragging || _dragging || _dragNodeIndex >= 0 || _dragPatchPoint >= 0 ||
        _dragPatchCenter || _dragPrefab || _dragAsset || _dragSign ||
        _dragTrigger || _dragWater || _gizmoAxis >= 0 || _brushDragging;

    void BeginToolDrag(string label, Vector2 mouse,
        Action<Vector2> motion, Action restore)
    {
        PushUndo();
        _toolDragging = true;
        _toolDragLabel = label;
        _toolDragStartMouse = mouse;
        _toolDragMotion = motion;
        _toolDragRestore = restore;
    }

    bool ToolDragMotion(Vector2 mouse)
    {
        if (!_toolDragging || _toolDragMotion == null) return false;
        _toolDragMotion(mouse);
        UpdateGizmo();
        RefreshProps();
        return true;
    }

    void EndDrag()
    {
        bool was = AnyDragActive;
        _toolDragging = false;
        _toolDragMotion = null;
        _toolDragRestore = null;
        _dragging = false;
        _dragNodeIndex = -1;
        _dragPatchPoint = -1;
        _dragPatchCenter = false;
        _dragPrefab = false;
        _dragAsset = false;
        _dragSign = false;
        _dragTrigger = false;
        _dragWater = false;
        _brushDragging = false;
        _gizmoAxis = -1;
        if (was) RefreshProps();
    }

    // Esc while dragging: restore the pre-drag state (the undo snapshot
    // pushed at drag start) and drop that snapshot so Ctrl+Z stays sane.
    bool CancelDrag()
    {
        if (!AnyDragActive) return false;
        if (_toolDragRestore != null)
        {
            _toolDragRestore();
            if (_undo.Count > 0) _undo.RemoveAt(_undo.Count - 1);
        }
        else if (_undo.Count > 0)
        {
            // legacy/gizmo drag: restore from its PushUndo snapshot
            var s = _undo[^1];
            _undo.RemoveAt(_undo.Count - 1);
            Restore(s);
        }
        EndDrag();
        RebuildRoads(); RebuildPatches(); RebuildPrefabs();
        SetStatus("Drag cancelled (Esc) - ager position fire geche.");
        return true;
    }

    void ClearSelections()
    {
        ClearMultiSelection(silent: true);
        _selectedAsset = null;
        _selectedSign = null;
        _selectedTrigger = null;
        _selectedWater = null;
        _selectedCrossing = null;
        _selectedTerrain = null;
        if (_selected != null) Select(null);
    }

    // Ground-plane drag helper: move `start` by the mouse delta projected on
    // the horizontal plane at start.Y (height preserved, unlike the old
    // per-type drags that forced Y=0 and dropped bridge objects to ground).
    Vector3 GroundDragPos(Vector2 mouse, Vector2 startMouse, Vector3 start)
    {
        var p = start + (GroundPoint(mouse, start.Y) - GroundPoint(startMouse, start.Y));
        p.X = Mathf.Snapped(p.X, _gridSnap);
        p.Z = Mathf.Snapped(p.Z, _gridSnap);
        p.Y = start.Y;
        return p;
    }

    float ToolRotateDelta(Vector2 mouse, Vector2 startMouse) =>
        Mathf.Snapped((mouse.X - startMouse.X) * 0.5f, _rotationSnap);

    float ToolScaleFactor(Vector2 mouse, Vector2 startMouse) =>
        Mathf.Clamp(1f + (startMouse.Y - mouse.Y) * 0.005f, 0.1f, 10f);

    // Pick the nearest editable point/object (screen-space, zoom
    // independent), select it, attach gizmo, and start the tool drag.
    // Returns false when nothing is within pick radius.
    bool TryPickEditable(Vector2 mouse, string onlyKind = null)
    {
        var candidates = new List<(float Score, Action Pick)>();

        void Add(string kind, Vector3 world, float radius, Action pick)
        {
            if (onlyKind != null && kind != onlyKind) return;
            float d = ScreenDist(world, mouse);
            if (d < radius) candidates.Add((d / radius, pick));
        }

        // Road nodes of ANY road (finished roads included - the bug case).
        foreach (var road in _roads)
        {
            if (!ItemEditorVisible(SelRoad(road)) || road.Locked) continue;
            for (int i = 0; i < road.Nodes.Count; i++)
            {
                var r = road; int idx = i;
                Add("road", r.Nodes[idx] + Vector3.Up * 0.4f, PointPickPx, () =>
                {
                    ClearSelections();
                    _currentRoad = r; _selNodeRoad = r; _selNodeIndex = idx;
                    UpdateNodeMarkers();
                    AttachGizmo(() => r.Nodes[idx],
                        p => { r.Nodes[idx] = p; RebuildRoadOnly(r); },
                        $"{r.Name} node {idx}");
                    var start = r.Nodes[idx];
                    float startWidth = r.Width;
                    BeginToolDrag($"{r.Name} node {idx}", mouse,
                        m =>
                        {
                            if (_tool == "Rotate")
                            {
                                SetStatus("Road node rotate hoy na - Move drag koro, ba Scale = road width.");
                                return;
                            }
                            if (_tool == "Scale")
                            {
                                r.Width = Mathf.Clamp(
                                    Mathf.Snapped(startWidth * ToolScaleFactor(m, _toolDragStartMouse), 0.5f),
                                    3f, 30f);
                                RebuildRoadOnly(r);
                                SetStatus($"{r.Name} width {r.Width:0.0}m (Scale drag)");
                                return;
                            }
                            if (Input.IsKeyPressed(Key.Shift))
                            {
                                var n = r.Nodes[idx];
                                n.Y = Mathf.Clamp(Mathf.Snapped(
                                    start.Y + (_toolDragStartMouse.Y - m.Y) * 0.05f, 0.5f), -5f, 40f);
                                r.Nodes[idx] = n;
                                SetStatus($"{r.Name} node {idx} height {n.Y:0.0}m (Shift+drag)");
                            }
                            else r.Nodes[idx] = GroundDragPos(m, _toolDragStartMouse, start);
                            RebuildRoadOnly(r);
                        },
                        () => { r.Nodes[idx] = start; r.Width = startWidth; RebuildRoadOnly(r); });
                    SetStatus($"{r.Name} node {idx} selected - drag move, RGB arrow axis move, Shift+drag height, Esc cancel.");
                });
            }
        }

        foreach (var pf in _prefabs)
        {
            if (!ItemEditorVisible(SelPrefab(pf)) || pf.Locked) continue;
            var p = pf;
            Add("prefab", p.Center + Vector3.Up * 0.8f, 44f, () =>
            {
                if (TryMultiMemberPick(SelPrefab(p), mouse)) return;
                ClearSelections();
                _currentPrefab = p;
                AttachGizmo(() => p.Center, v => { p.Center = v; RebuildPrefabs(); }, p.Name);
                var start = p.Center; float startRot = p.RotationY, startArm = p.ArmLength;
                BeginToolDrag(p.Name, mouse,
                    m =>
                    {
                        if (_tool == "Rotate") p.RotationY = startRot + ToolRotateDelta(m, _toolDragStartMouse);
                        else if (_tool == "Scale")
                            p.ArmLength = Mathf.Clamp(startArm * ToolScaleFactor(m, _toolDragStartMouse), 8f, 80f);
                        else p.Center = GroundDragPos(m, _toolDragStartMouse, start);
                        RebuildPrefabs();
                    },
                    () => { p.Center = start; p.RotationY = startRot; p.ArmLength = startArm; RebuildPrefabs(); });
                SetStatus($"{p.Name} selected - drag {_tool.ToLowerInvariant()}, RGB arrow axis move, Esc cancel.");
            });
        }

        foreach (var patch in _patches)
        {
            if (!ItemEditorVisible(SelPatch(patch)) || patch.Locked) continue;
            var pa = patch;
            for (int i = 0; i < 9; i++)
            {
                int idx = i;
                Add("patch", PatchPointWorld(pa, idx) + Vector3.Up * 0.3f, PointPickPx, () =>
                {
                    ClearSelections();
                    _currentPatch = pa;
                    AttachGizmo(() => PatchPointWorld(pa, idx),
                        v => { pa.Heights[idx] = Mathf.Clamp(v.Y - pa.Center.Y, -20f, 30f); RebuildPatches(); },
                        $"{pa.Name} point {idx}");
                    float startH = pa.Heights[idx];
                    BeginToolDrag($"{pa.Name} point {idx}", mouse,
                        m =>
                        {
                            pa.Heights[idx] = Mathf.Snapped(Mathf.Clamp(
                                startH + (_toolDragStartMouse.Y - m.Y) * 0.05f, -20f, 30f), 0.5f);
                            RebuildPatches();
                            SetStatus($"{pa.Name} point {idx} height {pa.Heights[idx]:0.0}m (mouse up/down)");
                        },
                        () => { pa.Heights[idx] = startH; RebuildPatches(); });
                    SetStatus($"{pa.Name} point {idx} selected - drag up/down = height, green arrow = height, Esc cancel.");
                });
            }
            Add("patch", pa.Center + Vector3.Up, 44f, () =>
            {
                if (TryMultiMemberPick(SelPatch(pa), mouse)) return;
                ClearSelections();
                _currentPatch = pa;
                AttachGizmo(() => pa.Center, v => { pa.Center = v; RebuildPatches(); }, pa.Name);
                var start = pa.Center; float startRot = pa.RotationY;
                float startX = pa.SizeX, startZ = pa.SizeZ;
                BeginToolDrag(pa.Name, mouse,
                    m =>
                    {
                        if (_tool == "Rotate") pa.RotationY = startRot + ToolRotateDelta(m, _toolDragStartMouse);
                        else if (_tool == "Scale")
                        {
                            float f = ToolScaleFactor(m, _toolDragStartMouse);
                            pa.SizeX = Mathf.Clamp(startX * f, 4f, 300f);
                            pa.SizeZ = Mathf.Clamp(startZ * f, 4f, 300f);
                        }
                        else pa.Center = GroundDragPos(m, _toolDragStartMouse, start);
                        RebuildPatches();
                    },
                    () => { pa.Center = start; pa.RotationY = startRot; pa.SizeX = startX; pa.SizeZ = startZ; RebuildPatches(); });
                SetStatus($"{pa.Name} selected - drag {_tool.ToLowerInvariant()}, RGB arrow axis move, Esc cancel.");
            });
        }

        foreach (var placed in _placedAssets)
        {
            if (placed.Node == null || !ItemEditorVisible(SelModel(placed))
                || placed.Locked) continue;
            var a = placed;
            Add("asset", a.Pos + Vector3.Up * 2f, ObjectPickPx, () =>
            {
                if (TryMultiMemberPick(SelModel(a), mouse)) return;
                ClearSelections();
                _selectedAsset = a;
                AttachGizmo(() => a.Pos, v => { a.Pos = v; a.Node.Position = v; }, a.DefName);
                var start = a.Pos; float startRot = a.RotY, startScale = a.Scale;
                BeginToolDrag(a.DefName, mouse,
                    m =>
                    {
                        if (_tool == "Rotate")
                        {
                            a.RotY = startRot + ToolRotateDelta(m, _toolDragStartMouse);
                            a.Node.RotationDegrees = new Vector3(0, a.RotY, 0);
                        }
                        else if (_tool == "Scale")
                        {
                            a.Scale = Mathf.Clamp(startScale * ToolScaleFactor(m, _toolDragStartMouse), 0.05f, 20f);
                            var def = _assetDefs.FirstOrDefault(d => d.Name == a.DefName);
                            float ds = def?.Scale ?? 1f;
                            a.Node.Scale = Vector3.One * (ds * a.Scale);
                        }
                        else { a.Pos = GroundDragPos(m, _toolDragStartMouse, start); a.Node.Position = a.Pos; }
                    },
                    () =>
                    {
                        a.Pos = start; a.RotY = startRot; a.Scale = startScale;
                        a.Node.Position = start;
                        a.Node.RotationDegrees = new Vector3(0, startRot, 0);
                        var def = _assetDefs.FirstOrDefault(d => d.Name == a.DefName);
                        a.Node.Scale = Vector3.One * ((def?.Scale ?? 1f) * startScale);
                    });
                SetStatus($"{a.DefName} selected - drag {_tool.ToLowerInvariant()}, RGB arrow axis move, R rotate, Del delete, Esc cancel.");
            });
        }

        foreach (var sign in _signs)
        {
            if (!ItemEditorVisible(SelSign(sign)) || sign.Locked) continue;
            var s = sign;
            Add("sign", s.Pos + Vector3.Up * 3f, ObjectPickPx, () =>
            {
                if (TryMultiMemberPick(SelSign(s), mouse)) return;
                ClearSelections();
                _selectedSign = s;
                AttachGizmo(() => s.Pos, v => { s.Pos = v; s.Node.Position = v; }, s.Text);
                if (_signTextEdit != null) _signTextEdit.Text = s.Text;
                if (_signPanel != null) _signPanel.Visible = true;
                var start = s.Pos; float startRot = s.RotY;
                BeginToolDrag(s.Text, mouse,
                    m =>
                    {
                        if (_tool == "Rotate")
                        {
                            s.RotY = startRot + ToolRotateDelta(m, _toolDragStartMouse);
                            s.Node.RotationDegrees = new Vector3(0, s.RotY, 0);
                        }
                        else if (_tool == "Scale") SetStatus("Sign scale nai - Move/Rotate use koro.");
                        else { s.Pos = GroundDragPos(m, _toolDragStartMouse, start); s.Node.Position = s.Pos; }
                    },
                    () => { s.Pos = start; s.RotY = startRot; s.Node.Position = start; s.Node.RotationDegrees = new Vector3(0, startRot, 0); });
                SetStatus($"Sign selected - drag {_tool.ToLowerInvariant()}, RGB arrow axis move, Esc cancel.");
            });
        }

        foreach (var trigger in _triggers)
        {
            if (!ItemEditorVisible(SelTrigger(trigger)) || trigger.Locked) continue;
            var t = trigger;
            Add("trigger", t.Pos + Vector3.Up * 4f, ObjectPickPx + 8f, () =>
            {
                if (TryMultiMemberPick(SelTrigger(t), mouse)) return;
                ClearSelections();
                _selectedTrigger = t;
                AttachGizmo(() => t.Pos, v => { t.Pos = v; t.Node.Position = v; }, t.Name);
                if (_triggerPanel != null) _triggerPanel.Visible = true;
                var start = t.Pos; float startRot = t.RotY; var startSize = t.Size;
                BeginToolDrag(t.Name, mouse,
                    m =>
                    {
                        if (_tool == "Rotate")
                        {
                            t.RotY = startRot + ToolRotateDelta(m, _toolDragStartMouse);
                            t.Node.RotationDegrees = new Vector3(0, t.RotY, 0);
                        }
                        else if (_tool == "Scale")
                        {
                            float f = ToolScaleFactor(m, _toolDragStartMouse);
                            t.Size = new Vector3(
                                Mathf.Clamp(startSize.X * f, 2f, 400f), startSize.Y,
                                Mathf.Clamp(startSize.Z * f, 2f, 400f));
                            RebuildTrigger(t);
                        }
                        else { t.Pos = GroundDragPos(m, _toolDragStartMouse, start); t.Node.Position = t.Pos; }
                    },
                    () => { t.Pos = start; t.RotY = startRot; t.Size = startSize; RebuildTrigger(t); });
                SetStatus($"{t.Name} selected - drag {_tool.ToLowerInvariant()}, RGB arrow axis move, Esc cancel.");
            });
        }

        foreach (var water in _waters)
        {
            if (!ItemEditorVisible(SelWater(water)) || water.Locked) continue;
            var w = water;
            Add("water", w.Pos + Vector3.Up * 1f, ObjectPickPx + 8f, () =>
            {
                if (TryMultiMemberPick(SelWater(w), mouse)) return;
                ClearSelections();
                _selectedWater = w;
                AttachGizmo(() => w.Pos, v => { w.Pos = v; w.Node.Position = v; }, w.Name);
                if (_waterPanel != null) _waterPanel.Visible = true;
                var start = w.Pos; float startRot = w.RotY;
                float startX = w.SizeX, startZ = w.SizeZ;
                BeginToolDrag(w.Name, mouse,
                    m =>
                    {
                        if (_tool == "Rotate")
                        {
                            w.RotY = startRot + ToolRotateDelta(m, _toolDragStartMouse);
                            w.Node.RotationDegrees = new Vector3(0, w.RotY, 0);
                        }
                        else if (_tool == "Scale")
                        {
                            float f = ToolScaleFactor(m, _toolDragStartMouse);
                            w.SizeX = Mathf.Clamp(startX * f, 2f, 600f);
                            w.SizeZ = Mathf.Clamp(startZ * f, 2f, 600f);
                            RebuildWater(w);
                        }
                        else { w.Pos = GroundDragPos(m, _toolDragStartMouse, start); w.Node.Position = w.Pos; }
                    },
                    () => { w.Pos = start; w.RotY = startRot; w.SizeX = startX; w.SizeZ = startZ; RebuildWater(w); });
                SetStatus($"{w.Name} selected - drag {_tool.ToLowerInvariant()}, RGB arrow axis move, Esc cancel.");
            });
        }

        foreach (var crossing in _crossings)
        {
            if (!ItemEditorVisible(SelCrossing(crossing)) || crossing.Locked) continue;
            var c = crossing;
            Add("crossing", c.Pos + Vector3.Up * 0.5f, ObjectPickPx, () =>
            {
                if (TryMultiMemberPick(SelCrossing(c), mouse)) return;
                ClearSelections();
                _selectedCrossing = c;
                AttachGizmo(() => c.Pos, v => { c.Pos = v; c.Node.Position = v; }, "Zebra crossing");
                var start = c.Pos; float startRot = c.RotY;
                BeginToolDrag("Zebra crossing", mouse,
                    m =>
                    {
                        if (_tool == "Rotate")
                        {
                            c.RotY = startRot + ToolRotateDelta(m, _toolDragStartMouse);
                            c.Node.RotationDegrees = new Vector3(0, c.RotY, 0);
                        }
                        else if (_tool == "Scale") SetStatus("Crossing scale nai - Move/Rotate use koro.");
                        else { c.Pos = GroundDragPos(m, _toolDragStartMouse, start); c.Node.Position = c.Pos; }
                    },
                    () => { c.Pos = start; c.RotY = startRot; c.Node.Position = start; c.Node.RotationDegrees = new Vector3(0, startRot, 0); });
                SetStatus("Zebra crossing selected - drag move, R rotate, Del delete, Esc cancel.");
            });
        }

        foreach (var terrain in _terrains)
        {
            if (!ItemEditorVisible(SelTerrain(terrain)) || terrain.Locked) continue;
            var t = terrain;
            Add("terrain", t.Center + Vector3.Up, 44f, () =>
            {
                if (TryMultiMemberPick(SelTerrain(t), mouse)) return;
                ClearSelections();
                _selectedTerrain = t;
                _currentTerrain = t;
                RefreshTerrainPanel();
                AttachGizmo(() => t.Center,
                    v => { SetItemPos(SelTerrain(t), v); }, t.Name);
                var start = t.Center; float startRot = t.RotationY;
                float startX = t.SizeX, startZ = t.SizeZ;
                BeginToolDrag(t.Name, mouse,
                    m =>
                    {
                        if (_tool == "Rotate")
                        {
                            t.RotationY = startRot + ToolRotateDelta(m, _toolDragStartMouse);
                            RebuildTerrain(t);
                        }
                        else if (_tool == "Scale")
                        {
                            float f = ToolScaleFactor(m, _toolDragStartMouse);
                            t.SizeX = Mathf.Clamp(startX * f, 10f, 4000f);
                            t.SizeZ = Mathf.Clamp(startZ * f, 10f, 4000f);
                            RebuildTerrain(t);
                        }
                        else SetItemPos(SelTerrain(t),
                            GroundDragPos(m, _toolDragStartMouse, start));
                        UpdateStreaming(true);
                    },
                    () =>
                    {
                        t.Center = start; t.RotationY = startRot;
                        t.SizeX = startX; t.SizeZ = startZ;
                        RebuildTerrain(t);
                    });
                SetStatus($"{t.Name} selected - drag {_tool.ToLowerInvariant()}, RGB arrow axis move, R rotate, Del delete, Esc cancel.");
            });
        }

        if (candidates.Count == 0) return false;
        candidates.Sort((a, b) => a.Score.CompareTo(b.Score));
        candidates[0].Pick();
        return true;
    }

    void SetTool(string tool)
    {
        _tool = tool;
        RefreshToolButtons();
        SetStatus(tool switch
        {
            "Move" => "Tool: Move - point/object click korle RGB arrow asbe, drag = move (Esc cancel).",
            "Rotate" => "Tool: Rotate - object click kore left/right drag = rotate (R = 15 deg).",
            "Scale" => "Tool: Scale - object click kore up/down drag = size (road node = width).",
            _ => "Tool: Select - click select, Shift+click multi, drag empty = box-select."
        });
    }
}
