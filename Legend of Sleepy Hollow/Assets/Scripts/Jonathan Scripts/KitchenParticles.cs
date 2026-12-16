using UnityEngine;

internal static class KitchenParticles
{
    private const float JetSpeed = 10f;
    private const float JetWidth = 0.04f;

    internal static LineRenderer CreateStream(Transform muzzle, Material material, float range)
    {
        var stream = muzzle.gameObject.AddComponent<LineRenderer>();
        stream.enabled = false;
        stream.sharedMaterial = material;
        stream.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        stream.receiveShadows = false;
        stream.useWorldSpace = false;
        // Keep the jet narrow at the nozzle, then break it up into droplets.
        stream.positionCount = 5;
        stream.numCapVertices = 3;
        for (int i = 0; i < stream.positionCount; i++)
        {
            float t = i * 0.25f;
            stream.SetPosition(i, new Vector3(0f, -0.07f * t * t, range * t));
        }
        stream.widthCurve = new AnimationCurve(new Keyframe(0f, JetWidth),
            new Keyframe(0.55f, JetWidth * 0.75f), new Keyframe(1f, 0f));
        stream.startColor = new Color(0.64f, 0.94f, 1f, 0.95f);
        stream.endColor = new Color(0.27f, 0.78f, 1f, 0f);
        return stream;
    }

    internal static ParticleSystem Create(Transform parent, string name, Material material, float sprayRange = 0f)
    {
        bool spray = sprayRange > 0f;
        var emitter = new GameObject(name);
        emitter.SetActive(false);
        emitter.transform.SetParent(parent, false);
        var particles = emitter.AddComponent<ParticleSystem>();
        var main = particles.main;
        main.playOnAwake = false;
        main.loop = spray;
        main.simulationSpace = spray ? ParticleSystemSimulationSpace.Local : ParticleSystemSimulationSpace.World;
        main.scalingMode = ParticleSystemScalingMode.Local;
        main.maxParticles = spray ? 48 : 18;
        main.startLifetime = spray ? new(0.8f * sprayRange / JetSpeed, sprayRange / JetSpeed) : new(0.38f, 0.7f);
        main.startSpeed = spray ? new(JetSpeed * 0.9f, JetSpeed) : new(0.8f, 1.6f);
        main.gravityModifier = spray ? 0.35f : 0f;
        main.startSize = spray ? new(0.015f, 0.055f) : new(0.16f, 0.35f);
        main.startColor = spray
            ? new ParticleSystem.MinMaxGradient(new Color(0.18f, 0.69f, 1f), new Color(0.94f, 1f, 1f))
            : new Color(0.88f, 0.97f, 1f, 0.65f);

        var emission = particles.emission;
        emission.rateOverTime = spray ? 205f : 0f;

        var shape = particles.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.radius = spray ? 0.006f : 0.15f;
        shape.angle = spray ? 3.5f : 38f;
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
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.85f, spray ? 0.7f : 0.28f), new GradientAlphaKey(0f, 1f) });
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
            renderer.lengthScale = 1.6f;
            renderer.velocityScale = 0.003f;
        }

        emitter.SetActive(true);
        return particles;
    }
}
