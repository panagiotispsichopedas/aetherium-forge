using System.Numerics;
using AetheriumForge.Rendering.Cameras;

namespace AetheriumForge.Core.Tests.Rendering;

public sealed class OrbitCameraTests
{
    [Fact]
    public void Orbit_DragRight_DecreasesYawByDegreesPerPixel()
    {
        var camera = new OrbitCamera { Yaw = 0f };

        camera.Orbit(10f, 0f);

        Assert.Equal(-10f * OrbitCamera.OrbitDegreesPerPixel, camera.Yaw, 4);
    }

    [Fact]
    public void Orbit_LargeVerticalDrag_ClampsPitch()
    {
        var camera = new OrbitCamera();

        camera.Orbit(0f, 10_000f);

        Assert.Equal(OrbitCamera.MaxPitch, camera.Pitch);
    }

    [Fact]
    public void Orbit_AnyDrag_KeepsDistanceToTarget()
    {
        var camera = new OrbitCamera { Target = new Vector3(1, 2, 3), Distance = 7f };

        camera.Orbit(123f, -45f);

        Assert.Equal(7f, Vector3.Distance(camera.Position, camera.Target), 3);
    }

    [Fact]
    public void Orbit_FullTurn_WrapsYawIntoRange()
    {
        var camera = new OrbitCamera { Yaw = 170f };

        camera.Orbit(-20f / OrbitCamera.OrbitDegreesPerPixel, 0f);

        Assert.Equal(-170f, camera.Yaw, 3);
    }

    [Fact]
    public void FrameBounds_Box_TargetsCentre()
    {
        var camera = new OrbitCamera();

        camera.FrameBounds(new Vector3(-1, 2, 0), new Vector3(3, 6, 10), aspect: 1.5f);

        Assert.Equal(new Vector3(1, 4, 5), camera.Target);
    }

    [Fact]
    public void FrameBounds_Box_BoundingSphereFitsNarrowerFieldOfView()
    {
        var camera = new OrbitCamera { FieldOfViewY = 40f };
        var min = new Vector3(-10, -10, -10);
        var max = new Vector3(10, 10, 10);
        var radius = Vector3.Distance(min, max) / 2f;

        camera.FrameBounds(min, max, aspect: 0.5f);

        // Portrait: the horizontal half-angle is the narrower one; the sphere's angular radius must fit inside it.
        var halfX = MathF.Atan(MathF.Tan(20f * MathF.PI / 180f) * 0.5f);
        var angularRadius = MathF.Asin(radius / camera.Distance);
        Assert.True(angularRadius < halfX, $"sphere {angularRadius} rad does not fit {halfX} rad");
    }

    [Fact]
    public void Reset_AfterOrbitAndPan_RestoresDefaultView()
    {
        var camera = new OrbitCamera();
        camera.FrameBounds(Vector3.Zero, new Vector3(2, 2, 2), 1f);
        var framedDistance = camera.Distance;
        camera.Orbit(50f, 20f);
        camera.Pan(30f, 10f, 600f);
        camera.Zoom(3f);

        camera.Reset(1f);

        Assert.Equal((OrbitCamera.DefaultYaw, OrbitCamera.DefaultPitch, Vector3.One, framedDistance), (camera.Yaw, camera.Pitch, camera.Target, camera.Distance));
    }

    [Fact]
    public void Pan_DragRight_MovesTargetAgainstRightVector()
    {
        var camera = new OrbitCamera { Distance = 10f };
        var right = camera.Right;

        camera.Pan(100f, 0f, 500f);

        Assert.True(Vector3.Dot(camera.Target, right) < 0f);
    }

    [Fact]
    public void Zoom_ManyNotchesIn_ClampsToMinimumDistance()
    {
        var camera = new OrbitCamera();
        camera.FrameBounds(new Vector3(-1), new Vector3(1), 1f);

        camera.Zoom(1000f);

        Assert.Equal(camera.FramedRadius * OrbitCamera.MinDistanceFactor, camera.Distance, 4);
    }

    [Fact]
    public void GetProjectionMatrix_PointsOnClipPlanes_MapToOpenGlDepthRange()
    {
        var camera = new OrbitCamera();
        camera.FrameBounds(new Vector3(-1), new Vector3(1), 1f);
        var projection = camera.GetProjectionMatrix(1f);

        var near = Vector4.Transform(new Vector4(0, 0, -camera.NearPlane, 1), projection);
        var far = Vector4.Transform(new Vector4(0, 0, -camera.FarPlane, 1), projection);

        Assert.Equal((-1f, 1f), (MathF.Round(near.Z / near.W, 4), MathF.Round(far.Z / far.W, 4)));
    }

    [Fact]
    public void GetViewMatrix_Target_IsInFrontOfCamera()
    {
        var camera = new OrbitCamera { Target = new Vector3(5, 5, 5), Distance = 4f, Yaw = 33f, Pitch = -12f };

        var target = Vector3.Transform(camera.Target, camera.GetViewMatrix());

        // Right-handed view space looks down -Z.
        Assert.Equal(new Vector3(0, 0, -4f), new Vector3(MathF.Round(target.X, 3), MathF.Round(target.Y, 3), MathF.Round(target.Z, 3)));
    }
}
