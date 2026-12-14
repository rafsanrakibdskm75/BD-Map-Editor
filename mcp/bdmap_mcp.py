#!/usr/bin/env python3
"""
BD Map Editor MCP server (v2.16.0) - ANY AI can build maps.

Stdio MCP server (JSON-RPC 2.0, newline-delimited), Python 3 stdlib only.
No pip install needed. Works with Claude Desktop, Cursor, VS Code, or any
MCP client - see README.md in this folder for config snippets.

Two modes, automatic:
  1. LIVE  - if BD Map Editor is running, tool calls are forwarded to the
     editor's AI/MCP bridge (127.0.0.1:28765) and applied to the open map
     live, with undo. Status bar shows "MCP ● 28765".
  2. HEADLESS - if the editor is closed, tools edit a .bdmap file directly
     (map.json inside the zip pack). Path: tool arg "map_path", else env
     BDMAP_MAP, else ./bdmap-ai-map.bdmap (created if missing). Open the
     file in the editor later to see / continue the map.

Units are metres. Positions are [x, y, z], y = height (0 = ground).
"""
import hashlib
import json
import math
import os
import socket
import sys
import zipfile
from datetime import datetime, timezone

VERSION = "2.16.0"
BRIDGE_HOST = os.environ.get("BDMAP_BRIDGE_HOST", "127.0.0.1")
BRIDGE_PORT = int(os.environ.get("BDMAP_BRIDGE_PORT", "28765"))

DEFAULT_ASSETS = [
    "bd_busstop", "bd_cone", "bd_divider", "bd_fuelpump", "bd_house",
    "bd_lamp", "bd_mosque", "bd_rickshaw", "bd_shop", "bd_sign",
    "bd_teastall", "bd_tree", "demo_house",
    "ra_atten", "ra_barrel", "ra_barrel3", "ra_bridge_base",
    "ra_bridge_pillar", "ra_cable_barrier", "ra_cone", "ra_green_blinder",
    "ra_krail", "ra_krail_cap", "ra_railing1", "ra_railing2", "ra_railing3",
    "ra_railing4", "ra_railing5", "ra_railing6", "ra_railing7", "ra_railing8",
    "ra_railing9", "ra_road_reflector", "ra_rumble_strip", "ra_sidewalk",
    "ra_sidewalk_cap", "ra_sign_stop", "ra_streetlight_double",
    "ra_streetlight_single", "ra_streetlight_traffic", "ra_suspension_pillar",
    "ra_traffic_light", "ra_tunnel_2l", "ra_tunnel_2l_cap",
    "ra_warning_sign", "ra_warning_sign2", "ra_wbeam",
]
ROAD_PRESETS = {"Village": 4, "Rural": 5, "Local": 6, "District": 7,
                "Regional": 7.5, "National": 14, "Divided": 21}
ROAD_SURFACES = ["Asphalt", "Asphalt HD", "Concrete", "Brick",
                 "Cobblestone", "Dirt"]


def _schema(props, required=None):
    return {"type": "object", "properties": props,
            "required": required or [], "additionalProperties": True}


POS = {"type": "array", "items": {"type": "number"}, "minItems": 2,
       "maxItems": 3, "description": "[x, y, z] in metres, y=height"}
MAP_PATH = {"type": "string",
            "description": "Headless mode only: .bdmap file to edit "
                           "(default env BDMAP_MAP or ./bdmap-ai-map.bdmap)"}

