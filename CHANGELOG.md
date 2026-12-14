# BD Map Editor - Changelog

## v2.16.1 (2026-12-14) - Quick action tool icons
- Quick-tools toolbar: drawn icons (procedural, no image files) + tiny label under each of 16 actions - Select cursor, Move 4-way arrows, Rotate circular arrow, Scale expand corners, Road with centre dashes, Prefab cross junction, Patch grid+control points, Terrain mountains, Model cube, Sign signpost, Trigger dashed zone, Water waves, Assets cube, Box+plus, Measure ruler, Bridge arch. Hover brightens, active tool accent highlight, tooltips name+use. Fits 720p height.
- Same drawn icons on left item-type grid and top toolbar (Save/Load/Undo/Redo/Duplicate/Delete/Assets/Check/Export, Select/Move/Rotate/Scale, New/Recent/Settings/Help/About/Update).

## v2.16.0 (2026-12-14) - MCP for any AI, sector streaming, low-end performance
- AI / MCP (jekono AI map banate parbe): editor live bridge on
  127.0.0.1:28765 (Window > AI / MCP Bridge, default ON, status bar
  "MCP ● 28765") + standalone MCP server mcp/bdmap_mcp.py (Python stdlib,
  stdio) with 25 tools: get_map_info, list_assets, create_road,
  generate_highway, add_prefab, add_patch, place_model, add_sign,
  add_trigger, add_water, set_road_texture, set_model_texture,
  move_object, delete_object, list_objects, validate_map, save_map,
  load_map, export_map, screenshot, set_quality, set_streaming,
  set_camera. Editor khula thakle live map-e undo shoho kaj; bondho
  thakle .bdmap file headless edit. mcp/README.md-te config: Claude
  Desktop, Cursor, VS Code, Google Antigravity, Gemini CLI, ar local
  model (Ollama/LM Studio/Jan via MCP client - server model-agnostic).
- Sector streaming (long / full country map): full map memory-te thake,
  camera-r radius-er baire sector hide/unload, fire ashle abar load.
  Radius Settings/Map menu: Low 400m / Medium 700m / High 1200m / Off.
  Roads/prefabs/patches/models/signs/triggers/water/boxes sob stream hoy;
  selected/dragged kokhono hide hoy na. Save/load/export sobsomoy full map.
  Map > Generate Test Highway 5km diye test koro. Ground+grid camera-r
  sathe follow kore, tai country-size map-eo ground sesh hoy na.
- Sector size changeable: Settings-e 50-2000m (100/200/400/500/1000
  common, default 200m), persisted; streaming, sector readout, sector
  export sob jaygay apply hoy.
- Low-end performance: Quality Low/Medium/High (Settings, persisted,
  default Medium). Low = MSAA off, SSAO/glow/fog off, shadow off,
  vegetation/roadside cap kom, streaming 400m. Medium = MSAA 2x, glow/fog
  on, shadow 250m, streaming 700m. High = v2.15 look (MSAA 4x, SSAO,
  shadow 400m, streaming 1200m). Status bar-e FPS + draw calls + loaded
  sectors + MCP indicator (Settings-e off kora jay). FPS 25-er niche 5s
  thakle Low quality suggest kore (auto-switch kore na). Node drag-e sudhu
  oi road rebuild hoy (age sob road); hover picking throttled; vegetation
  MultiMesh culling AABB fixed.
- Point-by-point editor features:
  1. Copy/paste placed model Ctrl+C / Ctrl+V (offset shoho paste)
  2. Duplicate (Ctrl+D) ekhon model/sign/trigger/water/prefab-eo kaj kore
  3. Measure tool (M / Map menu): click point, segment + total distance
  4. Camera bookmarks: Ctrl+1/2/3 save, 1/2/3 recall (View menu-o ache)
  5. Grid size Settings-e changeable (1-50m, persisted)
  6. Snap to ground toggle + Snap Model to Ground (Edit menu)
  7. Map > Map Statistics: roads km, objects, sectors, bounds, file size
  8. Map > Export Current Sector Only (sector JSON)
  (Align/distribute na: editor-e multi-select nai, single selection.)
