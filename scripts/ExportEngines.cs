using Godot;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

// v2.3 engine export packs: Unity (URP / Built-in / HDRP auto-detect),
// Unreal Engine, Godot. Each pack = map mesh + map.json + assets +
// engine importer script + README.
public partial class Main
{
    string StageEnginePack(string engine)
    {
        string stage = ProjectSettings.GlobalizePath("user://engine_export_tmp/" + engine);
        if (Directory.Exists(stage)) Directory.Delete(stage, true);
        Directory.CreateDirectory(stage);
        ExportGlb(Path.Combine(stage, "map.glb"));
        ExportObj(Path.Combine(stage, "map.obj"));
        ExportCollisionGlb(Path.Combine(stage, "map_collision.glb"));
        ExportCollisionObj(Path.Combine(stage, "map_collision.obj"));
        ExportTopPng(Path.Combine(stage, "map_topdown.png"));
        File.WriteAllText(Path.Combine(stage, "map.json"), Snapshot());
        WriteBdmap(Path.Combine(stage, "map.bdmap"));
        string assetsOut = Path.Combine(stage, "assets");
        Directory.CreateDirectory(assetsOut);
        if (Directory.Exists(AssetsDir()))
            foreach (var f in Directory.GetFiles(AssetsDir()))
                if (!f.EndsWith(".import", StringComparison.OrdinalIgnoreCase))
                    File.Copy(f, Path.Combine(assetsOut, Path.GetFileName(f)), true);
        return stage;
    }

    void ZipPack(string stage, string path, string label)
    {
        if (File.Exists(path)) File.Delete(path);
        ZipFile.CreateFromDirectory(stage, path, CompressionLevel.Optimal, false);
        long kb = new FileInfo(path).Length / 1024;
        SetStatus($"Exported {label} pack: {path} ({kb} KB)");
        Log($"Engine pack {label} -> {path}");
    }

    void ExportUnityPack(string path)
    {
        try
        {
            string stage = StageEnginePack("unity");
            string editorDir = Path.Combine(stage, "Assets", "BDMap", "Editor");
            Directory.CreateDirectory(editorDir);
            File.WriteAllText(Path.Combine(editorDir, "BDMapImporter.cs"), UnityImporterScript);
            File.WriteAllText(Path.Combine(stage, "README-UNITY.md"), """
                # BD Map -> Unity (URP / Built-in / HDRP)

                ## Quick way (mesh)
                1. `map.obj` + `map.mtl` Unity project-e drag koro - native import,
                   material auto. Ba `map.glb` er jonno Package Manager theke
                   **glTFast** (com.unity.cloud.gltfast) install koro.
                2. Scale 1 unit = 1 meter, thik ache.

                ## Full way (data + gameplay objects)
                1. `Assets/BDMap/Editor/BDMapImporter.cs` tomar project-e rakho.
                2. `map.json` + `assets/` folder project-e rakho.
                3. Menu: **BD Map > Import .bdmap** -> .bdmap file select koro (map + assets auto unpack), ba **Import Map JSON**.
                4. Road mesh, junction, sign, trigger (BoxCollider), placed
                   asset marker - shob scene-e toiri hobe.
                5. **Pipeline auto-detect**: URP hole "Universal Render
                   Pipeline/Lit", HDRP hole "HDRP/Lit", Built-in hole
                   "Standard" material use hobe. Kichu change korte hobe na.
                6. Placed model-er jonno `assets/` theke model scene-e boshao
                   (marker-er position/rotation/scale copy koro), ba glTFast
                   diye GLB prefab baniye nao.

                Note: BD Map coordinate (Godot, right-handed) theke Unity
                (left-handed) te importer X mirror kore dey, tai map ulta
                hobe na. `map_topdown.png` minimap hishebe use korte paro.
                """);
            ZipPack(stage, path, "Unity");
        }
        catch (Exception ex) { SetStatus("Unity export FAILED: " + ex.Message); }
    }

