using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.EventSystems;

/// <summary>
/// Collects owner input and simulates movement on the server to prevent client-authored transform movement.
/// </summary>
[RequireComponent(typeof(CharacterController))]
public class PlayerMovement : NetworkBehaviour
{
    private const float InputSendInterval = 1f / 30f;
    private const float MinimumServerInputInterval = 1f / 45f;
    private const float StaleInputTimeout = 0.2f;
    private const float MaximumTurnRate = 720f;

    [Header("Movement")]
    [SerializeField] private float moveSpeed = 5f;
    [SerializeField] private float sprintSpeed = 8f;
    [SerializeField] private float gravity = -20f;
    [SerializeField] private float groundedForce = -2f;
    [SerializeField] private float jumpHeight = 1.5f;

    [Header("Camera")]
    [Tooltip("Leave empty to use the current Camera tagged MainCamera.")]
    [SerializeField] private Camera playerCamera;

    [Tooltip("Optional camera or Cinemachine follow target used for looking.")]
    [SerializeField] private Transform cameraPivot;

    [SerializeField] private float mouseSensitivity = 2f;
    [SerializeField] private float minLookAngle = -80f;
    [SerializeField] private float maxLookAngle = 80f;

    [Header("Cursor")]
    [SerializeField] private bool lockCursorOnStart = true;

    private CharacterController _characterController;
    private PlayerInput _playerInput;
    private InputAction _movementAction;
    private InputAction _lookAction;
    private InputAction _jumpAction;
    private float _verticalVelocity;
    private bool _serverJumpRequested;
    private bool _ownerJumpQueued;
    private float _cameraPitch;
    private Vector2 _serverMoveInput;
    private bool _serverSprinting;
    private float _serverYaw;
    private float _ownerYaw;
    private float _lastInputReceivedTime;
    private float _nextInputSendTime;
    private float _nextServerInputAcceptTime;

    private void Awake()
    {
        _characterController = GetComponent<CharacterController>();

        if (playerCamera == null)
            playerCamera = GetComponentInChildren<Camera>(true);

        if (cameraPivot == null && playerCamera != null)
            cameraPivot = playerCamera.transform;

        _serverYaw = transform.eulerAngles.y;
    }

    public override void OnNetworkSpawn()
    {
        _serverYaw = transform.eulerAngles.y;
        _ownerYaw = _serverYaw;
        _lastInputReceivedTime = Time.unscaledTime;

        if (IsOwner && IsClient)
        {
            if (cameraPivot != null)
            {
                Vector3 localEulerAngles = cameraPivot.localEulerAngles;
                _cameraPitch = Mathf.DeltaAngle(0f, localEulerAngles.x);
                _ownerYaw = Mathf.Repeat(_ownerYaw + localEulerAngles.y, 360f);
            }

            CacheOwnerInputActions();
            if (lockCursorOnStart && Mouse.current != null)
                SetCursorLocked(true);
        }
    }

    public override void OnNetworkDespawn()
    {
        _movementAction = null;
        _lookAction = null;
        _jumpAction = null;
        _ownerJumpQueued = false;
        _serverJumpRequested = false;
        _playerInput = null;
    }



    private void CacheOwnerInputActions()
    {
        _playerInput = GetComponent<PlayerInput>();
        if (_playerInput == null || _playerInput.actions == null)
            return;

        _movementAction = _playerInput.actions.FindAction("Player/Movement", false);
        _lookAction = _playerInput.actions.FindAction("Player/Look", false);
        _jumpAction = _playerInput.actions.FindAction("Player/Jump", false);
    }


    private void Update()
    {
        if (IsOwner && IsClient)
            CollectOwnerInput();

        if (IsServer)
            SimulateServerMovement();
    }

    private void LateUpdate()
    {
        if (!IsOwner || !IsClient || cameraPivot == null)
            return;

        float relativeYaw = Mathf.DeltaAngle(transform.eulerAngles.y, _ownerYaw);
        cameraPivot.localRotation = Quaternion.Euler(_cameraPitch, relativeYaw, 0f);
    }