TOOLS = [
    ("get_map_info", "Map summary: counts of roads/prefabs/models/signs, "
     "editor version, quality, streaming, loaded sectors.",
     _schema({"map_path": MAP_PATH})),
    ("list_assets", "List model assets in the library (names for place_model).",
     _schema({"map_path": MAP_PATH})),
    ("create_road", "Create a road through points [[x,y,z],...] (spline curve). "
     "preset: Village/Rural/Local/District/Regional/National/Divided, or width "
     "in metres. surface: Asphalt/Asphalt HD/Concrete/Brick/Cobblestone/Dirt.",
     _schema({"points": {"type": "array", "items": POS, "minItems": 2},
              "name": {"type": "string"}, "width": {"type": "number"},
              "preset": {"type": "string"}, "surface": {"type": "string"},
              "terrainSize": {"type": "number"},
              "vegetation": {"type": "number"},
              "sideObject": {"type": "string"},
              "sideSpacing": {"type": "number"}, "map_path": MAP_PATH},
             ["points"])),
    ("generate_highway", "Generate a long highway from -> to (metres) with a "
     "gentle S-curve. Example: from [0,0,0] to [5000,0,0] = 5 km highway.",
     _schema({"from": POS, "to": POS, "name": {"type": "string"},
              "width": {"type": "number"}, "surface": {"type": "string"},
              "map_path": MAP_PATH}, ["from", "to"])),
    ("add_prefab", "Add a junction prefab: type Cross/T/Y/Roundabout.",
     _schema({"type": {"type": "string"}, "pos": POS,
              "rot": {"type": "number"}, "armLength": {"type": "number"},
              "roadWidth": {"type": "number"},
              "semaphores": {"type": "boolean"},
              "surface": {"type": "string"}, "name": {"type": "string"},
              "map_path": MAP_PATH}, ["pos"])),
    ("add_patch", "Add a bezier terrain patch (grass/soil/concrete/sand).",
     _schema({"pos": POS, "sizeX": {"type": "number"},
              "sizeZ": {"type": "number"}, "rot": {"type": "number"},
              "material": {"type": "string"},
              "vegetation": {"type": "number"},
              "heights": {"type": "array", "items": {"type": "number"}},
              "name": {"type": "string"}, "map_path": MAP_PATH}, ["pos"])),
    ("place_model", "Place a library model (asset name from list_assets, "
     "e.g. bd_house, bd_shop, bd_lamp, ra_traffic_light) at pos.",
     _schema({"asset": {"type": "string"}, "pos": POS,
              "rot": {"type": "number"}, "scale": {"type": "number"},
              "map_path": MAP_PATH}, ["asset", "pos"])),
    ("add_sign", "Add a road sign board with text, e.g. 'Dhaka 10 km'.",
     _schema({"pos": POS, "text": {"type": "string"},
              "rot": {"type": "number"}, "map_path": MAP_PATH}, ["pos"])),
    ("add_trigger", "Add a trigger area: type Area/City/Checkpoint/Garage/FuelStation.",
     _schema({"pos": POS, "name": {"type": "string"},
              "type": {"type": "string"}, "size": POS,
              "rot": {"type": "number"}, "map_path": MAP_PATH}, ["pos"])),
    ("add_water", "Add water: preset Pond/River/Lake/Sea.",
     _schema({"pos": POS, "preset": {"type": "string"},
              "sizeX": {"type": "number"}, "sizeZ": {"type": "number"},
              "rot": {"type": "number"}, "name": {"type": "string"},
              "map_path": MAP_PATH}, ["pos"])),
    ("set_road_texture", "Change a road's surface / custom texture / tint "
     "(#rrggbb) / texture scale. Identify road by name or index.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "surface": {"type": "string"},
              "customTexture": {"type": "string"},
              "tint": {"type": "string"}, "texScale": {"type": "number"},
              "map_path": MAP_PATH})),
    ("set_model_texture", "Change a placed model's texture / tint (#rrggbb) / "
     "texture scale. Identify by index (from list_objects) or asset name.",
     _schema({"index": {"type": "integer"}, "asset": {"type": "string"},
              "texturePath": {"type": "string"}, "tint": {"type": "string"},
              "texScale": {"type": "number"}, "map_path": MAP_PATH})),
    ("move_object", "Move/rotate/scale an object. kind: road/model/sign/"
     "trigger/water/prefab/patch, index from list_objects. For a road, pos "
     "moves the whole road (or one node with nodeIndex).",
     _schema({"kind": {"type": "string"}, "index": {"type": "integer"},
              "road": {"type": "string"}, "nodeIndex": {"type": "integer"},
              "pos": POS, "rot": {"type": "number"},
              "scale": {"type": "number"}, "map_path": MAP_PATH}, ["kind"])),
    ("delete_object", "Delete an object. kind: road/model/sign/trigger/"
     "water/prefab/patch, index from list_objects.",
     _schema({"kind": {"type": "string"}, "index": {"type": "integer"},
              "road": {"type": "string"}, "map_path": MAP_PATH}, ["kind"])),
    ("list_objects", "List every object in the map with kind/index/name/pos.",
     _schema({"map_path": MAP_PATH})),
    ("validate_map", "Validate the map (unconnected road ends, missing "
     "assets, etc). Returns issues list.",
     _schema({"map_path": MAP_PATH})),
    ("save_map", "Save the map to a .bdmap file path.",
     _schema({"path": {"type": "string"}, "map_path": MAP_PATH}, ["path"])),
    ("load_map", "Load a .bdmap file (live editor: replaces open map; "
     "headless: sets the working file and returns its info).",
     _schema({"path": {"type": "string"}}, ["path"])),
    ("export_map", "Export map. format: bdmap/glb/obj/png/json/sectorpack/"
     "unitypack/unrealpack/godotpack. glb/obj/png/packs need the live editor; "
     "bdmap/json work headless.",
     _schema({"format": {"type": "string"}, "path": {"type": "string"},
              "map_path": MAP_PATH}, ["path"])),
    ("screenshot", "Screenshot the live editor viewport to a PNG path "
     "(live editor only).",
     _schema({"path": {"type": "string"}})),
    ("set_quality", "Set editor quality: Low (low-end PC)/Medium/High (live only).",
     _schema({"quality": {"type": "string"}}, ["quality"])),
    ("set_streaming", "Set sector streaming radius: Low 400m/Medium 700m/"
     "High 1200m/Off (live only).",
     _schema({"mode": {"type": "string"}}, ["mode"])),
    ("set_camera", "Move the editor camera target (live only).",
     _schema({"target": POS, "dist": {"type": "number"}}, ["target"])),
    ("set_road_markings", "Road markings: center None/Solid/Dashed/Double, "
     "centerColor/edgeColor White/Yellow, edge on/off, lanes (0=auto by "
     "width), arrows None/Straight/Left/Right + arrowInterval metres, "
     "stopLine before prefab. Road by name or index.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "center": {"type": "string"}, "centerColor": {"type": "string"},
              "edge": {"type": "boolean"}, "edgeColor": {"type": "string"},
              "lanes": {"type": "integer"}, "arrows": {"type": "string"},
              "arrowInterval": {"type": "number"},
              "stopLine": {"type": "boolean"}, "map_path": MAP_PATH})),
    ("add_zebra_crossing", "Add a zebra crossing (stripes across the road). "
     "width = across road metres, length = along road, rot = direction deg.",
     _schema({"pos": POS, "rot": {"type": "number"},
              "width": {"type": "number"}, "length": {"type": "number"},
              "map_path": MAP_PATH}, ["pos"])),
]
TOOL_NAMES = [t[0] for t in TOOLS]


