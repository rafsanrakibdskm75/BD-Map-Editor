using Godot;
using System;
using System.Linq;

// Roadside objects along road spline (ETS2 style repeated side models).
// Import any model as side object (lamp, sign, tree, shop, barrier...),
// then set spacing / offset / side; instances follow the spline curve.
public partial class Main
{
    Panel _sidePanel;
    OptionButton _sideAssetOption;
    SpinBox _sideSpacingSpin, _sideOffsetSpin, _sideScaleSpin, _sideRotSpin;
    OptionButton _sideModeOption;
    CheckBox _sideFaceRoadCheck, _sideJitterCheck;
    Label _sideInfo;
    bool _importAsRoadside;

    void BuildRoadsideUi(Control root, Panel left)
    {
        MakeButton("Side Objects (spline)...", new Vector2(10, 664), left, () =>
        {
            RefreshSideAssetOptions();
            _sidePanel.Visible = !_sidePanel.Visible;
        });

        _sidePanel = MakePanel(new Rect2(500, 140, 520, 560));
        _sidePanel.Visible = false;
        root.AddChild(_sidePanel);
        MakeHeader("ROADSIDE OBJECTS - spline base", new Vector2(16, 12), _sidePanel);
        MakeButton("Close", new Vector2(440, 10), _sidePanel, () => _sidePanel.Visible = false);
        MakeLabel("Road-er pashe model repeat hobe spline dhore.\nLamp post, sign board, gach, dokan, barrier - sob cholbe.",
            new Vector2(16, 44), _sidePanel, 13);

        MakeLabel("Side object model:", new Vector2(16, 96), _sidePanel);
        _sideAssetOption = new OptionButton { Position = new Vector2(180, 92), Size = new Vector2(220, 30) };
        _sidePanel.AddChild(_sideAssetOption);
        MakeButton("Import Side Object...", new Vector2(16, 134), _sidePanel, () =>
        {
            _importAsRoadside = true;
            _importDialog.PopupCentered(new Vector2I(900, 560));
        });
        MakeLabel("(import korle category auto Roadside hobe)", new Vector2(230, 140), _sidePanel, 12);

        MakeLabel("Spacing (m):", new Vector2(16, 186), _sidePanel);
        _sideSpacingSpin = new SpinBox { MinValue = 2, MaxValue = 200, Step = 1, Value = 25,
            Position = new Vector2(180, 182), Size = new Vector2(110, 28) };
        _sidePanel.AddChild(_sideSpacingSpin);
        MakeLabel("Offset from edge (m):", new Vector2(16, 226), _sidePanel);
        _sideOffsetSpin = new SpinBox { MinValue = 0, MaxValue = 60, Step = 0.5, Value = 3,
            Position = new Vector2(180, 222), Size = new Vector2(110, 28) };
        _sidePanel.AddChild(_sideOffsetSpin);
        MakeLabel("Side:", new Vector2(16, 266), _sidePanel);
        _sideModeOption = new OptionButton { Position = new Vector2(180, 262), Size = new Vector2(150, 30) };
        foreach (var m in new[] { "Both sides", "Left only", "Right only" }) _sideModeOption.AddItem(m);
        _sidePanel.AddChild(_sideModeOption);
        MakeLabel("Scale:", new Vector2(16, 306), _sidePanel);
        _sideScaleSpin = new SpinBox { MinValue = 0.05, MaxValue = 20, Step = 0.1, Value = 1,
            Position = new Vector2(180, 302), Size = new Vector2(110, 28) };
        _sidePanel.AddChild(_sideScaleSpin);
        MakeLabel("Rotation offset:", new Vector2(16, 346), _sidePanel);
        _sideRotSpin = new SpinBox { MinValue = -180, MaxValue = 180, Step = 5, Value = 0,
            Position = new Vector2(180, 342), Size = new Vector2(110, 28) };
        _sidePanel.AddChild(_sideRotSpin);

        _sideFaceRoadCheck = new CheckBox { Text = "Face road (auto rotate to spline)",
            Position = new Vector2(16, 386), ButtonPressed = true };
        _sidePanel.AddChild(_sideFaceRoadCheck);
        _sideJitterCheck = new CheckBox { Text = "Random scale/rotation variation",
            Position = new Vector2(16, 416) };
        _sidePanel.AddChild(_sideJitterCheck);

        MakeButton("Apply to Road", new Vector2(16, 456), _sidePanel, ApplySideObjects);
        MakeButton("Clear Side Objects", new Vector2(180, 456), _sidePanel, () =>
        {
            if (_currentRoad == null) return;
            PushUndo();
            _currentRoad.SideObjectName = "";
            RebuildRoads();
            SetStatus("Side objects cleared from " + _currentRoad.Name);
        });
        _sideInfo = MakeLabel("", new Vector2(16, 500), _sidePanel, 13);
        BuildRoadFlagsUi(root);
        RefreshSideAssetOptions();
    }