    private void CollectOwnerInput()
    {
        HandleLook();

        Vector2 input = _movementAction != null && _movementAction.enabled
            ? _movementAction.ReadValue<Vector2>()
            : Vector2.zero;
        input = Vector2.ClampMagnitude(input, 1f);
        if (_jumpAction != null && _jumpAction.enabled && _jumpAction.WasPressedThisFrame())
            _ownerJumpQueued = true;

        Keyboard keyboard = Keyboard.current;
        bool sprinting = keyboard != null && keyboard.leftShiftKey.isPressed;
        float yaw = _ownerYaw;

        if (IsServer)
        {
            _serverMoveInput = input;
            _serverSprinting = sprinting;
            _serverYaw = yaw;
            _serverJumpRequested |= _ownerJumpQueued;
            _ownerJumpQueued = false;
            _lastInputReceivedTime = Time.unscaledTime;
        }
        else if (Time.unscaledTime >= _nextInputSendTime)
        {
            _nextInputSendTime = Time.unscaledTime + InputSendInterval;
            SubmitMovementInputRpc(input, sprinting, _ownerJumpQueued, yaw);
            _ownerJumpQueued = false;
        }

        if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
            SetCursorLocked(false);

        Mouse mouse = Mouse.current;
        bool pointerOverUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        if (mouse != null && mouse.leftButton.wasPressedThisFrame &&
            Cursor.lockState != CursorLockMode.Locked && !pointerOverUi)
        {
            SetCursorLocked(true);
        }
    }

    private void HandleLook()
    {
        if (Cursor.lockState != CursorLockMode.Locked || _lookAction == null || !_lookAction.enabled)
            return;

        Vector2 lookInput = _lookAction.ReadValue<Vector2>();
        float mouseX = lookInput.x * mouseSensitivity;
        float mouseY = lookInput.y * mouseSensitivity;
        _ownerYaw = Mathf.Repeat(_ownerYaw + mouseX, 360f);
        _cameraPitch = Mathf.Clamp(_cameraPitch - mouseY, minLookAngle, maxLookAngle);
    }

    private void SimulateServerMovement()
    {
        if (Time.unscaledTime - _lastInputReceivedTime > StaleInputTimeout)
        {
            _serverMoveInput = Vector2.zero;
            _serverSprinting = false;
        }

        transform.rotation = Quaternion.Euler(0f, _serverYaw, 0f);
        Vector3 movement = transform.right * _serverMoveInput.x + transform.forward * _serverMoveInput.y;
        float currentSpeed = _serverSprinting ? sprintSpeed : moveSpeed;

        if (_characterController.isGrounded)
        {
            _verticalVelocity = groundedForce;
            if (_serverJumpRequested)
                _verticalVelocity = Mathf.Sqrt(Mathf.Max(0f, jumpHeight * -2f * gravity));
        }
        else
        {
            _verticalVelocity += gravity * Time.deltaTime;
        }

        _serverJumpRequested = false;
        movement *= Mathf.Max(0f, currentSpeed);
        movement.y = _verticalVelocity;
        _characterController.Move(movement * Time.deltaTime);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner, Delivery = RpcDelivery.Unreliable)]
    private void SubmitMovementInputRpc(Vector2 moveInput, bool sprinting, bool jumpRequested, float requestedYaw, RpcParams rpcParams = default)
    {
        if (!IsServer || !IsSpawned || !IsFinite(moveInput.x) || !IsFinite(moveInput.y) || !IsFinite(requestedYaw))
            return;

        if (Time.unscaledTime < _nextServerInputAcceptTime || moveInput.sqrMagnitude > 1.21f)
            return;

        _nextServerInputAcceptTime = Time.unscaledTime + MinimumServerInputInterval;

        float elapsed = Mathf.Clamp(Time.unscaledTime - _lastInputReceivedTime, 0.01f, 0.25f);
        float yawDelta = Mathf.DeltaAngle(_serverYaw, Mathf.Repeat(requestedYaw, 360f));
        float maximumYawDelta = MaximumTurnRate * elapsed;
        _serverYaw = Mathf.Repeat(_serverYaw + Mathf.Clamp(yawDelta, -maximumYawDelta, maximumYawDelta), 360f);
        _serverMoveInput = Vector2.ClampMagnitude(moveInput, 1f);
        _serverSprinting = sprinting;
        _serverJumpRequested |= jumpRequested;
        _lastInputReceivedTime = Time.unscaledTime;
    }

    private void SetCursorLocked(bool locked)
    {
        Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
        Cursor.visible = !locked;
    }

    private static bool IsFinite(float value)
    {
        return !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
