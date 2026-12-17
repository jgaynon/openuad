using Godot;

namespace OpenUad.Client.Godot;

/// <summary>Sky, sun and water shared by the ship preview and the battle.</summary>
public static class SeaScene
{
    public static void AddTo(Node parent, float size, float shadowDistance)
    {
        parent.AddChild(new WorldEnvironment
        {
            Environment = new global::Godot.Environment
            {
                BackgroundMode = global::Godot.Environment.BGMode.Sky,
                Sky = new Sky { SkyMaterial = new ProceduralSkyMaterial() },
                AmbientLightSource = global::Godot.Environment.AmbientSource.Sky,
                AmbientLightEnergy = 1.0f,
                TonemapMode = global::Godot.Environment.ToneMapper.Filmic,
                TonemapExposure = 1.35f,
            },
        });
        parent.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-38, 125, 0), LightEnergy = 2.4f, ShadowEnabled = true, DirectionalShadowMaxDistance = shadowDistance });
        parent.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-25, -35, 0), LightEnergy = 0.7f });
        parent.AddChild(new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(size, size) },
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = new Color(0.035f, 0.09f, 0.14f),
                Roughness = 0.88f,
                Metallic = 0.0f,
                MetallicSpecular = 0.12f,
            },
        });
    }
}
