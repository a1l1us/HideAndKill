using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SocialPlatforms;

[RequireComponent(typeof(CapsuleCollider))]
public class RigidPlayerController : MonoBehaviour
{
    [Header("Movement Attributes")]
    [SerializeField] private float moveSpeed;
    [SerializeField] private float sprintSpeed;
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