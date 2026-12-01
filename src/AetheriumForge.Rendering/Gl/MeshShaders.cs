namespace AetheriumForge.Rendering.Gl;

/// <summary>
/// GLSL ES 3.0 shaders of the viewport: a simplified Skyrim <c>BSLightingShader</c> (diffuse × (ambient + N·L), Blinn-Phong specular
/// masked by the normal map alpha, emissive, alpha test / blend) with linear-space lighting, sRGB output and the before/after split.
/// </summary>
internal static class MeshShaders
{
    /// <summary>Attribute locations (match <see cref="Geometry.GpuMeshData"/>).</summary>
    public const int PositionLocation = 0;

    /// <summary>Normal attribute location.</summary>
    public const int NormalLocation = 1;

    /// <summary>Tangent attribute location.</summary>
    public const int TangentLocation = 2;

    /// <summary>UV attribute location.</summary>
    public const int TexCoordLocation = 3;

    /// <summary>Vertex colour attribute location.</summary>
    public const int ColorLocation = 4;

    /// <summary>The vertex shader.</summary>
    public const string Vertex = """
        #version 300 es
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec4 aTangent;
        layout(location = 3) in vec2 aTexCoord;
        layout(location = 4) in vec4 aColor;

        uniform mat4 uViewProjection;
        uniform mat4 uModel;

        out vec3 vPosition;
        out vec3 vNormal;
        out vec4 vTangent;
        out vec2 vTexCoord;
        out vec4 vColor;

        void main()
        {
            // Meshes arrive flattened to model space; uModel turns the object about its centre ("turn the object" drags, M9d) and is
            // the identity otherwise. Lighting happens in world space, so a turned object moves under lights that stay put.
            vec4 world = uModel * vec4(aPosition, 1.0);
            mat3 rotation = mat3(uModel);
            vPosition = world.xyz;
            vNormal = rotation * aNormal;
            vTangent = vec4(rotation * aTangent.xyz, aTangent.w);
            vTexCoord = aTexCoord;
            vColor = aColor;
            gl_Position = uViewProjection * world;
        }
        """;

    /// <summary>The background vertex shader: one full-screen triangle from gl_VertexID, no attributes.</summary>
    public const string BackgroundVertex = """
        #version 300 es
        out float vHeight;

        void main()
        {
            vec2 p = vec2(float((gl_VertexID << 1) & 2), float(gl_VertexID & 2));
            vHeight = p.y;
            gl_Position = vec4(p * 2.0 - 1.0, 1.0, 1.0);
        }
        """;

    /// <summary>The background fragment shader: a vertical gradient between two sRGB colours.</summary>
    public const string BackgroundFragment = """
        #version 300 es
        precision mediump float;

        in float vHeight;
        uniform vec3 uBottom;
        uniform vec3 uTop;
        out vec4 fragColor;

        void main()
        {
            fragColor = vec4(mix(uBottom, uTop, clamp(vHeight, 0.0, 1.0)), 1.0);
        }
        """;