    void ExportUnrealPack(string path)
    {
        try
        {
            string stage = StageEnginePack("unreal");
            // DataTable-ready CSVs with Unreal coordinates (cm, X fwd, Y right, Z up)
            static string U(float[] p) => p == null || p.Length < 3 ? "0,0,0"
                : FormattableString.Invariant($"{-p[2] * 100:0},{p[0] * 100:0},{p[1] * 100:0}");
            var dto = System.Text.Json.JsonSerializer.Deserialize<MapDto>(Snapshot());
            var roads = new StringBuilder("Name,Width_m,Nodes,Flags,Bridge,ViewDistance_m\n");
            foreach (var r in dto.Roads)
                roads.AppendLine($"{r.Name},{r.Width},{r.Nodes.Count},\"{r.Flags}\",{r.Bridge},{r.ViewDistance}");
            File.WriteAllText(Path.Combine(stage, "roads.csv"), roads.ToString());
            var trig = new StringBuilder("Name,Type,UnrealX_cm,UnrealY_cm,UnrealZ_cm,SizeX_m,SizeZ_m,RotY\n");
            foreach (var t in dto.Triggers)
                trig.AppendLine($"{t.Name},{t.Type},{U(t.Pos)},{t.Size[0]},{t.Size[2]},{t.RotY}");
            File.WriteAllText(Path.Combine(stage, "triggers.csv"), trig.ToString());
            var signs = new StringBuilder("Text,UnrealX_cm,UnrealY_cm,UnrealZ_cm,RotY\n");
            foreach (var s in dto.Signs)
                signs.AppendLine($"\"{s.Text}\",{U(s.Pos)},{s.RotY}");
            File.WriteAllText(Path.Combine(stage, "signs.csv"), signs.ToString());
            var water = new StringBuilder("Name,Preset,UnrealX_cm,UnrealY_cm,UnrealZ_cm,SizeX_m,SizeZ_m,RotY,WaveSpeed,WaveHeight\n");
            foreach (var w in dto.Waters)
                water.AppendLine($"{w.Name},{w.Preset},{U(w.Pos)},{w.SizeX},{w.SizeZ},{w.RotY},{w.WaveSpeed},{w.WaveHeight}");
            File.WriteAllText(Path.Combine(stage, "water.csv"), water.ToString());
            File.WriteAllText(Path.Combine(stage, "README-UNREAL.md"), """
                # BD Map -> Unreal Engine 5

                1. Content Browser-e `map.glb` drag koro (Interchange glTF
                   import, UE5.1+ built-in). Scale auto: 1m = 100cm.
                   Chaile `map.obj` o import hobe (FBX importer diye).
                2. Import settings: Combine Meshes OFF rakhle road/prefab
                   alada actor paba, collision-er jonno "Generate Collision"
                   ba simple box collision use koro.
                3. `assets/` folder-er model gula alada import kore level-e
                   boshao; position `map.json`-er PlacedAssets-e ache.
                4. `triggers.csv` / `signs.csv` / `roads.csv` DataTable hishebe
                   import kore Blueprint-e trigger box / sign actor spawn
                   korte paro. Coordinate Unreal cm-e convert kora ache
                   (X = -Z*100, Y = X*100, Z = Y*100).
                5. `map_topdown.png` minimap / UI map texture.
                6. Lumen/Nanite: boro map hole Nanite enable koro mesh-e.
                """);
            ZipPack(stage, path, "Unreal");
        }
        catch (Exception ex) { SetStatus("Unreal export FAILED: " + ex.Message); }
    }

    void ExportGodotPack(string path)
    {
        try
        {
            string stage = StageEnginePack("godot");
            File.WriteAllText(Path.Combine(stage, "bdmap_loader.gd"), GodotLoaderScript);
            File.WriteAllText(Path.Combine(stage, "README-GODOT.md"), """
                # BD Map -> Godot 4

                ## Quick way (mesh)
                `map.glb` Godot project-e drag koro, scene-e boshao. Done.

                ## Full way (data)
                1. `map.json`, `assets/`, `bdmap_loader.gd` project-e rakho.
                2. Ekta Node3D-te `bdmap_loader.gd` attach koro.
                3. Inspector-e `map_json_path` = map.json-er path dao.
                4. Run korlei road ribbon mesh, sign (Label3D), trigger
                   (Area3D + collision) toiri hobe. Placed GLB asset
                   auto load hobe `assets/` theke.
                5. Forward+ / Mobile / Compatibility - 3 renderer-ei cholbe,
                   material StandardMaterial3D.
                """);
            ZipPack(stage, path, "Godot");
        }
        catch (Exception ex) { SetStatus("Godot export FAILED: " + ex.Message); }
    }

