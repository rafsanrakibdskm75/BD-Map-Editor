using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Markings Pro + Roadside Infra panel (Unreleased): contextual
// editor for the per-road marking entry list and roadside entry
// list. Add/delete/duplicate/reverse, property editing, copy/paste
// settings, apply to all roads, one-click BD presets.
public partial class Main
{
    Panel _markProPanel;
    ItemList _markProList, _sideProList;
    OptionButton _markProTypeOpt, _markProColorOpt, _markProSideOpt;
    OptionButton _sideProTypeOpt, _sideProSideOpt;
    SpinBox _mpWidth, _mpDashOn, _mpDashOff, _mpOffset, _mpStart,
        _mpEnd, _mpInterval, _mpOpacity, _mpWorn;
    SpinBox _spOffset, _spSpacing, _spDensity, _spJitter, _spStart, _spEnd;
    CheckBox _mpReflective, _mpReverse;
    Label _markProInfo;
    MarkingEntry _markClipboard;
    bool _markProRefreshing;

    RoadData MarkProRoad => _currentRoad ?? _roads.FirstOrDefault();

    void BuildMarkingProUi(Control root, Panel left)
    {
        MakeButton("Markings Pro + Roadside...", new Vector2(10, 772), left, () =>
        {
            RefreshMarkProPanel();
            _markProPanel.Visible = !_markProPanel.Visible;
        });
        _markProPanel = MakePanel(new Rect2(400, 84, 760, 772));
        _markProPanel.Visible = false;
        root.AddChild(_markProPanel);
        MakeHeader("MARKINGS PRO + ROADSIDE INFRA - selected road",
            new Vector2(16, 10), _markProPanel);
        MakeButton("Close", new Vector2(690, 8), _markProPanel,
            () => _markProPanel.Visible = false);
        _markProInfo = MakeLabel("", new Vector2(16, 36), _markProPanel, 13);

        // ---- BD presets row
        MakeLabel("BD preset:", new Vector2(16, 62), _markProPanel);
        float px = 96;
        foreach (var preset in BdRoadPresets)
        {
            string p = preset;
            MakeButton(p, new Vector2(px, 56), _markProPanel, () =>
            {
                var road = MarkProRoad;
                if (road == null) { SetStatus("Age road select koro."); return; }
                ApplyBdPreset(road, p);
                RefreshMarkProPanel();
            });
            px += p.Length * 8.5f + 34f;
        }

        // ---- markings column
        MakeHeader("ROAD MARKINGS", new Vector2(16, 100), _markProPanel);
        _markProList = new ItemList
            { Position = new Vector2(16, 128), Size = new Vector2(340, 150) };
        _markProList.ItemSelected += _ => RefreshMarkProProps();
        _markProPanel.AddChild(_markProList);
        _markProTypeOpt = new OptionButton
            { Position = new Vector2(16, 286), Size = new Vector2(190, 30) };
        foreach (var t in MarkingTypes) _markProTypeOpt.AddItem(t);
        _markProPanel.AddChild(_markProTypeOpt);
        MakeButton("Add", new Vector2(214, 286), _markProPanel, () =>
        {
            var road = MarkProRoad; if (road == null) return;
            PushUndo();
            EnsureMarkings(road).Add(DefaultMarking(
                MarkingTypes[Math.Max(0, _markProTypeOpt.Selected)]));
            RebuildRoadOnly(road); MarkDirty(); RefreshMarkProPanel();
        });
        MakeButton("Delete", new Vector2(272, 286), _markProPanel, () =>
        {
            var road = MarkProRoad; var m = SelectedMarking();
            if (road == null || m == null) return;
            PushUndo(); road.Markings.Remove(m);
            RebuildRoadOnly(road); MarkDirty(); RefreshMarkProPanel();
        });
        MakeButton("Duplicate", new Vector2(16, 324), _markProPanel, () =>
        {
            var road = MarkProRoad; var m = SelectedMarking();
            if (road == null || m == null) return;
            PushUndo();
            var copy = m.Clone();
            copy.Id = Guid.NewGuid().ToString("N")[..8];
            road.Markings.Add(copy);
            RebuildRoadOnly(road); MarkDirty(); RefreshMarkProPanel();
        });
        MakeButton("Reverse", new Vector2(130, 324), _markProPanel, () =>
        {
            var road = MarkProRoad; var m = SelectedMarking();
            if (road == null || m == null) return;
            PushUndo(); m.Reverse = !m.Reverse;
            RebuildRoadOnly(road); MarkDirty(); RefreshMarkProPanel();
        });
        MakeButton("Copy", new Vector2(216, 324), _markProPanel, () =>
        {
            var m = SelectedMarking();
            if (m != null)
            {
                _markClipboard = m.Clone();
                SetStatus($"Marking settings copy holo: {m.Type}");
            }
        });
        MakeButton("Paste", new Vector2(282, 324), _markProPanel, () =>
        {
            var road = MarkProRoad;
            if (road == null || _markClipboard == null) return;
            PushUndo();
            var copy = _markClipboard.Clone();
            copy.Id = Guid.NewGuid().ToString("N")[..8];
            EnsureMarkings(road).Add(copy);
            RebuildRoadOnly(road); MarkDirty(); RefreshMarkProPanel();
        });

        SpinBox Spin(string label, float x, float y, double min, double max,
            double step, double val)
        {
            MakeLabel(label, new Vector2(x, y + 4), _markProPanel, 13);
            var sp = new SpinBox
            {
                MinValue = min, MaxValue = max, Step = step, Value = val,
                Position = new Vector2(x + 108, y), Size = new Vector2(86, 26),
            };
            _markProPanel.AddChild(sp);
            return sp;
        }
        _mpWidth = Spin("Width (m):", 16, 364, 0.05, 4, 0.01, 0.16);
        _mpDashOn = Spin("Dash on:", 16, 396, 0, 30, 0.5, 3);
        _mpDashOff = Spin("Dash gap:", 16, 428, 0, 30, 0.5, 3);
        _mpOffset = Spin("Offset:", 16, 460, -30, 30, 0.1, 0);
        _mpStart = Spin("Start (m):", 16, 492, 0, 100000, 1, 0);
        _mpEnd = Spin("End (0=end):", 16, 524, 0, 100000, 1, 0);
        _mpInterval = Spin("Repeat (m):", 16, 556, 0, 2000, 1, 50);
        _mpOpacity = Spin("Opacity:", 16, 588, 0.05, 1, 0.05, 1);
        _mpWorn = Spin("Worn:", 16, 620, 0, 1, 0.05, 0.25);
        MakeLabel("Color:", new Vector2(216, 368), _markProPanel, 13);
        _markProColorOpt = new OptionButton
            { Position = new Vector2(216, 392), Size = new Vector2(120, 28) };
        foreach (var c in new[] { "White", "Yellow", "Green", "Red", "Blue", "Black" })
            _markProColorOpt.AddItem(c);
        _markProPanel.AddChild(_markProColorOpt);
        MakeLabel("Side:", new Vector2(216, 428), _markProPanel, 13);
        _markProSideOpt = new OptionButton
            { Position = new Vector2(216, 452), Size = new Vector2(120, 28) };
        foreach (var s in new[] { "Both", "Left", "Right" })
            _markProSideOpt.AddItem(s);
        _markProPanel.AddChild(_markProSideOpt);
        _mpReflective = new CheckBox
            { Text = "Reflective paint", Position = new Vector2(216, 492) };
        _markProPanel.AddChild(_mpReflective);
        _mpReverse = new CheckBox
            { Text = "Reverse direction", Position = new Vector2(216, 522) };
        _markProPanel.AddChild(_mpReverse);
        MakeButton("Apply Marking", new Vector2(16, 660), _markProPanel,
            ApplyMarkProProps);
        MakeButton("Apply Set to ALL Roads", new Vector2(160, 660),
            _markProPanel, () =>
            {
                var road = MarkProRoad; if (road == null) return;
                PushUndo();
                foreach (var r in _roads)
                {
                    if (r == road) continue;
                    r.Markings = EnsureMarkings(road)
                        .Select(m => m.Clone()).ToList();
                    r.Roadside = EnsureRoadside(road)
                        .Select(e => e.Clone()).ToList();
                }
                RebuildRoads(); MarkDirty();
                SetStatus($"Markings+roadside set sob road-e apply holo ({_roads.Count}).");
            });

        // ---- roadside column
        MakeHeader("ROADSIDE INFRA", new Vector2(392, 100), _markProPanel);
        _sideProList = new ItemList
            { Position = new Vector2(392, 128), Size = new Vector2(352, 150) };
        _sideProList.ItemSelected += _ => RefreshSideProProps();
        _markProPanel.AddChild(_sideProList);
        _sideProTypeOpt = new OptionButton
            { Position = new Vector2(392, 286), Size = new Vector2(200, 30) };
        foreach (var t in RoadsideTypes) _sideProTypeOpt.AddItem(t);
        _markProPanel.AddChild(_sideProTypeOpt);
        MakeButton("Add", new Vector2(600, 286), _markProPanel, () =>
        {
            var road = MarkProRoad; if (road == null) return;
            PushUndo();
            EnsureRoadside(road).Add(DefaultRoadside(
                RoadsideTypes[Math.Max(0, _sideProTypeOpt.Selected)]));
            RebuildRoadOnly(road); MarkDirty(); RefreshMarkProPanel();
        });
        MakeButton("Delete", new Vector2(658, 286), _markProPanel, () =>
        {
            var road = MarkProRoad; var e = SelectedRoadside();
            if (road == null || e == null) return;
            PushUndo(); road.Roadside.Remove(e);
            RebuildRoadOnly(road); MarkDirty(); RefreshMarkProPanel();
        });
        MakeButton("Duplicate", new Vector2(392, 324), _markProPanel, () =>
        {
            var road = MarkProRoad; var e = SelectedRoadside();
            if (road == null || e == null) return;
            PushUndo();
            var copy = e.Clone();
            copy.Id = Guid.NewGuid().ToString("N")[..8];
            road.Roadside.Add(copy);
            RebuildRoadOnly(road); MarkDirty(); RefreshMarkProPanel();
        });
        MakeLabel("Side:", new Vector2(520, 330), _markProPanel, 13);
        _sideProSideOpt = new OptionButton
            { Position = new Vector2(566, 324), Size = new Vector2(110, 28) };
        foreach (var s in new[] { "Both", "Left", "Right" })
            _sideProSideOpt.AddItem(s);
        _markProPanel.AddChild(_sideProSideOpt);
        _spOffset = Spin("Offset edge:", 392, 364, -5, 30, 0.1, 1.2);
        _spSpacing = Spin("Spacing (m):", 392, 396, 0, 2000, 0.5, 4);
        _spDensity = Spin("Density:", 392, 428, 0.05, 1, 0.05, 1);
        _spJitter = Spin("Jitter (m):", 392, 460, 0, 20, 0.1, 0);
        _spStart = Spin("Start (m):", 392, 492, 0, 100000, 1, 0);
        _spEnd = Spin("End (0=end):", 392, 524, 0, 100000, 1, 0);
        MakeButton("Apply Roadside", new Vector2(392, 566), _markProPanel,
            ApplySideProProps);
        MakeLabel("Guardrail/barrier/studs/lights/drain - sob spline\n" +
                  "dhore bosbe. Intersection markings prefab-e auto\n" +
                  "(zebra+stop+arrow), prefab select kore off kora jay.",
            new Vector2(392, 612), _markProPanel, 13);
        MakeLabel("Markings alada editable layer - road mesh-e merge na.\n" +
                  "Undo/redo, .bdmap save, GLB/OBJ export-e thakbe.",
            new Vector2(16, 706), _markProPanel, 13);
    }

