using System.Numerics;
using AetheriumForge.Rendering.Lighting;
using Cameras = AetheriumForge.Rendering.Cameras;

namespace AetheriumForge.Core.Tests.Rendering;

public sealed class LightingTests
{
    [Fact]
    public void ToSrgb_6600Kelvin_IsNearWhite()
    {
        var color = ColorTemperature.ToSrgb(6600f);

        Assert.True(color.X > 0.97f && color.Y > 0.93f && color.Z > 0.93f, $"{color}");
    }

    [Fact]
    public void ToSrgb_Candlelight_IsWarm()
    {
        var color = ColorTemperature.ToSrgb(1900f);

        Assert.True(color.X > color.Y && color.Y > color.Z, $"{color}");
    }

    [Fact]
    public void ToSrgb_Overcast_IsCool()
    {
        var color = ColorTemperature.ToSrgb(10000f);

        Assert.True(color.Z > color.X, $"{color}");
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(500f)]
    [InlineData(1_000_000f)]
    public void ToSrgb_OutOfRangeKelvin_StaysInUnitRange(float kelvin)
    {
        var color = ColorTemperature.ToSrgb(kelvin);

        Assert.True(color is { X: >= 0f and <= 1f, Y: >= 0f and <= 1f, Z: >= 0f and <= 1f }, $"{color}");
    }

    [Fact]
    public void ToLinear_MidGrey_DecodesSrgbCurve()
    {
        Assert.Equal(0.2140f, ColorTemperature.SrgbToLinear(0.5f), 3);
    }

    [Fact]
    public void Default_IsFirstPreset()
    {
        Assert.Same(LightRig.Default, LightRig.Presets[0].Rig);
    }

    [Fact]
    public void Default_KeyLight_IsAboveHorizonOnCameraSide()
    {
        var direction = LightRig.Default.Key.GetDirection();

        // The camera starts on the +Y side; the key must light the visible side from above.
        Assert.True(direction.Z > 0f && direction.Y > 0f, $"{direction}");
    }

    [Fact]
    public void Default_Values_AreNeutralStudio()
    {
        var rig = LightRig.Default;

        Assert.Equal((false, false, 0f, 0f, true, 1f), (rig.Torch.Enabled, rig.LightFollowsCamera, rig.ExposureStops, rig.AutoOrbitDegreesPerSecond, rig.SpecularEnabled, rig.NormalStrength));
    }

