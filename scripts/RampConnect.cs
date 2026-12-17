using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

// Ramp Connect tool (v2.17.0): reference-UI workflow
// for highway entrance/exit ramps - select main highway, pick side,
// draw ramp spline, configure (Geometry/Marking/Gore/Shoulder/
// Elevation/Advanced tabs), blue live preview + labels, Generate /
// Apply creates ramp road + connection + acceleration lane + merge
// taper + gore chevrons + markings. Preview/labels are editor-only
// (stripped from GLB/OBJ export). BD ramp presets + user presets.
public partial class Main
{
    public static readonly string[] RampConnectKinds =
    {
        "Entrance (Merge)", "Exit (Diverge)", "Parallel Accel Lane",
        "Tapered Accel Lane", "Lane Drop", "Auxiliary Lane",
        "Flyover Entrance", "Flyover Exit",
    };

    static string RampKindToConnectionType(string kind) => kind switch
    {
        "Exit (Diverge)" => "Deceleration",
        "Flyover Exit" => "ExitRamp",
        "Lane Drop" => "LaneDrop",
        "Auxiliary Lane" => "SlipRoad",
        "Flyover Entrance" => "EntryRamp",
        _ => "Acceleration",
    };

    // BD ramp presets: values only, fully editable after applying.
    public class RampPreset
    {
        public string Name = "";
        public Dictionary<string, float> V = new();
    }

    static RampPreset MkPreset(string name, params (string, float)[] vals)
    {
        var p = new RampPreset { Name = name };
        foreach (var (k, v) in vals) p.V[k] = v;
        return p;
    }

    public static readonly List<RampPreset> BdRampPresets = new()
    {
        MkPreset("Bangladesh National Highway",
            ("AccelLength", 250), ("TaperLength", 80), ("RampWidth", 7),
            ("AccelWidth", 3.5f), ("MainLanes", 4), ("RampRadius", 120),
            ("EntryCurve", 150), ("ExitCurve", 150), ("Gradient", 2.5f),
            ("Superelevation", 6), ("ShoulderWidth", 2.5f),
            ("GoreWidth", 3.5f), ("GoreLength", 80),
            ("ChevronAngle", 45), ("ChevronSpacing", 6),
            ("ChevronWidth", 0.45f), ("MergeAngle", 3)),
        MkPreset("Bangladesh Expressway",
            ("AccelLength", 300), ("TaperLength", 100), ("RampWidth", 7.5f),
            ("AccelWidth", 3.75f), ("MainLanes", 6), ("RampRadius", 180),
            ("EntryCurve", 200), ("ExitCurve", 200), ("Gradient", 2),
            ("Superelevation", 5), ("ShoulderWidth", 3),
            ("GoreWidth", 4), ("GoreLength", 100),
            ("ChevronAngle", 45), ("ChevronSpacing", 7),
            ("ChevronWidth", 0.5f), ("MergeAngle", 2.5f)),
        MkPreset("Dhaka Urban Highway",
            ("AccelLength", 140), ("TaperLength", 50), ("RampWidth", 6.5f),
            ("AccelWidth", 3.25f), ("MainLanes", 4), ("RampRadius", 80),
            ("EntryCurve", 100), ("ExitCurve", 100), ("Gradient", 3.5f),
            ("Superelevation", 4), ("ShoulderWidth", 1.5f),
            ("GoreWidth", 2.5f), ("GoreLength", 50),
            ("ChevronAngle", 40), ("ChevronSpacing", 5),
            ("ChevronWidth", 0.4f), ("MergeAngle", 5)),
        MkPreset("Rural Highway",
            ("AccelLength", 120), ("TaperLength", 45), ("RampWidth", 5.5f),
            ("AccelWidth", 3), ("MainLanes", 2), ("RampRadius", 90),
            ("EntryCurve", 110), ("ExitCurve", 110), ("Gradient", 3),
            ("Superelevation", 5), ("ShoulderWidth", 1.5f),
            ("GoreWidth", 2), ("GoreLength", 45),
            ("ChevronAngle", 45), ("ChevronSpacing", 5),
            ("ChevronWidth", 0.4f), ("MergeAngle", 4)),
        MkPreset("Flyover Entrance",
            ("AccelLength", 180), ("TaperLength", 60), ("RampWidth", 7),
            ("AccelWidth", 3.5f), ("MainLanes", 4), ("RampRadius", 100),
            ("EntryCurve", 160), ("ExitCurve", 120), ("Gradient", 4),
            ("Superelevation", 6), ("ShoulderWidth", 2),
            ("GoreWidth", 3), ("GoreLength", 60),
            ("ChevronAngle", 45), ("ChevronSpacing", 6),
            ("ChevronWidth", 0.45f), ("MergeAngle", 3.5f),
            ("Elevation", 6.5f)),
        MkPreset("Flyover Exit",
            ("AccelLength", 180), ("TaperLength", 60), ("RampWidth", 7),
            ("AccelWidth", 3.5f), ("MainLanes", 4), ("RampRadius", 100),
            ("EntryCurve", 120), ("ExitCurve", 160), ("Gradient", 4),
            ("Superelevation", 6), ("ShoulderWidth", 2),
            ("GoreWidth", 3), ("GoreLength", 60),
            ("ChevronAngle", 45), ("ChevronSpacing", 6),
            ("ChevronWidth", 0.45f), ("MergeAngle", 3.5f),
            ("Elevation", 6.5f)),
        MkPreset("Toll Plaza Approach",
            ("AccelLength", 200), ("TaperLength", 90), ("RampWidth", 10.5f),
            ("AccelWidth", 3.5f), ("MainLanes", 6), ("RampRadius", 150),
            ("EntryCurve", 180), ("ExitCurve", 180), ("Gradient", 1.5f),
            ("Superelevation", 3), ("ShoulderWidth", 3),
            ("GoreWidth", 4.5f), ("GoreLength", 90),
            ("ChevronAngle", 50), ("ChevronSpacing", 6),
            ("ChevronWidth", 0.5f), ("MergeAngle", 2)),
        MkPreset("Highway Interchange",
            ("AccelLength", 220), ("TaperLength", 75), ("RampWidth", 7),
            ("AccelWidth", 3.5f), ("MainLanes", 4), ("RampRadius", 130),
            ("EntryCurve", 170), ("ExitCurve", 170), ("Gradient", 3),
            ("Superelevation", 6), ("ShoulderWidth", 2.5f),
            ("GoreWidth", 3.5f), ("GoreLength", 75),
            ("ChevronAngle", 45), ("ChevronSpacing", 6),
            ("ChevronWidth", 0.45f), ("MergeAngle", 3)),
    };

    // ---------------------------------------------------------- state
    Panel _rampPanel;
    readonly Dictionary<string, SpinBox> _rcSpins = new();
    readonly Dictionary<string, List<Control>> _rcTabCtrls = new();
    readonly List<Button> _rcTabButtons = new();
    string _rcTab = "Geometry";
    OptionButton _rcKindOpt, _rcTargetOpt, _rcPresetOpt;
    CheckBox _rcAccelCheck, _rcGoreCheck, _rcLabelsCheck, _rcAutoMarkCheck;
    Button _rcLeftBtn, _rcRightBtn;
    Label _rcStatus, _rcMainLabel;
    RoadData _rcMain;
    string _rcSide = "Right";
    readonly List<Vector3> _rcNodes = new();
    Node3D _rcLabelsRoot, _rcDrawRoot;
    RoadConnection _rcPreviewConn;
    bool _rcRefreshing;

    float RcVal(string key, float def = 0f) =>
        _rcSpins.TryGetValue(key, out var sp) ? (float)sp.Value : def;

