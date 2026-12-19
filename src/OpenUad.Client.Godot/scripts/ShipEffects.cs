using System;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>
/// Particle effects that follow a ship: funnel smoke, the wake and fires. Particles live in world space, so smoke and foam
/// stay behind as the ship moves on.
/// </summary>
public static class ShipEffects
{
    private static readonly Vector3 Wind = new(1.2f, 0f, 0.5f);
    private static Texture2D? _puff;

    /// <summary>A soft round puff, drawn once and shared.</summary>
    private static Texture2D Puff => _puff ??= new GradientTexture2D
    {
        Width = 64,
        Height = 64,
        Fill = GradientTexture2D.FillEnum.Radial,
        FillFrom = new Vector2(0.5f, 0.5f),
        FillTo = new Vector2(0.5f, 0f),
        Gradient = new Gradient
        {
            Offsets = new[] { 0f, 0.55f, 1f },
            Colors = new[] { Colors.White, new Color(1f, 1f, 1f, 0.45f), new Color(1f, 1f, 1f, 0f) },
        },
    };

    private static GpuParticles3D Emitter(int amount, float lifetime, bool flat, bool additive, ParticleProcessMaterial process)
    {
        var material = new StandardMaterial3D
        {
            AlbedoTexture = Puff,
            VertexColorUseAsAlbedo = true,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = additive ? BaseMaterial3D.ShadingModeEnum.Unshaded : BaseMaterial3D.ShadingModeEnum.PerPixel,
            BlendMode = additive ? BaseMaterial3D.BlendModeEnum.Add : BaseMaterial3D.BlendModeEnum.Mix,
            BillboardMode = flat ? BaseMaterial3D.BillboardModeEnum.Disabled : BaseMaterial3D.BillboardModeEnum.Particles,
            BillboardKeepScale = true,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DisableReceiveShadows = true,
        };
        return new GpuParticles3D
        {
            Amount = amount,
            Lifetime = lifetime,
            LocalCoords = false,
            ProcessMaterial = process,
            DrawPass1 = new QuadMesh { Size = Vector2.One, Orientation = flat ? PlaneMesh.OrientationEnum.Y : PlaneMesh.OrientationEnum.Z, Material = material },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            // Trails reach far from the emitter, so never cull them by its own bounds.
            VisibilityAabb = new Aabb(new Vector3(-3000, -50, -3000), new Vector3(6000, 1200, 6000)),
        };
    }

    private static Gradient Fade(Color start, Color end) => new()
    {
        Offsets = new[] { 0f, 0.15f, 1f },
        Colors = new[] { start with { A = 0f }, start, end with { A = 0f } },
    };

    private static CurveTexture Curve(float from, float to)
    {
        var curve = new Curve { MaxValue = MathF.Max(1f, MathF.Max(from, to)) };
        curve.AddPoint(new Vector2(0f, from));
        curve.AddPoint(new Vector2(1f, to));
        return new CurveTexture { Curve = curve };
    }

    /// <summary>Coal smoke from a funnel top, scaled to the ship.</summary>
    public static GpuParticles3D FunnelSmoke(float size) => Emitter(40, 30f, flat: false, additive: false, new ParticleProcessMaterial
    {
        Direction = Vector3.Up,
        Spread = 8f,
        InitialVelocityMin = 3f,
        InitialVelocityMax = 5f,
        Gravity = Wind,
        DampingMin = 0.05f,
        DampingMax = 0.1f,
        ScaleMin = size,
        ScaleMax = size * 1.4f,
        ScaleCurve = Curve(0.6f, 6f),
        ColorRamp = new GradientTexture1D { Gradient = Fade(new Color(0.18f, 0.18f, 0.19f, 0.75f), new Color(0.45f, 0.46f, 0.48f, 0.3f)) },
    });

