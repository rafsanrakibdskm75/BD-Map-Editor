using Godot;
using System.Collections.Generic;

// v2.15.0 UI A-to-Z overhaul: ONE dark theme for the whole editor
// (godot-ui-control skill: style with a single Theme, per-node overrides
// only for exceptions; game-ui-ux: readable sizes, clear active state,
// contrast). Before this, every control used the default Godot theme and
// panels had ad-hoc flat styleboxes, so the UI looked unfinished and the
// active tool/item was invisible.
public partial class Main
{
    // Palette (dark slate + teal accent, ETS2-editor-ish)
    static readonly Color UiBg = new(0.075f, 0.09f, 0.12f, 0.98f);
    static readonly Color UiPanel = new(0.11f, 0.13f, 0.17f, 0.98f);
    static readonly Color UiPanelLight = new(0.16f, 0.19f, 0.25f, 1f);
    static readonly Color UiBorder = new(0.28f, 0.34f, 0.44f, 1f);
    static readonly Color UiText = new(0.92f, 0.94f, 0.97f, 1f);
    static readonly Color UiMuted = new(0.62f, 0.69f, 0.79f, 1f);
    static readonly Color UiAccent = new(0.10f, 0.72f, 0.62f, 1f);
    static readonly Color UiAccentDark = new(0.07f, 0.42f, 0.37f, 1f);
    static readonly Color UiHover = new(0.22f, 0.27f, 0.36f, 1f);
    static readonly Color UiPressed = new(0.08f, 0.50f, 0.44f, 1f);

    Theme _uiTheme;
    readonly Dictionary<string, Button> _toolButtons = new();
    readonly List<(Button Btn, string Item)> _itemButtons = new();
    readonly List<(Button Btn, string Tool)> _quickToolMap = new();

