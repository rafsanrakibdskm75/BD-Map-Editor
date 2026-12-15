using Godot;
using System;
using System.Collections.Generic;

// v2.17.0: drawn tool icons. Md: "Quick action a icon add kro represent
// tools ki use" - unicode symbols (↖ ✛ ═) did not say what a tool does.
// Every icon is drawn procedurally in C# at runtime (no image files to
// ship/lose in the exported PCK): shapes are rasterised on a 96x96
// canvas and downscaled for anti-aliasing, white/teal on transparent so
// they read on the dark theme, hover/active states come from the button
// theme (accent pressed bg) + icon modulate brightening on hover.
public partial class Main
{
    static readonly Dictionary<string, ImageTexture> _iconCache = new();

    // Palette
    static readonly Color IcW = new(0.94f, 0.96f, 0.99f);          // white
    static readonly Color IcT = new(0.16f, 0.85f, 0.74f);          // teal accent
    static readonly Color IcY = new(0.99f, 0.80f, 0.24f);          // yellow
    static readonly Color IcO = new(0.98f, 0.55f, 0.22f);          // orange
    static readonly Color IcR = new(0.95f, 0.38f, 0.34f);          // red
    static readonly Color IcB = new(0.35f, 0.68f, 0.98f);          // blue
    static readonly Color IcG = new(0.42f, 0.85f, 0.45f);          // green
    static readonly Color IcD = new(0.23f, 0.27f, 0.35f);          // dark fill
    static readonly Color IcM = new(0.62f, 0.69f, 0.79f);          // muted