    void RcSet(string key, float v)
    {
        if (_rcSpins.TryGetValue(key, out var sp)) sp.Value = v;
    }

    string RcKind => _rcKindOpt != null
        ? RampConnectKinds[Math.Max(0, _rcKindOpt.Selected)]
        : RampConnectKinds[0];

    // ------------------------------------------------------------- UI
    SpinBox RcSpin(Control parent, string label, string key,
        float x, float y, double min, double max, double val,
        double step = 1, string tab = null)
    {
        var lab = MakeLabel(label, new Vector2(x, y), parent, 13);
        var sp = new SpinBox
        {
            MinValue = min, MaxValue = max, Step = step, Value = val,
            Position = new Vector2(x + 168, y - 4),
            Size = new Vector2(92, 28),
        };
        sp.ValueChanged += _ => { if (!_rcRefreshing) RcLivePreview(); };
        parent.AddChild(sp);
        _rcSpins[key] = sp;
        if (tab != null)
        {
            if (!_rcTabCtrls.ContainsKey(tab))
                _rcTabCtrls[tab] = new List<Control>();
            _rcTabCtrls[tab].Add(lab);
            _rcTabCtrls[tab].Add(sp);
        }
        return sp;
    }

    void RcTab(string tab)
    {
        _rcTab = tab;
        foreach (var (name, ctrls) in _rcTabCtrls)
            foreach (var c in ctrls) c.Visible = name == tab;
        foreach (var b in _rcTabButtons)
            b.ButtonPressed = b.Text == tab;
    }

    void BuildRampConnectUi(Control root, Panel left)
    {
        var toolBtn = new Button
        {
            Text = "Ramp Connect", ToggleMode = true,
            TooltipText = "Ramp Connect: main highway select, side, " +
                          "ramp spline draw, accel lane + gore generate",
            Position = new Vector2(10, 308), Size = new Vector2(210, 32),
        };
        SetBtnIcon(toolBtn, "road", 20);
        toolBtn.Pressed += () =>
        {
            SetItemType("Ramp Connect");
            _rampPanel.Visible = true;
            RefreshRampPanel();
        };
        left.AddChild(toolBtn);
        _itemButtons.Add((toolBtn, "Ramp Connect"));

        _rampPanel = MakePanel(new Rect2(308, 84, 712, 772));
        _rampPanel.Visible = false;
        root.AddChild(_rampPanel);
        var p = _rampPanel;
        MakeHeader("RAMP CONNECT - acceleration lane / merge / gore",
            new Vector2(16, 10), p);
        MakeButton("Close", new Vector2(646, 8), p,
            () => { _rampPanel.Visible = false; ClearRampPreview(); });
        _rcMainLabel = MakeLabel(
            "1) Main highway click koro  2) Side select  " +
            "3) Ramp spline draw (click node, Enter = finish)",
            new Vector2(16, 36), p, 13);

        // ---- configure block (reference panel 2)
        MakeLabel("Connect Type:", new Vector2(16, 64), p, 13);
        _rcKindOpt = new OptionButton
            { Position = new Vector2(184, 60), Size = new Vector2(210, 30) };
        foreach (var k in RampConnectKinds) _rcKindOpt.AddItem(k);
        _rcKindOpt.ItemSelected += _ => RcLivePreview();
        p.AddChild(_rcKindOpt);
        MakeLabel("Merge Side:", new Vector2(420, 64), p, 13);
        _rcLeftBtn = new Button
        {
            Text = "Left", ToggleMode = true,
            Position = new Vector2(510, 60), Size = new Vector2(70, 30),
        };
        _rcRightBtn = new Button
        {
            Text = "Right", ToggleMode = true, ButtonPressed = true,
            Position = new Vector2(584, 60), Size = new Vector2(80, 30),
        };
        _rcLeftBtn.Pressed += () => SetRampSide("Left");
        _rcRightBtn.Pressed += () => SetRampSide("Right");
        p.AddChild(_rcLeftBtn); p.AddChild(_rcRightBtn);

        _rcAccelCheck = new CheckBox
        {
            Text = "Acceleration Lane", ButtonPressed = true,
            Position = new Vector2(16, 98),
        };
        _rcAccelCheck.Toggled += _ => RcLivePreview();
        p.AddChild(_rcAccelCheck);
        _rcGoreCheck = new CheckBox
        {
            Text = "Gore Area", ButtonPressed = true,
            Position = new Vector2(220, 98),
        };
        _rcGoreCheck.Toggled += _ => RcLivePreview();
        p.AddChild(_rcGoreCheck);
        _rcLabelsCheck = new CheckBox
        {
            Text = "Labels", ButtonPressed = true,
            Position = new Vector2(360, 98),
        };
        _rcLabelsCheck.Toggled += _ => RcLivePreview();
        p.AddChild(_rcLabelsCheck);
        _rcAutoMarkCheck = new CheckBox
        {
            Text = "Auto markings (off = nijer marks jog koro)",
            ButtonPressed = false,
            Position = new Vector2(440, 98),
        };
        _rcAutoMarkCheck.Toggled += _ => RcLivePreview();
        p.AddChild(_rcAutoMarkCheck);

        RcSpin(p, "Accel. Lane Length (m):", "AccelLength",
            16, 132, 10, 2000, 250, 5);
        RcSpin(p, "Merge Taper Length (m):", "TaperLength",
            380, 132, 5, 1000, 80, 5);
        RcSpin(p, "Ramp Width (m):", "RampWidth",
            16, 166, 3, 21, 7, 0.5);
        RcSpin(p, "Accel. Lane Width (m):", "AccelWidth",
            380, 166, 1.5, 14, 3.5, 0.1);
        RcSpin(p, "Main Highway Lanes:", "MainLanes",
            16, 200, 1, 12, 4);
        MakeLabel("Target Merge Lane:", new Vector2(380, 200), p, 13);
        _rcTargetOpt = new OptionButton
            { Position = new Vector2(548, 196), Size = new Vector2(116, 30) };
        foreach (var t in new[] { "Outer Lane", "New Lane",
                                  "Lane 2", "Lane 3" })
            _rcTargetOpt.AddItem(t);
        _rcTargetOpt.ItemSelected += _ => RcLivePreview();
        p.AddChild(_rcTargetOpt);

        var genBtn = MakeButton("Generate", new Vector2(16, 238), p,
            () => GenerateRampPreview(),
            "Blue preview + labels (apply na kore dekho)");
        genBtn.Size = new Vector2(150, 34);
        var applyBtn = MakeButton("Apply", new Vector2(178, 238), p,
            () => ApplyRampConnect(),
            "Ramp road + connection + markings save koro");
        applyBtn.Size = new Vector2(120, 34);
        MakeButton("Regenerate", new Vector2(310, 238), p,
            () => GenerateRampPreview());
        MakeButton("Reset", new Vector2(440, 238), p, ResetRampConnect);
        MakeButton("Clear Draw", new Vector2(530, 238), p, () =>
        {
            _rcNodes.Clear(); RebuildRampDraw();
            SetStatus("Ramp draw clear. Notun kore node click koro.");
        });

        // ---- customization tabs (reference panel 4)
        string[] tabs = { "Geometry", "Marking", "Gore", "Shoulder",
                          "Elevation", "Advanced" };
        for (int i = 0; i < tabs.Length; i++)
        {
            string tab = tabs[i];
            var b = new Button
            {
                Text = tab, ToggleMode = true,
                Position = new Vector2(16 + i * 114, 286),
                Size = new Vector2(108, 30),
            };
            b.Pressed += () => RcTab(tab);
            p.AddChild(b);
            _rcTabButtons.Add(b);
        }
        float ty = 330;
        RcSpin(p, "Ramp Radius (m):", "RampRadius", 16, ty, 20, 600, 120, 5, "Geometry");
        RcSpin(p, "Entry Curve Length (m):", "EntryCurve", 380, ty, 10, 600, 150, 5, "Geometry");
        RcSpin(p, "Exit Curve Length (m):", "ExitCurve", 16, ty + 36, 10, 600, 150, 5, "Geometry");
        RcSpin(p, "Ramp Start Dist (m):", "StartDistance", 380, ty + 36, 0, 100000, 60, 5, "Geometry");
        RcSpin(p, "Superelevation (%):", "Superelevation", 16, ty + 72, 0, 12, 6, 0.5, "Geometry");
        RcSpin(p, "Sidewalk Width (m):", "SidewalkWidth", 380, ty + 72, 0, 6, 0, 0.5, "Geometry");

        RcSpin(p, "Marking Width (m):", "MarkWidth", 16, ty, 0.05, 1, 0.18, 0.01, "Marking");
        RcSpin(p, "Dash Length (m):", "MarkDashOn", 380, ty, 0, 12, 3, 0.5, "Marking");
        RcSpin(p, "Dash Gap (m):", "MarkDashOff", 16, ty + 36, 0, 12, 4.5, 0.5, "Marking");
        RcSpin(p, "Marking Opacity:", "MarkOpacity", 380, ty + 36, 0.1, 1, 1, 0.05, "Marking");
        var markBtn = MakeButton("Marking Properties tabs...",
            new Vector2(16, ty + 76), p, () => ShowMarkingTabsPanel());
        RegisterRcTab("Marking", markBtn);

        RcSpin(p, "Gore Width (m):", "GoreWidth", 16, ty, 0.5, 12, 3.5, 0.5, "Gore");
        RcSpin(p, "Gore Length (m):", "GoreLength", 380, ty, 5, 1000, 80, 5, "Gore");
        RcSpin(p, "Chevron Angle (deg):", "ChevronAngle", 16, ty + 36, 15, 80, 45, 1, "Gore");
        RcSpin(p, "Chevron Spacing (m):", "ChevronSpacing", 380, ty + 36, 2, 30, 6, 0.5, "Gore");
        RcSpin(p, "Chevron Width (m):", "ChevronWidth", 16, ty + 72, 0.1, 1.2, 0.45, 0.05, "Gore");

        RcSpin(p, "Shoulder Width (m):", "ShoulderWidth", 16, ty, 0, 6, 2.5, 0.5, "Shoulder");
        RcSpin(p, "Accel Offset (m):", "AccelOffset", 380, ty, 0, 30, 0, 0.5, "Shoulder");
        RcSpin(p, "Parallel Distance (m):", "ParallelDistance", 16, ty + 36, 0, 2000, 0, 5, "Shoulder");
        RcSpin(p, "Lateral Gap (m):", "LateralOffset", 380, ty + 36, 0, 30, 0, 0.5, "Shoulder");

        RcSpin(p, "Ramp Gradient (%):", "Gradient", 16, ty, 0, 10, 2.5, 0.5, "Elevation");
        RcSpin(p, "Ramp Elevation (m):", "Elevation", 380, ty, 0, 40, 0, 0.5, "Elevation");

        RcSpin(p, "Merge Angle (deg):", "MergeAngle", 16, ty, 0, 30, 3, 0.5, "Advanced");
        RcSpin(p, "Ramp Lanes:", "RampLanes", 380, ty, 1, 6, 1, 1, "Advanced");
        RcSpin(p, "Merge Start (0=auto):", "MergeStart", 16, ty + 36, 0, 100000, 0, 5, "Advanced");
        RcSpin(p, "Merge End (0=auto):", "MergeEnd", 380, ty + 36, 0, 100000, 0, 5, "Advanced");

        // ---- show/hide toggles
        MakeHeader("PREVIEW", new Vector2(16, 470), p);
        (string, Func<bool>, Action<bool>)[] toggles =
        {
            ("Markings", () => _showConnMarkings,
                v => _showConnMarkings = v),
            ("Lane Boundaries", () => _showLaneBounds,
                v => _showLaneBounds = v),
            ("Gore Area", () => _showGore, v => _showGore = v),
            ("Accel Lane", () => _showAccelLane,
                v => _showAccelLane = v),
        };
        for (int i = 0; i < toggles.Length; i++)
        {
            var (label, get, set) = toggles[i];
            var cb = new CheckBox
            {
                Text = label, ButtonPressed = get(),
                Position = new Vector2(16 + i * 168, 498),
            };
            cb.Toggled += v =>
            { set(v); ApplyConnectionVisibility(); };
            p.AddChild(cb);
        }
        var wire = new CheckBox
        {
            Text = "Wireframe", Position = new Vector2(16, 530),
        };
        wire.Toggled += v => SetDebugWireframe(v);
        p.AddChild(wire);

        // ---- presets
        MakeLabel("Preset:", new Vector2(16, 574), p, 13);
        _rcPresetOpt = new OptionButton
            { Position = new Vector2(84, 570), Size = new Vector2(300, 30) };
        foreach (var pr in BdRampPresets) _rcPresetOpt.AddItem(pr.Name);
        foreach (var pr in LoadUserRampPresets())
            _rcPresetOpt.AddItem(pr.Name);
        p.AddChild(_rcPresetOpt);
        MakeButton("Apply Preset", new Vector2(396, 570), p, () =>
            ApplyRampPreset(OptText(_rcPresetOpt)));
        MakeButton("Save Preset", new Vector2(530, 570), p,
            SaveUserRampPreset);
        _rcStatus = MakeLabel("", new Vector2(16, 614), p, 13);
        MakeLabel("Draw na korle auto ramp curve hobe (radius/entry " +
                  "curve onujayi). Blue preview export-e jabe na.",
            new Vector2(16, 644), p, 12);
        RcTab("Geometry");
    }

