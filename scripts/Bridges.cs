using Godot;
using System;
using System.Collections.Generic;

// Bridge wizard + railing types + center dividers, RoadArchitect-style:
// causeway / arch / suspension / beam bridges, W-beam / K-rail / concrete /
// steel-tube / cable railings, K-rail / concrete / grass / lamp dividers.
// All extruded procedurally along the road spline (curvature supported).
public partial class Main
{
    static readonly string[] BridgeTypes = { "Beam", "Causeway", "Arch", "Suspension" };
    static readonly string[] RailingTypes = { "W-Beam", "K-Rail", "Concrete", "Steel Tube", "Cable" };
    static readonly string[] DividerTypes = { "None", "K-Rail", "Concrete", "Grass", "K-Rail + Lamps", "K-Rail + Blinders" };

    Panel _bridgeWizard;
    OptionButton _bridgeTypeOpt, _railingTypeOpt, _dividerTypeOpt;

    static MeshInstance3D TubeBetween(Vector3 a, Vector3 b, float radius, Material mat)
    {
        var dir = b - a;
        float len = dir.Length();
        var mi = new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = radius, BottomRadius = radius, Height = len, RadialSegments = 10 },
            MaterialOverride = mat,
            Position = (a + b) / 2f
        };
        if (len > 0.001f)
        {
            var up = dir.Normalized();
            var axis = Vector3.Up.Cross(up);
            if (axis.Length() > 0.001f)
                mi.Basis = new Basis(axis.Normalized(), Mathf.Acos(Mathf.Clamp(Vector3.Up.Dot(up), -1f, 1f)));
            else if (up.Y < 0) mi.Basis = new Basis(Vector3.Right, Mathf.Pi);
        }
        return mi;
    }

    static Vector3 SideAt(List<Vector3> pts, int i, float off, float up)
    {
        var dir = pts[Math.Min(i + 1, pts.Count - 1)] - pts[Math.Max(i - 1, 0)];
        dir.Y = 0;
        dir = dir.Length() > 0.001f ? dir.Normalized() : Vector3.Forward;
        var side = new Vector3(-dir.Z, 0, dir.X);
        return pts[i] + side * off + Vector3.Up * up;
    }

    void BuildBridgeTypeExtras(Node3D holder, RoadData road, List<Vector3> pts)
    {
        float half = road.Width / 2f;
        var steel = new StandardMaterial3D { AlbedoColor = new Color(0.32f, 0.38f, 0.45f), Metallic = 0.65f, Roughness = 0.4f };
        var cableMat = new StandardMaterial3D { AlbedoColor = new Color(0.18f, 0.2f, 0.24f), Metallic = 0.7f, Roughness = 0.35f };
        var concrete = NoiseMat(new Color(0.52f, 0.52f, 0.55f), new Color(0.66f, 0.66f, 0.69f), 0.6f, 0.35f, 0.9f);
        int n = pts.Count;
        switch (road.BridgeType)
        {
            case "Arch":
                foreach (int sign in new[] { -1, 1 })
                {
                    Vector3 prev = default;
                    for (int i = 0; i < n; i++)
                    {
                        float t = i / (float)(n - 1);
                        float archY = Mathf.Sin(t * Mathf.Pi) * (road.BridgeHeight * 0.75f) - 1.2f;
                        var p = SideAt(pts, i, sign * (half - 0.3f), 0);
                        p.Y = Mathf.Max(archY, 0.2f);
                        if (i > 0) holder.AddChild(TubeBetween(prev, p, 0.32f, steel));
                        prev = p;
                        if (i % 4 == 0 && pts[i].Y - p.Y > 0.6f)
                        {
                            var top = SideAt(pts, i, sign * (half - 0.3f), -0.4f);
                            holder.AddChild(TubeBetween(p, top, 0.09f, steel));
                        }
                    }
                }
                break;
            case "Suspension":
                float towerH = road.BridgeHeight + 9f;
                var towerIdx = new[] { n / 3, 2 * n / 3 };
                var towerTops = new List<(Vector3 left, Vector3 right)>();
                foreach (int ti in towerIdx)
                {
                    var l = SideAt(pts, ti, -(half + 0.4f), 0);
                    var r = SideAt(pts, ti, half + 0.4f, 0);
                    foreach (var basePos in new[] { l, r })
                    {
                        var topPos = new Vector3(basePos.X, towerH, basePos.Z);
                        holder.AddChild(TubeBetween(new Vector3(basePos.X, 0, basePos.Z), topPos, 0.45f, concrete));
                    }
                    var lt = new Vector3(l.X, towerH, l.Z);
                    var rt = new Vector3(r.X, towerH, r.Z);
                    holder.AddChild(TubeBetween(lt, rt, 0.3f, concrete));
                    towerTops.Add((lt, rt));
                }
                foreach (int sign in new[] { -1, 1 })
                {
                    // main cable: anchor -> tower -> sag -> tower -> anchor
                    var anchors = new List<Vector3>
                    {
                        SideAt(pts, 0, sign * (half + 0.4f), 0.5f),
                        sign < 0 ? towerTops[0].left : towerTops[0].right,
                        sign < 0 ? towerTops[1].left : towerTops[1].right,
                        SideAt(pts, n - 1, sign * (half + 0.4f), 0.5f)
                    };
                    var cablePts = new List<Vector3>();
                    for (int seg = 0; seg < 3; seg++)
                        for (int s = 0; s <= 14; s++)
                        {
                            float t = s / 14f;
                            var p = anchors[seg].Lerp(anchors[seg + 1], t);
                            p.Y -= Mathf.Sin(t * Mathf.Pi) * (seg == 1 ? towerH * 0.42f : towerH * 0.12f);
                            cablePts.Add(p);
                        }
                    for (int i = 1; i < cablePts.Count; i++)
                        holder.AddChild(TubeBetween(cablePts[i - 1], cablePts[i], 0.09f, cableMat));
                    // hangers down to deck
                    for (int i = 2; i < n - 2; i += 3)
                    {
                        float t = i / (float)(n - 1);
                        int ci = Mathf.Clamp((int)(t * (cablePts.Count - 1)), 0, cablePts.Count - 1);
                        var deck = SideAt(pts, i, sign * (half + 0.2f), 0);
                        if (cablePts[ci].Y - deck.Y > 0.8f)
                            holder.AddChild(TubeBetween(cablePts[ci], deck, 0.035f, cableMat));
                    }
                }
                break;
            case "Causeway":
                // dense pillar pairs + cross caps
                float acc = 0;
                for (int i = 1; i < n; i++)
                {
                    acc += pts[i].DistanceTo(pts[i - 1]);
                    if (acc < 10f || pts[i].Y < 0.8f) continue;
                    acc = 0;
                    var l = SideAt(pts, i, -(half - 1f), 0);
                    var r = SideAt(pts, i, half - 1f, 0);
                    foreach (var bp in new[] { l, r })
                        holder.AddChild(TubeBetween(new Vector3(bp.X, 0, bp.Z),
                            new Vector3(bp.X, pts[i].Y - 0.6f, bp.Z), 0.55f, concrete));
                    holder.AddChild(TubeBetween(
                        new Vector3(l.X, pts[i].Y - 0.7f, l.Z),
                        new Vector3(r.X, pts[i].Y - 0.7f, r.Z), 0.4f, concrete));
                }
                break;
            default: // Beam: cross beams under deck
                float accB = 0;
                for (int i = 1; i < n; i++)
                {
                    accB += pts[i].DistanceTo(pts[i - 1]);
                    if (accB < 8f) continue;
                    accB = 0;
                    var l = SideAt(pts, i, -half, -1.15f);
                    var r = SideAt(pts, i, half, -1.15f);
                    holder.AddChild(TubeBetween(l, r, 0.28f, concrete));
                }
                break;
        }
    }

    void BuildRailingVariant(Node3D holder, RoadData road, List<Vector3> pts)
    {
        var steel = new StandardMaterial3D { AlbedoColor = new Color(0.75f, 0.78f, 0.82f), Metallic = 0.6f, Roughness = 0.4f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        var concrete = NoiseMat(new Color(0.6f, 0.6f, 0.62f), new Color(0.72f, 0.72f, 0.74f), 0.6f, 0.3f, 0.9f);
        foreach (int sign in new[] { -1, 1 })
        {
            float off = sign * (road.Width / 2f + 0.6f);
            switch (road.RailingType)
            {
                case "K-Rail":
                    // jersey barrier profile: wide base, narrow top
                    holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, off - sign * 0.3f, off + sign * 0.3f, 0.02f, 0.02f), MaterialOverride = concrete });
                    holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, off - sign * 0.3f, off - sign * 0.14f, 0.02f, 0.55f), MaterialOverride = concrete });
                    holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, off + sign * 0.3f, off + sign * 0.14f, 0.02f, 0.55f), MaterialOverride = concrete });
                    holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, off - sign * 0.14f, off + sign * 0.14f, 0.82f, 0.82f), MaterialOverride = concrete });
                    holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, off - sign * 0.14f, off - sign * 0.14f, 0.55f, 0.82f), MaterialOverride = concrete });
                    holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, off + sign * 0.14f, off + sign * 0.14f, 0.55f, 0.82f), MaterialOverride = concrete });
                    break;
                case "Concrete":
                    holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, off, off, 0.02f, 0.95f), MaterialOverride = concrete });
                    holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, off - sign * 0.18f, off + sign * 0.18f, 0.95f, 0.95f), MaterialOverride = concrete });
                    break;
                case "Steel Tube":
                    for (int i = 1; i < pts.Count; i += 2)
                    {
                        holder.AddChild(TubeBetween(SideAt(pts, i - 1, off, 0.95f), SideAt(pts, i, off, 0.95f), 0.055f, steel));
                        holder.AddChild(TubeBetween(SideAt(pts, i - 1, off, 0.55f), SideAt(pts, i, off, 0.55f), 0.045f, steel));
                    }
                    AddRailingPosts(holder, road, pts, off, steel);
                    break;
                case "Cable":
                    foreach (float h in new[] { 0.35f, 0.6f, 0.85f })
                        holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, off, off + sign * 0.03f, h, h), MaterialOverride = steel });
                    AddRailingPosts(holder, road, pts, off, steel);
                    break;
                default: // W-Beam: two stacked bands + posts
                    holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, off, off + sign * 0.1f, 0.62f, 0.78f), MaterialOverride = steel });
                    holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, off, off + sign * 0.1f, 0.42f, 0.58f), MaterialOverride = steel });
                    AddRailingPosts(holder, road, pts, off - sign * 0.12f, steel);
                    break;
            }
        }
    }

    void AddRailingPosts(Node3D holder, RoadData road, List<Vector3> pts, float off, Material mat)
    {
        int posts = (int)Mathf.Clamp(RoadLength(road) / 4f, 0, 400);
        if (posts <= 0) return;
        var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = new BoxMesh { Size = new Vector3(0.14f, 0.95f, 0.14f) } };
        mm.InstanceCount = posts;
        for (int i = 0; i < posts; i++)
        {
            int idx = (int)((i + 0.5f) / posts * (pts.Count - 1));
            var p = SideAt(pts, idx, off, 0.48f);
            mm.SetInstanceTransform(i, new Transform3D(Basis.Identity, p));
        }
        holder.AddChild(new MultiMeshInstance3D { Multimesh = mm, MaterialOverride = mat });
    }

    void BuildDivider(Node3D holder, RoadData road, List<Vector3> pts)
    {
        if (road.DividerType == "None" || road.Width < 10f) return;
        var concrete = NoiseMat(new Color(0.6f, 0.6f, 0.62f), new Color(0.72f, 0.72f, 0.74f), 0.6f, 0.3f, 0.9f);
        bool lamps = road.DividerType.Contains("Lamps");
        bool blinders = road.DividerType.Contains("Blinders");
        if (road.DividerType == "Grass")
        {
            var grass = NoiseMat(new Color(0.25f, 0.48f, 0.2f), new Color(0.36f, 0.58f, 0.26f), 0.4f, 0.5f, 1f);
            holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, -1.1f, 1.1f, 0.14f, 0.14f), MaterialOverride = grass });
            holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, -1.1f, -1.1f, 0.02f, 0.14f), MaterialOverride = concrete });
            holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, 1.1f, 1.1f, 0.02f, 0.14f), MaterialOverride = concrete });
        }
        else
        {
            float w = road.DividerType == "Concrete" ? 0.22f : 0.32f;
            float top = road.DividerType == "Concrete" ? 0.95f : 0.82f;
            holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, -w, w, top, top), MaterialOverride = concrete });
            holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, -w, -w, 0.02f, top), MaterialOverride = concrete });
            holder.AddChild(new MeshInstance3D { Mesh = SideRibbon(pts, w, w, 0.02f, top), MaterialOverride = concrete });
        }
        if (lamps || blinders)
        {
            float spacing = lamps ? 26f : 6f;
            int count = (int)Mathf.Clamp(RoadLength(road) / spacing, 0, 200);
            var steel = new StandardMaterial3D { AlbedoColor = new Color(0.35f, 0.38f, 0.42f), Metallic = 0.65f, Roughness = 0.4f };
            for (int i = 0; i < count; i++)
            {
                int idx = (int)((i + 0.5f) / Math.Max(count, 1) * (pts.Count - 1));
                var p = SideAt(pts, idx, 0, 0);
                if (lamps)
                {
                    holder.AddChild(TubeBetween(p + Vector3.Up * 0.8f, p + Vector3.Up * 7f, 0.09f, steel));
                    var dir = pts[Math.Min(idx + 1, pts.Count - 1)] - pts[Math.Max(idx - 1, 0)];
                    dir.Y = 0; dir = dir.Normalized();
                    var side = new Vector3(-dir.Z, 0, dir.X);
                    foreach (int s in new[] { -1, 1 })
                    {
                        var tip = p + Vector3.Up * 7f + side * s * 2.2f;
                        holder.AddChild(TubeBetween(p + Vector3.Up * 7f, tip, 0.06f, steel));
                        holder.AddChild(new MeshInstance3D
                        {
                            Mesh = new BoxMesh { Size = new Vector3(0.8f, 0.12f, 0.3f) },
                            Position = tip,
                            MaterialOverride = new StandardMaterial3D
                            {
                                AlbedoColor = new Color(1f, 0.9f, 0.6f),
                                EmissionEnabled = true, Emission = new Color(1f, 0.85f, 0.5f)
                            }
                        });
                    }
                }
                else
                {
                    holder.AddChild(new MeshInstance3D
                    {
                        Mesh = new BoxMesh { Size = new Vector3(0.06f, 0.55f, 1.1f) },
                        Position = p + Vector3.Up * 1.15f,
                        MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.1f, 0.42f, 0.25f), Roughness = 0.7f }
                    });
                }
            }
        }
    }

    void BuildBridgeWizard(Control root)
    {
        _bridgeWizard = MakePanel(new Rect2(500, 180, 520, 430));
        _bridgeWizard.Visible = false;
        root.AddChild(_bridgeWizard);
        MakeLabel("BRIDGE WIZARD", new Vector2(16, 12), _bridgeWizard, 17);
        MakeButton("Close", new Vector2(440, 10), _bridgeWizard, () => _bridgeWizard.Visible = false);
        MakeLabel("Bridge type:", new Vector2(16, 58), _bridgeWizard);
        _bridgeTypeOpt = new OptionButton { Position = new Vector2(190, 54), Size = new Vector2(220, 32) };
        foreach (var t in BridgeTypes) _bridgeTypeOpt.AddItem(t);
        _bridgeWizard.AddChild(_bridgeTypeOpt);
        MakeLabel("Railing type:", new Vector2(16, 108), _bridgeWizard);
        _railingTypeOpt = new OptionButton { Position = new Vector2(190, 104), Size = new Vector2(220, 32) };
        foreach (var t in RailingTypes) _railingTypeOpt.AddItem(t);
        _bridgeWizard.AddChild(_railingTypeOpt);
        MakeLabel("Center divider:", new Vector2(16, 158), _bridgeWizard);
        _dividerTypeOpt = new OptionButton { Position = new Vector2(190, 154), Size = new Vector2(220, 32) };
        foreach (var t in DividerTypes) _dividerTypeOpt.AddItem(t);
        _bridgeWizard.AddChild(_dividerTypeOpt);
        MakeLabel("Height (m):", new Vector2(16, 208), _bridgeWizard);
        var heightSpin = new SpinBox { MinValue = 2, MaxValue = 40, Step = 0.5, Value = 8, Position = new Vector2(190, 204), Size = new Vector2(110, 30) };
        _bridgeWizard.AddChild(heightSpin);
        MakeLabel("Apply korle current road bridge hoye jabe:\ntype onujayi arch / suspension tower+cable /\ncauseway pillar / beam, railing + divider shoho.\nDivider sudhu 10m+ wide road-e dekhabe.",
            new Vector2(16, 252), _bridgeWizard, 13);
        MakeButton("Apply Bridge Wizard", new Vector2(16, 362), _bridgeWizard, () =>
        {
            if (_currentRoad == null || _currentRoad.Nodes.Count < 2)
            { SetStatus("Age road draw/select koro, tarpor Bridge Wizard."); return; }
            PushUndo();
            float h = (float)heightSpin.Value;
            _currentRoad.Bridge = true;
            _currentRoad.BridgeType = BridgeTypes[_bridgeTypeOpt.Selected];
            _currentRoad.RailingType = RailingTypes[_railingTypeOpt.Selected];
            _currentRoad.DividerType = DividerTypes[_dividerTypeOpt.Selected];
            _currentRoad.BridgeHeight = h;
            _currentRoad.TerrainSize = 0;
            _currentRoad.VegetationDensity = 0;
            _currentRoad.Railing = true;
            for (int i = 0; i < _currentRoad.Nodes.Count; i++)
            {
                float t = i / (float)(_currentRoad.Nodes.Count - 1);
                var n = _currentRoad.Nodes[i];
                n.Y = Mathf.Sin(t * Mathf.Pi) * h;
                _currentRoad.Nodes[i] = n;
            }
            RebuildRoads();
            _bridgeWizard.Visible = false;
            SetStatus($"Bridge Wizard: {_currentRoad.BridgeType} bridge, {_currentRoad.RailingType} railing, divider {_currentRoad.DividerType}.");
        });
        MakeButton("Railing/Divider Only (no bridge)", new Vector2(230, 362), _bridgeWizard, () =>
        {
            if (_currentRoad == null) { SetStatus("Age road select koro."); return; }
            PushUndo();
            _currentRoad.RailingType = RailingTypes[_railingTypeOpt.Selected];
            _currentRoad.DividerType = DividerTypes[_dividerTypeOpt.Selected];
            _currentRoad.Railing = true;
            RebuildRoads();
            _bridgeWizard.Visible = false;
            SetStatus($"Railing {_currentRoad.RailingType}, divider {_currentRoad.DividerType} applied.");
        });
    }
}
