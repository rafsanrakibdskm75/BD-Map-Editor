using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Professional roadside infrastructure (v2.17.0):
// procedural spline-following safety/furniture/drainage systems.
// Each RoadsideEntry is editable data on the road (side, offset,
// spacing, jitter, random scale/rotation, start/end, density),
// persisted in .bdmap. Geometry is merged per material group
// (one draw call each, GLB/OBJ exportable), visibility-range culled
// by quality, and lives under the road holder so sector streaming
// hides/shows it with the road (data never deleted).
public partial class Main
{
    static StandardMaterial3D InfraMat(Color c, float rough = 0.8f,
        float metallic = 0f, float emission = 0f)
    {
        var m = new StandardMaterial3D
        {
            AlbedoColor = c, Roughness = rough, Metallic = metallic,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
        if (emission > 0)
        {
            m.EmissionEnabled = true;
            m.Emission = c;
            m.EmissionEnergyMultiplier = emission;
        }
        if (c.A < 0.99f)
            m.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
        return m;
    }

    float InfraViewRange => _quality switch
        { "Low" => 250f, "High" => 800f, _ => 450f };
    int InfraCap => _quality switch
        { "Low" => 400, "High" => 3000, _ => 1200 };

    void AddInfraMesh(Node3D root, string name, MeshAccum acc, Material mat)
    {
        var mesh = acc.Build();
        if (mesh == null) return;
        root.AddChild(new MeshInstance3D
        {
            Name = name, Mesh = mesh, MaterialOverride = mat,
            VisibilityRangeEnd = InfraViewRange,
            VisibilityRangeEndMargin = 40f,
        });
    }

    // Vertical ribbon band along frames (guardrail beam, cables,
    // fence panel): offset from centre, height range above surface.
    void InfraBand(MeshAccum acc, List<RoadFrame> frames, float offset,
        float y0, float y1, float start, float end)
    {
        for (int i = 1; i < frames.Count; i++)
        {
            var a = frames[i - 1]; var b = frames[i];
            float mid = (a.Dist + b.Dist) / 2f;
            if (mid < start || mid > end) continue;
            acc.Quad(a.Point(offset, y0), b.Point(offset, y0),
                     b.Point(offset, y1), a.Point(offset, y1));
        }
    }

    // Horizontal ribbon (drain bottom, gutter) at height y.
    void InfraStrip(MeshAccum acc, List<RoadFrame> frames, float offset,
        float width, float y, float start, float end)
    {
        for (int i = 1; i < frames.Count; i++)
        {
            var a = frames[i - 1]; var b = frames[i];
            float mid = (a.Dist + b.Dist) / 2f;
            if (mid < start || mid > end) continue;
            acc.Quad(a.Point(offset - width / 2f, y),
                     a.Point(offset + width / 2f, y),
                     b.Point(offset + width / 2f, y),
                     b.Point(offset - width / 2f, y));
        }
    }

    void BuildRoadsideInfra(Node3D holder, RoadData road, List<Vector3> pts)
    {
        if (road.Roadside == null || road.Roadside.Count == 0) return;
        var frames = RoadFrames(road, pts);
        if (frames.Count < 2) return;
        float roadLen = frames[^1].Dist;
        float half = road.Width / 2f;
        var root = new Node3D { Name = "RoadsideInfra" };
        holder.AddChild(root);
        bool dusk = _weatherPreset is "Dusk" or "Morning";

        foreach (var e in road.Roadside)
        {
            float start = Math.Max(0, e.StartDist);
            float end = e.EndDist > 0 ? Math.Min(e.EndDist, roadLen) : roadLen;
            var sides = e.Side switch
            {
                "Left" => new[] { -1f },
                "Right" => new[] { 1f },
                _ => new[] { -1f, 1f },
            };
            var rng = new Random(e.Id.GetHashCode() ^ road.Name.GetHashCode());
            var main = new MeshAccum();    // primary material
            var accent = new MeshAccum();  // secondary material
            var glow = new MeshAccum();    // emissive parts

            // placement distances for repeated objects
            List<float> Placements()
            {
                var list = new List<float>();
                if (e.Spacing <= 0.1f) { list.Add(start); return list; }
                float spacing = Math.Max(0.8f, e.Spacing);
                for (float d = start + spacing * 0.5f; d <= end && list.Count < InfraCap;
                     d += spacing)
                {
                    if (e.Density < 1f && rng.NextDouble() > e.Density) continue;
                    float dd = d + (e.Jitter > 0
                        ? (float)(rng.NextDouble() * 2 - 1) * e.Jitter : 0);
                    list.Add(Mathf.Clamp(dd, 0, roadLen));
                }
                return list;
            }

            float RandScale() => e.Scale * (e.RandomScale > 0
                ? 1f + (float)(rng.NextDouble() * 2 - 1) * e.RandomScale : 1f);
            float RandYaw() => e.RandomRotation > 0
                ? (float)(rng.NextDouble() * 2 - 1) * e.RandomRotation : 0f;

            // local axes at a frame for an object on side s
            (Vector3 right, Vector3 up, Vector3 fwd) Axes(RoadFrame f, float yawDeg)
            {
                float yaw = Mathf.DegToRad(yawDeg);
                var fwd = (f.Dir * Mathf.Cos(yaw)
                           + f.Lateral * Mathf.Sin(yaw)).Normalized();
                var right = new Vector3(-fwd.Z, 0, fwd.X).Normalized();
                return (right, Vector3.Up, fwd);
            }

            switch (e.Type)
            {
                case "GuardrailWBeam":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        // W profile: three bands, middle proud of posts
                        InfraBand(main, frames, o - s * 0.06f, 0.42f, 0.58f, start, end);
                        InfraBand(main, frames, o - s * 0.13f, 0.56f, 0.72f, start, end);
                        InfraBand(main, frames, o - s * 0.06f, 0.70f, 0.84f, start, end);
                        foreach (float d in Placements())
                        {
                            var f = FrameAt(frames, d);
                            var (r, u, fw) = Axes(f, RandYaw());
                            float sc = RandScale();
                            main.Box(f.Point(o, 0.38f * sc + e.HeightOffset),
                                r, u, fw, new Vector3(0.07f, 0.38f * sc, 0.09f));
                            // red reflector facing traffic
                            accent.Box(f.Point(o - s * 0.16f, 0.66f),
                                r, u, fw, new Vector3(0.02f, 0.05f, 0.09f));
                        }
                    }
                    AddInfraMesh(root, "Roadside_GuardrailWBeam_" + e.Id, main,
                        InfraMat(new Color(0.62f, 0.65f, 0.68f), 0.45f, 0.65f));
                    AddInfraMesh(root, "Roadside_GuardrailReflector_" + e.Id, accent,
                        InfraMat(new Color(0.8f, 0.12f, 0.1f), 0.4f, 0f, 0.35f));
                    break;

                case "ConcreteBarrier":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        foreach (float d in Placements())
                        {
                            var f = FrameAt(frames, d);
                            var (r, u, fw) = Axes(f, RandYaw());
                            float sc = RandScale();
                            float segLen = Math.Max(1f, e.Spacing) * 0.94f;
                            // Jersey profile: wide base + narrow top
                            main.Box(f.Point(o, 0.28f * sc + e.HeightOffset),
                                r, u, fw, new Vector3(0.3f, 0.28f * sc, segLen / 2f));
                            main.Box(f.Point(o, 0.72f * sc + e.HeightOffset),
                                r, u, fw, new Vector3(0.14f, 0.18f * sc, segLen / 2f));
                        }
                    }
                    AddInfraMesh(root, "Roadside_ConcreteBarrier_" + e.Id, main,
                        InfraMat(new Color(0.58f, 0.58f, 0.57f), 0.92f));
                    break;

                case "SteelBarrier":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        InfraBand(main, frames, o, 0.62f, 0.78f, start, end);
                        InfraBand(main, frames, o, 0.30f, 0.42f, start, end);
                        foreach (float d in Placements())
                        {
                            var f = FrameAt(frames, d);
                            var (r, u, fw) = Axes(f, RandYaw());
                            main.Box(f.Point(o + s * 0.08f, 0.4f + e.HeightOffset),
                                r, u, fw, new Vector3(0.06f, 0.4f, 0.06f));
                        }
                    }
                    AddInfraMesh(root, "Roadside_SteelBarrier_" + e.Id, main,
                        InfraMat(new Color(0.55f, 0.6f, 0.64f), 0.4f, 0.7f));
                    break;

                case "CableBarrier":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        foreach (float h in new[] { 0.45f, 0.62f, 0.79f })
                            InfraBand(accent, frames, o, h - 0.015f, h + 0.015f, start, end);
                        foreach (float d in Placements())
                        {
                            var f = FrameAt(frames, d);
                            var (r, u, fw) = Axes(f, RandYaw());
                            main.Box(f.Point(o, 0.42f + e.HeightOffset),
                                r, u, fw, new Vector3(0.05f, 0.42f, 0.05f));
                        }
                    }
                    AddInfraMesh(root, "Roadside_CableBarrierPosts_" + e.Id, main,
                        InfraMat(new Color(0.5f, 0.52f, 0.55f), 0.5f, 0.6f));
                    AddInfraMesh(root, "Roadside_CableBarrierCables_" + e.Id, accent,
                        InfraMat(new Color(0.25f, 0.26f, 0.28f), 0.35f, 0.8f));
                    break;