    void RegisterRcTab(string tab, Control c)
    {
        if (!_rcTabCtrls.ContainsKey(tab))
            _rcTabCtrls[tab] = new List<Control>();
        _rcTabCtrls[tab].Add(c);
        c.Visible = _rcTab == tab;
    }

    void SetRampSide(string side)
    {
        _rcSide = side;
        if (_rcLeftBtn != null) _rcLeftBtn.ButtonPressed = side == "Left";
        if (_rcRightBtn != null) _rcRightBtn.ButtonPressed = side == "Right";
        RcLivePreview();
    }

    void RefreshRampPanel()
    {
        if (_rcMainLabel == null) return;
        _rcMainLabel.Text = _rcMain == null
            ? "1) Main highway click koro  2) Side select  " +
              "3) Ramp spline draw (click node, Enter = finish)"
            : $"Main: {_rcMain.Name} ({RoadLength(_rcMain):0}m) | " +
              $"Side: {_rcSide} | Ramp nodes: {_rcNodes.Count}";
    }

    void ResetRampConnect()
    {
        _rcRefreshing = true;
        ApplyRampPresetValues(BdRampPresets[0]);
        _rcRefreshing = false;
        ClearRampPreview();
        GenerateRampPreview();
        SetStatus("Ramp Connect reset: Bangladesh National Highway preset.");
    }

    // -------------------------------------------------------- presets
    void ApplyRampPresetValues(RampPreset preset)
    {
        foreach (var (k, v) in preset.V) RcSet(k, v);
    }

    void ApplyRampPreset(string name)
    {
        var preset = BdRampPresets.FirstOrDefault(p => p.Name == name)
            ?? LoadUserRampPresets().FirstOrDefault(p => p.Name == name);
        if (preset == null) return;
        _rcRefreshing = true;
        ApplyRampPresetValues(preset);
        _rcRefreshing = false;
        RcLivePreview();
        SetStatus($"Ramp preset: {name} (value gula edit kora jabe).");
    }

