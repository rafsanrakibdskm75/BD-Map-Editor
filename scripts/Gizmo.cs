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
            var holder = new Node3D { Name = "Axis" + axis };
            // shaft along +Y locally, rotated to axis
            holder.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.045f, BottomRadius = 0.045f, Height = 0.78f },
                Position = new Vector3(0, 0.39f, 0), MaterialOverride = mat
            });
            holder.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0f, BottomRadius = 0.14f, Height = 0.26f },
                Position = new Vector3(0, 0.9f, 0), MaterialOverride = mat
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
    }

    void DetachGizmo()
    {
        _gizmoGet = null;
        _gizmoSet = null;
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
        float bestDist = 16f;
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
        var bar = MakePanel(new Rect2(238, 84, 48, 560));
        _quickBar = bar;
        root.AddChild(bar);
        var tools = new (string Icon, string Tip, Action Act)[]
        {
            ("↖", "Select", () => SetItemType("Select")),
            ("✛", "Move (gizmo)", () => { _tool = "Move"; SetStatus("Tool: Move - object click korle RGB arrow asbe"); }),
            ("⟳", "Rotate", () => { _tool = "Rotate"; SetStatus("Tool: Rotate"); }),
            ("⤡", "Scale", () => { _tool = "Scale"; SetStatus("Tool: Scale"); }),
            ("═", "Road", () => SetItemType("Road")),
            ("✚", "Prefab junction", () => SetItemType("Prefab")),
            ("▦", "Bezier Patch", () => SetItemType("Bezier Patch")),
            ("⚑", "Sign", () => SetItemType("Sign")),
            ("⬒", "Trigger area", () => SetItemType("Trigger")),
            ("≈", "Water", () => SetItemType("Water")),
            ("▣", "Assets / Content Browser", () =>
            {
                _browserPanel.Visible = !_browserPanel.Visible;
                if (_browserPanel.Visible) RefreshAssetList();
            }),
            ("＋", "Add Box", () =>
            {
                PushUndo();
                var o = MakeBox($"Box_{_objectsRoot.GetChildCount() + 1:00}",
                    new Vector3(4, 3, 4), new Vector3(_camTarget.X, 1.5f, _camTarget.Z),
                    new Color(0.6f, 0.65f, 0.75f));
                Select(o);
            }),
        };
        float y = 6;
        foreach (var (icon, tip, act) in tools)
        {
            var b = new Button
            {
                Text = icon, TooltipText = tip,
                Position = new Vector2(4, y), Size = new Vector2(40, 40)
            };
            b.AddThemeFontSizeOverride("font_size", 19);
            b.Pressed += act;
            bar.AddChild(b);
            _quickButtons.Add(b);
            y += 46;
        }
    }

    void SetItemType(string type)
    {
        _itemType = type;
        if (_itemOpt != null)
            for (int i = 0; i < ItemTypes.Length; i++)
                if (ItemTypes[i] == type) _itemOpt.Selected = i;
        RebuildRoads();
        RebuildPatches();
        RebuildPrefabs();
        SetStatus(type == "Road"
            ? "ROAD mode: click = node, finished road-er end node click = continue/connect, Enter = finish."
            : "Item type: " + type);
    }
}
