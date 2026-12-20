using System;
using Godot;

namespace OpenUad.Client.Godot;

/// <summary>Sky, sun, haze and an animated sea shared by the ship preview and the battle.</summary>
public static class SeaScene
{
    // A grey-blue sky: the sea mirrors it, and a saturated one turns the water bright blue.
    private static readonly Color SkyTop = new(0.34f, 0.42f, 0.52f);
    private static readonly Color Haze = new(0.6f, 0.65f, 0.7f);

    // Sea-surface slopes from a sum of deep-water waves, each fading out before it would shimmer at a distance.
    private const string OceanShader = """
        shader_type spatial;
        render_mode specular_schlick_ggx;

        uniform vec3 deep_color : source_color = vec3(0.02, 0.07, 0.11);
        uniform vec3 crest_color : source_color = vec3(0.05, 0.16, 0.2);
        uniform vec2 wind = vec2(0.8, 0.6);
        uniform float wave_scale = 1.0;


        // Value-noise slopes: irregular chop that breaks up the regular pattern summed sines leave in the sun's glitter.
        // An integer hash of the lattice point: the usual fract(sin(...)) one loses its precision this far from the origin,
        // and neighbouring cells then disagree about a shared corner, which shows as hard-edged blocks in the glitter.
        float hash(vec2 p) {
            uvec2 q = uvec2(ivec2(p));
            uint h = q.x * 1597334673u ^ q.y * 3812015801u;
            h = (h ^ (h >> 16u)) * 2246822519u;
            h ^= h >> 13u;
            return float(h) * (1.0 / 4294967295.0);
        }
        vec2 noise_slope(vec2 p) {
            vec2 i = floor(p), f = fract(p);
            // Quintic easing keeps the slope smooth across cell edges, so highlights show no square creases.
            vec2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0), du = 30.0 * f * f * (f * (f - 2.0) + 1.0);
            float a = hash(i), b = hash(i + vec2(1, 0)), c = hash(i + vec2(0, 1)), d = hash(i + vec2(1, 1));
            return du * vec2(b - a + (a - b - c + d) * u.y, c - a + (a - b - c + d) * u.x);
        }


        // Smooth value noise, 0 to 1, for breaking whitecaps into patches.
        float value_noise(vec2 p) {
            vec2 i = floor(p), f = fract(p);
            vec2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
            float a = hash(i), b = hash(i + vec2(1, 0)), c = hash(i + vec2(0, 1)), d = hash(i + vec2(1, 1));
            return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
        }

        // How far a pixel spans along a direction on the sea: stretched by the grazing angle along the line of sight.
        float footprint(vec2 dir, vec2 along, vec2 across, float pixel, float graze) {
            return pixel * length(vec2(dot(dir, along) / graze, dot(dir, across)));
        }

        void fragment() {
            // Positions interpolated across a plane thousands of kilometres wide are too coarse near the camera, and the
            // glitter breaks into blocks; trace this pixel's own ray to the water plane instead.
            vec4 aim = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, 1.0, 1.0);
            vec3 ray_view = normalize(aim.xyz / aim.w);
            vec3 ray = mat3(INV_VIEW_MATRIX) * ray_view;
            vec3 eye = INV_VIEW_MATRIX[3].xyz;
            float travel = (NODE_POSITION_WORLD.y - eye.y) / min(ray.y, -1e-4);
            vec3 world = eye + ray * travel;
            vec2 p = world.xz;
            // (The projection's Y scale is negative here, since the renderer flips Y.)
            // A pixel's footprint on the sea, worked out from the view rather than from screen derivatives: those are
            // taken per 2x2 pixel block, and fading waves by them leaves the near glitter tiled in little squares.
            float range = travel;
            vec3 look = ray;
            float pixel = range * 2.0 / (abs(PROJECTION_MATRIX[1][1]) * VIEWPORT_SIZE.y);
            float graze = max(abs(look.y), 1e-3);
            vec2 along = length(look.xz) > 1e-4 ? normalize(look.xz) : vec2(1.0, 0.0);
            vec2 across = vec2(-along.y, along.x);
            vec2 slope = vec2(0.0);
            float crest = 0.0;
            // Where the longer waves' sharp crests pile up, the sea breaks into whitecaps.
            float caps = 0.0;
            // Slope variance of waves too fine to draw roughens the surface instead, so distant water dulls rather than sparkles.
            float lost = 0.0;
            float length_m = 180.0;
            for (int i = 0; i < 12; i++) {
                float k = 6.2831853 / length_m;
                float spread = (fract(sin(float(i) * 12.9898) * 43758.5453) - 0.5) * 1.6;
                vec2 dir = normalize(wind);
                dir = vec2(dir.x * cos(spread) - dir.y * sin(spread), dir.x * sin(spread) + dir.y * cos(spread));
                float phase = dot(dir, p) * k - TIME * sqrt(9.81 * k);
                // Steepness falls with length so small ripples stay gentle.
                float steep = 0.16 * wave_scale * pow(length_m / 180.0, 0.55);
                float fade = 1.0 - smoothstep(0.4, 1.4, k * footprint(dir, along, across, pixel, graze));
                slope += dir * steep * cos(phase) * fade;
                crest += max(0.0, sin(phase)) * steep * fade;
                if (i < 5) caps += pow(max(0.0, sin(phase)), 6.0) * fade;
                lost += steep * steep * 0.5 * (1.0 - fade);
                length_m *= 0.68;
            }
            for (int o = 0; o < 3; o++) {
                float scale = 9.0 * pow(0.45, float(o));
                // Each octave is turned to its own angle so the noise grid never lines up into visible tiles.
                float turn = 0.7 + 1.3 * float(o);
                mat2 r = mat2(vec2(cos(turn), sin(turn)), vec2(-sin(turn), cos(turn)));
                vec2 q = r * (p / scale) + vec2(17.0, 31.0) * float(o) + normalize(wind) * TIME * (0.35 / sqrt(scale));
                float fade = 1.0 - smoothstep(0.15, 0.5, (footprint(vec2(r[0][0], r[1][0]), along, across, pixel, graze)
                    + footprint(vec2(r[0][1], r[1][1]), along, across, pixel, graze)) / scale);
                slope += transpose(r) * noise_slope(q) * 0.09 * wave_scale * fade;
                lost += 0.004 * (1.0 - fade);
            }
            vec3 n = normalize(vec3(-slope.x, 1.0, -slope.y));
            NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);
            // Whitecaps: none on a calm sea, scattered patches in a moderate one, streaks everywhere in heavy weather.
            // Patches finer than a pixel blend into a faint average sheen rather than sparkling.
            float rough = clamp((wave_scale - 0.6) / 1.4, 0.0, 1.0);
            // Foam streaks lie along the wind.
            vec2 downwind = normalize(wind), crosswind = vec2(-downwind.y, downwind.x);
            vec2 streak = vec2(dot(p, downwind) / 6.0 - TIME * 0.1, dot(p, crosswind) / 1.5);
            float breakup = value_noise(streak) * 0.65 + value_noise(streak * 2.7 + vec2(13.0, 7.0)) * 0.35;
            float near = 1.0 - smoothstep(0.5, 2.0, footprint(crosswind, along, across, pixel, graze) / 1.5);
            float threshold = mix(0.62, 0.4, rough);
            float foam = smoothstep(threshold, threshold + 0.22, clamp(caps * 0.5, 0.0, 1.0) * breakup) * near;
            foam = (foam + (1.0 - near) * 0.04 * rough) * smoothstep(0.0, 0.15, rough) * 0.65;
            vec3 water = mix(deep_color, crest_color, clamp(crest * 1.6, 0.0, 1.0));
            ALBEDO = mix(water, vec3(0.72, 0.77, 0.8), clamp(foam, 0.0, 1.0) * 0.85);
            ROUGHNESS = mix(clamp(sqrt(0.06 + lost * 2.0), 0.24, 0.34), 0.9, foam);
            METALLIC = 0.0;
            // Far water scatters the sun over a wide area; dim it so the glare does not wash out the view from above.
            SPECULAR = 0.16 * mix(1.0, 0.35, clamp(lost * 25.0, 0.0, 1.0)) * (1.0 - foam);
        }
        """;