# ---------------------------------------------------------------- live bridge
def try_bridge(command, params):
    """Forward to the running editor. Returns result dict or None if the
    editor is not reachable (caller falls back to headless file editing)."""
    try:
        with socket.create_connection((BRIDGE_HOST, BRIDGE_PORT), timeout=1.5) as s:
            s.settimeout(30)
            payload = json.dumps({"command": command, "params": params}) + "\n"
            s.sendall(payload.encode("utf-8"))
            buf = b""
            while not buf.endswith(b"\n"):
                chunk = s.recv(65536)
                if not chunk:
                    break
                buf += chunk
        reply = json.loads(buf.decode("utf-8"))
        if reply.get("ok"):
            result = reply.get("result")
            if isinstance(result, dict):
                result.setdefault("mode", "live-editor")
            return result
        raise RuntimeError(reply.get("error", "editor bridge error"))
    except (ConnectionRefusedError, TimeoutError, socket.timeout, OSError):
        return None


# ---------------------------------------------------------------- headless .bdmap
def empty_map():
    return {"Version": 2, "Name": "BD Map", "Objects": [], "Roads": [],
            "Patches": [], "Prefabs": [], "AssetDefs": [],
            "PlacedAssets": [], "Signs": [], "Triggers": [], "Waters": [],
            "Crossings": []}


def resolve_map_path(params):
    return (params.get("map_path") or os.environ.get("BDMAP_MAP")
            or os.path.join(os.getcwd(), "bdmap-ai-map.bdmap"))


def read_bdmap(path):
    """Returns (map_dict, asset_entries) where asset_entries preserves the
    packed assets/ files of an existing .bdmap."""
    if not os.path.exists(path):
        return empty_map(), {}
    with open(path, "rb") as f:
        head = f.read(2)
    if head != b"PK":  # old plain-JSON .bdmap
        with open(path, encoding="utf-8") as f:
            return json.load(f), {}
    assets = {}
    with zipfile.ZipFile(path) as z:
        data = json.loads(z.read("map.json").decode("utf-8"))
        for name in z.namelist():
            if name.startswith("assets/") and not name.endswith("/"):
                assets[name] = z.read(name)
    return data, assets


