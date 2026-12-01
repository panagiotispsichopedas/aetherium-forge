using Avalonia.OpenGL;

namespace AetheriumForge.Rendering.Gl;

/// <summary>
/// GL ES 3.0 entry points that Avalonia's <see cref="GlInterface"/> does not wrap, loaded through its <c>GetProcAddress</c>.
/// </summary>
internal sealed unsafe class GlExtras
{
    private readonly delegate* unmanaged<int, void> _generateMipmap;
    private readonly delegate* unmanaged<int, float, float, float, void> _uniform3F;
    private readonly delegate* unmanaged<int, float, float, void> _uniform2F;
    private readonly delegate* unmanaged<int, void> _cullFace;
    private readonly delegate* unmanaged<int, void> _frontFace;
    private readonly delegate* unmanaged<int, int, void> _blendFunc;
    private readonly delegate* unmanaged<int, int, void> _pixelStorei;
    private readonly delegate* unmanaged<int, int, float, void> _texParameterf;
    private readonly delegate* unmanaged<int, void> _disableVertexAttribArray;
    private readonly delegate* unmanaged<int, int, int, void> _drawArrays;

    /// <summary>
    /// Initializes a new instance of the <see cref="GlExtras"/> class.
    /// </summary>
    /// <param name="gl">The context's GL interface.</param>
    /// <exception cref="InvalidOperationException">An entry point is missing.</exception>
    public GlExtras(GlInterface gl)
    {
        _generateMipmap = (delegate* unmanaged<int, void>)Load(gl, "glGenerateMipmap");
        _uniform3F = (delegate* unmanaged<int, float, float, float, void>)Load(gl, "glUniform3f");
        _uniform2F = (delegate* unmanaged<int, float, float, void>)Load(gl, "glUniform2f");
        _cullFace = (delegate* unmanaged<int, void>)Load(gl, "glCullFace");
        _frontFace = (delegate* unmanaged<int, void>)Load(gl, "glFrontFace");
        _blendFunc = (delegate* unmanaged<int, int, void>)Load(gl, "glBlendFunc");
        _pixelStorei = (delegate* unmanaged<int, int, void>)Load(gl, "glPixelStorei");
        _texParameterf = (delegate* unmanaged<int, int, float, void>)Load(gl, "glTexParameterf");
        _disableVertexAttribArray = (delegate* unmanaged<int, void>)Load(gl, "glDisableVertexAttribArray");
        _drawArrays = (delegate* unmanaged<int, int, int, void>)Load(gl, "glDrawArrays");
    }

    /// <summary>glGenerateMipmap.</summary>
    /// <param name="target">Texture target.</param>
    public void GenerateMipmap(int target) => _generateMipmap(target);

    /// <summary>glUniform3f.</summary>
    /// <param name="location">Uniform location.</param>
    /// <param name="x">X.</param>
    /// <param name="y">Y.</param>
    /// <param name="z">Z.</param>
    public void Uniform3F(int location, float x, float y, float z) => _uniform3F(location, x, y, z);

    /// <summary>glUniform2f.</summary>
    /// <param name="location">Uniform location.</param>
    /// <param name="x">X.</param>
    /// <param name="y">Y.</param>
    public void Uniform2F(int location, float x, float y) => _uniform2F(location, x, y);

    /// <summary>glCullFace.</summary>
    /// <param name="mode">Face.</param>
    public void CullFace(int mode) => _cullFace(mode);

    /// <summary>glFrontFace.</summary>
    /// <param name="mode">Winding.</param>
    public void FrontFace(int mode) => _frontFace(mode);

    /// <summary>glBlendFunc.</summary>
    /// <param name="source">Source factor.</param>
    /// <param name="destination">Destination factor.</param>
    public void BlendFunc(int source, int destination) => _blendFunc(source, destination);

    /// <summary>glPixelStorei.</summary>
    /// <param name="name">Parameter.</param>
    /// <param name="value">Value.</param>
    public void PixelStorei(int name, int value) => _pixelStorei(name, value);

    /// <summary>glTexParameterf.</summary>
    /// <param name="target">Texture target.</param>
    /// <param name="name">Parameter.</param>
    /// <param name="value">Value.</param>
    public void TexParameterF(int target, int name, float value) => _texParameterf(target, name, value);

    /// <summary>glDisableVertexAttribArray.</summary>
    /// <param name="index">Attribute index.</param>
    public void DisableVertexAttribArray(int index) => _disableVertexAttribArray(index);

    /// <summary>glDrawArrays.</summary>
    /// <param name="mode">Primitive mode.</param>
    /// <param name="first">First vertex.</param>
    /// <param name="count">Vertex count.</param>
    public void DrawArrays(int mode, int first, int count) => _drawArrays(mode, first, count);

    private static void* Load(GlInterface gl, string name)
    {
        var address = gl.GetProcAddress(name);
        return address == IntPtr.Zero ? throw new InvalidOperationException($"GL entry point {name} is not available.") : (void*)address;
    }
}
