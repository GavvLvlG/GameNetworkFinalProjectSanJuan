using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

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
    private const float MaximumCameraPredictionOffset = 0.75f;
    private const float CameraPredictionDecayDelay = 0.4f;
    private const float CameraPredictionDecaySpeed = 2f;

    [Header("Movement")]
    [SerializeField] private float moveSpeed = 5f;
    [SerializeField] private float sprintSpeed = 8f;
    [SerializeField] private float gravity = -20f;
    [SerializeField] private float groundedForce = -2f;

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
    private float _verticalVelocity;
    private float _cameraPitch;
    private Vector2 _serverMoveInput;
    private bool _serverSprinting;
    private float _serverYaw;
    private float _lastInputReceivedTime;
    private float _nextInputSendTime;
    private float _nextServerInputAcceptTime;
    private Vector2 _ownerMoveInput;
    private bool _ownerSprinting;
    private Vector3 _cameraPivotBaseLocalPosition;
    private Vector3 _ownerCameraPredictionOffset;
    private Vector3 _lastNetworkRootPosition;
    private float _lastNetworkRootMovementTime;
    private bool _cameraPredictionInitialized;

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
        _lastInputReceivedTime = Time.unscaledTime;

        if (IsOwner && IsClient)
        {
            CacheOwnerInputActions();
            ResetCameraPrediction();
            if (lockCursorOnStart && Mouse.current != null)
                SetCursorLocked(true);
        }
    }

    public override void OnNetworkDespawn()
    {
        ResetCameraPrediction();
        _movementAction = null;
        _lookAction = null;
        _playerInput = null;
    }

    private void OnDisable()
    {
        ResetCameraPrediction();
    }

    private void ResetCameraPrediction()
    {
        _ownerCameraPredictionOffset = Vector3.zero;
        _ownerMoveInput = Vector2.zero;
        _ownerSprinting = false;
        if (cameraPivot != null)
        {
            if (_cameraPredictionInitialized)
                cameraPivot.localPosition = _cameraPivotBaseLocalPosition;
            _cameraPivotBaseLocalPosition = cameraPivot.localPosition;
        }
        _lastNetworkRootPosition = transform.position;
        _lastNetworkRootMovementTime = Time.unscaledTime;
        _cameraPredictionInitialized = cameraPivot != null;
    }

    private void CacheOwnerInputActions()
    {
        _playerInput = GetComponent<PlayerInput>();
        if (_playerInput == null || _playerInput.actions == null)
            return;

        _movementAction = _playerInput.actions.FindAction("Player/Movement", false);
        _lookAction = _playerInput.actions.FindAction("Player/Look", false);
    }

    private void LateUpdate()
    {
        if (!IsOwner || !IsClient || IsServer || !enabled || cameraPivot == null || !_cameraPredictionInitialized)
            return;

        Vector3 authoritativeRootDelta = transform.position - _lastNetworkRootPosition;
        _lastNetworkRootPosition = transform.position;
        if (authoritativeRootDelta.sqrMagnitude > 0.000001f)
        {
            _ownerCameraPredictionOffset -= transform.InverseTransformVector(authoritativeRootDelta);
            _lastNetworkRootMovementTime = Time.unscaledTime;
        }

        float predictionSpeed = _ownerSprinting ? sprintSpeed : moveSpeed;
        Vector3 localPredictedMovement = new Vector3(_ownerMoveInput.x, 0f, _ownerMoveInput.y) * Mathf.Max(0f, predictionSpeed) * Time.deltaTime;
        _ownerCameraPredictionOffset += localPredictedMovement;
        _ownerCameraPredictionOffset.x = Mathf.Clamp(_ownerCameraPredictionOffset.x, -MaximumCameraPredictionOffset, MaximumCameraPredictionOffset);
        _ownerCameraPredictionOffset.z = Mathf.Clamp(_ownerCameraPredictionOffset.z, -MaximumCameraPredictionOffset, MaximumCameraPredictionOffset);

        if (_ownerMoveInput.sqrMagnitude < 0.001f && Time.unscaledTime - _lastNetworkRootMovementTime > CameraPredictionDecayDelay)
            _ownerCameraPredictionOffset = Vector3.MoveTowards(_ownerCameraPredictionOffset, Vector3.zero, CameraPredictionDecaySpeed * Time.deltaTime);

        cameraPivot.localPosition = _cameraPivotBaseLocalPosition + _ownerCameraPredictionOffset;
    }

    private void Update()
    {
        if (IsOwner && IsClient)
            CollectOwnerInput();

        if (IsServer)
            SimulateServerMovement();
    }

    private void CollectOwnerInput()
    {
        HandleLook();

        Vector2 input = _movementAction != null && _movementAction.enabled
            ? _movementAction.ReadValue<Vector2>()
            : Vector2.zero;
        input = Vector2.ClampMagnitude(input, 1f);
        _ownerMoveInput = input;

        Keyboard keyboard = Keyboard.current;
        bool sprinting = keyboard != null && keyboard.leftShiftKey.isPressed;
        _ownerSprinting = sprinting;
        float yaw = transform.eulerAngles.y;

        if (IsServer)
        {
            _serverMoveInput = input;
            _serverSprinting = sprinting;
            _serverYaw = yaw;
            _lastInputReceivedTime = Time.unscaledTime;
        }
        else if (Time.unscaledTime >= _nextInputSendTime)
        {
            _nextInputSendTime = Time.unscaledTime + InputSendInterval;
            SubmitMovementInputRpc(input, sprinting, yaw);
        }

        if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
            SetCursorLocked(false);

        Mouse mouse = Mouse.current;
        if (mouse != null && mouse.leftButton.wasPressedThisFrame && Cursor.lockState != CursorLockMode.Locked)
            SetCursorLocked(true);
    }

    private void HandleLook()
    {
        if (Cursor.lockState != CursorLockMode.Locked || _lookAction == null || !_lookAction.enabled)
            return;

        Vector2 lookInput = _lookAction.ReadValue<Vector2>();
        float mouseX = lookInput.x * mouseSensitivity;
        float mouseY = lookInput.y * mouseSensitivity;
        transform.Rotate(Vector3.up * mouseX);

        _cameraPitch = Mathf.Clamp(_cameraPitch - mouseY, minLookAngle, maxLookAngle);
        if (cameraPivot != null)
            cameraPivot.localRotation = Quaternion.Euler(_cameraPitch, 0f, 0f);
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
            _verticalVelocity = groundedForce;
        else
            _verticalVelocity += gravity * Time.deltaTime;

        movement *= Mathf.Max(0f, currentSpeed);
        movement.y = _verticalVelocity;
        _characterController.Move(movement * Time.deltaTime);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner, Delivery = RpcDelivery.Unreliable)]
    private void SubmitMovementInputRpc(Vector2 moveInput, bool sprinting, float requestedYaw, RpcParams rpcParams = default)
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