def write_bdmap(path, data, assets):
    map_bytes = json.dumps(data, indent=2).encode("utf-8")
    manifest = {
        "format": "bdmap", "formatVersion": 1, "editor": "BD Map Editor",
        "editorVersion": VERSION,
        "createdUtc": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "mapSha256": hashlib.sha256(map_bytes).hexdigest(),
        "roads": len(data.get("Roads", [])),
        "prefabs": len(data.get("Prefabs", [])),
        "placedAssets": len(data.get("PlacedAssets", [])),
        "assets": sorted(a[len("assets/"):] for a in assets),
    }
    parent = os.path.dirname(os.path.abspath(path))
    os.makedirs(parent, exist_ok=True)
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr("manifest.json", json.dumps(manifest, indent=2))
        z.writestr("map.json", map_bytes)
        for name, blob in assets.items():
            z.writestr(name, blob)


def vec(v, default=(0.0, 0.0, 0.0)):
    if isinstance(v, dict):
        return [float(v.get("x", 0)), float(v.get("y", 0)), float(v.get("z", 0))]
    if isinstance(v, (list, tuple)):
        a = [float(x) for x in v]
        if len(a) >= 3:
            return a[:3]
        if len(a) == 2:
            return [a[0], 0.0, a[1]]
    return list(default)


def road_length(nodes):
    return sum(math.dist(nodes[i], nodes[i - 1]) for i in range(1, len(nodes)))


def map_info(data, path):
    return {"editor": "BD Map Editor", "version": VERSION, "mode": "headless-file",
            "mapPath": path,
            "roads": len(data.get("Roads", [])),
            "prefabs": len(data.get("Prefabs", [])),
            "patches": len(data.get("Patches", [])),
            "placedModels": len(data.get("PlacedAssets", [])),
            "signs": len(data.get("Signs", [])),
            "triggers": len(data.get("Triggers", [])),
            "waters": len(data.get("Waters", [])),
            "crossings": len(data.get("Crossings", [])),
            "libraryAssets": len(data.get("AssetDefs", [])) or len(DEFAULT_ASSETS)}


def new_road(data, name, points, width, surface, p):
    if surface not in ROAD_SURFACES:
        surface = "Asphalt"
    road = {
        "Name": name or f"Road_{len(data['Roads']) + 1:02d}",
        "Width": width, "Nodes": points,
        "TerrainSize": float(p.get("terrainSize", 18)),
        "TerrainProfile": "Plain", "TerrainMaterial": "Grass",
        "SidewalkWidth": 1.5, "VegetationDensity": float(p.get("vegetation", 50)),
        "Railing": bool(p.get("railing", True)),
        "SideObjectName": p.get("sideObject", ""),
        "SideSpacing": float(p.get("sideSpacing", 25)), "SideOffset": 3,
        "SideScale": 1, "SideRotation": 0, "SideMode": "Both",
        "SideFaceRoad": True, "SideJitter": False,
        "Flags": "", "ViewDistance": 800,
        "Bridge": False, "BridgeHeight": 6, "BridgeType": "Beam",
        "RailingType": "W-Beam", "DividerType": "None",
        "Surface": surface, "CustomTexture": "", "Tint": "",
        "TexScale": 1, "TerrainTexture": "", "TerrainTint": "",
        "TerrainTexScale": 1,
        "MarkCenter": "Solid", "MarkCenterColor": "Yellow",
        "MarkEdge": True, "MarkEdgeColor": "White", "MarkLanes": 0,
        "MarkArrows": "None", "MarkArrowInterval": 50, "MarkStopLine": True,
    }
    data["Roads"].append(road)
    return {"name": road["Name"], "index": len(data["Roads"]) - 1,
            "width": width, "surface": surface, "nodes": len(points),
            "length": round(road_length(points), 1), "points": points}


def find_road(data, p):
    idx = p.get("index")
    if isinstance(idx, int) and 0 <= idx < len(data["Roads"]):
        return data["Roads"][idx]
    name = p.get("road") or p.get("name") or ""
    for r in data["Roads"]:
        if r.get("Name", "").lower() == str(name).lower():
            return r
    return None


KIND_LISTS = {"road": "Roads", "prefab": "Prefabs", "patch": "Patches",
              "model": "PlacedAssets", "sign": "Signs",
              "trigger": "Triggers", "water": "Waters",
              "crossing": "Crossings"}


