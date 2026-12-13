using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// v2.14.0: texture changeable everywhere. One contextual TEXTURE panel whose
// target switches by selection/mode: placed model, library model default,
// road surface, road terrain, bezier patch, prefab surface, sign face.
// Custom images are copied into <library>/textures_user/, referenced by
// relative path in the DTO, and packed into .bdmap (MapFile recursive pack).
public partial class Main
{
    enum TexKind { Placed, Def, Road, Terrain, Patch, Prefab, Sign }

    class TexTarget
    {
        public TexKind Kind;
        public object Ref;
        public string Label = "";
        public string Key => Kind + ":" + Label;
    }

    Panel _texPanel;
    OptionButton _texTargetOpt, _texPresetOpt;
    Label _texCurrent, _texScaleVal, _texPresetLabel;
    TextureRect _texPreview;
    ColorPickerButton _texTintBtn;
    HSlider _texScaleSlider;
    FileDialog _texDialog;
    List<TexTarget> _texTargets = new();
    string _texContextKey = "", _texClosedKey = "";
    bool _texRefreshing;
    string _texUndoSnap;
    double _texLastRebuildMs;
    readonly Dictionary<string, Texture2D> _userTexCache = new();

    // ---------------------------------------------------------- storage
    string TexturesUserDir()
    {
        var dir = Path.Combine(AssetsDir(), "textures_user");
        Directory.CreateDirectory(dir);
        return dir;
    }

    // Copy an image into the library; returns relative path textures_user/<name>
    string ImportUserTexture(string srcPath)
    {
        var dir = TexturesUserDir();
        string name = Path.GetFileName(srcPath);
        string dest = Path.Combine(dir, name);
        if (File.Exists(dest) &&
            Path.GetFullPath(dest) != Path.GetFullPath(srcPath) &&
            !File.ReadAllBytes(dest).SequenceEqual(File.ReadAllBytes(srcPath)))
        {
            string hash = Sha256Hex(File.ReadAllBytes(srcPath))[..8];
            name = Path.GetFileNameWithoutExtension(name) + "_" + hash +
                   Path.GetExtension(name);
            dest = Path.Combine(dir, name);
        }
        if (Path.GetFullPath(dest) != Path.GetFullPath(srcPath))
            File.Copy(srcPath, dest, true);
        _userTexCache.Remove("textures_user/" + name);
        return "textures_user/" + name;
    }

    Texture2D LoadUserTexture(string relPath)
    {
        if (string.IsNullOrEmpty(relPath)) return null;
        if (_userTexCache.TryGetValue(relPath, out var cached)) return cached;
        string full = Path.Combine(AssetsDir(), relPath.Replace('/', Path.DirectorySeparatorChar));
        Texture2D tex = null;
        if (File.Exists(full))
        {
            var img = Image.LoadFromFile(full);
            if (img != null)
            {
                if (!img.HasMipmaps()) img.GenerateMipmaps();
                tex = ImageTexture.CreateFromImage(img);
            }
        }
        _userTexCache[relPath] = tex;
        return tex;
    }

    static Color ParseTint(string hex, Color fallback)
    {
        if (string.IsNullOrEmpty(hex)) return fallback;
        string h = hex.StartsWith("#") ? hex : "#" + hex;
        return Color.HtmlIsValid(h) ? Color.FromHtml(h) : fallback;
    }

    static string TintHex(Color c) => "#" + c.ToHtml(false);

    // ---------------------------------------------------------- model apply
    // Apply texture/tint/UV-scale to every mesh surface of a model node.
    // Materials are duplicated per surface; shared library materials untouched.
    void ApplyModelTexture(Node3D node, string texPath, string tintHex, float scale)
    {
        if (node == null) return;
        var tex = LoadUserTexture(texPath);
        bool hasTint = !string.IsNullOrEmpty(tintHex);
        var tint = ParseTint(tintHex, Colors.White);
        float s = scale > 0 ? scale : 1f;
        void Walk(Node n)
        {
            string nm = n.Name.ToString();
            if (nm.StartsWith("EntryPoint") || nm.StartsWith("ExitPoint")) return;
            if (n is MeshInstance3D mi && mi.Mesh != null)
            {
                for (int si = 0; si < mi.Mesh.GetSurfaceCount(); si++)
                {
                    var src = mi.GetSurfaceOverrideMaterial(si) ?? mi.MaterialOverride
                              ?? mi.Mesh.SurfaceGetMaterial(si);
                    var dup = src is StandardMaterial3D sm
                        ? (StandardMaterial3D)sm.Duplicate()
                        : new StandardMaterial3D { Roughness = 0.9f };
                    if (tex != null) dup.AlbedoTexture = tex;
                    if (hasTint) dup.AlbedoColor = tint;
                    else if (tex != null) dup.AlbedoColor = Colors.White;
                    dup.Uv1Scale = new Vector3(s, s, 1f);
                    dup.TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic;
                    mi.SetSurfaceOverrideMaterial(si, dup);
                }
                mi.MaterialOverride = null; // surface overrides must win
            }
            foreach (var child in n.GetChildren()) Walk(child);
        }
        Walk(node);
    }

