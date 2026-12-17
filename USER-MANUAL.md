# BD Map Editor - User Manual (v2.18.1)

New in v2.18.1: File > Import .bdmap from local disk (replace/merge/drag-drop), built-in hidden update server. v2.18.0: connect 2 road points = continuous mesh between them; Ctrl+click 3-5+ points + Multi Connect = one hub mesh, per-arm/side customize (flare/width), T-crossing markings. Ready maps in maps/ folder: dhaka-combined, dhaka-city, mawa-gazipur, airport-gazipur (Load kore khulo).

## Run (Windows)
Unzip `BDMapEditor-Windows.zip`, double-click `BDMapEditor.exe`.
No Godot / .NET install needed. Windows 10/11 64-bit.
First run-e Windows SmartScreen warning ashle: More info -> Run anyway
(unsigned build).

## First map (5 minute)
1. Item type = **Road**, preset select (National 14m etc.)
2. Ground-e click kore node boshao, Enter = finish
3. Node drag = curve, **Shift+Click** = straight angle snap,
   **Shift+Click node** = insert node, **Shift+Drag node** = height
4. Left panel ROAD SIDES: terrain/sidewalk/vegetation/railing -> Apply
5. Item type = **Prefab**: Cross/T/Y/Roundabout place, Road mode-e
   red node-e click = connect
6. **Assets**: nijer model import (GLB/OBJ/FBX/ZIP/BLEND...),
   configure-e Entry green / Exit red point click kore add, Place in Map
7. **Side Objects**: lamp/tree/house spline borabor repeat
8. Sign / Trigger / Bezier Patch / Bridge - left+right panel theke
9. **Check** = validation, **Save Map** = .bdmap custom pack (map + imported assets +
   checksum, +.bak backup) - ek file-e puro map, share kora jay,
   **Export** = .bdmap custom format (map+assets ek file-e),
   GLB / OBJ+MTL (3D), top-down PNG (UI map),
   sector pack (200m sector JSON + index), ba map JSON

## Import .bdmap (File menu)
- **File > Import .bdmap...** = .bdmap file (packed ba old plain JSON)
  select koro, current map replace hoye import hobe. Unsaved change
  thakle age warning asbe.
- **File > Import Map (merge into current)...** = onno map current
  map-er sathe jog hobe. Auto offset = current map-er purbe 50m gap;
  chaile manual offset X/Z dao. Ek name thakle rename-conflicts on
  rakhle `_imp` jog hoye alada hobe. Merge-er por **Save Map** diye
  save kore nio (current file path bodlay na).
- .bdmap file editor window-te **drag-and-drop** korleo import/merge
  choice asbe. Vul/corrupted file hole error dialog dekhabe, current
  map thik thakbe. Import kora file **Recent Maps**-eo paba.

## Move / Rotate / Scale tools (v2.15)
Top bar ba left quick-tools theke **Move** select kore jekono point/object
(road node, model, prefab, patch, sign, trigger, water) click koro -
RGB arrow (red X, green Y height, blue Z) asbe. Body drag = move,
arrow drag = oi axis-e move, Shift+drag road node = height.
**Rotate** tool drag left/right = ghorao, **Scale** tool drag up/down =
size (road node-e scale = road width). **Esc** = drag cancel / deselect.
Item type grid left panel-e; active tool/item highlight hoye thake.

## Safety (0 loss)
Autosave (Settings-e time change), crash hole next start-e Recover prompt,
unsaved change thakle quit/new-e warning, title-e * mark, Undo Ctrl+Z.

## Shortcuts
Right-drag orbit, Middle pan, Wheel zoom, WASD/QE fly, Ctrl+S save,
Ctrl+Z/Y undo/redo, Ctrl+D duplicate, Del delete, R rotate sign/trigger.

## FBX import note
FBX/DAE/3DS/STL/PLY convert-er jonno `tools/assimp.exe` rakho
(assimp.org), na hole Blender theke GLB export kore import koro.
ETS2 .pmd direct na - Blender SCS tools diye GLB baniye nao.

## Texture change (v2.14)
- Model / sign select koro, ba Road / Bezier Patch / Prefab mode-e jao -
  right side-e **TEXTURE** panel asbe.
- Uporer dropdown diye target choose koro (Model / Model default /
  Road surface / Road terrain / Patch / Prefab surface / Sign face).