- Road markings editor: left panel "Road Markings..." (Road mode) -
  center line none/solid/dashed/double + white/yellow, edge lines on/off
  + color, lane dividers auto-by-width ba fixed count, lane arrows
  straight/left/right interval-e, stop line prefab-er age, zebra
  crossing click-place (Move drag, R rotate, Del delete). Markings road
  DTO + crossings list-e save hoy, undo/redo, GLB/OBJ export-e jay.
  MCP: set_road_markings + add_zebra_crossing (mot 25 tool).

## v2.15.0 (2026-12-13) - Move tool fix, complete debugging, UI overhaul
- MOVE TOOL FIX (reported: "click dis but move tool kaj kora na"): picking
  was split by item type, so with Select item + Move tool clicking a road
  node (especially a finished road) selected nothing - no RGB arrows, drag
  did nothing. Now Move/Rotate/Scale pick ANY editable point/object
  (road node of any road, prefab, patch point/center, placed model, sign,
  trigger, water, box) whatever the item type: click = select + gizmo
  arrows, drag body = move on ground plane (height preserved), drag arrow
  = axis move, Shift+drag road node = height, Esc = cancel drag (restores
  position), Esc again = deselect. Empty-ground click in Move/Rotate/Scale
  no longer adds road nodes / places items by accident.
- Rotate tool: drag left/right rotates model/sign/trigger/water/prefab/
  patch/box. Scale tool: drag up/down scales them (road node = road width,
  trigger = area size). R still rotates 15 degrees.
- Debugging pass fixes: drag release now always clears every drag flag
  (gizmo/asset-only drags could stay stuck); asset/sign/trigger drags no
  longer drop objects to Y=0; status messages no longer overwritten by
  mouse coordinates (coords moved to status-bar center); WASD fly no
  longer triggers while typing in a text field; "+ Add Box" no longer
  hidden by contextual panels; prefab controls no longer overflow the
  left panel; old/minimal .bdmap JSON loads null-safely (missing lists,
  short heights/colors); gizmo arrows have bigger pick radius, hover
  highlight and cannot be frustum-culled.
- UI A-to-Z: one dark theme (rounded panels, teal accent, hover/pressed/
  focus states) for top bar, menus, side panels, quick tools, Content
  Browser, texture/bridge/configure panels and all dialogs; item-type
  icon grid in the left panel; active tool + item type highlighted
  everywhere; icon toolbar buttons with tooltips; section headers;
  status bar = message left, coords/sector center, shortcuts right.

## v2.14.0 (2026-12-13) - Changeable textures everywhere + updater messages
- TEXTURE panel (contextual, right side): change texture / tint color /
  texture scale (repeat) for placed model, library model default (Configure
  -> "Texture (default)...", applies to all placements + preview + side
  objects), road surface, road terrain, Bezier patch, prefab surface and
  sign face. Target dropdown switches what you are editing.
- Custom image (png/jpg/webp/bmp/tga) copied into library textures_user/,
  saved in .bdmap (packed under assets/textures_user/), undo/redo works.
  Road/prefab preset surfaces still available in the same panel.
- Note: models without UVs (some Sculta starters) show a flat color sample
  of the texture; tint still works. UV-mapped models show the full texture.
- Updater: manual Update click now ALWAYS shows a dialog - checking /
  up-to-date / update available / "GitHub-e ekhono kono Release nai" with
  publish steps / network or rate-limit (403) error. Root cause of "update
  kaj kore na": repo has zero Releases, so there is nothing to download yet;
  publish a Release with the Windows zip and in-app update will work.
  Checks the releases list (prerelease allowed, first non-draft with zip).
- Load/undo faster: Content Browser no longer rebuilds per placed model.

## v2.13.1 (2026-12-13) - Bugfix: empty library, point picking, top menus
- FIX (critical): Content Browser showed "0 / 0 models" in the Windows exe.
  Seeding listed res://assets_imported, which in an exported PCK only returns
  .import/remap entries. Now seeds from an explicit 50-file manifest and the
  export preset ships the raw model files (include_filter). Existing installs
  get the defaults on next start; "Restore default models" button added.
- Points much easier to select: 32px screen-space pick radius (any zoom),
  nearest point wins, bigger node markers, white hover highlight + hand cursor.
  Placed models/signs/triggers/water: 64-72px.
- Top bar menus now real: File / Edit / Selection / View / Map / Window open
  working dropdowns (New/Open/Save/Recent/Export/Quit, Undo/Redo/Duplicate/
  Delete, Select/Deselect, camera/grid, validate/sector, browser/settings/
  help/about/update).