    /// <summary>A dense, low smoke screen that billows out where the ship has been and lingers.</summary>
    public static GpuParticles3D SmokeScreen(float beam) => Emitter(220, 45f, flat: false, additive: false, new ParticleProcessMaterial
    {
        EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
        EmissionBoxExtents = new Vector3(beam * 0.5f, 2f, beam),
        Direction = Vector3.Up,
        Spread = 70f,
        InitialVelocityMin = 0.5f,
        InitialVelocityMax = 2f,
        Gravity = Wind * 0.3f,
        DampingMin = 0.1f,
        DampingMax = 0.2f,
        ScaleMin = beam * 1.5f,
        ScaleMax = beam * 2.5f,
        ScaleCurve = Curve(0.5f, 4f),
        ColorRamp = new GradientTexture1D { Gradient = Fade(new Color(0.62f, 0.63f, 0.64f, 0.9f), new Color(0.8f, 0.81f, 0.82f, 0f)) },
    });

    private const float WakeLength = 900f;

    // Foam drawn on a flat strip behind the stern: a churned centre line and the two arms of a Kelvin wake. The foam is
    // sampled where it lies on the sea, so it stays put while the ship moves on.
    private const string WakeShader = """
        shader_type spatial;
        render_mode blend_mix, depth_draw_never, cull_disabled, shadows_disabled;

        uniform float half_beam = 10.0;
        uniform float travelled = 0.0;
        uniform float strength = 1.0;
        uniform float wake_length = 900.0;
        varying vec3 local_position;

        // An integer hash: the fract(sin(...)) kind loses precision once a ship has sailed some kilometres, and the
        // foam then breaks into square blocks.
        float hash(vec2 p) {
            uvec2 q = uvec2(ivec2(p));
            uint h = q.x * 1597334673u ^ q.y * 3812015801u;
            h = (h ^ (h >> 16u)) * 2246822519u;
            h ^= h >> 13u;
            return float(h) * (1.0 / 4294967295.0);
        }
        float noise(vec2 p) {
            vec2 i = floor(p), f = fract(p);
            vec2 u = f * f * (3.0 - 2.0 * f);
            return mix(mix(hash(i), hash(i + vec2(1, 0)), u.x), mix(hash(i + vec2(0, 1)), hash(i + vec2(1, 1)), u.x), u.y);
        }
        float foam(vec2 p) { return noise(p * 0.12) * 0.55 + noise(p * 0.37) * 0.3 + noise(p * 1.1) * 0.15; }

        void vertex() { local_position = VERTEX; }

        void fragment() {
            float behind = -local_position.z;
            float across = abs(local_position.x);
            if (behind < 0.0) discard;
            float age = behind / wake_length;
            vec2 sea = vec2(local_position.x, local_position.z + travelled);
            // Churned water spreads slowly from the stern.
            float centre_width = half_beam * (0.8 + age * 3.0);
            float centre = (1.0 - smoothstep(centre_width * 0.3, centre_width, across)) * pow(1.0 - age, 2.0);
            // Kelvin arms leave at about 19.5 degrees.
            float arm = half_beam * 0.6 + behind * 0.354;
            float d = (across - arm) / (2.0 + behind * 0.03);
            float arms = exp(-d * d) * pow(1.0 - age, 2.0) * 0.4;
            float f = max(centre, arms) * strength;
            float a = clamp(f * (foam(sea) * 1.8 - 0.45), 0.0, 1.0);
            if (a <= 0.003) discard;
            ALBEDO = vec3(0.86, 0.91, 0.93);
            ALPHA = a * 0.55;
            ROUGHNESS = 0.9;
        }
        """;

