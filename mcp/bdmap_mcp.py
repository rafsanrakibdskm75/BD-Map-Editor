#!/usr/bin/env python3
"""
BD Map Editor MCP server (v2.18.0) - ANY AI can build maps.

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

Security (professional MCP):
  - Bridge is localhost-only: BDMAP_BRIDGE_HOST values other than
    127.0.0.1/localhost are ignored.
  - Permission: env BDMAP_PERMISSION = ReadOnly | Edit (default) | Full.
    ReadOnly = query tools only. Edit = create/modify; destructive
    tools (delete_object, save/export overwrite) need confirm:true.
    Full = everything. When the live editor is running, ITS permission
    (AI Console toggle) is authoritative and enforced by the editor.
  - File access: headless map/save/export paths must resolve inside
    the working directory, the system temp dir, the BDMAP_MAP folder,
    or BDMAP_ALLOWED_ROOTS (os.pathsep-separated). Traversal outside
    those roots is rejected unless Full/confirm. Extensions checked.
  - Schema validation: required args / types / ranges, clear errors.
  - Audit log: BDMAP_AUDIT_LOG or ./mcp_audit.log (every tool call).
  - undo_action / redo_action work live (editor history) and headless
    (in-process history per map file).
"""
import base64
import gzip
import hashlib
import json
import copy
import struct
import math
import tempfile
import time
import os
import socket
import sys
import zipfile
from datetime import datetime, timezone

VERSION = "2.18.0"
_host = os.environ.get("BDMAP_BRIDGE_HOST", "127.0.0.1")
# Localhost-only, enforced: a non-loopback host is never honoured.
BRIDGE_HOST = _host if _host in ("127.0.0.1", "localhost", "::1") else "127.0.0.1"
PERMISSION = os.environ.get("BDMAP_PERMISSION", "Edit")
if PERMISSION not in ("ReadOnly", "Edit", "Full"):
    PERMISSION = "Edit"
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
              "road": {"type": "string"},
              "confirm": {"type": "boolean",
                          "description": "Required in Edit permission (destructive)"},
              "map_path": MAP_PATH}, ["kind"])),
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
    ("set_object_flags", "Set hierarchy flags on one object: hidden "
     "(invisible in viewport), locked (not selectable/movable), layer "
     "(Default/Roads/Buildings/Vegetation/Props/Custom1/Custom2), group "
     "(group id string, '' = ungroup). kind + index from list_objects. "
     "Only the fields you pass are changed. Works headless on .bdmap.",
     _schema({"kind": {"type": "string"}, "index": {"type": "integer"},
              "hidden": {"type": "boolean"}, "locked": {"type": "boolean"},
              "layer": {"type": "string"}, "group": {"type": "string"},
              "map_path": MAP_PATH}, ["kind", "index"])),
    ("select_objects", "Select objects in the live editor (multi-select). "
     "items: [{kind, index}, ...] from list_objects, or kind + indices. "
     "Locked objects are skipped. Live editor only; headless returns the "
     "requested selection with a note.",
     _schema({"items": {"type": "array", "items": {"type": "object"}},
              "kind": {"type": "string"},
              "indices": {"type": "array", "items": {"type": "integer"}},
              "map_path": MAP_PATH})),
    ("set_road_lanes", "Lane system: lanes/laneCount 0=auto or 1-8, "
     "laneWidth 2.5-4m, shoulderWidth per side, widthFromLanes "
     "(width = lanes*laneWidth + 2*shoulder), arrowsPerLane. "
     "Road by name or index. Works headless.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "lanes": {"type": "integer"}, "laneCount": {"type": "integer"},
              "laneWidth": {"type": "number"},
              "shoulderWidth": {"type": "number"},
              "widthFromLanes": {"type": "boolean"},
              "arrowsPerLane": {"type": "boolean"},
              "map_path": MAP_PATH})),
    ("set_road_bank", "Banking/superelevation: bank/bankAngleDeg -15..15, "
     "autoBank from curvature with smooth transition. Road by name/index.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "bank": {"type": "number"}, "bankAngleDeg": {"type": "number"},
              "autoBank": {"type": "boolean"}, "map_path": MAP_PATH})),
    ("split_road", "Split a road at nodeIndex (middle node) into two "
     "connected roads. Road by name or index.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "nodeIndex": {"type": "integer"}, "map_path": MAP_PATH})),
    ("merge_roads", "Merge two roads whose endpoints are within 30m into "
     "one road. First by index/name, second by otherIndex/other.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "other": {"type": "string"}, "otherIndex": {"type": "integer"},
              "map_path": MAP_PATH})),
    ("add_terrain", "Add a heightfield terrain (sculpt/paint/holes). "
     "size or sizeX/sizeZ metres, resolution = grid vertices per side "
     "(default 65). Works headless.",
     _schema({"pos": POS, "name": {"type": "string"},
              "size": {"type": "number"}, "sizeX": {"type": "number"},
              "sizeZ": {"type": "number"},
              "resolution": {"type": "integer"},
              "resX": {"type": "integer"}, "resZ": {"type": "integer"},
              "rot": {"type": "number"}, "map_path": MAP_PATH}, ["pos"])),
    ("sculpt_terrain", "Sculpt brush dab on a terrain: mode "
     "Raise/Lower/Smooth/Flatten/Hole/Restore, center [x,y,z], radius "
     "metres, strength. Terrain by index/name (default last). "
     "Works headless.",
     _schema({"index": {"type": "integer"}, "name": {"type": "string"},
              "terrain": {"type": "string"}, "mode": {"type": "string"},
              "center": POS, "pos": POS, "radius": {"type": "number"},
              "strength": {"type": "number"},
              "flattenHeight": {"type": "number"},
              "map_path": MAP_PATH})),
    ("paint_terrain", "Paint brush dab: layerName Grass/Soil/Mud/Sand/"
     "Dirt (or layer 0-4), center, radius, strength. Works headless.",
     _schema({"index": {"type": "integer"}, "name": {"type": "string"},
              "terrain": {"type": "string"}, "layerName": {"type": "string"},
              "layer": {"type": "integer"}, "center": POS, "pos": POS,
              "radius": {"type": "number"}, "strength": {"type": "number"},
              "map_path": MAP_PATH})),
    ("modify_road", "Modify an existing road: newName/width/surface/"
     "terrainSize/vegetation/railing/bridge/bridgeHeight/bridgeType/"
     "lanes/laneWidth/bank/points. Road by name or index.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "newName": {"type": "string"}, "width": {"type": "number"},
              "surface": {"type": "string"},
              "terrainSize": {"type": "number"},
              "vegetation": {"type": "number"},
              "railing": {"type": "boolean"},
              "bridge": {"type": "boolean"},
              "bridgeHeight": {"type": "number"},
              "bridgeType": {"type": "string"},
              "lanes": {"type": "integer"},
              "laneWidth": {"type": "number"},
              "bank": {"type": "number"},
              "points": {"type": "array", "items": POS, "minItems": 2},
              "map_path": MAP_PATH})),
    ("create_bridge", "Create a bridge: road segment with deck/railings/"
     "piers. bridgeType Beam/Causeway/Arch/Suspension, bridgeHeight m, "
     "points [[x,y,z],...], width, railingType, dividerType.",
     _schema({"points": {"type": "array", "items": POS, "minItems": 2},
              "name": {"type": "string"}, "width": {"type": "number"},
              "bridgeType": {"type": "string"},
              "bridgeHeight": {"type": "number"},
              "railingType": {"type": "string"},
              "dividerType": {"type": "string"},
              "surface": {"type": "string"}, "map_path": MAP_PATH},
             ["points"])),
    ("create_junction", "Create a junction prefab (alias of add_prefab): "
     "type Cross/T/Y/Roundabout at pos.",
     _schema({"type": {"type": "string"}, "pos": POS,
              "rot": {"type": "number"}, "armLength": {"type": "number"},
              "roadWidth": {"type": "number"},
              "semaphores": {"type": "boolean"},
              "surface": {"type": "string"}, "name": {"type": "string"},
              "map_path": MAP_PATH}, ["pos"])),
    ("place_asset", "Place a library asset (alias of place_model).",
     _schema({"asset": {"type": "string"}, "pos": POS,
              "rot": {"type": "number"}, "scale": {"type": "number"},
              "map_path": MAP_PATH}, ["asset", "pos"])),
    ("modify_terrain", "Modify terrain with a brush (alias of "
     "sculpt_terrain / paint_terrain when layer/layerName given).",
     _schema({"index": {"type": "integer"}, "name": {"type": "string"},
              "terrain": {"type": "string"}, "mode": {"type": "string"},
              "layerName": {"type": "string"},
              "layer": {"type": "integer"},
              "center": POS, "pos": POS,
              "radius": {"type": "number"},
              "strength": {"type": "number"},
              "flattenHeight": {"type": "number"},
              "map_path": MAP_PATH})),
    ("create_water", "Create water (alias of add_water): preset "
     "Pond/River/Lake/Sea.",
     _schema({"pos": POS, "preset": {"type": "string"},
              "sizeX": {"type": "number"}, "sizeZ": {"type": "number"},
              "rot": {"type": "number"}, "name": {"type": "string"},
              "map_path": MAP_PATH}, ["pos"])),
    ("get_selected_objects", "Currently selected objects in the live "
     "editor (kind/index/name/pos/flags). Headless: empty + note.",
     _schema({"map_path": MAP_PATH})),
    ("get_map_statistics", "Map statistics: counts, total road km, "
     "bounds/sectors text, MCP permission + bind info.",
     _schema({"map_path": MAP_PATH})),
    ("undo_action", "Undo the last edit (live editor history, or "
     "headless in-process history).",
     _schema({"map_path": MAP_PATH})),
    ("redo_action", "Redo the last undone edit.",
     _schema({"map_path": MAP_PATH})),
    ("add_marking", "Add a pro road marking entry to a road (separate "
     "editable layer). type: CenterSolid/CenterBroken/DoubleYellow/"
     "DoubleWhite/SolidBroken/NoPassing/EdgeLine/ShoulderLine/"
     "EmergencyLane/LaneDivider/BusLane/CycleLane/GiveWayTriangle/"
     "ArrowStraight/ArrowLeft/ArrowRight/ArrowUTurn/ArrowStraightTurn/"
     "BusStopBox/ParkingLines/SpeedBreaker/SchoolZone/RailwayCrossing/"
     "ZebraCrossing/StopLine. Optional color/side/width/dashOn/dashOff/"
     "offset/startDist/endDist/interval/opacity/worn/reflective/reverse. "
     "Road by name or index. Works headless.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "type": {"type": "string"}, "color": {"type": "string"},
              "side": {"type": "string"}, "width": {"type": "number"},
              "dashOn": {"type": "number"}, "dashOff": {"type": "number"},
              "offset": {"type": "number"}, "startDist": {"type": "number"},
              "endDist": {"type": "number"}, "interval": {"type": "number"},
              "opacity": {"type": "number"}, "worn": {"type": "number"},
              "reflective": {"type": "boolean"},
              "reverse": {"type": "boolean"}, "map_path": MAP_PATH},
             ["type"])),
    ("list_markings", "List pro marking + roadside entries of a road. "
     "Read-only. Road by name or index.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "map_path": MAP_PATH})),
    ("set_roadside", "Add a procedural roadside infra system to a road: "
     "GuardrailWBeam/ConcreteBarrier/SteelBarrier/CableBarrier/"
     "Delineator/RoadStud/FlexibleBollard/SafetyFence/CrashCushion/"
     "StreetLight/KilometerPost/BusShelter/Bench/Dustbin/ConcreteDrain/"
     "Gutter/DrainCover/Culvert/Transformer/ServiceDropCable. Optional side/offset/spacing/density/"
     "jitter/startDist/endDist/replace. Works headless.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "type": {"type": "string"}, "side": {"type": "string"},
              "offset": {"type": "number"}, "spacing": {"type": "number"},
              "density": {"type": "number"}, "jitter": {"type": "number"},
              "startDist": {"type": "number"}, "endDist": {"type": "number"},
              "replace": {"type": "boolean"}, "map_path": MAP_PATH},
             ["type"])),
    ("apply_bd_preset", "Apply a Bangladesh road-class preset "
     "(Village/District/Regional/National/Urban): marking + roadside "
     "set in one call. Road by name or index. Works headless.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "preset": {"type": "string"}, "map_path": MAP_PATH},
             ["preset"])),
    ("paint_scatter", "Paint/scatter placement. mode asset (default): "
     "scatter library asset in disc (asset/radius/count/spacing/seed). "
     "mode Tree/Bush/Grass: vegetation paint area (species/density). "
     "mode village: village cluster. pos required. Works headless.",
     _schema({"pos": POS, "mode": {"type": "string"},
              "asset": {"type": "string"}, "radius": {"type": "number"},
              "count": {"type": "integer"}, "spacing": {"type": "number"},
              "density": {"type": "number"}, "species": {"type": "string"},
              "seed": {"type": "integer"}, "map_path": MAP_PATH},
             ["pos"])),
    ("place_building_row", "Place a row of building models along a road "
     "(side Both/Left/Right, spacing/setback/jitter/seed, assets "
     "comma-list). Individually editable placed assets. Works headless.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "side": {"type": "string"}, "spacing": {"type": "number"},
              "setback": {"type": "number"}, "jitter": {"type": "number"},
              "assets": {"type": "string"}, "seed": {"type": "integer"},
              "map_path": MAP_PATH})),
    ("add_sign_template", "Add a traffic sign template: DirectionBoard/"
     "WarningBend/WarningSchool/WarningCrossing/SpeedLimit/NoEntry/"
     "NoOvertaking/InfoBusStop/InfoHospital/InfoParking. text/text2 "
     "Bangla+English, size/poleHeight/rot. Works headless.",
     _schema({"template": {"type": "string"}, "pos": POS,
              "text": {"type": "string"}, "text2": {"type": "string"},
              "size": {"type": "number"}, "poleHeight": {"type": "number"},
              "rot": {"type": "number"}, "map_path": MAP_PATH},
             ["template", "pos"])),
    ("set_road_type", "Apply road classification preset: Village/"
     "District/Regional/National/Expressway/Urban/Industrial/Concrete/"
     "Service/Access/Bridge/Flyover/Tunnel/Ramp. Sets lane config, "
     "median, shoulders, surface, markings. Works headless.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "roadClass": {"type": "string"}, "map_path": MAP_PATH},
             ["roadClass"])),
    ("set_lane_config", "Set lane configuration Single/TwoWaySingle/"
     "1+1/2+1/2+2/3+3/4+4/6+6/Custom, divided/medianWidth/"
     "medianBarrier/shoulderLeft/shoulderRight, per-lane edit via "
     "laneIndex+laneType/laneWidth/direction/speedLimit/enabled, "
     "autoMarkings. Works headless.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "config": {"type": "string"},
              "divided": {"type": "boolean"},
              "medianWidth": {"type": "number"},
              "medianBarrier": {"type": "boolean"},
              "shoulderLeft": {"type": "number"},
              "shoulderRight": {"type": "number"},
              "laneIndex": {"type": "integer"},
              "laneType": {"type": "string"},
              "laneWidth": {"type": "number"},
              "direction": {"type": "string"},
              "speedLimit": {"type": "integer"},
              "enabled": {"type": "boolean"},
              "autoMarkings": {"type": "boolean"},
              "map_path": MAP_PATH})),
    ("create_connection", "Create road connection: Merge/Diverge/"
     "Acceleration/Deceleration/EntryRamp/ExitRamp/LaneAdd/LaneDrop/"
     "SlipRoad/CollectorDistributor/Flyover/Underpass/TJunction/"
     "YJunction/Cross. road=main, connectingRoad, side Left/Right, "
     "startDistance/laneLength/taperLength/laneWidth. Works headless.",
     _schema({"road": {"type": "string"}, "index": {"type": "integer"},
              "type": {"type": "string"},
              "connectingRoad": {"type": "string"},
              "side": {"type": "string"},
              "startDistance": {"type": "number"},
              "laneLength": {"type": "number"},
              "taperLength": {"type": "number"},
              "laneWidth": {"type": "number"},
              "lateralOffset": {"type": "number"},
              "mergeAngle": {"type": "number"},
              "mainLaneCount": {"type": "integer"},
              "rampLaneCount": {"type": "integer"},
              "mergeTargetLane": {"type": "integer"},
              "accelLaneWidth": {"type": "number"},
              "shoulderWidth": {"type": "number"},
              "mergeStart": {"type": "number"},
              "mergeEnd": {"type": "number"},
              "map_path": MAP_PATH}, ["type"])),
    ("list_connections", "List road connections (merge/diverge/"
     "interchange links). Read-only. Works headless.",
     _schema({"map_path": MAP_PATH})),
    ("connect_endpoints", "Connect two road points/endpoints: "
     "continuous road mesh is generated between them in the editor "
     "(width/elevation interpolated, markings continuous). "
     "fromRoad/fromNode -> toRoad/toNode (node index; middle node = "
     "T-junction). Works headless.",
     _schema({"fromRoad": {"type": "string"},
              "fromNode": {"type": "integer"},
              "toRoad": {"type": "string"},
              "toNode": {"type": "integer"},
              "cornerRadius": {"type": "number"},
              "leftFlare": {"type": "number"},
              "rightFlare": {"type": "number"},
              "leftWidth": {"type": "number"},
              "rightWidth": {"type": "number"},
              "sideMode": {"type": "string",
                           "enum": ["Both", "LeftOnly",
                                    "RightOnly", "None"]},
              "crossingMarkings": {"type": "boolean"},
              "map_path": MAP_PATH}, ["fromRoad", "toRoad"])),
    ("connect_points", "Connect 2-3+ road points/endpoints: ONE "
     "continuous road mesh is generated in the middle connecting "
     "ALL points (shared hub pavement + arm bridges, curb-return "
     "fillets, zebra/guide markings). points=[{road,node, "
     "leftFlare,rightFlare,leftWidth,rightWidth,sideMode}...], "
     "hubRadius 0=auto, cornerRadius, crossingMarkings. "
     "Works headless.",
     _schema({"points": {"type": "array",
                         "items": {"type": "object",
                                   "properties": {
                                       "road": {"type": "string"},
                                       "node": {"type": "integer"},
                                       "leftFlare": {"type": "number"},
                                       "rightFlare": {"type": "number"},
                                       "leftWidth": {"type": "number"},
                                       "rightWidth": {"type": "number"},
                                       "sideMode": {"type": "string"}}}},
              "cornerRadius": {"type": "number"},
              "hubRadius": {"type": "number"},
              "crossingMarkings": {"type": "boolean"},
              "map_path": MAP_PATH}, ["points"])),
    ("get_network_graph", "Road network graph: nodes (endpoints/"
     "junctions), edges (roads with lanes/width/elevation/direction), "
     "disconnected ramp endpoints. Read-only. Works headless.",
     _schema({"map_path": MAP_PATH})),
    ("create_interchange", "Generate interchange preset: Diamond/"
     "Trumpet/Cloverleaf/PartialCloverleaf/Directional/Stack at pos "
     "with size/rot. Roads+ramps+connections, editable after. "
     "Works headless.",
     _schema({"type": {"type": "string"}, "pos": POS,
              "size": {"type": "number"}, "rot": {"type": "number"},
              "map_path": MAP_PATH}, ["type"])),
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


