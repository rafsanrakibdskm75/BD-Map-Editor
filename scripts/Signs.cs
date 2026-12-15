using Godot;
using System.Collections.Generic;
using System.Linq;

// Sign item (video feature): place sign board, edit text, drag/rotate/delete.
public partial class Main
{
    public class SignData
    {
        public Vector3 Pos;
        public float RotY;
        public string Text = "Dhaka 10 km";
        // Roadside Pro sign templates (empty = legacy plain board)
        public string Template = "", Text2 = "";
        public float Size = 1f, PoleHeight = 3f;
        public Node3D Node;
        public string TexturePath = "", TintHex = "";
        public float TexScale = 1f;
        // v2.17.0 pro: hierarchy flags (persisted in DTO)
        public bool Hidden, Locked;
        public string Layer = "Default", GroupId = "";
    }

    readonly List<SignData> _signs = new();
    Node3D _signsRoot;
    SignData _selectedSign;
    bool _dragSign;
    Panel _signPanel;
    LineEdit _signTextEdit;

    void InitSigns(Control root)
    {
        _signsRoot = new Node3D { Name = "Signs" };
        AddChild(_signsRoot);
        _signPanel = MakePanel(new Rect2(620, 300, 360, 170));
        _signPanel.Visible = false;
        root.AddChild(_signPanel);
        MakeHeader("SIGN TEXT", new Vector2(16, 12), _signPanel);
        _signTextEdit = new LineEdit { Position = new Vector2(16, 48), Size = new Vector2(328, 34), Text = "Dhaka 10 km" };
        _signPanel.AddChild(_signTextEdit);
        MakeButton("Apply Text", new Vector2(16, 100), _signPanel, () =>
        {
            if (_selectedSign == null) return;
            PushUndo();
            _selectedSign.Text = _signTextEdit.Text;
            RebuildSign(_selectedSign);
            _signPanel.Visible = false;
        });
        MakeButton("Close", new Vector2(160, 100), _signPanel, () => _signPanel.Visible = false);

        // demo sign
        var demo = new SignData { Pos = new Vector3(14, 0, -18), RotY = 25, Text = "Dhaka 10 km" };
        _signs.Add(demo);
        RebuildSign(demo);
    }

    void RebuildSign(SignData sign)
    {
        if (!string.IsNullOrEmpty(sign.Template))
        {
            RebuildSignTemplate(sign);
            return;
        }
        sign.Node?.Free();
        var node = new Node3D { Name = "Sign", Position = sign.Pos, RotationDegrees = new Vector3(0, sign.RotY, 0) };
        var steel = new StandardMaterial3D { AlbedoColor = new Color(0.6f, 0.62f, 0.65f), Metallic = 0.7f, Roughness = 0.4f };
        foreach (float x in new[] { -1.4f, 1.4f })
            node.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.07f, BottomRadius = 0.07f, Height = 3f },
                Position = new Vector3(x, 1.5f, 0), MaterialOverride = steel
            });
        node.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(3.6f, 1.3f, 0.12f) },
            Position = new Vector3(0, 3.4f, 0),
            MaterialOverride = SignFaceMat(sign)
        });
        node.AddChild(new Label3D
        {
            Text = sign.Text, Position = new Vector3(0, 3.4f, 0.1f),
            FontSize = 96, PixelSize = 0.006f, Modulate = Colors.White, OutlineSize = 8
        });
        sign.Node = node;
        node.Visible = ItemEditorVisible(SelSign(sign));
        _signsRoot.AddChild(node);
    }

    bool TrySignPress(Vector2 mouse)
    {
        if (_itemType == "Sign")
        {
            var gp = GroundPoint(mouse, 0f);
            PushUndo();
            var sign = new SignData
            {
                Pos = new Vector3(Mathf.Snapped(gp.X, _gridSnap), 0, Mathf.Snapped(gp.Z, _gridSnap))
            };
            _signs.Add(sign);
            _selectedSign = sign; AttachGizmo(() => sign.Pos, p => { sign.Pos = p; sign.Node.Position = p; }, sign.Text);
            RebuildSign(sign);
            _signTextEdit.Text = sign.Text;
            _signPanel.Visible = true;
            SetStatus("Sign placed - text likhe Apply, drag move, R rotate, Del delete.");
            return true;
        }
        if (_itemType is "Select" or "Model")
            foreach (var sign in _signs)
                if (ScreenDist(sign.Pos + Vector3.Up * 3f, mouse) < ObjectPickPx)
                {
                    PushUndo();
                    _selectedSign = sign; AttachGizmo(() => sign.Pos, p => { sign.Pos = p; sign.Node.Position = p; }, sign.Text);
                    _dragSign = true;
                    _signTextEdit.Text = sign.Text;
                    _signPanel.Visible = true;
                    return true;
                }
        return false;
    }

    bool DragSignMotion(Vector2 mouse)
    {
        if (!_dragSign || _selectedSign == null) return false;
        var gp = GroundPoint(mouse, _selectedSign.Pos.Y);
        _selectedSign.Pos = new Vector3(Mathf.Snapped(gp.X, _gridSnap), _selectedSign.Pos.Y, Mathf.Snapped(gp.Z, _gridSnap));
        _selectedSign.Node.Position = _selectedSign.Pos;
        return true;
    }
}

public partial class Main
{
    // v2.14 sign face texture/tint/scale
    StandardMaterial3D SignFaceMat(SignData sign)
    {
        var tex = LoadUserTexture(sign.TexturePath);
        float sc = sign.TexScale > 0 ? sign.TexScale : 1f;
        return new StandardMaterial3D
        {
            AlbedoTexture = tex,
            AlbedoColor = !string.IsNullOrEmpty(sign.TintHex)
                ? ParseTint(sign.TintHex, Colors.White)
                : tex != null ? Colors.White : new Color(0.05f, 0.35f, 0.18f),
            Roughness = 0.6f,
            Uv1Scale = new Vector3(sc, sc, 1f),
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic
        };
    }
}