    MarkingEntry SelectedMarking()
    {
        var road = MarkProRoad;
        if (road?.Markings == null || _markProList == null) return null;
        var sel = _markProList.GetSelectedItems();
        return sel.Length > 0 && sel[0] < road.Markings.Count
            ? road.Markings[sel[0]] : road.Markings.FirstOrDefault();
    }

    RoadsideEntry SelectedRoadside()
    {
        var road = MarkProRoad;
        if (road?.Roadside == null || _sideProList == null) return null;
        var sel = _sideProList.GetSelectedItems();
        return sel.Length > 0 && sel[0] < road.Roadside.Count
            ? road.Roadside[sel[0]] : road.Roadside.FirstOrDefault();
    }

    void RefreshMarkProPanel()
    {
        var road = MarkProRoad;
        if (road == null || _markProList == null) return;
        _markProRefreshing = true;
        var marks = EnsureMarkings(road);
        var side = EnsureRoadside(road);
        _markProInfo.Text =
            $"{road.Name} - {marks.Count} markings, {side.Count} roadside, " +
            $"length {RoadLength(road):0} m, lanes {RoadLanes(road)}";
        _markProList.Clear();
        foreach (var m in marks)
            _markProList.AddItem(
                $"{m.Type} [{m.Color}] w{m.Width:0.00} off{m.Offset:0.0}" +
                (m.Reverse ? " rev" : ""));
        if (marks.Count > 0) _markProList.Select(0);
        _sideProList.Clear();
        foreach (var e in side)
            _sideProList.AddItem(
                $"{e.Type} [{e.Side}] off{e.Offset:0.0} sp{e.Spacing:0}");
        if (side.Count > 0) _sideProList.Select(0);
        _markProRefreshing = false;
        RefreshMarkProProps();
        RefreshSideProProps();
    }