    /// <summary>The foam behind the stern. Drive it with <see cref="UpdateWake"/>.</summary>
    /// <summary>A flat circle of radius 1 on the sea, scaled to a weapon's reach and shown on the tactical overview.</summary>
    public static MeshInstance3D RangeRing(Color color)
    {
        const int Segments = 256;
        var points = new Vector3[Segments + 1];
        for (int i = 0; i <= Segments; i++)
        {
            float a = i * Mathf.Tau / Segments;
            points[i] = new Vector3(MathF.Cos(a), 0f, MathF.Sin(a));
        }
        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = points;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.LineStrip, arrays);
        return new MeshInstance3D
        {
            Mesh = mesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false,
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = color,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                // A line lying on the sea kilometres away fights the water for depth and breaks into dashes.
                NoDepthTest = true,
            },
        };
    }

    public static MeshInstance3D Wake(float beam, float sternZ)
    {
        var material = new ShaderMaterial { Shader = new Shader { Code = WakeShader } };
        material.SetShaderParameter("half_beam", beam * 0.5f);
        material.SetShaderParameter("wake_length", WakeLength);
        float width = beam * 2f + WakeLength * 0.8f;
        return new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(width, WakeLength * 2f) },
            MaterialOverride = material,
            // The plane's far half reaches behind the stern; its origin sits at the stern itself.
            Position = new Vector3(0f, 0.4f, sternZ),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
    }

    /// <summary>Feeds the wake how far the ship has travelled and how hard it is steaming (0 to 1).</summary>
    public static void UpdateWake(MeshInstance3D wake, float travelled, float strength)
    {
        var material = (ShaderMaterial)wake.MaterialOverride;
        material.SetShaderParameter("travelled", travelled);
        material.SetShaderParameter("strength", Math.Clamp(strength, 0f, 1f));
        wake.Visible = strength > 0.01f;
    }

    /// <summary>Lets an emitter start already full, as if it had been running for a while.</summary>
    public static void Prime(GpuParticles3D particles)
    {
        particles.Preprocess = particles.Lifetime * 0.6;
        particles.Restart();
    }

    /// <summary>White water thrown up and aside by the bow; its rate follows the ship's speed.</summary>
    public static GpuParticles3D BowWave(float beam) => Emitter(70, 2.2f, flat: false, additive: false, new ParticleProcessMaterial
    {
        EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
        EmissionBoxExtents = new Vector3(beam * 0.3f, 0.5f, 3f),
        Direction = new Vector3(0f, 1f, 0f),
        Spread = 50f,
        InitialVelocityMin = 3f,
        InitialVelocityMax = 6f,
        Gravity = new Vector3(0f, -9.81f, 0f),
        ScaleMin = beam * 0.2f,
        ScaleMax = beam * 0.35f,
        ScaleCurve = Curve(0.6f, 1.8f),
        ColorRamp = new GradientTexture1D { Gradient = Fade(new Color(0.94f, 0.96f, 0.98f, 0.85f), new Color(0.85f, 0.9f, 0.93f, 0.1f)) },
    });

    /// <summary>Flames and the black smoke above them.</summary>
    public static Node3D Fire(float size)
    {
        var root = new Node3D();
        root.AddChild(Emitter(24, 1.2f, flat: false, additive: true, new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = size * 0.4f,
            Direction = Vector3.Up,
            Spread = 15f,
            InitialVelocityMin = 2f,
            InitialVelocityMax = 5f,
            Gravity = Vector3.Up * 2f,
            ScaleMin = size * 0.6f,
            ScaleMax = size,
            ScaleCurve = Curve(1f, 0.3f),
            ColorRamp = new GradientTexture1D { Gradient = Fade(new Color(1f, 0.55f, 0.15f, 0.9f), new Color(0.8f, 0.2f, 0.05f, 0.4f)) },
        }));
        root.AddChild(Emitter(30, 20f, flat: false, additive: false, new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = size * 0.5f,
            Direction = Vector3.Up,
            Spread = 10f,
            InitialVelocityMin = 4f,
            InitialVelocityMax = 7f,
            Gravity = Wind,
            DampingMin = 0.05f,
            DampingMax = 0.1f,
            ScaleMin = size,
            ScaleMax = size * 1.5f,
            ScaleCurve = Curve(0.8f, 7f),
            ColorRamp = new GradientTexture1D { Gradient = Fade(new Color(0.07f, 0.065f, 0.06f, 0.85f), new Color(0.3f, 0.3f, 0.3f, 0.25f)) },
        }));
        return root;
    }

    // Soot drawn over the whole ship where its sections are damaged. Positions are taken back into the ship's own frame so
    // superstructure and turrets darken with the hull section beneath them.
    private const string ScorchShader = """
        shader_type spatial;
        render_mode blend_mix, depth_draw_never, cull_back, shadows_disabled;

        uniform mat4 ship_inverse;
        uniform float centers[10];
        uniform float scorch[10];
        uniform float span = 20.0;
        varying vec3 ship_position;

        // An integer hash: the fract(sin(...)) kind loses precision once a ship has sailed some kilometres, and the
        // foam then breaks into square blocks.
        float hash(vec2 p) {
            uvec2 q = uvec2(ivec2(p));
            uint h = q.x * 1597334673u ^ q.y * 3812015801u;
            h = (h ^ (h >> 16u)) * 2246822519u;
            h ^= h >> 13u;
            return float(h) * (1.0 / 4294967295.0);
        }
        float noise(vec2 p) {
            vec2 i = floor(p), f = fract(p);
            vec2 u = f * f * (3.0 - 2.0 * f);
            return mix(mix(hash(i), hash(i + vec2(1, 0)), u.x), mix(hash(i + vec2(0, 1)), hash(i + vec2(1, 1)), u.x), u.y);
        }

        void vertex() { ship_position = (ship_inverse * MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz; }

        void fragment() {
            float total = 0.0, weight = 0.0;
            for (int i = 0; i < 10; i++) {
                float d = (ship_position.z - centers[i]) / span;
                float w = exp(-d * d);
                total += scorch[i] * w;
                weight += w;
            }
            float amount = total / max(weight, 1e-4);
            vec2 q = vec2(ship_position.z + ship_position.x * 0.7, ship_position.y * 1.6);
            float n = noise(q * 0.07) * 0.55 + noise(q * 0.25) * 0.3 + noise(q * 0.9) * 0.15;
            float soot = smoothstep(1.0 - amount, 1.08 - amount, n);
            if (soot <= 0.003) discard;
            ALBEDO = vec3(0.045, 0.04, 0.035);
            ROUGHNESS = 1.0;
            ALPHA = soot * 0.9;
        }
        """;

    /// <summary>A soot overlay for one ship; <paramref name="centers"/> are the ten section column centres along it.</summary>
    public static ShaderMaterial Scorch(float[] centers)
    {
        var material = new ShaderMaterial { Shader = new Shader { Code = ScorchShader } };
        material.SetShaderParameter("centers", centers);
        material.SetShaderParameter("scorch", new float[centers.Length]);
        material.SetShaderParameter("span", MathF.Max(4f, MathF.Abs(centers[^1] - centers[0]) / (centers.Length - 1) * 0.7f));
        return material;
    }

    /// <summary>Lays <paramref name="overlay"/> over every mesh under <paramref name="node"/>.</summary>
    public static void Overlay(Node node, Material overlay)
    {
        if (node is GeometryInstance3D geometry) geometry.MaterialOverlay = overlay;
        foreach (Node child in node.GetChildren()) Overlay(child, overlay);
    }

    /// <summary>Kinds of one-off particle bursts left by gunfire.</summary>
    public enum Burst { Spray, GunSmoke, HitSmoke }

    /// <summary>
    /// A single burst that plays once: the spray thrown up by a shell landing short, the cloud from a gun's muzzle, or
    /// smoke from a hit. <paramref name="size"/> is in metres; the caller frees the node after <see cref="BurstLife"/>.
    /// </summary>
    public static GpuParticles3D MakeBurst(Burst kind, float size)
    {
        // Sizes are rounded to half metres so bursts share their materials and meshes instead of building new ones.
        float rounded = MathF.Max(0.5f, MathF.Round(size * 2f) / 2f);
        if (!BurstTemplates.TryGetValue((kind, rounded), out var template))
            BurstTemplates[(kind, rounded)] = template = BuildBurst(kind, rounded);
        var burst = (GpuParticles3D)template.Duplicate();
        burst.Emitting = true;
        return burst;
    }

    private static readonly System.Collections.Generic.Dictionary<(Burst, float), GpuParticles3D> BurstTemplates = new();

    /// <summary>Frees the cached burst templates, which live outside the scene tree.</summary>
    public static void ReleaseBurstTemplates()
    {
        foreach (var template in BurstTemplates.Values) template.Free();
        BurstTemplates.Clear();
    }

    private static GpuParticles3D BuildBurst(Burst kind, float size)
    {
        var particles = kind switch
        {
            // Water rises fast and falls back under gravity; the height grows with the shell.
            Burst.Spray => Emitter(36, 3.5f, flat: false, additive: false, new ParticleProcessMaterial
            {
                EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
                EmissionSphereRadius = size * 0.25f,
                Direction = Vector3.Up,
                Spread = 7f,
                InitialVelocityMin = MathF.Sqrt(2f * 9.81f * size * 3f) * 0.55f,
                InitialVelocityMax = MathF.Sqrt(2f * 9.81f * size * 3f),
                Gravity = new Vector3(0f, -9.81f, 0f),
                ScaleMin = size * 0.6f,
                ScaleMax = size * 1.1f,
                ScaleCurve = Curve(0.6f, 2.2f),
                ColorRamp = new GradientTexture1D { Gradient = Fade(new Color(0.93f, 0.96f, 1f, 0.85f), new Color(0.85f, 0.9f, 0.95f, 0.2f)) },
            }),
            Burst.GunSmoke => Emitter(10, 7f, flat: false, additive: false, new ParticleProcessMaterial
            {
                EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
                EmissionSphereRadius = size * 0.3f,
                Direction = Vector3.Up,
                Spread = 60f,
                InitialVelocityMin = 1f,
                InitialVelocityMax = 3f,
                Gravity = Wind,
                DampingMin = 0.3f,
                DampingMax = 0.6f,
                ScaleMin = size,
                ScaleMax = size * 1.5f,
                ScaleCurve = Curve(0.5f, 3f),
                ColorRamp = new GradientTexture1D { Gradient = Fade(new Color(0.8f, 0.78f, 0.74f, 0.7f), new Color(0.75f, 0.75f, 0.75f, 0.15f)) },
            }),
            _ => Emitter(12, 6f, flat: false, additive: false, new ParticleProcessMaterial
            {
                EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
                EmissionSphereRadius = size * 0.4f,
                Direction = Vector3.Up,
                Spread = 35f,
                InitialVelocityMin = 3f,
                InitialVelocityMax = 7f,
                Gravity = Wind,
                DampingMin = 0.2f,
                DampingMax = 0.4f,
                ScaleMin = size,
                ScaleMax = size * 1.6f,
                ScaleCurve = Curve(0.5f, 3.5f),
                ColorRamp = new GradientTexture1D { Gradient = Fade(new Color(0.1f, 0.09f, 0.08f, 0.85f), new Color(0.35f, 0.35f, 0.35f, 0.2f)) },
            }),
        };
        particles.OneShot = true;
        particles.Explosiveness = kind == Burst.Spray ? 0.85f : 0.95f;
        particles.Emitting = false;
        return particles;
    }

    /// <summary>How long a burst needs before its last particle has faded.</summary>
    public static double BurstLife(GpuParticles3D burst) => burst.Lifetime + 0.5;

    /// <summary>Sets how fast every emitter under <paramref name="node"/> plays.</summary>
    public static void SetSpeed(Node node, float speed)
    {
        if (node is GpuParticles3D particles) particles.SpeedScale = speed;
        foreach (Node child in node.GetChildren()) SetSpeed(child, speed);
    }

    /// <summary>Starts or stops every emitter under <paramref name="node"/>, letting live particles finish.</summary>
    public static void SetEmitting(Node node, bool emitting, float rate = 1f)
    {
        if (node is GpuParticles3D particles)
        {
            if (particles.Emitting != emitting) particles.Emitting = emitting;
            particles.AmountRatio = Math.Clamp(rate, 0f, 1f);
        }
        if (node.GetChildCount() == 0) return;
        foreach (Node child in node.GetChildren()) SetEmitting(child, emitting, rate);
    }
}