    /// <summary>How the scene should look: the sun's height and strength, cloud cover, night and the sea's roughness.</summary>
    public sealed record Look(float SunElevation = 38f, float SunEnergy = 2.4f, Color? SunColor = null, float Overcast = 0f, float Night = 0f, float Waves = 1f, float Rain = 0f);

    /// <summary>The parts of the scene a battle changes as conditions change.</summary>
    public sealed class Sea
    {
        internal Sea(MeshInstance3D water, global::Godot.Environment environment, ProceduralSkyMaterial sky, DirectionalLight3D sun, DirectionalLight3D fill, ShaderMaterial ocean, GpuParticles3D rain) =>
            (Water, Environment, Sky, Sun, Fill, Ocean, Rain) = (water, environment, sky, sun, fill, ocean, rain);

        internal GpuParticles3D Rain { get; }

        /// <summary>Keeps the sea and the rain around the camera.</summary>
        public void Follow(Vector3 camera)
        {
            Water.Position = new Vector3(camera.X, Water.Position.Y, camera.Z);
            Rain.Position = new Vector3(camera.X, MathF.Max(camera.Y, 0f) + 60f, camera.Z);
        }

        public MeshInstance3D Water { get; }
        internal global::Godot.Environment Environment { get; }
        internal ProceduralSkyMaterial Sky { get; }
        internal DirectionalLight3D Sun { get; }
        internal DirectionalLight3D Fill { get; }
        internal ShaderMaterial Ocean { get; }

