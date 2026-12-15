using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine.UI;
using TMPro;

public class ArcadePlayer : NetworkBehaviour
{
    internal static readonly HashSet<ArcadePlayer> SpawnedPlayers = new();

    [Header("Player Properties")]
    [SerializeField] private Camera playerCamera;

    [SerializeField] private Light playerFlashlight;

    [SerializeField] private float speed;
    [SerializeField] private float jumpForce = 5f;

    [Header("Player UI")]
    [SerializeField] private GameObject playerCanvas;

    [Header("Run Meter")]
    [SerializeField] private Slider runMeter;

    private float maxStamina = 100f;
    private float currentStamina = 100f;
    private float staminaDrain = 20f;
    private float staminaRecovery = 15f;

    private bool exhausted = false;

    [Header("Flashlight Meter")]
    [SerializeField] private Slider flashlightMeter;

    [SerializeField] private TextMeshProUGUI flashlightLifeTMP;
    [SerializeField] private TextMeshProUGUI flashlightLifeDeadTMP;

    private float maxFlashlightLife = ArcadeGameManager.GameDuration / 3f;
    private float flashlightLife = ArcadeGameManager.GameDuration / 2f;

    [Header("Arcade Machine UI")]
    [SerializeField] private TextMeshProUGUI availableArcadeMachineTMP;
    [SerializeField] private TextMeshProUGUI fixedArcadeMachineTMP;
    [SerializeField] private TextMeshProUGUI arcadeMachineAlreadyFixedTMP;

    [Header("Audio")]
    [SerializeField] private AudioSource walkingSound;
    [SerializeField] private AudioSource flashlightSound;
    [SerializeField] private AudioSource jumpSound;

    [Header("Repair Meter")]
    [SerializeField] private Slider repairMeter;

    private ArcadeMachine repairingMachine;

    [Header("Other Variables")]
    private InputSystem_Actions inputSystemActions;

    private ArcadeGameManager gameManager;

    private Rigidbody playerRigidbody;
    private NetworkTransform networkTransform;
    private float respawnProtectedUntil;
    private Image runFill;
    private Image flashlightFill;
    private Image repairFill;
    private int displayedFlashlightSeconds = -1;

    internal bool CanBeCaught => IsSpawned && Time.time >= respawnProtectedUntil;

    private Vector2 moveInput;

    private float arcadeMachineInteractionRange = 2f;

    private NetworkVariable<bool> flashlightActive = new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    private float defaultSpeed = 5f;
    private float messageTimer = 0f;
    private float flashlightMessageTimer = 0f;

    private bool runHeld = false;
    private bool jump = false;

    private void Awake()
    {
        inputSystemActions = new InputSystem_Actions();

        playerRigidbody = GetComponent<Rigidbody>();
        networkTransform = GetComponent<NetworkTransform>();

        playerFlashlight.enabled = false;
    }