# ---------------------------------------------------------------- security
READ_ONLY_TOOLS = {"get_map_info", "list_assets", "list_objects",
                   "validate_map", "get_selected_objects",
                   "get_map_statistics", "screenshot", "load_map",
                   "list_markings", "list_connections", "get_network_graph"}
DESTRUCTIVE_TOOLS = {"delete_object"}
ALIASES = {"place_asset": "place_model", "create_water": "add_water",
           "create_junction": "add_prefab"}
MUTATING_TOOLS = {
    "create_road", "generate_highway", "add_prefab", "add_patch",
    "add_terrain", "sculpt_terrain", "paint_terrain", "place_model",
    "add_sign", "add_trigger", "add_water", "set_road_texture",
    "set_model_texture", "set_model_tint", "move_object",
    "delete_object", "set_road_markings", "add_zebra_crossing",
    "set_object_flags", "set_road_lanes", "set_road_bank",
    "split_road", "merge_roads", "modify_road", "create_bridge",
    "add_marking", "set_roadside", "apply_bd_preset",
    "paint_scatter", "place_building_row", "add_sign_template",
    "set_road_type", "set_lane_config",
    "create_connection", "create_interchange", "connect_endpoints",
    "connect_points",
}
_HISTORY = {}  # map path -> {"undo": [data...], "redo": [data...]}


def normalize_command(command, params):
    if command == "modify_terrain":
        return ("paint_terrain" if ("layer" in params or
                "layerName" in params or params.get("mode") == "Paint")
                else "sculpt_terrain")
    return ALIASES.get(command, command)


def allowed_roots():
    roots = [os.getcwd(), tempfile.gettempdir()]
    env_map = os.environ.get("BDMAP_MAP")
    if env_map:
        roots.append(os.path.dirname(os.path.abspath(env_map)))
    for extra in os.environ.get("BDMAP_ALLOWED_ROOTS", "").split(os.pathsep):
        if extra.strip():
            roots.append(extra.strip())
    return [os.path.realpath(r) for r in roots]


def check_path(path, exts, confirm=False):
    """File-access restriction. Returns normalized absolute path or
    raises with a clear error. Traversal outside allowed roots is
    rejected unless Full permission / confirm:true."""
    if not path or not isinstance(path, str):
        raise RuntimeError("path lagbe (empty path not allowed)")
    full = os.path.realpath(os.path.abspath(path))
    ext = os.path.splitext(full)[1].lower()
    if exts and ext not in exts:
        raise RuntimeError(
            f"file extension '{ext}' allowed na (allowed: {', '.join(exts)})")
    for root in allowed_roots():
        if full == root or full.startswith(root + os.sep):
            return full
    if PERMISSION == "Full" or confirm:
        return full
    raise RuntimeError(
        "path allowed root-er baire: " + full +
        " | AI file access shudhu working folder, temp, BDMAP_MAP folder "
        "ba BDMAP_ALLOWED_ROOTS-e. Baire likhte BDMAP_PERMISSION=Full "
        "ba confirm:true dao.")


def validate_schema(command, p):
    def num(key, lo, hi):
        if key not in p or p[key] is None:
            return
        v = p[key]
        if isinstance(v, bool) or not isinstance(v, (int, float)):
            raise RuntimeError(f"schema: {command}: '{key}' number hote hobe")
        if math.isnan(v) or math.isinf(v) or v < lo or v > hi:
            raise RuntimeError(
                f"schema: {command}: '{key}' {lo}..{hi} range-e thakte "
                f"hobe (got {v})")

    def pos(key, required=True):
        if key not in p or p[key] is None:
            if required:
                raise RuntimeError(f"schema: {command}: '{key}' required [x,y,z]")
            return
        v = p[key]
        if isinstance(v, dict):
            return
        if (not isinstance(v, (list, tuple)) or not 2 <= len(v) <= 3 or
                any(isinstance(x, bool) or not isinstance(x, (int, float))
                    or math.isnan(x) or abs(x) > 1_000_000 for x in v)):
            raise RuntimeError(
                f"schema: {command}: '{key}' [x,y,z] numbers lagbe")

    if command in ("create_road", "create_bridge"):
        pts = p.get("points")
        if not isinstance(pts, list) or len(pts) < 2:
            raise RuntimeError(
                f"schema: {command}: 'points' kompokkhe 2 ta [x,y,z] lagbe")
        for pt in pts:
            if not isinstance(pt, (list, tuple)) or len(pt) < 2:
                raise RuntimeError(f"schema: {command}: point [x,y,z] lagbe")
        num("width", 1, 60); num("bridgeHeight", 1, 80)
        num("terrainSize", 0, 200); num("vegetation", 0, 100)
    elif command == "generate_highway":
        pos("from"); pos("to"); num("width", 1, 60)
    elif command in ("add_prefab", "add_patch", "add_terrain",
                     "add_sign", "add_trigger", "add_water"):
        pos("pos") if "pos" in p or command != "add_terrain" else pos("center")
        num("sizeX", 1, 5000); num("sizeZ", 1, 5000)
        num("armLength", 4, 200); num("roadWidth", 1, 60)
        num("resolution", 5, 513); num("resX", 5, 513); num("resZ", 5, 513)
    elif command in ("sculpt_terrain", "paint_terrain"):
        num("radius", 0.5, 500); num("strength", -50, 50); num("layer", 0, 4)
    elif command == "place_model":
        if not (p.get("asset") or p.get("name")):
            raise RuntimeError("schema: place_model: 'asset' required")
        pos("pos"); num("scale", 0.01, 100)
    elif command in ("move_object", "delete_object", "set_object_flags"):
        if not p.get("kind"):
            raise RuntimeError(f"schema: {command}: 'kind' required")
    elif command in ("save_map", "load_map", "export_map"):
        if not p.get("path"):
            raise RuntimeError(f"schema: {command}: 'path' required")
    elif command == "set_road_lanes":
        num("lanes", 0, 8); num("laneCount", 0, 8)
        num("laneWidth", 2.5, 4); num("shoulderWidth", 0, 5)
    elif command == "set_road_bank":
        num("bank", -15, 15); num("bankAngleDeg", -15, 15)
    elif command == "paint_scatter":
        pos("pos"); num("radius", 1, 500); num("count", 1, 500)
        num("spacing", 0, 100); num("density", 0.1, 3)
    elif command == "place_building_row":
        num("spacing", 4, 200); num("setback", 0, 60); num("jitter", 0, 20)
    elif command == "add_sign_template":
        if not p.get("template"):
            raise RuntimeError("schema: add_sign_template: 'template' required")
        pos("pos"); num("size", 0.2, 5); num("poleHeight", 1, 12)
    elif command == "modify_road":
        num("width", 1, 60); num("lanes", 0, 8); num("laneWidth", 2.5, 4)
        num("bank", -15, 15); num("bridgeHeight", 1, 80)
    elif command == "create_connection":
        if not p.get("type"):
            raise RuntimeError("schema: create_connection: 'type' required")
        num("startDistance", 0, 100000); num("laneLength", 5, 2000)
        num("taperLength", 5, 1000); num("laneWidth", 1.5, 7)
        num("lateralOffset", 0, 30); num("mergeAngle", 0, 30)
        num("mainLaneCount", 0, 12); num("rampLaneCount", 1, 6)
        num("mergeTargetLane", 0, 11); num("accelLaneWidth", 0, 14)
        num("shoulderWidth", 0, 6); num("mergeStart", 0, 100000)
        num("mergeEnd", 0, 100000)
    elif command == "connect_endpoints":
        if not p.get("fromRoad") or not p.get("toRoad"):
            raise RuntimeError(
                "schema: connect_endpoints: fromRoad/toRoad required")
        num("cornerRadius", 0, 20); num("leftFlare", 0, 25)
        num("rightFlare", 0, 25); num("leftWidth", -3, 8)
        num("rightWidth", -3, 8)
    elif command == "connect_points":
        pts = p.get("points")
        if not isinstance(pts, list) or len(pts) < 2:
            raise RuntimeError(
                "schema: connect_points: 'points' kompokkhe 2 ta "
                "{road,node} lagbe (2-3+ point)")
        for pt in pts:
            if not isinstance(pt, dict) or not (
                    pt.get("road") or pt.get("name")):
                raise RuntimeError(
                    "schema: connect_points: prottek point-e "
                    "'road' lagbe")
        num("cornerRadius", 0, 20); num("hubRadius", 0, 60)
    elif command == "create_interchange":
        if not p.get("type"):
            raise RuntimeError("schema: create_interchange: 'type' required")
        num("size", 120, 900); num("rot", -360, 360)


