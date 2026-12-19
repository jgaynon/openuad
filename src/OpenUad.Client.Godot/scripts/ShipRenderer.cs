using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Assets;

namespace OpenUad.Client.Godot;

/// <summary>
/// Turns <see cref="ShipModel"/> and <see cref="OutfittedShip"/> into Godot nodes with the game's own materials.
/// Meshes, materials and textures are cached, so drawing the same turret four times decodes it once.
/// </summary>
public sealed class ShipRenderer
{
    // Reproduces the parts of Unity's Standard shader these materials use: tinted albedo, "multiply x2"
    // detail, AG-packed normal maps and metallic/smoothness maps. Meshes carry no tangents, so the
    // tangent frame is derived per pixel.
    private const string ShaderCode = @"
shader_type spatial;
uniform vec4 tint : source_color = vec4(1.0);
uniform sampler2D main_tex : source_color, hint_default_white, repeat_enable, filter_linear_mipmap_anisotropic;
uniform vec4 main_st = vec4(1.0, 1.0, 0.0, 0.0);
uniform sampler2D detail_tex : source_color, repeat_enable, filter_linear_mipmap_anisotropic;
uniform vec4 detail_st = vec4(1.0, 1.0, 0.0, 0.0);
uniform bool has_detail = false;
uniform sampler2D normal_tex : repeat_enable, filter_linear_mipmap_anisotropic;
uniform float normal_scale = 1.0;
uniform bool has_normal = false;
uniform sampler2D metal_tex : repeat_enable, filter_linear_mipmap;
uniform bool has_metal = false;
uniform sampler2D ao_tex : hint_default_white, repeat_enable, filter_linear_mipmap;
uniform float metallic_value = 0.0;
uniform float smoothness_value = 0.5;

vec2 tile(vec2 uv, vec4 st) {
    vec2 u = vec2(uv.x, 1.0 - uv.y) * st.xy + st.zw;
    return vec2(u.x, 1.0 - u.y);
}

void fragment() {
    vec2 uv = tile(UV, main_st);
    vec3 color = tint.rgb * texture(main_tex, uv).rgb;
    if (has_detail) color *= texture(detail_tex, tile(UV, detail_st)).rgb * 4.59479;
    ALBEDO = clamp(color, 0.0, 1.0);
    float metallic = metallic_value;
    float smoothness = smoothness_value;
    if (has_metal) {
        vec4 mg = texture(metal_tex, uv);
        metallic = mg.r;
        smoothness *= mg.a;
    }
    METALLIC = metallic * 0.25; // the preview sky gives little to reflect
    ROUGHNESS = clamp(1.0 - smoothness, 0.08, 1.0);
    AO = mix(1.0, texture(ao_tex, uv).g, 0.7);
    if (has_normal) {
        vec4 packed = texture(normal_tex, uv);
        vec3 n;
        n.xy = (vec2(packed.r * packed.a, packed.g) * 2.0 - 1.0) * normal_scale;
        n.z = sqrt(max(0.0, 1.0 - dot(n.xy, n.xy)));
        vec3 dp1 = dFdx(VERTEX), dp2 = dFdy(VERTEX);
        vec2 u = vec2(uv.x, -uv.y);
        vec2 du1 = dFdx(u), du2 = dFdy(u);
        vec3 p2 = cross(dp2, NORMAL), p1 = cross(NORMAL, dp1);
        vec3 t = p2 * du1.x + p1 * du2.x;
        vec3 b = p2 * du1.y + p1 * du2.y;
        float m = max(dot(t, t), dot(b, b));
        if (m > 0.0) {
            float inv = inversesqrt(m);
            NORMAL = normalize(t * inv * n.x + b * inv * n.y + NORMAL * n.z);
        }
    }
}";

    private readonly UnityAssetsReader _reader;
    private readonly ShipModelBuilder _builder;
    private readonly Shader _shader = new() { Code = ShaderCode };
    private readonly Dictionary<(long Mesh, string Materials), ArrayMesh?> _meshes = new();
    private readonly Dictionary<long, Material> _materials = new();
    private readonly Dictionary<long, Texture2D?> _textures = new();
    private readonly Material _fallback = new StandardMaterial3D { AlbedoColor = new Color(0.45f, 0.47f, 0.5f), Roughness = 0.6f };

