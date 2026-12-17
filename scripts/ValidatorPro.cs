using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

// v2.17.0: BD Map Validator Pro.
// Structured Error / Warning / Suggestion issues with object references:
// double-click an issue -> select the object + focus the camera on it.
// Report export .txt / .json. MCP validate_map returns the same data.
// Checks: broken/near-miss road connections, overlapping (near-parallel)
// road geometry, missing assets/materials/textures/dependencies, invalid
// spline nodes (duplicate/too-close/NaN), invalid bridge connections,
// duplicate names/IDs, sector-boundary outliers, invalid metadata.
public partial class Main
{
    public class ValidationIssue
    {
        public string Severity = "Warning"; // Error / Warning / Suggestion
        public string Category = "";
        public string Message = "";
        public string Kind = "";            // SelItem kind, "" = map-level
        public int Index = -1;
        public string Name = "";
        public float[] Pos;                 // [x,y,z] or null
        public string Line =>
            $"[{(Severity == "Error" ? "ERROR" : Severity == "Warning" ? "WARN" : "SUGGEST")}] " +
            $"({Category}) {Message}";
        public Dictionary<string, object> ToDict() => new()
        {
            ["severity"] = Severity, ["category"] = Category,
            ["message"] = Message, ["kind"] = Kind, ["index"] = Index,
            ["name"] = Name, ["pos"] = Pos,
        };
    }

    static bool BadNum(float v) => float.IsNaN(v) || float.IsInfinity(v);
    static bool BadVec(Vector3 v) => BadNum(v.X) || BadNum(v.Y) || BadNum(v.Z);

