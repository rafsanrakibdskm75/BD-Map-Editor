using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Realistic pass B: procedural BD tree species replacing sphere trees.
// Trunk + branches (tapered cylinders), irregular flattened leaf
// clusters (displaced icosphere-ish blobs, leaf-detail shader),
// palm/coconut fronds (bent tapered ribbons), far LOD = crossed
// billboard quads via VisibilityRange. All MultiMesh, quality-capped,
// instance colour variation, random rotation/scale per tree.
// Species: RainTree, Banyan, Mango, Palm, Coconut.
public partial class Main
{
    public static readonly string[] TreeSpecies =
        { "RainTree", "Banyan", "Mango", "Palm", "Coconut" };

    class SpeciesDef
    {
        public float TrunkH, TrunkR, CanopyR, CanopyY, Flatten;
        public int Clusters, Branches, Fronds;
        public Color Leaf, LeafTip, Bark;
        public float Weight;
    }

    static readonly Dictionary<string, SpeciesDef> Species = new()
    {
        ["RainTree"] = new() { TrunkH = 3.2f, TrunkR = 0.34f, CanopyR = 2.7f,
            CanopyY = 5.2f, Flatten = 0.55f, Clusters = 7, Branches = 5, Fronds = 0,
            Leaf = new Color(0.1f, 0.2f, 0.09f), LeafTip = new Color(0.22f, 0.33f, 0.15f),
            Bark = new Color(0.32f, 0.25f, 0.19f), Weight = 30 },
        ["Banyan"] = new() { TrunkH = 2.8f, TrunkR = 0.55f, CanopyR = 3.2f,
            CanopyY = 5.0f, Flatten = 0.6f, Clusters = 9, Branches = 7, Fronds = 0,
            Leaf = new Color(0.08f, 0.2f, 0.08f), LeafTip = new Color(0.2f, 0.34f, 0.13f),
            Bark = new Color(0.38f, 0.3f, 0.24f), Weight = 18 },
        ["Mango"] = new() { TrunkH = 2.4f, TrunkR = 0.3f, CanopyR = 2.1f,
            CanopyY = 4.2f, Flatten = 0.8f, Clusters = 6, Branches = 4, Fronds = 0,
            Leaf = new Color(0.09f, 0.22f, 0.1f), LeafTip = new Color(0.22f, 0.36f, 0.14f),
            Bark = new Color(0.3f, 0.23f, 0.17f), Weight = 24 },
        ["Palm"] = new() { TrunkH = 6.5f, TrunkR = 0.2f, CanopyR = 2.2f,
            CanopyY = 7.0f, Flatten = 0.4f, Clusters = 0, Branches = 0, Fronds = 11,
            Leaf = new Color(0.12f, 0.24f, 0.11f), LeafTip = new Color(0.25f, 0.36f, 0.17f),
            Bark = new Color(0.45f, 0.38f, 0.3f), Weight = 14 },
        ["Coconut"] = new() { TrunkH = 8.5f, TrunkR = 0.24f, CanopyR = 2.6f,
            CanopyY = 9.2f, Flatten = 0.4f, Clusters = 0, Branches = 0, Fronds = 13,
            Leaf = new Color(0.11f, 0.22f, 0.1f), LeafTip = new Color(0.23f, 0.35f, 0.16f),
            Bark = new Color(0.48f, 0.4f, 0.32f), Weight = 14 },
    };

    // Density multiplier from Settings (0.2 - 2), persisted.
    float _vegDensityFactor = 1f;
    // Far LOD distance by quality (billboards beyond, detailed inside).
    float TreeLodDistance => _quality switch
        { "Low" => 160f, "High" => 420f, _ => 260f };
    int GrassCapRoad => _quality switch { "Low" => 350, "High" => 2400, _ => 1100 };
    int GrassCapPatch => _quality switch { "Low" => 250, "High" => 1600, _ => 750 };

