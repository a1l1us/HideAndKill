using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Reads player input from a private copy of the configured action asset.
/// Each networked player instance can enable or disable its own actions without
/// changing the shared project asset or another player's actions.
/// </summary>
public class PlayerInputHandler : MonoBehaviour
{
    [Header("Input Action Asset")]
    [SerializeField] private InputActionAsset playerControls;

    [Header("Action Map Name Reference")]
    [SerializeField] private string actionMapName = "Player";

    [Header("Action Name Reference")]
    [SerializeField] private string movement = "Movement";
    [SerializeField] private string rotation = "Rotation";
    [SerializeField] private string jump = "Jump";
    [SerializeField] private string sprint = "Sprint";
    [SerializeField] private string crouch = "Crouch";
    [SerializeField] private string shoot = "Shoot";
    [SerializeField] private string reload = "Reload";

    private InputActionAsset controls;
    private InputActionMap actionMap;

    private InputAction movementAction;
    private InputAction rotationAction;
    private InputAction jumpAction;
    private InputAction sprintAction;
    private InputAction crouchAction;
    private InputAction shootAction;
    private InputAction reloadAction;

    public Vector2 MovementInput { get; private set; }
    public Vector2 RotationInput { get; private set; }
    public bool JumpTriggered { get; private set; }
    public bool SprintTriggered { get; private set; }
    public bool SprintHeld => SprintTriggered;
    public bool CrouchHeld { get; private set; }
    public bool ShootHeld { get; private set; }
    public bool ReloadHeld { get; private set; }

    private void Awake()
    {
        if (playerControls == null)
        {
            Debug.LogError("PlayerInputHandler needs an Input Action Asset assigned.", this);
            enabled = false;
            return;
        }

        // The serialized asset is shared by all instances. Clone it so disabling a
        // remote player's input handler cannot disable the local player's actions.
        controls = Instantiate(playerControls);
        actionMap = controls.FindActionMap(actionMapName, true);

        movementAction = actionMap.FindAction(movement, true);
        rotationAction = actionMap.FindAction(rotation, true);
        jumpAction = actionMap.FindAction(jump, true);
        sprintAction = actionMap.FindAction(sprint, true);
        crouchAction = actionMap.FindAction(crouch, true);

        // Shooting and reloading are optional until those actions are added to the asset.
        shootAction = actionMap.FindAction(shoot, false);
        reloadAction = actionMap.FindAction(reload, false);

        SubscribeActionValuesToInputEvents();
    }

    private void SubscribeActionValuesToInputEvents()
    {
        movementAction.performed += inputInfo => MovementInput = inputInfo.ReadValue<Vector2>();
        movementAction.canceled += _ => MovementInput = Vector2.zero;

        rotationAction.performed += inputInfo => RotationInput = inputInfo.ReadValue<Vector2>();
        rotationAction.canceled += _ => RotationInput = Vector2.zero;

        jumpAction.performed += _ => JumpTriggered = true;
        jumpAction.canceled += _ => JumpTriggered = false;

        sprintAction.performed += _ => SprintTriggered = true;
        sprintAction.canceled += _ => SprintTriggered = false;

        crouchAction.performed += _ => CrouchHeld = true;
        crouchAction.canceled += _ => CrouchHeld = false;

        if (shootAction != null)
        {
            shootAction.performed += _ => ShootHeld = true;
            shootAction.canceled += _ => ShootHeld = false;
        }

        if (reloadAction != null)
        {
            reloadAction.performed += _ => ReloadHeld = true;
            reloadAction.canceled += _ => ReloadHeld = false;
        }
    }

    private void OnEnable()
    {
        if (actionMap != null)
        {
            actionMap.Enable();
        }
    }

    private void OnDisable()
    {
        if (actionMap != null)
        {
            actionMap.Disable();
        }

        MovementInput = Vector2.zero;
        RotationInput = Vector2.zero;
        JumpTriggered = false;
        SprintTriggered = false;
        CrouchHeld = false;
        ShootHeld = false;
        ReloadHeld = false;
    }

    private void OnDestroy()
    {
        if (controls != null)
        {
            Destroy(controls);
            controls = null;
        }
    }
}