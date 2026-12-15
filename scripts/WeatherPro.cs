using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Realistic-gap fill (v2.17.0): weather & lighting
// presets, monsoon rain + wet roads, optional reflection probe.
// Viewport-only: presets never touch map data. Lighting/rain apply
// in Realistic view; Editing/Debug keep neutral Noon light so node
// colours stay readable (preset is remembered and returns on F5).
public partial class Main
{
    public static readonly string[] WeatherPresets =
    {
        "Morning", "Noon", "Afternoon Golden", "Overcast",
        "Monsoon Rain", "Dusk",
    };

    class WeatherDef
    {
        public Vector3 SunRot;          // degrees
        public Color SunColor, Zenith, Horizon, Ground, SkySun, FogColor;
        public float SunEnergy, Cloud, CloudSpeed, Haze, FogMul;
        public float Ambient, Exposure, Saturation, Wet;
        public bool Rain;
    }

    static readonly Dictionary<string, WeatherDef> WeatherDefs = new()
    {
        ["Morning"] = new()
        {
            SunRot = new Vector3(-22, -115, 0), SunEnergy = 1.05f,
            SunColor = new Color(1f, 0.82f, 0.62f),
            Zenith = new Color(0.22f, 0.42f, 0.7f),
            Horizon = new Color(0.85f, 0.78f, 0.66f),
            Ground = new Color(0.34f, 0.36f, 0.28f),
            SkySun = new Color(1f, 0.8f, 0.58f),
            FogColor = new Color(0.78f, 0.76f, 0.7f), FogMul = 1.15f,
            Cloud = 0.35f, CloudSpeed = 0.004f, Haze = 0.6f,
            Ambient = 0.3f, Exposure = 0.94f, Saturation = 0.93f,
        },
        // Noon = the anti-cartoon calibrated default (ambient 0.32,
        // sun 1.28, saturation 0.92). Do not drift these values.
        ["Noon"] = new()
        {
            SunRot = new Vector3(-58, -38, 0), SunEnergy = 1.28f,
            SunColor = new Color(1f, 0.96f, 0.88f),
            Zenith = new Color(0.16f, 0.34f, 0.64f),
            Horizon = new Color(0.64f, 0.73f, 0.83f),
            Ground = new Color(0.32f, 0.36f, 0.28f),
            SkySun = new Color(1f, 0.92f, 0.78f),
            FogColor = new Color(0.66f, 0.72f, 0.79f), FogMul = 1f,
            Cloud = 0.45f, CloudSpeed = 0.004f, Haze = 0.55f,
            Ambient = 0.32f, Exposure = 0.92f, Saturation = 0.92f,
        },
        ["Afternoon Golden"] = new()
        {
            SunRot = new Vector3(-15, 128, 0), SunEnergy = 1.05f,
            SunColor = new Color(1f, 0.62f, 0.34f),
            Zenith = new Color(0.2f, 0.36f, 0.62f),
            Horizon = new Color(0.95f, 0.66f, 0.42f),
            Ground = new Color(0.36f, 0.32f, 0.24f),
            SkySun = new Color(1f, 0.55f, 0.25f),
            FogColor = new Color(0.82f, 0.66f, 0.52f), FogMul = 1.25f,
            Cloud = 0.4f, CloudSpeed = 0.005f, Haze = 0.7f,
            Ambient = 0.26f, Exposure = 0.95f, Saturation = 0.93f,
        },
        ["Overcast"] = new()
        {
            SunRot = new Vector3(-50, -60, 0), SunEnergy = 0.62f,
            SunColor = new Color(0.88f, 0.92f, 0.98f),
            Zenith = new Color(0.42f, 0.5f, 0.6f),
            Horizon = new Color(0.68f, 0.72f, 0.76f),
            Ground = new Color(0.3f, 0.33f, 0.27f),
            SkySun = new Color(0.9f, 0.92f, 0.95f),
            FogColor = new Color(0.66f, 0.7f, 0.74f), FogMul = 1.7f,
            Cloud = 0.92f, CloudSpeed = 0.01f, Haze = 0.8f,
            Ambient = 0.42f, Exposure = 0.9f, Saturation = 0.82f,
        },
        ["Monsoon Rain"] = new()
        {
            SunRot = new Vector3(-45, -70, 0), SunEnergy = 0.5f,
            SunColor = new Color(0.8f, 0.86f, 0.94f),
            Zenith = new Color(0.3f, 0.38f, 0.48f),
            Horizon = new Color(0.55f, 0.6f, 0.66f),
            Ground = new Color(0.24f, 0.28f, 0.22f),
            SkySun = new Color(0.85f, 0.88f, 0.92f),
            FogColor = new Color(0.55f, 0.6f, 0.64f), FogMul = 2.6f,
            Cloud = 1f, CloudSpeed = 0.016f, Haze = 0.9f,
            Ambient = 0.38f, Exposure = 0.88f, Saturation = 0.8f,
            Wet = 1f, Rain = true,
        },
        ["Dusk"] = new()
        {
            SunRot = new Vector3(-6, 150, 0), SunEnergy = 0.55f,
            SunColor = new Color(1f, 0.5f, 0.3f),
            Zenith = new Color(0.12f, 0.18f, 0.38f),
            Horizon = new Color(0.85f, 0.45f, 0.32f),
            Ground = new Color(0.2f, 0.2f, 0.18f),
            SkySun = new Color(1f, 0.45f, 0.22f),
            FogColor = new Color(0.5f, 0.42f, 0.44f), FogMul = 1.4f,
            Cloud = 0.5f, CloudSpeed = 0.004f, Haze = 0.65f,
            Ambient = 0.2f, Exposure = 0.94f, Saturation = 0.94f,
        },
    };

