using Godot;
using System.Collections.Generic;
using System.Linq;

// Contextual properties: settings sections only show for the relevant
// selection / item type instead of permanently (Md's rule).
// v2.15: groups are registered by builder snapshot-diff instead of fragile
// Y-position ranges (the old ranges hid "+ Add Box" in most modes and let
// prefab controls overflow the panel).
public partial class Main
{
    Panel _leftPanel, _rightPanel;
    Label _propsHint;
    readonly List<Control> _transformControls = new();
    readonly List<Control> _patchControls = new();
    readonly List<Control> _bridgeControls = new();
    readonly List<Control> _roadSideControls = new();
    readonly List<Control> _prefabControls = new();

    static HashSet<Control> SnapshotChildren(Control panel) =>
        panel.GetChildren().OfType<Control>().ToHashSet();

    static void RegisterGroup(List<Control> group, Control panel,
        HashSet<Control> before)
    {
        foreach (var c in panel.GetChildren().OfType<Control>())
            if (!before.Contains(c) && !group.Contains(c))
                group.Add(c);
    }

    void CollectPropertyGroups()
    {
        _propsHint = MakeLabel("", new Vector2(10, 76), _rightPanel, 13);
        _propsHint.AddThemeColorOverride("font_color", UiMuted);
    }

    static void SetGroupVisible(List<Control> group, bool visible)
    {
        foreach (var c in group)
            if (IsInstanceValid(c) && c.Visible != visible) c.Visible = visible;
    }

    void UpdatePropertiesPanel()
    {
        if (_rightPanel == null) return;
        bool boxSelected = _selected != null;
        SetGroupVisible(_transformControls, boxSelected);
        SetGroupVisible(_patchControls, _itemType == "Bezier Patch");
        SetGroupVisible(_bridgeControls, _itemType == "Road");
        SetGroupVisible(_roadSideControls, _itemType == "Road");
        SetGroupVisible(_prefabControls, _itemType == "Prefab");

        if (_multiSel.Count > 1)
        {
            // Multi-object properties overlay panel shows the actions.
            _propsName.Text = $"{_multiSel.Count} items selected";
            _propsHint.Visible = false;
            return;
        }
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
                "Drag = move   RGB arrow = axis\n" +
                "Rotate/Scale tool drag = edit\n" +
                "R = rotate 15°   Del = delete\n" +
                "Esc = cancel drag / deselect";
        }
        else
        {
            _propsName.Text = "Nothing selected";
            _propsHint.Text = _itemType switch
            {
                "Road" => "Click ground = road node\nNode click = select + drag\nFinished road end click\n= connect / continue",
                "Prefab" => "Click ground = place junction\nCenter click = select + drag",
                "Bezier Patch" => "Click ground = place patch\nYellow point drag = height",
                "Sign" => "Click ground = place sign",
                "Trigger" => "Click ground = place trigger",
                "Water" => "Click ground = place water",
                "Terrain" => "Click ground = place terrain\nBrush drag = sculpt / paint\nMove brush = select + drag",
                "Model" => "Assets theke model place koro\nPlaced model click = move",
                _ => "Point/object click korle\nselect + RGB arrow asbe,\ndrag kore move koro"
            };
        }
    }
}
