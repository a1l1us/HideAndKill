/*
using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem;
using UnityEngine.SocialPlatforms;

[RequireComponent(typeof(CapsuleCollider))]
public class RigidPlayerController : MonoBehaviour
{
    [Header("Movement Attributes")]
    [SerializeField] private float moveSpeed;
    [SerializeField] private float groundedLinearDamp;
    [SerializeField] private float airLinearDamp;
    [Header("Jumping Attributes")]
    [SerializeField] private float jumpForce;
    [SerializeField] private int maxJumpCounter = 1;
    [Header("Mouse Sens")]
    [SerializeField] private float mouseXSens;
    [SerializeField] private float mouseYSens;

    [Tooltip("Up Down Look Range must be a positive int")]
    [SerializeField] private int upDownLookRange;
    
    private int jumpCounter;
    private bool jumpRequested;

    [Header("Ground Check Stuff")]
    [SerializeField] private LayerMask groundLayer;
    [SerializeField] private float groundCheckOffset = 0.05f;
    private bool isGrounded;

    [Header("References")]
    [SerializeField] private Camera playerCam;
    [SerializeField] private Rigidbody rb;
    [SerializeField] private PlayerInputHandler pInputHandler;
    
    private CapsuleCollider capCollider;
    private float verticalRotation;
    private Vector3 currentForce;

    void Awake()
    {
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;

        capCollider = GetComponent<CapsuleCollider>();
    }

    // Update is called once per frame
    void Update()
    {
        HandleGroundCheck();
        HandleMovement();
        HandleRotation();
        HandleJumpInput();
    }

    void FixedUpdate()
    {
        rb.AddForce(currentForce, ForceMode.VelocityChange);
        
        //Jumping here
        if (jumpRequested)
        {
            //Reset the vertical velocity before jumping or else it just cancels out the fall if that makes sense
            rb.linearVelocity = new Vector3(rb.linearVelocity.x, 0f, rb.linearVelocity.z);
            
            rb.AddForce(transform.up * jumpForce, ForceMode.Impulse);
            jumpRequested = false;
        }
    }

    void HandleGroundCheck()
    {
        //Calculate the center of the sphere at the bottom of the capsule
        //height/2 to get to the bottom and add the radius back so the sphere fits inside the capsule tip
        Vector3 spherePosition = transform.position + capCollider.center - (Vector3.up * (capCollider.height / 2 - capCollider.radius));
        
        spherePosition.y -= groundCheckOffset;

        //Check for Ground layer colliders
        isGrounded = Physics.CheckSphere(spherePosition, capCollider.radius, groundLayer, QueryTriggerInteraction.Ignore);

        if (isGrounded)
        {
            rb.linearDamping = groundedLinearDamp;
            jumpCounter = maxJumpCounter;
        }
        else
        {
            rb.linearDamping = airLinearDamp;
        }
    }

    void HandleRotation()
    {
        float mouseXRotation = pInputHandler.RotationInput.x * mouseXSens;
        float mouseYRotation = pInputHandler.RotationInput.y * mouseYSens;
        
        //Vertical camera rotation
        verticalRotation = Mathf.Clamp(verticalRotation - mouseYRotation, -upDownLookRange, upDownLookRange);
        playerCam.transform.localRotation = Quaternion.Euler(verticalRotation, 0, 0);

        //Horizontal player rotation
        transform.Rotate(0,mouseXRotation,0);
    }

    void HandleMovement()
    {
        float movementX = pInputHandler.MovementInput.x * moveSpeed;
        float movementY = pInputHandler.MovementInput.y * moveSpeed;
        
        Vector3 localMove = new Vector3(movementX, 0, movementY);

        currentForce = transform.TransformDirection(localMove);
    }

    void HandleJumpInput()
    {
        if (pInputHandler.JumpTriggered)
        {
            if (isGrounded)
            {
                jumpRequested = true;
            }
            else if (jumpCounter > 0)
            {
                jumpRequested = true;
                jumpCounter--;
            }
        }
    }

    //Draws the ground check sphere in the scene
    private void OnDrawGizmosSelected()
    {
        if (capCollider == null) capCollider = GetComponent<CapsuleCollider>();
        if (capCollider == null) return;

        Vector3 spherePosition = transform.position + capCollider.center - (Vector3.up * (capCollider.height / 2 - capCollider.radius));
        spherePosition.y -= groundCheckOffset;

        Gizmos.color = isGrounded ? Color.green : Color.red;
        Gizmos.DrawWireSphere(spherePosition, capCollider.radius);
    }
}
*/
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>Movement state, replicated to other players so they can match colliders / animation.</summary>
public enum PlayerMoveState : byte
{
    Grounded,
    Sliding,
    Airborne,
    WallRunning,
    Crouching
}

/// <summary>
/// Rigidbody first-person controller: walking / crouch, slopes, sliding, wall running, bunny hopping,
/// semi-auto shooting with reloading, and owner-authoritative multiplayer (Netcode for GameObjects 2.x).
///
/// Required on the player prefab:
///   NetworkObject, NetworkTransform (Authority Mode = Owner, Interpolate = true),
///   NetworkRigidbody (Use Rigidbody for Motion = true, Auto Update Kinematic State = true),
///   Rigidbody, CapsuleCollider (Y axis), PlayerInputHandler, and this script.
///
/// PlayerInputHandler must expose:
///   Vector2 MovementInput, Vector2 RotationInput, bool JumpTriggered,
///   bool CrouchHeld, bool ShootHeld, and bool ReloadHeld.
/// JumpTriggered must remain true while the button is held to support hold-to-bhop.
/// ShootHeld / ReloadHeld should be true while the button is down. This script detects the press itself,
/// so holding left click can never fire more than one shot.
/// </summary>
[RequireComponent(typeof(CapsuleCollider))]
[RequireComponent(typeof(Rigidbody))]
public class RigidPlayerController : NetworkBehaviour
{
    // =====================================================================================
    //  Inspector
    // =====================================================================================

    [Header("Movement Attributes")]
    [Tooltip("Default walking speed in m/s.")]
    [SerializeField] private float moveSpeed = 9f;
    [Tooltip("How quickly you reach your target speed on the ground. Keep this >= Ground Friction.")]
    [SerializeField] private float groundAcceleration = 10f;
    [Tooltip("How quickly you lose speed on the ground (also what slows you after a landing without a hop).")]
    [SerializeField] private float groundFriction = 8f;
    [Tooltip("Hard cap on horizontal speed in every state. Stops bhop / slide speed running away.")]
    [SerializeField] private float maxHorizontalSpeed = 25f;
    [SerializeField] private float gravityMultiplier = 1.5f;
    [SerializeField] private float maxFallSpeed = 50f;