    public ShipRenderer(UnityAssetsReader reader, ShipModelBuilder builder)
    {
        _reader = reader;
        _builder = builder;
    }

    /// <summary>Hull pieces plus one child node per fitting, named after its mount, so turrets can be turned.</summary>
    public Node3D Build(OutfittedShip ship, out IReadOnlyList<(ShipFitting Fitting, Node3D Node)> fittings)
    {
        var root = new Node3D { Name = "Ship" };
        var list = new List<(ShipFitting, Node3D)>();
        try
        {
            AddPieces(root, ship.HullModel);
            foreach (var fitting in ship.Fittings)
            {
                var node = new Node3D { Transform = ToGodot(fitting.World) };
                root.AddChild(node);
                AddPieces(node, fitting.Model);
                list.Add((fitting, node));
            }
        }
        catch
        {
            root.Free(); // not in the scene yet, so nothing else would release it
            throw;
        }
        fittings = list;
        return root;
    }

    /// <summary>Metadata key holding a piece's node name in the source model.</summary>
    public const string PieceMeta = "piece";

    public void AddPieces(Node3D parent, ShipModel model)
    {
        foreach (var piece in model.Pieces)
        {
            if (GetMesh(piece) is not { } mesh) continue;
            var instance = new MeshInstance3D { Mesh = mesh, Transform = ToGodot(piece.World) };
            // The model's own node name, so a battle can find parts such as barrels to move.
            instance.SetMeta(PieceMeta, piece.NodeName);
            parent.AddChild(instance);
        }
    }

    /// <summary>Converts a row-vector, left-handed Unity matrix by mirroring X on both sides.</summary>
    public static Transform3D ToGodot(System.Numerics.Matrix4x4 m) => new(
        new Basis(new Vector3(m.M11, -m.M12, -m.M13), new Vector3(-m.M21, m.M22, m.M23), new Vector3(-m.M31, m.M32, m.M33)),
        new Vector3(-m.M41, m.M42, m.M43));

    private ArrayMesh? GetMesh(ModelPiece piece)
    {
        var key = (piece.MeshPathId, string.Join(',', piece.Materials));
        if (_meshes.TryGetValue(key, out var cached)) return cached;
        ArrayMesh? mesh = null;
        if (_builder.GetMesh(piece.MeshPathId) is { } source)
        {
            mesh = BuildArrayMesh(source.ToGodotSpace());
            for (int s = 0, slot = 0; s < (source.SubMeshes?.Count ?? 1); s++)
            {
                if (source.SubMeshes is { } subs && subs[s].IndexCount < 3) continue;
                // With more submeshes than materials, Unity leaves the extra ones undrawn; a visible fallback is safer here.
                mesh.SurfaceSetMaterial(slot++, s < piece.Materials.Count ? GetMaterial(piece.Materials[s]) : _fallback);
            }
        }
        _meshes[key] = mesh;
        return mesh;
    }

    /// <summary>One surface per non-empty submesh, sharing the vertex arrays.</summary>
    public static ArrayMesh BuildArrayMesh(UnityMeshData data)
    {
        var vertices = data.Vertices.Select(v => new Vector3(v.X, v.Y, v.Z)).ToArray();
        var normals = data.Normals.Length == vertices.Length ? data.Normals.Select(v => new Vector3(v.X, v.Y, v.Z)).ToArray() : null;
        var uvs = data.Uvs?.Length == vertices.Length ? data.Uvs.Select(v => new Vector2(v.X, v.Y)).ToArray() : null;
        IReadOnlyList<UnitySubMesh> subs = data.SubMeshes is { Count: > 0 } s ? s : new[] { new UnitySubMesh(0, data.Indices.Length) };

        var mesh = new ArrayMesh();
        foreach (var sub in subs)
        {
            if (sub.IndexCount < 3) continue;
            // Keep only the vertices this surface uses; otherwise each surface would upload the whole mesh.
            var map = new Dictionary<int, int>();
            var order = new List<int>();
            var indices = new int[sub.IndexCount];
            for (int i = 0; i < indices.Length; i++)
            {
                int old = data.Indices[sub.IndexStart + i];
                if (!map.TryGetValue(old, out int fresh))
                {
                    map[old] = fresh = order.Count;
                    order.Add(old);
                }
                indices[i] = fresh;
            }
            var arrays = new global::Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = order.Select(i => vertices[i]).ToArray();
            if (normals is not null) arrays[(int)Mesh.ArrayType.Normal] = order.Select(i => normals[i]).ToArray();
            if (uvs is not null) arrays[(int)Mesh.ArrayType.TexUV] = order.Select(i => uvs[i]).ToArray();
            arrays[(int)Mesh.ArrayType.Index] = indices;
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        }
        return mesh;
    }