    static void SelectOpt(OptionButton ob, string value)
    {
        for (int i = 0; i < ob.ItemCount; i++)
            if (ob.GetItemText(i) == value) ob.Selected = i;
    }

    void RefreshMarkProProps()
    {
        if (_markProRefreshing) return;
        var m = SelectedMarking();
        if (m == null) return;
        _mpWidth.Value = m.Width; _mpDashOn.Value = m.DashOn;
        _mpDashOff.Value = m.DashOff; _mpOffset.Value = m.Offset;
        _mpStart.Value = m.StartDist; _mpEnd.Value = m.EndDist;
        _mpInterval.Value = m.Interval; _mpOpacity.Value = m.Opacity;
        _mpWorn.Value = m.Worn;
        SelectOpt(_markProColorOpt, m.Color);
        SelectOpt(_markProSideOpt, m.Side);
        _mpReflective.ButtonPressed = m.Reflective;
        _mpReverse.ButtonPressed = m.Reverse;
    }

    void RefreshSideProProps()
    {
        if (_markProRefreshing) return;
        var e = SelectedRoadside();
        if (e == null) return;
        _spOffset.Value = e.Offset; _spSpacing.Value = e.Spacing;
        _spDensity.Value = e.Density; _spJitter.Value = e.Jitter;
        _spStart.Value = e.StartDist; _spEnd.Value = e.EndDist;
        SelectOpt(_sideProSideOpt, e.Side);
    }