## v2.13.0 (2026-12-13) - RoadArchitect default models + road textures
- 23 more RoadArchitect default models in Content Browser (34 ra_* total):
  street lights (single/double/traffic), traffic light, stop sign, green
  blinder, road reflector, railings 2/5/6/7/8/9, tunnel 2L + cap, bridge
  pillar, suspension pillar, attenuator, barrel, warning sign, rumble
  strip, sidewalk cap, K-rail cap (ArchBase12m skipped: broken 130m height)
- Per-road Surface texture: Asphalt (procedural) / Asphalt HD / Concrete /
  Brick / Cobblestone / Dirt (RoadArchitect diffuse textures, tiled along
  road). Road mode left panel "Surface", saved in .bdmap, copy/paste/default
  carry it. Demo bridge uses Concrete.
- Demo map: RA street lights, traffic light, stop sign, railing, barrel

## v2.0.0 (2026-12-11) - Production
- Standalone Windows build (BDMapEditor.exe), app icon + splash
- New Map, Recent files, Settings (persisted), Help, About
- Unsaved-changes warning on quit/new, dirty * in window title
- Autosave recovery prompt on startup, editor log file
- USER-MANUAL.md, LICENSE.txt, Inno Setup installer script

## v1.8 - Shift road controls (angle snap / insert node / height)
## v1.7 - Debug self-test (21 checks), sector fix, parser hardening
## v1.6 - Prefab node terrain, patch tessellation/noise, road flags, Trigger
## v1.5 - Terrain material, snap-connect, copy/paste/default, Sign, semaphores
## v1.4 - Roadside spline objects + import
## v1.3 - Multiple connection points
## v1.2 - 3D model preview, click-to-add points
## v1.1 - Connection points, stats, suggestions
## Part 1-8 - Shell, road, sides, patch, prefab, bridge, import, export

## v2.1.0 (2026-12-11) - More export options
- Export OBJ + MTL (full 3D map, materials by color)
- Export top-down map PNG 2048px (roads/prefabs/patches/triggers,
  200m sector grid, north arrow) for UI/minimap
- Export sector pack: 200m sector JSON files + index.json
- GLB export now also includes signs + map objects

## v2.2.0 (2026-12-11) - Custom .bdmap format
- .bdmap is now a packed custom format: manifest.json (format/editor
  version, date, SHA-256 checksum) + map.json + all imported assets.
  One file = portable map, share/backup easily.
- Save Map writes .bdmap pack (+ .bak); Export adds .bdmap option.
- Load auto-detects new pack vs old plain-JSON .bdmap (both work),
  verifies checksum, extracts assets into the library.
- Asset library moved to user:// so import works in exported .exe.

## v2.3.0 (2026-12-11) - Engine export packs
- Unity pack (.unitypack): map GLB/OBJ/JSON/PNG/.bdmap + assets +
  BDMapImporter.cs editor script. Render pipeline auto-detect:
  URP (Universal Render Pipeline/Lit), HDRP (HDRP/Lit), Built-in (Standard).
  Importer builds road meshes, junctions, signs, trigger colliders.
- Unreal pack (.unrealpack): GLB/OBJ/JSON + roads/triggers/signs CSV
  (Unreal cm coordinates) for DataTable/Blueprint spawning.
- Godot pack (.godotpack): GLB/JSON + bdmap_loader.gd runtime loader
  (roads, signs, trigger Area3D, placed GLB assets).

## v2.4.0 (2026-12-11) - Water + Unity .bdmap import
- Water item type: click-place water plane, presets Pond/River/Lake/Sea,
  size/level/flow speed/wave height panel, drag/R/Del, saved in .bdmap,
  included in GLB/OBJ export. Procedural shaders/water.gdshader
  (waves + fresnel + sparkle, no texture).
- Unity BDMapImporter.cs: new menu "BD Map > Import .bdmap" - opens the
  .bdmap pack directly, unpacks assets to Assets/BDMap/ImportedAssets,
  builds roads/junctions/signs/triggers/water (URP/HDRP/Built-in).
- Godot loader + Unreal water.csv include water data.

## v2.5.0 (2026-12-11) - Content Browser
- Assets window now has an ETS2-style Content Browser: live rotating 3D
  model thumbnails in a grid (name + category + format), search box,
  single click selects (configure + preview), double click selects and
  places the model in the map. Selected card highlighted green.

