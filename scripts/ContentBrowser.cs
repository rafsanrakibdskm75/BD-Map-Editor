using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// ETS2-style Content Browser: full-window, container layout (no fixed
// positions inside), scrollable card grid that stays correct with any
// number of models. Card thumbnails render once (fast with 100+ models),
// the selected model shows live + rotating in the big preview.
// Single click = select, double click = select + place in map.
public partial class Main
{
    Panel _browserPanel;
    GridContainer _browserGrid;
    LineEdit _browserSearch;
    OptionButton _browserCategory;
    Label _browserCount;
    Label _browserDetail;
    Node3D _browserPreviewRoot;
    Node3D _browserPreviewModel;
    string _browserFilter = "";
    string _browserCat = "All";
    readonly List<PanelContainer> _browserCards = new();
    readonly List<int> _browserCardIndex = new();

    void BuildContentBrowser(Control root)
    {
        _browserPanel = MakePanel(new Rect2(24, 40, 1552, 836));
        _browserPanel.AddThemeStyleboxOverride("panel", UiBox(UiBg, UiBorder, 10, 0, 0));
        _browserPanel.Visible = false;
        root.AddChild(_browserPanel);

        var margin = new MarginContainer();
        margin.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        margin.AddThemeConstantOverride("margin_left", 16);
        margin.AddThemeConstantOverride("margin_right", 16);
        margin.AddThemeConstantOverride("margin_top", 12);
        margin.AddThemeConstantOverride("margin_bottom", 12);
        _browserPanel.AddChild(margin);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 10);
        margin.AddChild(vbox);