    // Effective fields for a placed asset: own override wins field-by-field,
    // otherwise the library default (def) applies.
    (string Path, string Tint, float Scale) EffectivePlacedTex(PlacedAsset placed)
    {
        var def = _assetDefs.FirstOrDefault(d => d.Name == placed.DefName);
        return (
            !string.IsNullOrEmpty(placed.TexturePath) ? placed.TexturePath : def?.TexturePath ?? "",
            !string.IsNullOrEmpty(placed.TintHex) ? placed.TintHex : def?.TintHex ?? "",
            placed.TexScale > 0 ? placed.TexScale : def?.TexScale ?? 1f);
    }

    bool PlacedHasOwnTex(PlacedAsset p) =>
        !string.IsNullOrEmpty(p.TexturePath) || !string.IsNullOrEmpty(p.TintHex) || p.TexScale > 0;

    // Reload a placed model node fresh (def texture applied by LoadAssetNode),
    // then re-apply its own override. Used on reset / def change.
    void RebuildPlacedNode(PlacedAsset placed)
    {
        var def = _assetDefs.FirstOrDefault(d => d.Name == placed.DefName);
        if (def == null) return;
        var node = LoadAssetNode(def);
        if (node == null) return;
        node.Position = placed.Pos;
        node.RotationDegrees = new Vector3(0, placed.RotY, 0);
        node.Scale = Vector3.One * placed.Scale;
        AddConnectionMarkers(node, def);
        _assetsRoot.AddChild(node);
        placed.Node?.QueueFree();
        placed.Node = node;
        if (PlacedHasOwnTex(placed))
        {
            var eff = EffectivePlacedTex(placed);
            ApplyModelTexture(node, eff.Path, eff.Tint, eff.Scale);
        }
    }

    void ApplyDefTexture(AssetDef def)
    {
        foreach (var placed in _placedAssets.Where(p => p.DefName == def.Name).ToList())
            RebuildPlacedNode(placed);
        if (_assetPanel != null && _assetPanel.Visible && SelectedDef() == def)
            ShowModelPreview(def);
    }

    // ---------------------------------------------------------- target fields
    (string Path, string Tint, float Scale) GetTexFields(TexTarget t) => t.Kind switch
    {
        TexKind.Placed => (((PlacedAsset)t.Ref).TexturePath, ((PlacedAsset)t.Ref).TintHex, ((PlacedAsset)t.Ref).TexScale),
        TexKind.Def => (((AssetDef)t.Ref).TexturePath, ((AssetDef)t.Ref).TintHex, ((AssetDef)t.Ref).TexScale),
        TexKind.Road => (((RoadData)t.Ref).CustomTexture, ((RoadData)t.Ref).TintHex, ((RoadData)t.Ref).TexScale),
        TexKind.Terrain => (((RoadData)t.Ref).TerrainTexture, ((RoadData)t.Ref).TerrainTintHex, ((RoadData)t.Ref).TerrainTexScale),
        TexKind.Patch => (((PatchData)t.Ref).CustomTexture, ((PatchData)t.Ref).TintHex, ((PatchData)t.Ref).TexScale),
        TexKind.Prefab => (((PrefabData)t.Ref).CustomTexture, ((PrefabData)t.Ref).TintHex, ((PrefabData)t.Ref).TexScale),
        TexKind.Sign => (((SignData)t.Ref).TexturePath, ((SignData)t.Ref).TintHex, ((SignData)t.Ref).TexScale),
        _ => ("", "", 1f)
    };