    void RefreshSideAssetOptions()
    {
        if (_sideAssetOption == null) return;
        string keep = _sideAssetOption.Selected >= 0 && _sideAssetOption.ItemCount > 0
            ? _sideAssetOption.GetItemText(_sideAssetOption.Selected) : null;
        _sideAssetOption.Clear();
        foreach (var def in _assetDefs) _sideAssetOption.AddItem(def.Name);
        if (keep != null)
            for (int i = 0; i < _sideAssetOption.ItemCount; i++)
                if (_sideAssetOption.GetItemText(i) == keep) _sideAssetOption.Selected = i;
        if (_sideInfo != null)
            _sideInfo.Text = _assetDefs.Count == 0
                ? "Library faka - Import Side Object diye model ano."
                : $"{_assetDefs.Count} model library-te ache.";
    }

    void ApplySideObjects()
    {
        if (_currentRoad == null) { SetStatus("Age road select/draw koro."); return; }
        if (_sideAssetOption.ItemCount == 0) { SetStatus("Side object model nai, import koro."); return; }
        PushUndo();
        _currentRoad.SideObjectName = _sideAssetOption.GetItemText(_sideAssetOption.Selected);
        _currentRoad.SideSpacing = (float)_sideSpacingSpin.Value;
        _currentRoad.SideOffset = (float)_sideOffsetSpin.Value;
        _currentRoad.SideMode = _sideModeOption.Selected switch { 1 => "Left", 2 => "Right", _ => "Both" };
        _currentRoad.SideScale = (float)_sideScaleSpin.Value;
        _currentRoad.SideRotation = (float)_sideRotSpin.Value;
        _currentRoad.SideFaceRoad = _sideFaceRoadCheck.ButtonPressed;
        _currentRoad.SideJitter = _sideJitterCheck.ButtonPressed;
        RebuildRoads();
        SetStatus($"Side object '{_currentRoad.SideObjectName}' spline-e boslo: spacing {_currentRoad.SideSpacing}m, offset {_currentRoad.SideOffset}m, {_currentRoad.SideMode}.");
    }

