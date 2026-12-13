# .bdmap Data Structure (Format v1)

`.bdmap` = packed container (ZIP-based), ek file-e puro map + assets.

```
map.bdmap
├── manifest.json     <- format info + checksum
├── map.json          <- shob map data
└── assets/           <- import kora model file gula
    ├── house.glb
    ├── shop.obj
    └── shop.mtl
```

## 1. manifest.json

| Field | Type | Mane |
|---|---|---|
| `format` | string | Shobshomoy `"bdmap"` |
| `formatVersion` | int | Format version, ekhon `1` |
| `editor` | string | `"BD Map Editor"` |
| `editorVersion` | string | Je version diye save hoise, jemon `"2.2.0"` |
| `createdUtc` | string | Save-er date/time (UTC) |
| `mapSha256` | string | `map.json`-er SHA-256 checksum (corruption check) |
| `roads` / `prefabs` / `placedAssets` | int | Item count (quick info) |
| `assets` | string[] | Pack-e thaka asset file-er naam |

## 2. map.json

Coordinate system: **meter**, Y = up. Vector = `[x, y, z]` float array.
Rotation degree-te.

```jsonc
{
  "Version": 2,              // map data version
  "Name": "BD Map",
  "Objects":      [ ... ],   // simple box object
  "Roads":        [ ... ],   // road item
  "Patches":      [ ... ],   // bezier patch
  "Prefabs":      [ ... ],   // junction prefab
  "AssetDefs":    [ ... ],   // import kora model-er definition
  "PlacedAssets": [ ... ],   // map-e bosano model instance
  "Signs":        [ ... ],   // sign board
  "Triggers":     [ ... ]    // trigger area
}
```

### Objects[]
`Name, ItemType, Pos[3], Rot[3], Scale[3], BoxSize[3], Color[3] (RGB 0-1)`

### Roads[]
| Field | Type | Mane |
|---|---|---|
| `Name` | string | Road-er naam |
| `Width` | float | Road width (m) |
| `Nodes` | float[3][] | Spline node position list |
| `TerrainSize` | float | Pasher terrain width (m) |
| `TerrainProfile` | string | Plain / Hill / Down / Embankment |
| `TerrainMaterial` | string | Grass / Soil / Concrete / Sand |
| `SidewalkWidth` | float | Footpath width (m) |
| `VegetationDensity` | float | Gach % (0-100) |
| `Railing` | bool | Railing on/off |
| `SideObjectName` | string | Roadside spline model-er naam |
| `SideSpacing/SideOffset/SideScale/SideRotation` | float | Side object setting |
| `SideMode` | string | Both / Left / Right |
| `SideFaceRoad/SideJitter` | bool | Face-road / random variation |
| `Flags` | string | Comma list: NoCollision,NoAI,Secret,LeftHand,ShowOnMap,Tunnel |
| `ViewDistance` | float | Dekha jawar distance (m) |
| `Bridge` / `BridgeHeight` | bool / float | Bridge mode + height |

### Patches[] (Bezier Patch)
`Name, Center[3], SizeX, SizeZ, RotationY, Heights[9] (3x3 control point),
MaterialName, Tessellation, NoisePower, VegetationDensity`

### Prefabs[] (Junction)
`Name, Type (Cross/T/Y/Roundabout), Center[3], RotationY, ArmLength,
RoadWidth, Semaphores (bool), NodeTerrainSize[4] (proti arm-er terrain)`

### AssetDefs[] (Model definition)
`Name, Category, RelPath (assets/ folder-er file naam), Format, Scale,
Entry[3], Exit[3], Points[]`
- `Points[]`: `Name, Kind ("entry"=green / "exit"=red), Pos[3]` — connection point

### PlacedAssets[]
`DefName (kon model), Pos[3], RotY, Scale`

### Signs[]
`Pos[3], RotY, Text`

### Triggers[]
`Name, Type (Area/City/Checkpoint/Garage/FuelStation), Pos[3], Size[3], RotY`

## 3. assets/ (texture ekhanei)
Texture-er alada folder nai - model-er pashei `assets/` folder-e thake:

```
assets/
├── house.glb          <- texture GLB-r vitore embedded
├── shop.obj
├── shop.mtl           <- map_Kd diye texture-er naam bole
├── shop_wall.png      <- texture file
└── shop_roof.jpg
```

- **GLB**: texture model file-er vitorei embedded, alada file nai.
- **OBJ**: `.mtl` file-e `map_Kd texture.png` line thake; texture
  PNG/JPG/TGA/BMP `assets/`-e model-er pashe packed hoy.
- **glTF**: `.bin` + texture file gula `assets/`-e pashe thake.
- **FBX/BLEND**: import-er somoy GLB-te convert hoy, texture embedded.
- Road/terrain/grass texture file na - shader diye procedural,
  tai .bdmap-e nai; `map.json`-e shudhu material-er naam thake
  (Grass/Soil/Concrete/Sand).
- Load-er somoy `assets/`-er shob file library-te extract hoy,
  tai onno PC-teo texture shoho map khule.

## Rules
- Load-e checksum verify hoy; mismatch = corrupted file error.
- `formatVersion` editor-er cheye boro hole load hobe na (update lagbe).
- Purano plain-JSON `.bdmap` (pack chara) ekhono load hoy.
- Sector pack export-e proti sector file-o ei `map.json` structure-ei thake.

## Texture fields (v2.14)
Roads/Patches/Prefabs/Signs/AssetDefs/PlacedAssets may carry
`CustomTexture`/`TexturePath` (relative path like
`textures_user/my.png`), `Tint` (`#rrggbb`) and `TexScale` (UV repeat).
Roads also carry `TerrainTexture`/`TerrainTint`/`TerrainTexScale`.
Custom images are packed under `assets/textures_user/` in the .bdmap and
extracted back into the library on load. Empty/absent = default texture.