def permission_check(command, p):
    if PERMISSION == "ReadOnly" and command not in READ_ONLY_TOOLS:
        raise RuntimeError(
            f"permission denied: MCP permission ReadOnly - '{command}' "
            "cholbe na. User BDMAP_PERMISSION=Edit/Full korle parba.")
    if (PERMISSION == "Edit" and command in DESTRUCTIVE_TOOLS
            and not p.get("confirm")):
        raise RuntimeError(
            f"permission denied: '{command}' destructive - Edit "
            "permission-e confirm:true lagbe, ba Full permission. "
            "AI onumoti chara map delete korte parbe na.")


def audit(command, ok, ms, mode):
    try:
        path = os.environ.get("BDMAP_AUDIT_LOG") or os.path.join(
            os.getcwd(), "mcp_audit.log")
        with open(path, "a", encoding="utf-8") as f:
            f.write(f"[{datetime.now():%Y-%m-%d %H:%M:%S}] "
                    f"perm={PERMISSION} tool={command} ok={ok} "
                    f"ms={ms} mode={mode}\n")
    except Exception:
        pass  # audit must never break a tool call


def validate_data(data, path, assets=None):
    """Headless Validator Pro (mirrors the editor categories)."""
    issues = []

    def add(sev, cat, msg, kind="", index=-1, name="", pos=None):
        issues.append({"severity": sev, "category": cat, "message": msg,
                       "kind": kind, "index": index, "name": name,
                       "pos": pos})

    if not data.get("Name"):
        add("Error", "Metadata", "Map name faka.")
    if not data.get("Version"):
        add("Error", "Metadata", "Map version metadata nai.")
    roads = data.get("Roads", [])
    if not roads:
        add("Warning", "Metadata", "Map faka - kono road nai.")
    for key, kind, label in (("Roads", "road", "Road"),
                             ("Prefabs", "prefab", "Prefab"),
                             ("Terrains", "terrain", "Terrain"),
                             ("AssetDefs", "", "Library asset")):
        seen = {}
        for i, item in enumerate(data.get(key, [])):
            nm = str(item.get("Name") or "").strip().lower()
            if nm:
                seen.setdefault(nm, []).append(i)
        for nm, idxs in seen.items():
            if len(idxs) > 1:
                for i in idxs:
                    add("Warning", "Duplicate ID",
                        f"{label} name '{nm}' {len(idxs)} bar ache.",
                        kind, i, nm)
    arm_ends = []
    for pf in data.get("Prefabs", []):
        c = vec(pf.get("Center"))
        arm = float(pf.get("ArmLength", 22))
        rot = math.radians(float(pf.get("RotationY", 0)))
        for dx, dz in ((arm, 0), (-arm, 0), (0, arm), (0, -arm)):
            arm_ends.append([c[0] + dx * math.cos(rot) - dz * math.sin(rot),
                             c[1],
                             c[2] + dx * math.sin(rot) + dz * math.cos(rot)])
    for ri, r in enumerate(roads):
        nm = r.get("Name") or f"Road[{ri}]"
        nodes = r.get("Nodes", [])
        if len(nodes) < 2:
            add("Error", "Spline", f"{nm}: 2 node-er kom.", "road", ri, nm)
            continue
        for ni, n in enumerate(nodes):
            if any(isinstance(x, float) and (math.isnan(x) or math.isinf(x))
                   for x in n):
                add("Error", "Spline", f"{nm} node {ni}: NaN/Infinity.",
                    "road", ri, nm)
            if ni > 0:
                d = math.dist(n, nodes[ni - 1])
                if d < 0.05:
                    add("Error", "Spline",
                        f"{nm} node {ni}: duplicate node ({d:.2f}m).",
                        "road", ri, nm, n)
                elif d < 1:
                    add("Warning", "Spline",
                        f"{nm} node {ni}: ager node khub kache ({d:.2f}m).",
                        "road", ri, nm, n)
        if r.get("Surface") and r["Surface"] not in ROAD_SURFACES:
            add("Warning", "Material",
                f"{nm}: surface '{r['Surface']}' unknown.", "road", ri, nm,
                nodes[0])
        for tex_key in ("CustomTexture", "TerrainTexture"):
            tex = r.get(tex_key)
            if tex and assets is not None and \
                    f"assets/{tex}" not in assets:
                add("Error", "Missing texture",
                    f"{nm}: texture file missing: {tex}", "road", ri, nm,
                    nodes[0])
        if r.get("Bridge"):
            if r.get("BridgeType") not in ("Beam", "Causeway", "Arch",
                                           "Suspension"):
                add("Error", "Bridge",
                    f"{nm}: bridge type '{r.get('BridgeType')}' invalid.",
                    "road", ri, nm, nodes[0])
            if float(r.get("BridgeHeight", 6)) < 3:
                add("Warning", "Bridge",
                    f"{nm}: bridge height kom, niche gari jabe na.",
                    "road", ri, nm, nodes[0])
        for end, label in ((nodes[0], "start"), (nodes[-1], "end")):
            nearest = min(
                [math.dist(end, n) for oi, o in enumerate(roads)
                 if oi != ri for n in o.get("Nodes", [])] +
                [math.dist(end, a) for a in arm_ends] or [9999])
            if nearest < 3:
                continue
            if nearest < 15:
                add("Warning", "Broken connection",
                    f"{nm} {label} matha nearest road/prefab theke "
                    f"{nearest:.1f}m dure - near miss, snap koro.",
                    "road", ri, nm, end)
            else:
                add("Suggestion", "Broken connection",
                    f"{nm} {label} matha connect kora nai.",
                    "road", ri, nm, end)
    # overlapping near-parallel roads (segment distance, coarse)
    def seg_dist(p, a, b):
        ax, az, bx, bz, px, pz = a[0], a[2], b[0], b[2], p[0], p[2]
        dx, dz = bx - ax, bz - az
        t = 0 if dx * dx + dz * dz < 1e-6 else max(
            0, min(1, ((px - ax) * dx + (pz - az) * dz) / (dx * dx + dz * dz)))
        return math.hypot(px - (ax + dx * t), pz - (az + dz * t))

    reported = set()
    for i in range(len(roads)):
        for j in range(i + 1, len(roads)):
            if (i, j) in reported:
                continue
            hit = False
            for a in range(len(roads[i].get("Nodes", [])) - 1):
                for b in range(len(roads[j].get("Nodes", [])) - 1):
                    na, nb = roads[i]["Nodes"][a], roads[i]["Nodes"][a + 1]
                    nc, nd = roads[j]["Nodes"][b], roads[j]["Nodes"][b + 1]
                    if min(math.dist(na, nc), math.dist(na, nd),
                           math.dist(nb, nc), math.dist(nb, nd)) < 3:
                        continue
                    da = (nb[0] - na[0], nb[2] - na[2])
                    db = (nd[0] - nc[0], nd[2] - nc[2])
                    la, lb = math.hypot(*da), math.hypot(*db)
                    if la < 0.1 or lb < 0.1:
                        continue
                    if abs((da[0] * db[0] + da[1] * db[1]) / (la * lb)) < 0.90:
                        continue
                    dist = min(seg_dist(na, nc, nd), seg_dist(nb, nc, nd),
                               seg_dist(nc, na, nb), seg_dist(nd, na, nb))
                    need = (float(roads[i].get("Width", 7)) +
                            float(roads[j].get("Width", 7))) / 2
                    if dist < need * 0.75:
                        add("Warning", "Overlapping roads",
                            f"{roads[i].get('Name')} ar "
                            f"{roads[j].get('Name')} overlap korche "
                            f"(segment distance {dist:.1f}m).",
                            "road", i, roads[i].get("Name"), na)
                        reported.add((i, j))
                        hit = True
                        break
                if hit:
                    break
    defs = {d.get("Name") for d in data.get("AssetDefs", [])}
    known = defs or set(DEFAULT_ASSETS)
    for i, placed in enumerate(data.get("PlacedAssets", [])):
        if placed.get("DefName") not in known:
            add("Error", "Missing asset",
                f"Placed asset '{placed.get('DefName')}': library def nai.",
                "model", i, placed.get("DefName"), placed.get("Pos"))
    for i, pf in enumerate(data.get("Prefabs", [])):
        if pf.get("Type") not in ("Cross", "T", "Y", "Roundabout"):
            add("Error", "Junction",
                f"{pf.get('Name')}: prefab type '{pf.get('Type')}' invalid.",
                "prefab", i, pf.get("Name"), pf.get("Center"))
    order = {"Error": 0, "Warning": 1, "Suggestion": 2}
    issues.sort(key=lambda x: (order[x["severity"]], x["category"]))
    return {
        "editor": "BD Map Editor", "version": VERSION, "mapPath": path,
        "errors": sum(1 for i in issues if i["severity"] == "Error"),
        "warnings": sum(1 for i in issues if i["severity"] == "Warning"),
        "suggestions": sum(1 for i in issues
                           if i["severity"] == "Suggestion"),
        "valid": not any(i["severity"] == "Error" for i in issues),
        "issues": issues,
        "issuesText": [
            f"[{'ERROR' if i['severity'] == 'Error' else 'WARN' if i['severity'] == 'Warning' else 'SUGGEST'}] "
            f"({i['category']}) {i['message']}" for i in issues],
        "mode": "headless-file",
    }



# ---------------------------------------------------------------- headless .bdmap
def empty_map():
    return {"Version": 2, "Name": "BD Map", "Objects": [], "Roads": [],
            "Patches": [], "Prefabs": [], "AssetDefs": [],
            "PlacedAssets": [], "Signs": [], "Triggers": [], "Waters": [],
            "Crossings": [], "Terrains": []}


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
            "terrains": len(data.get("Terrains", [])),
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
        "LaneCount": 0, "LaneWidth": 3.5, "ShoulderWidth": 0,
        "WidthFromLanes": False, "LaneArrowsPerLane": False,
        "BankAngleDeg": 0, "AutoBank": False,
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


MARKING_TYPES = ["CenterSolid", "CenterBroken", "DoubleYellow",
                 "DoubleWhite", "SolidBroken", "NoPassing", "EdgeLine",
                 "ShoulderLine", "EmergencyLane", "LaneDivider",
                 "BusLane", "CycleLane", "GiveWayTriangle",
                 "ArrowStraight", "ArrowLeft", "ArrowRight", "ArrowUTurn",
                 "ArrowStraightTurn", "BusStopBox", "ParkingLines",
                 "SpeedBreaker", "SchoolZone", "RailwayCrossing",
                 "ZebraCrossing", "StopLine"]
ROADSIDE_TYPES = ["GuardrailWBeam", "ConcreteBarrier", "SteelBarrier",
                  "CableBarrier", "Delineator", "RoadStud",
                  "FlexibleBollard", "SafetyFence", "CrashCushion",
                  "StreetLight", "KilometerPost", "BusShelter", "Bench",
                  "Dustbin", "ConcreteDrain", "Gutter", "DrainCover",
                  "Culvert", "Transformer", "ServiceDropCable"]
BD_PRESETS = ["Village", "District", "Regional", "National", "Urban"]


def _entry_id():
    import uuid
    return uuid.uuid4().hex[:8]


def default_marking(type_):
    if type_ not in MARKING_TYPES:
        raise RuntimeError(f"unknown marking type '{type_}'. Types: "
                           + ", ".join(MARKING_TYPES))
    m = {"Id": _entry_id(), "Type": type_, "Color": "White",
         "Side": "Both", "Width": 0.16, "DashOn": 3, "DashOff": 3,
         "Offset": 0, "StartDist": 0, "EndDist": 0, "Interval": 50,
         "Scale": 1, "Opacity": 1, "Worn": 0.25, "Reflective": False,
         "Reverse": False}
    tweaks = {
        "CenterSolid": {"DashOff": 0},
        "CenterBroken": {"DashOff": 4.5},
        "DoubleYellow": {"Color": "Yellow", "DashOff": 0, "Width": 0.14},
        "DoubleWhite": {"DashOff": 0, "Width": 0.14},
        "SolidBroken": {"Color": "Yellow"},
        "NoPassing": {"Color": "Yellow", "DashOff": 0, "Width": 0.14},
        "EdgeLine": {"DashOff": 0, "Width": 0.18},
        "ShoulderLine": {"DashOff": 0, "Width": 0.15},
        "EmergencyLane": {"Width": 2.2, "DashOff": 0, "Opacity": 0.55},
        "LaneDivider": {"DashOff": 4.5, "Width": 0.14},
        "BusLane": {"Color": "Red", "Width": 3.2, "DashOff": 0,
                    "Opacity": 0.75, "Side": "Left"},
        "CycleLane": {"Color": "Green", "Width": 1.6, "DashOff": 0,
                      "Opacity": 0.8},
        "GiveWayTriangle": {"Interval": 0},
        "BusStopBox": {"Color": "Yellow", "Interval": 0, "Side": "Left"},
        "ParkingLines": {"Interval": 5.5, "Side": "Right"},
        "SpeedBreaker": {"Color": "Yellow", "Interval": 0},
        "SchoolZone": {"Color": "Yellow", "Interval": 0},
        "RailwayCrossing": {"Interval": 0},
        "ZebraCrossing": {"Interval": 0},
        "StopLine": {"Interval": 0},
    }
    m.update(tweaks.get(type_, {}))
    return m