    void SetTexPath(TexTarget t, string path)
    {
        switch (t.Kind)
        {
            case TexKind.Placed: ((PlacedAsset)t.Ref).TexturePath = path; break;
            case TexKind.Def: ((AssetDef)t.Ref).TexturePath = path; break;
            case TexKind.Road: ((RoadData)t.Ref).CustomTexture = path; break;
            case TexKind.Terrain: ((RoadData)t.Ref).TerrainTexture = path; break;
            case TexKind.Patch: ((PatchData)t.Ref).CustomTexture = path; break;
            case TexKind.Prefab: ((PrefabData)t.Ref).CustomTexture = path; break;
            case TexKind.Sign: ((SignData)t.Ref).TexturePath = path; break;
        }
    }

    void SetTexTint(TexTarget t, string hex)
    {
        switch (t.Kind)
        {
            case TexKind.Placed: ((PlacedAsset)t.Ref).TintHex = hex; break;
            case TexKind.Def: ((AssetDef)t.Ref).TintHex = hex; break;
            case TexKind.Road: ((RoadData)t.Ref).TintHex = hex; break;
            case TexKind.Terrain: ((RoadData)t.Ref).TerrainTintHex = hex; break;
            case TexKind.Patch: ((PatchData)t.Ref).TintHex = hex; break;
            case TexKind.Prefab: ((PrefabData)t.Ref).TintHex = hex; break;
            case TexKind.Sign: ((SignData)t.Ref).TintHex = hex; break;
        }
    }

    void SetTexScale(TexTarget t, float scale)
    {
        switch (t.Kind)
        {
            case TexKind.Placed: ((PlacedAsset)t.Ref).TexScale = scale; break;
            case TexKind.Def: ((AssetDef)t.Ref).TexScale = scale; break;
            case TexKind.Road: ((RoadData)t.Ref).TexScale = scale; break;
            case TexKind.Terrain: ((RoadData)t.Ref).TerrainTexScale = scale; break;
            case TexKind.Patch: ((PatchData)t.Ref).TexScale = scale; break;
            case TexKind.Prefab: ((PrefabData)t.Ref).TexScale = scale; break;
            case TexKind.Sign: ((SignData)t.Ref).TexScale = scale; break;
        }
    }

    // rebuildNode=true after texture change/reset (original materials restored);
    // tint/scale live-apply in place where possible.
    void ApplyTexTarget(TexTarget t, bool rebuildNode, bool throttle = false)
    {
        if (throttle)
        {
            double now = Time.GetTicksMsec();
            if (now - _texLastRebuildMs < 150) return;
            _texLastRebuildMs = now;
        }
        switch (t.Kind)
        {
            case TexKind.Placed:
            {
                var placed = (PlacedAsset)t.Ref;
                if (rebuildNode) RebuildPlacedNode(placed);
                else
                {
                    var eff = EffectivePlacedTex(placed);
                    ApplyModelTexture(placed.Node, eff.Path, eff.Tint, eff.Scale);
                }
                break;
            }
            case TexKind.Def:
                ApplyDefTexture((AssetDef)t.Ref);
                break;
            case TexKind.Road:
            case TexKind.Terrain:
                RebuildRoads();
                break;
            case TexKind.Patch:
                RebuildPatches();
                break;
            case TexKind.Prefab:
                RebuildPrefabs();
                break;
            case TexKind.Sign:
                RebuildSign((SignData)t.Ref);
                break;
        }
    }

    List<TexTarget> CurrentTexTargets()
    {
        var list = new List<TexTarget>();
        if (_browserPanel != null && _browserPanel.Visible) return list;
        if (_assetPanel != null && _assetPanel.Visible && SelectedDef() is { } def)
        {
            list.Add(new TexTarget { Kind = TexKind.Def, Ref = def, Label = $"Model default: {def.Name}" });
            return list;
        }
        if (_selectedAsset != null)
        {
            list.Add(new TexTarget { Kind = TexKind.Placed, Ref = _selectedAsset, Label = $"Model: {_selectedAsset.DefName}" });
            var d = _assetDefs.FirstOrDefault(x => x.Name == _selectedAsset.DefName);
            if (d != null)
                list.Add(new TexTarget { Kind = TexKind.Def, Ref = d, Label = $"Model default: {d.Name}" });
            return list;
        }
        if (_selectedSign != null)
        {
            list.Add(new TexTarget { Kind = TexKind.Sign, Ref = _selectedSign, Label = "Sign face" });
            return list;
        }
        switch (_itemType)
        {
            case "Road":
            case "Terrain":
                if (_currentRoad != null)
                {
                    list.Add(new TexTarget { Kind = TexKind.Road, Ref = _currentRoad, Label = $"Road surface: {_currentRoad.Name}" });
                    list.Add(new TexTarget { Kind = TexKind.Terrain, Ref = _currentRoad, Label = $"Road terrain: {_currentRoad.Name}" });
                }
                break;
            case "Bezier Patch":
                if (_currentPatch != null)
                    list.Add(new TexTarget { Kind = TexKind.Patch, Ref = _currentPatch, Label = $"Patch: {_currentPatch.Name}" });
                break;
            case "Prefab":
                if (_currentPrefab != null)
                    list.Add(new TexTarget { Kind = TexKind.Prefab, Ref = _currentPrefab, Label = $"Prefab surface: {_currentPrefab.Name}" });
                break;
        }
        return list;
    }