    string _weatherPreset = "Noon";
    float _wetRoad;          // 0 dry .. 1 monsoon-wet (shader uniform)
    float _fogBaseDensity = 0.00042f; // set by quality, scaled by weather
    GpuParticles3D _rain;
    bool _reflectionProbeEnabled;
    ReflectionProbe _reflProbe;

    int RainAmount => _quality switch
        { "Low" => 400, "High" => 2500, _ => 1200 };

    // Public so screenshot tooling / MCP-style callers can drive it.
    public void ApplyWeatherPreset(string name, bool announce = true)
    {
        if (!WeatherDefs.ContainsKey(name)) name = "Noon";
        _weatherPreset = name;
        // Realistic view gets the preset; Editing/Debug stay neutral.
        var def = WeatherDefs[_viewMode == "Realistic" ? name : "Noon"];
        if (_sun != null)
        {
            _sun.RotationDegrees = def.SunRot;
            _sun.LightColor = def.SunColor;
            _sun.LightEnergy = def.SunEnergy;
        }
        if (_env != null)
        {
            _env.AmbientLightEnergy = def.Ambient;
            _env.TonemapExposure = def.Exposure;
            _env.AdjustmentSaturation = def.Saturation;
            _env.FogLightColor = def.FogColor;
            _env.FogDensity = _fogBaseDensity * def.FogMul;
            if (_env.Sky?.SkyMaterial is ShaderMaterial sky)
            {
                sky.SetShaderParameter("zenith_color", def.Zenith);
                sky.SetShaderParameter("horizon_color", def.Horizon);
                sky.SetShaderParameter("ground_color", def.Ground);
                sky.SetShaderParameter("sun_color", def.SkySun);
                sky.SetShaderParameter("cloud_amount", def.Cloud);
                sky.SetShaderParameter("cloud_speed", def.CloudSpeed);
                sky.SetShaderParameter("haze", def.Haze);
            }
        }
        // Wet roads: asphalt/concrete shaders take a "wet" uniform
        // (darken + roughness drop). Materials are built per rebuild,
        // so only rebuild when wetness actually changes.
        bool wetChanged = Mathf.Abs(def.Wet - _wetRoad) > 0.01f;
        _wetRoad = def.Wet;
        UpdateRain(def.Rain && _viewMode == "Realistic");
        if (wetChanged && _roadsRoot != null && _roads.Count > 0)
            RebuildRoads();
        ApplyReflectionProbe();
        if (announce)
        {
            SaveSettings();
            SetStatus($"Weather: {name}" +
                (def.Rain ? " - brishti + veja rasta (wet road)." : ".") +
                (_viewMode != "Realistic"
                    ? " (Realistic view F5-e effect dekhabe)" : ""));
        }
    }

