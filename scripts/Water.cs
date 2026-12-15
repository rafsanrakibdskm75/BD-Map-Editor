using Godot;
using System.Collections.Generic;

// Water item: click-place water plane with procedural water shader.
// Presets: Pond / River / Lake / Sea (color + wave settings).
public partial class Main
{
    public class WaterData
    {
        public string Name = "Water_01";
        public string Preset = "Pond"; // Pond / River / Lake / Sea
        public Vector3 Pos;            // Pos.Y = water level
        public float SizeX = 40f, SizeZ = 30f;
        public float RotY;
        public float WaveSpeed = 1f, WaveHeight = 0.06f;
        public Node3D Node;
        // v2.17.0 pro: hierarchy flags (persisted in DTO)
        public bool Hidden, Locked;
        public string Layer = "Default", GroupId = "";
    }

    readonly List<WaterData> _waters = new();
    Node3D _watersRoot;
    WaterData _selectedWater;
    bool _dragWater;
    Panel _waterPanel;
    OptionButton _waterPresetOpt;
    SpinBox _waterSizeX, _waterSizeZ, _waterLevel, _waterSpeed, _waterWave;

    static (Color Shallow, Color Deep, float Speed, float Height) WaterPreset(string preset) => preset switch
    {
        // Natural BD water: murky green-brown pond, grey-green river,
        // deep slate lake/sea - no cyan.
        "River" => (new Color(0.36f, 0.46f, 0.38f, 0.85f), new Color(0.1f, 0.22f, 0.2f, 0.95f), 1.8f, 0.05f),
        "Lake" => (new Color(0.3f, 0.44f, 0.4f, 0.82f), new Color(0.05f, 0.16f, 0.2f, 0.96f), 0.7f, 0.08f),
        "Sea" => (new Color(0.28f, 0.46f, 0.44f, 0.85f), new Color(0.04f, 0.15f, 0.24f, 0.97f), 1.2f, 0.18f),
        _ => (new Color(0.32f, 0.42f, 0.3f, 0.8f), new Color(0.07f, 0.16f, 0.12f, 0.94f), 0.5f, 0.03f), // Pond
    };

    void InitWater(Control root)
    {
        _watersRoot = new Node3D { Name = "Waters" };
        AddChild(_watersRoot);
        _waterPanel = MakePanel(new Rect2(620, 240, 400, 340));
        _waterPanel.Visible = false;
        root.AddChild(_waterPanel);
        MakeHeader("WATER", new Vector2(16, 12), _waterPanel);
        MakeLabel("Preset:", new Vector2(16, 52), _waterPanel);
        _waterPresetOpt = new OptionButton { Position = new Vector2(110, 48), Size = new Vector2(160, 30) };
        foreach (var t in new[] { "Pond", "River", "Lake", "Sea" }) _waterPresetOpt.AddItem(t);
        _waterPanel.AddChild(_waterPresetOpt);
        MakeLabel("Size X:", new Vector2(16, 96), _waterPanel);
        _waterSizeX = new SpinBox { MinValue = 2, MaxValue = 2000, Step = 1, Value = 40, Position = new Vector2(110, 92), Size = new Vector2(100, 28) };
        _waterPanel.AddChild(_waterSizeX);
        MakeLabel("Size Z:", new Vector2(230, 96), _waterPanel);
        _waterSizeZ = new SpinBox { MinValue = 2, MaxValue = 2000, Step = 1, Value = 30, Position = new Vector2(300, 92), Size = new Vector2(90, 28) };
        _waterPanel.AddChild(_waterSizeZ);
        MakeLabel("Level Y:", new Vector2(16, 140), _waterPanel);
        _waterLevel = new SpinBox { MinValue = -20, MaxValue = 100, Step = 0.1, Value = 0.2, Position = new Vector2(110, 136), Size = new Vector2(100, 28) };
        _waterPanel.AddChild(_waterLevel);
        MakeLabel("Flow speed:", new Vector2(16, 184), _waterPanel);
        _waterSpeed = new SpinBox { MinValue = 0, MaxValue = 5, Step = 0.1, Value = 1, Position = new Vector2(110, 180), Size = new Vector2(100, 28) };
        _waterPanel.AddChild(_waterSpeed);
        MakeLabel("Wave height:", new Vector2(16, 228), _waterPanel);
        _waterWave = new SpinBox { MinValue = 0, MaxValue = 1, Step = 0.01, Value = 0.06, Position = new Vector2(110, 224), Size = new Vector2(100, 28) };
        _waterPanel.AddChild(_waterWave);
        MakeButton("Apply Water", new Vector2(16, 272), _waterPanel, () =>
        {
            if (_selectedWater == null) return;
            PushUndo();
            _selectedWater.Preset = _waterPresetOpt.GetItemText(_waterPresetOpt.Selected);
            _selectedWater.SizeX = (float)_waterSizeX.Value;
            _selectedWater.SizeZ = (float)_waterSizeZ.Value;
            _selectedWater.Pos = new Vector3(_selectedWater.Pos.X, (float)_waterLevel.Value, _selectedWater.Pos.Z);
            _selectedWater.WaveSpeed = (float)_waterSpeed.Value;
            _selectedWater.WaveHeight = (float)_waterWave.Value;
            RebuildWater(_selectedWater);
            _waterPanel.Visible = false;
            SetStatus("Water updated: " + _selectedWater.Preset);
        });
        MakeButton("Close", new Vector2(170, 272), _waterPanel, () => _waterPanel.Visible = false);
        MakeLabel("Drag = move, R = rotate, Del = delete", new Vector2(16, 312), _waterPanel, 12);

        var demo = new WaterData
        {
            Name = "Pond_01", Preset = "Pond",
            Pos = new Vector3(-34, 0.25f, 30), SizeX = 46, SizeZ = 34,
            WaveSpeed = 0.5f, WaveHeight = 0.03f
        };
        _waters.Add(demo);
        RebuildWater(demo);
    }

