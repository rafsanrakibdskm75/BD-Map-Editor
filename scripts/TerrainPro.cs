using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

// v2.17.0 Phase 4 - Terrain Pro (v2.17.0):
// heightfield terrain item (click-place, select/move/rotate/scale/delete,
// hierarchy/layers/groups like every other item), chunked mesh (4x4 chunks,
// sector-streaming visibility + VisibilityRangeEnd renderer cull - chunks
// are the streaming unit, no geometry decimation LOD), sculpt brushes
// Raise/Lower/Smooth/Flatten, paint layers grass/soil/mud/sand/dirt
// (per-vertex weights, shader grain on top), hole/restore brush (cells
// skipped in the index buffer), heightmap PNG import/export, flatten
// terrain along a road spline, bridge-end embankment. DTO stores heights
// (float32) + paint (5 bytes/vertex) + holes (bitset) as gzip+base64;
// old .bdmap files without Terrains load unchanged.
public partial class Main
{
    public static readonly string[] TerrainPaintLayers =
        { "Grass", "Soil", "Mud", "Sand", "Dirt" };
    static readonly Color[] TerrainLayerColors =
    {
        new(0.23f, 0.36f, 0.16f), // grass
        new(0.36f, 0.27f, 0.18f), // soil
        new(0.24f, 0.19f, 0.13f), // mud
        new(0.78f, 0.68f, 0.45f), // sand
        new(0.50f, 0.40f, 0.27f), // dirt
    };
    public static readonly string[] TerrainBrushModes =
        { "Raise", "Lower", "Smooth", "Flatten", "Paint", "Hole", "Restore", "Move" };

    public class TerrainData
    {
        public string Name = "Terrain_01";
        public Vector3 Center;
        public float SizeX = 120f, SizeZ = 120f;
        public int ResX = 65, ResZ = 65;      // vertices per side
        public float RotationY;
        public float[] Heights;               // ResX*ResZ, row-major (z rows)
        public byte[] Paint;                  // 5 weights per vertex, layer-major
        public bool[] Holes;                  // (ResX-1)*(ResZ-1) cells
        public bool Hidden, Locked;
        public string Layer = "Default", GroupId = "";
        public Node3D Node;
        public readonly List<MeshInstance3D> ChunkNodes = new();
        public readonly List<Vector3> ChunkCenters = new(); // world, for streaming

        public int VertCount => ResX * ResZ;
        public float CellX => SizeX / Math.Max(1, ResX - 1);
        public float CellZ => SizeZ / Math.Max(1, ResZ - 1);

        public void EnsureArrays()
        {
            ResX = Math.Clamp(ResX, 5, 513);
            ResZ = Math.Clamp(ResZ, 5, 513);
            if (Heights == null || Heights.Length != VertCount)
            {
                var h = new float[VertCount];
                if (Heights != null)
                    Array.Copy(Heights, h, Math.Min(Heights.Length, h.Length));
                Heights = h;
            }
            if (Paint == null || Paint.Length != VertCount * 5)
            {
                var p = new byte[VertCount * 5];
                for (int i = 0; i < VertCount; i++) p[i] = 255; // grass
                if (Paint != null)
                    Array.Copy(Paint, p, Math.Min(Paint.Length, p.Length));
                Paint = p;
            }
            int cells = (ResX - 1) * (ResZ - 1);
            if (Holes == null || Holes.Length != cells)
            {
                var ho = new bool[cells];
                if (Holes != null)
                    Array.Copy(Holes, ho, Math.Min(Holes.Length, ho.Length));
                Holes = ho;
            }
        }

        public Vector3 LocalVertex(int gx, int gz) => new(
            -SizeX / 2f + gx * CellX, Heights[gz * ResX + gx],
            -SizeZ / 2f + gz * CellZ);

        public Vector3 LocalToWorld(Vector3 local) =>
            Center + Basis.FromEuler(new Vector3(0, Mathf.DegToRad(RotationY), 0)) * local;

        public Vector3 WorldToLocal(Vector3 world) =>
            Basis.FromEuler(new Vector3(0, -Mathf.DegToRad(RotationY), 0)) * (world - Center);

        public bool ContainsWorld(Vector3 world, float pad = 0f)
        {
            var l = WorldToLocal(world);
            return Mathf.Abs(l.X) <= SizeX / 2f + pad
                && Mathf.Abs(l.Z) <= SizeZ / 2f + pad;
        }

        // Bilinear height at local XZ (clamped to the grid).
        public float HeightAtLocal(float lx, float lz)
        {
            float fx = Mathf.Clamp((lx + SizeX / 2f) / CellX, 0f, ResX - 1.001f);
            float fz = Mathf.Clamp((lz + SizeZ / 2f) / CellZ, 0f, ResZ - 1.001f);
            int x0 = (int)fx, z0 = (int)fz;
            float tx = fx - x0, tz = fz - z0;
            float H(int x, int z) => Heights[Math.Clamp(z, 0, ResZ - 1) * ResX
                                             + Math.Clamp(x, 0, ResX - 1)];
            return Mathf.Lerp(
                Mathf.Lerp(H(x0, z0), H(x0 + 1, z0), tx),
                Mathf.Lerp(H(x0, z0 + 1), H(x0 + 1, z0 + 1), tx), tz);
        }

        public float HeightAtWorld(Vector3 world)
        {
            var l = WorldToLocal(world);
            return Center.Y + HeightAtLocal(l.X, l.Z);
        }

        public TerrainData CloneData(Vector3 offset)
        {
            EnsureArrays();
            return new TerrainData
            {
                Name = Name + "_copy", Center = Center + offset,
                SizeX = SizeX, SizeZ = SizeZ, ResX = ResX, ResZ = ResZ,
                RotationY = RotationY,
                Heights = (float[])Heights.Clone(),
                Paint = (byte[])Paint.Clone(),
                Holes = (bool[])Holes.Clone(),
                Layer = Layer,
            };
        }
    }

