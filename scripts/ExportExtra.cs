using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

// v2.1 export options: OBJ (+MTL), top-down map PNG, sector pack.
public partial class Main
{
    Node3D[] ExportRoots() => new[]
        { _objectsRoot, _roadsRoot, _patchesRoot, _prefabsRoot, _assetsRoot, _signsRoot, _watersRoot, _crossingsRoot, _terrainsRoot, _connectionsRoot };

    // ------------------------------------------------------------ OBJ
    void ExportObj(string path)
    {
        try
        {
            var root = new Node3D { Name = "BDMapExport" };
            foreach (var holder in ExportRoots())
            {
                if (holder == null) continue;
                var copy = holder.Duplicate() as Node3D;
                StripMarkers(copy);
                root.AddChild(copy);
            }
            AddChild(root);

            var obj = new StringBuilder();
            var mtl = new StringBuilder();
            var materials = new Dictionary<string, Color>();
            int vBase = 1, faces = 0, instances = 0;
            string mtlName = Path.GetFileNameWithoutExtension(path) + ".mtl";
            obj.AppendLine("# BD Map Editor v" + AppVersion + " OBJ export");
            obj.AppendLine("mtllib " + mtlName);

            string MatName(Material m, string fallback)
            {
                Color c = m is StandardMaterial3D sm ? sm.AlbedoColor
                    : m is ShaderMaterial sh && sh.GetShaderParameter("base_color").VariantType == Variant.Type.Color
                        ? sh.GetShaderParameter("base_color").AsColor()
                    : m is ShaderMaterial ? new Color(0.25f, 0.55f, 0.25f)
                    : new Color(0.55f, 0.6f, 0.55f);
                string key = $"{c.R:0.00}_{c.G:0.00}_{c.B:0.00}";
                if (!materials.ContainsKey(key)) materials[key] = c;
                return "mat_" + key;
            }

            void WriteMesh(Mesh mesh, Transform3D xf, string objName, Func<int, Material> matFor)
            {
                if (mesh == null) return;
                for (int s = 0; s < mesh.GetSurfaceCount(); s++)
                {
                    var arrays = mesh.SurfaceGetArrays(s);
                    if (arrays.Count <= (int)Mesh.ArrayType.Vertex) continue;
                    var verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var normals = arrays.Count > (int)Mesh.ArrayType.Normal
                        ? arrays[(int)Mesh.ArrayType.Normal].AsVector3Array() : Array.Empty<Vector3>();
                    var uvs = arrays.Count > (int)Mesh.ArrayType.TexUV
                        ? arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array() : Array.Empty<Vector2>();
                    var idx = arrays.Count > (int)Mesh.ArrayType.Index
                        ? arrays[(int)Mesh.ArrayType.Index].AsInt32Array() : Array.Empty<int>();
                    if (verts.Length == 0) continue;
                    obj.AppendLine("o " + objName + "_" + s);
                    obj.AppendLine("usemtl " + MatName(matFor(s), objName));
                    foreach (var v in verts)
                    {
                        var w = xf * v;
                        obj.AppendLine(FormattableString.Invariant($"v {w.X:0.####} {w.Y:0.####} {w.Z:0.####}"));
                    }
                    bool hasN = normals.Length == verts.Length;
                    if (hasN)
                        foreach (var n in normals)
                        {
                            var wn = (xf.Basis * n).Normalized();
                            obj.AppendLine(FormattableString.Invariant($"vn {wn.X:0.####} {wn.Y:0.####} {wn.Z:0.####}"));
                        }
                    bool hasUv = uvs.Length == verts.Length;
                    if (hasUv)
                        foreach (var t in uvs)
                            obj.AppendLine(FormattableString.Invariant($"vt {t.X:0.####} {1 - t.Y:0.####}"));
                    int triCount = idx.Length > 0 ? idx.Length / 3 : verts.Length / 3;
                    for (int t = 0; t < triCount; t++)
                    {
                        var sb = new StringBuilder("f");
                        for (int k = 0; k < 3; k++)
                        {
                            int vi = (idx.Length > 0 ? idx[t * 3 + k] : t * 3 + k) + vBase;
                            sb.Append(hasUv && hasN ? $" {vi}/{vi}/{vi}"
                                : hasN ? $" {vi}//{vi}"
                                : hasUv ? $" {vi}/{vi}" : $" {vi}");
                        }
                        obj.AppendLine(sb.ToString());
                        faces++;
                    }
                    vBase += verts.Length;
                }
            }

            void Walk(Node node)
            {
                if (node is MeshInstance3D mi && mi.Mesh != null)
                    WriteMesh(mi.Mesh, mi.GlobalTransform,
                        mi.Name.ToString().Replace(' ', '_'),
                        s => mi.MaterialOverride ?? mi.GetSurfaceOverrideMaterial(s) ?? mi.Mesh.SurfaceGetMaterial(s));
                else if (node is MultiMeshInstance3D mmi && mmi.Multimesh?.Mesh != null)
                {
                    var mm = mmi.Multimesh;
                    int count = Math.Min(mm.InstanceCount, Math.Max(0, 24 - instances));
                    for (int i = 0; i < count; i++)
                    {
                        WriteMesh(mm.Mesh, mmi.GlobalTransform * mm.GetInstanceTransform(i),
                            mmi.Name.ToString().Replace(' ', '_') + "_" + i,
                            s => mmi.MaterialOverride ?? mm.Mesh.SurfaceGetMaterial(s));
                        instances++;
                    }
                }
                foreach (var child in node.GetChildren()) Walk(child);
            }
            Walk(root);
            root.Free();

            foreach (var kv in materials)
            {
                mtl.AppendLine("newmtl mat_" + kv.Key);
                mtl.AppendLine(FormattableString.Invariant(
                    $"Kd {kv.Value.R:0.###} {kv.Value.G:0.###} {kv.Value.B:0.###}"));
                mtl.AppendLine();
            }
            File.WriteAllText(path, obj.ToString());
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(path) ?? ".", mtlName), mtl.ToString());
            SetStatus($"Exported OBJ: {path} (+ {mtlName}, {faces} faces)");
            Log($"OBJ export {path} faces={faces} instances={instances}");
        }
        catch (Exception ex) { SetStatus("OBJ export FAILED: " + ex.Message); }
    }

    // ------------------------------------------------------------ top-down PNG
    (float minX, float minZ, float maxX, float maxZ) MapBounds()
    {
        float minX = -50, minZ = -50, maxX = 50, maxZ = 50;
        void Eat(Vector3 p)
        {
            minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
            minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z);
        }
        foreach (var r in _roads) foreach (var n in r.Nodes) Eat(n);
        foreach (var p in _prefabs) { Eat(p.Center + new Vector3(-p.ArmLength, 0, -p.ArmLength)); Eat(p.Center + new Vector3(p.ArmLength, 0, p.ArmLength)); }
        foreach (var p in _patches) { Eat(p.Center + new Vector3(-p.SizeX / 2, 0, -p.SizeZ / 2)); Eat(p.Center + new Vector3(p.SizeX / 2, 0, p.SizeZ / 2)); }
        foreach (var a in _placedAssets) Eat(a.Pos);
        foreach (var t in _triggers) Eat(t.Pos);
        return (minX - 15, minZ - 15, maxX + 15, maxZ + 15);
    }

    void ExportTopPng(string path)
    {
        try
        {
            const int S = 2048;
            var (minX, minZ, maxX, maxZ) = MapBounds();
            float scale = S / Math.Max(maxX - minX, maxZ - minZ);
            var img = Image.CreateEmpty(S, S, false, Image.Format.Rgba8);
            img.Fill(new Color(0.16f, 0.35f, 0.18f)); // grass
            Vector2I Px(Vector3 p) => new(
                Mathf.Clamp((int)((p.X - minX) * scale), 0, S - 1),
                Mathf.Clamp((int)((p.Z - minZ) * scale), 0, S - 1));

            void Brush(Vector2I c, int r, Color col)
            {
                for (int y = -r; y <= r; y++)
                    for (int x = -r; x <= r; x++)
                    {
                        int px = c.X + x, py = c.Y + y;
                        if (px >= 0 && py >= 0 && px < S && py < S && x * x + y * y <= r * r)
                            img.SetPixel(px, py, col);
                    }
            }
            void Line(Vector3 a, Vector3 b, float widthM, Color col)
            {
                var pa = Px(a); var pb = Px(b);
                int steps = Math.Max(1, (int)pa.DistanceTo(pb));
                int r = Math.Max(1, (int)(widthM * scale / 2));
                for (int i = 0; i <= steps; i++)
                    Brush(new Vector2I(
                        pa.X + (pb.X - pa.X) * i / steps,
                        pa.Y + (pb.Y - pa.Y) * i / steps), r, col);
            }
            void Rect(Vector3 center, float sx, float sz, Color col, bool fill)
            {
                var a = Px(center + new Vector3(-sx / 2, 0, -sz / 2));
                var b = Px(center + new Vector3(sx / 2, 0, sz / 2));
                for (int y = a.Y; y <= b.Y; y++)
                    for (int x = a.X; x <= b.X; x++)
                    {
                        if (x < 0 || y < 0 || x >= S || y >= S) continue;
                        if (fill || x == a.X || x == b.X || y == a.Y || y == b.Y)
                            img.SetPixel(x, y, col);
                    }
            }

            // sector grid (size from Settings)
            var gridCol = new Color(1, 1, 1, 0.25f);
            for (float gx = Mathf.Floor(minX / _sectorSize) * _sectorSize; gx <= maxX; gx += _sectorSize)
                Line(new Vector3(gx, 0, minZ), new Vector3(gx, 0, maxZ), 0.4f, gridCol);
            for (float gz = Mathf.Floor(minZ / _sectorSize) * _sectorSize; gz <= maxZ; gz += _sectorSize)
                Line(new Vector3(minX, 0, gz), new Vector3(maxX, 0, gz), 0.4f, gridCol);

            foreach (var p in _patches)
                Rect(p.Center, p.SizeX, p.SizeZ,
                    p.MaterialName == "Concrete" ? new Color(0.6f, 0.6f, 0.62f)
                    : p.MaterialName == "Sand" ? new Color(0.85f, 0.75f, 0.5f)
                    : p.MaterialName == "Soil" ? new Color(0.45f, 0.32f, 0.2f)
                    : new Color(0.22f, 0.45f, 0.22f), true);
            foreach (var t in _triggers)
                Rect(t.Pos, t.Size.X, t.Size.Z, new Color(1f, 0.55f, 0.1f), false);

            var asphalt = new Color(0.13f, 0.13f, 0.15f);
            foreach (var pf in _prefabs)
                foreach (var end in PrefabArmEnds(pf))
                    Line(pf.Center, end, pf.RoadWidth, asphalt);
            foreach (var road in _roads)
            {
                var pts = SampleSpline(road.Nodes);
                for (int i = 0; i + 1 < pts.Count; i++)
                    Line(pts[i], pts[i + 1], road.Width + road.SidewalkWidth * 2,
                        new Color(0.75f, 0.75f, 0.78f));
                for (int i = 0; i + 1 < pts.Count; i++)
                    Line(pts[i], pts[i + 1], road.Width, asphalt);
                for (int i = 0; i + 1 < pts.Count; i += 2)
                    Line(pts[i], pts[i + 1], 0.35f, new Color(0.95f, 0.8f, 0.2f));
            }
            foreach (var a in _placedAssets) Brush(Px(a.Pos), 7, new Color(0.9f, 0.45f, 0.2f));
            foreach (var s in _signs) Brush(Px(s.Pos), 6, new Color(0.1f, 0.5f, 0.9f));
            // north arrow (top-right)
            for (int i = 0; i < 46; i++)
                for (int x = -i / 3; x <= i / 3; x++)
                    img.SetPixel(S - 60 + x, 30 + i, Colors.White);

            var err = img.SavePng(path);
            SetStatus(err == Error.Ok
                ? $"Exported top-down PNG: {path} ({maxX - minX:0}x{maxZ - minZ:0}m, sector grid {_sectorSize:0}m)"
                : "PNG export FAILED: " + err);
            if (err == Error.Ok) Log("PNG export " + path);
        }
        catch (Exception ex) { SetStatus("PNG export FAILED: " + ex.Message); }
    }

    // ------------------------------------------------------------ sector pack
    void ExportSectors(string path)
    {
        try
        {
            string dir = path.EndsWith(".sectorpack", StringComparison.OrdinalIgnoreCase)
                ? path[..^".sectorpack".Length] + "_sectors" : path + "_sectors";
            Directory.CreateDirectory(dir);
            var dto = JsonSerializer.Deserialize<MapDto>(Snapshot());
            (int, int) SectorOf(float[] p) => p == null || p.Length < 3
                ? (0, 0) : (Mathf.FloorToInt(p[0] / _sectorSize), Mathf.FloorToInt(p[2] / _sectorSize));

            var sectors = new SortedSet<(int, int)>();
            foreach (var r in dto.Roads) foreach (var n in r.Nodes) sectors.Add(SectorOf(n));
            foreach (var p in dto.Prefabs) sectors.Add(SectorOf(p.Center));
            foreach (var p in dto.Patches) sectors.Add(SectorOf(p.Center));
            foreach (var a in dto.PlacedAssets) sectors.Add(SectorOf(a.Pos));
            if (sectors.Count == 0) sectors.Add((0, 0));

            var index = new List<object>();
            foreach (var (sx, sz) in sectors)
            {
                bool In(float[] p) => SectorOf(p) == (sx, sz);
                var part = new MapDto
                {
                    Name = dto.Name + $" sector [{sx},{sz}]",
                    Objects = dto.Objects.Where(o => In(o.Pos)).ToList(),
                    Roads = dto.Roads.Where(r => r.Nodes.Any(In)).ToList(),
                    Patches = dto.Patches.Where(p => In(p.Center)).ToList(),
                    Prefabs = dto.Prefabs.Where(p => In(p.Center)).ToList(),
                    AssetDefs = dto.AssetDefs,
                    PlacedAssets = dto.PlacedAssets.Where(a => In(a.Pos)).ToList(),
                    Signs = dto.Signs.Where(s => In(s.Pos)).ToList(),
                    Triggers = dto.Triggers.Where(t => In(t.Pos)).ToList()
                };
                string file = $"sector_{sx}_{sz}.json";
                File.WriteAllText(Path.Combine(dir, file),
                    JsonSerializer.Serialize(part, new JsonSerializerOptions { WriteIndented = true }));
                index.Add(new
                {
                    sector = new[] { sx, sz },
                    file,
                    bounds = new[] { sx * _sectorSize, sz * _sectorSize, sx * _sectorSize + _sectorSize, sz * _sectorSize + _sectorSize },
                    roads = part.Roads.Count,
                    prefabs = part.Prefabs.Count,
                    placedAssets = part.PlacedAssets.Count
                });
            }
            File.WriteAllText(Path.Combine(dir, "index.json"),
                JsonSerializer.Serialize(new
                {
                    map = dto.Name,
                    editorVersion = AppVersion,
                    sectorSize = _sectorSize,
                    sectors = index
                }, new JsonSerializerOptions { WriteIndented = true }));
            SetStatus($"Exported sector pack: {dir} ({sectors.Count} sector, index.json shoho)");
            Log($"Sector export {dir} sectors={sectors.Count}");
        }
        catch (Exception ex) { SetStatus("Sector export FAILED: " + ex.Message); }
    }
}