    public override void OnNetworkSpawn()
    {
        SpawnedPlayers.Add(this);
        gameManager = FindAnyObjectByType<ArcadeGameManager>();

        playerCamera.enabled = IsOwner;

        ArcadePlayerCamera cameraController = playerCamera.GetComponent<ArcadePlayerCamera>();

        if (cameraController != null)
        {
            cameraController.enabled = IsOwner;
        }

        flashlightActive.OnValueChanged += FlashlightUpdate;

        playerFlashlight.enabled = flashlightActive.Value;

        playerCanvas.SetActive(IsOwner);

        if (!IsOwner)
        {
            return;
        }

        runMeter.minValue = 0f;
        runMeter.maxValue = maxStamina;
        runMeter.value = currentStamina;
        runMeter.interactable = false;

        flashlightMeter.minValue = 0f;
        flashlightMeter.maxValue = maxFlashlightLife;
        flashlightMeter.value = flashlightLife;
        flashlightMeter.wholeNumbers = false;
        flashlightMeter.interactable = false;

        UpdateFlashlightText();
        flashlightLifeDeadTMP.gameObject.SetActive(false);

        availableArcadeMachineTMP.gameObject.SetActive(false);

        fixedArcadeMachineTMP.gameObject.SetActive(false);

        arcadeMachineAlreadyFixedTMP.gameObject.SetActive(false);

        repairMeter.minValue = 0f;
        repairMeter.maxValue = 5f;
        repairMeter.value = 0f;
        repairMeter.wholeNumbers = false;
        repairMeter.interactable = false;
        repairMeter.gameObject.SetActive(false);

        runFill = runMeter.fillRect != null ? runMeter.fillRect.GetComponent<Image>() : null;
        flashlightFill = flashlightMeter.fillRect != null ? flashlightMeter.fillRect.GetComponent<Image>() : null;
        repairFill = repairMeter.fillRect != null ? repairMeter.fillRect.GetComponent<Image>() : null;
        UpdateSliderColor(runMeter, runFill);
        UpdateSliderColor(flashlightMeter, flashlightFill);
        UpdateSliderColor(repairMeter, repairFill);

        inputSystemActions.ArcadePlayer.Move.performed += OnMove;
        inputSystemActions.ArcadePlayer.Move.canceled += OnMove;

        inputSystemActions.ArcadePlayer.Run.performed += OnRun;
        inputSystemActions.ArcadePlayer.Run.canceled += OnRun;

        inputSystemActions.ArcadePlayer.Jump.performed += OnJump;

        inputSystemActions.ArcadePlayer.Interact.performed += OnInteract;

        inputSystemActions.ArcadePlayer.Flash.performed += OnFlash;

        inputSystemActions.Enable();
    }
    
    public override void OnNetworkDespawn()
    {
        SpawnedPlayers.Remove(this);
        flashlightActive.OnValueChanged -= FlashlightUpdate;

        if (!IsOwner)
        {
            return;
        }

        inputSystemActions.ArcadePlayer.Move.performed -= OnMove;
        inputSystemActions.ArcadePlayer.Move.canceled -= OnMove;

        inputSystemActions.ArcadePlayer.Run.performed -= OnRun;
        inputSystemActions.ArcadePlayer.Run.canceled -= OnRun;

        inputSystemActions.ArcadePlayer.Jump.performed -= OnJump;

        inputSystemActions.ArcadePlayer.Interact.performed -= OnInteract;

        inputSystemActions.ArcadePlayer.Flash.performed -= OnFlash;

        inputSystemActions.Disable();
    }

    internal void RespawnAt(Transform spawnPoint)
    {
        if (!IsServer || !CanBeCaught)
        {
            return;
        }

        // Prevent adjacent monsters from catching this player while the owner applies the teleport.
        respawnProtectedUntil = Time.time + 2f;
        RespawnOwnerRpc(spawnPoint.position, spawnPoint.rotation);
    }

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    private void RespawnOwnerRpc(Vector3 position, Quaternion rotation)
    {
        playerRigidbody.linearVelocity = Vector3.zero;
        playerRigidbody.angularVelocity = Vector3.zero;
        playerRigidbody.position = position;
        playerRigidbody.rotation = rotation;
        jump = false;
        repairingMachine = null;
        networkTransform.Teleport(position, rotation, transform.localScale);
        gameManager.ShowCaughtNotice();
    }

    private void Update()
    {
        if (!IsOwner || !IsSpawned)
        {
            return;
        }

        WalkingSound();

        if (messageTimer > 0f)
        {
            messageTimer -= Time.deltaTime;

            if (messageTimer <= 0f)
            {
                fixedArcadeMachineTMP.gameObject.SetActive(false);

                arcadeMachineAlreadyFixedTMP.gameObject.SetActive(false);
            }
        }

        if (flashlightMessageTimer > 0f)
        {
            flashlightMessageTimer -= Time.deltaTime;

            if (flashlightMessageTimer <= 0f)
            {
                flashlightLifeDeadTMP.gameObject.SetActive(false);
            }
        }

        if (repairingMachine != null && repairingMachine.AlreadyFixed)
        {
            fixedArcadeMachineTMP.gameObject.SetActive(true);

            messageTimer = 3f;

            repairingMachine = null;
        }

        if (gameManager.GameEnded)
        {
            availableArcadeMachineTMP.gameObject.SetActive(false);

            repairMeter.gameObject.SetActive(false);

            flashlightActive.Value = false;

            return;
        }

        UpdateStamina();
        UpdateFlashlight();
        UpdateRepair();
    }

