using System.Numerics;

namespace AetheriumForge.Rendering.Cameras;

/// <summary>
/// An orbit camera around a target point in a Z-up world (Skyrim's convention). Holds no GL state, so it is unit-testable.
/// </summary>
public sealed class OrbitCamera
{
    /// <summary>The default yaw in degrees (the camera sits on the +Y side, where Skyrim meshes face, a little to the left).</summary>
    public const float DefaultYaw = -60f;

    /// <summary>The default pitch in degrees (slightly from above).</summary>
    public const float DefaultPitch = 20f;

    /// <summary>The pitch limit in degrees; keeps the view vector away from the up axis.</summary>
    public const float MaxPitch = 89f;

    /// <summary>The smallest orbit distance, as a fraction of the framed radius.</summary>
    public const float MinDistanceFactor = 0.05f;

    /// <summary>The largest orbit distance, as a multiple of the framed radius.</summary>
    public const float MaxDistanceFactor = 50f;

    /// <summary>Degrees of orbit per pixel of drag.</summary>
    public const float OrbitDegreesPerPixel = 0.4f;

    /// <summary>Zoom factor per wheel notch.</summary>
    public const float ZoomPerNotch = 0.85f;

    private Vector3 _framedCenter;
    private float _framedRadius = 1f;

    /// <summary>Gets or sets the point the camera orbits around.</summary>
    public Vector3 Target { get; set; }

    /// <summary>Gets or sets the distance from the target.</summary>
    public float Distance { get; set; } = 3f;

    /// <summary>Gets or sets the yaw in degrees (rotation around +Z; 0 looks along +X from -X).</summary>
    public float Yaw { get; set; } = DefaultYaw;

    /// <summary>Gets or sets the pitch in degrees (positive looks down from above).</summary>
    public float Pitch { get; set; } = DefaultPitch;

    /// <summary>Gets or sets the vertical field of view in degrees.</summary>
    public float FieldOfViewY { get; set; } = 40f;

    /// <summary>Gets the radius the camera was last framed to (scales pan speed, clip planes and zoom limits).</summary>
    public float FramedRadius => _framedRadius;

    /// <summary>Gets the camera position in world space.</summary>
    public Vector3 Position => Target - (Forward * Distance);

    /// <summary>Gets the unit view direction (from the camera towards the target).</summary>
    public Vector3 Forward
    {
        get
        {
            var yaw = DegreesToRadians(Yaw);
            var pitch = DegreesToRadians(Pitch);

            // Positive pitch looks down, so the view vector's Z is negative.
            return Vector3.Normalize(new Vector3(MathF.Cos(pitch) * MathF.Cos(yaw), MathF.Cos(pitch) * MathF.Sin(yaw), -MathF.Sin(pitch)));
        }
    }

    /// <summary>Gets the unit right vector of the view.</summary>
    public Vector3 Right => Vector3.Normalize(Vector3.Cross(Forward, Vector3.UnitZ));

    /// <summary>Gets the unit up vector of the view.</summary>
    public Vector3 Up => Vector3.Cross(Right, Forward);

    /// <summary>Gets the near clip plane distance.</summary>
    public float NearPlane => MathF.Max(Distance - (_framedRadius * 4f), _framedRadius * 0.01f);

    /// <summary>Gets the far clip plane distance.</summary>
    public float FarPlane => Distance + (_framedRadius * 4f);

    /// <summary>Orbits by a mouse drag.</summary>
    /// <param name="deltaX">Horizontal drag in pixels (right is positive).</param>
    /// <param name="deltaY">Vertical drag in pixels (down is positive).</param>
    public void Orbit(float deltaX, float deltaY)
    {
        Yaw = WrapDegrees(Yaw - (deltaX * OrbitDegreesPerPixel));
        Pitch = Math.Clamp(Pitch + (deltaY * OrbitDegreesPerPixel), -MaxPitch, MaxPitch);
    }

