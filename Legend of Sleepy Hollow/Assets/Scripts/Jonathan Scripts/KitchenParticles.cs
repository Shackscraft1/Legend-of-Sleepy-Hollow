using UnityEngine;

internal static class KitchenParticles
{
    internal static ParticleSystem Create(Transform parent, string name, Material material, bool spray)
    {
        var emitter = new GameObject(name);
        emitter.SetActive(false);
        emitter.transform.SetParent(parent, false);
        var particles = emitter.AddComponent<ParticleSystem>();
        var main = particles.main;
        main.playOnAwake = false;
        main.loop = spray;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.scalingMode = ParticleSystemScalingMode.Local;
        main.maxParticles = spray ? 28 : 18;
        main.startLifetime = spray ? new(0.23f, 0.31f) : new(0.38f, 0.7f);
        main.startSpeed = spray ? new(8f, 9f) : new(0.8f, 1.6f);
        main.startSize = spray ? new(0.05f, 0.095f) : new(0.16f, 0.35f);
        main.startColor = spray ? new Color(0.38f, 0.85f, 1f, 0.95f) : new Color(0.88f, 0.97f, 1f, 0.65f);
        main.gravityModifier = spray ? 0.55f : 0f;

        var emission = particles.emission;
        emission.rateOverTime = spray ? 72f : 0f;

        var shape = particles.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.radius = spray ? 0.015f : 0.15f;
        shape.angle = spray ? 6f : 38f;
        if (!spray)
        {
            // The fire prefab lies on its side to point its own cone up.
            emitter.transform.rotation = Quaternion.identity;
            shape.rotation = new Vector3(-90f, 0f, 0f);
            shape.position = Vector3.up * 0.15f;
            var size = particles.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.65f, 1f, 2.2f));
        }

        var fade = new Gradient();
        fade.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.85f, 0.28f), new GradientAlphaKey(0f, 1f) });
        var color = particles.colorOverLifetime;
        color.enabled = true;
        color.color = fade;

        var renderer = emitter.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        if (spray)
        {
            renderer.renderMode = ParticleSystemRenderMode.Stretch;
            renderer.lengthScale = 2f;
            renderer.velocityScale = 0.03f;
        }

        emitter.SetActive(true);
        return particles;
    }
}