    [Header("Jumping Attributes")]
    [Tooltip("Jump impulse. Upward speed gained is jumpForce / rigidbody mass.")]
    [SerializeField] private float jumpForce = 6f;
    [Tooltip("Extra jumps allowed while airborne (1 = double jump). Set to 0 for classic bhop timing.")]
    [SerializeField] private int maxJumpCounter = 1;

    [Header("Bunny Hopping")]
    [Tooltip("Hold jump to keep hopping the instant you land (no speed lost to friction).")]
    [SerializeField] private bool holdJumpToBhop = true;
    [Tooltip("A jump pressed this many seconds before landing still counts as a hop.")]
    [SerializeField] private float jumpBufferTime = 0.12f;
    [Tooltip("A jump within this many seconds of landing counts as a chained hop.")]
    [SerializeField] private float bhopWindow = 0.15f;
    [Tooltip("Extra speed (m/s) gained on every chained hop while already moving at walk speed or faster.")]
    [SerializeField] private float bhopSpeedGain = 0.5f;
    [Tooltip("Air acceleration in m/s^2. Strafing while turning gains speed (Quake / Source style).")]
    [SerializeField] private float airAcceleration = 30f;
    [Tooltip("Air control speed cap along your input direction (m/s). Higher = more air control.")]
    [SerializeField] private float airSpeedCap = 7f;

    [Header("Mouse Sens")]
    [SerializeField] private float mouseXSens;
    [SerializeField] private float mouseYSens;

    [Tooltip("Up Down Look Range must be a positive int")]
    [SerializeField] private int upDownLookRange;

    [Header("Ground Check Stuff")]
    [SerializeField] private LayerMask groundLayer;
    [Tooltip("How far below the capsule still counts as grounded.")]
    [SerializeField] private float groundCheckOffset = 0.05f;
    [Tooltip("Steepest surface (degrees) you can walk, stand and jump on.")]
    [SerializeField, Range(0f, 89f)] private float maxSlopeAngle = 45f;
    [Tooltip("While grounded, ground this far below is snapped to (keeps you glued going downhill / over crests).")]
    [SerializeField] private float groundSnapDistance = 0.4f;

    [Header("Crouching")]
    [Tooltip("Walking speed in m/s while crouched. You crouch when you press crouch and are too slow to slide.")]
    [SerializeField] private float crouchSpeed = 3.5f;
    [Tooltip("Capsule height while crouched, as a fraction of standing height.")]
    [SerializeField, Range(0.3f, 0.9f)] private float crouchHeightMultiplier = 0.6f;

    [Header("Sliding")]
    [Tooltip("Minimum speed needed to start a slide.")]
    [SerializeField] private float slideMinSpeed = 6f;
    [Tooltip("Slide ends when speed drops below this.")]
    [SerializeField] private float slideEndSpeed = 3f;
    [Tooltip("Speed (m/s) added when a slide starts.")]
    [SerializeField] private float slideBoost = 2f;
    [Tooltip("Speed lost per second on flat ground while sliding.")]
    [SerializeField] private float slideFriction = 2.5f;
    [Tooltip("Degrees per second you can steer while sliding.")]
    [SerializeField] private float slideSteerSpeed = 60f;
    [Tooltip("Seconds before another slide can start.")]
    [SerializeField] private float slideCooldown = 0.5f;
    [Tooltip("Minimum time a slide lasts, so a buffered crouch tap can start one.")]
    [SerializeField, Min(0f)] private float slideMinimumDuration = 0.2f;
    [Tooltip("Crouch pressed this many seconds before landing / reaching speed still starts a slide.")]
    [SerializeField] private float slideBufferTime = 0.2f;
    [Tooltip("Capsule height while sliding, as a fraction of standing height.")]
    [SerializeField, Range(0.3f, 0.9f)] private float slideHeightMultiplier = 0.5f;

    [Header("Wall Running")]
    [Tooltip("Layers you can wall run on. Leave as Nothing to use the Ground Layer.")]
    [SerializeField] private LayerMask wallLayer;
    [Tooltip("How far beyond the capsule surface a wall is detected.")]
    [SerializeField] private float wallCheckDistance = 0.3f;
    [Tooltip("Minimum horizontal speed needed to latch onto a wall.")]
    [SerializeField] private float wallRunMinSpeed = 5f;
    [Tooltip("Speed you accelerate to along the wall (never slows you if you are faster).")]
    [SerializeField] private float wallRunSpeed = 9f;
    [SerializeField] private float wallRunAcceleration = 15f;
    [Tooltip("Slow downward drift while wall running (m/s).")]
    [SerializeField] private float wallRunSinkSpeed = 1f;
    [Tooltip("How quickly vertical speed settles to the sink speed when you latch on.")]
    [SerializeField] private float wallRunVerticalDamping = 25f;
    [Tooltip("Speed pressing you into the wall so you stay attached on slight curves.")]
    [SerializeField] private float wallRunStickSpeed = 2f;
    [SerializeField] private float wallRunMaxDuration = 2f;
    [Tooltip("Minimum height above the ground needed to start a wall run.")]
    [SerializeField] private float wallRunMinHeight = 1f;
    [Tooltip("Surfaces whose normal.y is above this are not wall-runnable (floors, slopes).")]
    [SerializeField, Range(0f, 0.5f)] private float wallRunMaxNormalY = 0.2f;
    [Tooltip("Seconds before you can latch onto a wall again after leaving one.")]
    [SerializeField] private float wallRunCooldown = 0.4f;
    [SerializeField] private float wallJumpUpSpeed = 7f;
    [SerializeField] private float wallJumpAwaySpeed = 6f;
    [Tooltip("Camera roll in degrees while wall running (leans away from the wall).")]
    [SerializeField] private float wallRunCameraTilt = 12f;
    [SerializeField] private float wallRunTiltSpeed = 8f;

    [Header("References")]
    [SerializeField] private Camera playerCam;
    [SerializeField] private Rigidbody rb;
    [SerializeField] private PlayerInputHandler pInputHandler;

    // =====================================================================================
    //  Constants
    // =====================================================================================

    private const float ProbeSkin = 0.05f;              // cast sphere is this much smaller than the capsule
    private const float SnapThreshold = 0.015f;         // gaps smaller than this are just contact offset
    private const float MaxSnapSpeed = 15f;
    private const float StopSpeed = 1.5f;               // friction floor so you actually come to a stop
    private const float JumpGroundIgnoreTime = 0.1f;    // ground is ignored this long after a jump
    private const float WallLostGrace = 0.12f;          // wall can vanish this long (door frames) without detaching
    private const float CameraHeightSmoothing = 14f;

