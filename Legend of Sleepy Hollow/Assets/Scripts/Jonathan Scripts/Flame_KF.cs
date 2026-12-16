using UnityEngine;
using Unity.Netcode;

//Alyssa contribution 

public class Flame_KF : InteractFire_KF
{
    [SerializeField, Min(0.1f)] private float relightDelay = 3f;
    [SerializeField] private Material steamMaterial;
    private readonly NetworkVariable<bool> lit = new(true);
    private ParticleSystem flameParticles;
    private ParticleSystem steam;
    private float relightAt;

    internal Collider TargetCollider { get; private set; }

    private void Awake()
    {
        flameParticles = GetComponent<ParticleSystem>();
        TargetCollider = GetComponent<Collider>();
        if (steamMaterial != null)
            steam = KitchenParticles.Create(transform, "Extinguish Steam", steamMaterial, false);
    }

    public override void OnNetworkSpawn()
    {
        lit.OnValueChanged += UpdateFlame;
        UpdateFlame(false, lit.Value);
    }

    public override void OnNetworkDespawn()
    {
        lit.OnValueChanged -= UpdateFlame;
        if (steam != null)
            steam.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
    }

    public override bool CanExtinguish(ObjectType_KF aimedTarget) =>
        IsSpawned && lit.Value && aimedTarget == ObjectType_KF.Flame;

    internal bool TryExtinguish()
    {
        if (!IsServer || !CanExtinguish(ObjectType_KF.Flame))
            return false;

        relightAt = Time.time + relightDelay;
        lit.Value = false;
        return true;
    }

    private void Update()
    {
        if (IsSpawned && IsServer && !lit.Value && Time.time >= relightAt)
            lit.Value = true;
    }

    private void UpdateFlame(bool previous, bool burning)
    {
        TargetCollider.enabled = burning;
        if (burning)
            flameParticles.Play(false);
        else
        {
            flameParticles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            if (previous && steam != null)
                steam.Emit(18);
        }
    }
}

