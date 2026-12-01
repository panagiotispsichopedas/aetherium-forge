namespace AetheriumForge.Rendering.Gl;

/// <summary>
/// The GL ES 3.0 enum values the viewport uses.
/// </summary>
internal static class GlConstants
{
    public const int DepthBufferBit = 0x0100;
    public const int ColorBufferBit = 0x4000;
    public const int Triangles = 0x0004;
    public const int Less = 0x0201;
    public const int Lequal = 0x0203;
    public const int SrcAlpha = 0x0302;
    public const int OneMinusSrcAlpha = 0x0303;
    public const int Back = 0x0405;
    public const int Ccw = 0x0901;
    public const int CullFace = 0x0B44;
    public const int DepthTest = 0x0B71;
    public const int Blend = 0x0BE2;
    public const int ScissorTest = 0x0C11;
    public const int UnpackAlignment = 0x0CF5;
    public const int Texture2D = 0x0DE1;
    public const int UnsignedByte = 0x1401;
    public const int UnsignedInt = 0x1405;
    public const int Float = 0x1406;
    public const int Rgba = 0x1908;
    public const int Vendor = 0x1F00;
    public const int Renderer = 0x1F01;
    public const int Version = 0x1F02;
    public const int Linear = 0x2601;
    public const int LinearMipmapLinear = 0x2703;
    public const int TextureMagFilter = 0x2800;
    public const int TextureMinFilter = 0x2801;
    public const int TextureWrapS = 0x2802;
    public const int TextureWrapT = 0x2803;
    public const int Repeat = 0x2901;
    public const int Texture0 = 0x84C0;
    public const int TextureMaxAnisotropy = 0x84FE;
    public const int MaxTextureMaxAnisotropy = 0x84FF;
    public const int ArrayBuffer = 0x8892;
    public const int ElementArrayBuffer = 0x8893;
    public const int StaticDraw = 0x88E4;
    public const int FragmentShader = 0x8B30;
    public const int VertexShader = 0x8B31;
    public const int Rgba8 = 0x8058;
    public const int Srgb8Alpha8 = 0x8C43;
    public const int ShadingLanguageVersion = 0x8B8C;
}
