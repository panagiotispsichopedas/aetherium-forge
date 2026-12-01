using System.Numerics;
using AetheriumForge.Rendering.Lighting;

namespace AetheriumForge.Core.Tests.Rendering;

public sealed class LightGizmoMathTests
{
    [Fact]
    public void FromPoint_Center_IsZenithAndKeepsAzimuth()
    {
        var (azimuth, elevation) = LightGizmoMath.FromPoint(Vector2.Zero, viewYawDegrees: 10f, currentAzimuthDegrees: 42f);

        Assert.Equal((42f, 90f), (azimuth, elevation));
    }

    [Fact]
    public void FromPoint_BottomOfRim_IsHorizonBehindTheCamera()
    {
        // The camera looks along its yaw, so the light behind it (front lighting) is at yaw + 180.
        var (azimuth, elevation) = LightGizmoMath.FromPoint(new Vector2(0f, 1f), viewYawDegrees: -60f, currentAzimuthDegrees: 0f);

        Assert.Equal((120f, 0f), (MathF.Round(azimuth, 3), MathF.Round(elevation, 3)));
    }

    [Fact]
    public void FromPoint_TopOfRim_IsTheViewDirection()
    {
        var (azimuth, _) = LightGizmoMath.FromPoint(new Vector2(0f, -1f), viewYawDegrees: 30f, currentAzimuthDegrees: 0f);

        Assert.Equal(30f, azimuth, 3);
    }

    [Fact]
    public void FromPoint_OutsideTheDisc_ClampsToHorizon()
    {
        var (_, elevation) = LightGizmoMath.FromPoint(new Vector2(3f, 4f), viewYawDegrees: 0f, currentAzimuthDegrees: 0f);

        Assert.Equal(0f, elevation, 3);
    }

    [Fact]
    public void FromPoint_HalfRadius_Is60DegreesUp()
    {
        // Orthographic view of the hemisphere: r = cos(elevation).
        var (_, elevation) = LightGizmoMath.FromPoint(new Vector2(0.5f, 0f), viewYawDegrees: 0f, currentAzimuthDegrees: 0f);

        Assert.Equal(60f, elevation, 3);
    }

    [Fact]
    public void FromPoint_RightOfCenter_IsCameraRight()
    {
        // Camera yaw 90 looks along +Y; its right is -X... the light to the screen right must be on the camera's right side.
        var (azimuth, _) = LightGizmoMath.FromPoint(new Vector2(1f, 0f), viewYawDegrees: 90f, currentAzimuthDegrees: 0f);
        var direction = LightMath.Direction(azimuth, 0f);
        var cameraRight = Vector3.Cross(LightMath.Direction(90f, 0f), Vector3.UnitZ);

        Assert.True(Vector3.Dot(direction, cameraRight) > 0.999f, $"{direction} vs {cameraRight}");
    }

    [Theory]
    [InlineData(150f, 40f, -60f)]
    [InlineData(-120f, 10f, 75f)]
    [InlineData(0f, 85f, 180f)]
    public void ToPoint_ThenFromPoint_RoundTrips(float azimuth, float elevation, float yaw)
    {
        var point = LightGizmoMath.ToPoint(azimuth, elevation, yaw);

        var (a, e) = LightGizmoMath.FromPoint(point, yaw, 0f);

        Assert.Equal((azimuth, elevation), (MathF.Round(a, 2), MathF.Round(e, 2)));
    }

    [Fact]
    public void ToPoint_BelowHorizon_IsDrawnOnTheRim()
    {
        Assert.Equal(1f, LightGizmoMath.ToPoint(10f, -30f, 0f).Length(), 4);
    }

    [Theory]
    [InlineData(190f, -170f)]
    [InlineData(-190f, 170f)]
    [InlineData(540f, 180f)]
    public void WrapDegrees_OutOfRange_WrapsToPlusMinus180(float input, float expected)
    {
        Assert.Equal(MathF.Abs(expected), MathF.Abs(LightMath.WrapDegrees(input)), 3);
    }
}
