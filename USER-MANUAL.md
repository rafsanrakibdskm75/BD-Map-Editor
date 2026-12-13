# BD Map Editor - User Manual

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
- Top bar **Update** button: dialog-e result dekhabe (latest acho / update
  ache / GitHub-e Release nai / network problem).
- Update kaj korte GitHub repo-te Release publish thakte hobe (tag vX.Y.Z +
  Windows zip attach). Release thakle Download & Install click-ei auto
  update + restart.