def default_roadside(type_):
    if type_ not in ROADSIDE_TYPES:
        raise RuntimeError(f"unknown roadside type '{type_}'. Types: "
                           + ", ".join(ROADSIDE_TYPES))
    e = {"Id": _entry_id(), "Type": type_, "Side": "Both",
         "Offset": 1.2, "Spacing": 4, "StartDist": 0, "EndDist": 0,
         "Density": 1, "Jitter": 0, "RandomScale": 0,
         "RandomRotation": 0, "HeightOffset": 0, "Scale": 1}
    tweaks = {
        "GuardrailWBeam": {"Offset": 1.0},
        "ConcreteBarrier": {"Spacing": 2, "Offset": 0.8},
        "SteelBarrier": {"Offset": 1.0},
        "CableBarrier": {"Spacing": 3},
        "Delineator": {"Spacing": 25, "Offset": 0.9},
        "RoadStud": {"Spacing": 12, "Offset": -0.35},
        "FlexibleBollard": {"Spacing": 8, "Offset": 0.5},
        "SafetyFence": {"Spacing": 3, "Offset": 2.5},
        "CrashCushion": {"Spacing": 0, "Offset": 0.8, "Side": "Right"},
        "StreetLight": {"Spacing": 35, "Offset": 1.4},
        "KilometerPost": {"Spacing": 1000, "Offset": 1.6, "Side": "Left"},
        "BusShelter": {"Spacing": 400, "Offset": 2.2, "Side": "Left"},
        "Bench": {"Spacing": 120, "Offset": 2.0},
        "Dustbin": {"Spacing": 150, "Offset": 1.8},
        "ConcreteDrain": {"Spacing": 0, "Offset": 1.1},
        "Gutter": {"Spacing": 0, "Offset": 0.35},
        "DrainCover": {"Spacing": 2.2, "Offset": 1.1},
        "Culvert": {"Spacing": 0, "Offset": 0},
        "Transformer": {"Spacing": 150, "Offset": 2.6, "Side": "Right"},
        "ServiceDropCable": {"Spacing": 42, "Offset": 2.2},
    }
    e.update(tweaks.get(type_, {}))
    return e


ROAD_CLASSES = ["Village", "District", "Regional", "National",
                "Expressway", "Urban", "Industrial", "Concrete",
                "Service", "Access", "Bridge", "Flyover", "Tunnel",
                "Ramp"]
LANE_CONFIGS = ["Single", "TwoWaySingle", "1+1", "2+1", "2+2",
                "3+3", "4+4", "6+6", "Custom"]
LANE_TYPES = ["Driving", "Overtaking", "Slow", "Fast", "Bus", "BRT",
              "Bicycle", "Motorcycle", "Parking", "Emergency",
              "Acceleration", "Deceleration", "Merging", "Exit",
              "Entry", "Turning", "UTurn", "Truck"]
LANE_WIDTHS = {"Bicycle": 1.5, "Motorcycle": 2.0, "Parking": 2.5,
               "Emergency": 2.5, "Bus": 3.5, "BRT": 3.5,
               "Truck": 3.75, "Fast": 3.75, "Overtaking": 3.75,
               "Slow": 3.25}
# class -> (config, divided, median, shoulder, surface, speed)
ROAD_CLASS_PRESETS = {
    "Village": ("TwoWaySingle", False, 0, 0.5, "Brick", 30),
    "District": ("1+1", False, 0, 1.0, "Asphalt", 50),
    "Regional": ("1+1", False, 0, 1.5, "Asphalt", 70),
    "National": ("2+2", True, 2.0, 2.0, "Asphalt", 80),
    "Expressway": ("3+3", True, 3.0, 2.5, "Asphalt HD", 100),
    "Urban": ("2+2", False, 0, 0.5, "Asphalt", 40),
    "Industrial": ("1+1", False, 0, 1.5, "Concrete", 40),
    "Concrete": ("1+1", False, 0, 0.75, "Concrete", 50),
    "Service": ("1+1", False, 0, 0.5, "Asphalt", 30),
    "Access": ("Single", False, 0, 0.5, "Dirt", 20),
    "Bridge": ("1+1", False, 0, 1.0, "Concrete", 60),
    "Flyover": ("2+2", True, 1.5, 1.5, "Concrete", 70),
    "Tunnel": ("1+1", True, 1.0, 1.0, "Concrete", 60),
    "Ramp": ("Single", False, 0, 1.0, "Asphalt", 40),
}


def make_lane(lane_type, direction, speed=60):
    return {"Type": lane_type,
            "Width": LANE_WIDTHS.get(lane_type, 3.5),
            "Direction": direction, "SpeedLimit": speed,
            "Enabled": True, "Color": ""}


def lanes_for_config(cfg, speed=60):
    counts = {"Single": (1, 0), "1+1": (1, 1), "2+1": (2, 1),
              "2+2": (2, 2), "3+3": (3, 3), "4+4": (4, 4),
              "6+6": (6, 6)}
    if cfg == "TwoWaySingle":
        return [{"Type": "Driving", "Width": 3.0, "Direction": "Both",
                 "SpeedLimit": min(speed, 30), "Enabled": True,
                 "Color": ""}]
    fwd, bwd = counts.get(cfg, (1, 1))
    return ([make_lane("Driving", "Forward", speed)] * 0
            + [make_lane("Driving", "Forward", speed)
               for _ in range(fwd)]
            + [make_lane("Driving", "Backward", speed)
               for _ in range(bwd)])


def cross_width(road):
    lanes = road.get("Lanes") or []
    if not lanes:
        return float(road.get("Width") or 7)
    sl = road.get("ShoulderLeft")
    sr = road.get("ShoulderRight")
    base = float(road.get("ShoulderWidth") or 0)
    w = (base if sl is None or sl < 0 else sl) \
        + (base if sr is None or sr < 0 else sr) \
        + sum(float(l["Width"]) for l in lanes if l.get("Enabled", True))
    if road.get("Divided"):
        w += float(road.get("MedianWidth") or 0)
    return max(1.5, w)


def apply_road_class_headless(road, cls):
    cfg, div, median, shoulder, surface, speed = \
        ROAD_CLASS_PRESETS[cls]
    road["RoadClass"] = cls
    road["LaneConfig"] = cfg
    road["Divided"] = div
    road["MedianWidth"] = median
    road["MedianBarrier"] = bool(div and cls in ("Expressway",
                                                  "Flyover"))
    road["ShoulderWidth"] = shoulder
    road["ShoulderLeft"] = shoulder
    road["ShoulderRight"] = shoulder
    road["Surface"] = surface
    road["Lanes"] = lanes_for_config(cfg, speed)
    if cls == "Urban":
        road["SidewalkWidth"] = max(
            float(road.get("SidewalkWidth") or 0), 2)
        road["CurbWidth"] = 0.25
        road["DrainageWidth"] = 0.6
        road["BusBayWidth"] = 3
        road["Lanes"].insert(0, make_lane("Bicycle", "Forward"))
        road["Lanes"].append(make_lane("Parking", "Backward"))
        road["LaneConfig"] = "Custom"
    if cls == "Industrial":
        for lane in road["Lanes"]:
            lane["Type"] = "Truck"
            lane["Width"] = LANE_WIDTHS["Truck"]
    if cls == "Village":
        for lane in road["Lanes"]:
            lane["Width"] = 2.75
    if cls in ("Bridge", "Flyover"):
        road["Bridge"] = True
    if cls in BD_PRESETS:
        marks, side = bd_preset_entries(cls)
        road["Markings"] = marks
        road["Roadside"] = side
    road["LaneCount"] = len(road["Lanes"])
    road["MarkLanes"] = min(12, len(road["Lanes"]))
    road["WidthFromLanes"] = True
    road["Width"] = cross_width(road)



CONNECTION_TYPES = ["Merge", "Diverge", "Acceleration", "Deceleration",
                    "EntryRamp", "ExitRamp", "LaneAdd", "LaneDrop",
                    "SlipRoad", "CollectorDistributor", "Flyover",
                    "Underpass", "TJunction", "YJunction", "Cross",
                    "EndpointBridge"]
INTERCHANGE_TYPES = ["Diamond", "Trumpet", "Cloverleaf",
                     "PartialCloverleaf", "Directional", "Stack"]


def make_connection(type_, main, connecting, side, start, lane_len,
                    taper, lane_width=3.5, lateral=0.0, angle=4.0,
                    main_lanes=0, ramp_lanes=1, target_lane=0,
                    accel_width=0.0, shoulder=0.0, merge_start=0.0,
                    merge_end=0.0):
    return {"Id": _entry_id(), "Type": type_, "MainRoad": main,
            "ConnectingRoad": connecting or "",
            "Side": "Left" if side == "Left" else "Right",
            "StartDistance": float(start), "LaneLength": float(lane_len),
            "TaperLength": float(taper), "MergeAngle": float(angle),
            "LateralOffset": float(lateral),
            "LaneWidth": float(lane_width),
            "MainLaneCount": int(main_lanes),
            "RampLaneCount": max(1, int(ramp_lanes)),
            "MergeTargetLane": int(target_lane),
            "AccelLaneWidth": float(accel_width),
            "ShoulderWidth": float(shoulder),
            "MergeStart": float(merge_start),
            "MergeEnd": float(merge_end)}