    // Tiny raster canvas with shape helpers (96-unit space).
    sealed class Ic
    {
        public readonly Image Img = Image.CreateEmpty(96, 96, false, Image.Format.Rgba8);
        void Px(int x, int y, Color c)
        { if (x >= 0 && x < 96 && y >= 0 && y < 96) Img.SetPixel(x, y, c); }
        public void Disc(float cx, float cy, float r, Color c)
        {
            for (int y = (int)(cy - r - 1); y <= cy + r + 1; y++)
                for (int x = (int)(cx - r - 1); x <= cx + r + 1; x++)
                    if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r) Px(x, y, c);
        }
        public void Ring(float cx, float cy, float r, float w, Color c)
        {
            for (int y = (int)(cy - r - w); y <= cy + r + w; y++)
                for (int x = (int)(cx - r - w); x <= cx + r + w; x++)
                {
                    float d = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                    if (Mathf.Abs(d - r) <= w / 2) Px(x, y, c);
                }
        }
        public void Line(Vector2 a, Vector2 b, float w, Color c)
        {
            int steps = Math.Max(2, (int)(a.DistanceTo(b) * 2));
            for (int i = 0; i <= steps; i++)
            {
                var p = a.Lerp(b, i / (float)steps);
                Disc(p.X, p.Y, w / 2, c);
            }
        }
        public void Poly(float w, Color c, params Vector2[] pts)
        { for (int i = 1; i < pts.Length; i++) Line(pts[i - 1], pts[i], w, c); }
        public void Dash(Vector2 a, Vector2 b, float w, Color c, float on = 10, float off = 8)
        {
            float len = a.DistanceTo(b); var dir = (b - a) / len;
            for (float s = 0; s < len; s += on + off)
                Line(a + dir * s, a + dir * Math.Min(len, s + on), w, c);
        }
        public void Rect(float x, float y, float w, float h, Color c)
        {
            for (int j = (int)y; j < y + h; j++)
                for (int i = (int)x; i < x + w; i++) Px(i, j, c);
        }
        public void RectLine(float x, float y, float w, float h, float lw, Color c)
        {
            Poly(lw, c, new(x, y), new(x + w, y), new(x + w, y + h), new(x, y + h), new(x, y));
        }
        public void FillPoly(Color c, params Vector2[] pts)
        {
            float minY = 96, maxY = 0;
            foreach (var p in pts) { minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y); }
            for (int y = (int)minY; y <= maxY; y++)
                for (int x = 0; x < 96; x++)
                {
                    bool inside = false;
                    for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
                        if ((pts[i].Y > y) != (pts[j].Y > y) &&
                            x < (pts[j].X - pts[i].X) * (y - pts[i].Y) / (pts[j].Y - pts[i].Y) + pts[i].X)
                            inside = !inside;
                    if (inside) Px(x, y, c);
                }
        }
        public void Arc(float cx, float cy, float r, float a0, float a1, float w, Color c)
        {
            int steps = Math.Max(8, (int)(Mathf.Abs(a1 - a0) * r));
            Vector2 prev = default;
            for (int i = 0; i <= steps; i++)
            {
                float a = Mathf.Lerp(a0, a1, i / (float)steps);
                var p = new Vector2(cx + Mathf.Cos(a) * r, cy + Mathf.Sin(a) * r);
                if (i > 0) Line(prev, p, w, c);
                prev = p;
            }
        }
        // Arrow from a to b with filled head.
        public void Arrow(Vector2 a, Vector2 b, float w, Color c, float head = 15)
        {
            Line(a, b, w, c);
            var d = (b - a).Normalized();
            var n = new Vector2(-d.Y, d.X);
            FillPoly(c, b + d * 4, b - d * head + n * head * 0.55f, b - d * head - n * head * 0.55f);
        }
        public void Wave(float y, float amp, float w, Color c)
        {
            Vector2 prev = default;
            for (int x = 10; x <= 86; x += 2)
            {
                var p = new Vector2(x, y + Mathf.Sin((x - 10) / 76f * Mathf.Tau * 1.5f) * amp);
                if (x > 10) Line(prev, p, w, c);
                prev = p;
            }
        }
    }

    static Vector2 V(float x, float y) => new(x, y);

    // Draw one icon by name on a fresh canvas.
    static void DrawIcon(Ic g, string name)
    {
        switch (name)
        {
            case "select": // cursor arrow
                g.FillPoly(IcW, V(30, 12), V(30, 76), V(47, 61), V(57, 84), V(68, 79), V(58, 56), V(78, 56));
                g.Poly(4, IcT, V(30, 12), V(30, 76), V(47, 61), V(57, 84), V(68, 79), V(58, 56), V(78, 56), V(30, 12));
                break;
            case "move": // 4-way arrows
                g.Arrow(V(48, 48), V(48, 12), 8, IcW); g.Arrow(V(48, 48), V(48, 84), 8, IcW);
                g.Arrow(V(48, 48), V(12, 48), 8, IcW); g.Arrow(V(48, 48), V(84, 48), 8, IcW);
                g.Disc(48, 48, 8, IcT);
                break;
            case "rotate": // circular arrow
                g.Arc(48, 50, 30, -0.4f, 4.4f, 9, IcW);
                g.Arrow(V(72, 30), V(80, 16), 8, IcT, 17);
                g.Disc(48, 50, 6, IcT);
                break;
            case "scale": // expand corners + diagonal
                g.Poly(8, IcW, V(14, 36), V(14, 14), V(36, 14));
                g.Poly(8, IcW, V(60, 82), V(82, 82), V(82, 60));
                g.Arrow(V(34, 62), V(66, 30), 8, IcT, 16);
                g.Disc(34, 62, 6, IcT);
                break;
            case "road": // road trapezoid + yellow centre dashes
                g.FillPoly(IcD, V(30, 86), V(42, 10), V(54, 10), V(66, 86));
                g.Line(V(30, 86), V(42, 10), 6, IcW); g.Line(V(66, 86), V(54, 10), 6, IcW);
                g.Rect(46, 14, 4, 10, IcY); g.Rect(45, 32, 6, 13, IcY); g.Rect(44, 54, 8, 17, IcY);
                break;
            case "prefab": // cross junction
                g.Rect(38, 8, 20, 80, IcD); g.Rect(8, 38, 80, 20, IcD);
                g.Line(V(38, 8), V(38, 38), 5, IcW); g.Line(V(58, 8), V(58, 38), 5, IcW);
                g.Line(V(38, 58), V(38, 88), 5, IcW); g.Line(V(58, 58), V(58, 88), 5, IcW);
                g.Line(V(8, 38), V(38, 38), 5, IcW); g.Line(V(8, 58), V(38, 58), 5, IcW);
                g.Line(V(58, 38), V(88, 38), 5, IcW); g.Line(V(58, 58), V(88, 58), 5, IcW);
                g.Rect(42, 42, 12, 12, IcT);
                break;
            case "patch": // bezier grid + control points
                for (int i = 0; i < 3; i++)
                {
                    float p = 18 + i * 30;
                    g.Line(V(p, 18), V(p, 78), 5, IcM); g.Line(V(18, p), V(78, p), 5, IcM);
                }
                g.Arc(48, 78, 30, Mathf.Pi, Mathf.Tau, 6, IcT);
                foreach (var p in new[] { V(18, 18), V(48, 18), V(78, 18), V(18, 48), V(78, 48), V(18, 78), V(48, 78), V(78, 78) })
                    g.Disc(p.X, p.Y, 7, IcY);
                g.Disc(48, 48, 8, IcT);
                break;
            case "terrain": // mountains
                g.FillPoly(new Color(0.16f, 0.42f, 0.30f), V(8, 82), V(34, 34), V(50, 60), V(64, 26), V(88, 82));
                g.Poly(6, IcG, V(8, 82), V(34, 34), V(50, 60), V(64, 26), V(88, 82));
                g.Disc(76, 18, 8, IcY);
                g.Line(V(8, 86), V(88, 86), 6, IcW);
                break;
            case "model": case "assets": // isometric cube
                g.FillPoly(IcT, V(48, 12), V(80, 30), V(48, 48), V(16, 30));
                g.FillPoly(new Color(0.30f, 0.38f, 0.50f), V(16, 30), V(48, 48), V(48, 84), V(16, 66));
                g.FillPoly(new Color(0.20f, 0.26f, 0.36f), V(80, 30), V(48, 48), V(48, 84), V(80, 66));
                g.Poly(5, IcW, V(48, 12), V(80, 30), V(80, 66), V(48, 84), V(16, 66), V(16, 30), V(48, 12));
                g.Line(V(16, 30), V(48, 48), 5, IcW); g.Line(V(80, 30), V(48, 48), 5, IcW);
                g.Line(V(48, 48), V(48, 84), 5, IcW);
                break;
            case "sign": // signpost board with arrow
                g.Line(V(48, 44), V(48, 88), 9, IcM);
                g.Rect(14, 12, 68, 34, new Color(0.10f, 0.45f, 0.28f));
                g.RectLine(14, 12, 68, 34, 5, IcW);
                g.Arrow(V(28, 29), V(66, 29), 8, IcW, 15);
                break;
            case "trigger": // dashed zone + target
                g.Dash(V(14, 14), V(82, 14), 7, IcO); g.Dash(V(82, 14), V(82, 82), 7, IcO);
                g.Dash(V(82, 82), V(14, 82), 7, IcO); g.Dash(V(14, 82), V(14, 14), 7, IcO);
                g.Ring(48, 48, 16, 7, IcO); g.Disc(48, 48, 7, IcY);
                break;
            case "water": // waves
                g.Wave(30, 8, 9, IcB); g.Wave(50, 8, 9, IcT); g.Wave(70, 8, 9, IcB);
                break;
            case "box": // cube + plus badge
                DrawIcon(g, "model");
                g.Disc(78, 20, 16, IcT); g.Ring(78, 20, 16, 4, IcW);
                g.Line(V(70, 20), V(86, 20), 7, IcW); g.Line(V(78, 12), V(78, 28), 7, IcW);
                break;
            case "measure": // ruler diagonal
                g.FillPoly(IcY, V(16, 66), V(66, 16), V(82, 32), V(32, 82));
                g.Poly(5, IcD, V(16, 66), V(66, 16), V(82, 32), V(32, 82), V(16, 66));
                for (int i = 1; i <= 4; i++)
                {
                    var p = V(16, 66).Lerp(V(66, 16), i / 5f);
                    g.Line(p, p + V(9, 9) * (i % 2 == 0 ? 1.4f : 0.9f), 5, IcD);
                }
                break;
            case "bridge": // arch bridge
                g.Line(V(8, 38), V(88, 38), 9, IcW);
                g.Arc(48, 82, 34, Mathf.Pi, Mathf.Tau, 8, IcT);
                g.Line(V(18, 38), V(18, 84), 8, IcM); g.Line(V(78, 38), V(78, 84), 8, IcM);
                g.Line(V(34, 38), V(34, 56), 6, IcM); g.Line(V(48, 38), V(48, 48), 6, IcM);
                g.Line(V(62, 38), V(62, 56), 6, IcM);
                g.Dash(V(12, 38), V(84, 38), 5, IcY, 9, 8);
                break;
            case "texture": // image frame + sun + mountain
                g.Rect(12, 16, 72, 64, IcD); g.RectLine(12, 16, 72, 64, 6, IcW);
                g.Disc(66, 34, 9, IcY);
                g.FillPoly(IcG, V(16, 76), V(40, 44), V(54, 62), V(64, 50), V(80, 76));
                break;
            case "save": // floppy disk
                g.FillPoly(IcB, V(16, 14), V(66, 14), V(82, 30), V(82, 82), V(16, 82));
                g.Rect(30, 14, 34, 24, IcW); g.Rect(52, 18, 8, 16, IcD);
                g.Rect(28, 52, 42, 30, IcW); g.Rect(34, 60, 30, 5, IcM); g.Rect(34, 70, 30, 5, IcM);
                break;
            case "load": // folder
                g.FillPoly(IcY, V(12, 30), V(40, 30), V(48, 40), V(84, 40), V(84, 78), V(12, 78));
                g.Poly(5, IcO, V(12, 30), V(40, 30), V(48, 40), V(84, 40), V(84, 78), V(12, 78), V(12, 30));
                g.Line(V(12, 52), V(84, 52), 5, IcO);
                break;
            case "undo": // curved arrow left
                g.Arc(54, 54, 28, -2.2f, 1.9f, 10, IcW);
                g.Arrow(V(30, 34), V(16, 22), 9, IcT, 18);
                break;
            case "redo": // curved arrow right
                g.Arc(42, 54, 28, 1.24f, 5.34f, 10, IcW);
                g.Arrow(V(66, 34), V(80, 22), 9, IcT, 18);
                break;
            case "delete": // trash can
                g.Line(V(16, 26), V(80, 26), 9, IcR);
                g.Line(V(38, 26), V(38, 16), 8, IcR); g.Line(V(58, 26), V(58, 16), 8, IcR);
                g.Line(V(38, 16), V(58, 16), 8, IcR);
                g.FillPoly(new Color(0.35f, 0.40f, 0.50f), V(24, 32), V(72, 32), V(66, 84), V(30, 84));
                g.Line(V(40, 42), V(42, 74), 6, IcW); g.Line(V(56, 42), V(54, 74), 6, IcW);
                break;
            case "duplicate": // two overlapping squares
                g.Rect(14, 30, 48, 48, IcD); g.RectLine(14, 30, 48, 48, 7, IcM);
                g.Rect(34, 14, 48, 48, IcD); g.RectLine(34, 14, 48, 48, 7, IcT);
                break;
            case "check": // shield + checkmark
                g.FillPoly(new Color(0.10f, 0.40f, 0.36f), V(48, 10), V(78, 20), V(78, 48), V(48, 86), V(18, 48), V(18, 20));
                g.Poly(6, IcT, V(48, 10), V(78, 20), V(78, 48), V(48, 86), V(18, 48), V(18, 20), V(48, 10));
                g.Poly(10, IcW, V(32, 48), V(44, 60), V(66, 34));
                break;
            case "export": // tray + arrow out
                g.Arrow(V(48, 58), V(48, 14), 10, IcT, 19);
                g.Poly(9, IcW, V(14, 52), V(14, 82), V(82, 82), V(82, 52));
                break;
            case "update": // download arrow into tray
                g.Arrow(V(48, 12), V(48, 56), 10, IcT, 19);
                g.Poly(9, IcW, V(14, 62), V(14, 84), V(82, 84), V(82, 62));
                break;
            case "settings": // gear
                for (int i = 0; i < 8; i++)
                {
                    float a = i * Mathf.Tau / 8;
                    var p = V(48 + Mathf.Cos(a) * 30, 48 + Mathf.Sin(a) * 30);
                    g.Disc(p.X, p.Y, 11, IcM);
                }
                g.Disc(48, 48, 27, IcM); g.Disc(48, 48, 13, IcD); g.Ring(48, 48, 13, 5, IcT);
                break;
            case "help": // question mark
                g.Arc(48, 36, 17, Mathf.Pi * 0.95f, Mathf.Tau * 1.08f, 11, IcY);
                g.Line(V(48, 52), V(48, 64), 11, IcY);
                g.Disc(48, 80, 7, IcY);
                break;
            case "about": // info i in circle
                g.Ring(48, 48, 34, 8, IcB);
                g.Disc(48, 30, 7, IcW); g.Line(V(48, 46), V(48, 70), 11, IcW);
                break;
            case "new": // page + plus
                g.FillPoly(IcW, V(26, 10), V(58, 10), V(74, 26), V(74, 86), V(26, 86));
                g.FillPoly(IcM, V(58, 10), V(74, 26), V(58, 26));
                g.Line(V(40, 54), V(62, 54), 9, IcT); g.Line(V(51, 43), V(51, 65), 9, IcT);
                break;
            case "recent": // clock
                g.Ring(48, 48, 34, 8, IcW);
                g.Line(V(48, 48), V(48, 26), 9, IcT); g.Line(V(48, 48), V(64, 56), 9, IcT);
                g.Disc(48, 48, 6, IcY);
                break;
            case "hierarchy": // tree: root node + branches + child rows
                g.Rect(14, 12, 30, 16, IcT);
                g.Line(V(29, 28), V(29, 78), 7, IcW);
                g.Line(V(29, 44), V(52, 44), 7, IcW);
                g.Line(V(29, 64), V(52, 64), 7, IcW);
                g.Rect(52, 36, 32, 16, IcW);
                g.Rect(52, 56, 32, 16, IcY);
                break;
            default: // fallback: teal dot in ring (never blank)
                g.Ring(48, 48, 30, 8, IcT); g.Disc(48, 48, 10, IcW);
                break;
        }
    }

    // Cached icon texture at display size (drawn 96 -> downscaled = AA).
    static ImageTexture ToolIcon(string name, int size = 30)
    {
        string key = name + "@" + size;
        if (_iconCache.TryGetValue(key, out var tex)) return tex;
        var g = new Ic();
        DrawIcon(g, name);
        g.Img.Resize(size, size, Image.Interpolation.Lanczos);
        tex = ImageTexture.CreateFromImage(g.Img);
        _iconCache[key] = tex;
        return tex;
    }

    // Attach icon + hover brightening to a button.
    static void SetBtnIcon(Button b, string name, int size = 30)
    {
        b.Icon = ToolIcon(name, size);
        b.ExpandIcon = false;
        b.AddThemeConstantOverride("h_separation", 6);
        b.MouseEntered += () => b.Modulate = new Color(1.25f, 1.25f, 1.25f);
        b.MouseExited += () => b.Modulate = Colors.White;
    }
}