    // called from BuildRoadSides for every road (bridge included: lamp posts)
    void BuildSideObjects(Node3D holder, RoadData road, System.Collections.Generic.List<Vector3> pts)
    {
        if (string.IsNullOrEmpty(road.SideObjectName) || pts.Count < 2) return;
        var def = _assetDefs.FirstOrDefault(d => d.Name == road.SideObjectName);
        if (def == null) return;
        float half = road.Width / 2f;
        var rng = new Random(road.Name.GetHashCode());
        float acc = road.SideSpacing * 0.5f;
        int placed = 0;
        for (int i = 1; i < pts.Count && placed < SideObjectCap; i++)
        {
            float seg = pts[i].DistanceTo(pts[i - 1]);
            acc += seg;
            if (acc < road.SideSpacing) continue;
            acc = 0;
            var dir = (pts[i] - pts[i - 1]);
            dir.Y = 0;
            if (dir.LengthSquared() < 0.001f) continue;
            dir = dir.Normalized();
            var side = new Vector3(-dir.Z, 0, dir.X);
            float yaw = Mathf.RadToDeg(Mathf.Atan2(dir.X, dir.Z));
            foreach (int sign in road.SideMode switch
                     { "Left" => new[] { -1 }, "Right" => new[] { 1 }, _ => new[] { -1, 1 } })
            {
                var node = LoadAssetNode(def);
                if (node == null) return;
                node.Name = "SideObject";
                float off = sign * (half + road.SideOffset);
                var pos = RoadPointAt(pts, i, off, 0f, RoadBankAt(road, pts, i));
                node.Position = pos;
                float rot = (road.SideFaceRoad ? yaw + (sign < 0 ? 90f : -90f) : 0f) + road.SideRotation;
                float scale = road.SideScale * def.Scale;
                if (road.SideJitter)
                {
                    rot += (float)(rng.NextDouble() * 30 - 15);
                    scale *= 0.85f + (float)rng.NextDouble() * 0.3f;
                }
                node.RotationDegrees = new Vector3(0, rot, 0);
                node.Scale = Vector3.One * scale;
                holder.AddChild(node);
                placed++;
            }
        }
    }
}

public partial class Main
{
    Panel _flagsPanel;
    readonly System.Collections.Generic.Dictionary<string, CheckBox> _flagChecks = new();
    SpinBox _viewDistSpin;

    void BuildRoadFlagsUi(Control root)
    {
        MakeButton("Road Flags...", new Vector2(330, 456), _sidePanel, () =>
        {
            if (_currentRoad == null) { SetStatus("Age road select koro."); return; }
            foreach (var kv in _flagChecks)
                kv.Value.ButtonPressed = _currentRoad.Flags.Contains(kv.Key);
            _viewDistSpin.Value = _currentRoad.ViewDistance;
            _flagsPanel.Visible = true;
        });
        _flagsPanel = MakePanel(new Rect2(620, 200, 380, 420));
        _flagsPanel.Visible = false;
        root.AddChild(_flagsPanel);
        MakeLabel("ROAD FLAGS (video properties)", new Vector2(16, 12), _flagsPanel, 15);
        var flags = new[]
        {
            ("NoCollision", "No collision"), ("NoAI", "No AI traffic"),
            ("Secret", "Secret road"), ("LeftHand", "Left-hand traffic"),
            ("ShowOnMap", "Show on UI map"), ("Tunnel", "Tunnel")
        };
        for (int i = 0; i < flags.Length; i++)
        {
            var check = new CheckBox { Text = flags[i].Item2, Position = new Vector2(16, 52 + i * 36) };
            _flagsPanel.AddChild(check);
            _flagChecks[flags[i].Item1] = check;
        }
        MakeLabel("View distance (m):", new Vector2(16, 282), _flagsPanel);
        _viewDistSpin = new SpinBox { MinValue = 50, MaxValue = 5000, Step = 50, Value = 800,
            Position = new Vector2(180, 278), Size = new Vector2(110, 28) };
        _flagsPanel.AddChild(_viewDistSpin);
        MakeButton("Apply Flags", new Vector2(16, 330), _flagsPanel, () =>
        {
            if (_currentRoad == null) return;
            PushUndo();
            _currentRoad.Flags = string.Join(",", _flagChecks.Where(kv => kv.Value.ButtonPressed).Select(kv => kv.Key));
            _currentRoad.ViewDistance = (float)_viewDistSpin.Value;
            _flagsPanel.Visible = false;
            SetStatus($"{_currentRoad.Name} flags: {(_currentRoad.Flags == "" ? "none" : _currentRoad.Flags)}, view {_currentRoad.ViewDistance}m");
        });
        MakeButton("Close", new Vector2(170, 330), _flagsPanel, () => _flagsPanel.Visible = false);
    }
}
