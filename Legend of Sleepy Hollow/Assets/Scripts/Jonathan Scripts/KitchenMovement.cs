using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

[DefaultExecutionOrder(-50)]
public class KitchenMovement : NetworkBehaviour
{
    private static readonly int SpeedParameter = Animator.StringToHash("Speed");
    private static readonly Vector3 EyeOffset = Vector3.up * 0.7f;
    private const float SightDistance = 2.5f;
    private const byte Mortal = 1;
    private const byte Ghost = 2;
    private const float MaxPitch = 65f;

    [SerializeField] private WaterGun_KF waterGun;
    [SerializeField] private Transform cameraTransform;
    [SerializeField] private Animator mortalModel;
    [SerializeField] private Animator ghostModel;
    [SerializeField] private Transform mortalGrip;
    private Transform ghostGrip;
    [SerializeField] private Transform pump;
    [SerializeField] private MeshRenderer pumpRenderer;
    [SerializeField] private Material mortalPump;
    [SerializeField] private Material ghostPump;
    [SerializeField] private AudioSource footstepsAudioSource;
    [SerializeField] private float pitchVariation = 0.2f;
    public float speed = 5f;

    private readonly NetworkVariable<byte> faction = new();
    private readonly NetworkVariable<float> replicatedPitch = new();
    private KitchenTimer timer;
    private Rigidbody body;
    private Animator visibleModel;
    private Transform grip;
    private Vector3 viewPumpPosition;
    private Quaternion viewPumpRotation;
    private Vector3 viewMuzzlePosition;
    private Vector3 lastModelPosition;
    private Vector3 serverMoveDirection;
    private Vector3 lastSentDirection;
    private float yaw;
    private float pitch;
    private float serverYaw;
    private float lastYaw;
    private float lastPitch;
    private float nextLookSend;

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        viewPumpPosition = pump.localPosition;
        viewPumpRotation = AimPump(Vector3.forward * SightDistance - viewPumpPosition, Vector3.up);
        viewMuzzlePosition = viewPumpPosition + viewPumpRotation * waterGun.MuzzleOffset;
        ghostGrip = ghostModel.transform.Find("root/torso/arm-right");
        timer = FindAnyObjectByType<KitchenTimer>();
    }

    public override void OnNetworkSpawn()
    {
        if (IsServer)
        {
            body.position = Vector3.up;
            serverYaw = body.rotation.eulerAngles.y;
            StartCoroutine(AssignFaction());
        }

        yaw = lastYaw = transform.eulerAngles.y;
        cameraTransform.gameObject.SetActive(IsOwner);
        faction.OnValueChanged += ApplyFaction;
        ApplyFaction(0, faction.Value);
        UpdateOwnerCamera();
    }

    public override void OnNetworkDespawn()
    {
        faction.OnValueChanged -= ApplyFaction;
        cameraTransform.gameObject.SetActive(false);
        footstepsAudioSource.Stop();
    }

    private System.Collections.IEnumerator AssignFaction()
    {
        var wait = new WaitForSeconds(0.25f);
        while (IsSpawned)
        {
            var player = PlayerRoster.Local?.FindByClientId(OwnerClientId);
            if (player.HasValue)
            {
                faction.Value = player.Value.Team == GameTeam.Ghost ? Ghost : Mortal;
                timer.RegisterPlayer(player.Value.PlayerId);
                yield break;
            }
            yield return wait;
        }
    }

    private void ApplyFaction(byte previous, byte current)
    {
        bool showWorldModel = !IsOwner && current != 0;
        mortalModel.gameObject.SetActive(showWorldModel && current == Mortal);
        ghostModel.gameObject.SetActive(showWorldModel && current == Ghost);
        visibleModel = showWorldModel ? (current == Ghost ? ghostModel : mortalModel) : null;
        lastModelPosition = transform.position;
        grip = current == Ghost ? ghostGrip : mortalGrip;
        pumpRenderer.sharedMaterial = current == Ghost ? ghostPump : mortalPump;
        pump.gameObject.SetActive(current != 0);
    }

    private void Update()
    {
        if (!IsSpawned || !IsOwner || !NetworkManager.IsConnectedClient || NetworkManager.ShutdownInProgress)
            return;

        bool locked = Cursor.lockState == CursorLockMode.Locked;
        if (locked && Mouse.current != null)
        {
            Vector2 delta = Mouse.current.delta.ReadValue() * 0.16f;
            // Discard invalid pointer samples before they can poison the accumulated view angles.
            if (float.IsFinite(delta.x) && float.IsFinite(delta.y))
            {
                yaw = Mathf.Repeat(yaw + delta.x % 360f, 360f);
                pitch = Mathf.Clamp(pitch - delta.y, -MaxPitch, MaxPitch);
            }
        }

        if (Time.unscaledTime >= nextLookSend
            && (Mathf.Abs(Mathf.DeltaAngle(lastYaw, yaw)) > 0.05f || Mathf.Abs(lastPitch - pitch) > 0.05f))
        {
            nextLookSend = Time.unscaledTime + 1f / 30f;
            lastYaw = yaw;
            lastPitch = pitch;
            AimRpc(yaw, pitch);
        }

        Keyboard keyboard = Keyboard.current;
        bool canPlay = locked && faction.Value != 0 && timer.RoundActive && keyboard != null;
        waterGun.SetTriggerHeld(canPlay && keyboard.eKey.isPressed);

        Vector3 direction = Vector3.zero;
        if (canPlay)
        {
            float horizontal = (keyboard.dKey.isPressed ? 1 : 0) - (keyboard.aKey.isPressed ? 1 : 0);
            float vertical = (keyboard.wKey.isPressed ? 1 : 0) - (keyboard.sKey.isPressed ? 1 : 0);
            direction = Quaternion.Euler(0f, yaw, 0f) * new Vector3(horizontal, 0f, vertical).normalized;
        }

        if (direction != lastSentDirection)
        {
            lastSentDirection = direction;
            MoveIntentRpc(direction);
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void AimRpc(float heading, float elevation)
    {
        if (!float.IsFinite(heading) || !float.IsFinite(elevation))
            return;

        serverYaw = Mathf.Repeat(heading, 360f);
        replicatedPitch.Value = Mathf.Clamp(elevation, -MaxPitch, MaxPitch);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void MoveIntentRpc(Vector3 direction)
    {
        if (!timer.RoundActive || faction.Value == 0 || !float.IsFinite(direction.x) || !float.IsFinite(direction.z))
            return;

        serverMoveDirection = Vector3.ClampMagnitude(new Vector3(direction.x, 0f, direction.z), 1f);
    }

    private void FixedUpdate()
    {
        if (!IsSpawned || !IsServer)
            return;

        Quaternion rotation = Quaternion.Euler(0f, serverYaw, 0f);
        if (body.rotation != rotation)
            body.MoveRotation(rotation);
        if (timer.RoundActive && serverMoveDirection != Vector3.zero)
            body.MovePosition(body.position + serverMoveDirection * (speed * Time.fixedDeltaTime));
    }

    private Quaternion AimPump(Vector3 toSight, Vector3 up)
    {
        // The barrel runs parallel to local +Z, above the hand pivot.
        float distance = toSight.magnitude;
        if (distance < 0.001f) return Quaternion.identity;
        float drop = Mathf.Asin(Mathf.Clamp(waterGun.MuzzleOffset.y / distance, -1f, 1f)) * Mathf.Rad2Deg;
        return Quaternion.LookRotation(toSight, up) * Quaternion.AngleAxis(drop, Vector3.right);
    }

    internal void GetServerAim(out Vector3 origin, out Vector3 forward)
    {
        Quaternion look = Quaternion.Euler(replicatedPitch.Value, serverYaw, 0f);
        origin = body.position + EyeOffset + look * viewMuzzlePosition;
        forward = look * (viewPumpRotation * Vector3.forward);
    }

    private void LateUpdate()
    {
        if (!IsSpawned)
            return;

        UpdateOwnerCamera();
        if (faction.Value == 0)
            return;

        if (IsOwner)
        {
            pump.SetPositionAndRotation(cameraTransform.TransformPoint(viewPumpPosition),
                cameraTransform.rotation * viewPumpRotation);
        }
        else
        {
            Quaternion aim = Quaternion.Euler(replicatedPitch.Value, transform.eulerAngles.y, 0f);
            Vector3 sight = transform.position + EyeOffset + aim * (Vector3.forward * SightDistance);
            Vector3 hand = grip.position;
            pump.SetPositionAndRotation(hand, AimPump(sight - hand, aim * Vector3.up));
        }

        Vector3 travel = transform.position - lastModelPosition;
        lastModelPosition = transform.position;
        travel.y = 0f;
        float movementSpeed = travel.magnitude / Mathf.Max(Time.deltaTime, 0.0001f);
        if (visibleModel != null)
            visibleModel.SetFloat(SpeedParameter, movementSpeed, 0.1f, Time.deltaTime);
        if (movementSpeed > 0.2f && timer.RoundActive)
        {
            if (!footstepsAudioSource.isPlaying)
            {
                footstepsAudioSource.pitch = Random.Range(1 - pitchVariation, 1 + pitchVariation);
                footstepsAudioSource.Play();
            }
        }
        else if (footstepsAudioSource.isPlaying)
            footstepsAudioSource.Stop();
    }

    private void UpdateOwnerCamera()
    {
        if (IsOwner)
            cameraTransform.SetPositionAndRotation(transform.position + EyeOffset, Quaternion.Euler(pitch, yaw, 0f));
    }
}