    /// <summary>Pans the target in the view plane so that the point under the cursor follows it.</summary>
    /// <param name="deltaX">Horizontal drag in pixels.</param>
    /// <param name="deltaY">Vertical drag in pixels.</param>
    /// <param name="viewportHeight">Viewport height in pixels (at least 1).</param>
    public void Pan(float deltaX, float deltaY, float viewportHeight)
    {
        // World units per pixel at the target's depth.
        var unitsPerPixel = 2f * Distance * MathF.Tan(DegreesToRadians(FieldOfViewY) / 2f) / MathF.Max(viewportHeight, 1f);
        Target += ((-deltaX * Right) + (deltaY * Up)) * unitsPerPixel;
    }

    /// <summary>Zooms towards or away from the target.</summary>
    /// <param name="wheelNotches">Wheel notches; positive zooms in.</param>
    public void Zoom(float wheelNotches)
    {
        var distance = Distance * MathF.Pow(ZoomPerNotch, wheelNotches);
        Distance = Math.Clamp(distance, _framedRadius * MinDistanceFactor, _framedRadius * MaxDistanceFactor);
    }

    /// <summary>
    /// Frames an axis-aligned box: targets its centre and moves back until its bounding sphere fits the narrower field of view. Yaw and
    /// pitch are kept.
    /// </summary>
    /// <param name="boundsMin">Minimum corner.</param>
    /// <param name="boundsMax">Maximum corner.</param>
    /// <param name="aspect">Viewport width / height.</param>
    public void FrameBounds(Vector3 boundsMin, Vector3 boundsMax, float aspect)
    {
        _framedCenter = (boundsMin + boundsMax) / 2f;
        _framedRadius = MathF.Max(Vector3.Distance(boundsMin, boundsMax) / 2f, 1e-3f);
        Target = _framedCenter;
        Distance = FitDistance(_framedRadius, FieldOfViewY, aspect);
    }

    /// <summary>Resets yaw and pitch to the defaults and re-frames the last framed bounds.</summary>
    /// <param name="aspect">Viewport width / height.</param>
    public void Reset(float aspect)
    {
        Yaw = DefaultYaw;
        Pitch = DefaultPitch;
        Target = _framedCenter;
        Distance = FitDistance(_framedRadius, FieldOfViewY, aspect);
    }

    /// <summary>Gets the view matrix (System.Numerics row-vector convention; upload without transposing).</summary>
    /// <returns>The view matrix.</returns>
    public Matrix4x4 GetViewMatrix() => Matrix4x4.CreateLookAt(Position, Target, Vector3.UnitZ);

    /// <summary>Gets the projection matrix for OpenGL clip space (z in -1..1).</summary>
    /// <param name="aspect">Viewport width / height.</param>
    /// <returns>The projection matrix.</returns>
    public Matrix4x4 GetProjectionMatrix(float aspect)
    {
        var near = NearPlane;
        var far = FarPlane;
        var f = 1f / MathF.Tan(DegreesToRadians(FieldOfViewY) / 2f);

        // Right-handed, OpenGL depth range (System.Numerics' own perspective helper targets 0..1).
        return new Matrix4x4(
            f / MathF.Max(aspect, 1e-4f), 0, 0, 0,
            0, f, 0, 0,
            0, 0, (far + near) / (near - far), -1,
            0, 0, 2f * far * near / (near - far), 0);
    }

    /// <summary>Gets the distance at which a sphere of <paramref name="radius"/> fits the view.</summary>
    /// <param name="radius">Sphere radius.</param>
    /// <param name="fieldOfViewY">Vertical field of view in degrees.</param>
    /// <param name="aspect">Viewport width / height.</param>
    /// <returns>The distance from the sphere centre.</returns>
    public static float FitDistance(float radius, float fieldOfViewY, float aspect)
    {
        var halfY = DegreesToRadians(fieldOfViewY) / 2f;
        var halfX = MathF.Atan(MathF.Tan(halfY) * MathF.Max(aspect, 1e-4f));
        var half = MathF.Min(halfX, halfY);

        // 5 % margin around the sphere.
        return radius * 1.05f / MathF.Sin(half);
    }

    private static float DegreesToRadians(float degrees) => degrees * MathF.PI / 180f;

    private static float WrapDegrees(float degrees)
    {
        var wrapped = degrees % 360f;
        return wrapped switch
        {
            > 180f => wrapped - 360f,
            <= -180f => wrapped + 360f,
            _ => wrapped,
        };
    }
}