    // =====================================================================================
    //  Runtime state
    // =====================================================================================

    // Replicated: written by the owner, read by everyone.
    private NetworkVariable<PlayerMoveState> netState = new NetworkVariable<PlayerMoveState>(
        PlayerMoveState.Airborne,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner);

    private PlayerMoveState moveState = PlayerMoveState.Airborne;

    private CapsuleCollider capCollider;
    private float standHeight;
    private Vector3 standCenter;
    private float colliderHeightFactor = 1f;   // 1 = standing, smaller = crouched / sliding
    private Vector3 camStandLocalPos;

    // Input (sampled in Update, consumed in FixedUpdate / Update)
    private Vector2 moveInput;
    private bool jumpHeld;
    private bool prevJumpHeld;
    private bool crouchHeld;
    private bool prevCrouchHeld;
    private bool shootHeld;
    private bool prevShootHeld;
    private bool shootPressed;
    private bool reloadHeld;
    private bool prevReloadHeld;
    private bool reloadPressed;
    private float jumpBufferTimer;
    private float slideBufferTimer;

    // Ground
    private bool isGrounded;
    private Vector3 groundNormal = Vector3.up;
    private float groundGap;
    private float groundIgnoreTimer;
    private float timeSinceLanded = 999f;
    private int jumpCounter;

    // Slide
    private float slideCooldownTimer;
    private float slideDurationTimer;
    // Wall run
    private Vector3 wallNormal;
    private Vector3 wallRunDir;
    private bool wallOnRight;
    private float wallRunTimer;
    private float wallLostTimer;
    private float wallRunCooldownTimer;

    // Weapon
    private PlayerCombat combat;
    private PlayerPowerAbilities powers;
    private PlayerMeleeCombat meleeCombat;

    // Camera
    private float verticalRotation;
    private float cameraTilt;
    private float desiredYaw;

    // =====================================================================================
    //  Properties
    // =====================================================================================

    /// <summary>True when this instance should run input + physics (owner, or no network session running).</summary>
    private bool HasControl
    {
        get
        {
            if (IsSpawned) return IsOwner && (combat == null || combat.Health > 0);

            // Allow an unnetworked player to work offline, but do not simulate an unspawned
            // network prefab as a locally controlled player while a session is active.
            NetworkManager manager = NetworkManager.Singleton;
            return manager == null || !manager.IsListening;
        }
    }
    private LayerMask WallMask => wallLayer.value != 0 ? wallLayer : groundLayer;

    /// <summary>True while the capsule is shorter than standing height (crouched or sliding).</summary>
    private bool IsColliderShrunk => colliderHeightFactor < 0.999f;

    /// <summary>Current movement state (replicated for remote players).</summary>
    public PlayerMoveState CurrentState => HasControl ? moveState : netState.Value;

    /// <summary>Weapon state, handy for a HUD later.</summary>
    public int AmmoInMagazine => combat != null ? combat.AmmoInMagazine : 0;
    public int ReserveAmmo => combat != null ? combat.ReserveAmmo : 0;
    public bool IsReloading => combat != null && combat.IsReloading;

    /// <summary>Teleports the owning player to its map spawn and synchronizes the controller's yaw state.</summary>
    public void ApplySpawnPose(Vector3 position, Quaternion rotation)
    {
        desiredYaw = rotation.eulerAngles.y;
        verticalRotation = 0f;
        cameraTilt = 0f;
        transform.SetPositionAndRotation(position, rotation);
        if (rb != null)
        {
            rb.position = position;
            rb.rotation = rotation;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }
        if (playerCam != null) playerCam.transform.localRotation = Quaternion.identity;
    }

    // =====================================================================================
    //  Lifecycle / networking
    // =====================================================================================

    private void Awake()
    {
        capCollider = GetComponent<CapsuleCollider>();
        if (rb == null) rb = GetComponent<Rigidbody>();
        if (playerCam == null) playerCam = GetComponentInChildren<Camera>(true);
        if (pInputHandler == null) pInputHandler = GetComponentInChildren<PlayerInputHandler>(true);
        combat = GetComponent<PlayerCombat>();
        powers = GetComponent<PlayerPowerAbilities>();
        meleeCombat = GetComponent<PlayerMeleeCombat>();
        if (powers == null) powers = gameObject.AddComponent<PlayerPowerAbilities>();
        if (pInputHandler == null)
        {
            Debug.LogError("RigidPlayerController requires a PlayerInputHandler reference or child component.", this);
            enabled = false;
            return;
        }

        if (capCollider.direction != 1)
        {
            Debug.LogWarning("RigidPlayerController expects the CapsuleCollider Direction to be Y-Axis.", this);
        }

        standHeight = capCollider.height;
        standCenter = capCollider.center;
        maxJumpCounter = Mathf.Max(0, maxJumpCounter);
        jumpCounter = maxJumpCounter;
        if (playerCam != null) camStandLocalPos = playerCam.transform.localPosition;
        desiredYaw = rb.rotation.eulerAngles.y;

// Continuous collision detection prevents fast falls from tunneling through thin floors.
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

        // This controller owns velocity and gravity completely.
        rb.useGravity = false;
        rb.freezeRotation = true;
        rb.linearDamping = 0f;

        // Zero friction so you never stick to walls / ceilings while moving. Only if you haven't assigned your own.
        if (capCollider.sharedMaterial == null)
        {
            PhysicsMaterial noFriction = new PhysicsMaterial();
            noFriction.name = "PlayerNoFriction";
            noFriction.dynamicFriction = 0f;
            noFriction.staticFriction = 0f;
            noFriction.bounciness = 0f;
            noFriction.frictionCombine = PhysicsMaterialCombine.Minimum;
            noFriction.bounceCombine = PhysicsMaterialCombine.Minimum;
            capCollider.sharedMaterial = noFriction;
        }
    }

    private void Start()
    {
        // No network session: run as a plain local player so you can test in any scene.
        if (!IsSpawned) ApplyControlMode();
    }

    public override void OnNetworkSpawn()
    {
        netState.OnValueChanged += OnNetStateChanged;
        ApplyControlMode();
    }

    public override void OnNetworkDespawn()
    {
        netState.OnValueChanged -= OnNetStateChanged;
    }

    public override void OnGainedOwnership()
    {
        ApplyControlMode();
    }

    public override void OnLostOwnership()
    {
        ApplyControlMode();
    }