    void RebuildWater(WaterData water)
    {
        water.Node?.Free();
        var node = new Node3D { Name = water.Name, Position = water.Pos, RotationDegrees = new Vector3(0, water.RotY, 0) };
        var (shallow, deep, _, _) = WaterPreset(water.Preset);
        var shader = GD.Load<Shader>("res://shaders/water.gdshader");
        Material mat;
        if (shader != null)
        {
            var sm = new ShaderMaterial { Shader = shader };
            sm.SetShaderParameter("shallow_color", shallow);
            sm.SetShaderParameter("deep_color", deep);
            sm.SetShaderParameter("wave_speed", water.WaveSpeed);
            sm.SetShaderParameter("wave_height", water.WaveHeight);
            sm.SetShaderParameter("flow_speed", water.WaveSpeed);
            sm.SetShaderParameter("flow_direction",
                new Vector2(Mathf.Cos(Mathf.DegToRad(water.RotY)),
                            Mathf.Sin(Mathf.DegToRad(water.RotY))));
            sm.SetShaderParameter("depth_fade", water.Preset switch
                { "Sea" => 3f, "Lake" => 1.6f, "River" => 0.8f, _ => 0.4f });
            sm.SetShaderParameter("foam_width", 0.16f);
            sm.SetShaderParameter("wave_detail", _quality switch
                { "Low" => 0.35f, "High" => 1f, _ => 0.7f });
            mat = sm;
        }
        else
        {
            mat = new StandardMaterial3D
            {
                AlbedoColor = shallow,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                Roughness = 0.15f
            };
        }
        node.AddChild(new MeshInstance3D
        {
            Name = "WaterSurface",
            Mesh = new PlaneMesh
            {
                Size = new Vector2(water.SizeX, water.SizeZ),
                SubdivideWidth = 48, SubdivideDepth = 48
            },
            MaterialOverride = mat
        });
        water.Node = node;
        node.Visible = ItemEditorVisible(SelWater(water));
        _watersRoot.AddChild(node);
    }

    void ShowWaterPanel(WaterData water)
    {
        for (int i = 0; i < _waterPresetOpt.ItemCount; i++)
            if (_waterPresetOpt.GetItemText(i) == water.Preset) _waterPresetOpt.Selected = i;
        _waterSizeX.Value = water.SizeX;
        _waterSizeZ.Value = water.SizeZ;
        _waterLevel.Value = water.Pos.Y;
        _waterSpeed.Value = water.WaveSpeed;
        _waterWave.Value = water.WaveHeight;
        _waterPanel.Visible = true;
    }

    bool TryWaterPress(Vector2 mouse)
    {
        if (_itemType == "Water")
        {
            var gp = GroundPoint(mouse, 0f);
            PushUndo();
            var water = new WaterData
            {
                Name = $"Water_{_waters.Count + 1:00}",
                Pos = new Vector3(Mathf.Snapped(gp.X, _gridSnap), 0.25f, Mathf.Snapped(gp.Z, _gridSnap))
            };
            _waters.Add(water);
            _selectedWater = water; AttachGizmo(() => water.Pos, p => { water.Pos = p; water.Node.Position = p; }, water.Name);
            RebuildWater(water);
            ShowWaterPanel(water);
            SetStatus("Water placed - preset/size/level set koro.");
            return true;
        }
        if (_itemType is "Select" or "Model")
            foreach (var water in _waters)
                if (ScreenDist(water.Pos + Vector3.Up * 1f, mouse) < ObjectPickPx + 8f)
                {
                    PushUndo();
                    _selectedWater = water; AttachGizmo(() => water.Pos, p => { water.Pos = p; water.Node.Position = p; }, water.Name);
                    _dragWater = true;
                    ShowWaterPanel(water);
                    return true;
                }
        return false;
    }

    bool DragWaterMotion(Vector2 mouse)
    {
        if (!_dragWater || _selectedWater == null) return false;
        var gp = GroundPoint(mouse, 0f);
        _selectedWater.Pos = new Vector3(
            Mathf.Snapped(gp.X, _gridSnap), _selectedWater.Pos.Y, Mathf.Snapped(gp.Z, _gridSnap));
        _selectedWater.Node.Position = _selectedWater.Pos;
        return true;
    }
}
