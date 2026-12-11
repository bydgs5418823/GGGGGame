using System;
using Godot;

namespace DeliveryGame.PlayerOperations.Tests;

public partial class PlayerViewSettings : Panel
{
    private const string SettingsPath = "user://player_view.cfg";
    private PlayerBody player = null!;
    private DirectionalLight3D sun = null!;
    private Godot.Environment environment = null!;
    private Godot.Environment.ReflectionSource originalReflections;
    private Viewport viewport = null!;
    private HSlider slider = null!;
    private CheckButton performance = null!;
    private Label valueLabel = null!;
    private Timer saveDelay = null!;
    private float baseSensitivity, baseScale, baseLod;
    private bool originalShadows, dirty;

    public void Initialize(PlayerBody body, DirectionalLight3D sunlight, Action resume)
    {
        player = body;
        sun = sunlight;
        viewport = GetViewport();
        environment = body.GetWorld3D().Environment;
        originalReflections = environment.ReflectedLightSource;
        baseSensitivity = player.MouseLookRadiansPerPixel;
        baseScale = viewport.Scaling3DScale;
        baseLod = viewport.MeshLodThreshold;
        originalShadows = sun.ShadowEnabled;
        slider = GetNode<HSlider>("Options/Sensitivity");
        valueLabel = GetNode<Label>("Options/SensitivityRow/Value");
        performance = GetNode<CheckButton>("Options/Performance");
        saveDelay = GetNode<Timer>("SaveDelay");

        using var saved = new ConfigFile();
        saved.Load(SettingsPath);
        var value = saved.GetValue("view", "sensitivity_multiplier", 1.0).AsDouble();
        slider.SetValueNoSignal(double.IsFinite(value) ? Math.Clamp(value, slider.MinValue, slider.MaxValue) : 1.0);
        var adapter = RenderingServer.GetVideoAdapterName().ToLowerInvariant();
        bool software = RenderingServer.GetVideoAdapterType() == RenderingDevice.DeviceType.Cpu
            || adapter.Contains("llvmpipe") || adapter.Contains("softpipe") || adapter.Contains("swiftshader");
        performance.SetPressedNoSignal(saved.GetValue("view", "performance_mode", software).AsBool());
        ApplySensitivity(slider.Value);
        ApplyQuality(performance.ButtonPressed);

        slider.ValueChanged += multiplier => { ApplySensitivity(multiplier); ScheduleSave(); };
        performance.Toggled += enabled => { ApplyQuality(enabled); ScheduleSave(); };
        GetNode<Button>("Options/Buttons/DefaultSensitivity").Pressed += () => slider.Value = 1.0;
        GetNode<Button>("Options/Buttons/Resume").Pressed += resume;
        saveDelay.Timeout += Save;
    }

    private void ApplySensitivity(double multiplier)
    {
        player.MouseLookRadiansPerPixel = baseSensitivity * (float)multiplier;
        valueLabel.Text = $"{multiplier:F2}×";
    }

    private void ApplyQuality(bool low)
    {
        viewport.Scaling3DScale = low ? Math.Min(baseScale, 0.60f) : baseScale;
        viewport.MeshLodThreshold = low ? Math.Max(baseLod, 3f) : baseLod;
        sun.ShadowEnabled = originalShadows && !low;
        environment.ReflectedLightSource = low ? Godot.Environment.ReflectionSource.Disabled : originalReflections;
    }

    private void ScheduleSave()
    {
        dirty = true;
        saveDelay.Start();
    }

    private void Save()
    {
        if (!dirty) return;
        using var saved = new ConfigFile();
        saved.SetValue("view", "sensitivity_multiplier", slider.Value);
        saved.SetValue("view", "performance_mode", performance.ButtonPressed);
        var error = saved.Save(SettingsPath);
        dirty = error != Error.Ok;
        if (dirty) GD.PushWarning($"Could not save player view settings: {error}");
    }

    public override void _ExitTree()
    {
        if (viewport == null) return;
        Save();
        viewport.Scaling3DScale = baseScale;
        viewport.MeshLodThreshold = baseLod;
        environment.ReflectedLightSource = originalReflections;
    }
}