        public void SetLook(Look look)
        {
            float overcast = Math.Clamp(look.Overcast, 0f, 1f), night = Math.Clamp(look.Night, 0f, 1f);
            var grey = new Color(0.55f, 0.58f, 0.62f);
            var dark = new Color(0.02f, 0.03f, 0.06f);
            Color Shade(Color day) => day.Lerp(grey * day.Luminance / grey.Luminance, overcast * 0.8f).Lerp(dark, night * 0.92f);
            Sky.SkyTopColor = Shade(SkyTop);
            var horizon = Shade(Haze);
            Sky.SkyHorizonColor = horizon;
            Sky.GroundHorizonColor = horizon;
            Sky.GroundBottomColor = Shade(new Color(0.04f, 0.09f, 0.13f));
            Sky.SunAngleMax = (30f + overcast * 60f) * (1f - night * 0.8f);
            // The sky lights and reflects in the water too, so a night sky must be dim as well as dark.
            Sky.EnergyMultiplier = 1f - night * 0.85f;
            Environment.FogLightColor = horizon;
            Environment.FogDensity = 0.00005f * (1f + overcast * 3f + night * 1.5f);
            Environment.AmbientLightEnergy = 1f - night * 0.6f;
            Sun.RotationDegrees = new Vector3(-Math.Clamp(look.SunElevation, 2f, 89f), 125f, 0f);
            Sun.LightColor = look.SunColor ?? Colors.White;
            // Cloud scatters the direct light; what is left still casts soft shadows.
            Sun.LightEnergy = look.SunEnergy * (1f - overcast * 0.75f);
            // Moonlight glints softly; full-strength highlights read as a second sun.
            Sun.LightSpecular = 0.55f * (1f - night * 0.75f);
            // The procedural sky would draw the moon as a broad sun glow that the waves then mirror.
            Sun.SkyMode = night > 0.5f ? DirectionalLight3D.SkyModeEnum.LightOnly : DirectionalLight3D.SkyModeEnum.LightAndSky;
            Fill.LightEnergy = 0.7f * (1f - night * 0.8f);
            Ocean.SetShaderParameter("wave_scale", Math.Clamp(look.Waves, 0.2f, 3f));
            float rain = Math.Clamp(look.Rain, 0f, 1f);
            Rain.Emitting = rain > 0f;
            Rain.AmountRatio = rain;
        }
    }