    List<ValidationIssue> ValidateMapPro()
    {
        var issues = new List<ValidationIssue>();
        void Add(string sev, string cat, string msg, string kind = "",
                 int index = -1, string name = "", Vector3? pos = null) =>
            issues.Add(new ValidationIssue
            {
                Severity = sev, Category = cat, Message = msg, Kind = kind,
                Index = index, Name = name,
                Pos = pos.HasValue ? Arr(pos.Value) : null,
            });

        // ---------------- metadata ----------------
        if (string.IsNullOrWhiteSpace(AppVersion))
            Add("Error", "Metadata", "Editor version metadata faka.");
        if (string.IsNullOrEmpty(_currentMapPath))
            Add("Suggestion", "Metadata",
                "Map ekhono save kora hoy nai (Untitled) - Ctrl+S diye .bdmap save koro.");
        else if (!File.Exists(_currentMapPath))
            Add("Warning", "Metadata",
                $"Current map file disk-e nai: {_currentMapPath}");
        if (_sectorSize < 50f || _sectorSize > 2000f)
            Add("Error", "Metadata", $"Sector size {_sectorSize:0}m invalid (50-2000m).");
        if (_quality is not ("Low" or "Medium" or "High"))
            Add("Warning", "Metadata", $"Quality setting invalid: {_quality}");
        if (_roads.Count == 0)
            Add("Warning", "Metadata", "Map faka - kono road nai.");

        // ---------------- duplicate names / IDs ----------------
        void DupCheck<T>(IEnumerable<T> items, Func<T, string> nameOf,
                         string kind, string label)
        {
            var list = items.ToList();
            foreach (var g in list.Select((it, i) => (it, i))
                         .GroupBy(x => (nameOf(x.it) ?? "").Trim().ToLowerInvariant())
                         .Where(g => g.Key != "" && g.Count() > 1))
                foreach (var (it, i) in g)
                    Add("Warning", "Duplicate ID",
                        $"{label} name '{nameOf(it)}' {g.Count()} bar ache - " +
                        "MCP/hierarchy name diye khujte confusion hobe, rename koro.",
                        kind, i, nameOf(it));
        }
        DupCheck(_roads, r => r.Name, "road", "Road");
        DupCheck(_prefabs, p => p.Name, "prefab", "Prefab");
        DupCheck(_patches, p => p.Name, "patch", "Patch");
        DupCheck(_terrains, t => t.Name, "terrain", "Terrain");
        DupCheck(_triggers, t => t.Name, "trigger", "Trigger");
        DupCheck(_waters, w => w.Name, "water", "Water");
        DupCheck(_assetDefs, d => d.Name, "", "Library asset");

        // ---------------- roads ----------------
        // endpoint connection targets: other road nodes + prefab arm ends
        var armEnds = _prefabs.SelectMany((pf, i) =>
            PrefabArmEnds(pf).Select(e => (Pos: e, Prefab: i))).ToList();
        for (int ri = 0; ri < _roads.Count; ri++)
        {
            var road = _roads[ri];
            string nm = string.IsNullOrWhiteSpace(road.Name) ? $"Road[{ri}]" : road.Name;
            if (string.IsNullOrWhiteSpace(road.Name))
                Add("Error", "Metadata", $"Road[{ri}] name faka.", "road", ri, nm);
            if (road.Nodes.Count < 2)
            {
                Add("Error", "Spline", $"{nm}: 2 node-er kom - road hobe na.",
                    "road", ri, nm, road.Nodes.FirstOrDefault());
                continue;
            }
            if (BadNum(road.Width) || road.Width < 1f || road.Width > 60f)
                Add("Error", "Road geometry",
                    $"{nm}: width {road.Width:0.0}m invalid (1-60m).", "road", ri, nm,
                    road.Nodes[0]);
            if (!RoadSurfaces.Contains(road.Surface))
                Add("Warning", "Material",
                    $"{nm}: surface '{road.Surface}' unknown - Asphalt fallback hobe.",
                    "road", ri, nm, road.Nodes[0]);
            CheckTextureRef(road.CustomTexture, nm + " road texture", "road", ri, nm,
                road.Nodes[0], Add);
            CheckTextureRef(road.TerrainTexture, nm + " terrain texture", "road", ri, nm,
                road.Nodes[0], Add);
            for (int ni = 0; ni < road.Nodes.Count; ni++)
            {
                var n = road.Nodes[ni];
                if (BadVec(n))
                    Add("Error", "Spline",
                        $"{nm} node {ni}: NaN/Infinity coordinate - spline bhangbe.",
                        "road", ri, nm);
                if (ni > 0)
                {
                    float d = n.DistanceTo(road.Nodes[ni - 1]);
                    if (d < 0.05f)
                        Add("Error", "Spline",
                            $"{nm} node {ni}: ager node-er sathe duplicate ({d:0.00}m).",
                            "road", ri, nm, n);
                    else if (d < 1f)
                        Add("Warning", "Spline",
                            $"{nm} node {ni}: ager node khub kache ({d:0.00}m) - curve kink hote pare.",
                            "road", ri, nm, n);
                }
            }
            float grade = MaxRoadGrade(road);
            if (grade > 12f)
                Add("Warning", "Road geometry",
                    $"{nm}: max grade {grade:0.0}% beshi (12% er upor) - Smooth Node Heights use koro.",
                    "road", ri, nm, RoadCentroid(road));
            if (road.LaneWidth < 2.5f || road.LaneWidth > 4f)
                Add("Warning", "Road geometry",
                    $"{nm}: lane width {road.LaneWidth:0.0}m range-er baire (2.5-4m).",
                    "road", ri, nm, RoadCentroid(road));
            if (road.WidthFromLanes &&
                RoadLanes(road) * road.LaneWidth > road.Width + 0.01f)
                Add("Warning", "Road geometry",
                    $"{nm}: lanes carriageway width-er cheye boro.",
                    "road", ri, nm, RoadCentroid(road));
            if (!road.Bridge && road.TerrainSize == 0)
                Add("Warning", "Road geometry",
                    $"{nm}: terrain size 0 (bridge na hole pashe faka dekhabe).",
                    "road", ri, nm, RoadCentroid(road));

            // bridge connection validity
            if (road.Bridge)
            {
                if (!BridgeTypes.Contains(road.BridgeType))
                    Add("Error", "Bridge",
                        $"{nm}: bridge type '{road.BridgeType}' invalid ({string.Join("/", BridgeTypes)}).",
                        "road", ri, nm, RoadCentroid(road));
                if (road.BridgeHeight < 3f)
                    Add("Warning", "Bridge",
                        $"{nm}: bridge height {road.BridgeHeight:0.0}m kom, niche gari jabe na.",
                        "road", ri, nm, RoadCentroid(road));
                foreach (var (end, label) in new[]
                         { (road.Nodes[0], "start"), (road.Nodes[^1], "end") })
                {
                    bool lands = _roads.Where((r, i) => i != ri)
                            .Any(r => r.Nodes.Any(n => n.DistanceTo(end) < 15f))
                        || armEnds.Any(a => a.Pos.DistanceTo(end) < 15f);
                    if (!lands)
                        Add("Warning", "Bridge",
                            $"{nm}: bridge {label} matha kono road/prefab-e name na " +
                            $"({end.X:0},{end.Z:0}) - approach road connect koro.",
                            "road", ri, nm, end);
                }
            }

            // broken / near-miss endpoint connections
            foreach (var (end, label) in new[]
                     { (road.Nodes[0], "start"), (road.Nodes[^1], "end") })
            {
                float nearest = float.MaxValue;
                for (int oi = 0; oi < _roads.Count; oi++)
                {
                    if (oi == ri) continue;
                    foreach (var n in _roads[oi].Nodes)
                        nearest = Math.Min(nearest, n.DistanceTo(end));
                }
                foreach (var a in armEnds)
                    nearest = Math.Min(nearest, a.Pos.DistanceTo(end));
                if (nearest < 3f) continue; // connected
                if (nearest < 15f)
                    Add("Warning", "Broken connection",
                        $"{nm} {label} matha ({end.X:0},{end.Z:0}) nearest road/prefab " +
                        $"theke {nearest:0.0}m dure - connect hote giye miss hoyeche mone hoy, snap koro.",
                        "road", ri, nm, end);
                else
                    Add("Suggestion", "Broken connection",
                        $"{nm} {label} matha connect kora nai ({end.X:0},{end.Z:0}). " +
                        "Map-er edge hole thik ache.",
                        "road", ri, nm, end);
            }
        }
        CheckRoadOverlaps(Add);

        // ---------------- prefabs / junctions ----------------
        for (int i = 0; i < _prefabs.Count; i++)
        {
            var pf = _prefabs[i];
            if (pf.Type is not ("Cross" or "T" or "Y" or "Roundabout"))
                Add("Error", "Junction",
                    $"{pf.Name}: prefab type '{pf.Type}' invalid.", "prefab", i, pf.Name, pf.Center);
            if (BadVec(pf.Center) || pf.ArmLength < 4f || pf.RoadWidth < 1f)
                Add("Error", "Junction",
                    $"{pf.Name}: center/arm/width invalid.", "prefab", i, pf.Name, pf.Center);
            CheckTextureRef(pf.CustomTexture, pf.Name + " texture", "prefab", i, pf.Name,
                pf.Center, Add);
            var ends = PrefabArmEnds(pf);
            // Connected = real road approaches touch the centre
            // (or the roundabout ring); arm ends are geometry, not
            // connection points.
            int connected = PrefabApproaches(pf).Count;
            bool anyTouch = _roads.Any(r => r.Nodes.Any(n =>
                n.DistanceTo(pf.Center) < 1.0f ||
                (pf.Type == "Roundabout" &&
                 Math.Abs(n.DistanceTo(pf.Center) -
                     (pf.ArmLength * 0.55f + pf.RoadWidth / 2f)) < 14f)));
            if (!anyTouch) connected = 0;
            int nearMiss = anyTouch ? 0 : ends.Count(e =>
            {
                float d = _roads.SelectMany(r => r.Nodes)
                    .Select(n => n.DistanceTo(e)).DefaultIfEmpty(9999f).Min();
                return d >= 3f && d < 15f;
            });
            if (connected == 0)
                Add("Warning", "Broken connection",
                    $"{pf.Name} ({pf.Type}) at ({pf.Center.X:0},{pf.Center.Z:0}): kono road connect kora nai.",
                    "prefab", i, pf.Name, pf.Center);
            else if (nearMiss > 0)
                Add("Warning", "Broken connection",
                    $"{pf.Name}: {nearMiss} arm-end road theke 3-15m dure (near miss) - snap koro.",
                    "prefab", i, pf.Name, pf.Center);
            else if (connected < ends.Count)
                Add("Suggestion", "Broken connection",
                    $"{pf.Name}: {ends.Count - connected}/{ends.Count} arm faka.",
                    "prefab", i, pf.Name, pf.Center);
        }

        // ---------------- patches / terrains / water / misc ----------------
        for (int i = 0; i < _patches.Count; i++)
        {
            var pa = _patches[i];
            if (BadVec(pa.Center) || pa.SizeX < 2 || pa.SizeZ < 2)
                Add("Warning", "Terrain",
                    $"{pa.Name}: bezier patch khub choto / invalid center.",
                    "patch", i, pa.Name, pa.Center);
            if (pa.Heights == null || pa.Heights.Length != 9 ||
                pa.Heights.Any(BadNum))
                Add("Error", "Terrain",
                    $"{pa.Name}: patch heights invalid (9 value lagbe, NaN na).",
                    "patch", i, pa.Name, pa.Center);
            CheckTextureRef(pa.CustomTexture, pa.Name + " texture", "patch", i,
                pa.Name, pa.Center, Add);
        }
        for (int i = 0; i < _terrains.Count; i++)
        {
            var t = _terrains[i];
            if (BadVec(t.Center) || t.SizeX < 10 || t.SizeZ < 10)
                Add("Warning", "Terrain",
                    $"{t.Name}: terrain khub choto ({t.SizeX:0}x{t.SizeZ:0}m) / invalid center.",
                    "terrain", i, t.Name, t.Center);
            t.EnsureArrays();
            if (t.Heights.Any(BadNum))
                Add("Error", "Terrain", $"{t.Name}: heightfield-e NaN ache.",
                    "terrain", i, t.Name, t.Center);
            int holes = t.Holes?.Count(h => h) ?? 0;
            if (holes > 0)
                Add("Suggestion", "Terrain",
                    $"{t.Name}: {holes} hole cell (cutout) ache - tunnel/bridge niche kina check koro.",
                    "terrain", i, t.Name, t.Center);
        }
        for (int i = 0; i < _waters.Count; i++)
        {
            var w = _waters[i];
            if (BadVec(w.Pos) || w.SizeX < 1 || w.SizeZ < 1)
                Add("Warning", "Water", $"{w.Name}: water size/pos invalid.",
                    "water", i, w.Name, w.Pos);
            if (w.Preset is not ("Pond" or "River" or "Lake" or "Sea"))
                Add("Warning", "Water", $"{w.Name}: preset '{w.Preset}' unknown.",
                    "water", i, w.Name, w.Pos);
        }
        for (int i = 0; i < _triggers.Count; i++)
        {
            var t = _triggers[i];
            if (BadVec(t.Pos) || BadVec(t.Size) ||
                t.Size.X <= 0 || t.Size.Y <= 0 || t.Size.Z <= 0)
                Add("Warning", "Trigger", $"{t.Name}: trigger size/pos invalid.",
                    "trigger", i, t.Name, t.Pos);
        }
        for (int i = 0; i < _signs.Count; i++)
        {
            var s = _signs[i];
            if (BadVec(s.Pos))
                Add("Error", "Sign", $"Sign[{i}] pos NaN.", "sign", i, s.Text);
            if (string.IsNullOrWhiteSpace(s.Text))
                Add("Suggestion", "Sign", $"Sign[{i}] text faka.", "sign", i, s.Text, s.Pos);
            CheckTextureRef(s.TexturePath, $"Sign[{i}] texture", "sign", i, s.Text,
                s.Pos, Add);
        }
        for (int i = 0; i < _crossings.Count; i++)
        {
            var c = _crossings[i];
            if (BadVec(c.Pos) || c.Width < 1 || c.Length < 0.5f)
                Add("Warning", "Crossing", $"Zebra crossing[{i}] size/pos invalid.",
                    "crossing", i, "Zebra crossing", c.Pos);
        }

        // ---------------- assets / materials / dependencies ----------------
        for (int i = 0; i < _placedAssets.Count; i++)
        {
            var placed = _placedAssets[i];
            var def = _assetDefs.FirstOrDefault(d => d.Name == placed.DefName);
            if (def == null)
                Add("Error", "Missing asset",
                    $"Placed asset '{placed.DefName}': library def nai - export-e model asbe na.",
                    "model", i, placed.DefName, placed.Pos);
            else if (!AssetFileExists(def))
                Add("Error", "Missing asset",
                    $"Placed asset '{placed.DefName}': file missing ({def.RelPath}) - Asset Manager theke Relink koro.",
                    "model", i, placed.DefName, placed.Pos);
            if (placed.IsPlaceholder)
                Add("Error", "Missing asset",
                    $"Placed asset '{placed.DefName}' magenta placeholder hoye ache.",
                    "model", i, placed.DefName, placed.Pos);
            if (BadVec(placed.Pos) || BadNum(placed.Scale) || placed.Scale <= 0)
                Add("Error", "Missing asset",
                    $"Placed asset '{placed.DefName}': pos/scale invalid.",
                    "model", i, placed.DefName);
            CheckTextureRef(placed.TexturePath,
                $"Placed '{placed.DefName}' texture", "model", i, placed.DefName,
                placed.Pos, Add);
        }
        foreach (var def in _assetDefs)
        {
            if (!AssetFileExists(def))
            {
                Add("Error", "Missing asset",
                    $"Library asset {def.Name}: file missing ({def.RelPath}) - Asset Manager theke Relink koro.",
                    "", -1, def.Name);
                continue;
            }
            if (AssetVersionState(def) == "changed")
                Add("Warning", "Export dependency",
                    $"Asset {def.Name}: file changed on disk (hash mismatch) - Asset Manager-e Record Hashes koro.",
                    "", -1, def.Name);
            foreach (var (rel, exists, kind) in AssetDependencies(def))
                if (!exists)
                    Add("Error", "Export dependency",
                        $"Asset {def.Name}: {kind} missing: {rel} - export pack-e jabe na.",
                        "", -1, def.Name);
            foreach (var lod in new[] { def.Lod1Name, def.Lod2Name })
                if (!string.IsNullOrEmpty(lod) &&
                    _assetDefs.All(d => d.Name != lod))
                    Add("Warning", "Export dependency",
                        $"Asset {def.Name}: LOD asset '{lod}' library-te nai.",
                        "", -1, def.Name);
        }

        // ---------------- sector boundary outliers ----------------
        var allItems = AllSelItems();
        var positions = allItems.Select(ItemPos).Where(p => !BadVec(p)).ToList();
        if (positions.Count >= 4)
        {
            float cx = positions.Average(p => p.X), cz = positions.Average(p => p.Z);
            // robust spread: median distance from centroid
            var dists = positions
                .Select(p => Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Z - cz) * (p.Z - cz)))
                .OrderBy(d => d).ToList();
            double median = dists[dists.Count / 2];
            double limit = Math.Max(5000, median * 8 + _sectorSize * 4);
            foreach (var it in allItems)
            {
                var p = ItemPos(it);
                if (BadVec(p)) continue;
                double d = Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Z - cz) * (p.Z - cz));
                if (d > limit)
                {
                    int idx = IndexOfSelItem(it);
                    Add("Warning", "Sector boundary",
                        $"{ItemName(it)} map center theke {d / 1000:0.0}km dure " +
                        $"({p.X:0},{p.Z:0}) - bhul kore dure poreche kina check koro " +
                        $"(sector [{Mathf.FloorToInt(p.X / _sectorSize)}," +
                        $"{Mathf.FloorToInt(p.Z / _sectorSize)}]).",
                        it.Kind, idx, ItemName(it), p);
                }
            }
        }

        // ---------------- road connections ----------------
        ValidateConnections((sev, cat, msg, kind, idx, name, pos) =>
            Add(sev, cat, msg, kind, idx, name, pos));
        ValidateNetworkGraph((sev, cat, msg, kind, idx, name, pos) =>
            Add(sev, cat, msg, kind, idx, name, pos));
        ValidateConnectionsExtra((sev, cat, msg, kind, idx, name, pos) =>
            Add(sev, cat, msg, kind, idx, name, pos));

        return issues
            .OrderBy(i => i.Severity == "Error" ? 0 : i.Severity == "Warning" ? 1 : 2)
            .ThenBy(i => i.Category).ToList();
    }

    int IndexOfSelItem(SelItem it) => it.Kind switch
    {
        "road" => _roads.IndexOf((RoadData)it.Obj),
        "prefab" => _prefabs.IndexOf((PrefabData)it.Obj),
        "patch" => _patches.IndexOf((PatchData)it.Obj),
        "model" => _placedAssets.IndexOf((PlacedAsset)it.Obj),
        "sign" => _signs.IndexOf((SignData)it.Obj),
        "trigger" => _triggers.IndexOf((TriggerData)it.Obj),
        "water" => _waters.IndexOf((WaterData)it.Obj),
        "crossing" => _crossings.IndexOf((CrossingData)it.Obj),
        "terrain" => _terrains.IndexOf((TerrainData)it.Obj),
        _ => AllSelItems().Where(x => x.Kind == "box").ToList().IndexOf(it),
    };

    void CheckTextureRef(string rel, string what, string kind, int index,
                         string name, Vector3 pos,
                         Action<string, string, string, string, int, string, Vector3?> add)
    {
        if (string.IsNullOrEmpty(rel)) return;
        string full = Path.Combine(AssetsDir(),
            rel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(full))
            add("Error", "Missing texture",
                $"{what}: texture file missing: {rel}", kind, index, name, pos);
    }

    // Near-parallel overlapping road segments (spatial-hash broad phase so
    // a 20km network stays fast). Crossing at an angle = junction, allowed.
    void CheckRoadOverlaps(
        Action<string, string, string, string, int, string, Vector3?> add)
    {
        const float cell = 60f;
        var grid = new Dictionary<(int, int), List<(int Road, int Seg)>>();
        var segs = new List<(int Road, Vector3 A, Vector3 B)>();
        for (int ri = 0; ri < _roads.Count; ri++)
        {
            var nodes = _roads[ri].Nodes;
            for (int si = 0; si + 1 < nodes.Count; si++)
            {
                if (BadVec(nodes[si]) || BadVec(nodes[si + 1])) continue;
                int id = segs.Count;
                segs.Add((ri, nodes[si], nodes[si + 1]));
                int x0 = Mathf.FloorToInt(Math.Min(nodes[si].X, nodes[si + 1].X) / cell);
                int x1 = Mathf.FloorToInt(Math.Max(nodes[si].X, nodes[si + 1].X) / cell);
                int z0 = Mathf.FloorToInt(Math.Min(nodes[si].Z, nodes[si + 1].Z) / cell);
                int z1 = Mathf.FloorToInt(Math.Max(nodes[si].Z, nodes[si + 1].Z) / cell);
                for (int x = x0; x <= x1; x++)
                    for (int z = z0; z <= z1; z++)
                    {
                        if (!grid.TryGetValue((x, z), out var bucket))
                            grid[(x, z)] = bucket = new();
                        bucket.Add((ri, id));
                    }
            }
        }
        var reported = new HashSet<(int, int)>();
        foreach (var bucket in grid.Values)
            for (int a = 0; a < bucket.Count; a++)
                for (int b = a + 1; b < bucket.Count; b++)
                {
                    var sa = segs[bucket[a].Seg];
                    var sb = segs[bucket[b].Seg];
                    if (sa.Road == sb.Road) continue;
                    var pair = (Math.Min(sa.Road, sb.Road), Math.Max(sa.Road, sb.Road));
                    if (reported.Contains(pair)) continue;
                    // shared endpoint = proper connection, not overlap
                    if (sa.A.DistanceTo(sb.A) < 3f || sa.A.DistanceTo(sb.B) < 3f ||
                        sa.B.DistanceTo(sb.A) < 3f || sa.B.DistanceTo(sb.B) < 3f)
                        continue;
                    var da = new Vector2(sa.B.X - sa.A.X, sa.B.Z - sa.A.Z);
                    var db = new Vector2(sb.B.X - sb.A.X, sb.B.Z - sb.A.Z);
                    if (da.Length() < 0.1f || db.Length() < 0.1f) continue;
                    float cos = Math.Abs(da.Normalized().Dot(db.Normalized()));
                    if (cos < 0.90f) continue; // crossing junction, not overlap
                    float dist = SegSegDistXZ(sa.A, sa.B, sb.A, sb.B);
                    float need = (_roads[sa.Road].Width + _roads[sb.Road].Width) / 2f;
                    float yDiff = Math.Abs((sa.A.Y + sa.B.Y - sb.A.Y - sb.B.Y) / 2f);
                    if (dist < need * 0.75f && yDiff < 4f)
                    {
                        reported.Add(pair);
                        add("Warning", "Overlapping roads",
                            $"{_roads[sa.Road].Name} ar {_roads[sb.Road].Name} pray " +
                            $"ek jaygay overlap korche (segment distance {dist:0.0}m, " +
                            $"width onujayi {need:0.0}m lagbe) - z-fighting / double geometry hobe.",
                            "road", sa.Road, _roads[sa.Road].Name,
                            (sa.A + sa.B) / 2f);
                    }
                }
    }

    static float SegSegDistXZ(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        float PointSeg(Vector3 p, Vector3 s, Vector3 e)
        {
            var ab = new Vector2(e.X - s.X, e.Z - s.Z);
            float len2 = ab.LengthSquared();
            float t = len2 < 0.001f ? 0f : Mathf.Clamp(
                new Vector2(p.X - s.X, p.Z - s.Z).Dot(ab) / len2, 0f, 1f);
            var q = new Vector2(s.X, s.Z) + ab * t;
            return new Vector2(p.X, p.Z).DistanceTo(q);
        }
        return Math.Min(Math.Min(PointSeg(a, c, d), PointSeg(b, c, d)),
                        Math.Min(PointSeg(c, a, b), PointSeg(d, a, b)));
    }

    Dictionary<string, object> ValidationReportDict(List<ValidationIssue> issues) => new()
    {
        ["editor"] = "BD Map Editor", ["version"] = AppVersion,
        ["mapPath"] = _currentMapPath,
        ["generatedUtc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
        ["errors"] = issues.Count(i => i.Severity == "Error"),
        ["warnings"] = issues.Count(i => i.Severity == "Warning"),
        ["suggestions"] = issues.Count(i => i.Severity == "Suggestion"),
        ["valid"] = !issues.Any(i => i.Severity == "Error"),
        ["counts"] = MapInfo(),
        ["issues"] = issues.Select(i => i.ToDict()).ToList(),
    };

    string ValidationReportText(List<ValidationIssue> issues)
    {
        var lines = new List<string>
        {
            $"BD Map Validator Report - BD Map Editor v{AppVersion}",
            $"Map: {(string.IsNullOrEmpty(_currentMapPath) ? "(unsaved)" : _currentMapPath)}",
            $"Roads {_roads.Count}  Prefabs {_prefabs.Count}  Patches {_patches.Count}  " +
            $"Models {_placedAssets.Count}  Terrains {_terrains.Count}  Library {_assetDefs.Count}",
            $"Errors {issues.Count(i => i.Severity == "Error")}  " +
            $"Warnings {issues.Count(i => i.Severity == "Warning")}  " +
            $"Suggestions {issues.Count(i => i.Severity == "Suggestion")}",
            "",
        };
        if (issues.Count == 0) lines.Add("Kono problem nai. Map export-ready.");
        else lines.AddRange(issues.Select(i => i.Line));
        return string.Join("\n", lines);
    }

    // ---------------- Validator dialog UI ----------------
    Panel _validatorPanel;
    ItemList _validatorList;
    Label _validatorSummary;
    List<ValidationIssue> _validatorIssues = new();
    FileDialog _validatorExportDialog;

    void BuildValidatorUi(Control root)
    {
        _validatorPanel = MakePanel(new Rect2(330, 96, 940, 640));
        _validatorPanel.Visible = false;
        root.AddChild(_validatorPanel);
        MakeHeader("BD MAP VALIDATOR - Error / Warning / Suggestion",
            new Vector2(16, 10), _validatorPanel);
        _validatorSummary = MakeLabel("", new Vector2(16, 38), _validatorPanel, 13);
        _validatorSummary.AddThemeColorOverride("font_color", UiAccent);
        MakeLabel("Issue-te DOUBLE-CLICK korle oi object select + camera focus hobe.",
            new Vector2(16, 60), _validatorPanel, 12);
        _validatorList = new ItemList
        {
            Position = new Vector2(16, 84), Size = new Vector2(908, 478),
        };
        _validatorList.AddThemeFontSizeOverride("font_size", 13);
        _validatorPanel.AddChild(_validatorList);
        _validatorList.ItemActivated += idx => FocusValidationIssue((int)idx);
        MakeButton("Re-validate", new Vector2(16, 576), _validatorPanel,
            () => ShowValidatorPro());
        MakeButton("Export Report (.txt/.json)", new Vector2(150, 576),
            _validatorPanel,
            () => _validatorExportDialog.PopupCentered(new Vector2I(820, 520)));
        MakeButton("Close", new Vector2(830, 576), _validatorPanel,
            () => _validatorPanel.Visible = false);

        _validatorExportDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.SaveFile,
            Access = FileDialog.AccessEnum.Filesystem,
            CurrentFile = "validation-report.txt",
            Filters = new[]
            {
                "*.txt ; Validation report (text)",
                "*.json ; Validation report (JSON)",
            },
        };
        _validatorExportDialog.FileSelected += path =>
        {
            try
            {
                if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    File.WriteAllText(path, JsonSerializer.Serialize(
                        ValidationReportDict(_validatorIssues),
                        new JsonSerializerOptions { WriteIndented = true }));
                else
                    File.WriteAllText(path, ValidationReportText(_validatorIssues));
                SetStatus("Validation report exported: " + path);
            }
            catch (Exception ex)
            { SetStatus("Report export FAILED: " + ex.Message); }
        };
        AddChild(_validatorExportDialog);
    }

    void ShowValidatorPro()
    {
        if (_validatorPanel == null) return;
        _validatorIssues = ValidateMapPro();
        _validatorList.Clear();
        foreach (var issue in _validatorIssues)
        {
            int idx = _validatorList.AddItem(issue.Line);
            _validatorList.SetItemCustomFgColor(idx, issue.Severity switch
            {
                "Error" => new Color(1f, 0.45f, 0.45f),
                "Warning" => new Color(1f, 0.8f, 0.4f),
                _ => new Color(0.65f, 0.85f, 1f),
            });
            _validatorList.SetItemTooltip(idx,
                issue.Kind == "" ? issue.Message
                : issue.Message + $"\nDouble-click: {issue.Kind}[{issue.Index}] focus");
        }
        if (_validatorIssues.Count == 0)
            _validatorList.AddItem("Kono problem nai. Map export-ready.");
        int e = _validatorIssues.Count(i => i.Severity == "Error");
        int w = _validatorIssues.Count(i => i.Severity == "Warning");
        int s = _validatorIssues.Count(i => i.Severity == "Suggestion");
        _validatorSummary.Text =
            $"Errors: {e}   Warnings: {w}   Suggestions: {s}   " +
            $"Roads {_roads.Count}  Prefabs {_prefabs.Count}  Models {_placedAssets.Count}  " +
            $"Terrains {_terrains.Count}  Library {_assetDefs.Count}";
        _validatorPanel.Visible = true;
        SetStatus($"Validator: {e} error, {w} warning, {s} suggestion.");
        Breadcrumb($"validate errors={e} warnings={w} suggestions={s}");
    }

    bool FocusValidationIssue(int listIndex)
    {
        if (listIndex < 0 || listIndex >= _validatorIssues.Count) return false;
        var issue = _validatorIssues[listIndex];
        var item = issue.Kind == "" ? null
            : SelItemByKindIndex(issue.Kind, issue.Index);
        if (item != null)
        {
            SetMultiSelection(new[] { item }, announce: false);
            FocusItem(item);
            SetStatus($"Validator -> {ItemName(item)} selected + focused. {issue.Message}");
            return true;
        }
        if (issue.Pos != null && issue.Pos.Length >= 3)
        {
            _camTarget = new Vector3(issue.Pos[0], issue.Pos[1], issue.Pos[2]);
            _camDist = Math.Min(_camDist, 80f);
            UpdateCamera(); UpdateStreaming(true);
            SetStatus("Validator -> camera issue jaygay gelo. " + issue.Message);
            return true;
        }
        SetStatus("Validator: ei issue-r object nai (map-level). " + issue.Message);
        return false;
    }

    // Screenshot demo: seed sample issues (near-miss + duplicate name +
    // missing texture) then open the validator. Editor state only.
    void ShowValidatorDemo()
    {
        if (_roads.Count > 0 && _roads[0].Nodes.Count > 0)
        {
            var end = _roads[0].Nodes[^1];
            _roads.Add(new RoadData
            {
                Name = _roads[0].Name, // duplicate ID on purpose
                Width = 7f, Surface = "Asphalt",
                CustomTexture = "textures_user/__missing_validator_demo.png",
                Nodes = new List<Vector3>
                {
                    end + new Vector3(8, 0, 6), end + new Vector3(90, 0, 40),
                },
            });
            RebuildRoads();
        }
        ShowValidatorPro();
    }
}
