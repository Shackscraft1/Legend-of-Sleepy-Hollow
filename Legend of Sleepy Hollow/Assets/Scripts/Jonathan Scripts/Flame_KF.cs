using UnityEngine;
using Unity.Netcode;

//Alyssa contribution 

public class Flame_KF : InteractFire_KF
{
    [SerializeField, Min(0.1f)] private float relightDelay = 3f;
    private readonly NetworkVariable<bool> lit = new(true);
    private ParticleSystem flameParticles;
    private float relightAt;

    internal Collider TargetCollider { get; private set; }

    private void Awake()
    {
        flameParticles = GetComponent<ParticleSystem>();
        TargetCollider = GetComponent<Collider>();
    }

    public override void OnNetworkSpawn()
    {
        lit.OnValueChanged += UpdateFlame;
        UpdateFlame(false, lit.Value);
    }

    public override void OnNetworkDespawn()
    {
        lit.OnValueChanged -= UpdateFlame;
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
            flameParticles.Play();
        else
            flameParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
    }
}