        // header row
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 10);
        vbox.AddChild(header);
        var browserLogoTex = GD.Load<Texture2D>("res://icon.png");
        if (browserLogoTex != null)
            header.AddChild(new TextureRect
            {
                Name = "BrowserLogo",
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                Texture = browserLogoTex,
                CustomMinimumSize = new Vector2(36, 36),
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = Control.MouseFilterEnum.Ignore
            });
        var title = new Label { Text = "▣ CONTENT BROWSER" };
        title.AddThemeFontSizeOverride("font_size", 20);
        title.AddThemeColorOverride("font_color", UiAccent);
        header.AddChild(title);
        _browserCount = new Label { Text = "" };
        header.AddChild(_browserCount);
        var spacer = new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        header.AddChild(spacer);
        _browserSearch = new LineEdit
        {
            CustomMinimumSize = new Vector2(260, 34),
            PlaceholderText = "Search model..."
        };
        header.AddChild(_browserSearch);
        _browserCategory = new OptionButton { CustomMinimumSize = new Vector2(150, 34) };
        foreach (var c in new[] { "All", "Building", "Vegetation", "Sign", "Vehicle", "Prop", "Roadside" })
            _browserCategory.AddItem(c);
        header.AddChild(_browserCategory);
        var restoreBtn = new Button { Text = "Restore default models" };
        restoreBtn.Pressed += RestoreDefaultModels;
        header.AddChild(restoreBtn);
        var importBtn = new Button { Text = "Import Model..." };
        importBtn.Pressed += () => _importDialog.PopupCentered(new Vector2I(900, 560));
        header.AddChild(importBtn);
        var managerBtn = new Button { Text = "Asset Manager" };
        managerBtn.Pressed += () => ToggleAssetManager(true);
        header.AddChild(managerBtn);
        var closeBtn = new Button { Text = "Close" };
        closeBtn.Pressed += () => _browserPanel.Visible = false;
        header.AddChild(closeBtn);
        _browserSearch.TextChanged += text =>
        {
            _browserFilter = text.Trim().ToLowerInvariant();
            RefreshContentBrowser();
        };
        _browserCategory.ItemSelected += i =>
        {
            _browserCat = _browserCategory.GetItemText((int)i);
            RefreshContentBrowser();
        };

        // body: grid (expand) + detail column (fixed width)
        var body = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 12);
        vbox.AddChild(body);

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        body.AddChild(scroll);
        _browserGrid = new GridContainer { Columns = 5, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _browserGrid.AddThemeConstantOverride("h_separation", 10);
        _browserGrid.AddThemeConstantOverride("v_separation", 10);
        scroll.AddChild(_browserGrid);

        var detail = new VBoxContainer { CustomMinimumSize = new Vector2(340, 0) };
        detail.AddThemeConstantOverride("separation", 10);
        body.AddChild(detail);
        var detailTitle = new Label { Text = "LIVE PREVIEW" };
        detailTitle.AddThemeFontSizeOverride("font_size", 16);
        detailTitle.AddThemeColorOverride("font_color", UiAccent);
        detail.AddChild(detailTitle);

        var previewContainer = new SubViewportContainer
        {
            CustomMinimumSize = new Vector2(340, 300), Stretch = true
        };
        detail.AddChild(previewContainer);
        var previewViewport = new SubViewport
        {
            Size = new Vector2I(340, 300), OwnWorld3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always
        };
        previewContainer.AddChild(previewViewport);
        previewViewport.AddChild(MakePreviewEnvironment());
        previewViewport.AddChild(new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-50, -35, 0), LightEnergy = 1.25f
        });
        _browserPreviewRoot = new Node3D();
        previewViewport.AddChild(_browserPreviewRoot);
        var previewCam = new Camera3D { Fov = 42, Name = "BrowserPreviewCamera" };
        previewViewport.AddChild(previewCam);

        _browserDetail = new Label { Text = "Model select koro", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        detail.AddChild(_browserDetail);
        var placeBtn = new Button { Text = "Place in Map", CustomMinimumSize = new Vector2(0, 40) };
        placeBtn.Pressed += () =>
        {
            var def = SelectedDef();
            if (def != null) PlaceBrowserAsset(_assetDefs.IndexOf(def));
        };
        detail.AddChild(placeBtn);
        var configBtn = new Button { Text = "Configure (points / scale)", CustomMinimumSize = new Vector2(0, 40) };
        configBtn.Pressed += () =>
        {
            _browserPanel.Visible = false;
            _assetPanel.Visible = true;
            RefreshConfigure();
        };
        detail.AddChild(configBtn);
        var hint = new Label
        {
            Text = "Click = select\nDouble-click = place in map",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        detail.AddChild(hint);

        _assetList.Visible = false; // selection logic only
    }

    static WorldEnvironment MakePreviewEnvironment() => new()
    {
        Environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0.1f, 0.12f, 0.16f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.75f, 0.8f, 0.9f),
            AmbientLightEnergy = 0.95f
        }
    };

    bool BrowserVisible(AssetDef def) =>
        (_browserCat == "All" || def.Category == _browserCat) &&
        (_browserFilter == "" || def.Name.ToLowerInvariant().Contains(_browserFilter));

    void RefreshContentBrowser()
    {
        if (_browserGrid == null) return;
        foreach (var child in _browserGrid.GetChildren().ToArray())
        {
            _browserGrid.RemoveChild(child);
            child.QueueFree();
        }
        _browserCards.Clear();
        _browserCardIndex.Clear();
        var selected = SelectedDef();
        int shown = 0;
        for (int i = 0; i < _assetDefs.Count; i++)
        {
            var def = _assetDefs[i];
            if (!BrowserVisible(def)) continue;
            shown++;
            int index = i;
            var card = new PanelContainer { CustomMinimumSize = new Vector2(218, 196) };
            card.AddThemeStyleboxOverride("panel", CardStyle(def == selected));
            var vbox = new VBoxContainer();
            vbox.AddThemeConstantOverride("separation", 4);
            card.AddChild(vbox);
            vbox.AddChild(MakeThumbnail(def));
            var nameLabel = new Label
            {
                Text = def.Name, HorizontalAlignment = HorizontalAlignment.Center,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
            };
            nameLabel.AddThemeFontSizeOverride("font_size", 14);
            vbox.AddChild(nameLabel);
            var subLabel = new Label
            {
                Text = $"{def.Category}  [{def.Format}]",
                HorizontalAlignment = HorizontalAlignment.Center
            };
            subLabel.AddThemeFontSizeOverride("font_size", 11);
            vbox.AddChild(subLabel);
            foreach (var child in vbox.GetChildren())
                if (child is Control c) c.MouseFilter = Control.MouseFilterEnum.Ignore;
            card.GuiInput += ev =>
            {
                if (ev is InputEventMouseButton mb && mb.Pressed &&
                    mb.ButtonIndex == MouseButton.Left)
                {
                    SelectBrowserAsset(index);
                    if (mb.DoubleClick) PlaceBrowserAsset(index);
                }
            };
            _browserCards.Add(card);
            _browserCardIndex.Add(index);
            _browserGrid.AddChild(card);
        }
        if (_browserCount != null)
            _browserCount.Text = $"  {shown} / {_assetDefs.Count} models";
        if (_assetDefs.Count == 0 && _browserDetail != null)
            _browserDetail.Text = "Library khali!\n\nUporer 'Restore default models' button click koro - " +
                "default model gula abar load hobe.\n\nNijer model thakle 'Import Model...' diye add koro " +
                "(GLB/OBJ/FBX/ZIP).";
    }

    // Card thumbnail: real 3D render, drawn once so 100+ models stay fast.
    Control MakeThumbnail(AssetDef def)
    {
        var container = new SubViewportContainer
        {
            CustomMinimumSize = new Vector2(206, 132), Stretch = true,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        var viewport = new SubViewport
        {
            Size = new Vector2I(206, 132), OwnWorld3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Once
        };
        container.AddChild(viewport);
        viewport.AddChild(MakePreviewEnvironment());
        viewport.AddChild(new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-50, -35, 0), LightEnergy = 1.25f
        });
        ComputeAssetStats(def);
        var model = LoadAssetNode(def);
        if (model != null)
        {
            model.Position = -(def.BoundsMin + def.BoundsSize / 2f);
            model.RotationDegrees = new Vector3(0, 30, 0);
            viewport.AddChild(model);
            float radius = Mathf.Max(def.BoundsSize.Length() / 2f, 0.5f);
            var cam = new Camera3D { Fov = 42 };
            viewport.AddChild(cam);
            cam.LookAtFromPosition(
                new Vector3(radius * 1.5f, radius * 1.05f, radius * 1.9f),
                Vector3.Zero, Vector3.Up);
        }
        return container;
    }

    static StyleBoxFlat CardStyle(bool selected) => new()
    {
        BgColor = selected ? UiAccentDark : UiPanelLight,
        BorderColor = selected ? UiAccent : UiBorder,
        BorderWidthLeft = 2, BorderWidthRight = 2, BorderWidthTop = 2, BorderWidthBottom = 2,
        CornerRadiusTopLeft = 8, CornerRadiusTopRight = 8,
        CornerRadiusBottomLeft = 8, CornerRadiusBottomRight = 8,
        ContentMarginLeft = 6, ContentMarginRight = 6,
        ContentMarginTop = 6, ContentMarginBottom = 6
    };

    void SelectBrowserAsset(int index)
    {
        if (index < 0 || index >= _assetDefs.Count) return;
        _assetList.Select(index);
        RefreshConfigure();
        for (int c = 0; c < _browserCards.Count; c++)
            _browserCards[c].AddThemeStyleboxOverride("panel",
                CardStyle(_browserCardIndex[c] == index));
        ShowBrowserPreview(_assetDefs[index]);
        SetStatus($"Selected: {_assetDefs[index].Name} - double-click korle map-e boshe jabe.");
    }

    void ShowBrowserPreview(AssetDef def)
    {
        if (_browserPreviewRoot == null) return;
        foreach (var child in _browserPreviewRoot.GetChildren().ToArray())
        {
            _browserPreviewRoot.RemoveChild(child);
            child.QueueFree();
        }
        ComputeAssetStats(def);
        var model = LoadAssetNode(def);
        _browserPreviewModel = null;
        if (model != null)
        {
            model.Position = -(def.BoundsMin + def.BoundsSize / 2f);
            var holder = new Node3D();
            holder.AddChild(model);
            _browserPreviewRoot.AddChild(holder);
            _browserPreviewModel = holder;
            float radius = Mathf.Max(def.BoundsSize.Length() / 2f, 0.5f);
            var cam = _browserPreviewRoot.GetParent()
                .GetNodeOrNull<Camera3D>("BrowserPreviewCamera");
            cam?.LookAtFromPosition(
                new Vector3(radius * 1.5f, radius * 1.05f, radius * 1.9f),
                Vector3.Zero, Vector3.Up);
        }
        if (_browserDetail != null)
            _browserDetail.Text =
                $"{def.Name} [{def.Format}]\n" +
                $"Category: {def.Category}   Scale: {def.Scale}\n" +
                $"Size: {def.BoundsSize.X:0.0} x {def.BoundsSize.Y:0.0} x {def.BoundsSize.Z:0.0} m\n" +
                $"Vertices: {def.Vertices:N0}   Faces: {def.Faces:N0}\n" +
                $"Connection points: {def.Points.Count}";
    }

    void PlaceBrowserAsset(int index)
    {
        if (index < 0 || index >= _assetDefs.Count) return;
        var def = _assetDefs[index];
        PushUndo();
        var placed = PlaceAsset(def, new Vector3(_camTarget.X, 0, _camTarget.Z), 0f, def.Scale);
        _selectedAsset = placed;
        _browserPanel.Visible = false;
        _assetPanel.Visible = false;
        SetStatus($"Placed {def.Name} - drag to move, R rotate 15°, Del delete.");
    }

    void RotateThumbnails(double delta)
    {
        if (_browserPanel == null || !_browserPanel.Visible) return;
        if (_browserPreviewModel != null && IsInstanceValid(_browserPreviewModel))
            _browserPreviewModel.RotateY(Mathf.DegToRad(30f * (float)delta));
    }
}