    /// <summary>The fragment shader.</summary>
    public const string Fragment = """
        #version 300 es
        precision highp float;

        in vec3 vPosition;
        in vec3 vNormal;
        in vec4 vTangent;
        in vec2 vTexCoord;
        in vec4 vColor;

        // Before (left of the split) and after (right) texture sets. Diffuse is uploaded as SRGB8_ALPHA8, so sampling linearises it.
        uniform sampler2D uDiffuseBefore;
        uniform sampler2D uNormalBefore;
        uniform sampler2D uGlowBefore;
        uniform sampler2D uDiffuseAfter;
        uniform sampler2D uNormalAfter;
        uniform sampler2D uGlowAfter;

        // Split position in framebuffer pixels: fragments with x below it use the before set.
        uniform float uSplitX;

        uniform vec3 uCameraPosition;
        uniform vec3 uKeyDirection;
        uniform vec3 uKeyRadiance;
        uniform vec3 uSkyColor;
        uniform vec3 uGroundColor;
        uniform vec3 uTorchPosition;
        uniform vec3 uTorchRadiance;
        uniform float uTorchRadius;
        uniform float uExposure;

        uniform vec3 uSpecularColor;
        uniform float uSpecularStrength;
        uniform float uGlossiness;
        uniform vec3 uEmissive;
        uniform int uHasGlow;
        uniform float uAlpha;
        uniform float uAlphaTest;
        uniform mat4 uModel;
        uniform int uModelSpaceNormals;
        uniform int uMsnSkyrimOrder;
        uniform int uGreenUp;
        uniform float uNormalStrength;
        uniform int uDebugView;

        out vec4 fragColor;

        vec3 linearToSrgb(vec3 c)
        {
            c = clamp(c, 0.0, 1.0);
            vec3 low = c * 12.92;
            vec3 high = 1.055 * pow(c, vec3(1.0 / 2.4)) - 0.055;
            return mix(low, high, step(vec3(0.0031308), c));
        }

        float torchAttenuation(float distance, float radius)
        {
            float ratio = distance / max(radius, 1e-4);
            float r2 = ratio * ratio;
            float window = clamp(1.0 - r2 * r2, 0.0, 1.0);
            return window * window / (1.0 + r2 * 4.0);
        }

        void main()
        {
            // Sample both sets unconditionally (keeps derivatives and mip selection uniform), then pick per pixel.
            float after = step(uSplitX, gl_FragCoord.x);
            vec4 diffuse = mix(texture(uDiffuseBefore, vTexCoord), texture(uDiffuseAfter, vTexCoord), after);
            vec4 normalSample = mix(texture(uNormalBefore, vTexCoord), texture(uNormalAfter, vTexCoord), after);
            vec3 glow = mix(texture(uGlowBefore, vTexCoord).rgb, texture(uGlowAfter, vTexCoord).rgb, after);

            float alpha = diffuse.a * vColor.a * uAlpha;
            if (uAlphaTest >= 0.0 && alpha < uAlphaTest)
            {
                discard;
            }

            vec3 geometricNormal = normalize(vNormal);
            if (!gl_FrontFacing)
            {
                geometricNormal = -geometricNormal;
            }

            vec3 mapNormal = normalSample.rgb * 2.0 - 1.0;
            vec3 n;
            if (uModelSpaceNormals != 0)
            {
                // Skyrim _msn maps store X in red, Y in blue and Z in green (measured on vanilla bodies, M9c).
                vec3 modelNormal = normalize(mat3(uModel) * (uMsnSkyrimOrder != 0 ? mapNormal.rbg : mapNormal));
                modelNormal = gl_FrontFacing ? modelNormal : -modelNormal;
                n = normalize(mix(geometricNormal, modelNormal, uNormalStrength));
            }
            else
            {
                // The bitangent points along +V (down the image). Skyrim maps store +Y towards +V ("green down", DirectX); a
                // "green up" map stores +Y towards -V.
                if (uGreenUp != 0)
                {
                    mapNormal.y = -mapNormal.y;
                }

                // Preview-only strength: scale the slope, not the length.
                mapNormal.xy *= uNormalStrength;

                vec3 t = vTangent.xyz - geometricNormal * dot(geometricNormal, vTangent.xyz);
                t = dot(t, t) > 1e-10 ? normalize(t) : vec3(1.0, 0.0, 0.0);
                vec3 b = cross(geometricNormal, t) * (vTangent.w < 0.0 ? -1.0 : 1.0);
                n = normalize(mat3(t, b, geometricNormal) * mapNormal);
            }

            vec3 albedo = diffuse.rgb * vColor.rgb;
            vec3 v = normalize(uCameraPosition - vPosition);
            vec3 l = normalize(uKeyDirection);
            float nDotL = max(dot(n, l), 0.0);

            // Hemisphere ambient.
            vec3 ambient = mix(uGroundColor, uSkyColor, dot(n, vec3(0.0, 0.0, 1.0)) * 0.5 + 0.5);

            // Blinn-Phong; the specular mask is the normal map alpha, as in BSLightingShader.
            float specMask = normalSample.a * uSpecularStrength;
            vec3 h = normalize(l + v);
            float keySpec = nDotL > 0.0 ? pow(max(dot(n, h), 0.0), max(uGlossiness, 1.0)) : 0.0;

            vec3 toTorch = uTorchPosition - vPosition;
            float torchDistance = length(toTorch);
            vec3 tl = toTorch / max(torchDistance, 1e-4);
            float tDotL = max(dot(n, tl), 0.0);
            vec3 torch = uTorchRadiance * torchAttenuation(torchDistance, uTorchRadius);
            vec3 th = normalize(tl + v);
            float torchSpec = tDotL > 0.0 ? pow(max(dot(n, th), 0.0), max(uGlossiness, 1.0)) : 0.0;

            vec3 diffuseLight = ambient + uKeyRadiance * nDotL + torch * tDotL;
            vec3 specular = uSpecularColor * specMask * (uKeyRadiance * keySpec * nDotL + torch * torchSpec * tDotL);
            vec3 emissive = uEmissive * (uHasGlow != 0 ? glow : vec3(1.0));

            vec3 color = (albedo * diffuseLight + specular + emissive) * uExposure;

            if (uDebugView == 1)
            {
                color = n * 0.5 + 0.5;
            }
            else if (uDebugView == 2)
            {
                color = albedo;
            }
            else if (uDebugView == 3)
            {
                color = vec3(specMask);
            }

            fragColor = vec4(linearToSrgb(color), alpha);
        }
        """;
}
