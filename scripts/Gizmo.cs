using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Transform gizmo (red X / green Y / blue Z arrows) shown on any selected
// object or point, drag an arrow to move along that axis.
// Plus: finished-road connect/merge, and the vertical quick-tools toolbar.
public partial class Main
{
    Node3D _gizmo;
    Func<Vector3> _gizmoGet;
    Action<Vector3> _gizmoSet;
    string _gizmoLabel = "";
    int _gizmoAxis = -1; // 0 X, 1 Y, 2 Z while dragging
    Vector2 _gizmoStartMouse;
    Vector3 _gizmoStartPos;
    float _gizmoLength = 8f;
    readonly List<Button> _quickButtons = new();
    readonly List<StandardMaterial3D> _gizmoMats = new();
    readonly List<Node3D> _gizmoHolders = new();
    int _gizmoHoverAxis = -1;
    Panel _quickBar;
    OptionButton _itemOpt;

    static readonly Vector3[] GizmoAxes = { Vector3.Right, Vector3.Up, Vector3.Back };
    static readonly Color[] GizmoColors =
    {
        new(0.95f, 0.15f, 0.15f), new(0.2f, 0.9f, 0.25f), new(0.2f, 0.45f, 1f)
    };

    void InitGizmo()
    {
        _gizmo = new Node3D { Name = "Gizmo", Visible = false };
        AddChild(_gizmo);
        for (int axis = 0; axis < 3; axis++)
        {
            var mat = new StandardMaterial3D
            {
                AlbedoColor = GizmoColors[axis],
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                NoDepthTest = true
            };
            _gizmoMats.Add(mat);
            var holder = new Node3D { Name = "Axis" + axis };
            _gizmoHolders.Add(holder);
            // shaft along +Y locally, rotated to axis
            holder.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.045f, BottomRadius = 0.045f, Height = 0.78f },
                Position = new Vector3(0, 0.39f, 0), MaterialOverride = mat,
                CustomAabb = new Aabb(-2, -2, -2, 4, 4, 4)
            });
            holder.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0f, BottomRadius = 0.14f, Height = 0.26f },
                Position = new Vector3(0, 0.9f, 0), MaterialOverride = mat,
                CustomAabb = new Aabb(-2, -2, -2, 4, 4, 4)
            });
            holder.Basis = axis switch
            {
                0 => Basis.FromEuler(new Vector3(0, 0, -Mathf.Pi / 2f)), // Y -> X
                2 => Basis.FromEuler(new Vector3(Mathf.Pi / 2f, 0, 0)),  // Y -> Z
                _ => Basis.Identity
            };
            _gizmo.AddChild(holder);
        }
        _gizmo.AddChild(new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.09f, Height = 0.18f },
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = Colors.White,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                NoDepthTest = true
            }
        });
    }

    void AttachGizmo(Func<Vector3> get, Action<Vector3> set, string label)
    {
        _gizmoGet = get;
        _gizmoSet = set;
        _gizmoLabel = label;
        UpdateGizmo();
        RefreshProps();
    }

    void DetachGizmo()
    {
        _gizmoGet = null;
        _gizmoSet = null;
        _gizmoLabel = "";
        _gizmoHoverAxis = -1;
        if (_gizmo != null) _gizmo.Visible = false;
    }

    void UpdateGizmo()
    {
        if (_gizmo == null) return;
        if (_gizmoGet == null) { _gizmo.Visible = false; return; }
        try
        {
            _gizmoLength = Mathf.Clamp(_camDist * 0.16f, 3.5f, 32f);
            _gizmo.Position = _gizmoGet();
            _gizmo.Scale = Vector3.One * _gizmoLength;
            _gizmo.Visible = true;
        }
        catch { _gizmo.Visible = false; }
    }

    static float DistToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float t = ab.LengthSquared() < 0.01f ? 0f
            : Mathf.Clamp((p - a).Dot(ab) / ab.LengthSquared(), 0f, 1f);
        return p.DistanceTo(a + ab * t);
    }

    bool TryGizmoPress(Vector2 mouse)
    {
        if (_gizmoGet == null || _gizmo == null || !_gizmo.Visible) return false;
        var origin = _camera.UnprojectPosition(_gizmo.Position);
        int best = -1;
        float bestDist = 24f; // generous arrow pick radius
        for (int axis = 0; axis < 3; axis++)
        {
            var tip = _camera.UnprojectPosition(_gizmo.Position + GizmoAxes[axis] * _gizmoLength);
            float d = DistToSegment(mouse, origin, tip);
            if (d < bestDist) { bestDist = d; best = axis; }
        }
        if (best < 0) return false;
        PushUndo();
        _gizmoAxis = best;
        _gizmoStartMouse = mouse;
        _gizmoStartPos = _gizmoGet();
        SetStatus($"Gizmo {_gizmoLabel}: {"XYZ"[best]} axis drag - " +
                  (best == 0 ? "red" : best == 1 ? "green (height)" : "blue"));
        return true;
    }

    // Hover: highlight the arrow under the cursor so it reads as grabbable.
    void GizmoHover(Vector2 mouse)
    {
        int best = -1;
        if (_gizmoGet != null && _gizmo != null && _gizmo.Visible)
        {
            var origin = _camera.UnprojectPosition(_gizmo.Position);
            float bestDist = 24f;
            for (int axis = 0; axis < 3; axis++)
            {
                var tip = _camera.UnprojectPosition(_gizmo.Position + GizmoAxes[axis] * _gizmoLength);
                float d = DistToSegment(mouse, origin, tip);
                if (d < bestDist) { bestDist = d; best = axis; }
            }
        }
        if (best == _gizmoHoverAxis) return;
        _gizmoHoverAxis = best;
        for (int i = 0; i < _gizmoMats.Count; i++)
        {
            _gizmoMats[i].AlbedoColor = i == best
                ? GizmoColors[i].Lightened(0.45f) : GizmoColors[i];
            _gizmoHolders[i].Scale = Vector3.One * (i == best ? 1.18f : 1f);
        }
        if (best >= 0)
            Input.SetDefaultCursorShape(Input.CursorShape.PointingHand);
    }

    bool DragGizmoMotion(Vector2 mouse)
    {
        if (_gizmoAxis < 0 || _gizmoGet == null) return false;
        var axis = GizmoAxes[_gizmoAxis];
        var originScreen = _camera.UnprojectPosition(_gizmoStartPos);
        var tipScreen = _camera.UnprojectPosition(_gizmoStartPos + axis * _gizmoLength);
        var axisScreen = tipScreen - originScreen;
        float axisPixels = axisScreen.Length();
        if (axisPixels < 1f) return true;
        float worldDelta = (mouse - _gizmoStartMouse).Dot(axisScreen / axisPixels)
                           / axisPixels * _gizmoLength;
        float snap = _gizmoAxis == 1 ? 0.5f : _gridSnap;
        var pos = _gizmoStartPos + axis * Mathf.Snapped(worldDelta, snap);
        _gizmoSet(pos);
        UpdateGizmo();
        RefreshProps();
        return true;
    }

    // ------------------------------------------------------------ road connect
    // Road mode: click a finished road's end node to continue it, or click
    // another road's end while drawing to merge the two roads into one.
    bool TryRoadConnectPress(Vector2 mouse, bool shift)
    {
        if (shift) return false;
        // other roads first: coincident ends must merge, not drag own node
        foreach (var road in _roads.Where(r => r != _currentRoad).Concat(_roads.Where(r => r == _currentRoad)))
        {
            if (road.Nodes.Count == 0) continue;
            foreach (bool isStart in new[] { true, false })
            {
                var node = isStart ? road.Nodes[0] : road.Nodes[^1];
                if (ScreenDist(node + Vector3.Up * 0.4f, mouse) > PointPickPx)
                    continue;
                if (road == _currentRoad)
                {
                    // click own start with 3+ nodes = close the loop
                    if (isStart && road.Nodes.Count > 2)
                    {
                        PushUndo();
                        road.Nodes.Add(road.Nodes[0]);
                        RebuildRoads();
                        SetStatus($"{road.Name}: loop closed (start-e connect).");
                        return true;
                    }
                    return false; // own end: normal node drag handles it
                }
                if (_currentRoad != null && _currentRoad.Nodes.Count >= 2 &&
                    _currentRoad.Nodes[^1].DistanceTo(node) > 0.6f)
                {
                    // Md rule: two endpoints connect -> continuous
                    // road mesh between them (no merge, widths kept).
                    ConnectEndpoints(_currentRoad,
                        _currentRoad.Nodes.Count - 1, road,
                        isStart ? 0 : road.Nodes.Count - 1);
                    return true;
                }
                PushUndo();
                if (_currentRoad == null || _currentRoad.Nodes.Count == 0)
                {
                    // continue the finished road from the clicked end
                    if (_currentRoad != null) _roads.Remove(_currentRoad);
                    if (isStart) road.Nodes.Reverse();
                    _currentRoad = road;
                    RebuildRoads();
                    SetStatus($"{road.Name}: finished road continue hocche - click kore node add koro, Enter = finish.");
                    return true;
                }
                // merge: current road end connects to the clicked road end
                var merged = new List<Vector3>(_currentRoad.Nodes);
                var other = new List<Vector3>(road.Nodes);
                if (!isStart) other.Reverse();
                merged.AddRange(other.Skip(1));
                _currentRoad.Nodes = merged;
                _roads.Remove(road);
                RebuildRoads();
                SetStatus($"Road connected: {road.Name} merged into {_currentRoad.Name} ({merged.Count} nodes).");
                return true;
            }
        }
        return false;
    }

    // ------------------------------------------------------------ quick tools
    void BuildQuickTools(Control root)
    {
        // v2.17.0: drawn icons + tiny label under each (Md: icon must
        // represent what the tool is for). 17 buttons x 38px fits 720p.
        var bar = MakePanel(new Rect2(238, 84, 62, 658));
        _quickBar = bar;
        root.AddChild(bar);
        var tools = new (string Icon, string Label, string Tip, Action Act, string Tool, string Item)[]
        {
            ("select", "Select", "Select tool - click point/object", () => { SetItemType("Select"); }, "Select", "Select"),
            ("move", "Move", "Move tool - drag point/object or RGB arrow", () => SetTool("Move"), "Move", null),
            ("rotate", "Rotate", "Rotate tool - drag left/right (R = 15 deg)", () => SetTool("Rotate"), "Rotate", null),
            ("scale", "Scale", "Scale tool - drag up/down", () => SetTool("Scale"), "Scale", null),
            ("road", "Road", "Road item - click ground = node, Enter = finish", () => SetItemType("Road"), null, "Road"),
            ("prefab", "Prefab", "Prefab junction item - click ground = place", () => SetItemType("Prefab"), null, "Prefab"),
            ("patch", "Patch", "Bezier Patch item - deformable ground", () => SetItemType("Bezier Patch"), null, "Bezier Patch"),
            ("terrain", "Terrain", "Terrain Pro - sculpt/paint heightfield, click ground = place", () => SetItemType("Terrain"), null, "Terrain"),
            ("model", "Model", "Model item - place library model", () => SetItemType("Model"), null, "Model"),
            ("sign", "Sign", "Sign item - editable road sign", () => SetItemType("Sign"), null, "Sign"),
            ("trigger", "Trigger", "Trigger area item", () => SetItemType("Trigger"), null, "Trigger"),
            ("water", "Water", "Water item - pond/river/lake/sea", () => SetItemType("Water"), null, "Water"),
            ("assets", "Assets", "Assets / Content Browser - all models", () =>
            {
                _browserPanel.Visible = !_browserPanel.Visible;
                if (_browserPanel.Visible) RefreshAssetList();
            }, null, null),
            ("box", "Box", "Add Box object", () =>
            {
                PushUndo();
                var o = MakeBox($"Box_{_objectsRoot.GetChildCount() + 1:00}",
                    new Vector3(4, 3, 4), new Vector3(_camTarget.X, 1.5f, _camTarget.Z),
                    new Color(0.6f, 0.65f, 0.75f));
                Select(o);
            }, null, null),
            ("measure", "Measure", "Measure tool (M) - click points, distance readout", () => ToggleMeasure(), null, null),
            ("bridge", "Bridge", "Bridge Wizard - beam/causeway/arch/suspension", () => _bridgeWizard.Visible = !_bridgeWizard.Visible, null, null),
            ("hierarchy", "Hierar", "Hierarchy - grouped list, eye/lock/layer, search", () => ToggleHierarchy(), null, null),
        };
        float y = 6;
        foreach (var (icon, label, tip, act, tool, item) in tools)
        {
            var b = new Button
            {
                Text = label, TooltipText = tip,
                ToggleMode = tool != null || item != null,
                Position = new Vector2(4, y), Size = new Vector2(54, 37),
                IconAlignment = HorizontalAlignment.Center,
                VerticalIconAlignment = VerticalAlignment.Top
            };
            SetBtnIcon(b, icon, 20);
            b.AddThemeFontSizeOverride("font_size", 8);
            b.AddThemeConstantOverride("v_separation", 0);
            foreach (var sbName in new[] { "normal", "hover", "pressed", "focus" })
            {
                var sb = (StyleBoxFlat)b.GetThemeStylebox(sbName).Duplicate();
                sb.ContentMarginTop = 2; sb.ContentMarginBottom = 1;
                sb.ContentMarginLeft = 1; sb.ContentMarginRight = 1;
                b.AddThemeStyleboxOverride(sbName, sb);
            }
            b.Pressed += act;
            bar.AddChild(b);
            _quickButtons.Add(b);
            if (tool != null) _quickToolMap.Add((b, tool));
            if (item != null) _itemButtons.Add((b, item));
            y += 38;
        }
        RefreshToolButtons();
    }

    void SetItemType(string type)
    {
        _itemType = type;
        _tool = "Select"; // placement modes use Select tool; Move/Rotate/Scale are explicit
        if (_itemOpt != null)
            for (int i = 0; i < ItemTypes.Length; i++)
                if (ItemTypes[i] == type) _itemOpt.Selected = i;
        RefreshToolButtons();
        RebuildRoads();
        RebuildPatches();
        RebuildPrefabs();
        if (_terrainPanel != null) _terrainPanel.Visible = type == "Terrain";
        if (type == "Terrain") RefreshTerrainPanel();
        if (type != "Terrain" && _brushRing != null) _brushRing.Visible = false;
        SetStatus(type switch
        {
            "Terrain" => "TERRAIN PRO: click ground = place terrain, brush drag = sculpt/paint/hole, Move brush = select/drag terrain.",
            "Road" => "ROAD mode: click ground = node, node click = drag, finished road end = connect, Enter = finish.",
            "Bezier Patch" => "BEZIER PATCH mode: click ground = place patch, yellow point drag = height, center drag = move.",
            "Prefab" => "PREFAB mode: click ground = place junction, center click = drag. Road mode-e red node = connect.",
            "Select" => "SELECT mode: point/object click = select + RGB arrow, drag = move.",
            "Ramp Connect" => "RAMP CONNECT: main highway click, side select, ramp node click, Enter = preview, Apply = save.",
            _ => "Item type: " + type
        });
    }
}