    /// <summary>Owner: camera, listener, cursor and physics on. Everyone else: driven by NetworkTransform only.</summary>
    private void ApplyControlMode()
    {
        bool control = HasControl;

        if (playerCam != null)
        {
            playerCam.enabled = control;
            AudioListener listener = playerCam.GetComponent<AudioListener>();
            if (listener != null) listener.enabled = control;
        }

        rb.isKinematic = !control;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        if (pInputHandler != null) pInputHandler.enabled = control;

        if (control)
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
        else
        {
            ApplyRemoteColliderState();
        }
    }

    private void OnNetStateChanged(PlayerMoveState previous, PlayerMoveState current)
    {
        if (HasControl) return;
        ApplyRemoteColliderState();
    }

    /// <summary>Remote copies match the owner's capsule height (crouch / slide) from the replicated state.</summary>
    private void ApplyRemoteColliderState()
    {
        ApplyColliderHeight(TargetHeightFactor(netState.Value));
    }

    // =====================================================================================
    //  Update (input + camera + weapon) - owner only
    // =====================================================================================

    private void Update()
    {
        if (!HasControl) return;

        if (LeverObjective.IsLocalPlayerDefusing)
        {
            moveInput = Vector2.zero;
            crouchHeld = false;
            jumpHeld = false;
            shootHeld = false;
            shootPressed = false;
            reloadHeld = false;
            reloadPressed = false;
            HandleRotation();
            HandleCameraHeight();
            return;
        }

        ReadInput();
        HandleRotation();
        HandleCameraHeight();

        if (meleeCombat != null && meleeCombat.IsParrying)
        {
            moveInput = Vector2.zero;
            crouchHeld = false;
            jumpHeld = false;
            jumpBufferTimer = 0f;
            slideBufferTimer = 0f;
        }

        if (meleeCombat != null && meleeCombat.IsStunned)
        {
            moveInput = Vector2.zero;
            crouchHeld = false;
            jumpHeld = false;
            shootHeld = false;
            shootPressed = false;
            reloadHeld = false;
            reloadPressed = false;
            return;
        }

        ReadPowerInput();

        Keyboard keyboard = Keyboard.current;
        if (meleeCombat != null && keyboard != null)
        {
            if (keyboard.fKey.wasPressedThisFrame) meleeCombat.RequestMelee(playerCam != null ? playerCam.transform.forward : transform.forward);
            if (keyboard.vKey.wasPressedThisFrame) meleeCombat.RequestParry();
        }

        HandleWeapon();
    }

    private void ReadPowerInput()
    {
        Keyboard keyboard = Keyboard.current;
        if (powers == null || keyboard == null) return;
        if (keyboard.qKey.wasPressedThisFrame && playerCam != null)
            powers.RequestSelectedPower(playerCam.transform.position, playerCam.transform.forward);
    }

    private void ReadInput()
    {
        moveInput = Vector2.ClampMagnitude(pInputHandler.MovementInput, 1f);

        jumpHeld = pInputHandler.JumpTriggered;
        if (jumpHeld && !prevJumpHeld) jumpBufferTimer = jumpBufferTime;
        prevJumpHeld = jumpHeld;

        crouchHeld = pInputHandler.CrouchHeld;
        if (crouchHeld && !prevCrouchHeld) slideBufferTimer = slideBufferTime;
        prevCrouchHeld = crouchHeld;

        // Semi-auto: a shot / reload only registers on the frame the button goes down, never while it is held.
        shootHeld = pInputHandler.ShootHeld;
        shootPressed = shootHeld && !prevShootHeld;
        prevShootHeld = shootHeld;

        reloadHeld = pInputHandler.ReloadHeld;
        reloadPressed = reloadHeld && !prevReloadHeld;
        prevReloadHeld = reloadHeld;
    }

    private void HandleRotation()
    {
        float mouseXRotation = pInputHandler.RotationInput.x * mouseXSens;
        float mouseYRotation = pInputHandler.RotationInput.y * mouseYSens;

        //Vertical camera rotation
        verticalRotation = Mathf.Clamp(verticalRotation - mouseYRotation, -upDownLookRange, upDownLookRange);

        //Wall run camera roll: leans away from the wall (wall on the right -> positive roll)
        float targetTilt = 0f;
        if (moveState == PlayerMoveState.WallRunning)
        {
            targetTilt = wallOnRight ? wallRunCameraTilt : -wallRunCameraTilt;
        }
        cameraTilt = Mathf.Lerp(cameraTilt, targetTilt, 1f - Mathf.Exp(-wallRunTiltSpeed * Time.deltaTime));

        // Keep the owner camera responsive at render rate. Root yaw is applied
        // from the accumulated absolute yaw in FixedUpdate, avoiding relative
        // MoveRotation deltas against an interpolated Rigidbody pose.
        desiredYaw = Mathf.Repeat(desiredYaw + mouseXRotation, 360f);
        if (playerCam != null)
        {
            // Camera yaw tracks mouse input between physics steps, while the body
            // and collider continue rotating only on FixedUpdate.
            float localYaw = Mathf.DeltaAngle(transform.eulerAngles.y, desiredYaw);
            playerCam.transform.localRotation = Quaternion.Euler(verticalRotation, localYaw, cameraTilt);
        }
        if (combat != null) combat.SetCameraAim(verticalRotation, cameraTilt);
    }

    /// <summary>Lowers the camera by exactly the amount the capsule shrank while crouching / sliding.</summary>
    private void HandleCameraHeight()
    {
        if (playerCam == null) return;

        float drop = standHeight - capCollider.height;
        Vector3 target = camStandLocalPos - new Vector3(0f, drop, 0f);
        Transform camTransform = playerCam.transform;
        camTransform.localPosition = Vector3.Lerp(
            camTransform.localPosition, target, 1f - Mathf.Exp(-CameraHeightSmoothing * Time.deltaTime));
    }

    // =====================================================================================
    //  Shooting (semi-auto) + reloading - owner only
    // =====================================================================================

    private void HandleWeapon()
    {
        if (combat == null) return;
        if (reloadPressed) combat.RequestReload();
        if (shootPressed && playerCam != null) combat.RequestFire(playerCam.transform.forward);
    }
    // =====================================================================================
    //  FixedUpdate (all movement) - owner only
    // =====================================================================================

