using UnityEngine;
using Unity.Netcode;

//Alyssa contribution
public class WaterGun_KF : NetworkBehaviour
{
    [Header("Detection")]
    [SerializeField] float _detectionRadius = 2f;
    [SerializeField] float _detectionAngle = 40f;
    [SerializeField] LayerMask _pickupLayer;
    private KitchenTimer round;
    private bool localTriggerHeld;
    private readonly NetworkVariable<bool> spraying = new();
    private KitchenMovement movement;
    private float nextTargetCheck;
    private float detectionCosine;

    [Header("Misc.")]
    [SerializeField] ParticleSystem waterParticles;
    [SerializeField] Transform muzzle;
    [SerializeField] Material sprayMaterial;
    [SerializeField] AudioSource waterAudioSource;
    [SerializeField] AudioClip[] fireSounds;
    [SerializeField] AudioSource fireAudioSource;
    [SerializeField] float pitchVariation = 0.2f;

    private void Awake()
    {
        detectionCosine = Mathf.Cos(_detectionAngle * Mathf.Deg2Rad);
        movement = GetComponent<KitchenMovement>();
        if (muzzle != null)
            waterParticles = KitchenParticles.Create(muzzle, "Water Spray", sprayMaterial, true);
    }

    public override void OnNetworkSpawn()
    {
        if (IsServer)
            round = FindAnyObjectByType<KitchenTimer>();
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
        float radiusSquared = _detectionRadius * _detectionRadius;
        float closestDistanceSquared = float.PositiveInfinity;
        Flame_KF closest = null;

        foreach (Flame_KF flame in round.Flames)
        {
            if (!flame.CanExtinguish(ObjectType_KF.Flame) || (_pickupLayer.value & (1 << flame.gameObject.layer)) == 0)
                continue;

            Vector3 offset = flame.transform.position - origin;
            float distanceSquared = offset.sqrMagnitude;
            if (distanceSquared >= closestDistanceSquared
                || Vector3.Dot(forward, offset) < detectionCosine * Mathf.Sqrt(distanceSquared)
                || (flame.TargetCollider.ClosestPoint(origin) - origin).sqrMagnitude > radiusSquared)
                continue;

            closest = flame;
            closestDistanceSquared = distanceSquared;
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
        if (playing && !waterParticles.isPlaying)
        {
            waterParticles.Play();
            PlayWaterAudio();
        }
        else if (!playing)
        {
            waterParticles.Stop();
            waterAudioSource.Stop();
        }
    }

}