    private Material GetMaterial(long pathId)
    {
        if (_materials.TryGetValue(pathId, out var cached)) return cached;
        Material result = _fallback;
        if (_reader.TryGetMaterialByPathId(pathId, out var entry))
        {
            try
            {
                result = Convert(_reader.ReadMaterial(entry));
            }
            catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or ArgumentException)
            {
                GD.PushWarning($"Material '{entry.Name}' cannot be read: {ex.Message}");
            }
        }
        _materials[pathId] = result;
        return result;
    }

    private Material Convert(UnityMaterialData data)
    {
        var m = new ShaderMaterial { Shader = _shader };
        var c = data.GetColor("_Color") ?? new UnityColor(1, 1, 1, 1);
        m.SetShaderParameter("tint", new Color(c.R, c.G, c.B, c.A));
        if (Slot(data, "_MainTex") is { } main)
        {
            m.SetShaderParameter("main_tex", main.Texture);
            m.SetShaderParameter("main_st", main.Tiling);
        }
        else if (data.GetTexture("_MainTex") is { } st)
        {
            // Unity tiles every primary map by the main texture's settings, even when that texture is empty.
            m.SetShaderParameter("main_st", new Vector4(st.ScaleX, st.ScaleY, st.OffsetX, st.OffsetY));
        }
        if (data.ShaderKeywords.Contains("_DETAIL_MULX2") && Slot(data, "_DetailAlbedoMap") is { } detail)
        {
            m.SetShaderParameter("detail_tex", detail.Texture);
            m.SetShaderParameter("detail_st", detail.Tiling);
            m.SetShaderParameter("has_detail", true);
        }
        if (data.ShaderKeywords.Contains("_NORMALMAP") && Slot(data, "_BumpMap") is { } normal)
        {
            m.SetShaderParameter("normal_tex", normal.Texture);
            m.SetShaderParameter("normal_scale", data.GetFloat("_BumpScale", 1f));
            m.SetShaderParameter("has_normal", true);
        }
        bool hasMetal = data.ShaderKeywords.Contains("_METALLICGLOSSMAP");
        if (hasMetal && Slot(data, "_MetallicGlossMap") is { } metal)
        {
            m.SetShaderParameter("metal_tex", metal.Texture);
            m.SetShaderParameter("has_metal", true);
        }
        if (Slot(data, "_OcclusionMap") is { } ao) m.SetShaderParameter("ao_tex", ao.Texture);
        m.SetShaderParameter("metallic_value", data.GetFloat("_Metallic", 0f));
        m.SetShaderParameter("smoothness_value", data.GetFloat(hasMetal ? "_GlossMapScale" : "_Glossiness", 0.5f));
        return m;
    }

    private (Texture2D Texture, Vector4 Tiling)? Slot(UnityMaterialData data, string name) =>
        data.GetTexture(name) is { TexturePathId: not 0 } slot && GetTexture(slot.TexturePathId) is { } texture
            ? (texture, new Vector4(slot.ScaleX, slot.ScaleY, slot.OffsetX, slot.OffsetY))
            : null;

    private Texture2D? GetTexture(long pathId)
    {
        if (_textures.TryGetValue(pathId, out var cached)) return cached;
        Texture2D? result = null;
        if (_reader.TryGetTextureByPathId(pathId, out var entry))
        {
            try
            {
                var t = _reader.ReadTexture(entry);
                if (t.IsSupportedFormat && t.Rgba32Pixels.Length == t.Width * t.Height * 4)
                {
                    var image = Image.CreateFromData(t.Width, t.Height, false, Image.Format.Rgba8, t.Rgba32Pixels);
                    image.GenerateMipmaps();
                    result = ImageTexture.CreateFromImage(image);
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or NotSupportedException or ArgumentException)
            {
                GD.PushWarning($"Texture '{entry.Name}' cannot be read: {ex.Message}");
            }
        }
        _textures[pathId] = result;
        return result;
    }
}