    private void FixedUpdate()
    {
        if (!HasControl)
        {
            if (IsSpawned) ApplyRemoteColliderState();
            return;
        }

        // Rotate the physics root only during the physics step. Changing its
        // Transform from Update can desynchronize the capsule and Rigidbody and
        // inject apparent vertical motion when turning, even while frozen.
        Quaternion facingRotation = Quaternion.Euler(0f, desiredYaw, 0f);
        rb.MoveRotation(facingRotation);

        if (meleeCombat != null && meleeCombat.IsParrying)
        {
            moveInput = Vector2.zero;
            crouchHeld = false;
            jumpHeld = false;
            jumpBufferTimer = 0f;
            slideBufferTimer = 0f;
        }

        if (LeverObjective.IsLocalPlayerDefusing || (meleeCombat != null && meleeCombat.IsMovementLocked))
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            return;
        }

        // Buy/wait phases freeze owner-simulated movement. Combat actions are
        // separately gated in PlayerCombat on the server.
        if (MatchDirector.Instance != null &&
            (MatchDirector.Instance.Phase == MatchPhase.WaitingForPlayers || MatchDirector.Instance.Phase == MatchPhase.Buy ||
             MatchDirector.Instance.Phase == MatchPhase.RoundIntermission))
        {
            rb.linearVelocity = Vector3.zero;
            return;
        }

        float dt = Time.fixedDeltaTime;
        Vector3 v = rb.linearVelocity;
        if (powers != null) powers.ApplyGrapplePull(ref v, dt);

        TickTimers(dt);

        // A grapple must be allowed to lift the player away from the surface.
        // Ground snapping/friction otherwise cancels the vertical component of
        // the pull and pins the player to the floor until they jump.
        bool grappled = powers != null && powers.IsGrappling;
        bool wasGrounded = isGrounded;
        if (grappled)
        {
            isGrounded = false;
            groundGap = 0f;
            groundNormal = Vector3.up;
            if (moveState == PlayerMoveState.Grounded || moveState == PlayerMoveState.Crouching || moveState == PlayerMoveState.Sliding)
                moveState = PlayerMoveState.Airborne;
        }
        else
        {
            ProbeGroundState(wasGrounded);
        }

        if (isGrounded)
        {
            if (!wasGrounded)
            {
                timeSinceLanded = 0f;
                if (crouchHeld) slideBufferTimer = slideBufferTime; // landing while holding crouch -> slide (or crouch)
            }
            jumpCounter = maxJumpCounter;
        }

        // 2) Reconcile the state with ground contact ------------------------------------
        if (isGrounded)
        {
            if (moveState == PlayerMoveState.Airborne || moveState == PlayerMoveState.WallRunning)
            {
                moveState = PlayerMoveState.Grounded;
            }
        }
        else if (moveState == PlayerMoveState.Grounded
                 || moveState == PlayerMoveState.Sliding
                 || moveState == PlayerMoveState.Crouching)
        {
            if (moveState == PlayerMoveState.Sliding) slideCooldownTimer = slideCooldown;
            moveState = PlayerMoveState.Airborne;
        }

        Vector3 inputWorld = facingRotation * new Vector3(moveInput.x, 0f, moveInput.y);

        // 3) End a slide? ---------------------------------------------------------------
        if (moveState == PlayerMoveState.Sliding)
        {
            float slideSpeed = Vector3.ProjectOnPlane(v, groundNormal).magnitude;
            if ((!crouchHeld && slideDurationTimer <= 0f) || slideSpeed < slideEndSpeed)
            {
                slideCooldownTimer = slideCooldown;
                moveState = PlayerMoveState.Grounded;
            }
        }

        // 4) Wall run start / maintain / stop -----------------------------------------------
        UpdateWallRun(v, dt);

        // 5) Jump or start a slide ------------------------------------------------------------
        ResolveJumpAndSlide(ref v);

        // 5b) Crouch in / out (a slide, if one started, has already taken priority) ----------------
        UpdateCrouchState();

        // 6) Movement for the current state ----------------------------------------------------
        switch (moveState)
        {
            case PlayerMoveState.Grounded:
            case PlayerMoveState.Crouching:
                GroundMove(ref v, inputWorld, dt);
                break;
            case PlayerMoveState.Sliding:
                SlideMove(ref v, inputWorld, dt);
                break;
            case PlayerMoveState.WallRunning:
                WallRunMove(ref v, dt);
                break;
            default:
                AirMove(ref v, inputWorld, dt);
                break;
        }

        ClampHorizontalSpeed(ref v);
        if (meleeCombat != null) meleeCombat.ApplyMeleeSlow(ref v, dt);
        rb.linearVelocity = v;

        // 7) Resize the capsule for the current state (growing back up needs headroom) ----------------
        ApplyColliderHeight(TargetHeightFactor(moveState));