    const string UnityImporterScript = """
        // BD Map Importer for Unity - URP / HDRP / Built-in auto-detect.
        // Menu: BD Map > Import Map JSON
        using System.Collections.Generic;
        using System.IO;
        using System.IO.Compression;
        using UnityEditor;
        using UnityEngine;
        using UnityEngine.Rendering;

        public static class BDMapImporter
        {
            [System.Serializable] public class Road { public string Name; public float Width; public List<float[]> Nodes; public bool Bridge; public string Flags; }
            [System.Serializable] public class Prefab { public string Name; public string Type; public float[] Center; public float RotationY; public float ArmLength; public float RoadWidth; }
            [System.Serializable] public class Sign { public float[] Pos; public float RotY; public string Text; }
            [System.Serializable] public class Trigger { public string Name; public string Type; public float[] Pos; public float[] Size; public float RotY; }
            [System.Serializable] public class Water { public string Name; public string Preset; public float[] Pos; public float SizeX; public float SizeZ; public float RotY; public float WaveSpeed; public float WaveHeight; }
            [System.Serializable] public class Placed { public string DefName; public float[] Pos; public float RotY; public float Scale; }
            [System.Serializable] public class MapData
            {
                public string Name; public List<Road> Roads; public List<Prefab> Prefabs;
                public List<Sign> Signs; public List<Trigger> Triggers; public List<Placed> PlacedAssets; public List<Water> Waters;
            }

            static Vector3 V(float[] p) => p == null || p.Length < 3 ? Vector3.zero
                : new Vector3(-p[0], p[1], p[2]); // Godot RH -> Unity LH mirror X

            static Material Mat(Color c)
            {
                string shader = "Standard"; // Built-in RP
                var rp = GraphicsSettings.currentRenderPipeline;
                if (rp != null)
                {
                    string n = rp.GetType().Name;
                    if (n.Contains("Universal")) shader = "Universal Render Pipeline/Lit";
                    else if (n.Contains("HDRenderPipeline") || n.Contains("HDRP")) shader = "HDRP/Lit";
                }
                var m = new Material(Shader.Find(shader));
                if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
                if (m.HasProperty("_Color")) m.SetColor("_Color", c);
                return m;
            }

            [MenuItem("BD Map/Import Map JSON")]
            static void Import()
            {
                string path = EditorUtility.OpenFilePanel("BD Map JSON", "", "json");
                if (!string.IsNullOrEmpty(path)) ImportFromPath(path);
            }

            // Direct .bdmap import: unpacks map.json + assets/ from the
            // BD Map Editor custom format, then builds the scene.
            [MenuItem("BD Map/Import .bdmap")]
            static void ImportBdmap()
            {
                string path = EditorUtility.OpenFilePanel("BD Map (.bdmap)", "", "bdmap");
                if (string.IsNullOrEmpty(path)) return;
                string json = null;
                string assetsDir = Path.Combine(Application.dataPath, "BDMap", "ImportedAssets");
                Directory.CreateDirectory(assetsDir);
                using (var zip = ZipFile.OpenRead(path))
                {
                    foreach (var entry in zip.Entries)
                    {
                        if (entry.FullName == "map.json")
                        {
                            using var reader = new StreamReader(entry.Open());
                            json = reader.ReadToEnd();
                        }
                        else if (entry.FullName.StartsWith("assets/") && entry.Name.Length > 0)
                        {
                            string dest = Path.Combine(assetsDir, entry.Name);
                            using var src = entry.Open();
                            using var dst = File.Create(dest);
                            src.CopyTo(dst);
                        }
                    }
                }
                if (json == null) { Debug.LogError("BD Map: map.json not found in .bdmap"); return; }
                AssetDatabase.Refresh();
                ImportFromJson(json);
                Debug.Log("BD Map: .bdmap imported, assets in Assets/BDMap/ImportedAssets");
            }

            static void ImportFromPath(string path) => ImportFromJson(File.ReadAllText(path));

            static void ImportFromJson(string json)
            {
                var data = JsonUtility.FromJson<MapData>(json);
                var root = new GameObject("BDMap_" + data.Name);
                var asphalt = Mat(new Color(0.13f, 0.13f, 0.15f));

                foreach (var road in data.Roads ?? new List<Road>())
                {
                    var pts = new List<Vector3>();
                    foreach (var n in road.Nodes) pts.Add(V(n));
                    var go = new GameObject(road.Name);
                    go.transform.SetParent(root.transform);
                    var mf = go.AddComponent<MeshFilter>();
                    mf.sharedMesh = Ribbon(pts, road.Width);
                    go.AddComponent<MeshRenderer>().sharedMaterial = asphalt;
                    go.AddComponent<MeshCollider>().sharedMesh = mf.sharedMesh;
                }
                foreach (var pf in data.Prefabs ?? new List<Prefab>())
                {
                    var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    go.name = pf.Name + "_" + pf.Type;
                    go.transform.SetParent(root.transform);
                    go.transform.position = V(pf.Center) + Vector3.up * 0.05f;
                    go.transform.rotation = Quaternion.Euler(0, -pf.RotationY, 0);
                    go.transform.localScale = new Vector3(pf.ArmLength * 2, 0.1f, pf.ArmLength * 2);
                    go.GetComponent<MeshRenderer>().sharedMaterial = asphalt;
                }
                foreach (var s in data.Signs ?? new List<Sign>())
                {
                    var go = new GameObject("Sign_" + s.Text);
                    go.transform.SetParent(root.transform);
                    go.transform.position = V(s.Pos);
                    go.transform.rotation = Quaternion.Euler(0, -s.RotY, 0);
                }
                foreach (var t in data.Triggers ?? new List<Trigger>())
                {
                    var go = new GameObject("Trigger_" + t.Name + "_" + t.Type);
                    go.transform.SetParent(root.transform);
                    go.transform.position = V(t.Pos);
                    go.transform.rotation = Quaternion.Euler(0, -t.RotY, 0);
                    var col = go.AddComponent<BoxCollider>();
                    col.isTrigger = true;
                    col.size = new Vector3(t.Size[0], t.Size[1], t.Size[2]);
                }
                foreach (var p in data.PlacedAssets ?? new List<Placed>())
                {
                    var go = new GameObject("Asset_" + p.DefName);
                    go.transform.SetParent(root.transform);
                    go.transform.position = V(p.Pos);
                    go.transform.rotation = Quaternion.Euler(0, -p.RotY, 0);
                    go.transform.localScale = Vector3.one * p.Scale;
                }
                foreach (var w in data.Waters ?? new List<Water>())
                {
                    var go = GameObject.CreatePrimitive(PrimitiveType.Plane);
                    go.name = "Water_" + w.Name + "_" + w.Preset;
                    go.transform.SetParent(root.transform);
                    go.transform.position = V(w.Pos);
                    go.transform.rotation = Quaternion.Euler(0, -w.RotY, 0);
                    go.transform.localScale = new Vector3(w.SizeX / 10f, 1f, w.SizeZ / 10f);
                    var wm = Mat(new Color(0.1f, 0.4f, 0.55f, 0.8f));
                    wm.renderQueue = 3000; // transparent
                    if (wm.HasProperty("_Surface")) wm.SetFloat("_Surface", 1f); // URP transparent
                    go.GetComponent<MeshRenderer>().sharedMaterial = wm;
                    Object.DestroyImmediate(go.GetComponent<MeshCollider>());
                }
                Selection.activeGameObject = root;
                Debug.Log("BD Map imported: " + data.Name);
            }

            static Mesh Ribbon(List<Vector3> pts, float width)
            {
                var verts = new List<Vector3>(); var tris = new List<int>();
                for (int i = 0; i < pts.Count; i++)
                {
                    Vector3 dir = i + 1 < pts.Count ? pts[i + 1] - pts[i] : pts[i] - pts[i - 1];
                    dir.y = 0; dir.Normalize();
                    Vector3 side = new Vector3(-dir.z, 0, dir.x) * (width / 2f);
                    verts.Add(pts[i] - side); verts.Add(pts[i] + side);
                    if (i > 0)
                    {
                        int a = (i - 1) * 2;
                        tris.AddRange(new[] { a, a + 1, a + 2, a + 1, a + 3, a + 2 });
                    }
                }
                var mesh = new Mesh();
                mesh.SetVertices(verts); mesh.SetTriangles(tris, 0);
                mesh.RecalculateNormals(); mesh.RecalculateBounds();
                return mesh;
            }
        }
        """;