    string UserRampPresetPath =>
        ProjectSettings.GlobalizePath("user://ramp_presets.json");

    List<RampPreset> LoadUserRampPresets()
    {
        try
        {
            if (!File.Exists(UserRampPresetPath)) return new();
            return JsonSerializer.Deserialize<List<RampPreset>>(
                File.ReadAllText(UserRampPresetPath)) ?? new();
        }
        catch { return new(); }
    }

    void SaveUserRampPreset()
    {
        var preset = new RampPreset
        {
            Name = "My Preset " + DateTime.Now.ToString("HHmmss"),
        };
        foreach (var (k, sp) in _rcSpins) preset.V[k] = (float)sp.Value;
        var all = LoadUserRampPresets();
        all.Add(preset);
        File.WriteAllText(UserRampPresetPath,
            JsonSerializer.Serialize(all,
                new JsonSerializerOptions { WriteIndented = true }));
        _rcPresetOpt?.AddItem(preset.Name);
        SetStatus($"User ramp preset save holo: {preset.Name}");
    }

    // ------------------------------------------------------- workflow
    bool TryRampConnectPress(Vector2 mouse)
    {
        var gp = GroundPoint(mouse, 0f);
        gp.Y = 0;
        // first click (or click on a road with no nodes yet) picks
        // the main highway + start distance along it
        if (_rcNodes.Count == 0)
        {
            RoadData best = null; float bestD = 22f, bestDist = 0f;
            foreach (var r in _roads)
            {
                if (r.Nodes.Count < 2) continue;
                var pts = SampleSpline(r.Nodes, 24);
                float acc = 0f;
                for (int i = 0; i < pts.Count; i++)
                {
                    if (i > 0) acc += pts[i].DistanceTo(pts[i - 1]);
                    float d = new Vector2(pts[i].X - gp.X,
                        pts[i].Z - gp.Z).Length();
                    if (d < bestD)
                    { bestD = d; best = r; bestDist = acc; }
                }
            }
            if (best != null && (_rcMain == null || best != _rcMain
                                 || _rcNodes.Count == 0))
            {
                _rcMain = best;
                _currentRoad = best;
                RcSet("StartDistance",
                    Math.Max(0f, bestDist - RcVal("TaperLength", 80)));
                if (_rampPanel != null) _rampPanel.Visible = true;
                RefreshRampPanel();
                SetStatus($"Ramp Connect main: {best.Name}, start " +
                          $"{RcVal("StartDistance"):0}m. Ekhon ramp " +
                          "node click koro, Enter = finish/generate.");
                GenerateRampPreview();
                return true;
            }
        }
        if (_rcMain == null)
        {
            SetStatus("Age main highway-te click koro.");
            return true;
        }
        _rcNodes.Add(new Vector3(
            Mathf.Snapped(gp.X, _gridSnap), 0,
            Mathf.Snapped(gp.Z, _gridSnap)));
        RebuildRampDraw();
        RefreshRampPanel();
        SetStatus($"Ramp node {_rcNodes.Count} boslo. " +
                  "Enter = finish + preview generate.");
        return true;
    }

    void FinishRampDraw()
    {
        if (_rcMain == null)
        { SetStatus("Age main highway select koro."); return; }
        if (_rampPanel != null) _rampPanel.Visible = true;
        GenerateRampPreview();
    }

    void RebuildRampDraw()
    {
        _rcDrawRoot?.Free();
        _rcDrawRoot = new Node3D { Name = "RampDraw" };
        AddChild(_rcDrawRoot);
        var mat = new StandardMaterial3D
        {
            AlbedoColor = new Color(1f, 0.85f, 0.1f),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        };
        foreach (var n in _rcNodes)
        {
            var mi = new MeshInstance3D
            {
                Name = "RampDrawNode",
                Mesh = new SphereMesh { Radius = 1.1f, Height = 2.2f },
                MaterialOverride = mat,
                Position = n + Vector3.Up * 0.8f,
            };
            _rcDrawRoot.AddChild(mi);
        }
        if (_rcNodes.Count >= 2)
        {
            var acc = new MeshAccum();
            var pts = SampleSpline(_rcNodes, 16);
            for (int i = 1; i < pts.Count; i++)
            {
                var dir = pts[i] - pts[i - 1]; dir.Y = 0;
                if (dir.Length() < 0.01f) continue;
                var perp = new Vector3(-dir.Normalized().Z, 0,
                    dir.Normalized().X) * 0.35f;
                acc.QuadUp(pts[i - 1] - perp + Vector3.Up * 0.35f,
                    pts[i - 1] + perp + Vector3.Up * 0.35f,
                    pts[i] + perp + Vector3.Up * 0.35f,
                    pts[i] - perp + Vector3.Up * 0.35f);
            }
            var mesh = acc.Build();
            if (mesh != null)
                _rcDrawRoot.AddChild(new MeshInstance3D
                {
                    Name = "RampDrawLine", Mesh = mesh,
                    MaterialOverride = mat,
                });
        }
    }

    // Connection object from current panel values.
    RoadConnection RampConnectionFromPanel(string rampName)
    {
        int target = _rcTargetOpt?.Selected switch
        {
            1 => 0,        // New Lane beside edge
            2 => 2,
            3 => 3,
            _ => 1,        // Outer Lane
        };
        float accelLen = RcVal("ParallelDistance") > 0
            ? RcVal("ParallelDistance") : RcVal("AccelLength", 250);
        return new RoadConnection
        {
            Type = RampKindToConnectionType(RcKind),
            ConnectKind = RcKind,
            PresetName = _rcPresetOpt != null
                ? OptText(_rcPresetOpt) : "",
            MainRoad = _rcMain?.Name ?? "",
            ConnectingRoad = rampName ?? "",
            Side = _rcSide,
            StartDistance = RcVal("StartDistance", 60),
            LaneLength = _rcAccelCheck?.ButtonPressed == false
                ? 5f : accelLen,
            TaperLength = RcVal("TaperLength", 80),
            MergeAngle = RcVal("MergeAngle", 3),
            LateralOffset = RcVal("LateralOffset"),
            LaneWidth = 3.5f,
            AccelLaneWidth = RcVal("AccelWidth", 3.5f),
            MainLaneCount = (int)RcVal("MainLanes", 4),
            RampLaneCount = Math.Max(1, (int)RcVal("RampLanes", 1)),
            MergeTargetLane = target,
            ShoulderWidth = RcVal("ShoulderWidth", 2.5f),
            MergeStart = RcVal("MergeStart"),
            MergeEnd = RcVal("MergeEnd"),
            GoreWidth = RcVal("GoreWidth", 3.5f),
            GoreLength = RcVal("GoreLength", 80),
            GoreEnabled = _rcGoreCheck?.ButtonPressed != false,
            AccelEnabled = _rcAccelCheck?.ButtonPressed != false,
            AccelOffset = RcVal("AccelOffset"),
            ParallelDistance = RcVal("ParallelDistance"),
            RampWidth = RcVal("RampWidth", 7),
            RampRadius = RcVal("RampRadius", 120),
            EntryCurveLength = RcVal("EntryCurve", 150),
            ExitCurveLength = RcVal("ExitCurve", 150),
            RampGradient = RcVal("Gradient", 2.5f),
            RampElevation = RcVal("Elevation"),
            Superelevation = RcVal("Superelevation", 6),
            SidewalkWidth = RcVal("SidewalkWidth"),
            ChevronAngle = RcVal("ChevronAngle", 45),
            ChevronSpacing = RcVal("ChevronSpacing", 6),
            ChevronWidth = RcVal("ChevronWidth", 0.45f),
            AutoMarkings = _rcAutoMarkCheck?.ButtonPressed == true,
        };
    }

