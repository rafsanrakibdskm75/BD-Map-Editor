# BD Map Editor - Changelog

## v2.18.1 (2026-12-17) - Import .bdmap from local disk + hidden update server + debugging
- Debugging audit fixes: failed import/merge no longer marks the map
  dirty or pollutes Undo; nested null entries in map data are cleaned
  instead of crashing; drag-and-drop also accepts old plain .json maps;
  one-shot import dialogs are freed after use; Undo history is
  capped by total snapshot size (big-map imports cannot OOM); import pickers use the
  native local-disk file dialog. Self-test now imports every shipped local
  maps/*.bdmap, checks every top-menu item is wired, the unsaved-changes
  warning, and drag-drop rejection.
- **Built-in update server**: update check prothome built-in update
  server-e hoy (address software-er vitorei, Settings-e kichu bosate
  hobe na, dialog-e kono address dekhabe na), na pele silent fallback.
  User sudhu dekhe: update available version + notes + **Download &
  Install**. Server-er bot-check page ashle software nijei solve kore
  retry kore (check + download dutotei). Download-er pore SHA256
  verify, mismatch hole install bondho.
- **File > Import .bdmap...** (age File menu-te import chilo na): packed
  ba plain-JSON .bdmap select kore current map replace; unsaved change
  thakle warning. **File > Import Map (merge into current)...**: offset
  (auto-east 50m gap ba manual X/Z) + rename-conflicts option diye
  current map-er sathe merge, reference (connection/placed asset) remap.
  .bdmap file window-te **drag-and-drop** korleo import/merge choice
  ashe. Invalid/checksum file-e error dialog, current map untouched.
  Imported file Recent Maps-e jog hoy.

## v2.18.0 (2026-12-17) - Continuous connect mesh + MultiPoint + BD maps
- **EndpointBridge continuous mesh**: connecting two road points/endpoints auto-generates one continuous road mesh between them (tangent-aligned, width/elevation interpolated, edge lines + dashed centreline continuous, curb-return flare at T mouth; coverage 100%, elevDelta 0.000). UI snap + MCP `connect_endpoints`.
- **Per-side customize**: Left/Right flare + width add independent, side mode Both/LeftOnly/RightOnly/None, panel sliders+spinboxes live preview, DTO/MCP; ramp merge uses same fields.
- **T-crossing markings**: zebra all approaches, stop line, give-way triangles, turn arrows, lane-guide dashes, centreline stops before junction.
- **MultiPoint connect**: 2,3,4,5+ points connect with ONE continuous hub mesh; per-arm flare/width/side mode, hub radius + corner radius customize; UI Ctrl+click + MCP `connect_points`; every arm coverage 100%, gap 0.000m.
- **BD maps included** (maps/ in release zip): airport-gazipur, mawa-gazipur (Padma Bridge), dhaka-city (Mirpur/Banani/Badda/Rampura/Savar/Nabinagar, Google-Maps layout), dhaka-combined (Mawa->Gazipur + Dhaka city one map).
- Junction connect fix (Dhaka city "road connect hoi ni"): prefab arms now follow real road approach directions/widths instead of fixed cardinal angles; junction = one shared pavement bounded by curb-return fillets (corner radius 10m arterial / 7.6m collector / 5m local) with lane-continuity guide dashes; square centre pad removed when roads touch; validator prefab connectivity by real approaches. Dhaka city map: Mirpur 10 approaches trimmed to roundabout ring, floating manual zebras removed (auto intersection markings align to approaches), backup dhaka-city-backup.bdmap. Max junction endpoint gap 0.005m.
- **Railing fix**: Steel Tube railing stepped `i += 2` over spline
  samples, skipping alternate segments (isolated bars, big gaps).
  Rails are now continuous tubes along every spline sample
  (Steel Tube 3 rails, Cable 3 cables), posts placed by arc
  length including both ends, end terminals added.
  Self-test: railing-continuity (coverage >=98%).
- **Junction flush join**: boundary-polygon junction surface
  (was flat disc below ribbon = black gap), widest-road material,
  white edge outline, endpoint-on-spline joins covered.
  Self-test: junction-flush (coverage/elevation).
- **Road points better**: every node marker on all roads,
  screen-space size, index labels, color code (start green /
  end magenta / current orange / selected yellow / others cyan),
  hover label with road+node+distance, pick radius 32->44px.
  Self-test: points-all-visible.

## v2.17.0 (2026-12-15) - Road Pro shob tools + Ramp Connect + Interchange
- Boro release: multi-select/hierarchy/layers, Road Pro (lanes/banking/
  geometry/profile/cross-section/surface/markings/roadside/operations
  ek panel-e), realistic graphics + weather presets + official logo,
  Terrain Pro + Asset Pro, MCP Professional (57 tools, permission/
  security) + Map Validator Pro, professional road markings +
  roadside infrastructure, road type/lane type system, road
  connection/interchange system, critical ramp/merge geometry repair
  (62/62 ramp endpoints connected, unified merge surface gap 0.000m),
  Ramp Connect tool (auto markings default OFF - nijer marks jog koro).
- Self-test 187/187.

### Road Pro Tools, shob tools ek panel-e
- **Road Pro panel** ekhon tabbed: Lanes+Bank (existing) / Geometry /
  Profile / Cross-Section / Surface / Markings / Roadside / Operations,
  selected road-e contextual, shob operation undoable.
- **Geometry**: node list (XYZ edit, distance/grade), insert midpoint,
  delete node, curve tension/smooth, straighten node/road, fillet
  corner radius, reverse direction, extend/trim start-end, parallel
  offset road left/right, mirror road, align height/line, distribute
  nodes, resample spacing, simplify nodes (Douglas-Peucker).
- **Profile**: elevation mini-graph (distance vs height, point drag =
  height), per-segment grade list, set grade %, smooth heights,
  flatten, raise/lower whole road, embankment height + cut/fill slopes
  (terrain ribbon profile/size-e apply hoy).
- **Cross-Section quick**: width/lanes/lane width/median/shoulders/
  sidewalk/curb/drainage + guardrail left/right toggles.
- **Surface quick**: surface type, texture scale, tint presets,
  worn/dirt amount, wetness override (tint darkening diye render hoy;
  worn marking-eo apply hoy). New DTO fields WornAmount/Wetness/
  EmbankmentHeight/CutSlope/FillSlope, old .bdmap default-e load hoy.
- **Markings quick**: BD preset buttons, center solid/broken/double
  yellow, edge lines, lane dividers, arrows toggle, zebra start/end,
  clear markings - shob editable Markings-layer entry.
- **Roadside quick-add**: street lights, guardrail, delineators, road
  studs, concrete barrier, kilometer posts, drain covers (spacing
  shoho), electric poles/drainage on-off, dense vegetation, clear.
- **Operations**: split at node, merge nearest, connect nearest
  endpoint, make bridge/tunnel, copy/paste settings, paste to ALL
  roads, save/apply user preset (user://road_presets.json),
  statistics (length/area/nodes/max grade/min radius).
- Self-test 187/187 (9 new rp-* checks). Demo: --show-road-pro-tools.

### Ramp Connect Tool + Marking Properties Tabs
- **Ramp Connect tool** (Road Studio, left panel + item type):
  reference workflow - click main highway (start distance picked),
  Left/Right merge side, draw ramp spline (click nodes, Enter =
  finish), configure, **Generate** = blue translucent preview +
  value labels (Main Highway / Acceleration Lane / Merge Taper /
  Gore Area / Ramp), **Apply** = ramp road + connection +
  acceleration lane + merge taper + gore + markings in one undo
  step. No drawn spline = auto ramp curve from radius/entry curve.
  Connect kinds: Entrance (Merge), Exit (Diverge), Parallel/Tapered
  Accel Lane, Lane Drop, Auxiliary Lane, Flyover Entrance/Exit.
- **Customization tabs** Geometry / Marking / Gore / Shoulder /
  Elevation / Advanced: ramp radius, entry/exit curve, start
  distance, superelevation (ramp banking), sidewalk, marking
  width/dash/gap/opacity, gore width/length, chevron
  angle/spacing/width, shoulder, accel offset, parallel distance,
  lateral gap, gradient, elevation, merge angle, ramp lanes,
  merge start/end - all live-preview updating, persisted in the
  .bdmap connection DTO (old maps default).
- **Gore chevrons like the reference photo**: long triangular
  neutral area, white V stripes with apex toward approaching
  traffic, adjustable angle/spacing/width/length; no lane markings
  inside the gore. Preview/labels are editor-only and stripped
  from GLB/OBJ export (self-tested).
- **Show/Hide** Markings / Lane Boundaries / Gore Area / Accel
  Lane + Wireframe preview toggles; Regenerate / Reset.
- **BD ramp presets**: Bangladesh National Highway, Bangladesh
  Expressway, Dhaka Urban Highway, Rural Highway, Flyover
  Entrance, Flyover Exit, Toll Plaza Approach, Highway
  Interchange - editable values, **Save Preset** stores user
  presets in `user://ramp_presets.json`.
- **Unified merge surface** (Md clarification): ramp flows into the
  parallel acceleration lane, taper narrows, at the merge point
  ramp+accel+main are one flush asphalt surface (inner boundary =
  main road edge, same elevation/material, no seam/overlap/gap;
  numeric continuity self-test: inner gap 0, taper end width 0,
  elevation delta 0). Ramp end width tapers to accel-lane width.
  **Auto markings OFF by default** - after merging the user adds
  their own markings as editable/deletable Markings-layer entries;
  opt-in checkbox restores generated markings. Gore paved width =
  gore triangle + driving lane (photo-style wide chevron area).
  Merge stage demos: `--show-merge-stage=1..4`.
- **Road Marking Properties panel** with tabs Lane Lines / Edge
  Lines / Center Lines / Arrows / Merge Markings / Gore-Chevron /
  Crosswalk / Stop-Yield / Custom Markings editing the selected
  road's marking entries (type/color/width/dash/gap/offset/
  opacity/start-end, add/delete).

### Ramp & Acceleration Lane Geometry Fix, gaps
- **Lane alignment config** on connections: `MainLaneCount`
  (0=auto), `RampLaneCount`, `MergeTargetLane` (0 = new lane beside
  the edge, 1 = outermost existing lane; inner boundary aligns to
  that lane boundary), `AccelLaneWidth` (0 = lane width x ramp
  lanes), `ShoulderWidth` (outer shoulder strip geometry),
  `MergeStart`/`MergeEnd` (merge footprint; width profile scales
  onto it). Panel fields + .bdmap DTO (old maps default) + MCP
  `create_connection`/`list_connections` fields (live + headless).
- **Live preview**: panel property edits rebuild only the preview
  holder; **Regenerate Connection / Rebuild Merge Geometry /
  Preview Merge / Validate Ramp / Reset Geometry** buttons and a
  graph connection-status line (connected via / DISCONNECTED).
- **Validator extra** (all with connection IDs): duplicate
  connection IDs, ramp endpoint outside merge region, lane
  boundary mismatch (target lane / lane counts / accel vs ramp
  width), same-level surface intersection outside the merge
  footprint, missing transition mesh, broken spline references.
- **Diamond/Trumpet/Directional/Stack** ramps now land exactly on
  main/cross road edges at matching elevation, tangent-aligned
  (same repair as Cloverleaf; stack mid-span heights still differ).
- **Visual test scenes A-F**: `--show-testscene=A..F` (straight
  highway + curved ramp / parallel accel + taper / left+right
  merge / 4-lane divided entrance / elevated highway + ground
  ramp / full cloverleaf) + `--screenshot-after=<path>` CLI.

### Critical Road Geometry & Interchange Repair
- **Road Network Graph**: nodes = endpoints/junctions/prefabs,
  edges = roads (lanes/width/elevation/direction/bridge).
  Connectivity is geometric (endpoint on ribbon + elevation +
  merge angle), not mere proximity; perpendicular same-level
  crossings without a junction do not count as connected.
  Validator reports floating ramp endpoints + unlinked crossings.
  MCP `get_network_graph` (read-only, live + headless), 57 tools.
- **Cloverleaf repair**: loop ramps are continuous entry-curve +
  arc + exit-curve geometry, outer ramps are tangent-aligned
  Beziers; every ramp endpoint lands exactly on a main/cross road
  edge at matching elevation (class presets no longer move
  interchange road widths). Cross highway grade-separated 6.5 m
  over main with bridge supports/railings. Graph check: 16/16
  ramp endpoints connected.
- **Acceleration lane rebuild**: one continuous boundary-curve
  surface (cross-subdivided, banking/curvature aware, road UV
  contract), smooth monotonic merge taper, left/right merge.
- **Gore area**: paved neutral gore strip split out of the taper
  surface (no overlap with the lane), chevrons + solid
  channelizing lines, adjustable `GoreWidth`/`GoreLength`
  (persisted in .bdmap, old maps default 1.6 m / taper).
- **Mesh QA**: MeshAccum welds duplicate vertices and drops
  degenerate triangles on build; up-facing winding enforced for
  connection surfaces. Self-test audits connection geometry
  (degenerate = 0, down-normals = 0 on surfaces).
- **Junction surface** from approach boundary polygon (main +
  connecting road edge points) instead of a disc approximation.

### Road Connection & Interchange System
- **Connection data layer** (third system beside Road Type / Lane
  Type): `Connections[]` entries (Id, Type, MainRoad, ConnectingRoad,
  Side, StartDistance, LaneLength, TaperLength, MergeAngle,
  LateralOffset, LaneWidth) persisted in .bdmap DTO, undo/redo via
  snapshot, disconnect keeps roads. 15 types: Merge, Diverge,
  Acceleration, Deceleration, EntryRamp, ExitRamp, LaneAdd, LaneDrop,
  SlipRoad, CollectorDistributor, Flyover, Underpass, TJunction,
  YJunction, Cross. Old maps load with zero connections.
- **Acceleration/deceleration lanes**: parallel lane ribbon beside
  the main road from the existing spline frames, entry taper +
  parallel run + merge taper (smooth width profile), gore chevron
  hatch, solid separation in tapers, broken divider in parallel run,
  edge line, merge/exit arrows, yield triangle, ramp blend quad.
- **Lane add/drop** transitions via node width scales + taper
  ribbon/markings; **slip road** and **collector-distributor**
  parallel carriageways (CD with concrete barrier); **flyover/
  underpass** grade separation (connecting road raised/lowered
  smoothly, bridge flag, abutment/retaining walls); **T/Y/Cross**
  junction surface + stop line/zebra.
- **Interchange presets**: Diamond, Trumpet, Cloverleaf (4 loops +
  4 outer ramps), Partial Cloverleaf, Directional, Stack
  (simplified multi-level) - generate editable roads, bridges,
  ramps and connections at the camera target, one undo.
- **Road Connections panel** (top-bar): main/connecting road
  pickers, type, side, start/lane/taper/width/gap/angle, teal
  preview, apply, list, delete/disconnect, focus, reverse side,
  interchange preset + size.
- **Validator**: disconnected connection references, merge point
  outside road length, duplicate connections, lane mismatch,
  elevation jump, short-taper suggestion - clickable focus.
- MCP now **56 tools**: `create_connection`, `list_connections`
  (read-only), `create_interchange` live + headless with
  permission/schema rules. Connection geometry exports to GLB/OBJ
  (named `ConnectionLane_*`/`ConnectionGore_*`/...).

### Road Type & Lane Type Pro
- **Road classification** (separate from geometry): Village /
  District / Regional / National / Expressway / Urban / Industrial /
  Concrete / Service / Access / Bridge / Flyover / Tunnel / Ramp
  presets set lane config, median, shoulders, surface and
  marking/roadside defaults. Stored as `RoadClass`; old maps derive
  a class from width/bridge flag, geometry unchanged.
- **Lane configurations**: Single, TwoWaySingle, 1+1, 2+1, 2+2,
  3+3, 4+4, 6+6, Custom; divided/undivided. Per-lane list with
  18 special lane types (Driving/Overtaking/Slow/Fast/Bus/BRT/
  Bicycle/Motorcycle/Parking/Emergency/Acceleration/Deceleration/
  Merging/Exit/Entry/Turning/UTurn/Truck), independent width
  (defaults per type), direction, speed-limit metadata, enabled,
  colour. Persisted in DTO (`Lanes[]`).
- **Cross-section editor** (top-bar "Road Type / Lanes"): visual
  top-view lane preview with arrows, add/remove/reorder lanes,
  median width + barrier, left/right shoulders, sidewalk, curb,
  drainage, cycle path, bus bay; live total-width calculation;
  road ribbon width follows the cross-section
  (e.g. National 2+2 = 4x3.5 + 2 median + 2x2 shoulder = 20.0 m).
- **Geometry**: raised median + optional barrier, special-lane
  tint bands (bus/BRT/cycle/parking/emergency/motorcycle),
  variable width along spline (`NodeWidthScales`), junction taper
  toward connected road width. Named nodes export to GLB/OBJ.
- **Auto markings from lane config** (button/MCP only, manual
  Markings Pro edits preserved otherwise): edge lines, broken
  same-direction dividers at real lane boundaries, double yellow /
  broken centre undivided, median-flanking lines divided, per-lane
  direction arrows.
- MCP now **53 tools**: `set_road_type`, `set_lane_config` live +
  headless with permission/schema rules; `list_objects` includes
  roadClass/laneConfig/divided/median/totalWidth/lanes.

### Roadside Infrastructure Pro gap-fill
- Electrical: **Transformer** roadside type (twin pole, crossarm,
  tank + cooling fins + bushings + conservator + meter box) and
  **ServiceDropCable** (catenary drops from pole positions to the
  nearest placed building within 45 m). New library model
  `bd_transformer` (procedural OBJ+MTL, seeded via manifest).
- **Sign templates** (10): DirectionBoard (green, Bangla+English
  lines + arrow), WarningBend/School/Crossing (red triangle),
  SpeedLimit/NoEntry/NoOvertaking (red disc), InfoBusStop/
  Hospital/Parking (blue). Editable text (Bangla font fallback),
  size, pole height; board geometry exports, text stored in DTO
  (Label3D text is not baked into GLB/OBJ).
- **Building Row** tool (row of building models along a road,
  side/spacing/setback/jitter, individually editable placed
  assets) + **Village Cluster** scatter preset.
- **Tools Pro panel**: Paint (drag), Scatter, Path (spline
  points), Array (linear/grid), Erase brush, align-to-surface
  (terrain height) toggle; shortcuts P/B/X. All undoable.
- **Vegetation painting**: TreePaint (species mix/single),
  BushPaint, GrassPaint density areas + VegErase; areas are
  DTO-persisted (`VegAreas[]`, seed-deterministic MultiMesh
  regen) and sector-stream by holder (data never deleted).
- **Workspaces**: Road Studio / Environment Studio /
  Infrastructure Studio tabs filter the item grid + panels
  (same map data, UI organisation only).
- MCP now **51 tools**: `paint_scatter`, `place_building_row`,
  `add_sign_template` live + headless, permission/schema rules
  apply; roadside types now 20.

### Professional Road Marking & Roadside System
- Markings are now a SEPARATE editable data layer per road
  (MarkingEntry list, stable IDs, persisted in .bdmap DTO;
  old maps keep legacy center/edge/lane/arrow settings until
  first pro edit migrates them). Never merged into road mesh;
  marking rebuild does not rebuild road geometry. Undo/redo,
  autosave, GLB/OBJ export include marking geometry.
- 25 marking types: center solid/broken, double yellow/white,
  solid+broken, no-passing hatch, edge/shoulder/emergency lane,
  lane divider, bus lane (red band+symbol), cycle lane (green
  band), give-way triangle, straight/left/right/U-turn/
  straight+turn arrows, bus stop box, parking lines, speed
  breaker, school zone zigzag, railway crossing, zebra, stop
  line. Per-entry color/side/width/dash/offset/start/end/
  interval/opacity/worn/reflective/reverse. Dash phase by
  travelled distance (consistent on curves), banking-following,
  25 mm surface offset anti z-fight, worn/reflective paint
  shader (marking_paint.gdshader).
- Markings Pro panel (left panel button): list, add/delete/
  duplicate/reverse, copy/paste settings, apply marking,
  apply set to ALL roads, BD presets Village/District/
  Regional/National/Urban one-click (markings + roadside;
  National = 4 lanes + double yellow + guardrail/studs/
  lights/km posts). Fully editable after preset.
- Roadside infra: 18 procedural spline systems - W-beam
  guardrail (posts+W profile+reflectors), concrete Jersey
  barrier, steel barrier, cable barrier, delineators,
  reflective road studs, flexible bollards, safety fence,
  crash cushion, street lights (emissive head at Dusk/Morning),
  kilometer posts, bus shelter, bench, dustbin, concrete
  drain + water strip, gutter, drain covers, culvert pipe +
  headwalls. Side/offset/spacing/density/jitter/random
  scale-rotation/start/end per entry; merged geometry (one
  draw call per material, GLB/OBJ exportable), quality
  visibility range + placement caps, sector streaming with road.
- Intersection markings: prefab approaches auto zebra + stop
  line (give-way dashes on roundabout) + turn arrow;
  per-prefab IntersectionMarkings toggle (DTO, default on).
- MCP 48 tools: add_marking, list_markings (read-only),
  set_roadside, apply_bd_preset - live + headless, permission
  rules apply (ReadOnly blocks edits).
- Self-test 143/143 (12 new acceptance checks: entry layer,
  dash spacing on curve, edge boundary, z-fight offset,
  left/right placement, save/load, undo/redo, export contents,
  presets, intersection toggle, 5 km regen 331 ms VM, MCP
  registration). Honest limits: street lights emissive only
  (no per-lamp OmniLight), bus-lane symbol is a diamond (no
  text), OBJ MultiMesh cap unchanged (roadside is merged
  mesh so unaffected), L3 Md PC visual pending (no exe rule).


### Realistic-gap fill: weather/leaf-cards/bridge detail
- Weather & lighting presets (View menu, persisted): Morning /
  Noon (calibrated default) / Afternoon Golden / Overcast /
  Monsoon Rain / Dusk - sun angle/colour/energy, sky colours,
  clouds, haze, fog, ambient, exposure, saturation. Realistic
  view only; Editing/Debug keep neutral Noon light. Map data
  untouched. CLI: --weather=Monsoon (name as in menu).
- Monsoon: GPU rain particles following the camera (amount by
  quality Low 400 / Medium 1200 / High 2500) + wet roads:
  asphalt/concrete shaders and textured PBR surfaces darken and
  roughness drops (puddle-smooth wheel bands).
- Texture quality per level: runtime mipmap bias Low 0.75 /
  Medium 0.25 / High 0 (immediate) + anisotropic 4x/8x/16x
  project setting (full effect next start; Godot import size
  caps are editor-side, not claimed at runtime).
- Occlusion culling enabled (project setting); large placed
  buildings (>=6x3.5x6m) auto-get a box occluder. Frustum +
  visibility-range culling already present.
- Leaf alpha cards: procedural leaf-cluster texture generated in
  code, alpha-scissor crossed cards on canopy shell (per tree
  Low 4 / Medium 10 / High 18), wind-shader compatible (static
  on Low where wind is off) - breaks blob silhouette.
- Bridge structural detail (all wizard types): 4 longitudinal
  I-beams (web + flange), X cross-bracing + cross beams every
  ~8m, bearing blocks on pillar tops, dark expansion joints at
  deck ends + every ~32m, railing post density by quality
  (4m / 3m / 2.2m).
- Reflection: environment reflects sky (already); optional
  ReflectionProbe toggle (View menu, High only, box projection,
  update-once at camera focus, follows when camera moves >45m).
- Benchmark JSON CPU/GPU split: cpu_process_ms, cpu_physics_ms,
  video/texture memory; gpu_frame_ms=0 labelled "not exposed by
  Godot C# API" (never invented).
- Contact shadows per quality: normal bias 0.9/0.6/0.45, depth
  bias 0.06/0.04/0.03, blur 0.8/1.1/1.6 (Low/Medium/High).
- Self-test 131/131 (8 new checks). Honest limits: VM software
  renderer - rain/probe/SSAO look and all FPS numbers are not
  Md PC evidence (L3 pending, no exe per standing rule);
  reflection probe + occlusion gains need his GTX 1050 Ti.

### MCP Professional + Map Validator Pro + Production hardening
- MCP 44 tools: new modify_road, create_bridge (Beam/Causeway/Arch/
  Suspension), create_junction, place_asset, modify_terrain,
  create_water, get_selected_objects, get_map_statistics,
  undo_action, redo_action (live editor history + headless history).
- MCP security: localhost-only bind enforced (non-loopback host
  ignored); AI Permission ReadOnly/Edit(default)/Full toggle in MCP
  Console, persisted - destructive delete/load-replace and
  save/export overwrite need confirm:true in Edit, blocked in
  ReadOnly; schema validation (required/type/range, clear errors);
  file-access restriction (user/map/project folder live; working
  folder/temp/BDMAP_MAP/BDMAP_ALLOWED_ROOTS headless; extension
  check; traversal outside roots rejected); audit log
  user://mcp_audit.log (headless BDMAP_AUDIT_LOG / ./mcp_audit.log);
  env BDMAP_PERMISSION for headless.
- Map Validator Pro (top-bar Validate / Map > Validate Map):
  Error/Warning/Suggestion structured issues - broken + near-miss
  road connections, overlapping near-parallel roads (spatial hash),
  missing assets/materials/textures/export dependencies, invalid
  spline nodes (duplicate/too-close/NaN), bridge connections,
  duplicate names/IDs, sector-boundary outliers, invalid metadata.
  Double-click issue = select object + camera focus. Report export
  .txt/.json. MCP validate_map returns the same structured report
  (live + headless).
- ZIP/path-traversal protection: .bdmap load + asset ZIP import
  reject ../, absolute/drive paths and symlink entries; nothing is
  written outside the asset library (rejected entries logged).
- Crash recovery: session.lock + last-action breadcrumb; unclean
  previous session appends user://crash.log and the recovery dialog
  offers the autosave as crash recovery.
- Update rollback: updater backs up the current install to
  bdmap-backup-previous (+ ROLLBACK.txt) before extracting; Rollback
  button in About + Update dialog (code only, no exe test per rule).
- First-launch tutorial: 5 steps + official logo, don't-show-again
  persisted, Window > Tutorial reopens. About > Licenses page;
  THIRD-PARTY.txt expanded (RoadArchitect MIT attribution kept,
  Godot MIT, starter-model/logo notes).
- Tests: export/import round-trip (counts stable, GLB/OBJ
  non-empty), large-map stress (20km roads + 2000 objects:
  save ~0.3s / load ~0.25s / streaming toggle ~3ms on VM, data
  intact), sector-streaming data-safety assert (object count
  unchanged - streaming is render-only, never deletes map data),
  MCP headless integration (python creates road+bridge+junction+
  terrain+water, validates, exports; editor loads the file).
  Self-test 123/123.
- Honest limits: rollback/installer/Windows behaviour not run on
  Md PC (L3 pending, no exe per standing rule); headless undo
  history is in-process only; validator overlap check is segment
  distance + parallelism, not full mesh intersection.

### Anti-cartoon calibration (ChatGPT-advised)
- Lighting first: ambient 0.48 -> 0.32, sun 1.05 -> 1.28 (real
  sun/shadow separation), ACES exposure 0.92, saturation 0.92,
  contrast 1.02, desaturated haze. SSAO subtler (no black halos).
- Volumetric fog OFF by default even on High; View > Volumetric Fog
  toggle (persisted). SSIL High-only as before.
- Resolution scale Low 75% / Medium 90% / High 100% (3D only, UI
  native). Anisotropic level Low 4x / Medium 8x / High 16x via
  project setting (full effect next start); materials already use
  mipmap+anisotropic filtering.
- Materials: muted terrain palette, concrete no longer near-white;
  asphalt/concrete/terrain get 100m-scale macro variation +
  roughness noise independent of albedo (less tiling read).
- Vegetation: clustered grove distribution with natural gaps
  (noise-field rejection), wider tree scale range, desaturated
  leaf colours, new shrub + rock ground cover along road edges
  (MultiMesh, quality caps 90/260/520 per road).
- Benchmark: `-- --benchmark` prints JSON (avg frame ms, FPS,
  1% low, draw calls, primitives, memory). Perf HUD shows frame ms.
- Before/after screenshots same camera: cartoon-before-1600.png /
  cartoon-after-1600.png. Self-test 115/115.
- Honest limits: VM software renderer (SSAO/SSIL inactive there),
  Md PC visual (L3) pending; shoulder-geometry irregularity skipped
  as risky; aniso change needs restart for full effect.

### Phase 4 Terrain Pro + Asset Pro + official logo
- Terrain Pro: new heightfield Terrain item (configurable size/grid,
  4x4 chunks, click-place, select/move/rotate/scale/delete, layers/
  groups/hidden/locked, duplicate, copy/paste). Sculpt brushes
  Raise/Lower/Smooth/Flatten + Paint (grass/soil/mud/sand/dirt
  weights, vertex-color shader blend) + Hole/Restore cutout cells
  (indices skipped, real holes), radius/strength sliders, brush ring
  on terrain, drag sculpt, one undo snapshot per stroke, Esc cancel.
- Heightmap PNG import/export (grayscale, mid-grey = flat,
  white = +20m, black = -20m). Flatten Along Nearest Road (sample
  road spline height, smooth falloff) and Bridge Embankment (raise
  terrain under bridge road ends, never digs).
- Terrain chunks stream with sector radius + visibility_range.
  Honest note: chunks are the streaming unit; there is no
  decimated-geometry terrain LOD.
- .bdmap: new Terrains[] (heights/paint/holes gzip+base64 arrays);
  old maps without Terrains[] load with zero terrains.
- Asset Manager dialog: missing file/placement scan (magenta
  placeholder box + label for missing placed models), duplicate
  detection (same SHA256, or same name+size), batch import
  (multi-file + recursive folder), batch replace all placements
  (transforms kept), relink missing/moved defs (name/placements
  kept), per-asset dependency list (sidecars/textures), version
  tracking (SHA256 + modified time + size in def; CHANGED on disk
  warning, Record Hashes).
- Configure Pro: LOD1/LOD2 asset + distances (camera-distance swap
  of placed instances), pivot offset XYZ + origin center/base/reset,
  per-surface material slots (texture/tint/reset), collision AABB
  wire-box preview toggle. Asset defs keep category/LOD/pivot/slots
  across library rescans; old maps get safe defaults.
- MCP: add_terrain / sculpt_terrain / paint_terrain tools, live
  bridge + headless .bdmap editing (same encoding as editor);
  terrain works with list/move/delete/flags. 34 tools total.
- Official BD Map Editor logo (supplied by Md): logo.png in project,
  square BD-emblem icon.png as app icon, splash.png boot splash,
  About dialog image, small logo in top bar + Content Browser header.
- Self-test 114/114 (14 new Phase 4 checks). Also fixed flipped
  triangle winding on terrain + bezier patch (normals were flipped,
  surfaces rendered near-black).

### Realistic graphics + AI/MCP console
- Viewport modes: Realistic (default, F5 - no grid/node spheres/
  trigger boxes, natural light), Editing (F6 - grid + markers +
  gizmo), Debug (F7 - sector boundaries, collision preview, perf
  diagnostics overlay; F8 wireframe). View menu entries; mode
  persisted in Settings. Gizmo/selection work in every mode.
- Terrain: multi-layer procedural shader (grass/dry/soil/mud/dirt
  noise blend, 8-15% variation, roughness .85-.95, noise bump) -
  neon green gone. Road-edge dirt transition strip, grass/weed
  tuft scatter near roads (MultiMesh, quality-capped).
- Vegetation: sphere trees replaced by procedural BD species -
  rain tree, banyan, mango (tapered trunk + branches + irregular
  flattened leaf clusters), palm + coconut (bent fronds, nuts);
  leaf-detail wind shader, random rotation/scale/colour, far LOD
  crossed billboards, density control (View menu, persisted).
- Road/bridge PBR: procedural asphalt (grain, cracks, repair
  patches, tyre darkening, edge dirt, bump, roughness variation),
  weathered concrete (joints, rain streaks, algae, grime, darker
  underside) for bridges/sidewalks, worn road markings. Material
  library presets (albedo/normal/rough/AO/metallic slots, tiling,
  tint); custom textures auto-load _normal/_rough/_ao sidecars.
- Water: depth-based shallow/deep colour, fresnel, animated
  two-layer normals, shoreline foam from depth edge, flow
  direction + speed, depth fog, wave intensity - cyan gone,
  natural murky BD pond/river/lake/sea colours.
- Lighting/sky: custom sky shader (gradient, sun disc, fbm
  clouds, humid horizon haze), natural sun, soft shadows, SSAO,
  SSIL + volumetric fog on High, ACES tonemap, distance haze,
  sky ambient/reflections, subtle grading, very low glow.
  Quality: Low = MSAA off/SSAO+SSIL off/shadow off/no wind/cheap
  water (low-end safe), Medium = SSAO + MSAA2, High = SSAO strong
  + SSIL + volumetric + MSAA4; vegetation LOD/wind per quality.
- New default BD props (library 47 -> 54, manifest seeded):
  concrete building, brick house, tin-shed house, market stall,
  electric pole, boundary wall, drainage ditch. Roadside options:
  drainage ditch along road, electric poles + sagging catenary
  wires along road (View menu toggles, persisted; per-road flags
  NoDrainage/NoPoles). Demo scene uses the new props + species
  trees (bd_tree starter kept in library).
- AI / MCP Console (Window > AI / MCP Console): auto-opens when
  an AI client connects to the MCP bridge; live log with time,
  connect/disconnect, every tool call + args summary, OK/ERROR
  and duration; Clean button clears, Pause + Autoscroll toggles,
  Copy Log button, connected-client count/status.
- Perf: MultiMesh vegetation/grass/poles with frustum AABBs,
  LOD by quality, shared materials, draw calls in status/HUD,
  quality switch does not regenerate meshes (except explicit
  Quality menu rebuild for vegetation caps), streaming unchanged
  and data-safe.

### Phase 3 road-pro
- Lane system: per-road lane count (0 = auto from width, manual 1-8),
  lane width 2.5-4m, shoulder width per side, "Width from lanes"
  toggle (width = lanes x laneWidth + 2 x shoulder), lane divider
  markings follow lane count, optional direction arrows per lane
  (left-hand traffic: left lanes opposite). Road Pro panel in Road
  mode (left panel button), Apply to one / ALL roads, undoable.
- Banking/superelevation: per-road bank angle -15..15 deg plus
  auto-bank from curvature with smooth transition along the spline;
  road ribbon, markings, terrain/sidewalk, railings, dividers,
  bridge parts, vegetation and roadside objects all follow the tilt.
- Intersection auto-connect: clicking a road node near another
  road's spline (not just its nodes) snaps onto it and inserts a
  junction node splitting that road; Alt+click a road segment in
  Road mode = T-junction helper (junction node + new branch road);
  flat seam patch disc at connected nodes so junctions have no gaps.
- Elevation: Smooth Node Heights button, lanes/bank/max-grade shown
  in road info + Road Pro panel, validation warns max grade > 12%
  and lane-width problems.
- Road cut/merge: Split at Selected Node, Merge with Nearest Road,
  Delete Selected Segment (all undoable, settings/flags preserved).
- Collision mesh: orange preview toggle, export collision-only
  GLB/OBJ (road + terrain + prefab + patch simplified ribbons named
  *_collision, NoCollision-flagged roads excluded); included as
  map_collision.glb/.obj in Unity/Unreal/Godot packs and in the
  Export dialog (*.collision.glb / *.collision.obj).
- Automatic UV contract verified + documented in code: u 0..1
  across the carriageway (repeat = width/8 x TexScale), v = spline
  distance / 10m; markings UV v follows distance too.
- MCP: set_road_lanes, set_road_bank, split_road, merge_roads -
  live editor + headless .bdmap; road info now reports lanes,
  laneWidth, bank, autoBank, maxGradePercent.
- DTO: LaneCount/LaneWidth/ShoulderWidth/WidthFromLanes/
  LaneArrowsPerLane/BankAngleDeg/AutoBank with old-map defaults.

### Phase 1+2 pro features
Phase 1 - multi-select / hierarchy / group / align / clipboard:
- Multi-select: Shift+click toggles placed models, signs, triggers,
  water, boxes, prefabs, patches and crossings in/out of the selection;
  rubber-band box select by dragging empty ground in the Select tool
  (screen-rect overlay, everything whose screen position is inside is
  selected, Shift adds); status bar shows the selection count; every
  selected item gets a teal marker ring; Esc clears. Single-select
  behaviour is unchanged otherwise.
- Multi-move: drag the selection on the ground or with the RGB gizmo at
  the selection centroid - all items move by the same delta, one undo
  step. Multi delete (Del) and multi duplicate (Ctrl+D, +5m offset,
  clones become the new selection).
- Hierarchy panel (Window > Hierarchy, quick-tools "Hierar" button):
  grouped list Roads / Prefabs / Patches / Models / Signs / Triggers /
  Water / Crossings / Boxes with names, search filter, click = select,
  Shift+click = multi, double-click = focus camera, per-row Eye
  (hide/show), Lock and layer dropdown, plus layer visibility toggles
  (Default / Roads / Buildings / Vegetation / Props / Custom1 /
  Custom2) and align/distribute/group buttons. Panel refresh is
  batched (dirty flag, rebuilt once per frame at most, only while open).
- Hidden items are invisible in the viewport (sector streaming respects
  hidden + layer-hidden, even for the selected item); locked items are
  skipped by picking and cannot be moved. Hidden / Locked / Layer /
  GroupId persist in every relevant DTO (objects, roads, crossings,
  patches, prefabs, placed assets, triggers, signs, waters); old
  .bdmap files load visible / unlocked / Default layer / no group.
- Group / Ungroup: Ctrl+G groups the selection (group id persisted),
  Ctrl+Shift+G ungroups; clicking any member selects and drags the
  whole group; delete/duplicate act on the group (duplicate gets a new
  group id).
- Align Left / Center X / Right / Top / Center Z / Bottom and
  Distribute Horizontal / Vertical (equal spacing, ends fixed) for
  multi-selection - Selection menu, hierarchy panel and multi-object
  properties panel. All undoable.
- Multi-object properties: with 2+ items selected the right panel shows
  the count and kinds plus Delete / Duplicate / Hide / Show / Lock /
  Unlock / Group / Ungroup / Copy / Paste, a layer dropdown + Apply,
  and align/distribute buttons.
- Clipboard across maps: Ctrl+C writes the selected items (any kind,
  with asset defs) to user://clipboard.json; Ctrl+V pastes them back
  with a +5m offset per paste - works after loading another map or
  restarting the editor. Group ids remap to a fresh group on paste.
Phase 2 - camera:
- Orthographic toggle: View menu + O key (projection switch, ortho size
  matched to the perspective framing at the current distance).
- Top / Front / Side / Bottom views: View menu + Alt+1/2/3/4. Camera
  bookmarks (Ctrl+1/2/3 save, 1/2/3 recall) are unchanged.
- Focus selected: F frames the selection (multi = centroid + spread),
  keeping the current camera angle.
- Camera speed slider in Settings (0.1x-5x, persisted); Shift = fast
  x3 and Alt = slow x0.3 while a fly key (WASD/QE) is held, so
  Alt+number views and Shift+click multi-select are unaffected.
- World-origin RGB axes indicator at 0,0,0 (X red / Y green / Z blue,
  labelled), View menu toggle, default on, persisted, never exported.
- MCP: list_objects now includes layer / hidden / locked / group (and
  boxes); new tools set_object_flags (kind + index + hidden/locked/
  layer/group, also headless on .bdmap) and select_objects (live
  multi-select by kind+index list) in the bridge and mcp/bdmap_mcp.py
  (27 tools).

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