def headless(command, p):
    if command in ("screenshot", "set_quality", "set_streaming", "set_camera"):
        raise RuntimeError(f"{command} needs the live editor running "
                           f"(bridge 127.0.0.1:{BRIDGE_PORT} unreachable). "
                           "BD Map Editor khule abar try koro.")
    path = resolve_map_path(p)
    if command == "load_map":
        load_path = p.get("path", "")
        if not os.path.exists(load_path):
            raise RuntimeError(f"file nai: {load_path}")
        data, _ = read_bdmap(load_path)
        info = map_info(data, load_path)
        info["note"] = "Headless: porer tool call-e map_path hishebe ei path dao, " \
                       "ba BDMAP_MAP env set koro."
        return info
    data, assets = read_bdmap(path)
    for key in ("Objects", "Roads", "Patches", "Prefabs", "AssetDefs",
                "PlacedAssets", "Signs", "Triggers", "Waters", "Crossings"):
        data.setdefault(key, [])

    def save():
        write_bdmap(path, data, assets)

    if command == "get_map_info":
        return map_info(data, path)
    if command == "list_assets":
        defs = data["AssetDefs"]
        if defs:
            return [{"name": d.get("Name"), "category": d.get("Category"),
                     "format": d.get("Format"), "scale": d.get("Scale")}
                    for d in defs]
        return [{"name": n, "category": "Default", "format": "glb", "scale": 1}
                for n in DEFAULT_ASSETS]
    if command == "create_road":
        points = [vec(pt) for pt in p.get("points", [])]
        if len(points) < 2:
            raise RuntimeError("create_road: points-e kompokkhe 2 ta [x,y,z] lagbe")
        width = float(p.get("width") or 0)
        if width <= 0:
            width = ROAD_PRESETS.get(str(p.get("preset", "")).title(), 7)
        result = new_road(data, p.get("name"), points, width,
                          p.get("surface", "Asphalt"), p)
        save()
        result.update(mode="headless-file", mapPath=path)
        return result
    if command == "generate_highway":
        a, b = vec(p.get("from")), vec(p.get("to"))
        length = math.dist(a, b)
        segments = max(2, math.ceil(length / 250))
        direction = [(b[i] - a[i]) / length if length else 0 for i in range(3)]
        side = [-direction[2], 0, direction[0]]
        points = []
        for i in range(segments + 1):
            t = i / segments
            bend = (math.sin(t * math.pi * 2) * min(60.0, length * 0.02)
                    * math.sin(t * math.pi))
            points.append([a[j] + (b[j] - a[j]) * t + side[j] * bend
                           for j in range(3)])
        result = new_road(data, p.get("name") or
                          f"Highway_{len(data['Roads']) + 1:02d}",
                          points, float(p.get("width", 14)),
                          p.get("surface", "Asphalt HD"),
                          {"vegetation": 30, "terrainSize": 22})
        save()
        result.update(mode="headless-file", mapPath=path)
        return result
    if command == "add_prefab":
        pf = {"Name": p.get("name") or f"Prefab_{len(data['Prefabs']) + 1:02d}",
              "Type": p.get("type", "Cross"),
              "Center": vec(p.get("pos") or p.get("center")),
              "RotationY": float(p.get("rot", 0)),
              "ArmLength": float(p.get("armLength", 22)),
              "RoadWidth": float(p.get("roadWidth", 7)),
              "Semaphores": bool(p.get("semaphores", False)),
              "NodeTerrainSize": [10, 10, 10, 10],
              "Surface": p.get("surface", "Asphalt"),
              "CustomTexture": "", "Tint": "", "TexScale": 1}
        data["Prefabs"].append(pf)
        save()
        return {"name": pf["Name"], "index": len(data["Prefabs"]) - 1,
                "pos": pf["Center"], "mode": "headless-file", "mapPath": path}
    if command == "add_patch":
        heights = p.get("heights")
        pa = {"Name": p.get("name") or f"Patch_{len(data['Patches']) + 1:02d}",
              "Center": vec(p.get("pos") or p.get("center")),
              "SizeX": float(p.get("sizeX", 40)),
              "SizeZ": float(p.get("sizeZ", 30)),
              "RotationY": float(p.get("rot", 0)),
              "Heights": heights if isinstance(heights, list) and len(heights) == 9
                         else [0] * 9,
              "MaterialName": p.get("material", "Grass"),
              "Tessellation": 20, "NoisePower": 0,
              "VegetationDensity": float(p.get("vegetation", 40)),
              "CustomTexture": "", "Tint": "", "TexScale": 1}
        data["Patches"].append(pa)
        save()
        return {"name": pa["Name"], "index": len(data["Patches"]) - 1,
                "pos": pa["Center"], "mode": "headless-file", "mapPath": path}
    if command == "place_model":
        asset = str(p.get("asset") or p.get("name") or "")
        known = [d.get("Name") for d in data["AssetDefs"]] or DEFAULT_ASSETS
        match = next((n for n in known if n.lower() == asset.lower()), None)
        if match is None:
            raise RuntimeError(f"unknown asset '{asset}'. list_assets diye naam "
                               f"dekho (e.g. {', '.join(DEFAULT_ASSETS[:5])}...)")
        placed = {"DefName": match, "Pos": vec(p.get("pos")),
                  "RotY": float(p.get("rot", 0)),
                  "Scale": float(p.get("scale", 1)),
                  "TexturePath": "", "Tint": "", "TexScale": 0}
        data["PlacedAssets"].append(placed)
        save()
        return {"asset": match, "index": len(data["PlacedAssets"]) - 1,
                "pos": placed["Pos"], "mode": "headless-file", "mapPath": path}
    if command == "add_sign":
        sign = {"Pos": vec(p.get("pos")), "RotY": float(p.get("rot", 0)),
                "Text": p.get("text", "Sign"), "TexturePath": "",
                "Tint": "", "TexScale": 1}
        data["Signs"].append(sign)
        save()
        return {"index": len(data["Signs"]) - 1, "text": sign["Text"],
                "pos": sign["Pos"], "mode": "headless-file", "mapPath": path}
    if command == "add_trigger":
        t = {"Name": p.get("name") or f"Trigger_{len(data['Triggers']) + 1:02d}",
             "Type": p.get("type", "Area"), "Pos": vec(p.get("pos")),
             "Size": vec(p.get("size"), (20, 6, 20)),
             "RotY": float(p.get("rot", 0))}
        data["Triggers"].append(t)
        save()
        return {"name": t["Name"], "index": len(data["Triggers"]) - 1,
                "pos": t["Pos"], "mode": "headless-file", "mapPath": path}
    if command == "add_water":
        w = {"Name": p.get("name") or f"Water_{len(data['Waters']) + 1:02d}",
             "Preset": p.get("preset", "Pond"), "Pos": vec(p.get("pos")),
             "SizeX": float(p.get("sizeX", 40)),
             "SizeZ": float(p.get("sizeZ", 30)),
             "RotY": float(p.get("rot", 0)),
             "WaveSpeed": 1, "WaveHeight": 0.06}
        data["Waters"].append(w)
        save()
        return {"name": w["Name"], "index": len(data["Waters"]) - 1,
                "pos": w["Pos"], "mode": "headless-file", "mapPath": path}
    if command == "set_road_texture":
        road = find_road(data, p)
        if road is None:
            raise RuntimeError("road not found (name ba index dao)")
        if p.get("surface"):
            road["Surface"] = p["surface"]
        if "customTexture" in p:
            road["CustomTexture"] = p["customTexture"]
        if "tint" in p:
            road["Tint"] = p["tint"]
        if "texScale" in p:
            road["TexScale"] = float(p["texScale"])
        save()
        return {"name": road["Name"], "surface": road.get("Surface"),
                "mode": "headless-file", "mapPath": path}
    if command in ("set_model_texture", "set_model_tint"):
        idx = p.get("index")
        placed = None
        if isinstance(idx, int) and 0 <= idx < len(data["PlacedAssets"]):
            placed = data["PlacedAssets"][idx]
        else:
            asset = str(p.get("asset", "")).lower()
            placed = next((a for a in data["PlacedAssets"]
                           if a.get("DefName", "").lower() == asset), None)
        if placed is None:
            raise RuntimeError("placed model not found (index ba asset dao)")
        if "texturePath" in p:
            placed["TexturePath"] = p["texturePath"]
        if "customTexture" in p:
            placed["TexturePath"] = p["customTexture"]
        if "tint" in p:
            placed["Tint"] = p["tint"]
        if "texScale" in p:
            placed["TexScale"] = float(p["texScale"])
        save()
        return {"asset": placed["DefName"], "tint": placed.get("Tint"),
                "texturePath": placed.get("TexturePath"),
                "mode": "headless-file", "mapPath": path}
    if command == "list_objects":
        out = []
        for i, r in enumerate(data["Roads"]):
            out.append({"kind": "road", "index": i, "name": r.get("Name"),
                        "pos": r["Nodes"][0] if r.get("Nodes") else [0, 0, 0],
                        "length": round(road_length(r.get("Nodes", [])), 1)})
        for kind, key, name_key, pos_key in (
                ("prefab", "Prefabs", "Name", "Center"),
                ("patch", "Patches", "Name", "Center"),
                ("model", "PlacedAssets", "DefName", "Pos"),
                ("sign", "Signs", "Text", "Pos"),
                ("trigger", "Triggers", "Name", "Pos"),
                ("water", "Waters", "Name", "Pos"),
                ("crossing", "Crossings", "Name", "Pos")):
            for i, item in enumerate(data[key]):
                out.append({"kind": kind, "index": i,
                            "name": item.get(name_key), "pos": item.get(pos_key)})
        return out
    if command == "validate_map":
        issues = []
        for r in data["Roads"]:
            if len(r.get("Nodes", [])) < 2:
                issues.append(f"[ERROR] {r.get('Name')}: 2 node-er kom.")
        if not data["Roads"]:
            issues.append("[WARN] Map faka.")
        return {"issues": issues,
                "valid": not any(i.startswith("[ERROR]") for i in issues),
                "mode": "headless-file", "mapPath": path}
    if command == "move_object":
        kind = str(p.get("kind", "model")).lower()
        if kind == "road":
            road = find_road(data, p)
            if road is None:
                raise RuntimeError("road not found")
            pos = vec(p.get("pos"))
            node_idx = p.get("nodeIndex")
            if isinstance(node_idx, int) and 0 <= node_idx < len(road["Nodes"]):
                road["Nodes"][node_idx] = pos
            elif road["Nodes"]:
                delta = [pos[j] - road["Nodes"][0][j] for j in range(3)]
                road["Nodes"] = [[n[j] + delta[j] for j in range(3)]
                                 for n in road["Nodes"]]
            save()
            return {"kind": kind, "name": road["Name"], "pos": pos,
                    "mode": "headless-file", "mapPath": path}
        key = KIND_LISTS.get(kind)
        idx = p.get("index")
        if key is None or not isinstance(idx, int) \
                or not (0 <= idx < len(data[key])):
            raise RuntimeError(f"{kind} index invalid")
        item = data[key][idx]
        if "pos" in p:
            item["Center" if kind in ("prefab", "patch") else "Pos"] = vec(p["pos"])
        if "rot" in p:
            item["RotationY" if kind in ("prefab", "patch") else "RotY"] = float(p["rot"])
        if "scale" in p and kind == "model":
            item["Scale"] = float(p["scale"])
        save()
        return {"kind": kind, "index": idx, "pos": p.get("pos"),
                "mode": "headless-file", "mapPath": path}
    if command == "delete_object":
        kind = str(p.get("kind", "model")).lower()
        if kind == "road":
            road = find_road(data, p)
            if road is None:
                raise RuntimeError("road not found")
            data["Roads"].remove(road)
            save()
            return {"deleted": road["Name"], "kind": kind,
                    "mode": "headless-file", "mapPath": path}
        key = KIND_LISTS.get(kind)
        idx = p.get("index")
        if key is None or not isinstance(idx, int) \
                or not (0 <= idx < len(data[key])):
            raise RuntimeError(f"{kind} index invalid")
        removed = data[key].pop(idx)
        save()
        return {"deleted": removed.get("Name") or removed.get("DefName")
                or removed.get("Text"), "kind": kind, "index": idx,
                "mode": "headless-file", "mapPath": path}
    if command == "set_road_markings":
        road = find_road(data, p)
        if road is None:
            raise RuntimeError("road not found (name ba index dao)")
        for key, field in (("center", "MarkCenter"),
                           ("centerColor", "MarkCenterColor"),
                           ("edgeColor", "MarkEdgeColor"),
                           ("arrows", "MarkArrows")):
            if p.get(key):
                road[field] = p[key]
        if "edge" in p:
            road["MarkEdge"] = bool(p["edge"])
        if "lanes" in p:
            road["MarkLanes"] = int(p["lanes"])
        if "arrowInterval" in p:
            road["MarkArrowInterval"] = float(p["arrowInterval"])
        if "stopLine" in p:
            road["MarkStopLine"] = bool(p["stopLine"])
        save()
        return {"name": road["Name"], "markings": {
                    "center": road.get("MarkCenter"),
                    "centerColor": road.get("MarkCenterColor"),
                    "edge": road.get("MarkEdge"),
                    "lanes": road.get("MarkLanes"),
                    "arrows": road.get("MarkArrows")},
                "mode": "headless-file", "mapPath": path}
    if command == "add_zebra_crossing":
        crossing = {"Pos": vec(p.get("pos")), "RotY": float(p.get("rot", 0)),
                    "Width": float(p.get("width", 7)),
                    "Length": float(p.get("length", 3))}
        data["Crossings"].append(crossing)
        save()
        return {"index": len(data["Crossings"]) - 1, "pos": crossing["Pos"],
                "rot": crossing["RotY"], "width": crossing["Width"],
                "mode": "headless-file", "mapPath": path}
    if command == "save_map":
        target = p.get("path") or path
        write_bdmap(target, data, assets)
        return {"path": target, "bytes": os.path.getsize(target),
                "mode": "headless-file"}
    if command == "export_map":
        fmt = str(p.get("format", "bdmap")).lower()
        target = p.get("path")
        if not target:
            raise RuntimeError("path lagbe")
        if fmt == "json":
            with open(target, "w", encoding="utf-8") as f:
                json.dump(data, f, indent=2)
        elif fmt == "bdmap":
            write_bdmap(target, data, assets)
        else:
            raise RuntimeError(f"export '{fmt}' needs the live editor running "
                               "(bdmap/json headless-e hoy).")
        return {"format": fmt, "path": target,
                "bytes": os.path.getsize(target), "mode": "headless-file"}
    raise RuntimeError(f"unknown tool '{command}'. Tools: {', '.join(TOOL_NAMES)}")