- **Change Texture...** = nijer image (png/jpg/webp) bosao,
  **Reset Texture** = default-e ferot, **Tint** = color, **Texture scale**
  = repeat beshi/kom. Road/prefab-e preset surface-o ekhanei ache.
- Library model-er default texture: Assets -> Configure -> model select ->
  **Texture (default)...** - sob placement-e lagbe.
- Custom texture .bdmap-er vitore pack hoye jay, map share korleo thakbe.

## Update (v2.14)
- Top bar **Update** button: dialog-e result dekhabe (latest acho /
  update ache / network problem). Kono server address bosate hobe na -
  built-in update server software-er vitorei ache, address dialog-e
  dekhabe na.
- Update thakle dialog-e notun version + notes asbe, **Download &
  Install** click-ei auto download + install + restart hobe.

## AI / MCP - jekono AI diye map (v2.16)
- Editor khulle AI bridge auto ON (status bar-e `MCP ● 28765`).
  Window menu theke on/off kora jay.
- `mcp/` folder-e MCP server ache (`bdmap_mcp.py`, Python 3 lagbe).
  Claude Desktop / Cursor / VS Code / Google Antigravity / Gemini CLI /
  local model (LM Studio, Jan, Ollama+frontend) - sob config
  `mcp/README.md`-te ache.
- AI-ke bolo: "5km highway banao, pashe lamp, sign dao" - live map-e
  boshe jabe, Ctrl+Z undo-o kaj korbe. Editor bondho thakleo AI
  `.bdmap` file banate parbe, pore editor-e khulo.

## Sector streaming + boro map (v2.16)
- Map > **Generate Test Highway 5km** diye test koro: WASD diye samne
  gele pichoner sector hide hoye jabe, fire ashle abar asbe.
- Streaming radius: Map menu ba Settings - Low 400m / Medium 700m /
  High 1200m / Off. Full country map-e Low/Medium rakho.
- **Sector size** Settings-e change kora jay (50-2000m, default 200m).
- Save/export sobsomoy puro map - hide thaka sector-o jabe.

## Quality / low-end PC (v2.16)
- Settings > Quality: **Low** (purono/low-end PC), Medium (default),
  High (v2.15 look). Status bar-e FPS/draw/sectors dekha jay.
- FPS kom thakle editor nijei Low suggest korbe.
- Texture quality-o quality onujayi: Low-te mipmap bias beshi
  (kom VRAM bandwidth), anisotropic Low 4x / Medium 8x / High 16x
  (aniso porer start theke full effect).
- Contact shadow: High-te shadow object-er gaye lege thake
  (normal bias 0.45), Low-te ektu loose (0.9) jate acne na hoy.

## Weather / Lighting Presets (Unreleased)
- View menu > **Weather: Morning / Noon / Afternoon Golden /
  Overcast / Monsoon Rain / Dusk**. Sun, sky, fog, ambient sob
  bodlay; setting save thake. Sudhu **Realistic view (F5)**-e
  effect - Editing/Debug-te neutral Noon light thake.
- **Monsoon Rain**: brishti porbe (quality onujayi kom/beshi),
  rasta veja hobe (dark + shiny). Map data bodlay na.
- View > **Reflection Probe On/Off (High)**: High quality-te
  camera-r ashepashe local reflection (veja rasta/pani/tin).
  Low-end PC-te off rakho.

## Notun choto features (v2.16)
- Ctrl+C / Ctrl+V model copy-paste, Ctrl+D duplicate (sob object-e)
- **M** = measure tool (click kore distance)
- Ctrl+1/2/3 camera bookmark save, 1/2/3 recall
- Grid size + snap-to-ground Settings/Edit menu-te
- Map > Map Statistics, Map > Export Current Sector Only

## Road markings (v2.16)
- Left panel **Road Markings...**: center line (none/solid/dashed/double,
  white/yellow), edge lines, lane count (0 = auto), lane arrows
  (straight/left/right), stop line - Apply to Road / ALL Roads.
- **Add Zebra Crossing** chap diye road-e click koro; Move tool diye
  drag, R rotate, Del delete.

## Markings Pro + Roadside Infra (Unreleased)
- Left panel **Markings Pro + Roadside...**: selected road-er
  marking list + roadside list. Type select kore **Add**,
  list theke select kore width/dash/offset/start/end/opacity/
  worn/color/side bodle **Apply Marking**. Duplicate/Reverse/
  Copy/Paste, **Apply Set to ALL Roads**-o ache.