    [Fact]
    public void Presets_Names_AreUnique()
    {
        var names = LightRig.Presets.Select(p => p.Name).ToList();

        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Presets_AllValues_AreInSliderRanges()
    {
        foreach (var (name, rig) in LightRig.Presets.Select(p => (p.Name, p.Rig)))
        {
            Assert.True(rig.Key.ElevationDegrees is >= -90f and <= 90f, name);
            Assert.True(rig.Key.AzimuthDegrees is >= -180f and <= 180f && rig.Torch.OrbitAngleDegrees is >= -180f and <= 180f, name);
            Assert.True(rig.Key.TemperatureKelvin is >= LightRig.MinKelvin and <= LightRig.MaxKelvin, name);
            Assert.True(rig.Torch.TemperatureKelvin is >= LightRig.MinKelvin and <= LightRig.MaxKelvin, name);
            Assert.True(rig.Key.Intensity >= 0f && rig.Ambient.Intensity >= 0f && rig.Torch.Intensity >= 0f && rig.Torch.Radius > 0f, name);
        }
    }

    [Fact]
    public void Presets_DungeonTorch_HasTorchOn()
    {
        Assert.True(LightRig.Presets.Single(p => p.Name == "Dungeon torch").Rig.Torch.Enabled);
    }

    [Fact]
    public void Presets_BuiltIn_CoverTheRequiredSituations()
    {
        string[] required = ["Exterior noon", "Overcast", "Dusk", "Night (moon)", "Dungeon torch", "Candle-lit interior"];

        Assert.All(required, name => Assert.Contains(LightRig.Presets, p => p.Name == name && p.IsBuiltIn));
    }

    [Fact]
    public void GetDirection_Zenith_PointsUp()
    {
        var key = new KeyLight(37f, 90f, 1f, 6500f);

        var direction = key.GetDirection();

        Assert.Equal(1f, direction.Z, 5);
    }

    [Fact]
    public void GetDirection_AzimuthOffset_RotatesAroundUpAxis()
    {
        var key = new KeyLight(0f, 0f, 1f, 6500f);

        var direction = key.GetDirection(azimuthOffsetDegrees: 90f);

        Assert.Equal(new Vector3(0, 1, 0), new Vector3(MathF.Round(direction.X, 5), MathF.Round(direction.Y, 5), MathF.Round(direction.Z, 5)));
    }

    [Fact]
    public void WithKeyDragged_DragUp_RaisesLightAndClamps()
    {
        var rig = LightRig.Default;

        var dragged = rig.WithKeyDragged(0f, -10_000f);

        Assert.Equal(89f, dragged.Key.ElevationDegrees);
    }

    [Fact]
    public void WithKeyDragged_DragRight_WrapsAzimuth()
    {
        var rig = LightRig.Default with { Key = LightRig.Default.Key with { AzimuthDegrees = 170f } };

        var dragged = rig.WithKeyDragged(40f, 0f);

        Assert.Equal(-170f, dragged.Key.AzimuthDegrees, 3);
    }

    [Fact]
    public void Attenuation_AtLightAndAtRadius_IsOneAndZero()
    {
        Assert.Equal((1f, 0f), (PointLight.Attenuation(0f, 10f), PointLight.Attenuation(10f, 10f)));
    }

    [Fact]
    public void GetPosition_OrbitAtZeroDegrees_ScalesByMeshRadius()
    {
        var torch = LightRig.Default.Torch with { OrbitAngleDegrees = 0f, Distance = 1f, Height = 2f };

        Assert.Equal(new Vector3(15, 5, 25), torch.GetPosition(new Vector3(5, 5, 5), 10f));
    }

    [Fact]
    public void GetPosition_OrbitAt90Degrees_IsOnPlusYAtHeight()
    {
        var torch = LightRig.Default.Torch with { OrbitAngleDegrees = 90f, Distance = 2f, Height = 0.5f };

        var position = torch.GetPosition(new Vector3(1, 2, 3), 4f);

        Assert.Equal(new Vector3(1, 10, 5), Round(position));
    }

    [Fact]
    public void GetPosition_AngleOffset_AddsToOrbitAngle()
    {
        var torch = LightRig.Default.Torch with { OrbitAngleDegrees = 45f, Distance = 1f, Height = 0f };

        var position = torch.GetPosition(Vector3.Zero, 1f, angleOffsetDegrees: 135f);

        Assert.Equal(new Vector3(-1, 0, 0), Round(position));
    }

    [Fact]
    public void GetPosition_DistanceRelativeToBounds_KeepsSameRelativePlacementForAnySize()
    {
        var torch = LightRig.Default.Torch;

        var small = torch.GetPosition(Vector3.Zero, 1f);
        var large = torch.GetPosition(Vector3.Zero, 250f);

        Assert.Equal(Round(small * 250f), Round(large));
    }

    [Fact]
    public void Radiance_TorchOff_IsZero()
    {
        Assert.Equal(Vector3.Zero, (LightRig.Default.Torch with { Enabled = false }).Radiance);
    }

    [Fact]
    public void Radiance_KelvinMode_UsesTemperatureColour()
    {
        var torch = LightRig.Default.Torch with { Enabled = true, UseTemperature = true, TemperatureKelvin = 1900f, Intensity = 2f };

        Assert.Equal(ColorTemperature.ToLinear(1900f) * 2f, torch.Radiance);
    }

    [Theory]
    [InlineData(6600f, 255, 255, 253)]
    [InlineData(1800f, 255, 126, 0)]
    [InlineData(10000f, 202, 218, 255)]
    public void ToSwatch_KnownTemperatures_GiveExpectedBytes(float kelvin, int r, int g, int b)
    {
        var (red, green, blue) = ColorTemperature.ToSwatch(kelvin);

        Assert.Equal((r, g, b), (red, green, blue));
    }

    [Fact]
    public void ToSwatch_WarmerTemperature_HasLessBlue()
    {
        Assert.True(ColorTemperature.ToSwatch(2500f).B < ColorTemperature.ToSwatch(5000f).B);
    }

    [Fact]
    public void WithLightingFrom_Preset_KeepsViewSettings()
    {
        var current = LightRig.Default with { SpecularEnabled = false, NormalStrength = 2f, Background = PreviewBackground.SkyGradient, AutoOrbitDegreesPerSecond = 30f };
        var preset = LightRig.Presets.Single(p => p.Name == "Dusk").Rig;

        var applied = current.WithLightingFrom(preset);

        Assert.Equal((preset.Key, false, 2f, PreviewBackground.SkyGradient, 30f), (applied.Key, applied.SpecularEnabled, applied.NormalStrength, applied.Background, applied.AutoOrbitDegreesPerSecond));
    }

    [Fact]
    public void Resolve_LightFollowsCamera_RotatesKeyWithCameraYaw()
    {
        var rig = LightRig.Default with { LightFollowsCamera = true };

        var lighting = SceneLighting.Resolve(rig, Cameras.OrbitCamera.DefaultYaw + 90f, Vector3.Zero, 1f);

        Assert.Equal(Round(rig.Key.GetDirection(90f)), Round(lighting.KeyDirection));
    }

    [Fact]
    public void Resolve_SpecularOff_ZeroesSpecularScale()
    {
        Assert.Equal(0f, SceneLighting.Resolve(LightRig.Default with { SpecularEnabled = false }, 0f, Vector3.Zero, 1f).SpecularScale);
    }

    private static Vector3 Round(Vector3 v) => new(MathF.Round(v.X, 4) + 0f, MathF.Round(v.Y, 4) + 0f, MathF.Round(v.Z, 4) + 0f);
}