    static readonly Dictionary<string, ArrayMesh> _blobMeshCache = new();
    static ArrayMesh BlobMesh(string key, float radius, float flatten, int seed)
    {
        if (_blobMeshCache.TryGetValue(key, out var cached)) return cached;
        var sphere = new SphereMesh
        {
            Radius = radius, Height = radius * 2f,
            RadialSegments = 12, Rings = 8,
        };
        var sphereArrays = new ArrayMesh();
        sphereArrays.AddSurfaceFromArrays(
            Mesh.PrimitiveType.Triangles, sphere.GetMeshArrays());
        var mdt = new MeshDataTool();
        mdt.CreateFromSurface(sphereArrays, 0);
        var rng = new Random(seed);
        var jitter = new Dictionary<Vector3, float>();
        for (int i = 0; i < mdt.GetVertexCount(); i++)
        {
            var v = mdt.GetVertex(i);
            var dirKey = new Vector3(
                Mathf.Round(v.X * 20f), Mathf.Round(v.Y * 20f), Mathf.Round(v.Z * 20f));
            if (!jitter.TryGetValue(dirKey, out float j))
            {
                j = 0.78f + (float)rng.NextDouble() * 0.44f;
                jitter[dirKey] = j;
            }
            v = new Vector3(v.X * j, v.Y * flatten * (0.85f + j * 0.25f), v.Z * j);
            mdt.SetVertex(i, v);
        }
        var mesh = new ArrayMesh();
        mdt.CommitToSurface(mesh);
        _blobMeshCache[key] = mesh;
        return mesh;
    }