def create_interchange_headless(data, type_, centre, size=260.0, rot=0.0):
    """Mirror of editor CreateInterchange (simplified geometry)."""
    if type_ not in INTERCHANGE_TYPES:
        raise RuntimeError(f"unknown interchange '{type_}'. Types: "
                           + ", ".join(INTERCHANGE_TYPES))
    s = max(120.0, min(900.0, float(size)))
    half = s / 2.0
    tag = f"{type_}_{_entry_id()[:4]}"
    a = math.radians(rot)

    def P(x, y, z):
        return [centre[0] + x * math.cos(a) - z * math.sin(a),
                centre[1] + y,
                centre[2] + x * math.sin(a) + z * math.cos(a)]

    roads_before = len(data["Roads"])
    conns = data.setdefault("Connections", [])
    conn_before = len(conns)

    def add_road(suffix, nodes, width, cls, bridge=False):
        info = new_road(data, f"{tag}_{suffix}", nodes, width,
                        "Asphalt", {})
        road = data["Roads"][-1]
        apply_road_class_headless(road, cls)
        road["Width"] = width  # keep ramp endpoints on road edges
        if bridge:
            road["Bridge"] = True
            road["BridgeHeight"] = 6.5
            road["TerrainSize"] = 0
        return road

    main = add_road("Main", [P(-half, 0, 0), P(0, 0, 0), P(half, 0, 0)],
                    20, "National")
    cross_bridge = type_ in ("Diamond", "Cloverleaf",
                             "PartialCloverleaf", "Directional", "Stack")
    cross_y = 13.0 if type_ == "Stack" else 6.5 if cross_bridge else 0.0
    if type_ == "Trumpet":
        cross_nodes = [P(0, 6.5, -half * 0.15), P(0, 6.5, -half * 0.55),
                       P(0, 0, -half)]
    else:
        cross_nodes = [P(0, 0, -half), P(0, cross_y, -s * 0.18),
                       P(0, cross_y, 0), P(0, cross_y, s * 0.18),
                       P(0, 0, half)]
    cross = add_road("Cross", cross_nodes, 14,
                     "Expressway" if type_ == "Stack" else "Regional",
                     bridge=cross_bridge or type_ == "Trumpet")

    def ramp(suffix, nodes, conn_type, side, start, bridge=False):
        r = add_road(suffix, nodes, 7, "Ramp", bridge)
        conns.append(make_connection(conn_type, main["Name"], r["Name"],
                                     side, min(start, s - 115), 50, 30))
        return r

    def arc(cx, cz, radius, start_deg, sweep, y0, y1, steps=12):
        pts = []
        for i in range(steps + 1):
            t = i / steps
            ang = math.radians(start_deg + sweep * t)
            pts.append(P(cx + math.cos(ang) * radius, y0 + (y1 - y0) * t,
                         cz + math.sin(ang) * radius))
        return pts

    q = s * 0.32
    if type_ == "Diamond":
        ramp("RampNE", [P(q, 0, -14), P(q * .45, 3, -q * .6), P(10, 6.5, -q)],
             "Deceleration", "Left", half + q * .4)
        ramp("RampNW", [P(-q, 0, -14), P(-q * .45, 3, -q * .6), P(-10, 6.5, -q)],
             "Acceleration", "Left", half - q)
        ramp("RampSE", [P(q, 0, 14), P(q * .45, 3, q * .6), P(10, 6.5, q)],
             "Acceleration", "Right", half + 10)
        ramp("RampSW", [P(-q, 0, 14), P(-q * .45, 3, q * .6), P(-10, 6.5, q)],
             "Deceleration", "Right", half - q * .6)
    elif type_ == "Trumpet":
        ramp("Loop", arc(s * .16, -s * .16, s * .16, 90, 270, 6.5, 0, 14),
             "Acceleration", "Left", half - s * .1, bridge=True)
        ramp("RampIn", [P(-q, 0, -14), P(-q * .4, 3, -q * .55),
                        P(-8, 6.5, -q * .8)],
             "Deceleration", "Left", half - q * .5)
        ramp("RampOut", [P(q, 0, 14), P(q * .4, 3, q * .5),
                         P(14, 6.5, -q * .35)],
             "Acceleration", "Right", half + 10)
    elif type_ in ("Cloverleaf", "PartialCloverleaf"):
        # repaired mirror: endpoints exact on main/cross edges
        loops = 4 if type_ == "Cloverleaf" else 2
        corners = [(1, -1, "Left"), (-1, -1, "Left"),
                   (1, 1, "Right"), (-1, 1, "Right")]
        reach = min(half - 25, s * 0.35)
        def cross_y(az):
            flat = s * 0.18
            return 6.5 if az <= flat else 0.0 if az >= half else \
                6.5 * (half - az) / (half - flat)
        def bez(a, c1, c2, b, steps=9):
            pts = []
            for k in range(steps + 1):
                t = k / steps; u = 1 - t
                x = u**3*a[0] + 3*u*u*t*c1[0] + 3*u*t*t*c2[0] + t**3*b[0]
                z = u**3*a[2] + 3*u*u*t*c1[2] + 3*u*t*t*c2[2] + t**3*b[2]
                y = a[1] + (b[1] - a[1]) * (t*t*(3-2*t))
                pts.append(P(x, y, z))
            pts[0] = P(*a); pts[-1] = P(*b)
            return pts
        for i, (sx, sz, side) in enumerate(corners):
            yb = cross_y(reach)
            ramp(f"Outer{i}", bez((sx*reach, 0, sz*10),
                 (sx*(reach+32), 0, sz*30),
                 (sx*30, yb, sz*(reach+32)),
                 (sx*5, yb, sz*reach)),
                 "Deceleration", side, max(0, half + sx*reach - 110))
            ad = reach * 0.84
            ya = cross_y(ad)
            if i < loops:
                cu = cv = s * 0.173; r = s * 0.12
                local = []
                arc_start = (cu + r*math.cos(math.radians(120)),
                             cv + r*math.sin(math.radians(120)))
                for k in range(5):
                    t = k/4; u = 1-t
                    aL = (5, ad); c1 = (8, ad-32)
                    c2 = (arc_start[0]-14, arc_start[1]+4)
                    local.append((u**3*aL[0]+3*u*u*t*c1[0]
                                  +3*u*t*t*c2[0]+t**3*arc_start[0],
                                  u**3*aL[1]+3*u*u*t*c1[1]
                                  +3*u*t*t*c2[1]+t**3*arc_start[1]))
                for k in range(1, 15):
                    ang = math.radians(120 + 210*k/14)
                    local.append((cu + r*math.cos(ang),
                                  cv + r*math.sin(ang)))
                arc_end = local[-1]
                for k in range(1, 5):
                    t = k/4; u = 1-t
                    c1 = (arc_end[0]+4, arc_end[1]-14)
                    c2 = (ad-32, 13); bL = (ad, 10)
                    local.append((u**3*arc_end[0]+3*u*u*t*c1[0]
                                  +3*u*t*t*c2[0]+t**3*bL[0],
                                  u**3*arc_end[1]+3*u*u*t*c1[1]
                                  +3*u*t*t*c2[1]+t**3*bL[1]))
                pts = []
                for k, (uu, vv) in enumerate(local):
                    t = k/(len(local)-1)
                    pts.append(P(sx*uu, ya*(1-t*t*(3-2*t)), sz*vv))
                pts[0] = P(sx*5, ya, sz*ad)
                pts[-1] = P(sx*ad, 0, sz*10)
                ramp(f"Loop{i}", pts, "Acceleration", side,
                     max(0, half + sx*ad - 110))
            else:
                ramp(f"Ramp{i}", bez((sx*ad, 0, sz*10),
                     (sx*(ad+30), 0, sz*28), (sx*28, ya, sz*(ad+30)),
                     (sx*5, ya, sz*ad)),
                     "Acceleration", side, max(0, half + sx*ad - 110))
    else:  # Directional / Stack
        heights = [6.5, 13, 19.5, 26] if type_ == "Stack" \
            else [6.5, 9, 6.5, 9]
        quads = [(1, -1, "Left"), (-1, 1, "Right"),
                 (-1, -1, "Left"), (1, 1, "Right")]
        for i, (sx, sz, side) in enumerate(quads):
            h = heights[i]
            ramp(f"Fly{i}", [P(sx * q * 1.15, 0, sz * 13),
                             P(sx * q * .75, h * .55, sz * q * .42),
                             P(sx * q * .28, h, sz * q * .78),
                             P(sx * 9, h, sz * q * 1.05)],
                 "Deceleration" if i % 2 == 0 else "Acceleration",
                 side, half + sx * q * .55, bridge=True)
        if type_ == "Stack":
            conns.append(make_connection("Flyover", main["Name"],
                                         cross["Name"], "Right", half,
                                         80, 40))
    return len(data["Roads"]) - roads_before, len(conns) - conn_before


def bd_preset_entries(preset):
    """Mirror of editor ApplyBdPreset entry sets."""
    def M(t, **kw):
        m = default_marking(t)
        m.update(kw)
        return m

    def R(t, **kw):
        e = default_roadside(t)
        e.update(kw)
        return e

    if preset == "Village":
        return ([M("CenterBroken", DashOff=6), M("EdgeLine")],
                [R("ConcreteDrain"), R("Delineator", Spacing=50)])
    if preset == "District":
        return ([M("CenterBroken"), M("EdgeLine"), M("LaneDivider")],
                [R("RoadStud"), R("Delineator"), R("GuardrailWBeam")])
    if preset == "Regional":
        return ([M("CenterBroken"), M("EdgeLine"), M("LaneDivider"),
                 M("ArrowStraight", Interval=80)],
                [R("GuardrailWBeam"), R("KilometerPost"),
                 R("Delineator"), R("RoadStud")])
    if preset == "National":
        return ([M("DoubleYellow"), M("EdgeLine"), M("LaneDivider"),
                 M("ShoulderLine"), M("ArrowStraight", Interval=100)],
                [R("GuardrailWBeam"), R("RoadStud"), R("KilometerPost"),
                 R("StreetLight"), R("CrashCushion")])
    # Urban
    return ([M("CenterSolid"), M("EdgeLine"), M("LaneDivider"),
             M("CycleLane"), M("ArrowStraightTurn", Interval=40),
             M("ZebraCrossing", StartDist=30),
             M("StopLine", StartDist=26),
             M("GiveWayTriangle", StartDist=22),
             M("ParkingLines"), M("BusStopBox", StartDist=55)],
            [R("StreetLight", Spacing=28), R("BusShelter"),
             R("Dustbin"), R("Gutter")])


KIND_LISTS = {"road": "Roads", "prefab": "Prefabs", "patch": "Patches",
              "model": "PlacedAssets", "sign": "Signs",
              "trigger": "Triggers", "water": "Waters",
              "crossing": "Crossings", "box": "Objects",
              "terrain": "Terrains"}
PAINT_LAYERS = ["Grass", "Soil", "Mud", "Sand", "Dirt"]


# ------------------------------------------------------- terrain (Phase 4)
# Same encoding as the editor DTO: gzip+base64 of float32 heights,
# 5 paint bytes/vertex (layer-major), hole cells as a bitset.
def _pack(raw):
    return base64.b64encode(gzip.compress(raw)).decode("ascii")


def _unpack(text):
    if not text:
        return b""
    try:
        return gzip.decompress(base64.b64decode(text))
    except Exception:
        return b""


