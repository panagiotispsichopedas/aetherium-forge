using System.Numerics;
using AetheriumForge.Rendering.Lighting;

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

        Assert.Equal((false, false, 0f, 0f), (rig.Torch.Enabled, rig.LightFollowsCamera, rig.ExposureStops, rig.AutoOrbitDegreesPerSecond));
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
            Assert.True(rig.Key.TemperatureKelvin is >= 1500f and <= 12000f, name);
            Assert.True(rig.Key.Intensity >= 0f && rig.Ambient.Intensity >= 0f && rig.Torch.Intensity >= 0f && rig.Torch.Radius > 0f, name);
        }
    }

    [Fact]
    public void Presets_TorchlitDungeon_HasTorchOn()
    {
        Assert.True(LightRig.Presets.Single(p => p.Name == "Torchlit dungeon").Rig.Torch.Enabled);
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
    public void GetPosition_Offset_ScalesByMeshRadius()
    {
        var torch = LightRig.Default.Torch with { Offset = new Vector3(1, 0, 2) };

        Assert.Equal(new Vector3(15, 5, 25), torch.GetPosition(new Vector3(5, 5, 5), 10f));
    }
}