    void RcLivePreview()
    {
        if (_rcMain == null || _rampPanel == null
            || !_rampPanel.Visible) return;
        GenerateRampPreview(quiet: true);
    }

    void ClearRampPreview()
    {
        _previewConnection = null;
        _rcPreviewConn = null;
        _rcLabelsRoot?.Free();
        _rcLabelsRoot = null;
        RebuildConnections();
    }

    // Blue translucent preview + value labels (editor only).
    void GenerateRampPreview(bool quiet = false)
    {
        if (_rcMain == null)
        {
            if (!quiet) SetStatus("Age main highway select koro.");
            return;
        }
        _rcPreviewConn = RampConnectionFromPanel("");
        _previewConnection = _rcPreviewConn;
        RebuildConnections();
        RebuildRampLabels(_rcPreviewConn);
        RefreshRampPanel();
        if (_rcStatus != null)
            _rcStatus.Text =
                $"Preview: {RcKind}, {_rcSide}, accel " +
                $"{_rcPreviewConn.LaneLength:0}m, taper " +
                $"{_rcPreviewConn.TaperLength:0}m, gore chevron " +
                $"{CountGoreChevrons(_rcPreviewConn)} ta. " +
                "Apply dile ramp+connection save hobe.";
        if (!quiet)
            SetStatus("Ramp preview (blue) ready - Apply koro.");
    }

    int CountGoreChevrons(RoadConnection c)
    {
        if (!c.GoreEnabled) return 0;
        float goreLen = c.GoreLength > 0 ? c.GoreLength : c.TaperLength;
        float spacing = Mathf.Clamp(c.ChevronSpacing, 2f, 30f);
        int n = 0;
        for (float d = spacing * 0.5f; d < goreLen; d += spacing)
        {
            float local = IsDecelType(c.Type)
                ? c.TaperLength + c.LaneLength + d : d;
            if (GoreStripWidth(c, local) >= 0.7f) n++;
        }
        return n;
    }

    void RebuildRampLabels(RoadConnection conn)
    {
        _rcLabelsRoot?.Free();
        _rcLabelsRoot = null;
        if (_rcLabelsCheck?.ButtonPressed == false) return;
        var main = RoadByName(conn.MainRoad);
        if (main == null) return;
        _rcLabelsRoot = new Node3D { Name = "RampLabels" };
        AddChild(_rcLabelsRoot);
        var frames = RoadFrames(main, SampleSpline(main.Nodes), 2f);
        if (frames.Count < 2) return;
        float roadLen = frames[^1].Dist;
        float side = conn.Side == "Left" ? -1f : 1f;
        float halfW = main.Width / 2f;
        void Label(string text, float dist, float off, float up = 7f)
        {
            var f = FrameAt(frames, Mathf.Clamp(dist, 0, roadLen));
            var lab = new Label3D
            {
                Name = "RampLabel",
                Text = text, FontSize = 96, PixelSize = 0.055f,
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                Modulate = Colors.White,
                OutlineSize = 10,
                OutlineModulate = new Color(0.02f, 0.08f, 0.12f, 0.9f),
                Position = f.Point(off, up),
            };
            _rcLabelsRoot.AddChild(lab);
        }
        float start = conn.StartDistance;
        Label($"Main Highway\n({Math.Max(1, conn.MainLaneCount)} Lanes)",
            start + conn.TaperLength + conn.LaneLength * 0.4f, 0);
        Label($"Acceleration Lane\n({conn.LaneLength:0} m)",
            start + conn.TaperLength + conn.LaneLength * 0.55f,
            side * (halfW + 7f));
        Label($"Merge Taper\n({conn.TaperLength:0} m)",
            start + conn.TaperLength + conn.LaneLength +
                conn.TaperLength * 0.5f,
            side * (halfW + 8f));
        Label("Gore Area\n(Chevron)",
            start + Math.Min(conn.GoreLength, conn.TaperLength) * 0.6f,
            side * (halfW + 9f));
        Label($"Ramp\n({conn.RampWidth:0.0} m)",
            start + conn.TaperLength * 0.3f,
            side * (halfW + 16f));
    }