- **BD preset** button: Village / District / Regional /
  National / Urban - ek click-e marking + roadside set bosbe,
  pore sob edit kora jabe. National = 4 lane, double yellow,
  guardrail, studs, street light, km post.
- Marking type: center solid/broken, double yellow/white,
  solid+broken, no-passing, edge/shoulder/emergency, lane
  divider, bus/cycle lane, give-way, sob arrow (U-turn shoho),
  bus stop box, parking, speed breaker, school zone, railway
  crossing, zebra, stop line.
- Roadside type: W-beam guardrail, concrete/steel/cable
  barrier, delineator, road stud, bollard, safety fence,
  crash cushion, street light, km post, bus shelter, bench,
  dustbin, concrete drain, gutter, drain cover, culvert.
  Side (Both/Left/Right), offset, spacing, density, jitter
  set kora jay - sob spline dhore bosbe.
- Prefab junction-e zebra + stop line + arrow auto bosbe
  (roundabout-e give-way). Markings road mesh-e merge na -
  alada layer, undo/redo + .bdmap + GLB/OBJ export-e thake.

## Roadside Infrastructure Pro (Unreleased)
- **Workspace tabs** (top): Road Studio / Environment Studio /
  Infrastructure Studio - item grid + panel filter hoy, map data
  ek-i thake.
- **Tools Pro panel** (Environment/Infrastructure studio):
  Paint (drag-e asset), Scatter (click-e radius-e N asset),
  Path (click point, Enter = spline borabor bosbe), Array
  (selected model-er copy), Erase (drag-e muche), TreePaint/
  BushPaint/GrassPaint (vegetation area), VegErase. Radius/
  spacing/count/density/species set kora jay, **Align to
  surface** on thakle terrain height-e bosbe. Shortcut:
  P = Paint, B = TreePaint, X = Erase. Sob undo (Ctrl+Z) hoy.
- **Building Row**: road select kore button = rastar dui pashe
  building row bosbe (pore prottekta alada edit kora jay).
  **Village Cluster**: camera centre-e gram-er moto house/shop/
  tree cluster.
- **Sign Template**: template select, Bangla/English text likhe
  **Place Sign**; selected sign-e **Apply to Selected Sign**-o
  hoy. Direction board, warning triangle, speed limit, no
  entry, bus stop/hospital/parking sign ache.
- Roadside type-e ekhon **Transformer** (pole-mount tank+fins+
  bushing) ar **ServiceDropCable** (pole theke building-e tar)
  ache - Markings Pro panel theke add koro. Library-te
  `bd_transformer` model-o ache.

## Road Type & Lane Type Pro (Unreleased)
- Top-bar **Road Type / Lanes** button: Road Type dropdown
  (Village..Ramp 14 class), Lane Config (Single/TwoWaySingle/
  1+1/2+1/2+2/3+3/4+4/6+6/Custom), Divided/Undivided.
- Lane preview top-view te dekha jay (arrow shoho); lane list theke
  lane select kore type/width/direction/speed/enabled bodlano jay,
  Add/Remove/Move Up/Down diye sajano jay.
- Median width + barrier, left/right shoulder, sidewalk, curb,
  drainage, cycle path, bus bay - total cross-section width live
  hisab hoy, road ribbon sei width follow kore.
- **Auto Markings from Lanes**: lane onujayi edge/divider/centre/
  arrow boshe. Manual marking edit Markings Pro-tei thake, auto
  button na chaple overwrite hobe na.
- **Reset to Preset**: class preset-e ferot.
- Lane width default gulo editor-er configurable default, badhyotamulok
  engineering standard na.

## Road Connection & Interchange (Unreleased)
- Top-bar **Connections** button: Main road + Connecting (ramp) road
  select koro, Type (Acceleration/Deceleration/Merge/Diverge/
  EntryRamp/ExitRamp/LaneAdd/LaneDrop/SlipRoad/
  CollectorDistributor/Flyover/Underpass/TJunction/YJunction/Cross),
  Side Left/Right, Start distance, Lane length, Taper, Lane width.
- **Preview** = teal preview; **Apply Connection** = save. Accel
  lane-e entry taper + parallel lane + merge taper + gore chevron +
  broken divider + yield triangle auto boshe. Exit lane ulta.