    const string GodotLoaderScript = """
        extends Node3D
        ## BD Map loader for Godot 4 - attach to a Node3D, set map_json_path.
        @export var map_json_path: String = "res://map.json"
        @export var assets_dir: String = "res://assets"

        func _ready() -> void:
            var text := FileAccess.get_file_as_string(map_json_path)
            var data: Dictionary = JSON.parse_string(text)
            if data.is_empty():
                push_error("BDMap: map.json load failed")
                return
            var asphalt := StandardMaterial3D.new()
            asphalt.albedo_color = Color(0.13, 0.13, 0.15)
            for road in data.get("Roads", []):
                var pts: Array[Vector3] = []
                for n in road["Nodes"]:
                    pts.append(Vector3(n[0], n[1], n[2]))
                var mi := MeshInstance3D.new()
                mi.name = road["Name"]
                mi.mesh = _ribbon(pts, road["Width"])
                mi.material_override = asphalt
                add_child(mi)
                mi.create_trimesh_collision()
            for s in data.get("Signs", []):
                var label := Label3D.new()
                label.text = s["Text"]
                label.position = Vector3(s["Pos"][0], s["Pos"][1] + 3.0, s["Pos"][2])
                label.rotation_degrees.y = s["RotY"]
                label.billboard = BaseMaterial3D.BILLBOARD_ENABLED
                add_child(label)
            for t in data.get("Triggers", []):
                var area := Area3D.new()
                area.name = "Trigger_" + t["Name"]
                area.position = Vector3(t["Pos"][0], t["Pos"][1], t["Pos"][2])
                area.rotation_degrees.y = t["RotY"]
                var shape := CollisionShape3D.new()
                var box := BoxShape3D.new()
                box.size = Vector3(t["Size"][0], t["Size"][1], t["Size"][2])
                shape.shape = box
                area.add_child(shape)
                add_child(area)
            for w in data.get("Waters", []):
                var mi := MeshInstance3D.new()
                mi.name = "Water_" + w["Name"]
                var plane := PlaneMesh.new()
                plane.size = Vector2(w["SizeX"], w["SizeZ"])
                plane.subdivide_width = 48
                plane.subdivide_depth = 48
                mi.mesh = plane
                var wm := StandardMaterial3D.new()
                wm.albedo_color = Color(0.1, 0.4, 0.55, 0.8)
                wm.transparency = BaseMaterial3D.TRANSPARENCY_ALPHA
                wm.roughness = 0.12
                mi.material_override = wm
                mi.position = Vector3(w["Pos"][0], w["Pos"][1], w["Pos"][2])
                mi.rotation_degrees.y = w["RotY"]
                add_child(mi)
            var defs := {}
            for d in data.get("AssetDefs", []):
                defs[d["Name"]] = d
            for p in data.get("PlacedAssets", []):
                var def: Dictionary = defs.get(p["DefName"], {})
                var rel: String = def.get("RelPath", "")
                if rel.ends_with(".glb") or rel.ends_with(".gltf"):
                    var doc := GLTFDocument.new()
                    var state := GLTFState.new()
                    if doc.append_from_file(assets_dir.path_join(rel), state) == OK:
                        var node := doc.generate_scene(state)
                        node.position = Vector3(p["Pos"][0], p["Pos"][1], p["Pos"][2])
                        node.rotation_degrees.y = p["RotY"]
                        node.scale = Vector3.ONE * p["Scale"]
                        add_child(node)

        func _ribbon(pts: Array[Vector3], width: float) -> ArrayMesh:
            var verts := PackedVector3Array()
            var normals := PackedVector3Array()
            for i in pts.size():
                var dir: Vector3 = (pts[i + 1] - pts[i]) if i + 1 < pts.size() else (pts[i] - pts[i - 1])
                dir.y = 0.0
                dir = dir.normalized()
                var side := Vector3(-dir.z, 0, dir.x) * (width / 2.0)
                verts.append(pts[i] - side)
                verts.append(pts[i] + side)
                normals.append(Vector3.UP)
                normals.append(Vector3.UP)
            var idx := PackedInt32Array()
            for i in pts.size() - 1:
                var a := i * 2
                idx.append_array([a, a + 2, a + 1, a + 1, a + 2, a + 3])
            var arrays := []
            arrays.resize(Mesh.ARRAY_MAX)
            arrays[Mesh.ARRAY_VERTEX] = verts
            arrays[Mesh.ARRAY_NORMAL] = normals
            arrays[Mesh.ARRAY_INDEX] = idx
            var mesh := ArrayMesh.new()
            mesh.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES, arrays)
            return mesh
        """;
}