    readonly List<TerrainData> _terrains = new();
    TerrainData _currentTerrain;
    Node3D _terrainsRoot;
    MeshInstance3D _brushRing;
    string _brushMode = "Raise";
    int _brushPaintLayer;              // 0 grass .. 4 dirt
    float _brushRadius = 14f, _brushStrength = 1.2f;
    bool _brushDragging;
    Vector2 _brushLastMouse;
    Vector3 _brushLastWorld;
    float _brushFlattenTarget;
    bool _brushHasHover;
    Vector3 _brushHoverWorld;

    // ------------------------------------------------------------ lifecycle
    void InitTerrainPro(Control root)
    {
        _terrainsRoot = new Node3D { Name = "Terrains" };
        AddChild(_terrainsRoot);
        _brushRing = new MeshInstance3D
        {
            Name = "TerrainBrushRing",
            Visible = false,
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoColor = new Color(0.15f, 0.95f, 0.8f),
                NoDepthTest = true,
                VertexColorUseAsAlbedo = false,
            },
            CustomAabb = new Aabb(-600, -200, -600, 1200, 400, 1200),
        };
        AddChild(_brushRing);
        BuildTerrainPanel(root);
    }

    TerrainData AddTerrain(Vector3 center, float sizeX = 120f, float sizeZ = 120f,
        int resX = 65, int resZ = 65, string name = null)
    {
        var t = new TerrainData
        {
            Name = name ?? $"Terrain_{_terrains.Count + 1:00}",
            Center = center,
            SizeX = Mathf.Clamp(sizeX, 10f, 4000f),
            SizeZ = Mathf.Clamp(sizeZ, 10f, 4000f),
            ResX = Math.Clamp(resX, 5, 513),
            ResZ = Math.Clamp(resZ, 5, 513),
        };
        t.EnsureArrays();
        _terrains.Add(t);
        _currentTerrain = t;
        RebuildTerrain(t);
        UpdateStreaming(true);
        MarkDirty(); MarkHierarchyDirty();
        RefreshTerrainPanel();
        return t;
    }

    void RebuildTerrains()
    {
        foreach (var t in _terrains) RebuildTerrain(t);
    }

    // Chunked mesh: 4x4 chunks sharing border vertices. Hole cells are
    // skipped in the index buffer (real cutout, see-through to ground).
    void RebuildTerrain(TerrainData t)
    {
        t.EnsureArrays();
        if (_terrainsRoot == null) return;
        if (t.Node != null && IsInstanceValid(t.Node))
        {
            _terrainsRoot.RemoveChild(t.Node);
            t.Node.Free();
        }
        t.ChunkNodes.Clear();
        t.ChunkCenters.Clear();
        var holder = new Node3D
        {
            Name = t.Name,
            Position = t.Center,
            RotationDegrees = new Vector3(0, t.RotationY, 0),
        };
        t.Node = holder;
        var mat = new ShaderMaterial
        {
            Shader = GD.Load<Shader>("res://shaders/terrain_paint.gdshader"),
        };
        const int chunks = 4;
        int segX = t.ResX - 1, segZ = t.ResZ - 1;
        for (int cz = 0; cz < chunks; cz++)
        for (int cx = 0; cx < chunks; cx++)
        {
            int gx0 = cx * segX / chunks, gx1 = (cx + 1) * segX / chunks;
            int gz0 = cz * segZ / chunks, gz1 = (cz + 1) * segZ / chunks;
            if (gx1 <= gx0 || gz1 <= gz0) continue;
            int w = gx1 - gx0 + 1, d = gz1 - gz0 + 1;
            var verts = new Vector3[w * d];
            var normals = new Vector3[w * d];
            var colors = new Color[w * d];
            var uvs = new Vector2[w * d];
            float minY = float.MaxValue, maxY = float.MinValue;
            for (int gz = gz0; gz <= gz1; gz++)
            for (int gx = gx0; gx <= gx1; gx++)
            {
                int vi = (gz - gz0) * w + (gx - gx0);
                var v = t.LocalVertex(gx, gz);
                verts[vi] = v;
                minY = Math.Min(minY, v.Y); maxY = Math.Max(maxY, v.Y);
                float hl = t.Heights[gz * t.ResX + Math.Max(0, gx - 1)];
                float hr = t.Heights[gz * t.ResX + Math.Min(t.ResX - 1, gx + 1)];
                float hd = t.Heights[Math.Max(0, gz - 1) * t.ResX + gx];
                float hu = t.Heights[Math.Min(t.ResZ - 1, gz + 1) * t.ResX + gx];
                normals[vi] = new Vector3(
                    -(hr - hl) / (2f * t.CellX), 1f,
                    -(hu - hd) / (2f * t.CellZ)).Normalized();
                int idx = gz * t.ResX + gx;
                float sum = 0f;
                for (int l = 0; l < 5; l++) sum += t.Paint[l * t.VertCount + idx];
                var col = TerrainLayerColors[0];
                if (sum > 0.5f)
                {
                    col = Colors.Black;
                    for (int l = 0; l < 5; l++)
                        col += TerrainLayerColors[l]
                               * (t.Paint[l * t.VertCount + idx] / sum);
                }
                colors[vi] = col;
                uvs[vi] = new Vector2(gx / (float)segX, gz / (float)segZ);
            }
            var indices = new List<int>();
            for (int gz = gz0; gz < gz1; gz++)
            for (int gx = gx0; gx < gx1; gx++)
            {
                if (t.Holes[gz * segX + gx]) continue; // cutout cell
                int a = (gz - gz0) * w + (gx - gx0);
                indices.AddRange(new[] { a, a + 1, a + w, a + 1, a + w + 1, a + w });
            }
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = verts;
            arrays[(int)Mesh.ArrayType.Normal] = normals;
            arrays[(int)Mesh.ArrayType.Color] = colors;
            arrays[(int)Mesh.ArrayType.TexUV] = uvs;
            arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
            var mesh = new ArrayMesh();
            if (indices.Count >= 3)
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            var chunkCenterLocal = new Vector3(
                -t.SizeX / 2f + (gx0 + gx1) / 2f * t.CellX, 0,
                -t.SizeZ / 2f + (gz0 + gz1) / 2f * t.CellZ);
            float chunkDiag = Mathf.Sqrt(
                Mathf.Pow((gx1 - gx0) * t.CellX, 2) +
                Mathf.Pow((gz1 - gz0) * t.CellZ, 2)) / 2f;
            var mi = new MeshInstance3D
            {
                Name = $"TerrainChunk_{cx}_{cz}",
                Mesh = mesh,
                MaterialOverride = mat,
                CustomAabb = new Aabb(
                    new Vector3(-t.SizeX / 2f + gx0 * t.CellX, minY - 1f,
                        -t.SizeZ / 2f + gz0 * t.CellZ),
                    new Vector3((gx1 - gx0) * t.CellX,
                        Math.Max(2f, maxY - minY + 2f), (gz1 - gz0) * t.CellZ)),
                // Renderer-side cull in addition to streaming visibility:
                // chunk hidden by GPU distance check beyond stream radius.
                VisibilityRangeEnd = StreamingRadius > 0
                    ? StreamingRadius + chunkDiag + 50f : 0f,
                VisibilityRangeEndMargin = 20f,
                // Self-shadow acne blackens the whole heightfield with
                // the editor sun/shadow settings; terrain still RECEIVES
                // shadows from buildings/trees.
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            holder.AddChild(mi);
            t.ChunkNodes.Add(mi);
            t.ChunkCenters.Add(t.LocalToWorld(chunkCenterLocal));
        }
        // Center marker (editor only, stripped on export).
        holder.AddChild(new MeshInstance3D
        {
            Name = "CenterMarker",
            Mesh = new SphereMesh { Radius = 0.8f, Height = 1.6f },
            Position = new Vector3(0, t.HeightAtLocal(0, 0) + 1f, 0),
            Visible = _viewMode != "Realistic",
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoColor = new Color(0.15f, 0.95f, 0.8f),
                NoDepthTest = true,
            },
        });
        holder.Visible = ItemEditorVisible(SelTerrain(t));
        _terrainsRoot.AddChild(holder);
    }

    // ------------------------------------------------------------ brushes
    static float BrushFalloff(float dist, float radius)
    {
        if (dist >= radius) return 0f;
        float f = 1f - dist / radius;
        return f * f * (3f - 2f * f); // smoothstep edge
    }

    // Apply one brush dab at a world point. Returns vertices/cells changed.
    // No undo push here: callers push ONE snapshot per stroke / MCP call.
    int ApplyTerrainBrush(TerrainData t, Vector3 worldCenter, string mode,
        float radius, float strength, int paintLayer = 0,
        float flattenTarget = float.NaN)
    {
        t.EnsureArrays();
        mode = TerrainBrushModes.FirstOrDefault(m =>
            string.Equals(m, mode, StringComparison.OrdinalIgnoreCase)) ?? "Raise";
        var local = t.WorldToLocal(worldCenter);
        radius = Mathf.Clamp(radius, 0.5f, 2000f);
        int changed = 0;
        if (mode is "Hole" or "Restore")
        {
            int segX = t.ResX - 1, segZ = t.ResZ - 1;
            for (int gz = 0; gz < segZ; gz++)
            for (int gx = 0; gx < segX; gx++)
            {
                var c = new Vector2(-t.SizeX / 2f + (gx + 0.5f) * t.CellX,
                                    -t.SizeZ / 2f + (gz + 0.5f) * t.CellZ);
                if (c.DistanceTo(new Vector2(local.X, local.Z)) > radius * 0.92f)
                    continue;
                bool want = mode == "Hole";
                if (t.Holes[gz * segX + gx] != want)
                {
                    t.Holes[gz * segX + gx] = want;
                    changed++;
                }
            }
            return changed;
        }
        float[] src = mode == "Smooth" ? (float[])t.Heights.Clone() : null;
        float target = float.IsNaN(flattenTarget)
            ? t.HeightAtLocal(local.X, local.Z) : flattenTarget;
        int gxMin = Math.Max(0, Mathf.FloorToInt(
            (local.X - radius + t.SizeX / 2f) / t.CellX));
        int gxMax = Math.Min(t.ResX - 1, Mathf.CeilToInt(
            (local.X + radius + t.SizeX / 2f) / t.CellX));
        int gzMin = Math.Max(0, Mathf.FloorToInt(
            (local.Z - radius + t.SizeZ / 2f) / t.CellZ));
        int gzMax = Math.Min(t.ResZ - 1, Mathf.CeilToInt(
            (local.Z + radius + t.SizeZ / 2f) / t.CellZ));
        for (int gz = gzMin; gz <= gzMax; gz++)
        for (int gx = gxMin; gx <= gxMax; gx++)
        {
            var v = t.LocalVertex(gx, gz);
            float dist = new Vector2(v.X - local.X, v.Z - local.Z).Length();
            float w = BrushFalloff(dist, radius);
            if (w <= 0f) continue;
            int idx = gz * t.ResX + gx;
            switch (mode)
            {
                case "Raise":
                    t.Heights[idx] = Mathf.Clamp(
                        t.Heights[idx] + strength * w, -60f, 300f);
                    changed++;
                    break;
                case "Lower":
                    t.Heights[idx] = Mathf.Clamp(
                        t.Heights[idx] - strength * w, -60f, 300f);
                    changed++;
                    break;
                case "Flatten":
                {
                    float k = Mathf.Clamp(strength * 0.35f, 0f, 1f) * w;
                    t.Heights[idx] = Mathf.Lerp(t.Heights[idx], target, k);
                    changed++;
                    break;
                }
                case "Smooth":
                {
                    float sum = 0f; int n = 0;
                    for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int x = gx + dx, z = gz + dz;
                        if (x < 0 || z < 0 || x >= t.ResX || z >= t.ResZ) continue;
                        sum += src[z * t.ResX + x]; n++;
                    }
                    float k = Mathf.Clamp(strength * 0.3f, 0f, 1f) * w;
                    t.Heights[idx] = Mathf.Lerp(src[idx], sum / n, k);
                    changed++;
                    break;
                }
                case "Paint":
                {
                    int layer = Math.Clamp(paintLayer, 0, 4);
                    float add = strength * 45f * w;
                    float cur = t.Paint[layer * t.VertCount + idx];
                    float newVal = Mathf.Min(255f, cur + add);
                    float gained = newVal - cur;
                    if (gained <= 0f) break;
                    float otherSum = 0f;
                    for (int l = 0; l < 5; l++)
                        if (l != layer) otherSum += t.Paint[l * t.VertCount + idx];
                    t.Paint[layer * t.VertCount + idx] = (byte)Math.Round(newVal);
                    if (otherSum > 0f)
                        for (int l = 0; l < 5; l++)
                        {
                            if (l == layer) continue;
                            float o = t.Paint[l * t.VertCount + idx];
                            t.Paint[l * t.VertCount + idx] = (byte)Math.Round(
                                Math.Max(0f, o - gained * o / otherSum));
                        }
                    changed++;
                    break;
                }
            }
        }
        return changed;
    }

    TerrainData TerrainAtWorld(Vector3 world)
    {
        TerrainData best = null;
        float bestD = float.MaxValue;
        foreach (var t in _terrains)
        {
            if (t.Hidden || t.Locked || !ItemEditorVisible(SelTerrain(t))) continue;
            if (!t.ContainsWorld(world, _brushRadius * 0.25f)) continue;
            float d = new Vector2(world.X - t.Center.X, world.Z - t.Center.Z).Length();
            if (d < bestD) { bestD = d; best = t; }
        }
        return best;
    }

    // Brush ring following terrain height (48 segment line loop).
    void UpdateBrushRing(Vector2 mouse)
    {
        if (_brushRing == null) return;
        bool show = _itemType == "Terrain" && _brushMode != "Move"
                    && _terrains.Count > 0;
        if (!show) { _brushRing.Visible = false; _brushHasHover = false; return; }
        var gp = GroundPoint(mouse, _currentTerrain?.Center.Y ?? 0f);
        var t = TerrainAtWorld(gp) ?? _currentTerrain;
        if (t == null || !t.ContainsWorld(gp, _brushRadius))
        {
            _brushRing.Visible = false;
            _brushHasHover = false;
            return;
        }
        _brushHasHover = true;
        _brushHoverWorld = gp;
        var im = new ImmediateMesh();
        im.SurfaceBegin(Mesh.PrimitiveType.LineStrip);
        const int seg = 56;
        for (int i = 0; i <= seg; i++)
        {
            float a = i / (float)seg * Mathf.Tau;
            var p = new Vector3(gp.X + Mathf.Cos(a) * _brushRadius, 0,
                                gp.Z + Mathf.Sin(a) * _brushRadius);
            p.Y = t.ContainsWorld(p) ? t.HeightAtWorld(p) + 0.25f
                                     : t.Center.Y + 0.25f;
            im.SurfaceAddVertex(p);
        }
        im.SurfaceEnd();
        _brushRing.Mesh = im;
        _brushRing.Visible = true;
    }

    // Terrain item press: brush stroke / place new / select-move.
    // Returns true when handled (called from OnLeftPress).
    bool TryTerrainPress(Vector2 mouse)
    {
        if (_itemType != "Terrain") return false;
        var gp = GroundPoint(mouse, 0f);
        if (_brushMode == "Move")
        {
            if (TryPickEditable(mouse, "terrain")) return true;
            var hit = TerrainAtWorld(gp);
            if (hit != null)
            {
                _currentTerrain = hit;
                SetMultiSelection(new[] { SelTerrain(hit) }, announce: false);
                RefreshTerrainPanel();
                SetStatus($"{hit.Name} selected - Move tool / gizmo diye drag, Del delete. Brush mode panel theke change koro.");
                return true;
            }
            // Empty ground in Terrain mode = click-place new terrain.
            PushUndo();
            var placed = AddTerrain(
                new Vector3(Mathf.Snapped(gp.X, _gridSnap), 0,
                            Mathf.Snapped(gp.Z, _gridSnap)),
                _terrainNewSize, _terrainNewSize, _terrainNewRes, _terrainNewRes);
            SetStatus($"{placed.Name} placed ({placed.SizeX:0}m). Brush mode panel theke change kore sculpt/paint koro.");
            return true;
        }
        var t = TerrainAtWorld(gp);
        if (t == null)
        {
            // Click empty ground in Terrain mode = place new terrain.
            PushUndo();
            var pos = new Vector3(Mathf.Snapped(gp.X, _gridSnap), 0,
                                  Mathf.Snapped(gp.Z, _gridSnap));
            var nt = AddTerrain(pos, _terrainNewSize, _terrainNewSize,
                _terrainNewRes, _terrainNewRes);
            SetStatus($"{nt.Name} placed ({nt.SizeX:0}m, {nt.ResX}x{nt.ResZ} grid). Brush drag kore sculpt/paint koro, Move mode = drag terrain.");
            return true;
        }
        _currentTerrain = t;
        RefreshTerrainPanel();
        // One undo snapshot per stroke.
        PushUndo();
        _brushDragging = true;
        _brushLastMouse = mouse;
        _brushLastWorld = gp;
        _brushFlattenTarget = t.HeightAtWorld(gp) - t.Center.Y;
        ApplyTerrainBrush(t, gp, _brushMode, _brushRadius, _brushStrength,
            _brushPaintLayer, _brushFlattenTarget);
        RebuildTerrain(t);
        UpdateStreaming(true);
        MarkDirty();
        SetStatus($"{t.Name}: {_brushMode} brush (radius {_brushRadius:0}m) - drag sculpt, Esc cancel stroke.");
        return true;
    }

    bool DragTerrainBrushMotion(Vector2 mouse)
    {
        if (!_brushDragging || _currentTerrain == null) return false;
        var t = _currentTerrain;
        var gp = GroundPoint(mouse, t.Center.Y);
        float moved = new Vector2(gp.X - _brushLastWorld.X,
                                  gp.Z - _brushLastWorld.Z).Length();
        float step = Math.Max(1f, _brushRadius * 0.3f);
        if (moved >= step)
        {
            // Dab along the path so fast drags stay continuous.
            int dabs = Math.Clamp((int)(moved / step), 1, 12);
            for (int i = 1; i <= dabs; i++)
            {
                var p = _brushLastWorld.Lerp(gp, i / (float)dabs);
                ApplyTerrainBrush(t, p, _brushMode, _brushRadius,
                    _brushStrength * 0.55f, _brushPaintLayer,
                    _brushFlattenTarget);
            }
            _brushLastWorld = gp;
            RebuildTerrain(t);
            MarkDirty();
        }
        _brushLastMouse = mouse;
        UpdateBrushRing(mouse);
        return true;
    }

    // ------------------------------------------------------------ heightmap
    // PNG grayscale -> heights. height = (gray - 0.5) * heightScale, so a
    // mid-grey map is flat 0 and white = +heightScale/2.
    bool ImportHeightmapPng(TerrainData t, string path, float heightScale = 40f)
    {
        var img = Image.LoadFromFile(path);
        if (img == null) { SetStatus("Heightmap load failed: " + path); return false; }
        t.EnsureArrays();
        for (int gz = 0; gz < t.ResZ; gz++)
        for (int gx = 0; gx < t.ResX; gx++)
        {
            int px = Mathf.Clamp((int)(gx / (float)(t.ResX - 1) * (img.GetWidth() - 1)),
                0, img.GetWidth() - 1);
            int py = Mathf.Clamp((int)(gz / (float)(t.ResZ - 1) * (img.GetHeight() - 1)),
                0, img.GetHeight() - 1);
            var c = img.GetPixel(px, py);
            float gray = (c.R + c.G + c.B) / 3f;
            t.Heights[gz * t.ResX + gx] = (gray - 0.5f) * heightScale;
        }
        RebuildTerrain(t);
        UpdateStreaming(true);
        MarkDirty();
        SetStatus($"Heightmap imported into {t.Name}: {Path.GetFileName(path)} " +
                  $"({img.GetWidth()}x{img.GetHeight()} -> {t.ResX}x{t.ResZ}, scale {heightScale:0}m).");
        return true;
    }

    bool ExportHeightmapPng(TerrainData t, string path, float heightScale = 40f)
    {
        t.EnsureArrays();
        var img = Image.CreateEmpty(t.ResX, t.ResZ, false, Image.Format.Rgb8);
        for (int gz = 0; gz < t.ResZ; gz++)
        for (int gx = 0; gx < t.ResX; gx++)
        {
            float g = Mathf.Clamp(
                t.Heights[gz * t.ResX + gx] / heightScale + 0.5f, 0f, 1f);
            img.SetPixel(gx, gz, new Color(g, g, g));
        }
        var err = img.SavePng(path);
        if (err == Error.Ok)
            SetStatus($"Heightmap exported: {path} ({t.ResX}x{t.ResZ} grayscale PNG).");
        else SetStatus("Heightmap export FAILED: " + err);
        return err == Error.Ok;
    }

    // ------------------------------------------------ road blend / bridges
    // Flatten terrain along a road spline: vertices near the road blend
    // toward road height (full inside carriageway+shoulder, falloff out
    // to falloff metres beyond). Returns vertices changed.
    int BlendTerrainToRoad(TerrainData t, RoadData road, float falloff = 14f)
    {
        t.EnsureArrays();
        var pts = SampleSpline(road.Nodes, 24);
        if (pts.Count < 2) return 0;
        float inner = road.Width / 2f + 1.5f;
        int changed = 0;
        for (int gz = 0; gz < t.ResZ; gz++)
        for (int gx = 0; gx < t.ResX; gx++)
        {
            var world = t.LocalToWorld(t.LocalVertex(gx, gz));
            float bestD = float.MaxValue, roadY = 0f;
            for (int i = 1; i < pts.Count; i++)
            {
                var a = pts[i - 1]; var b = pts[i];
                var ab = new Vector2(b.X - a.X, b.Z - a.Z);
                float len2 = ab.LengthSquared();
                float tt = len2 < 0.001f ? 0f : Mathf.Clamp(
                    new Vector2(world.X - a.X, world.Z - a.Z).Dot(ab) / len2, 0f, 1f);
                var q = new Vector2(a.X, a.Z) + ab * tt;
                float d = new Vector2(world.X, world.Z).DistanceTo(q);
                if (d < bestD) { bestD = d; roadY = Mathf.Lerp(a.Y, b.Y, tt); }
            }
            if (bestD > inner + falloff) continue;
            float k = bestD <= inner ? 1f
                : 1f - (bestD - inner) / falloff;
            k = k * k * (3f - 2f * k);
            int idx = gz * t.ResX + gx;
            float targetLocal = roadY - t.Center.Y - 0.05f;
            float before = t.Heights[idx];
            t.Heights[idx] = Mathf.Lerp(before, targetLocal, k);
            if (Mathf.Abs(t.Heights[idx] - before) > 0.001f) changed++;
        }
        RebuildTerrain(t);
        MarkDirty();
        return changed;
    }

    // Embankment: raise terrain under bridge road ENDS (approach ramps)
    // toward deck height so the bridge lands on ground, not air.
    int BridgeEmbankment(TerrainData t, RoadData bridge, float radius = 26f)
    {
        if (bridge.Nodes.Count < 2) return 0;
        t.EnsureArrays();
        int changed = 0;
        foreach (var end in new[] { bridge.Nodes[0], bridge.Nodes[^1] })
        {
            // Target = height of the node one step in from the end
            // (approach deck height), at least end height.
            var innerNode = end == bridge.Nodes[0]
                ? bridge.Nodes[Math.Min(1, bridge.Nodes.Count - 1)]
                : bridge.Nodes[Math.Max(0, bridge.Nodes.Count - 2)];
            float target = Math.Max(end.Y, innerNode.Y * 0.85f);
            for (int gz = 0; gz < t.ResZ; gz++)
            for (int gx = 0; gx < t.ResX; gx++)
            {
                var world = t.LocalToWorld(t.LocalVertex(gx, gz));
                float d = new Vector2(world.X - end.X, world.Z - end.Z).Length();
                float w = BrushFalloff(d, radius);
                if (w <= 0f) continue;
                int idx = gz * t.ResX + gx;
                float targetLocal = target - t.Center.Y;
                float before = t.Heights[idx];
                // Only raise (embankment), never dig.
                float raised = Mathf.Lerp(before, targetLocal, w);
                if (raised > before + 0.001f)
                {
                    t.Heights[idx] = raised;
                    changed++;
                }
            }
        }
        RebuildTerrain(t);
        MarkDirty();
        return changed;
    }

    RoadData NearestRoadTo(Vector3 pos, bool bridgeOnly = false)
    {
        RoadData best = null;
        float bestD = float.MaxValue;
        foreach (var r in _roads)
        {
            if (bridgeOnly && !r.Bridge) continue;
            for (int i = 1; i < r.Nodes.Count; i++)
            {
                float d = DistToSegmentXZ(pos, r.Nodes[i - 1], r.Nodes[i]);
                if (d < bestD) { bestD = d; best = r; }
            }
        }
        return best;
    }

    // ------------------------------------------------------------ DTO codec
    // gzip + base64 so a 129x129 terrain stays a few tens of KB in JSON.
    static string PackBytes(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, true))
            gz.Write(raw, 0, raw.Length);
        return Convert.ToBase64String(ms.ToArray());
    }

    static byte[] UnpackBytes(string b64)
    {
        if (string.IsNullOrEmpty(b64)) return Array.Empty<byte>();
        try
        {
            var raw = Convert.FromBase64String(b64);
            using var ms = new MemoryStream(raw);
            using var gz = new GZipStream(ms, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            gz.CopyTo(outMs);
            return outMs.ToArray();
        }
        catch { return Array.Empty<byte>(); }
    }

    static string PackFloats(float[] values)
    {
        var bytes = new byte[values.Length * 4];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        return PackBytes(bytes);
    }

    static float[] UnpackFloats(string b64, int count)
    {
        var bytes = UnpackBytes(b64);
        var values = new float[count];
        if (bytes.Length >= 4)
            Buffer.BlockCopy(bytes, 0, values, 0,
                Math.Min(bytes.Length, count * 4));
        return values;
    }

    static string PackHoles(bool[] holes)
    {
        var bytes = new byte[(holes.Length + 7) / 8];
        for (int i = 0; i < holes.Length; i++)
            if (holes[i]) bytes[i / 8] |= (byte)(1 << (i % 8));
        return PackBytes(bytes);
    }

    static bool[] UnpackHoles(string b64, int count)
    {
        var bytes = UnpackBytes(b64);
        var holes = new bool[count];
        for (int i = 0; i < count; i++)
            holes[i] = i / 8 < bytes.Length
                       && (bytes[i / 8] & (1 << (i % 8))) != 0;
        return holes;
    }

    TerrainDto TerrainToDto(TerrainData t)
    {
        t.EnsureArrays();
        return new TerrainDto
        {
            Name = t.Name, Center = V(t.Center),
            SizeX = t.SizeX, SizeZ = t.SizeZ,
            ResX = t.ResX, ResZ = t.ResZ, RotationY = t.RotationY,
            HeightsB64 = PackFloats(t.Heights),
            PaintB64 = PackBytes(t.Paint),
            HolesB64 = PackHoles(t.Holes),
            Hidden = t.Hidden, Locked = t.Locked,
            Layer = t.Layer, GroupId = t.GroupId,
        };
    }

    TerrainData TerrainFromDto(TerrainDto d)
    {
        var t = new TerrainData
        {
            Name = d.Name ?? "Terrain",
            Center = V(d.Center),
            SizeX = d.SizeX <= 0 ? 120f : d.SizeX,
            SizeZ = d.SizeZ <= 0 ? 120f : d.SizeZ,
            ResX = d.ResX <= 0 ? 65 : d.ResX,
            ResZ = d.ResZ <= 0 ? 65 : d.ResZ,
            RotationY = d.RotationY,
            Hidden = d.Hidden, Locked = d.Locked,
            Layer = NormLayer(d.Layer), GroupId = d.GroupId ?? "",
        };
        t.EnsureArrays();
        t.Heights = UnpackFloats(d.HeightsB64, t.VertCount);
        var paint = UnpackBytes(d.PaintB64);
        if (paint.Length == t.VertCount * 5) t.Paint = paint;
        t.Holes = UnpackHoles(d.HolesB64, (t.ResX - 1) * (t.ResZ - 1));
        return t;
    }

    // ------------------------------------------------------------ panel UI
    Panel _terrainPanel;
    Label _terrainInfo, _brushRadiusVal, _brushStrengthVal;
    OptionButton _brushModeOpt, _brushLayerOpt;
    SpinBox _terrainNewSizeSpin, _terrainNewResSpin;
    HSlider _brushRadiusSlider, _brushStrengthSlider;
    float _terrainNewSize = 120f;
    int _terrainNewRes = 65;
    FileDialog _heightmapImportDialog, _heightmapExportDialog;

    void BuildTerrainPanel(Control root)
    {
        _terrainPanel = MakePanel(new Rect2(308, 84, 332, 700));
        _terrainPanel.Visible = false;
        root.AddChild(_terrainPanel);
        MakeHeader("TERRAIN PRO - sculpt / paint", new Vector2(14, 10), _terrainPanel);
        MakeButton("Close", new Vector2(262, 8), _terrainPanel,
            () => _terrainPanel.Visible = false);
        _terrainInfo = MakeLabel("No terrain yet - click ground to place.",
            new Vector2(14, 38), _terrainPanel, 12);
        _terrainInfo.Size = new Vector2(304, 34);
        _terrainInfo.AutowrapMode = TextServer.AutowrapMode.WordSmart;

        MakeLabel("Brush mode:", new Vector2(14, 76), _terrainPanel);
        _brushModeOpt = new OptionButton { Position = new Vector2(110, 72), Size = new Vector2(204, 30) };
        foreach (var m in TerrainBrushModes) _brushModeOpt.AddItem(m);
        _brushModeOpt.ItemSelected += i =>
        {
            _brushMode = TerrainBrushModes[i];
            SetStatus(_brushMode == "Move"
                ? "Terrain Move: terrain click = select, drag / gizmo = move, Del = delete."
                : $"Terrain brush: {_brushMode} - terrain-er upor drag koro (ring = brush size).");
        };
        _terrainPanel.AddChild(_brushModeOpt);

        MakeLabel("Paint layer:", new Vector2(14, 112), _terrainPanel);
        _brushLayerOpt = new OptionButton { Position = new Vector2(110, 108), Size = new Vector2(204, 30) };
        foreach (var l in TerrainPaintLayers) _brushLayerOpt.AddItem(l);
        _brushLayerOpt.ItemSelected += i =>
        {
            _brushPaintLayer = (int)i;
            _brushMode = "Paint";
            _brushModeOpt.Selected = Array.IndexOf(TerrainBrushModes, "Paint");
            SetStatus($"Paint layer: {TerrainPaintLayers[(int)i]} - terrain-e drag kore paint koro.");
        };
        _terrainPanel.AddChild(_brushLayerOpt);

        MakeLabel("Radius:", new Vector2(14, 150), _terrainPanel);
        var radiusSlider = _brushRadiusSlider = new HSlider
        {
            MinValue = 2, MaxValue = 80, Step = 1, Value = _brushRadius,
            Position = new Vector2(110, 148), Size = new Vector2(150, 26),
        };
        _brushRadiusVal = MakeLabel($"{_brushRadius:0}m", new Vector2(268, 150), _terrainPanel, 13);
        radiusSlider.ValueChanged += v =>
        {
            _brushRadius = (float)v;
            _brushRadiusVal.Text = $"{_brushRadius:0}m";
        };
        _terrainPanel.AddChild(radiusSlider);

        MakeLabel("Strength:", new Vector2(14, 184), _terrainPanel);
        var strengthSlider = _brushStrengthSlider = new HSlider
        {
            MinValue = 0.1, MaxValue = 5, Step = 0.1, Value = _brushStrength,
            Position = new Vector2(110, 182), Size = new Vector2(150, 26),
        };
        _brushStrengthVal = MakeLabel($"{_brushStrength:0.0}", new Vector2(268, 184), _terrainPanel, 13);
        strengthSlider.ValueChanged += v =>
        {
            _brushStrength = (float)v;
            _brushStrengthVal.Text = $"{_brushStrength:0.0}";
        };
        _terrainPanel.AddChild(strengthSlider);

        MakeHeader("NEW TERRAIN", new Vector2(14, 222), _terrainPanel);
        MakeLabel("Size (m):", new Vector2(14, 250), _terrainPanel);
        _terrainNewSizeSpin = new SpinBox
        {
            MinValue = 20, MaxValue = 2000, Step = 10, Value = _terrainNewSize,
            Position = new Vector2(110, 246), Size = new Vector2(96, 28),
        };
        _terrainNewSizeSpin.ValueChanged += v => _terrainNewSize = (float)v;
        _terrainPanel.AddChild(_terrainNewSizeSpin);
        MakeLabel("Grid:", new Vector2(216, 250), _terrainPanel);
        _terrainNewResSpin = new SpinBox
        {
            MinValue = 17, MaxValue = 257, Step = 16, Value = _terrainNewRes,
            Position = new Vector2(252, 246), Size = new Vector2(64, 28),
        };
        _terrainNewResSpin.ValueChanged += v => _terrainNewRes = (int)v;
        _terrainPanel.AddChild(_terrainNewResSpin);
        MakeButton("+ Place Terrain at Camera", new Vector2(14, 282), _terrainPanel, () =>
        {
            PushUndo();
            var t = AddTerrain(new Vector3(_camTarget.X, 0, _camTarget.Z),
                _terrainNewSize, _terrainNewSize, _terrainNewRes, _terrainNewRes);
            SetStatus($"{t.Name} placed at camera ({t.SizeX:0}m, {t.ResX}x{t.ResZ}). Brush drag sculpt/paint.");
        });
        MakeButton("Delete Terrain", new Vector2(196, 282), _terrainPanel, () =>
        {
            if (_currentTerrain == null) { SetStatus("Age terrain select koro."); return; }
            PushUndo();
            var t = _currentTerrain;
            _terrains.Remove(t);
            t.Node?.Free();
            _currentTerrain = _terrains.LastOrDefault();
            ClearMultiSelection(silent: true);
            UpdateStreaming(true); MarkDirty(); MarkHierarchyDirty();
            RefreshTerrainPanel();
            SetStatus($"Deleted {t.Name} (Ctrl+Z undo).");
        });

        MakeHeader("ROAD / BRIDGE BLEND", new Vector2(14, 330), _terrainPanel);
        MakeButton("Flatten Along Nearest Road", new Vector2(14, 358), _terrainPanel, () =>
        {
            var t = _currentTerrain;
            if (t == null) { SetStatus("Age terrain select/place koro."); return; }
            var road = _currentRoad ?? NearestRoadTo(t.Center);
            if (road == null) { SetStatus("Road nai - age road draw koro."); return; }
            PushUndo();
            int n = BlendTerrainToRoad(t, road);
            SetStatus($"{t.Name} flattened along {road.Name}: {n} vertices blended (Ctrl+Z undo).");
        });
        MakeButton("Bridge Embankment", new Vector2(14, 396), _terrainPanel, () =>
        {
            var t = _currentTerrain;
            if (t == null) { SetStatus("Age terrain select/place koro."); return; }
            var bridge = (_currentRoad is { Bridge: true } ? _currentRoad : null)
                         ?? NearestRoadTo(t.Center, bridgeOnly: true);
            if (bridge == null) { SetStatus("Bridge road nai - road select kore Bridge on koro."); return; }
            PushUndo();
            int n = BridgeEmbankment(t, bridge);
            SetStatus($"{t.Name}: embankment under {bridge.Name} ends, {n} vertices raised (Ctrl+Z undo).");
        });

        MakeHeader("HEIGHTMAP PNG", new Vector2(14, 444), _terrainPanel);
        MakeButton("Import Heightmap...", new Vector2(14, 472), _terrainPanel, () =>
        {
            if (_currentTerrain == null) { SetStatus("Age terrain select/place koro."); return; }
            _heightmapImportDialog.PopupCentered(new Vector2I(860, 540));
        });
        MakeButton("Export Heightmap...", new Vector2(170, 472), _terrainPanel, () =>
        {
            if (_currentTerrain == null) { SetStatus("Age terrain select/place koro."); return; }
            _heightmapExportDialog.PopupCentered(new Vector2I(860, 540));
        });
        var hint = MakeLabel(
            "Heightmap: grayscale PNG, mid-grey = flat,\n" +
            "white = +20m, black = -20m.\n\n" +
            "Hole brush = tunnel/cutout cell faka kore,\n" +
            "Restore = abar bhore. Move mode-e terrain\n" +
            "select/drag/delete (Del). Terrain 4x4 chunk-e\n" +
            "stream hoy (camera dur hole chunk hide).",
            new Vector2(14, 516), _terrainPanel, 12);
        hint.AddThemeColorOverride("font_color", UiMuted);

        _heightmapImportDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = new[] { "*.png ; Heightmap PNG (grayscale)" },
        };
        _heightmapImportDialog.FileSelected += path =>
        {
            if (_currentTerrain == null) return;
            PushUndo();
            if (!ImportHeightmapPng(_currentTerrain, path))
                _undo.RemoveAt(_undo.Count - 1);
        };
        AddChild(_heightmapImportDialog);
        _heightmapExportDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.SaveFile,
            Access = FileDialog.AccessEnum.Filesystem,
            CurrentFile = "heightmap.png",
            Filters = new[] { "*.png ; Heightmap PNG (grayscale)" },
        };
        _heightmapExportDialog.FileSelected += path =>
        {
            if (_currentTerrain != null) ExportHeightmapPng(_currentTerrain, path);
        };
        AddChild(_heightmapExportDialog);
        RefreshTerrainPanel();
    }

    void RefreshTerrainPanel()
    {
        if (_terrainInfo == null) return;
        var t = _currentTerrain;
        _terrainInfo.Text = t == null
            ? (_terrains.Count == 0
                ? "No terrain yet - click ground to place."
                : $"{_terrains.Count} terrain(s) - click one to select.")
            : $"{t.Name}: {t.SizeX:0}x{t.SizeZ:0}m, {t.ResX}x{t.ResZ} grid\n" +
              $"{t.ChunkNodes.Count} chunks, {t.Holes.Count(h => h)} hole cells, " +
              $"center ({t.Center.X:0}, {t.Center.Z:0}), {t.Layer}";
    }

    // Screenshot/demo hook: --show-terrain places a sculpted + painted
    // terrain with a hole, brush ring on, panel open.
    void ShowTerrainDemo()
    {
        SetItemType("Terrain");
        var t = AddTerrain(new Vector3(18, 0, 6), 150f, 150f, 97, 97, "Terrain_Demo");
        // Rolling hills + a raised plateau, painted patches, one hole.
        ApplyTerrainBrush(t, new Vector3(-12, 0, -18), "Raise", 42f, 7f);
        ApplyTerrainBrush(t, new Vector3(52, 0, 34), "Raise", 36f, 9f);
        ApplyTerrainBrush(t, new Vector3(20, 0, 48), "Raise", 30f, 5f);
        ApplyTerrainBrush(t, new Vector3(58, 0, -30), "Lower", 26f, 4f);
        ApplyTerrainBrush(t, new Vector3(-12, 0, -18), "Smooth", 46f, 2f);
        ApplyTerrainBrush(t, new Vector3(52, 0, 34), "Paint", 34f, 5f, 3); // sand
        ApplyTerrainBrush(t, new Vector3(-16, 0, 30), "Paint", 30f, 5f, 1); // soil
        ApplyTerrainBrush(t, new Vector3(16, 0, -34), "Paint", 26f, 5f, 2); // mud
        ApplyTerrainBrush(t, new Vector3(64, 0, 6), "Paint", 22f, 5f, 4);   // dirt
        ApplyTerrainBrush(t, new Vector3(2, 0, 18), "Hole", 7f, 1f);
        RebuildTerrain(t);
        _brushMode = "Raise";
        if (_brushModeOpt != null) _brushModeOpt.Selected = 0;
        _brushRadius = 20f;
        if (_brushRadiusSlider != null) _brushRadiusSlider.Value = _brushRadius;
        if (_brushRadiusVal != null) _brushRadiusVal.Text = "20m";
        _terrainPanel.Visible = true;
        RefreshTerrainPanel();
        _camTarget = new Vector3(38, 0, 16);
        _camDist = 118f;
        _camYaw = -0.65f;
        _camPitch = -0.62f;
        UpdateCamera();
        UpdateStreaming(true);
        // Brush ring over the big hill (screen point of its world pos).
        var ringWorld = new Vector3(52, 0, 34);
        if (!_camera.IsPositionBehind(ringWorld))
            UpdateBrushRing(_camera.UnprojectPosition(ringWorld));
        SetStatus("Terrain Pro: Raise brush ring on sculpted+painted terrain (sand/soil/mud/dirt, hole cutout). Drag = sculpt.");
    }
}