## v2.6.0 (2026-12-11) - Content Browser redesign
- Full-window container layout: header (search + category filter + import),
  scrollable 5-column card grid, fixed detail column with live rotating
  preview, stats, Place/Configure buttons. Layout stays correct with any
  number of models; card thumbnails render once for performance.
- Assets button opens the Content Browser; Configure opens the old
  configure window (points/scale).

## v2.7.0 (2026-12-12) - Gizmo + road connect + quick tools
- RGB transform gizmo: click any object/point (box, placed model, sign,
  trigger, water, prefab, patch, road node) and red X / green Y / blue Z
  arrows appear; drag an arrow to move along that axis (snapped).
- Finished road connect: Road mode click another road's end node to merge
  into one road; New Road then click a finished road's end to continue it;
  click own start node to close a loop.
- Vertical quick-tools toolbar (Select/Move/Rotate/Scale/Road/Prefab/
  Patch/Sign/Trigger/Water/Assets/Add Box) with tooltips.

## v2.8.0 (2026-12-12) - Graphics upgrade + Sculta starter models
- Starter models generated with Sculta (github.com/wrong-nebula/sculta,
  Rust 3D modeling engine): bd_house, bd_shop, bd_lamp, bd_sign, bd_tree
  GLB in the asset library (sources in assets_source/*.sculta), placed in
  the demo map instead of plain low-poly boxes.
- Rendering: procedural sky + sky ambient/reflections, SSAO, glow,
  filmic tonemap + color adjustment, light fog, MSAA 4x + FXAA,
  soft shadows, anisotropic filtering.
- Vegetation: 3-cluster canopies with color variation, hi-segment
  spheres, tapered trunks. Grass ground uses noise shader.

## v2.9.0 (2026-12-12) - More Sculta BD models in the map
- 7 new Sculta-generated models seeded + placed in demo map:
  bd_busstop, bd_teastall (cha dokan), bd_mosque (dome + minaret),
  bd_fuelpump (canopy + 2 pumps), bd_rickshaw, bd_cone, bd_divider.
  Sources in assets_source/*.sculta. Library now 12 starter models.

## v2.9.1 (2026-12-12) - Shortcut hints in status bar
- Bottom status bar now shows shortcut keys on the right:
  WASD/QE fly, wheel zoom, R rotate, Del delete, Enter finish road,
  Ctrl+S save, Ctrl+Z/Y undo/redo, Ctrl+D duplicate, Shift+Click road.

## v2.10.0 (2026-12-12) - Contextual properties panel
- Settings no longer permanently shown: Position/Rotation/Scale only
  when a box object is selected; Bezier Patch settings only in Patch
  mode; Bridge only in Road mode; Road Sides only Road/Terrain;
  Prefab only in Prefab mode. Selected model/sign/trigger/water/node
  shows name + position + hints in Properties.

## v2.11.0 (2026-12-12) - Bridge Wizard + railing/divider + RoadArchitect assets
- Bridge Wizard panel (Road mode > Bridge Wizard...): bridge type
  Beam / Causeway / Arch / Suspension (towers + main cables + hangers),
  curvature follows road spline; height control; instant apply.
- Railing types: W-Beam, K-Rail (jersey), Concrete, Steel Tube, Cable.
- Center dividers: K-Rail, Concrete, Grass, K-Rail + Lamps,
  K-Rail + Blinders (10m+ wide roads). Railing/Divider-only apply too.
- RoadArchitect (MIT, github.com/MicroGSD/RoadArchitect) meshes converted
  FBX->GLB and seeded in library: ra_krail, ra_wbeam, ra_cable_barrier,
  ra_sidewalk, ra_railing1/3/4, ra_bridge_base, ra_barrel, ra_cone,
  ra_warning_sign + road textures in textures/. See THIRD-PARTY.txt.
- Bridge/railing/divider settings saved in .bdmap.

## v2.12.0 (2026-12-12) - In-app update system (GitHub Releases)
- On startup (3s) + top "Update" button: checks
  github.com/rafsanrakibdskm75/BD-Map-Editor latest release.
- Newer version -> popup with release notes; Download & Install
  downloads the release zip with progress, then an updater script
  extracts over the install folder and relaunches the editor.
- Needs a public GitHub repo with a Release containing the Windows zip.
