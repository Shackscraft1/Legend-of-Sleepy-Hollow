using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/*
 * This is a modified version of TestServerMovementPlayer which is Demo 06's server-authoritative counterpart to
 * Demo 05 and is reused as the player in Demo 07. 
 */

public class KitchenMovement : NetworkBehaviour
{
    [SerializeField] WaterGun_KF waterMortalGun;
    [SerializeField] WaterGun_KF waterGhostGun;
    [SerializeField] private GameObject cinemachineCamera;
    [SerializeField] private Transform cameraTransform;
    [SerializeField] private Animator animator;
    [SerializeField] private Animator ghostAnimator;
    [SerializeField] private GameObject mortalPrefab;
    [SerializeField] private GameObject ghostPrefab;
    [SerializeField] private Transform shoulder;
    // [SerializeField] AudioClip[] footstepSounds;
    [SerializeField] AudioSource footstepsAudioSource;
    [SerializeField] float pitchVariation = 0.2f;
    private KitchenTimer timer;


    public float speed = 5f;

    bool isAudioPlaying;

    private Rigidbody mortalRb;
    private Rigidbody ghostRb;
    private WaterGun_KF activeGun;

    private Vector3 serverMoveDirection;
    private Vector3 lastSentDirection;
    private bool hasMovementInput;
    private void Awake()
    {
        timer = FindAnyObjectByType<KitchenTimer>();
        mortalRb = mortalPrefab.GetComponent<Rigidbody>();
        ghostRb = ghostPrefab.GetComponent<Rigidbody>();
    }

    private System.Collections.IEnumerator CheckRosterAfterSpawn()
    {
        var wait = new WaitForSeconds(0.5f);
        while (IsSpawned)
        {
            var player = PlayerRoster.Local?.FindByClientId(OwnerClientId);
            if (player.HasValue)
            {
                bool isGhost = player.Value.Team == GameTeam.Ghost;
                activeGun = isGhost ? waterGhostGun : waterMortalGun;
                mortalPrefab.SetActive(!isGhost);
                ghostPrefab.SetActive(isGhost);
                if (IsServer && timer != null)
                    timer.RegisterPlayer(player.Value.PlayerId);
                yield break;
            }
            yield return wait;
        }
    }

    public override void OnNetworkSpawn()
    {
        name = $"Server Movement Player {OwnerClientId}";

        if (IsServer)
            transform.position = Vector3.zero;

        if (cinemachineCamera != null)
            cinemachineCamera.SetActive(IsOwner);

        lastSentDirection = Vector3.zero;
        StartCoroutine(CheckRosterAfterSpawn());
    }

    public override void OnNetworkDespawn()
    {
        Debug.Log($"[ServerMovement] {name} despawned | ownerClientId={OwnerClientId}");
    }

    void Update()
    {
        if (!IsSpawned || !IsOwner || Keyboard.current == null || timer == null)
            return;

        bool roundActive = timer.RoundActive;
        if (activeGun != null)
            activeGun.SetTriggerHeld(roundActive && Keyboard.current.eKey.isPressed);
        if (!roundActive)
            return;

        float horizontalDirection = 0f;
        float verticalDirection = 0f;
        if (Keyboard.current.aKey.isPressed) horizontalDirection -= 1f;
        if (Keyboard.current.dKey.isPressed) horizontalDirection += 1f;
        if (Keyboard.current.sKey.isPressed) verticalDirection -= 1f;
        if (Keyboard.current.wKey.isPressed) verticalDirection += 1f;

        Vector3 forward = cameraTransform.forward;
        Vector3 right = cameraTransform.right;

        forward.y = 0f;
        right.y = 0f;

        forward.Normalize();
        right.Normalize();

        Vector3 combinedMovement = (forward * verticalDirection + right * horizontalDirection).normalized;
        if (combinedMovement != lastSentDirection)
        {
            lastSentDirection = combinedMovement;
            MoveIntentRpc(combinedMovement);
        }
    }
    void LateUpdate()
    {
        if (!IsOwner) return;

        UpdateCameraTarget();
    }

    [Rpc(SendTo.Server)]
    void MoveIntentRpc(Vector3 direction, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId)
            return;
        if (timer == null || !timer.RoundActive)
            return;
        serverMoveDirection = Vector3.ClampMagnitude(direction, 1f);
        hasMovementInput = serverMoveDirection != Vector3.zero;
    }

    void FixedUpdate() 
    {
        if (!IsSpawned || !IsServer)
            return;

        bool isMoving = timer != null && timer.RoundActive && hasMovementInput;

        if (animator != null)
        {
            animator.SetBool("IsMoving", isMoving);
        }

        if (ghostAnimator != null)
        {
            ghostAnimator.SetBool("IsMoving", isMoving);
        }

        if (!isMoving)
        {
            if (isAudioPlaying)
                StopFootstepsAudio();
            return;
        }

        Vector3 movement = serverMoveDirection * speed * Time.fixedDeltaTime;

        if (mortalPrefab.activeSelf && mortalRb != null)
            mortalRb.MovePosition(mortalRb.position + movement);

        if (ghostPrefab.activeSelf && ghostRb != null)
            ghostRb.MovePosition(ghostRb.position + movement);

        if (!isAudioPlaying)
        {
            PlayFootstepsAudio();
            isAudioPlaying = true;
        }
    }


    void UpdateCameraTarget() // if this isn't here, ghost team won't be able to utilize camera
    {
        Transform activeModel = null; 
        if (ghostPrefab != null && ghostPrefab.activeSelf)
            activeModel = ghostPrefab.transform;
        else if (mortalPrefab != null && mortalPrefab.activeSelf)
            activeModel = mortalPrefab.transform;
        if (activeModel != null && shoulder != null)
        {
            shoulder.position = activeModel.position + activeModel.rotation * new Vector3(1.0f, 0f, 0.5f);
        }
    }

    void PlayFootstepsAudio()
    {
        footstepsAudioSource.pitch = Random.Range(1 - pitchVariation, 1 + pitchVariation);
        footstepsAudioSource.Play();
    }

    void StopFootstepsAudio()
    {
        isAudioPlaying = false;
        footstepsAudioSource.Stop();
    }
}