- List theke connection select kore **Delete / Disconnect** (road
  thakbe, shudhu connection jabe) ba **Focus** (camera sekhane).
- **Interchange preset**: Diamond/Trumpet/Cloverleaf/Partial
  Cloverleaf/Directional/Stack select kore **Create Interchange**
  chaple camera target-e puro interchange boshe - sob road/ramp pore
  alada edit kora jay, ek Undo-te sob jabe.
- Validate Map connection problem-o dhore: main/connecting road
  missing, merge point road-er baire, duplicate, lane mismatch,
  elevation jump.
- **Geometry repair**: cloverleaf loop/outer ramp-er prottek
  endpoint main/cross road-er edge-e exact boshe, cross highway
  bridge-e main-er upor diye jay (grade separation). Accel lane
  ekta continuous surface, taper-er moddhe paved gore strip +
  chevron (lane-er sathe overlap na). Validate Map ekhon floating
  ramp endpoint ar junction-chhara same-level crossing-o dhore
  (Road Network Graph geometric check).
- **Lane alignment**: Main lanes (0=auto), Ramp lanes, Merge
  target lane (0 = edge-er pashe notun lane, 1 = sobcheye bairer
  existing lane), Accel width (0=auto), Shoulder width, Merge
  start/end (0=auto). Panel-e value bodlale preview live update hoy
  (shudhu preview geometry rebuild). **Regenerate Connection /
  Rebuild Merge Geometry** selected connection abar banay,
  **Validate Ramp** status + issue dekhay, **Reset Geometry** sob
  connection saved data theke rebuild kore. Status line-e graph
  onujayi ramp connected/disconnected dekhay.
- Diamond/Trumpet/Directional/Stack ramp endpoint-o ekhon
  main/cross road edge-e exact boshe (cloverleaf-er moto).

## Terrain Pro (Phase 4, Unreleased)
- Left panel **Terrain** item type: faka ground-e click = notun
  heightfield terrain. Panel-e size/grid set kore **+ Place Terrain
  at Camera**-o hoy. Terrain select/move/rotate/scale/delete (Del),
  duplicate (Ctrl+D), layer/group/hidden/locked sob chole.
- Brush: **Raise / Lower / Smooth / Flatten** sculpt, **Paint**
  (grass/soil/mud/sand/dirt layer), **Hole** (cell kete tunnel/
  cutout), **Restore** (hole bhore), **Move** (terrain dhore tano).
  Radius + Strength slider; drag kore sculpt, ek stroke = ek Undo.
  Esc dile stroke cancel.
- **Flatten Along Nearest Road**: road-er niche terrain road height-e
  soman kore, pashe smooth blend. **Bridge Embankment**: bridge
  road-er dui mathay terrain uchu kore (khore na).
- **Heightmap PNG**: Import grayscale PNG = pahar (mid-grey soman,
  white +20m, black -20m); Export = bortoman terrain PNG.
- Terrain 4x4 chunk-e stream hoy - camera dure gele chunk hide.

## Asset Pro / Asset Manager (Phase 4, Unreleased)
- **Window > Asset Manager** (ba Content Browser / Assets panel
  theke): missing file scan, duplicate (same hash) list, batch
  import (onek file / puro folder), batch replace (A model-er sob
  placement B diye, position thake), relink (moved file abar point
  koro, placement thake), dependency list, Record Hashes.
- Missing placed model map-e **magenta placeholder box** dekhabe -
  file ferot anle ba relink korlei asol model asbe.
- File disk-e change hole manager-e **[CHANGED on disk]** warning;
  thik thakle **Record Hashes** chap dao.
- **Configure Pro** (Window menu): LOD1/LOD2 model + distance
  (camera dure gele halka model), pivot offset + origin center/base,
  per-surface material slot texture/tint, collision box preview.

## Map Validator Pro (Unreleased)
- Top bar **Validate** ba **Map > Validate Map**: Error (lal) /
  Warning (holud) / Suggestion (nil) list. Check kore: broken /
  near-miss road connection, overlapping road, missing asset /
  texture / material / export dependency, invalid spline node
  (duplicate / NaN), bridge connection, duplicate name/ID,
  sector-boundary outlier, invalid metadata.
