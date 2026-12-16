using UnityEngine;
using Unity.Netcode;

//Alyssa contribution
public class WaterGun_KF : NetworkBehaviour
{
    [Header("Detection")]
    [SerializeField] float _detectionRadius = 2f;
    [SerializeField] LayerMask _pickupLayer;
    private KitchenTimer round;
    private bool localTriggerHeld;
    private readonly NetworkVariable<bool> spraying = new();
    private KitchenMovement movement;
    private float nextTargetCheck;
    private LineRenderer stream;

    [Header("Misc.")]
    [SerializeField] ParticleSystem waterParticles;
    [SerializeField] Transform muzzle;
    [SerializeField] Material sprayMaterial;
    [SerializeField] AudioSource waterAudioSource;
    [SerializeField] AudioClip[] fireSounds;
    [SerializeField] AudioSource fireAudioSource;
    [SerializeField] float pitchVariation = 0.2f;
    internal Vector3 MuzzleOffset => muzzle.localPosition;

    private void Awake()
    {
        movement = GetComponent<KitchenMovement>();
        if (muzzle != null)
        {
            waterParticles = KitchenParticles.Create(muzzle, "Water Spray", sprayMaterial, _detectionRadius);
            stream = KitchenParticles.CreateStream(muzzle, sprayMaterial, _detectionRadius);
        }
    }

    public override void OnNetworkSpawn()
    {
        if (IsServer)
            round = FindAnyObjectByType<KitchenTimer>();
        if (!IsOwner)
            spraying.OnValueChanged += UpdateWaterEffects;
        UpdateWaterEffects(false, spraying.Value);
    }

    public override void OnNetworkDespawn()
    {
        localTriggerHeld = false;
        spraying.OnValueChanged -= UpdateWaterEffects;
        UpdateWaterEffects(true, false);
    }

    internal void SetTriggerHeld(bool held)
    {
        if (!IsSpawned || !IsOwner || held == localTriggerHeld)
            return;

        localTriggerHeld = held;
        UpdateWaterEffects(!held, held);
        SetTriggerRpc(held);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void SetTriggerRpc(bool held)
    {
        if (held == spraying.Value || (held && (!isActiveAndEnabled || round == null || !round.RoundActive)))
            return;

        spraying.Value = held;
        nextTargetCheck = 0f;
    }

    private void FixedUpdate()
    {
        if (!IsServer || !IsSpawned || !spraying.Value)
            return;

        if (!round.RoundActive)
        {
            spraying.Value = false;
            return;
        }

        if (Time.time < nextTargetCheck)
            return;
        nextTargetCheck = Time.time + 0.1f;

        Flame_KF flame = FindClosestValidFlame();
        if (flame != null && round.TryExtinguish(OwnerClientId, flame))
            PlayFireAudioRpc();
    }

    private Flame_KF FindClosestValidFlame()
    {
        Vector3 origin = transform.position;
        Vector3 forward = transform.forward;
        if (movement != null)
            movement.GetServerAim(out origin, out forward);
        Ray jet = new Ray(origin, forward);
        float closestDistance = _detectionRadius;
        Flame_KF closest = null;

        foreach (Flame_KF flame in round.Flames)
        {
            if (!flame.CanExtinguish(ObjectType_KF.Flame) || (_pickupLayer.value & (1 << flame.gameObject.layer)) == 0)
                continue;

            Collider target = flame.TargetCollider;
            // Collider.Raycast misses when the nozzle is already inside a flame.
            if (target.ClosestPoint(origin) == origin)
                return flame;
            if (!target.Raycast(jet, out RaycastHit hit, closestDistance))
                continue;

            closest = flame;
            closestDistance = hit.distance;
        }
        return closest;
    }

    void PlayWaterAudio()
    {
        waterAudioSource.pitch = Random.Range(1 - pitchVariation, 1 + pitchVariation);
        waterAudioSource.Play();
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void PlayFireAudioRpc()
    {
        if (fireAudioSource == null || fireSounds.Length == 0)
            return;
        AudioClip clip = fireSounds[Random.Range(0, fireSounds.Length)];
        fireAudioSource.pitch = Random.Range(1 - pitchVariation, 1 + pitchVariation);
        fireAudioSource.PlayOneShot(clip);
    }

    private void UpdateWaterEffects(bool previous, bool playing)
    {
        if (stream != null)
            stream.enabled = playing;
        if (playing && !waterParticles.isPlaying)
        {
            waterParticles.Play(false);
            waterParticles.Emit(1);
            PlayWaterAudio();
        }
        else if (!playing)
        {
            waterParticles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            waterAudioSource.Stop();
        }
    }

}