    void ApplyMarkProProps()
    {
        var road = MarkProRoad; var m = SelectedMarking();
        if (road == null || m == null) return;
        PushUndo();
        m.Width = (float)_mpWidth.Value;
        m.DashOn = (float)_mpDashOn.Value;
        m.DashOff = (float)_mpDashOff.Value;
        m.Offset = (float)_mpOffset.Value;
        m.StartDist = (float)_mpStart.Value;
        m.EndDist = (float)_mpEnd.Value;
        m.Interval = (float)_mpInterval.Value;
        m.Opacity = (float)_mpOpacity.Value;
        m.Worn = (float)_mpWorn.Value;
        m.Color = _markProColorOpt.GetItemText(_markProColorOpt.Selected);
        m.Side = _markProSideOpt.GetItemText(_markProSideOpt.Selected);
        m.Reflective = _mpReflective.ButtonPressed;
        m.Reverse = _mpReverse.ButtonPressed;
        RebuildRoadOnly(road); MarkDirty(); RefreshMarkProPanel();
        SetStatus($"Marking updated: {m.Type} on {road.Name}.");
    }

    void ApplySideProProps()
    {
        var road = MarkProRoad; var e = SelectedRoadside();
        if (road == null || e == null) return;
        PushUndo();
        e.Offset = (float)_spOffset.Value;
        e.Spacing = (float)_spSpacing.Value;
        e.Density = (float)_spDensity.Value;
        e.Jitter = (float)_spJitter.Value;
        e.StartDist = (float)_spStart.Value;
        e.EndDist = (float)_spEnd.Value;
        e.Side = _sideProSideOpt.GetItemText(_sideProSideOpt.Selected);
        RebuildRoadOnly(road); MarkDirty(); RefreshMarkProPanel();
        SetStatus($"Roadside updated: {e.Type} on {road.Name}.");
    }