- Issue-te **double-click** korle oi object select + camera focus.
- **Export Report** diye .txt / .json report save kora jay.
- MCP `validate_map` tool-o same structured report dey.

## AI / MCP Security (Unreleased)
- Bridge **localhost only** (127.0.0.1:28765) - LAN/internet theke
  keu dhukte parbe na.
- **Window > AI / MCP Console**-e AI Permission toggle:
  **ReadOnly** (AI shudhu dekhbe), **Edit** (default - create/modify
  parbe, delete / overwrite / load-replace-e `confirm:true` lagbe),
  **Full** (sob parbe). Setting save thake.
- AI file access shudhu user folder / current map folder / project
  folder-e; baire path reject hobe (Full/confirm chara). Extension-o
  check hoy (.bdmap/.glb/.obj/.png/.json/pack).
- Prottek AI tool call console-e live log + `user://mcp_audit.log`
  file-e audit log. Headless server-e env `BDMAP_PERMISSION`,
  `BDMAP_ALLOWED_ROOTS`, `BDMAP_AUDIT_LOG` (mcp/README.md dekho).
- Notun tool: `modify_road`, `create_bridge`, `create_junction`,
  `place_asset`, `modify_terrain`, `create_water`,
  `get_selected_objects`, `get_map_statistics`, `undo_action`,
  `redo_action` (mot 44 tool).

## Crash recovery, tutorial, rollback (Unreleased)
- Editor crash/kill hole porer start-e **crash recovery** dialog
  autosave ferot deyar offer dibe; details `user://crash.log`
  (last action shoho).
- Prothom launch-e **5-step tutorial** (logo shoho) asbe;
  "Don't show again" tick dile ar asbe na. **Window > Tutorial**
  theke jekono somoy abar khula jay.
- Update install-er age ager version `bdmap-backup-previous`
  folder-e backup hobe; problem hole **About / Update dialog >
  Rollback to Previous Version**.
- **About > Licenses / Third-Party**: RoadArchitect (MIT), Godot
  (MIT) shoho sob license notice.
- ZIP safety: .bdmap / asset ZIP-e `../`, absolute path ba symlink
  entry thakle reject hobe - library-r baire kichu likha hobe na.

## Ramp Connect Tool (Unreleased)

Left panel **Ramp Connect** (Road Studio): 1) main highway-te click
(start distance auto), 2) Merge Side Left/Right, 3) ramp spline draw
(click node, Enter = finish), 4) Connect Type + Accel Length/Taper/
Ramp Width/Accel Width/Main Lanes/Target Lane set, 5) **Generate** =
blue preview + label, 6) **Apply** = ramp road + acceleration lane +
merge taper + gore chevron + marking save. Draw na korle auto ramp
curve hobe. Tabs: Geometry/Marking/Gore/Shoulder/Elevation/Advanced -
sob value live preview update kore. Gore tab-e chevron angle/spacing/
width bodlano jay. Preset dropdown-e BD preset (National Highway,
Expressway, Dhaka Urban, Rural, Flyover Entrance/Exit, Toll Plaza,
Interchange), **Save Preset** diye nijer preset save hoy. Preview
Markings/Lane Boundaries/Gore/Accel Lane show-hide + Wireframe toggle
ache. Blue preview ar label export-e jabe na.

**Road Marking Properties**: Ramp panel-er Marking tab theke ba
"Marking Properties tabs..." button-e khule; tab onujayi marking list
(Lane/Edge/Center/Arrows/Merge/Gore-Chevron/Crosswalk/Stop-Yield/
Custom), type/color/width/dash/gap/offset/opacity/start-end edit
korlei road-e live update hoy.

**Road Pro (shob tools)**: left panel-er "Road Pro (shob tools)..."
button-e tabbed panel khule - Lanes+Bank / Geometry / Profile /
Cross-Section / Surface / Markings / Roadside / Operations. Geometry
tab-e node list theke node select kore XYZ edit, insert/delete,
smooth/straighten/fillet/reverse, extend/trim, parallel/mirror road,
align/distribute/resample/simplify. Profile tab-e elevation graph-e
point drag kore height, grade set, embankment/cut/fill slope. Baki
tab-e cross-section, surface (worn/wet), markings preset, roadside
quick-add, ar operations (split/merge/connect/bridge/tunnel, settings
copy-paste shob road-e, preset save, statistics). Shob-i undo (Ctrl+Z)
diye ferot jay.