    void UpdateRain(bool on)
    {
        if (on && _rain == null)
        {
            var streak = new QuadMesh { Size = new Vector2(0.025f, 0.6f) };
            streak.Material = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                AlbedoColor = new Color(0.75f, 0.85f, 0.95f, 0.32f),
                BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
                DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            };
            _rain = new GpuParticles3D
            {
                Name = "MonsoonRain",
                Amount = RainAmount,
                Lifetime = 0.85f,
                Preprocess = 0.85f,
                VisibilityAabb = new Aabb(
                    new Vector3(-70, -40, -70), new Vector3(140, 80, 140)),
                ProcessMaterial = new ParticleProcessMaterial
                {
                    Direction = new Vector3(0.16f, -1f, 0.05f),
                    Spread = 3f,
                    Gravity = Vector3.Zero,
                    InitialVelocityMin = 24f,
                    InitialVelocityMax = 32f,
                    EmissionShape = ParticleProcessMaterial
                        .EmissionShapeEnum.Box,
                    EmissionBoxExtents = new Vector3(55f, 2f, 55f),
                    ScaleMin = 0.8f,
                    ScaleMax = 1.4f,
                },
                DrawPass1 = streak,
            };
            AddChild(_rain);
        }
        if (_rain != null)
        {
            _rain.Amount = RainAmount; // quality-gated particle count
            _rain.Emitting = on;
            _rain.Visible = on;
            _rain.Position = _camTarget + Vector3.Up * 34f;
        }
    }

    // Rain + probe follow the camera target (cheap, per-frame set).
    void TickWeather()
    {
        if (_rain != null && _rain.Visible)
            _rain.Position = _camTarget + Vector3.Up * 34f;
        if (_reflProbe != null && _reflProbe.Visible
            && _reflProbe.Position.DistanceTo(_camTarget) > 45f)
        {
            _reflProbe.Position = _camTarget + Vector3.Up * 12f;
            _reflProbe.UpdateMode = ReflectionProbe.UpdateModeEnum.Once;
        }
    }

    // ------------------------------------------------ reflection probe
    // Environment already reflects the sky; the optional probe adds
    // local reflections (wet road / water / tin roofs). High only -
    // it re-renders the scene, too heavy for low-end default.
    void ToggleReflectionProbe()
    {
        _reflectionProbeEnabled = !_reflectionProbeEnabled;
        ApplyReflectionProbe();
        SaveSettings();
        SetStatus("Reflection probe: " + (_reflectionProbeEnabled
            ? _quality == "High"
                ? "ON (camera focus-e, update once)."
                : "ON kintu Quality High na hole cholbe na."
            : "OFF (sky reflection-i thakbe)."));
    }

    void ApplyReflectionProbe()
    {
        bool want = _reflectionProbeEnabled && _quality == "High";
        if (want && _reflProbe == null)
        {
            _reflProbe = new ReflectionProbe
            {
                Name = "EditorReflectionProbe",
                Size = new Vector3(140f, 60f, 140f),
                OriginOffset = Vector3.Zero,
                Intensity = 0.75f,
                MaxDistance = 220f,
                BoxProjection = true,
                EnableShadows = false,
                UpdateMode = ReflectionProbe.UpdateModeEnum.Once,
                Position = _camTarget + Vector3.Up * 12f,
            };
            AddChild(_reflProbe);
        }
        if (_reflProbe != null)
        {
            _reflProbe.Visible = want;
            if (want)
            {
                _reflProbe.Position = _camTarget + Vector3.Up * 12f;
                _reflProbe.UpdateMode = ReflectionProbe.UpdateModeEnum.Once;
            }
        }
    }

    // Texture quality per graphics level: runtime mipmap bias
    // (immediate: Low samples a smaller mip = less VRAM bandwidth /
    // shimmer on low-end) + anisotropic level project setting in
    // ApplyQualityGraphics (full effect next start - Godot reads it
    // when textures are created). Import size caps are editor-side
    // only in Godot, so no runtime cap is claimed.
    static float TextureMipmapBiasFor(string q) =>
        q == "Low" ? 0.75f : q == "High" ? 0f : 0.25f;

    // Screenshot/demo: frame the demo bridge close-up.
    public void ShowBridgeDetail()
    {
        var bridge = _roads.FirstOrDefault(r => r.Bridge);
        if (bridge == null || bridge.Nodes.Count == 0) return;
        _camTarget = bridge.Nodes[bridge.Nodes.Count / 2]
                     + new Vector3(0, -1.5f, 0);
        _camDist = 46f;
        _camYaw = -2.25f;
        _camPitch = -0.32f;
        UpdateCamera();
        SetStatus("Bridge detail: beams, bracing, bearings, expansion joints.");
    }
}