    static ArrayMesh FrondMesh(float length, float width)
    {
        // Bent tapered ribbon: rises then droops like a palm frond.
        var verts = new List<Vector3>(); var normals = new List<Vector3>();
        var uvs = new List<Vector2>(); var idx = new List<int>();
        const int seg = 6;
        for (int i = 0; i <= seg; i++)
        {
            float t = i / (float)seg;
            float x = t * length;
            float y = Mathf.Sin(t * Mathf.Pi * 0.62f) * length * 0.34f
                      - t * t * length * 0.38f;
            float w = width * (1f - t * 0.82f) * (0.55f + 0.45f * Mathf.Sin(t * Mathf.Pi));
            verts.Add(new Vector3(x, y, -w)); verts.Add(new Vector3(x, y + 0.05f, 0));
            verts.Add(new Vector3(x, y, w));
            for (int k = 0; k < 3; k++) { normals.Add(Vector3.Up); uvs.Add(new Vector2(t, k / 2f)); }
            if (i > 0)
            {
                int a = (i - 1) * 3;
                idx.AddRange(new[] { a, a + 3, a + 1, a + 1, a + 3, a + 4,
                                     a + 1, a + 4, a + 2, a + 2, a + 4, a + 5 });
            }
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = idx.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    static ArrayMesh CrossQuadMesh(float w, float h)
    {
        var verts = new List<Vector3>(); var normals = new List<Vector3>();
        var uvs = new List<Vector2>(); var idx = new List<int>();
        for (int q = 0; q < 3; q++)
        {
            float a = q * Mathf.Pi / 3f;
            var side = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * (w / 2f);
            int b = verts.Count;
            verts.Add(-side); verts.Add(side);
            verts.Add(side + Vector3.Up * h); verts.Add(-side + Vector3.Up * h);
            for (int k = 0; k < 4; k++) normals.Add(Vector3.Up);
            uvs.AddRange(new[] { new Vector2(0, 0), new Vector2(1, 0),
                                 new Vector2(1, 1), new Vector2(0, 1) });
            idx.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = idx.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    static ShaderMaterial LeafMat(Color baseCol, Color tipCol, float wind)
    {
        var m = new ShaderMaterial
            { Shader = GD.Load<Shader>("res://shaders/vegetation_wind.gdshader") };
        m.SetShaderParameter("base_color", baseCol);
        m.SetShaderParameter("tip_color", tipCol);
        m.SetShaderParameter("wind_strength", wind);
        m.SetShaderParameter("leaf_detail", 1f);
        return m;
    }

    float WindStrength => _quality == "Low" ? 0f : _quality == "High" ? 0.09f : 0.06f;

    // ---- alpha-scissor leaf cards: break the blob silhouette ----
    // Procedural leaf-cluster texture generated in code (no external
    // asset): hundreds of small rotated leaf ellipses, transparent
    // gaps between them. Cards use the wind shader (leaf_cards=1)
    // so they sway with the canopy; Low quality wind is 0 = static.
    static ImageTexture _leafCardTex;
    static ImageTexture LeafCardTexture()
    {
        if (_leafCardTex != null) return _leafCardTex;
        const int S = 128;
        var img = Image.CreateEmpty(S, S, false, Image.Format.Rgba8);
        var rng = new Random(20261214);
        for (int leaf = 0; leaf < 340; leaf++)
        {
            float cx = (float)rng.NextDouble() * S;
            float cy = (float)rng.NextDouble() * S;
            // denser centre, ragged edge: reject far corners often
            float dc = new Vector2(cx - S / 2f, cy - S / 2f).Length() / (S / 2f);
            if (dc > 0.72f && rng.NextDouble() < (dc - 0.72f) * 2.4f) continue;
            float rx = 4f + (float)rng.NextDouble() * 6f;
            float ry = 2f + (float)rng.NextDouble() * 3f;
            float ang = (float)rng.NextDouble() * Mathf.Tau;
            float cos = Mathf.Cos(ang), sin = Mathf.Sin(ang);
            float g = 0.19f + (float)rng.NextDouble() * 0.24f;
            var col = new Color(g * 0.42f, g, g * 0.36f, 1f);
            int x0 = Math.Max(0, (int)(cx - rx - 2)), x1 = Math.Min(S - 1, (int)(cx + rx + 2));
            int y0 = Math.Max(0, (int)(cy - rx - 2)), y1 = Math.Min(S - 1, (int)(cy + rx + 2));
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float dx = x - cx, dy = y - cy;
                    float lx = dx * cos + dy * sin, ly = -dx * sin + dy * cos;
                    if (lx * lx / (rx * rx) + ly * ly / (ry * ry) <= 1f)
                        img.SetPixel(x, y, col);
                }
        }
        img.GenerateMipmaps();
        _leafCardTex = ImageTexture.CreateFromImage(img);
        return _leafCardTex;
    }

    // Centred crossed quads (3 planes) for leaf cards.
    static ArrayMesh LeafCardMesh(float w, float h)
    {
        var verts = new List<Vector3>(); var normals = new List<Vector3>();
        var uvs = new List<Vector2>(); var idx = new List<int>();
        for (int q = 0; q < 3; q++)
        {
            float a = q * Mathf.Pi / 3f;
            var side = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * (w / 2f);
            var up = Vector3.Up * (h / 2f);
            int b = verts.Count;
            verts.Add(-side - up); verts.Add(side - up);
            verts.Add(side + up); verts.Add(-side + up);
            for (int k = 0; k < 4; k++) normals.Add(Vector3.Up);
            uvs.AddRange(new[] { new Vector2(0, 0), new Vector2(1, 0),
                                 new Vector2(1, 1), new Vector2(0, 1) });
            idx.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = idx.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    ShaderMaterial LeafCardMat(Color baseCol, Color tipCol)
    {
        var m = LeafMat(baseCol, tipCol, WindStrength);
        m.SetShaderParameter("leaf_cards", 1f);
        m.SetShaderParameter("leaf_texture", LeafCardTexture());
        return m;
    }

    int LeafCardsPerTree => _quality switch
        { "Low" => 4, "High" => 18, _ => 10 };

    string PickSpecies(Random rng)
    {
        float total = Species.Values.Sum(s => s.Weight);
        float roll = (float)rng.NextDouble() * total;
        foreach (var kv in Species)
        {
            roll -= kv.Value.Weight;
            if (roll <= 0) return kv.Key;
        }
        return "RainTree";
    }

    // Build species trees at positions (pos = ground point). Detailed
    // parts inside LOD distance, crossed-quad billboards beyond it.
    void BuildTreeScatter(Node3D holder, List<(Vector3 Pos, float Scale)> trees,
        Random rng, Aabb aabb)
    {
        if (trees.Count == 0) return;
        var bySpecies = new Dictionary<string, List<(Vector3, float, float)>>();
        foreach (var t in trees)
        {
            string sp = PickSpecies(rng);
            if (!bySpecies.TryGetValue(sp, out var list))
                bySpecies[sp] = list = new();
            list.Add((t.Pos, t.Scale, (float)rng.NextDouble() * Mathf.Tau));
        }
        float lod = TreeLodDistance;
        foreach (var (spName, list) in bySpecies)
        {
            var sp = Species[spName];
            var leafMat = LeafMat(sp.Leaf, sp.LeafTip, WindStrength);
            var barkMat = new StandardMaterial3D
                { AlbedoColor = sp.Bark, Roughness = 1f };

            // Trunks (slight lean for palms).
            var trunkMesh = new CylinderMesh
            {
                TopRadius = sp.TrunkR * 0.55f, BottomRadius = sp.TrunkR,
                Height = sp.TrunkH, RadialSegments = 8,
            };
            AddMultiMesh(holder, trunkMesh, barkMat, aabb, list.Select(t =>
            {
                float lean = sp.Fronds > 0 ? 0.06f : 0.015f;
                var basis = Basis.FromEuler(new Vector3(
                    lean * Mathf.Sin(t.Item3), t.Item3, lean * Mathf.Cos(t.Item3)))
                    .Scaled(Vector3.One * t.Item2);
                return (new Transform3D(basis,
                    t.Item1 + Vector3.Up * sp.TrunkH * 0.5f * t.Item2), (Color?)null);
            }).ToList(), lodEnd: lod);

            // Branches from trunk top into the canopy.
            if (sp.Branches > 0)
            {
                var branchMesh = new CylinderMesh
                {
                    TopRadius = 0.05f, BottomRadius = 0.13f,
                    Height = 2.2f, RadialSegments = 6,
                };
                var branchXf = new List<(Transform3D, Color?)>();
                foreach (var t in list)
                    for (int b = 0; b < sp.Branches; b++)
                    {
                        float ang = t.Item3 + b * Mathf.Tau / sp.Branches
                            + (float)rng.NextDouble() * 0.5f;
                        float tilt = 0.7f + (float)rng.NextDouble() * 0.45f;
                        var dir = new Vector3(Mathf.Cos(ang) * Mathf.Sin(tilt),
                            Mathf.Cos(tilt), Mathf.Sin(ang) * Mathf.Sin(tilt));
                        var basis = Basis.LookingAt(dir, Vector3.Up)
                            * Basis.FromEuler(new Vector3(Mathf.Pi / 2f, 0, 0));
                        basis = basis.Scaled(Vector3.One * t.Item2);
                        var origin = t.Item1 + Vector3.Up * sp.TrunkH * 0.92f * t.Item2
                            + dir * 1.0f * t.Item2;
                        branchXf.Add((new Transform3D(basis, origin), null));
                    }
                AddMultiMesh(holder, branchMesh, barkMat, aabb, branchXf, lodEnd: lod);
            }

            // Leaf clusters: irregular flattened blobs around canopy shell.
            if (sp.Clusters > 0)
            {
                var blob = BlobMesh(spName, 1.0f, sp.Flatten, spName.GetHashCode());
                var clusterXf = new List<(Transform3D, Color?)>();
                foreach (var t in list)
                {
                    var centre = t.Item1 + Vector3.Up * sp.CanopyY * t.Item2;
                    for (int c = 0; c < sp.Clusters; c++)
                    {
                        float ang = (float)rng.NextDouble() * Mathf.Tau;
                        float rad = c == 0 ? 0f
                            : sp.CanopyR * (0.45f + (float)rng.NextDouble() * 0.55f);
                        var off = new Vector3(Mathf.Cos(ang) * rad,
                            ((float)rng.NextDouble() - 0.55f) * 1.5f,
                            Mathf.Sin(ang) * rad) * t.Item2;
                        float cs = (0.75f + (float)rng.NextDouble() * 0.6f)
                            * t.Item2 * (sp.CanopyR / 3f);
                        var basis = Basis.FromEuler(new Vector3(0,
                            (float)rng.NextDouble() * Mathf.Tau, 0))
                            .Scaled(new Vector3(cs, cs * (0.8f + (float)rng.NextDouble() * 0.4f), cs));
                        float hue = 0.85f + (float)rng.NextDouble() * 0.35f;
                        var leaf = new Color(sp.Leaf.R * hue,
                            sp.Leaf.G * (0.9f + hue * 0.15f), sp.Leaf.B * hue);
                        clusterXf.Add((new Transform3D(basis, centre + off), leaf));
                    }
                }
                AddMultiMesh(holder, blob, leafMat, aabb, clusterXf, lodEnd: lod);

                // Alpha-scissor leaf cards on the canopy shell:
                // ragged leaf silhouette over the blob core.
                var cardXf = new List<(Transform3D, Color?)>();
                int cards = LeafCardsPerTree;
                foreach (var t in list)
                {
                    var centre = t.Item1 + Vector3.Up * sp.CanopyY * t.Item2;
                    for (int c = 0; c < cards; c++)
                    {
                        float ang = (float)rng.NextDouble() * Mathf.Tau;
                        float rad = sp.CanopyR
                            * (0.55f + (float)rng.NextDouble() * 0.6f);
                        var off = new Vector3(Mathf.Cos(ang) * rad,
                            ((float)rng.NextDouble() - 0.5f) * 1.9f,
                            Mathf.Sin(ang) * rad) * t.Item2;
                        float cs = (1.35f + (float)rng.NextDouble() * 1.1f)
                            * t.Item2;
                        var basis = Basis.FromEuler(new Vector3(
                            ((float)rng.NextDouble() - 0.5f) * 0.9f,
                            (float)rng.NextDouble() * Mathf.Tau,
                            ((float)rng.NextDouble() - 0.5f) * 0.9f))
                            .Scaled(Vector3.One * cs);
                        float hue = 0.85f + (float)rng.NextDouble() * 0.35f;
                        cardXf.Add((new Transform3D(basis, centre + off),
                            new Color(sp.Leaf.R * hue,
                                sp.Leaf.G * (0.9f + hue * 0.15f),
                                sp.Leaf.B * hue)));
                    }
                }
                AddMultiMesh(holder, LeafCardMesh(1.7f, 1.25f),
                    LeafCardMat(sp.Leaf, sp.LeafTip), aabb, cardXf,
                    lodEnd: lod, nodeName: "LeafCards");
            }

            // Palm / coconut fronds + nut cluster.
            if (sp.Fronds > 0)
            {
                var frond = FrondMesh(sp.CanopyR * 1.25f, 0.42f);
                var frondXf = new List<(Transform3D, Color?)>();
                foreach (var t in list)
                {
                    var top = t.Item1 + Vector3.Up * (sp.CanopyY - 0.25f) * t.Item2;
                    for (int f = 0; f < sp.Fronds; f++)
                    {
                        float ang = t.Item3 + f * Mathf.Tau / sp.Fronds
                            + (float)rng.NextDouble() * 0.3f;
                        float pitch = -0.15f + (float)rng.NextDouble() * 0.4f;
                        var basis = Basis.FromEuler(new Vector3(0, -ang, pitch))
                            .Scaled(Vector3.One * t.Item2);
                        float hue = 0.85f + (float)rng.NextDouble() * 0.3f;
                        frondXf.Add((new Transform3D(basis, top),
                            new Color(sp.Leaf.R * hue, sp.Leaf.G * hue, sp.Leaf.B * hue)));
                    }
                }
                AddMultiMesh(holder, frond, leafMat, aabb, frondXf, lodEnd: lod);
                var nutMesh = new SphereMesh
                    { Radius = 0.34f, Height = 0.68f, RadialSegments = 8, Rings = 6 };
                AddMultiMesh(holder, nutMesh,
                    new StandardMaterial3D
                        { AlbedoColor = new Color(0.35f, 0.32f, 0.16f), Roughness = 0.9f },
                    aabb, list.Select(t => (new Transform3D(
                        Basis.FromScale(Vector3.One * t.Item2),
                        t.Item1 + Vector3.Up * (sp.CanopyY - 0.55f) * t.Item2),
                        (Color?)null)).ToList(), lodEnd: lod);
            }

            // Far LOD: crossed billboard quads, visible only beyond LOD.
            var billboard = CrossQuadMesh(sp.CanopyR * 2f, sp.CanopyY + sp.CanopyR * 0.5f);
            AddMultiMesh(holder, billboard, leafMat, aabb, list.Select(t =>
            {
                var basis = Basis.FromEuler(new Vector3(0, t.Item3, 0))
                    .Scaled(Vector3.One * t.Item2);
                return (new Transform3D(basis, t.Item1),
                    (Color?)new Color(sp.Leaf.R, sp.Leaf.G, sp.Leaf.B));
            }).ToList(), lodBegin: lod);
        }
    }

    void AddMultiMesh(Node3D holder, Mesh mesh, Material mat, Aabb aabb,
        List<(Transform3D Xf, Color? Col)> instances,
        float lodBegin = 0f, float lodEnd = 0f, string nodeName = "")
    {
        if (instances.Count == 0) return;
        bool useColors = instances.Any(i => i.Col.HasValue);
        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = useColors,
            Mesh = mesh,
            InstanceCount = instances.Count,
        };
        for (int i = 0; i < instances.Count; i++)
        {
            mm.SetInstanceTransform(i, instances[i].Xf);
            if (useColors) mm.SetInstanceColor(i, instances[i].Col ?? Colors.White);
        }
        var mmi = new MultiMeshInstance3D
        {
            Name = nodeName == "" ? "MultiMesh" : nodeName,
            Multimesh = mm,
            MaterialOverride = mat,
            CustomAabb = aabb,
            CastShadow = _quality == "Low"
                ? GeometryInstance3D.ShadowCastingSetting.Off
                : GeometryInstance3D.ShadowCastingSetting.On,
        };
        if (lodBegin > 0f)
        {
            mmi.VisibilityRangeBegin = lodBegin;
            mmi.VisibilityRangeBeginMargin = 25f;
        }
        if (lodEnd > 0f)
        {
            mmi.VisibilityRangeEnd = lodEnd;
            mmi.VisibilityRangeEndMargin = 25f;
        }
        holder.AddChild(mmi);
    }

    // Grass / weed tufts: crossed quads with leaf shader, quality-capped.
    void BuildGrassScatter(Node3D holder, List<Vector3> positions, Random rng,
        Aabb aabb)
    {
        if (positions.Count == 0) return;
        var tuft = CrossQuadMesh(0.85f, 0.55f);
        var mat = LeafMat(new Color(0.15f, 0.24f, 0.12f),
            new Color(0.28f, 0.36f, 0.19f), WindStrength * 1.6f);
        var xf = positions.Select(p =>
        {
            float s = 0.7f + (float)rng.NextDouble() * 0.9f;
            float hue = 0.8f + (float)rng.NextDouble() * 0.45f;
            var basis = Basis.FromEuler(new Vector3(0,
                (float)rng.NextDouble() * Mathf.Tau, 0))
                .Scaled(new Vector3(s, s * (0.8f + (float)rng.NextDouble() * 0.6f), s));
            return (new Transform3D(basis, p),
                (Color?)new Color(0.16f * hue, 0.28f * hue, 0.12f * hue));
        }).ToList();
        AddMultiMesh(holder, tuft, mat, aabb, xf,
            lodEnd: _quality == "Low" ? 90f : _quality == "High" ? 240f : 150f);
    }

    // Anti-cartoon ground cover: shrubs + rocks near roads (MultiMesh,
    // quality-capped by caller). Breaks the clean lawn read.
    void BuildGroundCover(Node3D holder, List<Vector3> positions,
        Random rng, Aabb aabb)
    {
        if (positions.Count == 0) return;
        var shrubs = new List<(Transform3D, Color?)>();
        var rocks = new List<(Transform3D, Color?)>();
        foreach (var p in positions)
        {
            float s = 0.5f + (float)rng.NextDouble() * 0.9f;
            var basis = Basis.FromEuler(new Vector3(0,
                (float)rng.NextDouble() * Mathf.Tau, 0))
                .Scaled(new Vector3(s, s * 0.62f, s));
            if (rng.NextDouble() < 0.72)
            {
                float hue = 0.75f + (float)rng.NextDouble() * 0.5f;
                shrubs.Add((new Transform3D(basis, p + Vector3.Up * 0.32f * s),
                    new Color(0.11f * hue, 0.2f * hue, 0.09f * hue)));
            }
            else
            {
                float g = 0.3f + (float)rng.NextDouble() * 0.18f;
                rocks.Add((new Transform3D(basis, p + Vector3.Up * 0.14f * s),
                    new Color(g, g * 0.96f, g * 0.9f)));
            }
        }
        float lod = _quality == "Low" ? 110f : _quality == "High" ? 300f : 190f;
        AddMultiMesh(holder, BlobMesh("shrub", 0.85f, 0.62f, 777),
            LeafMat(new Color(0.11f, 0.2f, 0.09f),
                new Color(0.22f, 0.32f, 0.14f), WindStrength),
            aabb, shrubs, lodEnd: lod);
        AddMultiMesh(holder, BlobMesh("rock", 0.55f, 0.55f, 4242),
            new StandardMaterial3D { Roughness = 0.97f,
                VertexColorUseAsAlbedo = true, AlbedoColor = Colors.White },
            aabb, rocks, lodEnd: lod);
    }

    // Deterministic value-noise cluster field: trees/shrubs gather in
    // groves with natural gaps instead of uniform random spread.
    static float ClusterNoise(float x, float z)
    {
        static float Hash(int ix, int iz)
        {
            int h = ix * 374761393 + iz * 668265263;
            h = (h ^ (h >> 13)) * 1274126177;
            return ((h ^ (h >> 16)) & 0xffff) / 65535f;
        }
        float gx = x * 0.016f, gz = z * 0.016f;
        int ix = Mathf.FloorToInt(gx), iz = Mathf.FloorToInt(gz);
        float fx = gx - ix, fz = gz - iz;
        fx = fx * fx * (3 - 2 * fx); fz = fz * fz * (3 - 2 * fz);
        float a = Hash(ix, iz), b = Hash(ix + 1, iz);
        float c = Hash(ix, iz + 1), d = Hash(ix + 1, iz + 1);
        return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fz);
    }
}