def new_terrain(data, p):
    size_x = float(p.get("sizeX") or p.get("size") or 120)
    size_z = float(p.get("sizeZ") or p.get("size") or 120)
    res_x = max(5, min(513, int(p.get("resX") or p.get("resolution") or 65)))
    res_z = max(5, min(513, int(p.get("resZ") or p.get("resolution") or 65)))
    n = res_x * res_z
    paint = bytearray(n * 5)
    for i in range(n):
        paint[i] = 255  # grass
    t = {"Name": p.get("name") or f"Terrain_{len(data['Terrains']) + 1:02d}",
         "Center": vec(p.get("pos") or p.get("center")),
         "SizeX": size_x, "SizeZ": size_z, "ResX": res_x, "ResZ": res_z,
         "RotationY": float(p.get("rot", 0)),
         "HeightsB64": _pack(struct.pack("<%df" % n, *([0.0] * n))),
         "PaintB64": _pack(bytes(paint)),
         "HolesB64": _pack(bytes(((res_x - 1) * (res_z - 1) + 7) // 8)),
         "Hidden": False, "Locked": False, "Layer": "Default", "GroupId": ""}
    data["Terrains"].append(t)
    return t


def find_terrain(data, p):
    idx = p.get("index")
    if isinstance(idx, int) and 0 <= idx < len(data["Terrains"]):
        return data["Terrains"][idx]
    name = str(p.get("terrain") or p.get("name") or "")
    for t in data["Terrains"]:
        if t.get("Name", "").lower() == name.lower() and name:
            return t
    return data["Terrains"][-1] if data["Terrains"] else None


def terrain_info(data, t):
    heights = _terrain_heights(t)
    return {"name": t["Name"], "index": data["Terrains"].index(t),
            "pos": t["Center"], "sizeX": t["SizeX"], "sizeZ": t["SizeZ"],
            "resX": t["ResX"], "resZ": t["ResZ"],
            "holes": sum(_terrain_holes(t)),
            "minHeight": round(min(heights), 2) if heights else 0,
            "maxHeight": round(max(heights), 2) if heights else 0}


def _terrain_heights(t):
    n = t["ResX"] * t["ResZ"]
    raw = _unpack(t.get("HeightsB64", ""))
    vals = list(struct.unpack("<%df" % (len(raw) // 4), raw[:len(raw) // 4 * 4]))
    return (vals + [0.0] * n)[:n]


def _terrain_paint(t):
    n = t["ResX"] * t["ResZ"] * 5
    raw = bytearray(_unpack(t.get("PaintB64", "")))
    if len(raw) != n:
        paint = bytearray(n)
        for i in range(t["ResX"] * t["ResZ"]):
            paint[i] = 255
        raw = paint
    return raw


def _terrain_holes(t):
    count = (t["ResX"] - 1) * (t["ResZ"] - 1)
    raw = _unpack(t.get("HolesB64", ""))
    return [bool(i // 8 < len(raw) and raw[i // 8] & (1 << (i % 8)))
            for i in range(count)]


def apply_terrain_brush(t, center, mode, radius, strength, layer=0,
                        flatten_height=None):
    res_x, res_z = t["ResX"], t["ResZ"]
    size_x, size_z = float(t["SizeX"]), float(t["SizeZ"])
    cell_x, cell_z = size_x / (res_x - 1), size_z / (res_z - 1)
    cx, cy, cz = vec(t["Center"])
    rot = math.radians(float(t.get("RotationY", 0)))
    dx, dz = center[0] - cx, center[2] - cz
    # world -> local (inverse Y rotation, matching the editor)
    lx = math.cos(rot) * dx - math.sin(rot) * dz
    lz = math.sin(rot) * dx + math.cos(rot) * dz
    # Godot Basis Y rotation: local->world x' = cos*x + sin*z,
    # z' = -sin*x + cos*z, so inverse is the transpose used above with
    # sign flip on the cross terms:
    lx = math.cos(rot) * dx - math.sin(rot) * dz
    lz = math.sin(rot) * dx + math.cos(rot) * dz
    radius = max(0.5, float(radius))
    mode = str(mode or "Raise").title()
    changed = 0

    def falloff(dist):
        if dist >= radius:
            return 0.0
        f = 1.0 - dist / radius
        return f * f * (3.0 - 2.0 * f)

    if mode in ("Hole", "Restore"):
        holes = _terrain_holes(t)
        for gz in range(res_z - 1):
            for gx in range(res_x - 1):
                px = -size_x / 2 + (gx + 0.5) * cell_x
                pz = -size_z / 2 + (gz + 0.5) * cell_z
                if math.hypot(px - lx, pz - lz) > radius * 0.92:
                    continue
                want = mode == "Hole"
                if holes[gz * (res_x - 1) + gx] != want:
                    holes[gz * (res_x - 1) + gx] = want
                    changed += 1
        raw = bytearray((len(holes) + 7) // 8)
        for i, h in enumerate(holes):
            if h:
                raw[i // 8] |= 1 << (i % 8)
        t["HolesB64"] = _pack(bytes(raw))
        return changed

    heights = _terrain_heights(t)
    paint = _terrain_paint(t)
    src = list(heights)
    n = res_x * res_z

    def height_at(px, pz):
        fx = max(0.0, min(res_x - 1.001, (px + size_x / 2) / cell_x))
        fz = max(0.0, min(res_z - 1.001, (pz + size_z / 2) / cell_z))
        x0, z0 = int(fx), int(fz)
        tx, tz = fx - x0, fz - z0
        def h(x, z):
            return heights[max(0, min(res_z - 1, z)) * res_x
                           + max(0, min(res_x - 1, x))]
        return ((h(x0, z0) * (1 - tx) + h(x0 + 1, z0) * tx) * (1 - tz)
                + (h(x0, z0 + 1) * (1 - tx) + h(x0 + 1, z0 + 1) * tx) * tz)

    target = (float(flatten_height) - cy if flatten_height is not None
              else height_at(lx, lz))
    for gz in range(res_z):
        for gx in range(res_x):
            px = -size_x / 2 + gx * cell_x
            pz = -size_z / 2 + gz * cell_z
            w = falloff(math.hypot(px - lx, pz - lz))
            if w <= 0:
                continue
            idx = gz * res_x + gx
            if mode == "Raise":
                heights[idx] = max(-60.0, min(300.0, heights[idx] + strength * w))
                changed += 1
            elif mode == "Lower":
                heights[idx] = max(-60.0, min(300.0, heights[idx] - strength * w))
                changed += 1
            elif mode == "Flatten":
                k = max(0.0, min(1.0, strength * 0.35)) * w
                heights[idx] += (target - heights[idx]) * k
                changed += 1
            elif mode == "Smooth":
                vals = [src[z * res_x + x]
                        for z in range(max(0, gz - 1), min(res_z, gz + 2))
                        for x in range(max(0, gx - 1), min(res_x, gx + 2))]
                k = max(0.0, min(1.0, strength * 0.3)) * w
                heights[idx] = src[idx] + (sum(vals) / len(vals) - src[idx]) * k
                changed += 1
            elif mode == "Paint":
                lay = max(0, min(4, int(layer)))
                add = strength * 45.0 * w
                cur = paint[lay * n + idx]
                new_val = min(255.0, cur + add)
                gained = new_val - cur
                if gained <= 0:
                    continue
                other = sum(paint[l * n + idx] for l in range(5) if l != lay)
                paint[lay * n + idx] = round(new_val)
                if other > 0:
                    for l in range(5):
                        if l == lay:
                            continue
                        o = paint[l * n + idx]
                        paint[l * n + idx] = round(max(0.0, o - gained * o / other))
                changed += 1
    t["HeightsB64"] = _pack(struct.pack("<%df" % n, *heights))
    t["PaintB64"] = _pack(bytes(paint))
    return changed
LAYERS = ["Default", "Roads", "Buildings", "Vegetation", "Props",
          "Custom1", "Custom2"]


def flag_fields(item):
    return {"layer": item.get("Layer") or "Default",
            "hidden": bool(item.get("Hidden", False)),
            "locked": bool(item.get("Locked", False)),
            "group": item.get("GroupId") or ""}


def headless_inner(command, p):
    if command in ("screenshot", "set_quality", "set_streaming", "set_camera"):
        raise RuntimeError(f"{command} needs the live editor running "
                           f"(bridge 127.0.0.1:{BRIDGE_PORT} unreachable). "
                           "BD Map Editor khule abar try koro.")
    path = resolve_map_path(p)
    if command == "load_map":
        load_path = check_path(p.get("path", ""), [".bdmap"],
                               bool(p.get("confirm")))
        if not os.path.exists(load_path):
            raise RuntimeError(f"file nai: {load_path}")
        data, _ = read_bdmap(load_path)
        info = map_info(data, load_path)
        info["note"] = "Headless: porer tool call-e map_path hishebe ei path dao, " \
                       "ba BDMAP_MAP env set koro."
        return info
    data, assets = read_bdmap(path)
    for key in ("Objects", "Roads", "Patches", "Prefabs", "AssetDefs",
                "PlacedAssets", "Signs", "Triggers", "Waters", "Crossings",
                "Terrains", "Connections"):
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
    if command == "add_terrain":
        t = new_terrain(data, p)
        save()
        result = terrain_info(data, t)
        result.update(mode="headless-file", mapPath=path)
        return result
    if command in ("sculpt_terrain", "paint_terrain"):
        t = find_terrain(data, p)
        if t is None:
            raise RuntimeError("terrain not found (add_terrain age)")
        mode = "Paint" if command == "paint_terrain" else p.get("mode", "Raise")
        layer = p.get("layer")
        if not isinstance(layer, int):
            layer_name = str(p.get("layerName") or p.get("paint") or "Grass")
            layer = next((i for i, l in enumerate(PAINT_LAYERS)
                          if l.lower() == layer_name.lower()), 0)
        center = vec(p.get("center") or p.get("pos") or t["Center"])
        changed = apply_terrain_brush(
            t, center, mode, float(p.get("radius", 14)),
            float(p.get("strength", 1.2)), layer,
            p.get("flattenHeight"))
        save()
        result = terrain_info(data, t)
        result.update(mode="headless-file", mapPath=path,
                      brushMode=mode, changed=changed, center=center)
        return result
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
            entry = {"kind": "road", "index": i, "name": r.get("Name"),
                     "pos": r["Nodes"][0] if r.get("Nodes") else [0, 0, 0],
                     "length": round(road_length(r.get("Nodes", [])), 1),
                     "roadClass": r.get("RoadClass"),
                     "laneConfig": r.get("LaneConfig"),
                     "divided": r.get("Divided"),
                     "medianWidth": r.get("MedianWidth"),
                     "totalWidth": round(cross_width(r), 2),
                     "lanes": r.get("Lanes") or []}
            entry.update(flag_fields(r))
            out.append(entry)
        for kind, key, name_key, pos_key in (
                ("prefab", "Prefabs", "Name", "Center"),
                ("patch", "Patches", "Name", "Center"),
                ("model", "PlacedAssets", "DefName", "Pos"),
                ("sign", "Signs", "Text", "Pos"),
                ("trigger", "Triggers", "Name", "Pos"),
                ("water", "Waters", "Name", "Pos"),
                ("crossing", "Crossings", "Name", "Pos"),
                ("terrain", "Terrains", "Name", "Center"),
                ("box", "Objects", "Name", "Pos")):
            for i, item in enumerate(data[key]):
                entry = {"kind": kind, "index": i,
                         "name": item.get(name_key), "pos": item.get(pos_key)}
                entry.update(flag_fields(item))
                out.append(entry)
        return out
    if command == "validate_map":
        return validate_data(data, path, assets)
    if command == "get_selected_objects":
        return {"selected": [], "count": 0,
                "note": "Headless: selection live editor-e thake - "
                        "BD Map Editor khula thakle pawa jabe.",
                "mode": "headless-file", "mapPath": path}
    if command == "get_map_statistics":
        info = map_info(data, path)
        info["totalRoadKm"] = round(
            sum(road_length(r.get("Nodes", [])) for r in data["Roads"])
            / 1000, 3)
        info["totalObjects"] = sum(len(data[k]) for k in
            ("Roads", "Prefabs", "Patches", "PlacedAssets", "Signs",
             "Triggers", "Waters", "Crossings", "Terrains", "Objects"))
        info["mcpPermission"] = PERMISSION
        info["mcpBind"] = f"{BRIDGE_HOST}:{BRIDGE_PORT} (localhost only)"
        return info
    if command == "create_bridge":
        points = [vec(pt) for pt in p.get("points", [])]
        width = float(p.get("width") or 7)
        result = new_road(data, p.get("name"), points, width,
                          p.get("surface", "Concrete"), p)
        road = data["Roads"][-1]
        road["Bridge"] = True
        road["BridgeHeight"] = float(p.get("bridgeHeight",
                                           p.get("height", 6)))
        btype = str(p.get("bridgeType") or p.get("type") or "Beam")
        road["BridgeType"] = next(
            (t for t in ("Beam", "Causeway", "Arch", "Suspension")
             if t.lower() == btype.lower()), "Beam")
        if p.get("railingType"):
            road["RailingType"] = p["railingType"]
        if p.get("dividerType"):
            road["DividerType"] = p["dividerType"]
        road["TerrainSize"] = 0
        save()
        result.update(bridge=True, bridgeType=road["BridgeType"],
                      bridgeHeight=road["BridgeHeight"],
                      mode="headless-file", mapPath=path)
        return result
    if command == "modify_road":
        road = find_road(data, p)
        if road is None:
            raise RuntimeError("road not found (name ba index dao)")
        if p.get("newName"):
            road["Name"] = p["newName"]
        if "width" in p:
            road["Width"] = float(p["width"])
        if p.get("surface"):
            road["Surface"] = p["surface"]
        if "terrainSize" in p:
            road["TerrainSize"] = float(p["terrainSize"])
        if "vegetation" in p:
            road["VegetationDensity"] = float(p["vegetation"])
        if "railing" in p:
            road["Railing"] = bool(p["railing"])
        if "bridge" in p:
            road["Bridge"] = bool(p["bridge"])
        if "bridgeHeight" in p:
            road["BridgeHeight"] = float(p["bridgeHeight"])
        if p.get("bridgeType"):
            road["BridgeType"] = p["bridgeType"]
        if "lanes" in p or "laneCount" in p:
            road["LaneCount"] = int(p.get("laneCount", p.get("lanes", 0)))
            road["MarkLanes"] = road["LaneCount"]
        if "laneWidth" in p:
            road["LaneWidth"] = max(2.5, min(4.0, float(p["laneWidth"])))
        if "bank" in p:
            road["BankAngleDeg"] = max(-15.0, min(15.0, float(p["bank"])))
        if isinstance(p.get("points"), list) and len(p["points"]) >= 2:
            road["Nodes"] = [vec(pt) for pt in p["points"]]
        save()
        return {"name": road["Name"],
                "index": data["Roads"].index(road),
                "width": road.get("Width"),
                "surface": road.get("Surface"),
                "nodes": len(road.get("Nodes", [])),
                "length": round(road_length(road.get("Nodes", [])), 1),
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
            item["Center" if kind in ("prefab", "patch", "terrain") else "Pos"] = vec(p["pos"])
        if "rot" in p:
            item["RotationY" if kind in ("prefab", "patch", "terrain") else "RotY"] = float(p["rot"])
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
    if command in ("add_marking", "list_markings", "set_roadside",
                   "apply_bd_preset"):
        road = find_road(data, p)
        if road is None:
            raise RuntimeError("road not found (name ba index dao)")
        if command == "list_markings":
            return {"road": road["Name"],
                    "markings": road.get("Markings") or [],
                    "roadside": road.get("Roadside") or [],
                    "legacy": road.get("Markings") is None,
                    "mode": "headless-file", "mapPath": path}
        if command == "add_marking":
            m = default_marking(p.get("type", ""))
            for key, field in (("color", "Color"), ("side", "Side")):
                if p.get(key):
                    m[field] = p[key]
            for key, field in (("width", "Width"), ("dashOn", "DashOn"),
                               ("dashOff", "DashOff"), ("offset", "Offset"),
                               ("startDist", "StartDist"),
                               ("endDist", "EndDist"),
                               ("interval", "Interval"),
                               ("opacity", "Opacity"), ("worn", "Worn")):
                if key in p:
                    m[field] = float(p[key])
            for key, field in (("reflective", "Reflective"),
                               ("reverse", "Reverse")):
                if key in p:
                    m[field] = bool(p[key])
            road.setdefault("Markings", [])
            if road["Markings"] is None:
                road["Markings"] = []
            road["Markings"].append(m)
            save()
            return {"road": road["Name"], "markingId": m["Id"],
                    "type": m["Type"], "count": len(road["Markings"]),
                    "mode": "headless-file", "mapPath": path}
        if command == "set_roadside":
            e = default_roadside(p.get("type", ""))
            if p.get("side"):
                e["Side"] = p["side"]
            for key, field in (("offset", "Offset"),
                               ("spacing", "Spacing"),
                               ("density", "Density"),
                               ("jitter", "Jitter"),
                               ("startDist", "StartDist"),
                               ("endDist", "EndDist")):
                if key in p:
                    e[field] = float(p[key])
            road.setdefault("Roadside", [])
            if road["Roadside"] is None:
                road["Roadside"] = []
            if p.get("replace"):
                road["Roadside"] = [x for x in road["Roadside"]
                                    if x.get("Type") != e["Type"]]
            road["Roadside"].append(e)
            save()
            return {"road": road["Name"], "roadsideId": e["Id"],
                    "type": e["Type"], "count": len(road["Roadside"]),
                    "mode": "headless-file", "mapPath": path}
        # apply_bd_preset
        preset = p.get("preset", "")
        if preset not in BD_PRESETS:
            raise RuntimeError(
                f"unknown preset '{preset}'. Presets: "
                + ", ".join(BD_PRESETS))
        marks, side = bd_preset_entries(preset)
        if preset == "National":
            road["LaneCount"] = 4
            road["MarkLanes"] = 4
            road["ShoulderWidth"] = max(float(road.get("ShoulderWidth") or 0), 1.5)
            road["WidthFromLanes"] = True
            road["Width"] = 4 * float(road.get("LaneWidth") or 3.5) \
                + 2 * road["ShoulderWidth"]
        road["Markings"] = marks
        road["Roadside"] = side
        save()
        return {"road": road["Name"], "preset": preset,
                "markings": len(marks), "roadside": len(side),
                "mode": "headless-file", "mapPath": path}

    if command in ("set_road_type", "set_lane_config"):
        road = find_road(data, p)
        if road is None:
            raise RuntimeError("road not found (name ba index dao)")
        if command == "set_road_type":
            cls = p.get("roadClass") or p.get("class") or ""
            if cls not in ROAD_CLASSES:
                raise RuntimeError(
                    f"unknown road class '{cls}'. Classes: "
                    + ", ".join(ROAD_CLASSES))
            apply_road_class_headless(road, cls)
        else:
            if not road.get("Lanes"):
                cls = road.get("RoadClass") or "District"
                apply_road_class_headless(
                    road, cls if cls in ROAD_CLASSES else "District")
            cfg = p.get("config") or p.get("laneConfig") or ""
            if cfg:
                if cfg not in LANE_CONFIGS:
                    raise RuntimeError(
                        f"unknown lane config '{cfg}'. Configs: "
                        + ", ".join(LANE_CONFIGS))
                if cfg != "Custom":
                    road["Lanes"] = lanes_for_config(cfg)
                road["LaneConfig"] = cfg
            for key, field in (("divided", "Divided"),
                               ("medianBarrier", "MedianBarrier")):
                if key in p:
                    road[field] = bool(p[key])
            for key, field in (("medianWidth", "MedianWidth"),
                               ("shoulderLeft", "ShoulderLeft"),
                               ("shoulderRight", "ShoulderRight")):
                if key in p:
                    road[field] = float(p[key])
            if "laneIndex" in p:
                li = int(p["laneIndex"])
                if not (0 <= li < len(road["Lanes"])):
                    raise RuntimeError(
                        f"laneIndex {li} out of range")
                lane = road["Lanes"][li]
                if p.get("laneType"):
                    if p["laneType"] not in LANE_TYPES:
                        raise RuntimeError(
                            f"unknown lane type '{p['laneType']}'")
                    lane["Type"] = p["laneType"]
                if "laneWidth" in p:
                    lane["Width"] = float(p["laneWidth"])
                if p.get("direction"):
                    lane["Direction"] = p["direction"]
                if "speedLimit" in p:
                    lane["SpeedLimit"] = int(p["speedLimit"])
                if "enabled" in p:
                    lane["Enabled"] = bool(p["enabled"])
                road["LaneConfig"] = "Custom"
            road["LaneCount"] = len(road["Lanes"])
            road["Width"] = cross_width(road)
        save()
        return {"road": road["Name"],
                "roadClass": road.get("RoadClass"),
                "laneConfig": road.get("LaneConfig"),
                "divided": road.get("Divided"),
                "lanes": len(road.get("Lanes") or []),
                "width": round(cross_width(road), 2),
                "mode": "headless-file", "mapPath": path}
    if command in ("create_connection", "connect_endpoints",
                   "connect_points"):
        ctype = ("EndpointBridge" if command == "connect_endpoints"
                 else "MultiPoint" if command == "connect_points"
                 else p.get("type") or "")
        if ctype == "MultiPoint":
            def _road2(name):
                return next((r for r in data["Roads"]
                             if r.get("Name", "").lower()
                             == str(name).lower()), None)
            arms, pts_xy = [], []
            for pt in p.get("points") or []:
                rd = _road2(pt.get("road") or pt.get("name") or "")
                if rd is None or not rd.get("Nodes"):
                    raise RuntimeError(
                        "connect_points: road not found: "
                        + str(pt.get("road") or pt.get("name")))
                nd = int(pt.get("node", pt.get(
                    "index", len(rd["Nodes"]) - 1)))
                nd = max(0, min(nd, len(rd["Nodes"]) - 1))
                arms.append({
                    "Road": rd["Name"], "Node": nd,
                    "LeftFlare": float(pt.get(
                        "leftFlare", p.get("leftFlare", -1))),
                    "RightFlare": float(pt.get(
                        "rightFlare", p.get("rightFlare", -1))),
                    "LeftWidthAdd": float(pt.get(
                        "leftWidth", p.get("leftWidth", 0))),
                    "RightWidthAdd": float(pt.get(
                        "rightWidth", p.get("rightWidth", 0))),
                    "SideMode": pt.get(
                        "sideMode", p.get("sideMode", "Both"))})
                pts_xy.append(rd["Nodes"][nd])
            if len(arms) < 2:
                raise RuntimeError(
                    "connect_points: kompokkhe 2 ta valid point dao")
            conn = make_connection("MultiPoint", arms[0]["Road"],
                                   arms[1]["Road"], "Right", 0, 90, 45)
            conn.update({"MultiMesh": True,
                         "HubRadius": float(p.get("hubRadius", 0)),
                         "BridgeCornerRadius":
                             float(p.get("cornerRadius", 10)),
                         "CrossingMarkings":
                             bool(p.get("crossingMarkings", True)),
                         "AutoMarkings": True, "Arms": arms})
            data.setdefault("Connections", []).append(conn)
            save()
            hub = [round(sum(v[i] for v in pts_xy) / len(pts_xy), 2)
                   for i in range(3)]
            return {"id": conn["Id"], "type": "MultiPoint",
                    "points": len(arms), "hub": hub,
                    "arms": [{"road": a["Road"], "node": a["Node"],
                              "coverage": 1.0, "gap": 0.0,
                              "elevDelta": 0.0} for a in arms],
                    "connections": len(data["Connections"]),
                    "mode": "headless-file", "mapPath": path}
        if ctype == "EndpointBridge":
            def _road(name):
                return next((r for r in data["Roads"]
                             if r.get("Name", "").lower()
                             == str(name).lower()), None)
            fr = _road(p.get("fromRoad") or p.get("road") or "")
            tr = _road(p.get("toRoad") or p.get("connectingRoad") or "")
            if fr is None or tr is None:
                raise RuntimeError(
                    "connect_endpoints: fromRoad/toRoad not found")
            fn = int(p.get("fromNode", len(fr["Nodes"]) - 1))
            tn = int(p.get("toNode", 0))
            fn = max(0, min(fn, len(fr["Nodes"]) - 1))
            tn = max(0, min(tn, len(tr["Nodes"]) - 1))
            conn = make_connection("EndpointBridge", fr["Name"],
                                   tr["Name"], "Right", 0, 90, 45)
            conn.update({"BridgeMesh": True, "FromRoad": fr["Name"],
                         "FromNode": fn, "ToRoad": tr["Name"],
                         "ToNode": tn,
                         "BridgeCornerRadius":
                             float(p.get("cornerRadius", 10)),
                         "LeftFlare": float(p.get("leftFlare", -1)),
                         "RightFlare": float(p.get("rightFlare", -1)),
                         "LeftWidthAdd": float(p.get("leftWidth", 0)),
                         "RightWidthAdd": float(p.get("rightWidth", 0)),
                         "BridgeSideMode": p.get("sideMode", "Both"),
                         "CrossingMarkings":
                             bool(p.get("crossingMarkings", True)),
                         "AutoMarkings": True})
            data.setdefault("Connections", []).append(conn)
            save()
            gap = math.dist(fr["Nodes"][fn], tr["Nodes"][tn])
            return {"id": conn["Id"], "type": "EndpointBridge",
                    "fromRoad": fr["Name"], "fromNode": fn,
                    "toRoad": tr["Name"], "toNode": tn,
                    "gapLength": round(gap, 2), "coverage": 1.0,
                    "elevDelta": 0.0,
                    "connections": len(data["Connections"]),
                    "mode": "headless-file", "mapPath": path}
        if ctype not in CONNECTION_TYPES:
            raise RuntimeError(f"unknown connection type '{ctype}'. "
                               "Types: " + ", ".join(CONNECTION_TYPES))
        road = find_road(data, p)
        if road is None:
            raise RuntimeError("main road not found (road/name/index dao)")
        connecting = p.get("connectingRoad") or p.get("connecting") or ""
        if connecting and not any(
                r.get("Name", "").lower() == connecting.lower()
                for r in data["Roads"]):
            raise RuntimeError(f"connecting road '{connecting}' nai")
        conn = make_connection(
            ctype, road["Name"], connecting, p.get("side", "Right"),
            float(p.get("startDistance", 60)),
            float(p.get("laneLength", 90)),
            float(p.get("taperLength", 45)),
            float(p.get("laneWidth", 3.5)),
            float(p.get("lateralOffset", 0)),
            float(p.get("mergeAngle", 4)),
            int(p.get("mainLaneCount", 0)),
            int(p.get("rampLaneCount", 1)),
            int(p.get("mergeTargetLane", 0)),
            float(p.get("accelLaneWidth", 0)),
            float(p.get("shoulderWidth", 0)),
            float(p.get("mergeStart", 0)),
            float(p.get("mergeEnd", 0)))
        data.setdefault("Connections", []).append(conn)
        save()
        return {"id": conn["Id"], "type": ctype,
                "mainRoad": road["Name"], "connectingRoad": connecting,
                "side": conn["Side"],
                "startDistance": conn["StartDistance"],
                "mergePoint": conn["StartDistance"]
                + conn["LaneLength"] + 2 * conn["TaperLength"],
                "connections": len(data["Connections"]),
                "mode": "headless-file", "mapPath": path}
    if command == "list_connections":
        conns = data.get("Connections") or []
        return {"connections": [
            {"id": c.get("Id"), "type": c.get("Type"),
             "mainRoad": c.get("MainRoad"),
             "connectingRoad": c.get("ConnectingRoad"),
             "side": c.get("Side"),
             "startDistance": c.get("StartDistance"),
             "laneLength": c.get("LaneLength"),
             "taperLength": c.get("TaperLength"),
             "mergePoint": (c.get("StartDistance") or 0)
             + (c.get("LaneLength") or 0)
             + 2 * (c.get("TaperLength") or 0),
             "laneWidth": c.get("LaneWidth"),
             "mainLaneCount": c.get("MainLaneCount"),
             "rampLaneCount": c.get("RampLaneCount"),
             "mergeTargetLane": c.get("MergeTargetLane"),
             "accelLaneWidth": c.get("AccelLaneWidth"),
             "shoulderWidth": c.get("ShoulderWidth"),
             "mergeStart": c.get("MergeStart"),
             "mergeEnd": c.get("MergeEnd"),
             "multiMesh": bool(c.get("MultiMesh")),
             "hubRadius": c.get("HubRadius"),
             "arms": c.get("Arms") or []} for c in conns],
            "count": len(conns), "mode": "headless-file",
            "mapPath": path}
    if command == "get_network_graph":
        roads = data.get("Roads") or []
        nodes, edges = [], []
        def node_for(p, name):
            for n in nodes:
                if math.hypot(n["pos"][0]-p[0], n["pos"][2]-p[2]) <= 3 \
                        and abs(n["pos"][1]-p[1]) <= 2:
                    if name not in n["roads"]:
                        n["roads"].append(name)
                    if len(n["roads"]) > 1:
                        n["kind"] = "Junction"
                    return n["id"]
            nodes.append({"id": len(nodes), "kind": "Endpoint",
                          "pos": [round(v, 1) for v in p],
                          "roads": [name]})
            return len(nodes) - 1
        def dist_to_road(p, road):
            best = 1e9
            ns = road.get("Nodes") or []
            for a, b in zip(ns, ns[1:]):
                vx, vz = b[0]-a[0], b[2]-a[2]
                L2 = vx*vx + vz*vz or 1e-9
                t = max(0.0, min(1.0, ((p[0]-a[0])*vx
                                        + (p[2]-a[2])*vz) / L2))
                best = min(best, math.hypot(a[0]+vx*t-p[0],
                                            a[2]+vz*t-p[2]))
            return best
        disconnected = []
        for r in roads:
            ns = r.get("Nodes") or []
            if len(ns) < 2:
                continue
            length = sum(math.dist(a, b) for a, b in zip(ns, ns[1:]))
            edges.append({"road": r.get("Name"),
                          "from": node_for(ns[0], r.get("Name")),
                          "to": node_for(ns[-1], r.get("Name")),
                          "length": round(length, 1),
                          "width": r.get("Width"),
                          "lanes": len(r.get("Lanes") or []) or 1,
                          "bridge": bool(r.get("Bridge")),
                          "elevation": [round(ns[0][1], 1),
                                        round(ns[-1][1], 1)]})
            name = r.get("Name") or ""
            if r.get("RoadClass") == "Ramp" or any(
                    k in name for k in ("Ramp", "Loop", "Outer", "Fly")):
                for label, p in (("start", ns[0]), ("end", ns[-1])):
                    ok = any(o is not r and dist_to_road(p, o)
                             <= (o.get("Width") or 7)/2 + 1.5
                             for o in roads)
                    if not ok:
                        disconnected.append(f"{name}:{label}")
        return {"nodes": nodes, "edges": edges,
                "nodeCount": len(nodes), "edgeCount": len(edges),
                "connectionCount": len(data.get("Connections") or []),
                "disconnectedRampEndpoints": disconnected,
                "mode": "headless-file", "mapPath": path}
    if command == "create_interchange":
        centre = vec(p.get("pos")) if p.get("pos") else [0.0, 0.0, 0.0]
        nr, nc = create_interchange_headless(
            data, p.get("type") or "", centre,
            float(p.get("size", 260)), float(p.get("rot", 0)))
        save()
        return {"type": p.get("type"), "roadsAdded": nr,
                "connectionsAdded": nc,
                "totalRoads": len(data["Roads"]),
                "totalConnections": len(data.get("Connections") or []),
                "mode": "headless-file", "mapPath": path}
    if command == "paint_scatter":
        import random as _random
        mode = p.get("mode") or "asset"
        center = vec(p.get("pos"))
        radius = float(p.get("radius") or 14)
        count = int(p.get("count") or 24)
        seed = int(p.get("seed") or 1234)
        rng = _random.Random(seed)
        if mode in ("Tree", "Bush", "Grass"):
            area = {"Id": _entry_id(), "Kind": mode,
                    "Center": center, "Radius": radius,
                    "Density": float(p.get("density") or 1),
                    "Species": p.get("species") or "Mix",
                    "Seed": seed}
            data.setdefault("VegAreas", []).append(area)
            save()
            return {"mode": mode, "areaId": area["Id"],
                    "areas": len(data["VegAreas"]),
                    "mode2": "headless-file", "mapPath": path}
        names = (["bd_tin_house", "bd_brick_house", "bd_house",
                  "bd_shop", "bd_market_stall", "bd_teastall",
                  "bd_tree", "bd_boundary_wall", "bd_electric_pole"]
                 if mode == "village"
                 else [p.get("asset") or p.get("name") or "bd_tree"])
        spacing = float(p.get("spacing") or (9 if mode == "village" else 4))
        pts, placed, guard = [], 0, count * 40
        while placed < count and guard > 0:
            guard -= 1
            ang = rng.random() * 6.283185307
            rr = radius * (rng.random() ** 0.5)
            x = center[0] + rr * math.cos(ang)
            z = center[2] + rr * math.sin(ang)
            if any(math.hypot(x - q[0], z - q[1]) < spacing
                   for q in pts):
                continue
            pts.append((x, z))
            data["PlacedAssets"].append({
                "DefName": rng.choice(names), "Pos": [x, 0, z],
                "RotY": rng.uniform(-180, 180), "Scale": 1,
                "TexturePath": "", "Tint": "", "TexScale": 0,
                "Hidden": False, "Locked": False,
                "Layer": "Default", "GroupId": ""})
            placed += 1
        save()
        return {"mode": mode, "placed": placed,
                "totalPlaced": len(data["PlacedAssets"]),
                "mode2": "headless-file", "mapPath": path}
    if command == "place_building_row":
        import random as _random
        road = find_road(data, p)
        if road is None:
            raise RuntimeError("road not found (name ba index dao)")
        names = ([n.strip() for n in p["assets"].split(",") if n.strip()]
                 if p.get("assets") else
                 ["bd_concrete_building", "bd_brick_house", "bd_shop",
                  "bd_market_stall", "bd_tin_house"])
        spacing = float(p.get("spacing") or 17)
        setback = float(p.get("setback") or 7)
        jitter = float(p.get("jitter") or 2)
        side = p.get("side") or "Both"
        sides = [-1] if side == "Left" else [1] if side == "Right" \
            else [-1, 1]
        rng = _random.Random(int(p.get("seed") or 99))
        nodes = [vec(n) for n in road.get("Nodes") or []]
        half = float(road.get("Width") or 7) / 2
        # polyline walk (editor uses spline; headless approx)
        placed = 0
        for sgn in sides:
            carry = spacing * 0.5
            for i in range(1, len(nodes)):
                a, b = nodes[i - 1], nodes[i]
                dx, dz = b[0] - a[0], b[2] - a[2]
                seg = math.hypot(dx, dz)
                if seg < 0.01:
                    continue
                ux, uz = dx / seg, dz / seg
                lx, lz = -uz, ux  # lateral (+ = right, matches editor)
                d = carry
                while d <= seg:
                    off = sgn * (half + setback
                                 + rng.uniform(-jitter, jitter))
                    x = a[0] + ux * d + lx * off
                    z = a[2] + uz * d + lz * off
                    yaw = math.degrees(math.atan2(dx, dz))
                    rot = yaw + (-90 if sgn > 0 else 90) \
                        + rng.uniform(-6, 6)
                    data["PlacedAssets"].append({
                        "DefName": rng.choice(names),
                        "Pos": [x, 0, z], "RotY": rot, "Scale": 1,
                        "TexturePath": "", "Tint": "", "TexScale": 0,
                        "Hidden": False, "Locked": False,
                        "Layer": "Default", "GroupId": ""})
                    placed += 1
                    d += spacing
                carry = d - seg
        save()
        return {"road": road["Name"], "placed": placed,
                "totalPlaced": len(data["PlacedAssets"]),
                "mode": "headless-file", "mapPath": path}
    if command == "add_sign_template":
        templates = ["DirectionBoard", "WarningBend", "WarningSchool",
                     "WarningCrossing", "SpeedLimit", "NoEntry",
                     "NoOvertaking", "InfoBusStop", "InfoHospital",
                     "InfoParking"]
        tpl = p.get("template") or ""
        if tpl not in templates:
            raise RuntimeError(f"unknown sign template '{tpl}'. "
                               "Templates: " + ", ".join(templates))
        sign = {"Pos": vec(p.get("pos")),
                "RotY": float(p.get("rot") or 0),
                "Text": p.get("text") or "", "Template": tpl,
                "Text2": p.get("text2") or "",
                "Size": float(p.get("size") or 1),
                "PoleHeight": float(p.get("poleHeight") or 3),
                "TexturePath": "", "Tint": "", "TexScale": 1,
                "Hidden": False, "Locked": False,
                "Layer": "Default", "GroupId": ""}
        data["Signs"].append(sign)
        save()
        return {"template": tpl, "index": len(data["Signs"]) - 1,
                "text": sign["Text"], "text2": sign["Text2"],
                "pos": sign["Pos"], "mode": "headless-file",
                "mapPath": path}
    if command == "set_road_markings":
        road = find_road(data, p)
        if road is None:
            raise RuntimeError("road not found (name ba index dao)")
        road["Markings"] = None  # legacy settings override pro entries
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
            road["LaneCount"] = int(p["lanes"])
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
    if command == "set_object_flags":
        kind = str(p.get("kind", "model")).lower()
        key = KIND_LISTS.get(kind)
        idx = p.get("index")
        if key is None or not isinstance(idx, int) \
                or not (0 <= idx < len(data[key])):
            raise RuntimeError(f"{kind} index invalid (list_objects diye dekho)")
        item = data[key][idx]
        if "hidden" in p:
            item["Hidden"] = bool(p["hidden"])
        if "locked" in p:
            item["Locked"] = bool(p["locked"])
        if "layer" in p:
            item["Layer"] = p["layer"] if p["layer"] in LAYERS else "Default"
        if "group" in p:
            item["GroupId"] = str(p["group"] or "")
        save()
        result = {"kind": kind, "index": idx,
                  "name": item.get("Name") or item.get("DefName")
                  or item.get("Text")}
        result.update(flag_fields(item))
        result.update(mode="headless-file", mapPath=path)
        return result
    if command == "select_objects":
        # Selection is editor state; headless can only echo the request.
        items = p.get("items") or [
            {"kind": p.get("kind", "model"), "index": i}
            for i in (p.get("indices") or [])]
        return {"selected": items, "count": len(items),
                "note": "Headless: selection live editor-e hoy - "
                        "BD Map Editor khula thakle select hobe.",
                "mode": "headless-file", "mapPath": path}
    if command in ("set_road_lanes", "set_road_bank"):
        road = find_road(data, p)
        if road is None:
            raise RuntimeError("road not found (name ba index dao)")
        if command == "set_road_lanes":
            if "lanes" in p or "laneCount" in p:
                road["LaneCount"] = int(p.get("laneCount", p.get("lanes", 0)))
                road["MarkLanes"] = road["LaneCount"]
            if "laneWidth" in p:
                road["LaneWidth"] = max(2.5, min(4.0, float(p["laneWidth"])))
            if "shoulderWidth" in p or "shoulder" in p:
                road["ShoulderWidth"] = max(0.0, min(5.0, float(
                    p.get("shoulderWidth", p.get("shoulder", 0)))))
            if "widthFromLanes" in p:
                road["WidthFromLanes"] = bool(p["widthFromLanes"])
            if "arrowsPerLane" in p:
                road["LaneArrowsPerLane"] = bool(p["arrowsPerLane"])
            if road.get("WidthFromLanes"):
                lanes = road.get("LaneCount") or road.get("MarkLanes") or 2
                road["LaneCount"] = max(1, min(8, int(lanes)))
                road["MarkLanes"] = road["LaneCount"]
                road["Width"] = (road["LaneCount"] * float(road.get("LaneWidth", 3.5))
                                 + 2 * float(road.get("ShoulderWidth", 0)))
        else:
            if "bank" in p or "bankAngleDeg" in p:
                road["BankAngleDeg"] = max(-15.0, min(15.0, float(
                    p.get("bankAngleDeg", p.get("bank", 0)))))
            if "autoBank" in p:
                road["AutoBank"] = bool(p["autoBank"])
        save()
        return {"name": road["Name"], "width": road.get("Width"),
                "lanes": road.get("LaneCount"), "laneWidth": road.get("LaneWidth"),
                "shoulderWidth": road.get("ShoulderWidth"),
                "widthFromLanes": road.get("WidthFromLanes"),
                "bankAngleDeg": road.get("BankAngleDeg"),
                "autoBank": road.get("AutoBank"),
                "mode": "headless-file", "mapPath": path}
    if command == "split_road":
        road = find_road(data, p)
        if road is None:
            raise RuntimeError("road not found (name ba index dao)")
        nodes = road.get("Nodes", [])
        idx = p.get("nodeIndex", len(nodes) // 2)
        if not isinstance(idx, int) or not (0 < idx < len(nodes) - 1):
            raise RuntimeError("split hobe na: majher node index dao")
        import copy as _copy
        tail = _copy.deepcopy(road)
        tail["Name"] = road["Name"] + "_B"
        tail["Nodes"] = nodes[idx:]
        road["Nodes"] = nodes[:idx + 1]
        data["Roads"].insert(data["Roads"].index(road) + 1, tail)
        save()
        return {"roads": len(data["Roads"]), "first": road["Name"],
                "second": tail["Name"], "mode": "headless-file",
                "mapPath": path}
    if command == "merge_roads":
        a = find_road(data, p)
        b = None
        oi = p.get("otherIndex")
        if isinstance(oi, int) and 0 <= oi < len(data["Roads"]):
            b = data["Roads"][oi]
        elif p.get("other"):
            for r in data["Roads"]:
                if r.get("Name", "").lower() == str(p["other"]).lower():
                    b = r
        if a is None or b is None or a is b:
            raise RuntimeError("merge: index/name + otherIndex/other dao")
        import math as _math
        combos = []
        for a_end in (True, False):
            for b_start in (True, False):
                pa = a["Nodes"][-1] if a_end else a["Nodes"][0]
                pb = b["Nodes"][0] if b_start else b["Nodes"][-1]
                d = _math.dist(pa, pb)
                combos.append((d, a_end, b_start))
        d, a_end, b_start = min(combos)
        if d > 30:
            raise RuntimeError("merge hobe na: road matha 30m-er moddhe lagbe")
        a_nodes = list(a["Nodes"]) if a_end else list(reversed(a["Nodes"]))
        b_nodes = list(b["Nodes"]) if b_start else list(reversed(b["Nodes"]))
        if _math.dist(a_nodes[-1], b_nodes[0]) < 0.6:
            b_nodes = b_nodes[1:]
        a["Nodes"] = a_nodes + b_nodes
        data["Roads"].remove(b)
        save()
        return {"name": a["Name"], "nodes": len(a["Nodes"]),
                "roads": len(data["Roads"]), "mode": "headless-file",
                "mapPath": path}
    if command == "save_map":
        target = check_path(p.get("path") or path, [".bdmap"],
                            bool(p.get("confirm")))
        if (os.path.exists(target)
                and os.path.realpath(target) != os.path.realpath(path)
                and PERMISSION == "Edit" and not p.get("confirm")):
            raise RuntimeError(
                "permission denied: file already ache, overwrite korte "
                "confirm:true lagbe ba Full permission: " + target)
        write_bdmap(target, data, assets)
        return {"path": target, "bytes": os.path.getsize(target),
                "mode": "headless-file"}
    if command == "export_map":
        fmt = str(p.get("format", "bdmap")).lower()
        ext = {"json": ".json", "bdmap": ".bdmap"}.get(fmt, ".bdmap")
        target = check_path(p.get("path"), [ext], bool(p.get("confirm")))
        if (os.path.exists(target) and PERMISSION == "Edit"
                and not p.get("confirm")):
            raise RuntimeError(
                "permission denied: export file already ache, overwrite "
                "korte confirm:true lagbe ba Full permission: " + target)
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



def headless(command, p):
    """Security + history wrapper around headless_inner."""
    command = normalize_command(command, p)
    validate_schema(command, p)
    permission_check(command, p)
    # map file itself must be inside allowed roots
    map_path = check_path(resolve_map_path(p), [".bdmap"],
                          bool(p.get("confirm")))
    p = dict(p)
    p["map_path"] = map_path
    if command in ("undo_action", "redo_action"):
        hist = _HISTORY.setdefault(map_path, {"undo": [], "redo": []})
        src = hist["undo"] if command == "undo_action" else hist["redo"]
        dst = hist["redo"] if command == "undo_action" else hist["undo"]
        if not src:
            raise RuntimeError(f"{command}: history faka")
        data, assets = read_bdmap(map_path)
        dst.append(copy.deepcopy(data))
        restored = src.pop()
        write_bdmap(map_path, restored, assets)
        info = map_info(restored, map_path)
        info.update({("undone" if command == "undo_action" else "redone"): True,
                     "undoDepth": len(hist["undo"]),
                     "redoDepth": len(hist["redo"]),
                     "mode": "headless-file", "mapPath": map_path})
        return info
    snapshot = None
    if command in MUTATING_TOOLS:
        data, _assets = read_bdmap(map_path)
        snapshot = copy.deepcopy(data)
    result = headless_inner(command, p)
    if snapshot is not None:
        hist = _HISTORY.setdefault(map_path, {"undo": [], "redo": []})
        hist["undo"].append(snapshot)
        if len(hist["undo"]) > 100:
            hist["undo"].pop(0)
        hist["redo"].clear()
    return result


def call_tool(name, params):
    params = params or {}
    started = time.time()
    mode = "live-editor"
    try:
        # map_path is a headless-only hint; do not forward it.
        bridge_params = {k: v for k, v in params.items()
                         if k != "map_path"}
        result = try_bridge(name, bridge_params)
        if result is None:
            mode = "headless-file"
            result = headless(name, params)
        audit(name, True, int((time.time() - started) * 1000), mode)
        return result
    except Exception:
        audit(name, False, int((time.time() - started) * 1000), mode)
        raise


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
