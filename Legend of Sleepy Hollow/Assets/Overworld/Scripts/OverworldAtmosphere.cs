using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

[RequireComponent(typeof(OverworldRealm))]
public sealed class OverworldAtmosphere : MonoBehaviour
{
    [SerializeField] Camera _view;
    [SerializeField] Material _driftMaterial;
    [SerializeField, Min(0f)] float _shadowReach = 78f;

    OverworldRealm _realm;
    ParticleSystem _drift;
    UniversalRenderPipelineAsset _shadowPipeline;
    float _sharedShadowDistance;

    void Awake()
    {
        _realm = GetComponent<OverworldRealm>();

        var emitter = new GameObject("Perimeter motes");
        emitter.SetActive(false);
        emitter.transform.SetParent(transform, false);
        _drift = emitter.AddComponent<ParticleSystem>();

        var main = _drift.main;
        main.playOnAwake = false;
        main.loop = true;
        main.maxParticles = 64;
        main.startLifetime = new ParticleSystem.MinMaxCurve(5f, 8f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.12f, 0.28f);
        main.startSpeed = 0f;
        main.cullingMode = ParticleSystemCullingMode.Pause;

        var shape = _drift.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Circle;
        shape.radius = 20f;
        shape.radiusThickness = 0.48f;
        shape.rotation = new Vector3(90f, 0f, 0f);

        var velocity = _drift.velocityOverLifetime;
        velocity.enabled = true;
        velocity.x = new ParticleSystem.MinMaxCurve(0.10f, 0.26f);
        velocity.y = new ParticleSystem.MinMaxCurve(0.16f, 0.42f);
        velocity.z = new ParticleSystem.MinMaxCurve(-0.24f, 0.08f);

        var fade = _drift.colorOverLifetime;
        fade.enabled = true;
        fade.color = new ParticleSystem.MinMaxGradient(new Gradient
        {
            colorKeys = new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            alphaKeys = new[]
            {
                new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.24f),
                new GradientAlphaKey(0.8f, 0.68f), new GradientAlphaKey(0f, 1f)
            }
        });

        var renderer = emitter.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = _driftMaterial;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        emitter.SetActive(true);
    }

    void OnEnable()
    {
        OverworldRealm.Changed += SetRealm;
        RenderPipelineManager.beginCameraRendering += BeginCamera;
        RenderPipelineManager.endCameraRendering += EndCamera;
        SetRealm(OverworldRealm.LocalTeam);
    }

    void OnDisable()
    {
        OverworldRealm.Changed -= SetRealm;
        RenderPipelineManager.beginCameraRendering -= BeginCamera;
        RenderPipelineManager.endCameraRendering -= EndCamera;
        RestoreShadowDistance();
        _drift.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
    }

    void SetRealm(GameTeam team)
    {
        _drift.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
        bool ghost = team == GameTeam.Ghost;
        _drift.transform.position = _realm.ThemeFor(team).environment.transform.position + Vector3.up * 0.65f;
        var main = _drift.main;
        main.startColor = ghost ? new Color(0.42f, 0.74f, 1f, 0.6f) : new Color(1f, 0.73f, 0.34f, 0.5f);
        var emission = _drift.emission;
        emission.rateOverTime = ghost ? 8f : 6f;
        _drift.Play(false);
    }

    void BeginCamera(ScriptableRenderContext context, Camera camera)
    {
        // URP reads the distance after beginCameraRendering. The orthographic view is already
        // 53 m off the clearing, so the shared 50 m budget cuts shadows out mid-village.
        if (camera != _view) return;
        var pipeline = UniversalRenderPipeline.asset;
        if (pipeline == null || pipeline.shadowDistance >= _shadowReach) return;

        _shadowPipeline = pipeline;
        _sharedShadowDistance = pipeline.shadowDistance;
        pipeline.shadowDistance = _shadowReach;
    }

    void EndCamera(ScriptableRenderContext context, Camera camera)
    {
        if (camera == _view) RestoreShadowDistance();
    }

    void RestoreShadowDistance()
    {
        if (_shadowPipeline == null) return;
        _shadowPipeline.shadowDistance = _sharedShadowDistance;
        _shadowPipeline = null;
    }
}
