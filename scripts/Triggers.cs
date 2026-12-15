using Godot;
using System.Collections.Generic;

// Trigger item (video feature): area box data only (name + type + size).
// NOTE: this is generic trigger data, not the future Spawn/Job system.
public partial class Main
{
    public class TriggerData
    {
        public string Name = "Trigger_01";
        public string Type = "Area"; // Area / City / Checkpoint / Garage
        public Vector3 Pos;
        public Vector3 Size = new(20, 6, 20);
        public float RotY;
        public Node3D Node;
        // v2.17.0 pro: hierarchy flags (persisted in DTO)
        public bool Hidden, Locked;
        public string Layer = "Default", GroupId = "";
    }

    readonly List<TriggerData> _triggers = new();
    Node3D _triggersRoot;
    TriggerData _selectedTrigger;
    bool _dragTrigger;
    Panel _triggerPanel;
    LineEdit _triggerNameEdit;
    OptionButton _triggerTypeOpt;
    SpinBox _triggerSizeX, _triggerSizeZ;

    void InitTriggers(Control root)
    {
        _triggersRoot = new Node3D { Name = "Triggers" };
        AddChild(_triggersRoot);
        _triggerPanel = MakePanel(new Rect2(620, 260, 380, 300));
        _triggerPanel.Visible = false;
        root.AddChild(_triggerPanel);
        MakeHeader("TRIGGER AREA", new Vector2(16, 12), _triggerPanel);
        MakeLabel("Name:", new Vector2(16, 52), _triggerPanel);
        _triggerNameEdit = new LineEdit { Position = new Vector2(90, 48), Size = new Vector2(260, 32) };
        _triggerPanel.AddChild(_triggerNameEdit);
        MakeLabel("Type:", new Vector2(16, 96), _triggerPanel);
        _triggerTypeOpt = new OptionButton { Position = new Vector2(90, 92), Size = new Vector2(180, 30) };
        foreach (var t in new[] { "Area", "City", "Checkpoint", "Garage", "FuelStation" }) _triggerTypeOpt.AddItem(t);
        _triggerPanel.AddChild(_triggerTypeOpt);
        MakeLabel("Size X:", new Vector2(16, 140), _triggerPanel);
        _triggerSizeX = new SpinBox { MinValue = 2, MaxValue = 500, Step = 1, Value = 20, Position = new Vector2(90, 136), Size = new Vector2(100, 28) };
        _triggerPanel.AddChild(_triggerSizeX);
        MakeLabel("Size Z:", new Vector2(210, 140), _triggerPanel);
        _triggerSizeZ = new SpinBox { MinValue = 2, MaxValue = 500, Step = 1, Value = 20, Position = new Vector2(270, 136), Size = new Vector2(90, 28) };
        _triggerPanel.AddChild(_triggerSizeZ);
        MakeButton("Apply Trigger", new Vector2(16, 190), _triggerPanel, () =>
        {
            if (_selectedTrigger == null) return;
            PushUndo();
            _selectedTrigger.Name = _triggerNameEdit.Text;
            _selectedTrigger.Type = _triggerTypeOpt.GetItemText(_triggerTypeOpt.Selected);
            _selectedTrigger.Size = new Vector3((float)_triggerSizeX.Value, 6, (float)_triggerSizeZ.Value);
            RebuildTrigger(_selectedTrigger);
            _triggerPanel.Visible = false;
        });
        MakeButton("Close", new Vector2(170, 190), _triggerPanel, () => _triggerPanel.Visible = false);
        MakeLabel("Drag = move, R = rotate, Del = delete", new Vector2(16, 240), _triggerPanel, 12);

        var demo = new TriggerData { Name = "Dhaka_City", Type = "City", Pos = new Vector3(30, 0, 34), Size = new Vector3(36, 6, 28) };
        _triggers.Add(demo);
        RebuildTrigger(demo);
    }

    void RebuildTrigger(TriggerData trigger)
    {
        trigger.Node?.Free();
        var node = new Node3D { Name = trigger.Name, Position = trigger.Pos, RotationDegrees = new Vector3(0, trigger.RotY, 0) };
        var mat = new StandardMaterial3D
        {
            AlbedoColor = new Color(1f, 0.55f, 0.1f, 0.22f),
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled
        };
        node.AddChild(new MeshInstance3D
        {
            Name = "EditorMarker",
            Visible = _viewMode != "Realistic",
            Mesh = new BoxMesh { Size = trigger.Size },
            Position = Vector3.Up * trigger.Size.Y / 2f, MaterialOverride = mat
        });
        node.AddChild(new Label3D
        {
            Name = "EditorMarker",
            Visible = _viewMode != "Realistic",
            Text = $"{trigger.Name}\n[{trigger.Type}]",
            Position = Vector3.Up * (trigger.Size.Y + 1.5f),
            FontSize = 96, PixelSize = 0.01f, Modulate = new Color(1, 0.7f, 0.2f),
            OutlineSize = 10, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled
        });
        trigger.Node = node;
        node.Visible = ItemEditorVisible(SelTrigger(trigger));
        _triggersRoot.AddChild(node);
    }

    void ShowTriggerPanel(TriggerData trigger)
    {
        _triggerNameEdit.Text = trigger.Name;
        for (int i = 0; i < _triggerTypeOpt.ItemCount; i++)
            if (_triggerTypeOpt.GetItemText(i) == trigger.Type) _triggerTypeOpt.Selected = i;
        _triggerSizeX.Value = trigger.Size.X;
        _triggerSizeZ.Value = trigger.Size.Z;
        _triggerPanel.Visible = true;
    }

    bool TryTriggerPress(Vector2 mouse)
    {
        if (_itemType == "Trigger")
        {
            var gp = GroundPoint(mouse, 0f);
            PushUndo();
            var trigger = new TriggerData
            {
                Name = $"Trigger_{_triggers.Count + 1:00}",
                Pos = new Vector3(Mathf.Snapped(gp.X, _gridSnap), 0, Mathf.Snapped(gp.Z, _gridSnap))
            };
            _triggers.Add(trigger);
            _selectedTrigger = trigger; AttachGizmo(() => trigger.Pos, p => { trigger.Pos = p; trigger.Node.Position = p; }, trigger.Name);
            RebuildTrigger(trigger);
            ShowTriggerPanel(trigger);
            SetStatus("Trigger area placed - name/type/size set koro.");
            return true;
        }
        if (_itemType is "Select" or "Model")
            foreach (var trigger in _triggers)
                if (ScreenDist(trigger.Pos + Vector3.Up * 4f, mouse) < ObjectPickPx + 8f)
                {
                    PushUndo();
                    _selectedTrigger = trigger; AttachGizmo(() => trigger.Pos, p => { trigger.Pos = p; trigger.Node.Position = p; }, trigger.Name);
                    _dragTrigger = true;
                    ShowTriggerPanel(trigger);
                    return true;
                }
        return false;
    }

    bool DragTriggerMotion(Vector2 mouse)
    {
        if (!_dragTrigger || _selectedTrigger == null) return false;
        var gp = GroundPoint(mouse, _selectedTrigger.Pos.Y);
        _selectedTrigger.Pos = new Vector3(Mathf.Snapped(gp.X, _gridSnap), _selectedTrigger.Pos.Y, Mathf.Snapped(gp.Z, _gridSnap));
        _selectedTrigger.Node.Position = _selectedTrigger.Pos;
        return true;
    }
}