    // ------------------------------------------------ screenshot demos
    void ShowMarkingsDemo()
    {
        var road = new RoadData
        {
            Name = "MarkingDemo", Width = 10.5f, LaneCount = 3,
            Nodes = new List<Vector3>
            {
                new(48, 0, -58), new(72, 0, -24), new(82, 0, 14),
                new(112, 0, 44),
            },
        };
        _roads.Add(road);
        _currentRoad = road;
        ApplyBdPreset(road, "Regional", pushUndo: false);
        var marks = EnsureMarkings(road);
        var gw = DefaultMarking("GiveWayTriangle"); gw.StartDist = 38;
        var sb = DefaultMarking("SpeedBreaker"); sb.StartDist = 62;
        var al = DefaultMarking("ArrowLeft"); al.Interval = 45;
        marks.AddRange(new[] { gw, sb, al });
        RebuildRoads();
        RefreshMarkProPanel();
        _markProPanel.Position = new Vector2(305, 84);
        _markProPanel.Visible = true;
        _camTarget = new Vector3(58, 0, -8);
        _camDist = 68f; _camYaw = -0.55f; _camPitch = -0.62f;
        UpdateCamera();
        SetStatus("Markings Pro: Regional preset + give-way/speed breaker/left arrow on curved road.");
    }

    void ShowRoadsideDemo()
    {
        var road = _roads.FirstOrDefault(r => !r.Bridge) ?? _roads[0];
        _currentRoad = road;
        ApplyBdPreset(road, "District", pushUndo: false);
        var side = EnsureRoadside(road);
        side.Add(DefaultRoadside("StreetLight"));
        side.Add(DefaultRoadside("KilometerPost"));
        var cb = DefaultRoadside("ConcreteBarrier");
        cb.Side = "Right"; cb.Offset = 2.6f;
        side.Add(cb);
        var drain = DefaultRoadside("ConcreteDrain");
        drain.Side = "Left"; drain.Offset = 2.4f;
        side.Add(drain);
        RebuildRoadOnly(road);
        _markProPanel.Visible = false;
        _camTarget = new Vector3(-6, 0, 4);
        _camDist = 62f; _camYaw = -0.9f; _camPitch = -0.5f;
        UpdateCamera();
        SetStatus("Roadside infra: W-beam guardrail, studs, delineators, street lights, km post, barrier, drain.");
    }

    void ShowNationalDemo()
    {
        var road = new RoadData
        {
            Name = "National_HW", Width = 14f,
            Nodes = new List<Vector3>
            {
                new(-95, 0, 62), new(-45, 0, 52), new(5, 0, 50),
                new(55, 0, 56), new(100, 0, 68),
            },
        };
        _roads.Add(road);
        _currentRoad = road;
        ApplyBdPreset(road, "National", pushUndo: false);
        RebuildRoads();
        _camTarget = new Vector3(8, 0, 52);
        _camDist = 66f; _camYaw = -0.55f; _camPitch = -0.58f;
        UpdateCamera();
        SetStatus("BD National Highway preset: 4 lanes, double yellow, guardrail, studs, lights, km posts.");
    }
}