def call_tool(name, params):
    params = params or {}
    # map_path is a headless-only hint; do not forward it to the editor.
    bridge_params = {k: v for k, v in params.items() if k != "map_path"}
    result = try_bridge(name, bridge_params)
    if result is not None:
        return result
    return headless(name, params)


# ---------------------------------------------------------------- MCP stdio
def send(obj):
    sys.stdout.write(json.dumps(obj) + "\n")
    sys.stdout.flush()


def handle(msg):
    method = msg.get("method", "")
    msg_id = msg.get("id")
    params = msg.get("params") or {}
    if method == "initialize":
        return {"jsonrpc": "2.0", "id": msg_id, "result": {
            "protocolVersion": params.get("protocolVersion", "2024-11-05"),
            "capabilities": {"tools": {"listChanged": False}},
            "serverInfo": {"name": "bdmap-mcp", "version": VERSION},
            "instructions": "BD Map Editor tools. Editor khula thakle live "
                            "map-e kaj hobe; bondho thakle .bdmap file-e "
                            "headless edit hobe (map_path arg / BDMAP_MAP).",
        }}
    if method in ("notifications/initialized", "notifications/cancelled"):
        return None
    if method == "ping":
        return {"jsonrpc": "2.0", "id": msg_id, "result": {}}
    if method == "tools/list":
        return {"jsonrpc": "2.0", "id": msg_id, "result": {"tools": [
            {"name": name, "description": desc, "inputSchema": schema}
            for name, desc, schema in TOOLS]}}
    if method == "resources/list":
        return {"jsonrpc": "2.0", "id": msg_id, "result": {"resources": []}}
    if method == "prompts/list":
        return {"jsonrpc": "2.0", "id": msg_id, "result": {"prompts": []}}
    if method == "tools/call":
        name = params.get("name", "")
        args = params.get("arguments") or {}
        try:
            result = call_tool(name, args)
            return {"jsonrpc": "2.0", "id": msg_id, "result": {
                "content": [{"type": "text",
                             "text": json.dumps(result, indent=2)}],
                "isError": False}}
        except Exception as exc:  # tool errors are results, not crashes
            return {"jsonrpc": "2.0", "id": msg_id, "result": {
                "content": [{"type": "text", "text": f"Error: {exc}"}],
                "isError": True}}
    if msg_id is None:
        return None
    return {"jsonrpc": "2.0", "id": msg_id,
            "error": {"code": -32601, "message": f"method not found: {method}"}}


def main():
    # Newline-delimited JSON (MCP stdio). Also tolerate Content-Length
    # framing from generic JSON-RPC clients.
    stream = sys.stdin.buffer
    while True:
        line = stream.readline()
        if not line:
            break
        line = line.strip()
        if not line:
            continue
        if line.lower().startswith(b"content-length:"):
            length = int(line.split(b":", 1)[1])
            while True:  # skip remaining headers
                header = stream.readline()
                if header in (b"\r\n", b"\n", b""):
                    break
            body = stream.read(length)
            msg = json.loads(body.decode("utf-8"))
        else:
            msg = json.loads(line.decode("utf-8"))
        reply = handle(msg)
        if reply is not None:
            send(reply)


if __name__ == "__main__":
    main()