    /// <summary>Adds the scene. Callers may keep the returned water centred under a moving camera and change its look.</summary>
    public static Sea AddTo(Node parent, float size, float shadowDistance)
    {
        var sky = new ProceduralSkyMaterial
        {
            SkyTopColor = SkyTop,
            SkyHorizonColor = Haze,
            GroundHorizonColor = Haze,
            GroundBottomColor = new Color(0.04f, 0.09f, 0.13f),
        };
        var world = new WorldEnvironment
        {
            Environment = new global::Godot.Environment
            {
                BackgroundMode = global::Godot.Environment.BGMode.Sky,
                Sky = new Sky { SkyMaterial = sky },
                AmbientLightSource = global::Godot.Environment.AmbientSource.Sky,
                AmbientLightEnergy = 1.0f,
                ReflectedLightSource = global::Godot.Environment.ReflectionSource.Sky,
                TonemapMode = global::Godot.Environment.ToneMapper.Filmic,
                TonemapExposure = 1.2f,
                // Distant ships and the end of the water fade into the haze at the horizon.
                FogEnabled = true,
                FogLightColor = Haze,
                FogDensity = 0.00005f,
                FogAerialPerspective = 1f,
                FogSkyAffect = 0f,
            },
        };
        parent.AddChild(world);
        var sun = new DirectionalLight3D { RotationDegrees = new Vector3(-38, 125, 0), LightEnergy = 2.4f, ShadowEnabled = true, DirectionalShadowMaxDistance = shadowDistance };
        parent.AddChild(sun);
        // The fill only lifts shadows; its highlights would put a second glitter path on the sea.
        var fill = new DirectionalLight3D { RotationDegrees = new Vector3(-25, -35, 0), LightEnergy = 0.7f, LightSpecular = 0f, SkyMode = DirectionalLight3D.SkyModeEnum.LightOnly };
        parent.AddChild(fill);
        var ocean = new ShaderMaterial { Shader = new Shader { Code = OceanShader } };
        var water = new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(size, size) },
            MaterialOverride = ocean,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        parent.AddChild(water);
        var rain = RainEmitter();
        parent.AddChild(rain);
        return new Sea(water, world.Environment, sky, sun, fill, ocean, rain);
    }

    /// <summary>Streaks of rain falling around the camera, off until the weather calls for them.</summary>
    private static GpuParticles3D RainEmitter()
    {
        var material = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.75f, 0.8f, 0.88f, 0.35f),
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.FixedY,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
        return new GpuParticles3D
        {
            Amount = 6000,
            Lifetime = 2.5f,
            Emitting = false,
            // The rain moves with the camera, so a fast camera move never leaves it behind.
            LocalCoords = true,
            Preprocess = 2.5f,
            ProcessMaterial = new ParticleProcessMaterial
            {
                EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
                EmissionBoxExtents = new Vector3(180f, 40f, 180f),
                Direction = Vector3.Down,
                Spread = 4f,
                InitialVelocityMin = 22f,
                InitialVelocityMax = 28f,
                Gravity = new Vector3(3f, -9.81f, 1.5f),
            },
            DrawPass1 = new QuadMesh { Size = new Vector2(0.06f, 2.2f), Material = material },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            VisibilityAabb = new Aabb(new Vector3(-250f, -200f, -250f), new Vector3(500f, 300f, 500f)),
        };
    }
}