    private void FixedUpdate()
    {
        if (!IsOwner || !IsSpawned || playerRigidbody.isKinematic)
        {
            return;
        }

        if (gameManager.GameEnded)
        {
            jump = false;

            playerRigidbody.linearVelocity = new Vector3(0f, playerRigidbody.linearVelocity.y, 0f);

            return;
        }

        if (runHeld && !exhausted)
        {
            speed = defaultSpeed * 2;
            walkingSound.pitch = 1.5f;
        }
        else
        {
            speed = defaultSpeed;
            walkingSound.pitch = 1f;
        }

        Vector3 movePosition = transform.right * moveInput.x + transform.forward * moveInput.y;

        movePosition = Vector3.ClampMagnitude(movePosition, 1f);

        playerRigidbody.linearVelocity = new Vector3(movePosition.x * speed, playerRigidbody.linearVelocity.y, movePosition.z * speed);

        if (jump)
        {
            playerRigidbody.linearVelocity = new Vector3(playerRigidbody.linearVelocity.x, jumpForce, playerRigidbody.linearVelocity.z);
        }

        jump = false;
        
        
    }

    private void UpdateStamina()
    {
        if (runHeld && !exhausted && moveInput != Vector2.zero)
        {
            currentStamina -= staminaDrain * Time.deltaTime;
        }
        else
        {
            currentStamina += staminaRecovery * Time.deltaTime;
        }

        currentStamina = Mathf.Clamp(currentStamina, 0f, maxStamina);

        if (currentStamina <= 0f)
        {
            exhausted = true;
        }

        if (currentStamina > 10f)
        {
            exhausted = false;
        }

        runMeter.value = currentStamina;

        UpdateSliderColor(runMeter, runFill);
    }

    private void UpdateFlashlight()
    {
        if (!gameManager.GameStarted)
        {
            return;
        }

        if (flashlightActive.Value)
        {
            flashlightLife -= Time.deltaTime;
            flashlightLife = Mathf.Max(0f, flashlightLife);
    
            if (flashlightLife <= 0f)
            {
                flashlightActive.Value = false;
                flashlightLifeDeadTMP.gameObject.SetActive(true);
                flashlightMessageTimer = 3f;
            }
        }
    
        UpdateFlashlightText();
        flashlightMeter.value = flashlightLife;
    
        UpdateSliderColor(flashlightMeter, flashlightFill);
    }

    private void UpdateFlashlightText()
    {
        int remainingSeconds = Mathf.CeilToInt(flashlightLife);
        if (remainingSeconds != displayedFlashlightSeconds)
        {
            displayedFlashlightSeconds = remainingSeconds;
            flashlightLifeTMP.SetText("{0}", remainingSeconds);
        }
    }
    
    private void UpdateRepair()
    {
        ArcadeMachine machine = FindClosestMachine();
    
        bool canRepair = gameManager.GameStarted && machine != null && !machine.AlreadyFixed;
    
        availableArcadeMachineTMP.gameObject.SetActive(canRepair);
    
        repairMeter.gameObject.SetActive(canRepair);
    
        if (canRepair)
        {
            repairMeter.value = machine.RepairProgress;
    
            UpdateSliderColor(repairMeter, repairFill);
        }
    }
    
    private void UpdateSliderColor(Slider slider, Image fill)
    {
    
        if (fill == null)
        {
            return;
        }
    
        float percentage = slider.normalizedValue * 100f;
    
        if (percentage < 40f)
        {
            fill.color = Color.red;
        }
        else if (percentage < 70f)
        {
            fill.color = Color.yellow;
        }
        else
        {
            fill.color = Color.green;
        }
    }

