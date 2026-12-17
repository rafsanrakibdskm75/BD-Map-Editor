# BD Map Editor v2.18.0 — C# Foundation (Part 1 + Part 2)

Godot 4.4 .NET (C#) + Visual Studio 2022. Best-result stack decision 2026-12-11.
GDScript Part 1 kept as backup in `../BDMapEditor-Part1/` (0 loss).

## Setup on Md's PC (i5-4440 + GTX 1050 Ti + 12GB RAM)
1. Install **.NET 8 SDK** (dotnet.microsoft.com/download/dotnet/8.0)
2. Install **Godot 4.4 .NET** edition (godotengine.org/download — choose ".NET" version, NOT standard)
3. Optional: Visual Studio 2022 for C# coding (open `BDMapEditor.csproj`)
4. Godot → Import → `project.godot` → F5

## Part 1 (converted to C#)
ETS2-style shell, item types, library/properties/status panels, grid viewport,
orbit/pan/zoom/fly camera, click select, move/rotate/scale + snap,
undo/redo snapshot, duplicate/delete, save/load `.bdmap` JSON + `.bak`.

## Part 2 (Road tool) — NEW
- Item type = **Road** → click ground adds nodes, spline curve auto
- Drag red nodes to edit curve live (green = first node)
- Presets: Village 4m / Rural 5m / Local 6m / District 7m / Regional 7.5m / National 14m / Divided 21m
- Road mesh with edge lines + yellow center line, length/node count display
- New Road / Finish Road (Enter) / Delete Last Node
- Roads save/load in `.bdmap`, undo/redo covers roads too

## Test checklist
- [ ] Opens, curved demo road visible with markings
- [ ] Item type Road → click 3-4 points → new curved road
- [ ] Drag a red node → curve changes
- [ ] Change preset → road width changes
- [ ] Enter finish, + New Road, draw second road
- [ ] Save, close, Load → roads + objects back
- [ ] Ctrl+Z removes last node/road change

## Next
Part 3: road sides — terrain ribbon L/R, sidewalk, vegetation rows, railing/repeated models.

## Part 3 (Road sides) — NEW
Terrain ribbon left/right (size + Plain/Hill/Down/Embankment profile), sidewalk,
procedural tree scatter (density %), railing posts + rail both sides.
Left panel "ROAD SIDES" controls + Apply to Road. Saved in .bdmap, undo covers it.
Future (NOT now, design will change): Spawn & Job Mission Editor module.

## Part 4 (Bezier Patch) — NEW
Item type = Bezier Patch: click ground places patch, 3x3 yellow control points,
drag point up/down = height, blue center drag = move. Size X/Z, rotation,
material (Grass/Soil/Concrete/Sand), vegetation %, reset heights.
Saved in .bdmap, undo covers patches.

## Part 5 (Prefab junctions + Shaders) — NEW
Item type = Prefab: Cross / T / Y / Roundabout, click place, drag blue center,
arm length / road width / rotation controls, red connection nodes, green lane arrows.
Road mode: click near red prefab node snaps + connects road.
Shaders (shaders/): noise_surface.gdshader (procedural asphalt/grass/concrete/
soil/sand, world-space noise) + vegetation_wind.gdshader (canopy wind sway).
Saved in .bdmap, undo covers prefabs.

## Part 6 (Bridge preset) — NEW
Select/draw road → right panel BRIDGE: height + Apply Bridge.
Node heights ramp up/down, side terrain = 0, vegetation off, railing on,
concrete deck girders + pillars under raised sections. Remove Bridge flattens.
Demo bridge crosses the demo road. Saved in .bdmap, undo covers it.

## Part 7 (Import all formats + Configure + Library) — NEW
Top "Assets" button opens Asset Library.
- GLB/glTF: direct. OBJ+MTL+texture: built-in parser. ZIP: extract + find model.
- FBX/DAE/3DS/STL/PLY: auto-convert if assimp.exe or FBX2glTF is in tools/ or PATH
  (download Assimp release, put assimp.exe in project tools/ folder).
- BLEND: auto-convert if Blender is in PATH. PMD: convert in Blender first.
- Configure: category + scale per asset. Place in Map, drag move, R rotate, Del delete.
- Imported files copied to assets_imported/ (demo_house.obj included as test).
- Library + placed assets saved in .bdmap, undo covers placement.

## Part 8 (Sector + Validation + Export + Windows) — FINAL
- Sector readout top-right (200m cell, coords, item counts).
- Check button: validation report (unconnected road ends, prefab without road,
  bridge height, missing asset files...).
- Export button: GLB (Blender/Unity/Unreal-ready, markers stripped) or map JSON.
- Autosave every 60s to user://autosave.bdmap (0-loss safety).
- Windows .exe: export_presets.cfg ready. In Godot: Editor > Manage Export
  Templates > Download (one time) > Project > Export > Windows Desktop >
  Export Project -> BDMapEditor.exe (standalone, no Godot needed to run).
  NOTE: .exe build must run on your PC after template download.

## Update: Configure window - connection points + stats + suggestions
Select asset in library: vertices, faces (triangles), surfaces, size shown.
Entry point (green) + Exit point (red) local X/Y/Z, Auto Suggest Points
(front/back from bounds), Swap Entry/Exit. Markers show on placed models,
saved in .bdmap, stripped from GLB export. Suggestions: face count/LOD,
materials, scale, pivot, category guess, missing connection points.

## Update v1.2: 3D model preview in configure window
Model shows in preview (drag to rotate). "Add Entry Point (green)" /
"Add Exit Point (red)" then click directly on the model - raycast sets
the point there, marker shows in preview + on placed models.

## Update v1.3: Multiple connection points
Road/bridge/T/cross/roundabout models: add unlimited Entry (green) and
Exit (red) points by clicking the preview model repeatedly (mode stays on,
"Done Points" to stop). Points list with Delete/Clear. Auto Suggest:
T model = 3 points, cross/roundabout = 4, road/bridge = 2 (by name).
All points saved in .bdmap, markers on placed models.

## Update v1.4: Roadside objects on spline
Left panel "Side Objects (spline)..." -> panel: choose library model or
Import Side Object (all formats, auto category Roadside), spacing, offset
from road edge, Both/Left/Right, scale, rotation offset, face-road auto
rotate, random variation. Apply to Road: instances repeat along the spline
curve and follow node drags. Works on bridge too (lamp posts). Saved/undo.

## Update v1.5: Video feature gaps filled
Terrain material (Grass/Soil/Concrete/Sand) in Road Sides; road node snaps
to other road nodes + placed model connection points; Copy/Paste/Set Default
road properties; Sign item (place board, edit text, drag/R/Del, saved);
Prefab semaphores checkbox (traffic lights at arm ends).

## Update v1.6: Remaining video features
Prefab per-node terrain (node index + size), Bezier Patch tessellation +
noise power, Road Flags panel (NoCollision/NoAI/Secret/LeftHand/ShowOnMap/
Tunnel + view distance, in Side Objects panel), Trigger item (area box,
name/type/size, drag/R/Del). All saved in .bdmap.

## Debug v1.7
Self-test added: run with `-- --self-test` (21 checks: load, OBJ stats,
points, spline, snapshot roundtrip, undo, validation, GLB export).
Fixed sector size inconsistency (500->200m), hardened OBJ parser against
malformed lines and save-file vector guards.

## Update v1.8: Shift road controls
Road mode: Shift+Click ground = add node with 15-degree angle snap
(straight road) keeping last node height. Shift+Click node = insert new
node after it. Shift+Drag node = height up/down (raised/bridge node).
