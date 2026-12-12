using Godot;
using System.Collections.Generic;

// Contextual properties: settings sections only show for the relevant
// selection / item type instead of permanently.
public partial class Main
{
    Panel _leftPanel, _rightPanel;
    Label _propsHint;
    readonly List<Control> _transformControls = new();
    readonly List<Control> _patchControls = new();
    readonly List<Control> _bridgeControls = new();
    readonly List<Control> _roadSideControls = new();
    readonly List<Control> _prefabControls = new();

    void CollectPropertyGroups()
    {
        foreach (var child in _rightPanel.GetChildren())
        {
            if (child is not Control c) continue;
            float y = c.Position.Y;
            if (y >= 70 && y < 340) _transformControls.Add(c);
            else if (y >= 340 && y < 660) _patchControls.Add(c);
            else if (y >= 660) _bridgeControls.Add(c);
        }
        foreach (var child in _leftPanel.GetChildren())
        {
            if (child is not Control c) continue;
            float y = c.Position.Y;
            if (y >= 245 && y < 545) _roadSideControls.Add(c);
            else if (y >= 545 && y < 800) _prefabControls.Add(c);
        }
        _propsHint = MakeLabel("", new Vector2(10, 76), _rightPanel, 13);
    }

    static void SetGroupVisible(List<Control> group, bool visible)
    {
        foreach (var c in group)
            if (c.Visible != visible) c.Visible = visible;
    }

    void UpdatePropertiesPanel()
    {
        if (_rightPanel == null) return;
        bool boxSelected = _selected != null;
        SetGroupVisible(_transformControls, boxSelected);
        SetGroupVisible(_patchControls, _itemType == "Bezier Patch");
        SetGroupVisible(_bridgeControls, _itemType == "Road");
        SetGroupVisible(_roadSideControls, _itemType is "Road" or "Terrain");
        SetGroupVisible(_prefabControls, _itemType == "Prefab");

        if (boxSelected)
        {
            _propsHint.Visible = false;
            return;
        }
        _propsHint.Visible = true;
        if (_gizmoGet != null && _gizmoLabel != "")
        {
            var p = _gizmoGet();
            _propsName.Text = _gizmoLabel;
            _propsHint.Text =
                $"Position: {p.X:0.0}, {p.Y:0.0}, {p.Z:0.0}\n" +
                "RGB arrow drag = move\nR = rotate   Del = delete";
        }
        else
        {
            _propsName.Text = "Nothing selected";
            _propsHint.Text = _itemType switch
            {
                "Road" => "Click ground = road node\nFinished road end click\n= connect / continue",
                "Prefab" => "Click ground = place junction\nDrag center = move",
                "Bezier Patch" => "Click ground = place patch\nDrag yellow point = height",
                "Sign" => "Click ground = place sign",
                "Trigger" => "Click ground = place trigger",
                "Water" => "Click ground = place water",
                "Model" => "Assets theke model place koro",
                _ => "Object click korle\nproperties ekhane asbe"
            };
        }
    }
}