    private void WalkingSound()
    {
        if (moveInput.magnitude > 0.1f)
        {
            if (!walkingSound.isPlaying)
            {
                walkingSound.Play();
            }
        }
        else
        {
            walkingSound.Stop();
        }
    }
    
    private void OnMove(InputAction.CallbackContext ctx)
    {
        moveInput = ctx.ReadValue<Vector2>();
    }
    
    private void OnRun(InputAction.CallbackContext ctx)
    {
        runHeld = ctx.ReadValueAsButton();
    }
    
    private void OnJump(InputAction.CallbackContext ctx)
    {
        if (!IsOwner || !IsSpawned || gameManager.GameEnded || playerRigidbody.isKinematic)
        {
            return;
        }
        
        if (Mathf.Abs(playerRigidbody.linearVelocity.y) < 0.01f)
        {
            jump = true;
            jumpSound.PlayOneShot(jumpSound.clip);
        }
    }
    
    private ArcadeMachine FindClosestMachine()
    {
        var machines = gameManager.Machines;
        ArcadeMachine closestMachine = null;
    
        float closestDistance = arcadeMachineInteractionRange * arcadeMachineInteractionRange;
    
        foreach (ArcadeMachine machine in machines)
        {
            float repairDistance = (transform.position - machine.transform.position).sqrMagnitude;
    
            if (machine.IsSpawned && repairDistance <= closestDistance)
            {
                closestMachine = machine;
                closestDistance = repairDistance;
            }
        }
    
        return closestMachine;
    }
    
    private void OnInteract(InputAction.CallbackContext ctx)
    {
        if (!gameManager.GameStarted || gameManager.GameEnded)
        {
            return;
        }
    
        ArcadeMachine closestMachine = FindClosestMachine();
    
        if (closestMachine == null)
        {
            return;
        }
    
        if (!closestMachine.AlreadyFixed)
        {
            repairingMachine = closestMachine;
    
            RepairArcadeMachineRpc(closestMachine.NetworkObjectId);
        }
        else
        {
            arcadeMachineAlreadyFixedTMP.gameObject.SetActive(true);
    
            messageTimer = 3f;
        }
    }
    
    [Rpc(SendTo.Server)]
    private void RepairArcadeMachineRpc(ulong machineId,RpcParams rpcParams = default)
    {
        ulong clientId = rpcParams.Receive.SenderClientId;
        
        if (!IsSpawned || clientId != OwnerClientId)
        {
            return;
        }
        
        if (!NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(machineId, out NetworkObject machineObject))
        {
            return;
        }
        
        ArcadeMachine machine = machineObject.GetComponent<ArcadeMachine>();
        
        if (machine == null || machine.AlreadyFixed)
        {
            return;
        }
        
        if (gameManager == null || !gameManager.GameStarted || gameManager.GameEnded)
        {
            return;
        }
        
        float distance = (transform.position - machine.transform.position).sqrMagnitude;

        if (distance > arcadeMachineInteractionRange * arcadeMachineInteractionRange)
        {
            return;
        }
        
        machine.RepairMachine(clientId);
    }
    
    private void OnFlash(InputAction.CallbackContext ctx)
    {
        if (!gameManager.GameStarted || gameManager.GameEnded)
        {
            return;
        }
        flashlightSound.PlayOneShot(flashlightSound.clip);
    
        if (flashlightActive.Value)
        {
            flashlightActive.Value = false;
    
            return;
        }
    
        if (flashlightLife <= 0f)
        {
            flashlightLifeDeadTMP.gameObject.SetActive(true);
            flashlightMessageTimer = 3f;
    
            return;
        }
    
        flashlightActive.Value = true;
    }
    
    private void FlashlightUpdate(bool oldValue, bool newValue)
    {
        playerFlashlight.enabled = newValue;
    }
}