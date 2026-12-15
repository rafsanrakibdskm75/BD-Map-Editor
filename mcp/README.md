# BD Map Editor MCP — jekono AI diye map banao / Build maps with ANY AI

**Banglish:** BD Map Editor v2.16 theke jekono AI (Claude, Cursor, VS Code,
Google Antigravity, Gemini CLI, ba local model) MCP diye map banate parbe —
road, highway, junction, model, sign, water, sob. Editor khula thakle live
map-e kaj hobe (undo shoho), editor bondho thakle `.bdmap` file-e headless
edit hobe, pore editor-e khullei dekhba.

**English:** Since v2.16 any MCP-capable AI can build maps: roads, highways,
junctions, models, signs, water — everything. If the editor is running, tool
calls apply to the open map live (with undo); if it is closed, tools edit a
`.bdmap` file headless and you open it in the editor later.

## How it works

```
AI client (Claude / Cursor / VS Code / Antigravity / Gemini CLI / local model UI)
   │  MCP over stdio (JSON-RPC)
   ▼
mcp/bdmap_mcp.py          <- this folder, Python 3 stdlib only, no pip install
   │  editor running? ──► 127.0.0.1:28765 bridge ──► live map (undo works)
   └─ editor closed?  ──► edits .bdmap file directly (map.json in the pack)
```

- Editor side: **Window ▸ AI / MCP Bridge On/Off** (default ON). Status bar-e
  `MCP ● 28765` dekhle bridge cholche. Localhost only — baire theke keu
  dhukte parbe na.
- Headless file: tool argument `map_path`, na hole env `BDMAP_MAP`, na hole
  current folder-e `bdmap-ai-map.bdmap` (auto-create).
- Python 3 lagbe (Windows-e python.org theke install, "Add to PATH" tick).
  Niche sob config-e `C:\\BDMapEditor\\mcp\\bdmap_mcp.py` path ta nijer
  unzip kora folder onujayi bodle nio.

## Client setup

### Claude Desktop
File: `claude_desktop_config.json`
(Windows: `%APPDATA%\Claude\claude_desktop_config.json`)

```json
{
  "mcpServers": {
    "bdmap": {
      "command": "python",
      "args": ["C:\\BDMapEditor\\mcp\\bdmap_mcp.py"]
    }
  }
}
```

Claude Desktop restart koro, tarpor bolo: *"BD Map Editor-e 5km highway banao"*.

### Cursor
File: `.cursor/mcp.json` (project) ba `~/.cursor/mcp.json` (global)

```json
{
  "mcpServers": {
    "bdmap": {
      "command": "python",
      "args": ["C:\\BDMapEditor\\mcp\\bdmap_mcp.py"]
    }
  }
}
```

### VS Code (Copilot / Cline / Roo Code / Continue)
File: `.vscode/mcp.json` (VS Code built-in MCP; note key is `servers`):

```json
{
  "servers": {
    "bdmap": {
      "type": "stdio",
      "command": "python",
      "args": ["C:\\BDMapEditor\\mcp\\bdmap_mcp.py"]
    }
  }
}
```

Cline/Roo-te tader nijer MCP settings-e same `mcpServers` JSON boshao.

### Google Antigravity
Antigravity IDE-te MCP config file: `~/.gemini/antigravity/mcp_config.json`
(Windows: `C:\Users\<tomar-name>\.gemini\antigravity\mcp_config.json`).
Antigravity-r MCP panel theke "Manage MCP Servers" diyeo ei file khola jay —
file path version onujayi ektu alada hote pare, panel theke confirm kore nio.

```json
{
  "mcpServers": {
    "bdmap": {
      "command": "python",
      "args": ["C:\\BDMapEditor\\mcp\\bdmap_mcp.py"]
    }
  }
}
```

### Gemini CLI
File: `~/.gemini/settings.json` (Windows: `C:\Users\<tomar-name>\.gemini\settings.json`)

```json
{
  "mcpServers": {
    "bdmap": {
      "command": "python",
      "args": ["C:\\BDMapEditor\\mcp\\bdmap_mcp.py"],
      "env": { "BDMAP_MAP": "C:\\BDMapEditor\\my-map.bdmap" }
    }
  }
}
```

Gemini CLI-te `/mcp` command diye server connected kina dekha jay.
Note: Google AI Studio (web) theke local stdio MCP server direct chalano
jay na — local map banate Gemini CLI ba Antigravity use koro.