    TexTarget CurrentTexTarget() =>
        _texTargets.Count == 0 ? null
        : _texTargets[Math.Clamp((int)_texTargetOpt.Selected, 0, _texTargets.Count - 1)];

    // ---------------------------------------------------------- UI
    void BuildTextureUi(Control root)
    {
        _texPanel = MakePanel(new Rect2(1000, 84, 320, 512));
        _texPanel.Visible = false;
        root.AddChild(_texPanel);
        MakeLabel("TEXTURE", new Vector2(16, 12), _texPanel, 16);
        MakeButton("X", new Vector2(282, 8), _texPanel, () =>
        {
            _texClosedKey = _texContextKey;
            _texPanel.Visible = false;
        });
        _texTargetOpt = new OptionButton { Position = new Vector2(16, 44), Size = new Vector2(288, 30) };
        _texPanel.AddChild(_texTargetOpt);
        _texTargetOpt.ItemSelected += _ => RefreshTexControls();

        _texCurrent = MakeLabel("", new Vector2(16, 84), _texPanel, 13);
        _texCurrent.Size = new Vector2(288, 44);
        _texCurrent.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _texPreview = new TextureRect
        {
            Position = new Vector2(16, 132), Size = new Vector2(288, 150),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered
        };
        _texPanel.AddChild(_texPreview);

        MakeButton("Change Texture...", new Vector2(16, 292), _texPanel,
            () => _texDialog.PopupCentered(new Vector2I(900, 560)));
        MakeButton("Reset Texture", new Vector2(176, 292), _texPanel, () =>
        {
            var t = CurrentTexTarget(); if (t == null) return;
            PushUndo();
            SetTexPath(t, "");
            ApplyTexTarget(t, rebuildNode: true);
            RefreshTexControls();
            SetStatus($"Texture reset: {t.Label}");
        });

        MakeLabel("Tint:", new Vector2(16, 340), _texPanel);
        _texTintBtn = new ColorPickerButton
        {
            Position = new Vector2(70, 334), Size = new Vector2(90, 34),
            Color = Colors.White, EditAlpha = false
        };
        _texPanel.AddChild(_texTintBtn);
        _texTintBtn.Pressed += TexBeginEdit;
        _texTintBtn.ColorChanged += c =>
        {
            if (_texRefreshing) return;
            var t = CurrentTexTarget(); if (t == null) return;
            TexBeginEdit();
            SetTexTint(t, TintHex(c));
            ApplyTexTarget(t, rebuildNode: false, throttle: t.Kind is TexKind.Road or TexKind.Terrain or TexKind.Patch or TexKind.Prefab);
        };
        _texTintBtn.PopupClosed += () =>
        {
            var t = CurrentTexTarget();
            if (t != null) ApplyTexTarget(t, rebuildNode: false);
            TexEndEdit();
            RefreshTexControls();
        };
        MakeButton("Reset Tint", new Vector2(176, 334), _texPanel, () =>
        {
            var t = CurrentTexTarget(); if (t == null) return;
            PushUndo();
            SetTexTint(t, "");
            ApplyTexTarget(t, rebuildNode: t.Kind is TexKind.Placed or TexKind.Def);
            RefreshTexControls();
        });

        MakeLabel("Texture scale (repeat):", new Vector2(16, 380), _texPanel);
        _texScaleSlider = new HSlider
        {
            Position = new Vector2(16, 406), Size = new Vector2(215, 24),
            MinValue = 0.1, MaxValue = 5, Step = 0.05, Value = 1
        };
        _texPanel.AddChild(_texScaleSlider);
        _texScaleVal = MakeLabel("1.00x", new Vector2(240, 406), _texPanel);
        _texScaleSlider.DragStarted += TexBeginEdit;
        _texScaleSlider.ValueChanged += v =>
        {
            _texScaleVal.Text = $"{v:0.00}x";
            if (_texRefreshing) return;
            var t = CurrentTexTarget(); if (t == null) return;
            TexBeginEdit();
            SetTexScale(t, (float)v);
            ApplyTexTarget(t, rebuildNode: false,
                throttle: t.Kind is TexKind.Road or TexKind.Terrain or TexKind.Patch or TexKind.Prefab);
        };
        _texScaleSlider.DragEnded += _ =>
        {
            var t = CurrentTexTarget();
            if (t != null) ApplyTexTarget(t, rebuildNode: false);
            TexEndEdit();
            RefreshTexControls();
        };

        _texPresetLabel = MakeLabel("Preset surface:", new Vector2(16, 442), _texPanel);
        _texPresetOpt = new OptionButton { Position = new Vector2(130, 438), Size = new Vector2(174, 30) };
        foreach (var sf in RoadSurfaces) _texPresetOpt.AddItem(sf);
        _texPanel.AddChild(_texPresetOpt);
        _texPresetOpt.ItemSelected += i =>
        {
            if (_texRefreshing) return;
            var t = CurrentTexTarget(); if (t == null) return;
            PushUndo();
            if (t.Kind == TexKind.Road)
            {
                var road = (RoadData)t.Ref;
                road.Surface = RoadSurfaces[(int)i];
                road.CustomTexture = "";
                if (_surfaceOpt != null) _surfaceOpt.Selected = (int)i;
                RebuildRoads();
            }
            else if (t.Kind == TexKind.Prefab)
            {
                var pf = (PrefabData)t.Ref;
                pf.Surface = RoadSurfaces[(int)i];
                pf.CustomTexture = "";
                RebuildPrefabs();
            }
            RefreshTexControls();
            SetStatus($"Surface preset: {RoadSurfaces[(int)i]}");
        };
        var hint = MakeLabel("Custom image dile preset-er upore bosbe.\nTint/scale sob surface-e kaj kore.",
            new Vector2(16, 476), _texPanel, 12);
        hint.AddThemeColorOverride("font_color", new Color(0.65f, 0.72f, 0.82f));

        _texDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem
        };
        _texDialog.Filters = new[] { "*.png,*.jpg,*.jpeg,*.webp,*.bmp,*.tga ; Texture image" };
        _texDialog.FileSelected += path =>
        {
            var t = CurrentTexTarget(); if (t == null) return;
            try
            {
                PushUndo();
                string rel = ImportUserTexture(path);
                SetTexPath(t, rel);
                ApplyTexTarget(t, rebuildNode: true);
                RefreshTexControls();
                SetStatus($"Texture change holo: {t.Label} <- {Path.GetFileName(path)}");
            }
            catch (Exception ex) { SetStatus("Texture import FAILED: " + ex.Message); }
        };
        AddChild(_texDialog);
    }

    void TexBeginEdit() => _texUndoSnap ??= Snapshot();

    void TexEndEdit()
    {
        if (_texUndoSnap != null && _texUndoSnap != Snapshot())
        {
            _undo.Add(_texUndoSnap);
            if (_undo.Count > 100) _undo.RemoveAt(0);
            _redo.Clear();
            MarkDirty();
        }
        _texUndoSnap = null;
    }

    void RefreshTexControls()
    {
        var t = CurrentTexTarget();
        if (t == null) return;
        _texRefreshing = true;
        var (path, tint, scale) = GetTexFields(t);
        string current = !string.IsNullOrEmpty(path)
            ? "Custom: " + Path.GetFileName(path)
            : t.Kind switch
            {
                TexKind.Road => "Preset: " + ((RoadData)t.Ref).Surface,
                TexKind.Prefab => "Preset: " + ((PrefabData)t.Ref).Surface,
                TexKind.Terrain => "Material: " + ((RoadData)t.Ref).TerrainMaterial,
                TexKind.Patch => "Material: " + ((PatchData)t.Ref).MaterialName,
                TexKind.Placed => EffectivePlacedTex((PlacedAsset)t.Ref).Path is { Length: > 0 } ep
                    ? "Library default: " + Path.GetFileName(ep)
                    : "Model-er nijer texture",
                _ => "Default texture"
            };
        if (!string.IsNullOrEmpty(tint)) current += $"\nTint: {tint}";
        _texCurrent.Text = current;
        _texPreview.Texture = !string.IsNullOrEmpty(path)
            ? LoadUserTexture(path)
            : t.Kind switch
            {
                TexKind.Road => PresetSurfaceTexture(((RoadData)t.Ref).Surface),
                TexKind.Prefab => PresetSurfaceTexture(((PrefabData)t.Ref).Surface),
                _ => null
            };
        _texTintBtn.Color = ParseTint(tint, Colors.White);
        float shownScale = scale > 0 ? scale : 1f;
        _texScaleSlider.Value = Mathf.Clamp(shownScale, 0.1f, 5f);
        _texScaleVal.Text = $"{shownScale:0.00}x";
        bool hasPreset = t.Kind is TexKind.Road or TexKind.Prefab;
        _texPresetLabel.Visible = hasPreset;
        _texPresetOpt.Visible = hasPreset;
        if (hasPreset)
        {
            string surf = t.Kind == TexKind.Road
                ? ((RoadData)t.Ref).Surface : ((PrefabData)t.Ref).Surface;
            int idx = Array.IndexOf(RoadSurfaces, surf);
            if (idx >= 0) _texPresetOpt.Selected = idx;
        }
        _texRefreshing = false;
    }

    static Texture2D PresetSurfaceTexture(string surface)
    {
        string file = surface switch
        {
            "Asphalt HD" => "GSDRoad1_Diffuse.png",
            "Concrete" => "GSDConcrete1_Diffuse.png",
            "Brick" => "GSDBrickRoad_Diffuse.png",
            "Cobblestone" => "GSDCobblestoneRoad_Diffuse.png",
            "Dirt" => "GSDDirtRoad_Diffuse.png",
            _ => null
        };
        return file == null ? null : GD.Load<Texture2D>("res://textures/" + file);
    }

    // Called every frame; cheap unless the context actually changed.
    void UpdateTexturePanel()
    {
        if (_texPanel == null) return;
        var targets = CurrentTexTargets();
        string key = string.Join("|", targets.Select(t => t.Key));
        if (key != _texContextKey)
        {
            _texContextKey = key;
            _texTargets = targets;
            _texRefreshing = true;
            _texTargetOpt.Clear();
            foreach (var t in targets) _texTargetOpt.AddItem(t.Label);
            if (targets.Count > 0) _texTargetOpt.Selected = 0;
            _texRefreshing = false;
            RefreshTexControls();
        }
        _texPanel.Visible = targets.Count > 0 && _texClosedKey != key;
    }

    // Screenshot/demo helper (--demo-texture): brick K-rail + cobblestone road.
    // (bd_house Sculta GLB has no UVs, so a textured RA model proves it visually.)
    void ApplyDemoTexture()
    {
        string brick = ImportUserTextureFromRes("GSDBrickRoad_Diffuse.png");
        string cobble = ImportUserTextureFromRes("GSDCobblestoneRoad_Diffuse.png");
        var house = _placedAssets.FirstOrDefault(p => p.DefName == "ra_krail");
        if (house != null)
        {
            house.TexturePath = brick;
            RebuildPlacedNode(house);
            _selectedAsset = house;
            AttachGizmo(() => house.Pos,
                p => { house.Pos = p; house.Node.Position = p; }, house.DefName);
            _camTarget = new Vector3(14, 0, 8);
            _camDist = 34f;
            UpdateCamera();
        }
        if (_roads.Count > 0)
        {
            _roads[0].CustomTexture = cobble;
            _roads[0].TexScale = 1f;
            RebuildRoads();
        }
        SetStatus("Demo texture: ra_krail=brick, Road_01=cobblestone (custom texture).");
    }

    string ImportUserTextureFromRes(string file)
    {
        var dir = TexturesUserDir();
        string dest = Path.Combine(dir, file);
        var bytes = Godot.FileAccess.GetFileAsBytes("res://textures/" + file);
        if (bytes != null && bytes.Length > 0) File.WriteAllBytes(dest, bytes);
        _userTexCache.Remove("textures_user/" + file);
        return "textures_user/" + file;
    }
}