    static StyleBoxFlat UiBox(Color bg, Color border, int radius = 6,
        int padX = 10, int padY = 5, int borderW = 1)
    {
        var sb = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            CornerRadiusTopLeft = radius,
            CornerRadiusTopRight = radius,
            CornerRadiusBottomLeft = radius,
            CornerRadiusBottomRight = radius,
            ContentMarginLeft = padX,
            ContentMarginRight = padX,
            ContentMarginTop = padY,
            ContentMarginBottom = padY,
            ShadowColor = new Color(0, 0, 0, 0.35f),
            ShadowSize = 3,
            ShadowOffset = new Vector2(0, 2)
        };
        sb.SetBorderWidthAll(borderW);
        return sb;
    }

    Theme BuildUiTheme()
    {
        var t = new Theme();
        t.DefaultFontSize = 14;

        void StyleButton(string type)
        {
            t.SetStylebox("normal", type, UiBox(UiPanelLight, UiBorder));
            t.SetStylebox("hover", type, UiBox(UiHover, UiAccent));
            t.SetStylebox("pressed", type, UiBox(UiPressed, UiAccent));
            t.SetStylebox("focus", type, UiBox(new Color(0, 0, 0, 0), UiAccent, 6, 10, 5, 2));
            t.SetStylebox("disabled", type, UiBox(new Color(0.10f, 0.11f, 0.14f), new Color(0.2f, 0.22f, 0.27f)));
            t.SetColor("font_color", type, UiText);
            t.SetColor("font_hover_color", type, Colors.White);
            t.SetColor("font_pressed_color", type, Colors.White);
            t.SetColor("font_focus_color", type, UiText);
            t.SetColor("font_disabled_color", type, new Color(0.45f, 0.48f, 0.55f));
            t.SetFontSize("font_size", type, 14);
        }
        StyleButton("Button");
        StyleButton("MenuButton");
        StyleButton("OptionButton");
        StyleButton("CheckButton");

        t.SetColor("font_color", "Label", UiText);
        t.SetFontSize("font_size", "Label", 14);

        t.SetStylebox("panel", "Panel", UiBox(UiPanel, UiBorder, 8, 0, 0));
        t.SetStylebox("panel", "PanelContainer", UiBox(UiPanel, UiBorder, 8, 8, 8));

        // text fields
        foreach (var type in new[] { "LineEdit", "TextEdit" })
        {
            t.SetStylebox("normal", type, UiBox(new Color(0.07f, 0.085f, 0.11f), UiBorder, 6, 8, 5));
            t.SetStylebox("focus", type, UiBox(new Color(0.07f, 0.085f, 0.11f), UiAccent, 6, 8, 5, 2));
            t.SetColor("font_color", type, UiText);
            t.SetColor("font_placeholder_color", type, UiMuted);
            t.SetColor("caret_color", type, UiAccent);
            t.SetFontSize("font_size", type, 14);
        }
        t.SetStylebox("normal", "SpinBox", UiBox(new Color(0.07f, 0.085f, 0.11f), UiBorder, 6, 6, 4));
        t.SetColor("font_color", "SpinBox", UiText);
        t.SetFontSize("font_size", "SpinBox", 13);

        // popup menus
        t.SetStylebox("panel", "PopupMenu", UiBox(UiPanel, UiBorder, 8, 4, 4));
        t.SetStylebox("hover", "PopupMenu", UiBox(UiAccentDark, UiAccentDark, 4, 8, 3, 0));
        t.SetColor("font_color", "PopupMenu", UiText);
        t.SetColor("font_hover_color", "PopupMenu", Colors.White);
        t.SetFontSize("font_size", "PopupMenu", 14);
        t.SetStylebox("panel", "PopupPanel", UiBox(UiPanel, UiBorder, 8, 6, 6));

        // checkboxes / sliders / progress
        t.SetColor("font_color", "CheckBox", UiText);
        t.SetFontSize("font_size", "CheckBox", 14);
        t.SetStylebox("slider", "HSlider", UiBox(new Color(0.07f, 0.085f, 0.11f), UiBorder, 4, 0, 0));
        t.SetStylebox("grabber_area", "HSlider", UiBox(UiAccent, UiAccent, 4, 0, 0, 0));
        t.SetStylebox("grabber_area_highlight", "HSlider", UiBox(UiAccent, UiAccent, 4, 0, 0, 0));
        t.SetStylebox("background", "ProgressBar", UiBox(new Color(0.07f, 0.085f, 0.11f), UiBorder, 5, 0, 0));
        t.SetStylebox("fill", "ProgressBar", UiBox(UiAccent, UiAccent, 5, 0, 0, 0));
        t.SetColor("font_color", "ProgressBar", UiText);

        // lists / trees / tabs / scrollbars
        t.SetStylebox("panel", "ItemList", UiBox(new Color(0.07f, 0.085f, 0.11f), UiBorder, 6, 4, 4));
        t.SetColor("font_color", "ItemList", UiText);
        t.SetColor("font_selected_color", "ItemList", Colors.White);
        t.SetStylebox("selected", "ItemList", UiBox(UiAccentDark, UiAccent, 4, 6, 3));
        t.SetStylebox("panel", "Tree", UiBox(new Color(0.07f, 0.085f, 0.11f), UiBorder, 6, 4, 4));
        t.SetColor("font_color", "Tree", UiText);
        t.SetStylebox("selected", "Tree", UiBox(UiAccentDark, UiAccent, 4, 6, 3));
        t.SetStylebox("scroll", "VScrollBar", UiBox(new Color(0.07f, 0.085f, 0.11f, 0.6f), UiBorder, 4, 0, 0, 0));
        t.SetStylebox("grabber", "VScrollBar", UiBox(UiBorder, UiBorder, 4, 0, 0, 0));
        t.SetStylebox("grabber_highlight", "VScrollBar", UiBox(UiAccent, UiAccent, 4, 0, 0, 0));
        t.SetStylebox("scroll", "HScrollBar", UiBox(new Color(0.07f, 0.085f, 0.11f, 0.6f), UiBorder, 4, 0, 0, 0));
        t.SetStylebox("grabber", "HScrollBar", UiBox(UiBorder, UiBorder, 4, 0, 0, 0));
        t.SetStylebox("grabber_highlight", "HScrollBar", UiBox(UiAccent, UiAccent, 4, 0, 0, 0));

        // rich text (validation report, help)
        t.SetStylebox("normal", "RichTextLabel", UiBox(new Color(0.07f, 0.085f, 0.11f), UiBorder, 6, 8, 6));
        t.SetColor("default_color", "RichTextLabel", UiText);
        t.SetFontSize("normal_font_size", "RichTextLabel", 14);

        // tooltips
        t.SetStylebox("panel", "TooltipPanel", UiBox(new Color(0.05f, 0.06f, 0.09f, 0.97f), UiAccent, 6, 8, 5));
        t.SetColor("font_color", "TooltipLabel", UiText);
        t.SetFontSize("font_size", "TooltipLabel", 13);

        // dialogs / windows inherit via theme on each Window (ApplyThemeToWindows)
        t.SetStylebox("embedded_border", "Window", UiBox(UiPanel, UiBorder, 8, 0, 0));
        t.SetColor("title_color", "Window", UiText);
        t.SetFontSize("title_font_size", "Window", 15);

        return t;
    }

    // Section header label style (accent, uppercase-ish, larger)
    Label MakeHeader(string text, Vector2 pos, Node parent)
    {
        var l = MakeLabel(text, pos, parent, 15);
        l.AddThemeColorOverride("font_color", UiAccent);
        return l;
    }

    // Active tool/item highlighting: toggle buttons get accent "pressed"
    // style from the theme; we just sync ButtonPressed without emitting.
    void RefreshToolButtons()
    {
        foreach (var (name, btn) in _toolButtons)
            if (IsInstanceValid(btn)) btn.SetPressedNoSignal(name == _tool);
        foreach (var (btn, tool) in _quickToolMap)
            if (IsInstanceValid(btn)) btn.SetPressedNoSignal(tool == _tool);
        foreach (var (btn, item) in _itemButtons)
            if (IsInstanceValid(btn)) btn.SetPressedNoSignal(item == _itemType);
    }

    // FileDialogs and other Windows are separate roots: give them the theme.
    void ApplyThemeToWindows(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is Window w && _uiTheme != null) w.Theme = _uiTheme;
            ApplyThemeToWindows(child);
        }
    }
}