                case "Delineator":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        foreach (float d in Placements())
                        {
                            var f = FrameAt(frames, d);
                            var (r, u, fw) = Axes(f, RandYaw());
                            float sc = RandScale();
                            main.Box(f.Point(o, 0.5f * sc + e.HeightOffset),
                                r, u, fw, new Vector3(0.06f, 0.5f * sc, 0.06f));
                            accent.Box(f.Point(o - s * 0.07f, 0.88f * sc),
                                r, u, fw, new Vector3(0.015f, 0.09f, 0.07f));
                        }
                    }
                    AddInfraMesh(root, "Roadside_Delineator_" + e.Id, main,
                        InfraMat(new Color(0.85f, 0.85f, 0.83f), 0.7f));
                    AddInfraMesh(root, "Roadside_DelineatorReflector_" + e.Id, accent,
                        InfraMat(new Color(0.85f, 0.15f, 0.1f), 0.35f, 0f, 0.5f));
                    break;

                case "RoadStud":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        foreach (float d in Placements())
                        {
                            var f = FrameAt(frames, d);
                            var (r, u, fw) = Axes(f, 0);
                            main.Box(f.Point(o, MarkingSurfaceOffset + 0.025f),
                                r, f.Normal, fw, new Vector3(0.07f, 0.025f, 0.07f));
                            glow.Box(f.Point(o, MarkingSurfaceOffset + 0.055f),
                                r, f.Normal, fw, new Vector3(0.045f, 0.012f, 0.045f));
                        }
                    }
                    AddInfraMesh(root, "Roadside_RoadStud_" + e.Id, main,
                        InfraMat(new Color(0.3f, 0.3f, 0.32f), 0.6f));
                    AddInfraMesh(root, "Roadside_RoadStudGlow_" + e.Id, glow,
                        InfraMat(new Color(0.95f, 0.85f, 0.4f), 0.3f, 0f, 0.9f));
                    break;

                case "FlexibleBollard":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        foreach (float d in Placements())
                        {
                            var f = FrameAt(frames, d);
                            float sc = RandScale();
                            var baseP = f.Point(o, e.HeightOffset);
                            main.Prism(baseP, baseP + Vector3.Up * 0.75f * sc, 0.07f);
                            accent.Prism(baseP + Vector3.Up * 0.52f * sc,
                                baseP + Vector3.Up * 0.66f * sc, 0.075f);
                        }
                    }
                    AddInfraMesh(root, "Roadside_FlexibleBollard_" + e.Id, main,
                        InfraMat(new Color(0.85f, 0.42f, 0.1f), 0.65f));
                    AddInfraMesh(root, "Roadside_BollardBand_" + e.Id, accent,
                        InfraMat(new Color(0.9f, 0.9f, 0.88f), 0.4f, 0f, 0.3f));
                    break;

                case "SafetyFence":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        InfraBand(main, frames, o, 0.15f, 1.35f, start, end);
                        foreach (float d in Placements())
                        {
                            var f = FrameAt(frames, d);
                            var (r, u, fw) = Axes(f, RandYaw());
                            accent.Box(f.Point(o, 0.75f + e.HeightOffset),
                                r, u, fw, new Vector3(0.04f, 0.75f, 0.04f));
                        }
                    }
                    AddInfraMesh(root, "Roadside_SafetyFenceMesh_" + e.Id, main,
                        InfraMat(new Color(0.35f, 0.45f, 0.38f, 0.45f), 0.7f, 0.3f));
                    AddInfraMesh(root, "Roadside_SafetyFencePosts_" + e.Id, accent,
                        InfraMat(new Color(0.45f, 0.47f, 0.5f), 0.5f, 0.6f));
                    break;

                case "CrashCushion":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        foreach (float d in new[] { start + 2f, end - 2f })
                        {
                            var f = FrameAt(frames, Mathf.Clamp(d, 0, roadLen));
                            var (r, u, fw) = Axes(f, 0);
                            // tapered striped block stack facing traffic
                            for (int i = 0; i < 4; i++)
                            {
                                float wdt = 0.55f - i * 0.09f;
                                var acc = i % 2 == 0 ? main : accent;
                                acc.Box(f.Point(o, 0.45f + e.HeightOffset)
                                        - fw * (i * 0.85f - 1.3f),
                                    r, u, fw, new Vector3(wdt, 0.45f, 0.42f));
                            }
                        }
                    }
                    AddInfraMesh(root, "Roadside_CrashCushion_" + e.Id, main,
                        InfraMat(new Color(0.9f, 0.7f, 0.1f), 0.7f));
                    AddInfraMesh(root, "Roadside_CrashCushionStripe_" + e.Id, accent,
                        InfraMat(new Color(0.1f, 0.1f, 0.11f), 0.7f));
                    break;

                case "StreetLight":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        foreach (float d in Placements())
                        {
                            var f = FrameAt(frames, d);
                            float sc = RandScale();
                            var baseP = f.Point(o, e.HeightOffset);
                            float h = 7.5f * sc;
                            main.Prism(baseP, baseP + Vector3.Up * h, 0.09f);
                            // arm reaching over the carriageway
                            var armEnd = baseP + Vector3.Up * h
                                         - f.Lateral * s * 2.4f;
                            var armDir = (armEnd - (baseP + Vector3.Up * h)).Normalized();
                            var armRight = new Vector3(-armDir.Z, 0, armDir.X);
                            main.Box((baseP + Vector3.Up * h + armEnd) / 2f,
                                armRight, Vector3.Up, armDir,
                                new Vector3(0.05f, 0.05f, 1.2f));
                            var (r, u, fw) = Axes(f, 0);
                            glow.Box(armEnd + Vector3.Down * 0.12f,
                                r, u, fw, new Vector3(0.16f, 0.07f, 0.42f));
                        }
                    }
                    AddInfraMesh(root, "Roadside_StreetLight_" + e.Id, main,
                        InfraMat(new Color(0.42f, 0.45f, 0.48f), 0.45f, 0.7f));
                    AddInfraMesh(root, "Roadside_StreetLightHead_" + e.Id, glow,
                        InfraMat(new Color(1f, 0.88f, 0.6f), 0.35f, 0f,
                            dusk ? 2.2f : 0.12f));
                    break;

                case "KilometerPost":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        // always at least one near start for short roads
                        var ds = Placements();
                        if (ds.Count == 0) ds.Add(Math.Min(start + 10f, roadLen));
                        foreach (float d in ds)
                        {
                            var f = FrameAt(frames, d);
                            var (r, u, fw) = Axes(f, RandYaw());
                            main.Box(f.Point(o, 0.45f + e.HeightOffset),
                                r, u, fw, new Vector3(0.14f, 0.45f, 0.09f));
                            accent.Box(f.Point(o, 0.98f + e.HeightOffset),
                                r, u, fw, new Vector3(0.15f, 0.1f, 0.1f));
                        }
                    }
                    AddInfraMesh(root, "Roadside_KilometerPost_" + e.Id, main,
                        InfraMat(new Color(0.88f, 0.88f, 0.86f), 0.8f));
                    AddInfraMesh(root, "Roadside_KilometerPostTop_" + e.Id, accent,
                        InfraMat(new Color(0.08f, 0.08f, 0.09f), 0.8f));
                    break;

                case "BusShelter":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        var ds = Placements();
                        if (ds.Count == 0) ds.Add(Math.Min(start + 30f, roadLen));
                        foreach (float d in ds)
                        {
                            var f = FrameAt(frames, d);
                            var (r, u, fw) = Axes(f, 0);
                            var c = f.Point(o, e.HeightOffset);
                            foreach (float zz in new[] { -1.8f, 1.8f })
                                foreach (float xx in new[] { -0.7f, 0.7f })
                                    main.Box(c + fw * zz + r * (xx * s)
                                             + Vector3.Up * 1.25f,
                                        r, u, fw, new Vector3(0.05f, 1.25f, 0.05f));
                            // roof + back panel + bench
                            accent.Box(c + Vector3.Up * 2.55f, r, u, fw,
                                new Vector3(1.0f, 0.06f, 2.2f));
                            main.Box(c + r * (0.72f * s) + Vector3.Up * 1.25f,
                                r, u, fw, new Vector3(0.03f, 1.1f, 2.0f));
                            accent.Box(c + r * (0.35f * s) + Vector3.Up * 0.55f,
                                r, u, fw, new Vector3(0.3f, 0.05f, 1.9f));
                        }
                    }
                    AddInfraMesh(root, "Roadside_BusShelter_" + e.Id, main,
                        InfraMat(new Color(0.4f, 0.46f, 0.5f), 0.5f, 0.5f));
                    AddInfraMesh(root, "Roadside_BusShelterRoof_" + e.Id, accent,
                        InfraMat(new Color(0.16f, 0.4f, 0.42f), 0.6f));
                    break;

                case "Bench":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        foreach (float d in Placements())
                        {
                            var f = FrameAt(frames, d);
                            var (r, u, fw) = Axes(f, RandYaw());
                            var c = f.Point(o, e.HeightOffset);
                            main.Box(c + Vector3.Up * 0.48f, r, u, fw,
                                new Vector3(0.28f, 0.05f, 0.95f));
                            main.Box(c + r * (0.26f * s) + Vector3.Up * 0.85f,
                                r, u, fw, new Vector3(0.04f, 0.35f, 0.95f));
                            foreach (float zz in new[] { -0.8f, 0.8f })
                                accent.Box(c + fw * zz + Vector3.Up * 0.24f,
                                    r, u, fw, new Vector3(0.24f, 0.24f, 0.05f));
                        }
                    }
                    AddInfraMesh(root, "Roadside_Bench_" + e.Id, main,
                        InfraMat(new Color(0.45f, 0.32f, 0.2f), 0.85f));
                    AddInfraMesh(root, "Roadside_BenchLegs_" + e.Id, accent,
                        InfraMat(new Color(0.3f, 0.3f, 0.32f), 0.6f, 0.4f));
                    break;

                case "Dustbin":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        foreach (float d in Placements())
                        {
                            var f = FrameAt(frames, d);
                            var baseP = f.Point(o, e.HeightOffset);
                            main.Prism(baseP, baseP + Vector3.Up * 0.85f, 0.3f, 10);
                            accent.Prism(baseP + Vector3.Up * 0.85f,
                                baseP + Vector3.Up * 0.95f, 0.33f, 10);
                        }
                    }
                    AddInfraMesh(root, "Roadside_Dustbin_" + e.Id, main,
                        InfraMat(new Color(0.18f, 0.42f, 0.3f), 0.7f));
                    AddInfraMesh(root, "Roadside_DustbinLid_" + e.Id, accent,
                        InfraMat(new Color(0.12f, 0.3f, 0.22f), 0.7f));
                    break;

                case "ConcreteDrain":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        // U channel: bottom + two walls
                        InfraStrip(main, frames, o, 0.7f, -0.42f, start, end);
                        InfraBand(main, frames, o - 0.35f, -0.42f, 0.02f, start, end);
                        InfraBand(main, frames, o + 0.35f, -0.42f, 0.02f, start, end);
                        // murky water strip inside
                        InfraStrip(accent, frames, o, 0.55f, -0.3f, start, end);
                    }
                    AddInfraMesh(root, "Roadside_ConcreteDrain_" + e.Id, main,
                        InfraMat(new Color(0.52f, 0.52f, 0.5f), 0.95f));
                    AddInfraMesh(root, "Roadside_DrainWater_" + e.Id, accent,
                        InfraMat(new Color(0.22f, 0.3f, 0.26f), 0.25f));
                    break;

                case "Gutter":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        InfraStrip(main, frames, o, 0.55f, 0.02f, start, end);
                        InfraBand(main, frames, o + s * 0.28f, 0.02f, 0.16f, start, end);
                    }
                    AddInfraMesh(root, "Roadside_Gutter_" + e.Id, main,
                        InfraMat(new Color(0.45f, 0.45f, 0.44f), 0.9f));
                    break;

                case "DrainCover":
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        foreach (float d in Placements())
                        {
                            var f = FrameAt(frames, d);
                            var (r, u, fw) = Axes(f, 0);
                            main.Box(f.Point(o, 0.06f + e.HeightOffset),
                                r, u, fw,
                                new Vector3(0.42f, 0.05f,
                                    Math.Max(0.8f, e.Spacing) * 0.42f));
                        }
                    }
                    AddInfraMesh(root, "Roadside_DrainCover_" + e.Id, main,
                        InfraMat(new Color(0.6f, 0.6f, 0.58f), 0.92f));
                    break;

                case "Culvert":
                {
                    var f = FrameAt(frames, Mathf.Clamp(start, 0, roadLen));
                    // pipe under road across full width + headwalls
                    var pipeDir = f.Lateral;
                    var pipeCentre = f.Pos + Vector3.Down * 0.55f;
                    int segN = 12;
                    for (int i = 0; i < segN; i++)
                    {
                        float a0 = i / (float)segN * Mathf.Tau;
                        float a1 = (i + 1) / (float)segN * Mathf.Tau;
                        Vector3 Off(float a) =>
                            (f.Dir * Mathf.Cos(a) + Vector3.Up * Mathf.Sin(a)) * 0.55f;
                        main.Quad(
                            pipeCentre - pipeDir * (half + 1.2f) + Off(a0),
                            pipeCentre - pipeDir * (half + 1.2f) + Off(a1),
                            pipeCentre + pipeDir * (half + 1.2f) + Off(a1),
                            pipeCentre + pipeDir * (half + 1.2f) + Off(a0));
                    }
                    var (r, u, fw) = Axes(f, 0);
                    foreach (float s in new[] { -1f, 1f })
                        accent.Box(f.Point(s * (half + 1.25f), -0.1f),
                            r, u, fw, new Vector3(0.18f, 0.75f, 1.1f));
                    AddInfraMesh(root, "Roadside_CulvertPipe_" + e.Id, main,
                        InfraMat(new Color(0.55f, 0.55f, 0.53f), 0.9f));
                    AddInfraMesh(root, "Roadside_CulvertHeadwall_" + e.Id, accent,
                        InfraMat(new Color(0.5f, 0.48f, 0.45f), 0.95f));
                    break;
                }

                case "Transformer":
                    // Pole-mount transformer: twin poles, crossarms,
                    // tank + cooling fins + bushings + conservator.
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        var ds = Placements();
                        if (ds.Count == 0) ds.Add(Math.Min(start + 25f, roadLen));
                        foreach (float d in ds)
                        {
                            var f = FrameAt(frames, d);
                            var (r, u, fw) = Axes(f, 0);
                            var c = f.Point(o, e.HeightOffset);
                            float sc = RandScale();
                            foreach (float zz in new[] { -1.6f, 1.6f })
                                main.Prism(c + fw * zz * sc,
                                    c + fw * zz * sc + Vector3.Up * 9f * sc,
                                    0.16f * sc, 10);
                            accent.Box(c + Vector3.Up * 6.2f * sc, r, u, fw,
                                new Vector3(0.12f, 0.09f, 2.2f) * sc);
                            accent.Box(c + Vector3.Up * 8.6f * sc, r, u, fw,
                                new Vector3(0.1f, 0.08f, 2.3f) * sc);
                            // tank + lid
                            accent.Box(c + Vector3.Up * 7.35f * sc, r, u, fw,
                                new Vector3(0.55f, 0.95f, 0.85f) * sc);
                            accent.Box(c + Vector3.Up * 8.38f * sc, r, u, fw,
                                new Vector3(0.62f, 0.08f, 0.92f) * sc);
                            // cooling fins (road side + back)
                            for (int i = 0; i < 7; i++)
                            {
                                float zz = (-0.72f + i * 0.24f) * sc;
                                glow.Box(c + fw * zz
                                         - r * (0.62f * s) * sc
                                         + Vector3.Up * 7.3f * sc,
                                    r, u, fw,
                                    new Vector3(0.07f, 0.8f, 0.05f) * sc);
                                glow.Box(c + fw * zz
                                         + r * (0.62f * s) * sc
                                         + Vector3.Up * 7.3f * sc,
                                    r, u, fw,
                                    new Vector3(0.07f, 0.8f, 0.05f) * sc);
                            }
                            // bushings + terminals
                            foreach (float zz in new[] { -0.55f, 0f, 0.55f })
                            {
                                glow.Prism(
                                    c + fw * zz * sc + Vector3.Up * 8.45f * sc,
                                    c + fw * zz * sc + Vector3.Up * 9.05f * sc,
                                    0.09f * sc, 8);
                                glow.Prism(
                                    c + fw * zz * sc + Vector3.Up * 9.05f * sc,
                                    c + fw * zz * sc + Vector3.Up * 9.25f * sc,
                                    0.035f * sc, 6);
                            }
                            // conservator drum + meter box
                            glow.Prism(c + fw * 1.05f * sc + Vector3.Up * 7.8f * sc,
                                       c + fw * 1.05f * sc + Vector3.Up * 8.7f * sc,
                                       0.22f * sc, 10);
                            accent.Box(c - r * (0.3f * s) + Vector3.Up * 5.6f * sc,
                                r, u, fw, new Vector3(0.14f, 0.45f, 0.35f) * sc);
                        }
                    }
                    AddInfraMesh(root, "Roadside_TransformerPoles_" + e.Id, main,
                        InfraMat(new Color(0.6f, 0.6f, 0.58f), 0.92f));
                    AddInfraMesh(root, "Roadside_TransformerTank_" + e.Id, accent,
                        InfraMat(new Color(0.36f, 0.42f, 0.4f), 0.55f, 0.35f));
                    AddInfraMesh(root, "Roadside_TransformerDetail_" + e.Id, glow,
                        InfraMat(new Color(0.3f, 0.34f, 0.32f), 0.6f, 0.3f));
                    break;

                case "ServiceDropCable":
                {
                    // Catenary service drops from pole positions along
                    // the road to the nearest placed building/model
                    // within 45 m on the same side.
                    foreach (float s in sides)
                    {
                        float o = s * (half + e.Offset);
                        foreach (float d in Placements())
                        {
                            var f = FrameAt(frames, d);
                            var poleTop = f.Point(o, 7.6f + e.HeightOffset);
                            PlacedAsset best = null;
                            float bestD = 45f;
                            foreach (var a in _placedAssets)
                            {
                                var rel = a.Pos - f.Pos;
                                if (rel.Dot(f.Lateral) * s <= 0) continue;
                                float dist = a.Pos.DistanceTo(poleTop);
                                if (dist < bestD) { bestD = dist; best = a; }
                            }
                            if (best == null) continue;
                            var target = best.Pos + Vector3.Up * 4.2f;
                            int segN = 10;
                            Vector3 prev = poleTop;
                            for (int i = 1; i <= segN; i++)
                            {
                                float t = i / (float)segN;
                                var pt = poleTop.Lerp(target, t)
                                    - Vector3.Up * (Mathf.Sin(t * Mathf.Pi)
                                        * Math.Min(1.4f, bestD * 0.045f));
                                var dir = (pt - prev).Normalized();
                                var side2 = new Vector3(-dir.Z, 0, dir.X);
                                if (side2.Length() < 0.01f) side2 = Vector3.Right;
                                side2 = side2.Normalized() * 0.025f;
                                main.Quad(prev - side2, prev + side2,
                                          pt + side2, pt - side2);
                                prev = pt;
                            }
                        }
                    }
                    AddInfraMesh(root, "Roadside_ServiceDropCable_" + e.Id, main,
                        InfraMat(new Color(0.1f, 0.1f, 0.11f), 0.7f));
                    break;
                }
            }
        }
    }
}