### Local models (Ollama / LM Studio / Jan)
MCP server-ta **model-agnostic**: eta sudhu stdio JSON-RPC bole, kon model
cholche seta jane na. Tai local model diyeo cholbe, sudhu emon ekta client
lagbe jeta MCP support kore:

- **LM Studio**: MCP support ache — app-er MCP/`mcp.json` config-e uporer
  `mcpServers` JSON boshao, model hishebe nijer local model select koro.
- **Jan**: Settings-e MCP server add korar option ache — command `python`,
  args-e `bdmap_mcp.py` path dao.
- **Ollama**: Ollama nije MCP client na; Ollama model-ta MCP-capable
  frontend diye chalao — jemon VS Code-e Cline/Continue (model provider
  Ollama) + uporer VS Code/Cline MCP config. Tool-calling support kore emon
  model nio (choto model tool call-e bhul korte pare).
- **Continue / Cline / Roo Code**: jekono provider (local ba cloud) + same
  `mcpServers` JSON.

Client-er exact config file-er jayga version onujayi bodlate pare — client-er
MCP settings page theke confirm kore nio. Server side sob jaygay ek:
`python bdmap_mcp.py`.

## Tools (53)

| Tool | Kaj / What it does |
|---|---|
| `get_map_info` | Map summary: counts, version, quality, streaming, sectors |
| `list_assets` | Library model list (place_model-er naam) |
| `create_road` | Points diye road (preset/width/surface) |
| `generate_highway` | from→to lomba highway (5km+) |
| `add_prefab` | Junction: Cross/T/Y/Roundabout |
| `add_patch` | Bezier terrain patch |
| `place_model` | Library model boshao (bd_house, bd_lamp, ra_*) |
| `add_sign` | Sign board + text |
| `add_trigger` | Trigger area (City/Checkpoint/Garage...) |
| `add_water` | Pond/River/Lake/Sea |
| `set_road_texture` | Road surface/custom texture/tint/scale |
| `set_model_texture` | Model texture/tint/scale |
| `move_object` | Move/rotate/scale (road node-o) |
| `delete_object` | Object delete |
| `list_objects` | Sob object kind/index/pos + layer/hidden/locked/group shoho |
| `validate_map` | Problem check |
| `save_map` / `load_map` | .bdmap save/load |
| `export_map` | bdmap/glb/obj/png/json/sectorpack/unitypack/unrealpack/godotpack |
| `screenshot` | Live editor screenshot PNG (editor khula lagbe) |
| `set_quality` | Low/Medium/High (live) |
| `set_streaming` | Low 400m/Medium 700m/High 1200m/Off (live) |
| `set_camera` | Camera target move (live) |
| `set_road_markings` | Center/edge/lane lines, arrows, stop line |
| `add_zebra_crossing` | Zebra crossing stripes |
| `add_marking` | Pro marking entry add (25 type, dash/offset/worn/reflective, headless-o hoy) |
| `list_markings` | Road-er marking + roadside entry list (read-only) |
| `set_roadside` | Procedural roadside infra add (18 type: guardrail/barrier/studs/lights/drain, headless-o hoy) |
| `apply_bd_preset` | BD preset Village/District/Regional/National/Urban (headless-o hoy) |
| `paint_scatter` | Asset scatter / Tree-Bush-Grass paint area / village cluster (headless-o hoy) |
| `place_building_row` | Road pashe building row (side/spacing/setback, headless-o hoy) |
| `add_sign_template` | Sign template DirectionBoard/Warning/SpeedLimit/NoEntry/Info, Bangla+English text (headless-o hoy) |
| `set_road_type` | classification preset (14 class) |
| `set_lane_config` | lane configuration + per-lane edit |
| `create_connection` | Road connection Merge/Diverge/Acceleration/Deceleration/ramp/lane add-drop/slip/CD/flyover/underpass/T/Y/cross + lane alignment (mainLaneCount/rampLaneCount/mergeTargetLane/accelLaneWidth/shoulderWidth/mergeStart/mergeEnd) (headless-o hoy) |
| `list_connections` | Connection list (read-only, headless-o hoy) |
| `get_network_graph` | Road network graph: nodes/edges + disconnected ramp endpoints (read-only, headless-o hoy) |
| `create_interchange` | Diamond/Trumpet/Cloverleaf/Partial/Directional/Stack preset (headless-o hoy) |
| `set_object_flags` | Hierarchy flags: hidden/locked/layer/group (headless-o hoy) |
| `select_objects` | Live editor-e multi-select (items: kind+index list) |
| `set_road_lanes` | Lanes 0=auto/1-8, laneWidth, shoulder, widthFromLanes, arrowsPerLane (headless-o hoy) |
| `set_road_bank` | Banking -15..15 deg + autoBank curvature (headless-o hoy) |
| `split_road` | Road split at nodeIndex (headless-o hoy) |
| `merge_roads` | Merge two roads, matha 30m-er moddhe (headless-o hoy) |
| `add_terrain` | Heightfield terrain boshao (pos/size/resolution, headless-o hoy) |
| `sculpt_terrain` | Raise/Lower/Smooth/Flatten/Hole/Restore brush (center/radius/strength, headless-o hoy) |
| `paint_terrain` | Grass/Soil/Mud/Sand/Dirt paint brush (headless-o hoy) |
| `modify_road` | Road modify: name/width/surface/lanes/bank/bridge/points |
| `create_bridge` | Bridge: Beam/Causeway/Arch/Suspension + height |
| `create_junction` | Junction prefab (add_prefab alias) |
| `place_asset` | Asset boshao (place_model alias) |
| `modify_terrain` | Terrain brush (sculpt/paint alias) |
| `create_water` | Water (add_water alias) |
| `get_selected_objects` | Live editor selection (headless: empty + note) |
| `get_map_statistics` | Counts, road km, permission/bind info |
| `undo_action` / `redo_action` | Undo/redo (live history / headless history) |