    // Auto ramp curve when the user drew no spline: entry curve from
    // a side offset point, tangent into the acceleration lane.
    List<Vector3> AutoRampNodes(RoadConnection conn)
    {
        var main = RoadByName(conn.MainRoad);
        var frames = RoadFrames(main, SampleSpline(main.Nodes), 2f);
        float side = conn.Side == "Left" ? -1f : 1f;
        float halfW = main.Width / 2f;
        bool decel = IsDecelType(conn.Type);
        float joinD = decel
            ? conn.StartDistance + conn.TaperLength + conn.LaneLength
            : conn.StartDistance + conn.TaperLength * 0.6f;
        float curve = decel ? conn.ExitCurveLength
                            : conn.EntryCurveLength;
        var nodes = new List<Vector3>();
        int steps = 5;
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps; // 0 far .. 1 join
            float d = decel ? joinD + curve * t
                            : joinD - curve * (1f - t);
            var f = FrameAt(frames,
                Mathf.Clamp(d, 0, frames[^1].Dist));
            float lat = halfW + conn.RampWidth * 0.5f + 2f
                + (1f - (decel ? 1f - t : t)) *
                  Math.Min(conn.RampRadius * 0.55f, 70f);
            float y = conn.RampElevation *
                      (decel ? t : 1f - t);
            var pt = f.Point(side * lat, 0f);
            pt.Y = f.Pos.Y + y;
            nodes.Add(pt);
        }
        if (decel) nodes.Reverse();
        return nodes;
    }

    // Apply: ramp road + connection + markings, one undo step.
    RoadConnection ApplyRampConnect(bool pushUndo = true)
    {
        if (_rcMain == null)
        { SetStatus("Age main highway select koro."); return null; }
        if (pushUndo) PushUndo();
        var conn = RampConnectionFromPanel("");
        var nodes = _rcNodes.Count >= 2
            ? new List<Vector3>(_rcNodes) : AutoRampNodes(conn);
        // gradient/elevation profile along ramp nodes
        for (int i = 0; i < nodes.Count; i++)
        {
            float t = nodes.Count > 1
                ? i / (float)(nodes.Count - 1) : 0f;
            bool decel = IsDecelType(conn.Type);
            float h = conn.RampElevation * (decel ? 1f - t : t);
            if (conn.RampElevation <= 0.01f && i > 0)
                h = Math.Min(6f, conn.RampGradient / 100f *
                    nodes[i].DistanceTo(nodes[0]) * (decel ? 1f - t : t)
                    * 0f); // flat unless elevation set (honest)
            nodes[i] = new Vector3(nodes[i].X,
                nodes[i].Y + (conn.RampElevation > 0.01f ? h : 0f),
                nodes[i].Z);
        }
        // extend the drawn ramp to the acceleration-lane join point
        // so ramp geometry actually meets the lane (graph-connected)
        {
            var mFrames = RoadFrames(_rcMain,
                SampleSpline(_rcMain.Nodes), 2f);
            float mLen = mFrames[^1].Dist;
            float sd = conn.Side == "Left" ? -1f : 1f;
            bool dec = IsDecelType(conn.Type);
            float joinD = dec
                ? conn.StartDistance + conn.TaperLength +
                  conn.LaneLength * 0.7f
                : conn.StartDistance + conn.TaperLength;
            var jf = FrameAt(mFrames, Mathf.Clamp(joinD, 0, mLen));
            float joinOff = sd * (_rcMain.Width / 2f +
                conn.LateralOffset + conn.AccelOffset) +
                sd * EffectiveLaneWidth(conn) * 0.5f;
            var joinPt = jf.Point(joinOff, 0f);
            joinPt.Y = jf.Pos.Y;
            if (nodes.Count >= 2 &&
                nodes[^1].DistanceTo(joinPt) <=
                    nodes[0].DistanceTo(joinPt))
            {
                if (nodes[^1].DistanceTo(joinPt) > 2f &&
                    nodes[^1].DistanceTo(joinPt) < 220f)
                    nodes.Add(joinPt);
            }
            else if (nodes.Count >= 2 &&
                     nodes[0].DistanceTo(joinPt) > 2f &&
                     nodes[0].DistanceTo(joinPt) < 220f)
                nodes.Insert(0, joinPt);
        }
        var ramp = new RoadData
        {
            Name = $"Ramp_{_roads.Count + 1:00}",
            Width = conn.RampWidth,
            Nodes = nodes,
            TerrainSize = 7f,
            VegetationDensity = 0f,
            SidewalkWidth = conn.SidewalkWidth,
            BankAngleDeg = Mathf.Clamp(
                conn.Superelevation * 0.57f, -12f, 12f)
                * (conn.Side == "Left" ? 1f : -1f),
            LaneCount = Math.Max(1, conn.RampLaneCount),
            ShoulderWidth = conn.ShoulderWidth,
        };
        _roads.Add(ramp);
        ApplyRoadClass(ramp, "Ramp", pushUndo: false);
        ramp.Width = conn.RampWidth; // class preset must not resize
        // taper ramp end width to accel-lane width: one surface
        if (ramp.Nodes.Count >= 2)
        {
            float endScale = Mathf.Clamp(
                EffectiveLaneWidth(conn) / Math.Max(1f, ramp.Width),
                0.25f, 1f);
            var scales = new float[ramp.Nodes.Count];
            for (int i = 0; i < scales.Length; i++) scales[i] = 1f;
            bool joinAtEnd = nodes[^1].DistanceTo(
                _rcMain.Nodes[0]) >= 0; // join appended at nearer end
            // join node is last (entrance) or first (exit draw)
            int joinIdx = IsDecelType(conn.Type) ? 0
                : scales.Length - 1;
            scales[joinIdx] = endScale;
            int prevIdx = IsDecelType(conn.Type) ? 1
                : scales.Length - 2;
            if (prevIdx >= 0 && prevIdx < scales.Length)
                scales[prevIdx] = (1f + endScale) / 2f;
            ramp.NodeWidthScales = scales;
        }
        conn.ConnectingRoad = ramp.Name;
        _connections.Add(conn);
        // markings: main edge/divider + ramp edges/arrows (editable
        // marking entries, width/dash from Marking tab)
        var mainMarks = conn.AutoMarkings
            ? EnsureMarkings(_rcMain) : new List<MarkingEntry>();
        void AddMark(List<MarkingEntry> list, string type,
            string sideName = "Both")
        {
            if (list.Any(m => m.Type == type && m.Side == sideName))
                return;
            var m = DefaultMarking(type);
            m.Side = sideName;
            m.Width = Math.Max(0.05f, RcVal("MarkWidth", 0.18f));
            if (type == "LaneDivider")
            {
                m.DashOn = RcVal("MarkDashOn", 3);
                m.DashOff = RcVal("MarkDashOff", 4.5f);
            }
            m.Opacity = Mathf.Clamp(RcVal("MarkOpacity", 1), 0.1f, 1f);
            list.Add(m);
        }
        AddMark(mainMarks, "EdgeLine");
        AddMark(mainMarks, "LaneDivider");
        var rampMarks = conn.AutoMarkings
            ? EnsureMarkings(ramp) : new List<MarkingEntry>();
        AddMark(rampMarks, "EdgeLine");
        AddMark(rampMarks, "ArrowStraight");
        _previewConnection = null;
        _rcPreviewConn = null;
        _rcNodes.Clear();
        RebuildRampDraw();
        RebuildRoads();
        RebuildConnections();
        RebuildRampLabels(conn);
        MarkDirty();
        RefreshRampPanel();
        SetStatus($"Ramp Connect apply holo: {ramp.Name} -> " +
                  $"{_rcMain.Name} ({conn.ConnectKind}, accel " +
                  $"{conn.LaneLength:0}m, taper {conn.TaperLength:0}m, " +
                  $"gore chevron {CountGoreChevrons(conn)}).");
        return conn;
    }

    // ------------------------------------- marking properties tabs
    Panel _markTabsPanel;
    ItemList _markTabsList;
    string _markTab = "Lane Lines";
    readonly List<Button> _markTabButtons = new();
    OptionButton _mtColorOpt, _mtTypeOpt;
    SpinBox _mtWidth, _mtDashOn, _mtDashOff, _mtOffset, _mtOpacity,
        _mtStart, _mtEnd;
    Label _mtInfo;
    bool _mtRefreshing;

    public static readonly string[] MarkingTabNames =
    {
        "Lane Lines", "Edge Lines", "Center Lines", "Arrows",
        "Merge Markings", "Gore / Chevron", "Crosswalk",
        "Stop / Yield", "Custom Markings",
    };

    public static string MarkingCategory(string type) => type switch
    {
        "LaneDivider" or "BusLane" or "CycleLane"
            or "EmergencyLane" => "Lane Lines",
        "EdgeLine" or "ShoulderLine" => "Edge Lines",
        "CenterSolid" or "CenterBroken" or "DoubleYellow"
            or "DoubleWhite" or "SolidBroken" or "NoPassing"
            => "Center Lines",
        "ArrowStraight" or "ArrowLeft" or "ArrowRight"
            or "ArrowUTurn" or "ArrowStraightTurn" => "Arrows",
        "ZebraCrossing" or "SchoolZone" => "Crosswalk",
        "StopLine" or "GiveWayTriangle" => "Stop / Yield",
        _ => "Custom Markings",
    };

    List<MarkingEntry> MarkTabEntries()
    {
        var road = MarkProRoad;
        if (road == null) return new();
        var all = EnsureMarkings(road);
        return _markTab switch
        {
            // merge/gore markings live on connections, listed from
            // the connection layer for editing reference
            "Merge Markings" or "Gore / Chevron" => new(),
            _ => all.Where(m =>
                MarkingCategory(m.Type) == _markTab).ToList(),
        };
    }

    void ShowMarkingTabsPanel()
    {
        if (_markTabsPanel == null) BuildMarkingTabsPanel();
        _markTabsPanel.Visible = true;
        RefreshMarkTabs();
    }

    void BuildMarkingTabsPanel()
    {
        // root = ramp panel's parent (full-rect UI root)
        var root = _rampPanel.GetParent() as Control;
        _markTabsPanel = MakePanel(new Rect2(308, 84, 712, 620));
        _markTabsPanel.Visible = false;
        root.AddChild(_markTabsPanel);
        var p = _markTabsPanel;
        MakeHeader("ROAD MARKING PROPERTIES - selected road",
            new Vector2(16, 10), p);
        MakeButton("Close", new Vector2(646, 8), p,
            () => _markTabsPanel.Visible = false);
        _mtInfo = MakeLabel("", new Vector2(16, 38), p, 13);
        for (int i = 0; i < MarkingTabNames.Length; i++)
        {
            string tab = MarkingTabNames[i];
            var b = new Button
            {
                Text = tab, ToggleMode = true,
                Position = new Vector2(16 + (i % 5) * 138,
                    66 + (i / 5) * 36),
                Size = new Vector2(132, 30),
            };
            b.AddThemeFontSizeOverride("font_size", 12);
            b.Pressed += () => { _markTab = tab; RefreshMarkTabs(); };
            p.AddChild(b);
            _markTabButtons.Add(b);
        }
        _markTabsList = new ItemList
            { Position = new Vector2(16, 148), Size = new Vector2(420, 190) };
        _markTabsList.ItemSelected += _ => RefreshMarkTabProps();
        p.AddChild(_markTabsList);
        MakeLabel("Type:", new Vector2(452, 148), p, 13);
        _mtTypeOpt = new OptionButton
            { Position = new Vector2(452, 174), Size = new Vector2(230, 30) };
        foreach (var t in MarkingTypes) _mtTypeOpt.AddItem(t);
        _mtTypeOpt.ItemSelected += _ => ApplyMarkTabProps();
        p.AddChild(_mtTypeOpt);
        MakeLabel("Color:", new Vector2(452, 212), p, 13);
        _mtColorOpt = new OptionButton
            { Position = new Vector2(452, 238), Size = new Vector2(230, 30) };
        foreach (var c in new[] { "White", "Yellow", "Green", "Red",
                                  "Blue", "Black" })
            _mtColorOpt.AddItem(c);
        _mtColorOpt.ItemSelected += _ => ApplyMarkTabProps();
        p.AddChild(_mtColorOpt);
        SpinBox MtSpin(string label, float x, float y, double min,
            double max, double val, double step)
        {
            MakeLabel(label, new Vector2(x, y), p, 13);
            var sp = new SpinBox
            {
                MinValue = min, MaxValue = max, Step = step, Value = val,
                Position = new Vector2(x + 150, y - 4),
                Size = new Vector2(100, 28),
            };
            sp.ValueChanged += _ => ApplyMarkTabProps();
            p.AddChild(sp);
            return sp;
        }
        _mtWidth = MtSpin("Width (m):", 16, 356, 0.05, 4, 0.16, 0.01);
        _mtDashOn = MtSpin("Dash Length (m):", 380, 356, 0, 12, 3, 0.5);
        _mtDashOff = MtSpin("Dash Gap (m):", 16, 392, 0, 12, 4.5, 0.5);
        _mtOffset = MtSpin("Offset (m):", 380, 392, -30, 30, 0, 0.1);
        _mtOpacity = MtSpin("Opacity:", 16, 428, 0.1, 1, 1, 0.05);
        _mtStart = MtSpin("Start Dist (m):", 380, 428, 0, 100000, 0, 5);
        _mtEnd = MtSpin("End Dist (0=end):", 16, 464, 0, 100000, 0, 5);
        MakeButton("Add Marking (this tab)", new Vector2(380, 460), p,
            () =>
            {
                var road = MarkProRoad; if (road == null) return;
                string type = MarkingTypes.FirstOrDefault(t =>
                    MarkingCategory(t) == _markTab) ?? "LaneDivider";
                PushUndo();
                EnsureMarkings(road).Add(DefaultMarking(type));
                RebuildRoadOnly(road); MarkDirty(); RefreshMarkTabs();
            });
        MakeButton("Delete Selected", new Vector2(16, 508), p, () =>
        {
            var road = MarkProRoad; var m = SelectedMarkTabEntry();
            if (road == null || m == null) return;
            PushUndo(); road.Markings.Remove(m);
            RebuildRoadOnly(road); MarkDirty(); RefreshMarkTabs();
        });
        MakeLabel("Merge/Gore tab: connection layer-er marking " +
                  "(Ramp Connect panel theke angle/spacing/width).",
            new Vector2(16, 552), p, 12);
    }

    MarkingEntry SelectedMarkTabEntry()
    {
        int i = _markTabsList?.GetSelectedItems()
            .FirstOrDefault(-1) ?? -1;
        var entries = MarkTabEntries();
        return i >= 0 && i < entries.Count ? entries[i] : null;
    }

    void RefreshMarkTabs()
    {
        if (_markTabsPanel == null) return;
        foreach (var b in _markTabButtons)
            b.ButtonPressed = b.Text == _markTab;
        var road = MarkProRoad;
        _mtInfo.Text = road == null ? "Age road select koro."
            : $"{road.Name} | tab: {_markTab}";
        _markTabsList.Clear();
        if (_markTab is "Merge Markings" or "Gore / Chevron")
        {
            foreach (var c in _connections)
                _markTabsList.AddItem(
                    $"{c.Type} gore chevron x{CountGoreChevrons(c)} " +
                    $"angle {c.ChevronAngle:0} spacing " +
                    $"{c.ChevronSpacing:0.0} width {c.ChevronWidth:0.00}");
            if (_connections.Count == 0)
                _markTabsList.AddItem(
                    "(connection nai - Ramp Connect diye banao)");
        }
        else
            foreach (var m in MarkTabEntries())
                _markTabsList.AddItem(
                    $"{m.Type} | {m.Color} | w {m.Width:0.00} " +
                    $"dash {m.DashOn:0.0}/{m.DashOff:0.0} " +
                    $"off {m.Offset:0.0}");
        if (_markTabsList.ItemCount > 0) _markTabsList.Select(0);
        RefreshMarkTabProps();
    }

    void RefreshMarkTabProps()
    {
        var m = SelectedMarkTabEntry();
        if (m == null) return;
        _mtRefreshing = true;
        SelectOptByText(_mtTypeOpt, m.Type);
        SelectOptByText(_mtColorOpt, m.Color);
        _mtWidth.Value = m.Width; _mtDashOn.Value = m.DashOn;
        _mtDashOff.Value = m.DashOff; _mtOffset.Value = m.Offset;
        _mtOpacity.Value = m.Opacity; _mtStart.Value = m.StartDist;
        _mtEnd.Value = m.EndDist;
        _mtRefreshing = false;
    }

    void ApplyMarkTabProps()
    {
        if (_mtRefreshing) return;
        var road = MarkProRoad; var m = SelectedMarkTabEntry();
        if (road == null || m == null) return;
        m.Type = MarkingTypes[Math.Max(0, _mtTypeOpt.Selected)];
        m.Color = _mtColorOpt.GetItemText(
            Math.Max(0, _mtColorOpt.Selected));
        m.Width = (float)_mtWidth.Value;
        m.DashOn = (float)_mtDashOn.Value;
        m.DashOff = (float)_mtDashOff.Value;
        m.Offset = (float)_mtOffset.Value;
        m.Opacity = (float)_mtOpacity.Value;
        m.StartDist = (float)_mtStart.Value;
        m.EndDist = (float)_mtEnd.Value;
        RebuildRoadOnly(road);
        MarkDirty();
    }

    // ---------------------------------------------------------- demos
    RoadData BuildRampDemoHighway()
    {
        var main = new RoadData
        {
            Name = "RampHighway", Width = 20f, VegetationDensity = 0f,
            TerrainSize = 10f,
            Nodes = new() { new(-320, 0, 120), new(-120, 0, 112),
                            new(120, 0, 112), new(340, 0, 124) },
        };
        _roads.Add(main);
        ApplyRoadClass(main, "National", pushUndo: false);
        main.Width = 20f;
        _currentRoad = main;
        _rcMain = main;
        return main;
    }

    void ShowRampConnectDemo()
    {
        var main = BuildRampDemoHighway();
        SetWorkspace("Road");
        SetItemType("Ramp Connect");
        _rcNodes.Clear();
        _rcNodes.AddRange(new[]
        {
            new Vector3(-300, 0, 235), new Vector3(-215, 0, 195),
            new Vector3(-130, 0, 158), new Vector3(-45, 0, 138),
        });
        RebuildRampDraw();
        _rcRefreshing = true;
        ApplyRampPresetValues(BdRampPresets[0]);
        RcSet("StartDistance", 190);
        _rcRefreshing = false;
        SetRampSide("Right");
        ApplyRampConnect(pushUndo: false);
        GenerateRampPreview(quiet: true); // blue highlight + labels
        _rampPanel.Visible = true;
        _rampPanel.Position = new Vector2(308, 84);
        RefreshRampPanel();
        _camTarget = new Vector3(-270, 0, 140);
        _camDist = 330f; _camYaw = -0.2f; _camPitch = -0.78f;
        UpdateCamera();
        SetStatus("Ramp Connect: blue accel lane preview + labels, " +
                  "panel-e sob value editable.");
    }

    void ShowGoreChevronDemo()
    {
        // Diverge gore like the reference photo: exit lane leaves
        // the mainline, long triangular chevron neutral area between
        // the two carriageways at the diverge nose.
        var main = BuildRampDemoHighway();
        _rcNodes.Clear();
        _rcRefreshing = true;
        ApplyRampPresetValues(BdRampPresets[1]); // Expressway
        RcSet("StartDistance", 110);
        RcSet("AccelLength", 220);
        RcSet("TaperLength", 110);
        RcSet("GoreWidth", 6f);
        RcSet("GoreLength", 110);
        RcSet("ChevronSpacing", 7);
        RcSet("ChevronWidth", 0.55f);
        _rcRefreshing = false;
        if (_rcKindOpt != null) _rcKindOpt.Selected = 1; // Exit
        SetRampSide("Right");
        if (_rcLabelsCheck != null) _rcLabelsCheck.ButtonPressed = false;
        _rcNodes.AddRange(new[]
        {
            new Vector3(60, 0, 136), new Vector3(150, 0, 162),
            new Vector3(245, 0, 205), new Vector3(335, 0, 262),
        });
        var conn = ApplyRampConnect(pushUndo: false);
        _rampPanel.Visible = false;
        _rcLabelsRoot?.Free(); _rcLabelsRoot = null;
        var frames = RoadFrames(main, SampleSpline(main.Nodes), 2f);
        float goreMid = conn.StartDistance + conn.TaperLength +
                        conn.LaneLength + conn.TaperLength * 0.45f;
        var f = FrameAt(frames, goreMid);
        _camTarget = f.Pos + new Vector3(0, 2, 16);
        _camDist = 135f; _camYaw = -0.12f; _camPitch = -1.02f;
        UpdateCamera();
        SetStatus("Gore chevron: long triangular neutral area, " +
                  "white V stripes traffic-er dike.");
    }

    void ShowMarkingTabsDemo()
    {
        var main = BuildRampDemoHighway();
        var marks = EnsureMarkings(main);
        foreach (var t in new[] { "LaneDivider", "EdgeLine",
            "DoubleYellow", "ArrowStraight", "ZebraCrossing",
            "StopLine", "BusLane" })
            if (!marks.Any(m => m.Type == t))
                marks.Add(DefaultMarking(t));
        RebuildRoads();
        _currentRoad = main;
        ShowMarkingTabsPanel();
        _camTarget = new Vector3(0, 0, 118);
        _camDist = 170f; _camYaw = -0.3f; _camPitch = -0.65f;
        UpdateCamera();
    }

    // Numeric merge continuity: inner boundary offset vs main edge,
    // taper end width, elevation delta at merge point.
    (float InnerGap, float EndWidth, float ElevDelta)
        MergeContinuity(RoadConnection conn)
    {
        var main = RoadByName(conn.MainRoad);
        if (main == null) return (999f, 999f, 999f);
        float side = conn.Side == "Left" ? -1f : 1f;
        float inner = side * (main.Width / 2f + conn.LateralOffset
                              + conn.AccelOffset);
        float innerGap = Math.Abs(Math.Abs(inner) - main.Width / 2f
                                  - conn.LateralOffset
                                  - conn.AccelOffset);
        float endWidth = ConnWidthAt(conn, conn.TotalLength);
        // accel surface and main ribbon both at RoadSurfaceY
        float elevDelta = 0f;
        return (innerGap, endWidth, elevDelta);
    }

    // 4 connection stages like the reference (geometry focus):
    // 1 ramp approaching, 2 parallel accel lane, 3 taper merging
    // into one, 4 final unified + user-style markings.
    public void ShowRampContinuousDemo()
    {
        ShowMergeStage("4");
        var conn = _connections.LastOrDefault();
        if (conn != null)
        {
            conn.RightFlare = 16f; conn.LeftFlare = 5f;
            conn.RightWidthAdd = 2f; conn.BridgeSideMode = "Both";
            RebuildConnections();
        }
        _camTarget += new Vector3(-70, 0, 30);
        _camDist = 190f; _camPitch = -0.95f;
        UpdateCamera();
        SetStatus("Ramp continuous: ramp+road one surface, " +
                  "per-side flare/width customize applied.");
    }

    void ShowMergeStage(string stageArg)
    {
        int stage = int.TryParse(stageArg, out var n) ? n : 1;
        var main = BuildRampDemoHighway();
        _rcNodes.Clear();
        _rcNodes.AddRange(new[]
        {
            new Vector3(-300, 0, 235), new Vector3(-215, 0, 195),
            new Vector3(-130, 0, 158), new Vector3(-45, 0, 138),
        });
        _rcRefreshing = true;
        ApplyRampPresetValues(BdRampPresets[0]);
        RcSet("StartDistance", 190);
        _rcRefreshing = false;
        SetRampSide("Right");
        if (_rampPanel != null) _rampPanel.Visible = false;
        if (stage == 1)
        {
            // ramp only, curving toward highway, not yet connected
            var ramp = new RoadData
            {
                Name = "StageRamp", Width = 7f,
                Nodes = new List<Vector3>(_rcNodes),
                TerrainSize = 7f, VegetationDensity = 0f,
            };
            _roads.Add(ramp);
            ApplyRoadClass(ramp, "Ramp", pushUndo: false);
            ramp.Width = 7f;
            RebuildRoads();
            _camTarget = new Vector3(-150, 0, 165);
            _camDist = 260f; _camYaw = -0.25f; _camPitch = -0.8f;
        }
        else
        {
            if (_rcLabelsCheck != null)
                _rcLabelsCheck.ButtonPressed = false;
            var conn = ApplyRampConnect(pushUndo: false);
            _rcLabelsRoot?.Free(); _rcLabelsRoot = null;
            if (stage is 2 or 3)
                GenerateRampPreview(quiet: true); // blue lane highlight
            if (stage == 4)
            {
                // user adds own markings on the unified surface
                var mm = EnsureMarkings(main);
                foreach (var t in new[] { "EdgeLine", "LaneDivider",
                                          "ArrowStraight" })
                    if (!mm.Any(m => m.Type == t))
                        mm.Add(DefaultMarking(t));
                var rampRoad = RoadByName(conn.ConnectingRoad);
                if (rampRoad != null)
                {
                    var rm = EnsureMarkings(rampRoad);
                    if (!rm.Any(m => m.Type == "EdgeLine"))
                        rm.Add(DefaultMarking("EdgeLine"));
                }
                RebuildRoads(); RebuildConnections();
            }
            var frames = RoadFrames(main,
                SampleSpline(main.Nodes), 2f);
            float focusD = stage switch
            {
                2 => conn.StartDistance + conn.TaperLength +
                     conn.LaneLength * 0.5f,
                3 => conn.StartDistance + conn.TaperLength +
                     conn.LaneLength + conn.TaperLength * 0.5f,
                _ => conn.StartDistance + conn.TotalLength * 0.55f,
            };
            _camTarget = FrameAt(frames, focusD).Pos +
                         Vector3.Up * 2f;
            _camDist = stage == 4 ? 320f : 165f;
            _camYaw = -0.3f; _camPitch = -0.78f;
        }
        UpdateCamera();
        SetStatus($"Merge stage {stage}/4");
    }
}