        // 8) Replicate the state ------------------------------------------------------------------------
        if (IsSpawned && IsOwner && netState.Value != moveState)
        {
            netState.Value = moveState;
        }
    }

    private void TickTimers(float dt)
    {
        jumpBufferTimer = Mathf.Max(jumpBufferTimer - dt, 0f);
        slideBufferTimer = Mathf.Max(slideBufferTimer - dt, 0f);
        groundIgnoreTimer = Mathf.Max(groundIgnoreTimer - dt, 0f);
        slideCooldownTimer = Mathf.Max(slideCooldownTimer - dt, 0f);
        slideDurationTimer = Mathf.Max(slideDurationTimer - dt, 0f);
        wallRunCooldownTimer = Mathf.Max(wallRunCooldownTimer - dt, 0f);
        timeSinceLanded = Mathf.Min(timeSinceLanded + dt, 999f);
    }

    // =====================================================================================
    //  Ground detection (slope aware)
    // =====================================================================================

    private void ProbeGroundState(bool wasGrounded)
    {
        isGrounded = false;
        groundGap = 0f;

        // Right after a jump the ground is ignored so it can't cancel the jump.
        if (groundIgnoreTimer > 0f) return;

        // While already grounded, look further down so we stay glued over crests and small drops.
        float maxGap = wasGrounded ? Mathf.Max(groundSnapDistance, groundCheckOffset) : groundCheckOffset;

        if (!ProbeGround(maxGap, out float gap, out Vector3 surfaceNormal)) return;
        if (Vector3.Angle(surfaceNormal, Vector3.up) > maxSlopeAngle) return; // too steep to stand on

        isGrounded = true;
        groundNormal = surfaceNormal;
        groundGap = gap;
    }

    /// <summary>Sphere cast under the capsule. Returns the gap to the surface and its true normal.</summary>
    private bool ProbeGround(float maxGap, out float gap, out Vector3 normal)
    {
        gap = 0f;
        normal = Vector3.up;

        GetCapsule(out Vector3 lowerSphereCenter, out _, out float capsuleRadius);

        // The capsule's actual foot is one radius below the center of its lower hemisphere.
        Vector3 footPoint = lowerSphereCenter - Vector3.up * capsuleRadius;
        float probeRadius = Mathf.Max(Mathf.Min(capsuleRadius * 0.25f, 0.1f), 0.01f);
        Vector3 probeOrigin = footPoint + Vector3.up * (probeRadius + ProbeSkin);
        float castDistance = maxGap + ProbeSkin;

        if (!Physics.SphereCast(probeOrigin, probeRadius, Vector3.down, out RaycastHit hit,
                castDistance, groundLayer, QueryTriggerInteraction.Ignore))
        {
            return false;
        }

        // The initial ProbeSkin offset keeps the small foot probe out of contact at cast start.
        gap = Mathf.Max(hit.distance - ProbeSkin, 0f);
        normal = hit.normal;

        // Replace the sphere-cast edge normal with the actual surface normal when possible.
        Ray ray = new Ray(probeOrigin, Vector3.down);
        if (hit.collider.Raycast(ray, out RaycastHit rayHit, hit.distance + probeRadius + 0.1f))
        {
            normal = rayHit.normal;
        }

        return true;
    }

    // =====================================================================================
    //  Jump / slide decisions
    // =====================================================================================

    private void ResolveJumpAndSlide(ref Vector3 v)
    {
        bool pressJump = jumpBufferTimer > 0f;

        if (moveState == PlayerMoveState.WallRunning)
        {
            if (pressJump) WallJump(ref v);
        }
        else if (isGrounded) // Grounded, Crouching or Sliding
        {
            // Holding jump auto-hops, but never cancels a slide that is already running.
            bool holdJump = holdJumpToBhop && jumpHeld && moveState != PlayerMoveState.Sliding;

            if (pressJump) GroundJump(ref v);
            else if (CanStartSlide(v)) StartSlide(ref v);
            else if (holdJump) GroundJump(ref v);
        }
        else if (pressJump && jumpCounter > 0)
        {
            AirJump(ref v);
        }
    }

    /// <summary>
    /// Jumps on the same physics step as the landing, so ground friction never touches your speed (bhop).
    /// Horizontal momentum is kept; only vertical speed is replaced.
    /// </summary>
    private void GroundJump(ref Vector3 v)
    {
        bool chained = timeSinceLanded <= bhopWindow;

        if (moveState == PlayerMoveState.Sliding) slideCooldownTimer = slideCooldown;

        Vector3 horizontal = new Vector3(v.x, 0f, v.z);
        float speed = horizontal.magnitude;
        if (chained && speed > 0.001f && speed >= moveSpeed * 0.9f && speed < maxHorizontalSpeed)
        {
            horizontal = horizontal / speed * Mathf.Min(speed + bhopSpeedGain, maxHorizontalSpeed);
        }

        v = new Vector3(horizontal.x, jumpForce / rb.mass, horizontal.z);

        jumpBufferTimer = 0f;
        groundIgnoreTimer = JumpGroundIgnoreTime;
        isGrounded = false;
        moveState = PlayerMoveState.Airborne;
    }

    private void AirJump(ref Vector3 v)
    {
        v.y = jumpForce / rb.mass;
        jumpCounter--;
        jumpBufferTimer = 0f;
    }

    // =====================================================================================
    //  Ground movement
    // =====================================================================================

    private void GroundMove(ref Vector3 v, Vector3 inputWorld, float dt)
    {
        Vector3 n = groundNormal;
        Vector3 planar = Vector3.ProjectOnPlane(v, n);
        float inputMagnitude = inputWorld.magnitude;

        // Apply gravity along the surface while moving. This gives natural downhill acceleration
        // and makes uphill movement work against gravity, while a stationary player does not drift.
        if (planar.sqrMagnitude > 0.001f || inputMagnitude > 0.01f)
        {
            planar += Vector3.ProjectOnPlane(Physics.gravity * gravityMultiplier, n) * dt;
        }

        // Friction
        float speed = planar.magnitude;
        if (speed > 0.0001f)
        {
            float control = Mathf.Max(speed, StopSpeed);
            float newSpeed = Mathf.Max(speed - control * groundFriction * dt, 0f);
            planar *= newSpeed / speed;
        }

        // Accelerate toward the wish direction projected onto the slope.
        if (inputMagnitude > 0.01f)
        {
            Vector3 projectedWish = Vector3.ProjectOnPlane(inputWorld, n);
            if (projectedWish.sqrMagnitude > 0.0001f)
            {
                Vector3 wishDir = projectedWish.normalized;

                // Crouching remains slower; normal movement uses one speed.
                float powerSpeed = powers != null && powers.IsStimActive ? powers.StimSpeedMultiplier : 1f;
                float targetSpeed = (moveState == PlayerMoveState.Crouching
                    ? crouchSpeed
                    : moveSpeed) * powerSpeed;
                float wishSpeed = targetSpeed * Mathf.Min(inputMagnitude, 1f);

                float addSpeed = wishSpeed - Vector3.Dot(planar, wishDir);
                if (addSpeed > 0f)
                {
                    float accel = Mathf.Min(groundAcceleration * wishSpeed * dt, addSpeed);
                    planar += wishDir * accel;
                }
            }
        }

        // Close any small gap to stay grounded while traversing slopes and small crests.
        float snap = groundGap > SnapThreshold ? Mathf.Min(groundGap / dt, MaxSnapSpeed) : 0f;
        v = planar - n * snap;
    }

    // =====================================================================================
    //  Crouching
    // =====================================================================================

    /// <summary>
    /// Crouch while the button is held (when a slide didn't start). Release stands you up, but only once
    /// there is room above you, so you stay crouched under low ceilings.
    /// </summary>
    private void UpdateCrouchState()
    {
        if (moveState == PlayerMoveState.Grounded)
        {
            if (crouchHeld || (IsColliderShrunk && !HasHeadroomFor(1f)))
            {
                moveState = PlayerMoveState.Crouching;
            }
        }
        else if (moveState == PlayerMoveState.Crouching)
        {
            if (!crouchHeld && HasHeadroomFor(1f))
            {
                moveState = PlayerMoveState.Grounded;
            }
        }
    }

    // =====================================================================================
    //  Sliding
    // =====================================================================================

    private bool CanStartSlide(Vector3 v)
    {
        // A slide can start from standing or from a crouch, as long as you are fast enough.
        if (moveState != PlayerMoveState.Grounded && moveState != PlayerMoveState.Crouching) return false;
        if (slideBufferTimer <= 0f || slideCooldownTimer > 0f) return false;

        return Vector3.ProjectOnPlane(v, groundNormal).magnitude >= slideMinSpeed;
    }

    private void StartSlide(ref Vector3 v)
    {
        moveState = PlayerMoveState.Sliding;
        slideDurationTimer = slideMinimumDuration;
        slideBufferTimer = 0f;
        ApplyColliderHeight(slideHeightMultiplier);

        Vector3 planar = Vector3.ProjectOnPlane(v, groundNormal);
        float speed = planar.magnitude;
        if (speed > 0.001f)
        {
            v = planar * (Mathf.Min(speed + slideBoost, maxHorizontalSpeed) / speed);
        }
    }

    private void SlideMove(ref Vector3 v, Vector3 inputWorld, float dt)
    {
        Vector3 n = groundNormal;
        Vector3 planar = Vector3.ProjectOnPlane(v, n);

        // Gravity along the surface: speeds you up going downhill, slows you going uphill.
        planar += Vector3.ProjectOnPlane(Physics.gravity * gravityMultiplier, n) * dt;

        // Friction
        float speed = planar.magnitude;
        if (speed > 0.0001f)
        {
            float newSpeed = Mathf.Max(speed - slideFriction * dt, 0f);
            planar *= newSpeed / speed;
        }

        // Steering: only the sideways part of your input turns the slide (speed is preserved).
        if (planar.sqrMagnitude > 0.0001f)
        {
            Vector3 right = Vector3.Cross(n, planar.normalized);
            float side = Mathf.Clamp(Vector3.Dot(inputWorld, right), -1f, 1f);
            planar = Quaternion.AngleAxis(side * slideSteerSpeed * dt, n) * planar;
        }

        float snap = groundGap > SnapThreshold ? Mathf.Min(groundGap / dt, MaxSnapSpeed) : 0f;
        v = planar - n * snap;
    }

    // =====================================================================================
    //  Capsule height (crouch / slide)
    // =====================================================================================

    /// <summary>Capsule height factor each state wants: 1 = standing.</summary>
    private float TargetHeightFactor(PlayerMoveState s)
    {
        switch (s)
        {
            case PlayerMoveState.Sliding: return slideHeightMultiplier;
            case PlayerMoveState.Crouching: return crouchHeightMultiplier;
            default: return 1f;
        }
    }

    private float HeightForFactor(float factor)
    {
        return Mathf.Max(standHeight * Mathf.Clamp01(factor), capCollider.radius * 2f);
    }

    /// <summary>Shrinks right away; only grows back when there is room above for the taller capsule.</summary>
    private void ApplyColliderHeight(float targetFactor)
    {
        if (targetFactor < colliderHeightFactor || HasHeadroomFor(targetFactor))
        {
            SetColliderHeightFactor(targetFactor);
        }
    }

    /// <summary>Resizes the capsule while keeping the feet exactly where they are.</summary>
    private void SetColliderHeightFactor(float factor)
    {
        factor = Mathf.Clamp01(factor);
        if (Mathf.Approximately(colliderHeightFactor, factor)) return;
        colliderHeightFactor = factor;

        float newHeight = HeightForFactor(factor);
        float delta = standHeight - newHeight;
        capCollider.height = newHeight;
        capCollider.center = standCenter - new Vector3(0f, delta * 0.5f, 0f);
    }

    /// <summary>True if the capsule can grow to the given height factor without hitting a ceiling.</summary>
    private bool HasHeadroomFor(float targetFactor)
    {
        float extra = (HeightForFactor(targetFactor) - capCollider.height) * Mathf.Abs(transform.lossyScale.y);
        if (extra <= 0.001f) return true;

        GetCapsule(out _, out Vector3 topCenter, out float radius);
        float castRadius = Mathf.Max(radius - ProbeSkin, 0.01f);
        float skin = radius - castRadius;

        // Starts inside our own capsule, which sphere casts ignore, so only the ceiling can be hit.
        return !Physics.SphereCast(topCenter, castRadius, Vector3.up, out _, extra + skin,
            ~0, QueryTriggerInteraction.Ignore);
    }

    // =====================================================================================
    //  Air movement (bhop / air strafing)
    // =====================================================================================

    private void AirMove(ref Vector3 v, Vector3 inputWorld, float dt)
    {
        float inputMagnitude = inputWorld.magnitude;
        if (inputMagnitude > 0.01f)
        {
            Vector3 wishDir = inputWorld / inputMagnitude;
            Vector3 horizontal = new Vector3(v.x, 0f, v.z);

            // Only the speed gained *along the wish direction* is limited, so turning while strafing
            // gains speed and steering at speed keeps your momentum.
            float stimSpeed = powers != null && powers.IsStimActive ? powers.StimSpeedMultiplier : 1f;
            float addSpeed = airSpeedCap * stimSpeed * inputMagnitude - Vector3.Dot(horizontal, wishDir);
            if (addSpeed > 0f)
            {
                float accel = Mathf.Min(airAcceleration * dt, addSpeed);
                v += wishDir * accel;
            }
        }

        v += Physics.gravity * (gravityMultiplier * dt);
        if (v.y < -maxFallSpeed) v.y = -maxFallSpeed;
    }

    // =====================================================================================
    //  Wall running
    // =====================================================================================

    private void UpdateWallRun(Vector3 v, float dt)
    {
        if (moveState == PlayerMoveState.WallRunning)
        {
            if (TryFindWall(out Vector3 foundNormal, out bool foundRight))
            {
                wallNormal = foundNormal;
                wallOnRight = foundRight;
                wallLostTimer = 0f;
            }
            else
            {
                wallLostTimer += dt;
            }

            wallRunTimer += dt;

            float horizontalSpeed = new Vector2(v.x, v.z).magnitude;
            bool stop = wallLostTimer > WallLostGrace
                        || wallRunTimer > wallRunMaxDuration
                        || moveInput.y <= 0.1f
                        || crouchHeld
                        || horizontalSpeed < wallRunMinSpeed * 0.5f;

            if (stop)
            {
                moveState = PlayerMoveState.Airborne;
                wallRunCooldownTimer = wallRunCooldown;
            }
            return;
        }

        if (moveState != PlayerMoveState.Airborne) return;
        if (wallRunCooldownTimer > 0f || moveInput.y <= 0.1f || crouchHeld) return;
        if (new Vector2(v.x, v.z).magnitude < wallRunMinSpeed) return;
        if (IsNearGround(wallRunMinHeight)) return;

        if (TryFindWall(out Vector3 startNormal, out bool startRight))
        {
            StartWallRun(v, startNormal, startRight);
        }
    }

    private void StartWallRun(Vector3 v, Vector3 normal, bool onRight)
    {
        moveState = PlayerMoveState.WallRunning;
        wallNormal = normal;
        wallOnRight = onRight;
        wallRunTimer = 0f;
        wallLostTimer = 0f;
        jumpCounter = maxJumpCounter; // wall running refreshes your air jumps

        Vector3 horizontal = new Vector3(v.x, 0f, v.z);
        Vector3 reference = horizontal.sqrMagnitude > 0.01f ? horizontal : transform.forward;
        wallRunDir = WallTangent(normal, reference);
    }

    private void WallRunMove(ref Vector3 v, float dt)
    {
        wallRunDir = WallTangent(wallNormal, wallRunDir);
        Vector3 away = new Vector3(wallNormal.x, 0f, wallNormal.z).normalized;

        // Keep (never reduce) the speed you arrived with; accelerate if you are slower than wall run speed.
        Vector3 horizontal = new Vector3(v.x, 0f, v.z);
        float along = Mathf.Max(Vector3.Dot(horizontal, wallRunDir), 0f);
        if (along < wallRunSpeed)
        {
            along = Mathf.MoveTowards(along, wallRunSpeed, wallRunAcceleration * dt);
        }

        // Gravity is replaced by a gentle drift, which also stops upward / downward speed from latching on.
        float vertical = Mathf.MoveTowards(v.y, -wallRunSinkSpeed, wallRunVerticalDamping * dt);

        Vector3 intoWall = -away * wallRunStickSpeed;
        v = wallRunDir * along + intoWall;
        v.y = vertical;
    }

    private void WallJump(ref Vector3 v)
    {
        Vector3 away = new Vector3(wallNormal.x, 0f, wallNormal.z).normalized;

        // Keep the momentum along the wall and push off it.
        Vector3 horizontal = Vector3.ProjectOnPlane(new Vector3(v.x, 0f, v.z), away) + away * wallJumpAwaySpeed;
        v = new Vector3(horizontal.x, wallJumpUpSpeed, horizontal.z);

        jumpBufferTimer = 0f;
        jumpCounter = maxJumpCounter;
        wallRunCooldownTimer = wallRunCooldown;
        moveState = PlayerMoveState.Airborne;
    }

    private bool TryFindWall(out Vector3 normal, out bool onRight)
    {
        normal = Vector3.zero;
        onRight = false;

        GetCapsule(out Vector3 bottomCenter, out Vector3 topCenter, out float radius);
        Vector3 origin = (bottomCenter + topCenter) * 0.5f;
        float distance = radius + wallCheckDistance;
        int mask = WallMask;

        bool rightHit = Physics.Raycast(origin, transform.right, out RaycastHit rightInfo,
            distance, mask, QueryTriggerInteraction.Ignore);
        if (rightHit && Mathf.Abs(rightInfo.normal.y) > wallRunMaxNormalY) rightHit = false;

        bool leftHit = Physics.Raycast(origin, -transform.right, out RaycastHit leftInfo,
            distance, mask, QueryTriggerInteraction.Ignore);
        if (leftHit && Mathf.Abs(leftInfo.normal.y) > wallRunMaxNormalY) leftHit = false;

        if (!rightHit && !leftHit) return false;

        bool useRight;
        if (rightHit && leftHit)
        {
            // Stay on the current wall if already running, otherwise take the closer one.
            useRight = moveState == PlayerMoveState.WallRunning ? wallOnRight : rightInfo.distance <= leftInfo.distance;
        }
        else
        {
            useRight = rightHit;
        }

        normal = useRight ? rightInfo.normal : leftInfo.normal;
        onRight = useRight;
        return true;
    }

    /// <summary>Horizontal direction along a wall, facing the same way as <paramref name="reference"/>.</summary>
    private static Vector3 WallTangent(Vector3 normal, Vector3 reference)
    {
        Vector3 flatNormal = new Vector3(normal.x, 0f, normal.z).normalized;
        Vector3 tangent = Vector3.Cross(flatNormal, Vector3.up);
        if (Vector3.Dot(tangent, reference) < 0f) tangent = -tangent;
        return tangent;
    }

    private bool IsNearGround(float distance)
    {
        GetCapsule(out Vector3 bottomCenter, out _, out float radius);
        return Physics.Raycast(bottomCenter, Vector3.down, radius + distance, groundLayer, QueryTriggerInteraction.Ignore);
    }

    // =====================================================================================
    //  Helpers
    // =====================================================================================

    private void ClampHorizontalSpeed(ref Vector3 v)
    {
        Vector3 horizontal = new Vector3(v.x, 0f, v.z);
        float speed = horizontal.magnitude;
        if (speed > maxHorizontalSpeed)
        {
            horizontal *= maxHorizontalSpeed / speed;
            v.x = horizontal.x;
            v.z = horizontal.z;
        }
    }

    /// <summary>World-space centres of the capsule's end spheres and its radius (handles collider centre and scale).</summary>
    private void GetCapsule(out Vector3 bottomCenter, out Vector3 topCenter, out float radius)
    {
        Vector3 scale = transform.lossyScale;
        radius = capCollider.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
        float height = Mathf.Max(capCollider.height * Mathf.Abs(scale.y), radius * 2f);

        Vector3 center = transform.TransformPoint(capCollider.center);
        float halfSegment = height * 0.5f - radius;

        bottomCenter = center - Vector3.up * halfSegment;
        topCenter = center + Vector3.up * halfSegment;
    }

    //Draws the ground check sphere and wall rays in the scene
    private void OnDrawGizmosSelected()
    {
        if (capCollider == null) capCollider = GetComponent<CapsuleCollider>();
        if (capCollider == null) return;

        GetCapsule(out Vector3 bottomCenter, out Vector3 topCenter, out float radius);

        Vector3 footPoint = bottomCenter - Vector3.up * radius;
        float probeRadius = Mathf.Max(Mathf.Min(radius * 0.25f, 0.1f), 0.01f);
        Vector3 probeOrigin = footPoint + Vector3.up * (probeRadius + ProbeSkin);

        Gizmos.color = isGrounded ? Color.green : Color.red;
        Gizmos.DrawWireSphere(probeOrigin, probeRadius);
        Gizmos.DrawLine(probeOrigin, probeOrigin + Vector3.down * (groundCheckOffset + ProbeSkin));

        Gizmos.color = Color.cyan;
        Vector3 center = (bottomCenter + topCenter) * 0.5f;
        float reach = radius + wallCheckDistance;
        Gizmos.DrawLine(center, center + transform.right * reach);
        Gizmos.DrawLine(center, center - transform.right * reach);
    }
}