Positions `[x, y, z]` metre-e, y = height (0 = ground). Sob mutation-e
editor-e **Undo (Ctrl+Z)** kaj kore.

## Example prompts / udahoron

- "BD Map Editor-e Dhaka theke Chattogram style 10km National highway banao,
  pashe bd_lamp boshao, 2km por por sign dao 'Chattogram 8 km'."
- "Create a village: Local road loop, 20 bd_house, 1 bd_mosque, 1 bd_teastall,
  pond, then validate and save to village.bdmap."
- "Map info dekhao, tarpor camera 3000,0,0 te niye screenshot nao."
- "Quality Low kore dao, streaming 400m — low-end PC test korbo."

## Direct bridge (advanced, no MCP client)

Editor khula thakle jekono script thekeo bola jay — TCP 127.0.0.1:28765,
ek line JSON, ek line reply:

```json
{"command":"create_road","params":{"points":[[0,0,0],[500,0,0]],"preset":"National"}}
{"command":"get_map_info"}
```

Reply: `{"ok":true,"result":{...}}` ba `{"ok":false,"error":"..."}`.


## Security / permission (professional MCP)

- **Localhost only, enforced:** bridge `127.0.0.1:28765`.
  `BDMAP_BRIDGE_HOST`-e non-loopback dile ignore hobe.
- **Permission:** live editor-e **AI Console > AI Permission**
  (ReadOnly / Edit default / Full, persisted). Headless-e env
  `BDMAP_PERMISSION=ReadOnly|Edit|Full`.
  - ReadOnly: query tool only (`get_map_info`, `list_objects`,
    `validate_map`, `get_selected_objects`, `get_map_statistics`...).
  - Edit: create/modify OK; destructive (`delete_object`,
    save/export overwrite, live `load_map`) te `confirm:true` lagbe.
  - Full: sob allowed. AI onumoti chara map delete/overwrite parbe na.
- **Schema validation:** required arg / type / range check, clear error.
- **File access restriction:** live editor-e path shudhu user folder /
  current map folder / project folder + allowed extension. Headless-e
  working folder / temp / `BDMAP_MAP` folder / `BDMAP_ALLOWED_ROOTS`
  (path-separator diye ekadhik). Traversal (`../`) diye baire gele
  reject, Full/`confirm:true` chara.
- **Audit log:** live editor `user://mcp_audit.log`; headless
  `BDMAP_AUDIT_LOG` ba `./mcp_audit.log`. Prottek tool call log hoy.
- **Undo:** live editor history; headless in-process history per map
  file (`undo_action` / `redo_action`).
- `validate_map` structured report dey: errors/warnings/suggestions
  count + issue list (severity/category/kind/index/pos shoho).
