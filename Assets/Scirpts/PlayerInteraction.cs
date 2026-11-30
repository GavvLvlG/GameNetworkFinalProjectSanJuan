using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

/// <summary>
/// Handles owner input for picking up, dropping, and rotating held items, and starting robot repair minigames.
/// </summary>
public class PlayerInteraction : NetworkBehaviour
{
    private const string GameplaySceneName = "Gameplay";

    [SerializeField] private float _rotateSensitivity = 0.15f;
    [SerializeField] private float _interactRange = 3f;
    [SerializeField] private Camera _interactionCamera;
    [SerializeField, Min(0f)] private float _pickupResponseTimeout = 1f;
    [SerializeField, Min(0f)] private float _completionDisplaySeconds = 1.5f;
    [SerializeField, Tooltip("Font used by the toolbox interaction prompts. Leave empty to use the default IMGUI font.")] private Font _promptFont;
    [SerializeField, Min(1), Tooltip("Font size for the toolbox interaction prompts.")] private int _promptFontSize = 16;
    [SerializeField, Min(0f), Tooltip("Maximum prompt width in pixels; the box shrinks to fit smaller screens.")] private float _promptMaxWidth = 760f;
    [SerializeField, Min(0f), Tooltip("Minimum spacing between the prompt box and the screen edges.")] private float _promptScreenMargin = 16f;
    [SerializeField, Min(0f), Tooltip("Spacing between the bottom of the prompt box and the bottom of the screen.")] private float _promptBottomOffset = 24f;

    private readonly HashSet<string> _completedTaskScenePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private PickupItem _heldItem;
    private Quaternion _heldRotation = Quaternion.identity;
    private InputAction _interactAction;
    private InputAction _rotateAction;
    private InputAction _lookAction;
    private PlayerMovement _playerMovement;
    private float _pickupRequestTime;
    private bool _pickupPending;
    private bool _taskSessionActive;
    private bool _taskCloseRequested;
    private bool _levelCompletePanelShown;
    private bool _taskControlsSuspended;
    private bool _wasMovementEnabled;
    private bool _wasCameraEnabled;
    private bool _wasCursorVisible;
    private CursorLockMode _previousCursorLockState;
    private string _requestedTaskScenePath;
    private Scene _loadedTaskScene;
    private Scene _previousActiveScene;
    private Coroutine _completionRoutine;
    private RobotTaskInteractable _targetedRobot;

    public bool IsRotatingItem { get; private set; }

    private void Awake()
    {
        if (_interactionCamera == null)
            _interactionCamera = GetComponentInChildren<Camera>(true);

        _playerMovement = GetComponent<PlayerMovement>();
        _rotateAction = new InputAction("RotateItem", InputActionType.Button);
        _rotateAction.AddBinding("<Mouse>/rightButton");
    }

    public override void OnNetworkSpawn()
    {
        if (!IsOwner)
        {
            enabled = false;
            return;
        }

        PlayerInput playerInput = GetComponent<PlayerInput>();
        if (playerInput == null || playerInput.actions == null)
        {
            Debug.LogError("PlayerInteraction requires a PlayerInput component with an assigned action asset.", this);
            enabled = false;
            return;
        }

        _interactAction = playerInput.actions.FindAction("Interact", false);
        _lookAction = playerInput.actions.FindAction("Look", false);
        if (_interactAction == null || _lookAction == null)
        {
            Debug.LogError("PlayerInput action asset must define Interact and Look actions.", this);
            enabled = false;
            return;
        }

        _rotateAction.Enable();
        TaskMinigameEvents.TaskCompleted += OnMinigameTaskCompleted;
        SceneManager.sceneLoaded += OnTaskSceneLoaded;
    }

    public override void OnNetworkDespawn()
    {
        TaskMinigameEvents.TaskCompleted -= OnMinigameTaskCompleted;
        SceneManager.sceneLoaded -= OnTaskSceneLoaded;
        _rotateAction?.Disable();
        _interactAction = null;
        _lookAction = null;
        _heldItem = null;
        _pickupPending = false;
        _targetedRobot = null;
        IsRotatingItem = false;
        CloseTaskSession(false);
    }

    private void OnDestroy()
    {
        TaskMinigameEvents.TaskCompleted -= OnMinigameTaskCompleted;
        SceneManager.sceneLoaded -= OnTaskSceneLoaded;
        _rotateAction?.Dispose();
    }

    private void Update()
    {
        UpdatePickupRequestState();

        if (_taskSessionActive || _levelCompletePanelShown)
        {
            if (_taskSessionActive && _loadedTaskScene.IsValid() && Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
                CloseTaskSession(true);
            return;
        }

        UpdateRobotTarget();
        HandlePickup();
        HandleItemRotation();
    }

    private void UpdateRobotTarget()
    {
        _targetedRobot = null;
        if (_interactionCamera == null)
            return;

        Vector3 origin = _interactionCamera.transform.position;
        Vector3 forward = _interactionCamera.transform.forward;
        float interactionRange = Mathf.Max(0.1f, _interactRange);
        Collider[] nearbyColliders = Physics.OverlapSphere(
            origin,
            interactionRange,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Collide);

        float bestScore = float.PositiveInfinity;
        foreach (Collider nearbyCollider in nearbyColliders)
        {
            RobotTaskInteractable robot = nearbyCollider.GetComponentInParent<RobotTaskInteractable>();
            if (robot == null)
                continue;

            Vector3 targetPoint = nearbyCollider.ClosestPoint(origin);
            Vector3 toTarget = nearbyCollider.bounds.center - origin;
            float distance = Vector3.Distance(origin, targetPoint);
            if (distance > interactionRange)
                continue;

            float facing = toTarget.sqrMagnitude > 0.001f
                ? Vector3.Dot(forward, toTarget.normalized)
                : 1f;
            if (facing < 0.25f)
                continue;

            float score = distance + (1f - facing) * 0.5f;
            if (score >= bestScore)
                continue;

            bestScore = score;
            _targetedRobot = robot;
        }
    }

    private void UpdatePickupRequestState()
    {
        if (!_pickupPending || _heldItem == null)
            return;

        if (_heldItem.HeldBy.Value == OwnerClientId)
        {
            _pickupPending = false;
            return;
        }

        if (_heldItem.HeldBy.Value != ulong.MaxValue ||
            Time.unscaledTime - _pickupRequestTime >= _pickupResponseTimeout)
        {
            _heldItem = null;
            _heldRotation = Quaternion.identity;
            _pickupPending = false;
        }
    }

    private void HandlePickup()
    {
        if (_interactAction == null || !_interactAction.WasPressedThisFrame() || _pickupPending)
            return;

        if (_targetedRobot != null)
        {
            if (IsHoldingToolbox())
                StartTaskSession(_targetedRobot.TaskScenePath);
            else
                Debug.Log("Pick up and hold the toolbox before starting this robot's task.", this);
            return;
        }

        if (_heldItem != null)
        {
            DropItem();
            return;
        }

        TryPickUp();
    }

    private bool IsHoldingToolbox()
    {
        return _heldItem != null &&
               !_pickupPending &&
               _heldItem.HeldBy.Value == OwnerClientId &&
               _heldItem.GetComponent<ToolboxItem>() != null;
    }

    private void StartTaskSession(string taskScenePath)
    {
        if (_taskSessionActive)
            return;

        if (string.IsNullOrWhiteSpace(taskScenePath))
        {
            Debug.LogError($"Robot '{_targetedRobot.TaskDisplayName}' has no task scene assigned.", _targetedRobot);
            return;
        }

        int buildIndex = SceneUtility.GetBuildIndexByScenePath(taskScenePath);
        if (buildIndex < 0)
        {
            Debug.LogError($"Task scene '{taskScenePath}' is not included in the project's build scenes.", this);
            return;
        }

        _taskSessionActive = true;
        _taskCloseRequested = false;
        _requestedTaskScenePath = taskScenePath;
        _loadedTaskScene = default;
        _previousActiveScene = SceneManager.GetActiveScene();
        SuspendPlayerControls();

        AsyncOperation loadOperation = SceneManager.LoadSceneAsync(buildIndex, LoadSceneMode.Additive);
        if (loadOperation == null)
        {
            Debug.LogError($"Unity could not start loading task scene '{taskScenePath}'.", this);
            FinishTaskSession();
        }
    }

    private void OnTaskSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode == LoadSceneMode.Single &&
            string.Equals(scene.name, GameplaySceneName, StringComparison.OrdinalIgnoreCase))
        {
            _completedTaskScenePaths.Clear();
            _levelCompletePanelShown = false;
            if (_playerMovement != null)
                _playerMovement.enabled = true;

            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        if (!_taskSessionActive || !string.Equals(scene.path, _requestedTaskScenePath, StringComparison.OrdinalIgnoreCase))
            return;

        _loadedTaskScene = scene;
        if (_taskCloseRequested)
        {
            UnloadTaskScene();
            return;
        }

        SceneManager.SetActiveScene(scene);
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            foreach (AudioListener listener in root.GetComponentsInChildren<AudioListener>(true))
                listener.enabled = false;
        }
    }

    private void OnMinigameTaskCompleted()
    {
        if (!_taskSessionActive || _taskCloseRequested)
            return;

        if (!string.IsNullOrWhiteSpace(_requestedTaskScenePath))
            _completedTaskScenePaths.Add(_requestedTaskScenePath);

        if (_completionRoutine != null)
            StopCoroutine(_completionRoutine);

        _completionRoutine = StartCoroutine(CloseAfterCompletionPrompt());
    }

    private IEnumerator CloseAfterCompletionPrompt()
    {
        yield return new WaitForSecondsRealtime(_completionDisplaySeconds);
        _completionRoutine = null;
        bool allTasksCompleted = HaveCompletedAllRobotTasks();
        CloseTaskSession(true);

        if (!allTasksCompleted || _levelCompletePanelShown)
            yield break;

        _levelCompletePanelShown = true;
        LevelCompletionPanel completionPanel = FindFirstObjectByType<LevelCompletionPanel>();
        if (completionPanel != null)
            completionPanel.ShowPanel();
        else
            Debug.LogError("Gameplay scene is missing the LevelCompletionPanel component.", this);
    }

    private bool HaveCompletedAllRobotTasks()
    {
        Scene gameplayScene = SceneManager.GetSceneByName(GameplaySceneName);
        if (!gameplayScene.IsValid() || !gameplayScene.isLoaded)
            return false;

        HashSet<string> requiredTaskScenePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (GameObject root in gameplayScene.GetRootGameObjects())
        {
            RobotTaskInteractable[] robotTasks = root.GetComponentsInChildren<RobotTaskInteractable>(true);
            foreach (RobotTaskInteractable robotTask in robotTasks)
            {
                if (robotTask != null && !string.IsNullOrWhiteSpace(robotTask.TaskScenePath))
                    requiredTaskScenePaths.Add(robotTask.TaskScenePath);
            }
        }

        return requiredTaskScenePaths.Count > 0 && requiredTaskScenePaths.IsSubsetOf(_completedTaskScenePaths);
    }

    /// <summary>
    /// Requests a network-safe restart of the gameplay scene.
    /// </summary>
    public void RequestLevelRestart(string gameplaySceneName)
    {
        if (!IsOwner || string.IsNullOrWhiteSpace(gameplaySceneName))
            return;

        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsListening)
        {
            SceneManager.LoadScene(gameplaySceneName, LoadSceneMode.Single);
            return;
        }

        if (IsServer)
            LoadGameplaySceneOnServer(gameplaySceneName);
        else
            RequestLevelRestartRpc(gameplaySceneName);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void RequestLevelRestartRpc(string gameplaySceneName)
    {
        LoadGameplaySceneOnServer(gameplaySceneName);
    }

    private static void LoadGameplaySceneOnServer(string gameplaySceneName)
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsListening || !networkManager.IsHost || networkManager.SceneManager == null)
        {
            Debug.LogError("A listening host with network scene management is required to restart multiplayer gameplay.");
            return;
        }

        networkManager.SceneManager.LoadScene(gameplaySceneName, LoadSceneMode.Single);
    }

    private void CloseTaskSession(bool unloadScene)
    {
        if (!_taskSessionActive)
        {
            RestorePlayerControls();
            return;
        }

        _taskCloseRequested = true;
        if (_completionRoutine != null)
        {
            StopCoroutine(_completionRoutine);
            _completionRoutine = null;
        }

        if (unloadScene && _loadedTaskScene.IsValid() && _loadedTaskScene.isLoaded)
            UnloadTaskScene();
        else if (!unloadScene)
            _requestedTaskScenePath = null;

        RestorePlayerControls();
        if (!_loadedTaskScene.IsValid() || !_loadedTaskScene.isLoaded)
            FinishTaskSession();
    }

    private void UnloadTaskScene()
    {
        if (_previousActiveScene.IsValid() && _previousActiveScene.isLoaded)
            SceneManager.SetActiveScene(_previousActiveScene);

        if (_loadedTaskScene.IsValid() && _loadedTaskScene.isLoaded)
            SceneManager.UnloadSceneAsync(_loadedTaskScene);

        _loadedTaskScene = default;
        FinishTaskSession();
    }

    private void FinishTaskSession()
    {
        _taskSessionActive = false;
        _taskCloseRequested = false;
        _requestedTaskScenePath = null;
        _loadedTaskScene = default;
        RestorePlayerControls();
    }

    private void SuspendPlayerControls()
    {
        if (_taskControlsSuspended)
            return;

        _taskControlsSuspended = true;
        _wasMovementEnabled = _playerMovement != null && _playerMovement.enabled;
        _wasCameraEnabled = _interactionCamera != null && _interactionCamera.enabled;
        _previousCursorLockState = Cursor.lockState;
        _wasCursorVisible = Cursor.visible;

        if (_playerMovement != null)
            _playerMovement.enabled = false;

        if (_interactionCamera != null)
            _interactionCamera.enabled = false;

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    private void RestorePlayerControls()
    {
        if (!_taskControlsSuspended)
            return;

        if (_playerMovement != null)
            _playerMovement.enabled = _wasMovementEnabled;

        if (_interactionCamera != null)
            _interactionCamera.enabled = _wasCameraEnabled;

        Cursor.lockState = _previousCursorLockState;
        Cursor.visible = _wasCursorVisible;
        _taskControlsSuspended = false;
    }

    private void TryPickUp()
    {
        if (_interactionCamera == null)
            return;

        Ray interactionRay = new Ray(_interactionCamera.transform.position, _interactionCamera.transform.forward);
        if (!Physics.Raycast(interactionRay, out RaycastHit hit, Mathf.Max(0.1f, _interactRange)))
            return;

        PickupItem item = hit.collider.GetComponentInParent<PickupItem>();
        if (item == null || !item.IsSpawned || item.HeldBy.Value != ulong.MaxValue)
            return;

        item.PickUpRpc();
        _heldItem = item;
        _heldRotation = Quaternion.identity;
        _pickupPending = true;
        _pickupRequestTime = Time.unscaledTime;
    }

    private void DropItem()
    {
        if (_heldItem != null && _heldItem.HeldBy.Value == OwnerClientId)
            _heldItem.DropRpc();

        _heldItem = null;
        _heldRotation = Quaternion.identity;
        _pickupPending = false;
    }

    private void HandleItemRotation()
    {
        if (_heldItem != null && !_pickupPending && _heldItem.HeldBy.Value != OwnerClientId)
        {
            _heldItem = null;
            _heldRotation = Quaternion.identity;
        }

        IsRotatingItem = _heldItem != null &&
                         !_pickupPending &&
                         _heldItem.HeldBy.Value == OwnerClientId &&
                         _rotateAction != null &&
                         _rotateAction.IsPressed();

        if (!IsRotatingItem || _lookAction == null)
            return;

        Vector2 delta = _lookAction.ReadValue<Vector2>() * _rotateSensitivity;
        _heldRotation = Quaternion.AngleAxis(delta.x, Vector3.up) *
                        Quaternion.AngleAxis(-delta.y, Vector3.right) *
                        _heldRotation;

        _heldItem.SetHeldRotationRpc(_heldRotation);
    }

    private void OnGUI()
    {
        if (!IsOwner || _taskSessionActive || _levelCompletePanelShown)
            return;

        string message = null;
        if (_targetedRobot != null)
        {
            message = IsHoldingToolbox()
                ? $"Press E to start {_targetedRobot.TaskDisplayName}"
                : "Pick up and hold the toolbox to start this task";
        }
        else if (_heldItem == null && IsLookingAtAvailableToolbox())
        {
            message = "Press E to pick up the toolbox";
        }
        else if (IsHoldingToolbox())
        {
            message = "Look at a robot and press E to start its task; press E away from robots to drop the toolbox";
        }

        if (string.IsNullOrEmpty(message))
            return;

        GUIStyle style = new GUIStyle(GUI.skin.box)
        {
            alignment = TextAnchor.MiddleCenter,
            font = _promptFont != null ? _promptFont : GUI.skin.box.font,
            fontSize = Mathf.Max(1, _promptFontSize),
            wordWrap = true
        };

        float screenMargin = Mathf.Max(0f, _promptScreenMargin);
        float boxWidth = Mathf.Min(
            Mathf.Max(1f, _promptMaxWidth),
            Mathf.Max(1f, Screen.width - screenMargin * 2f));
        float boxHeight = Mathf.Ceil(style.CalcHeight(new GUIContent(message), boxWidth)) + 8f;
        float boxX = (Screen.width - boxWidth) * 0.5f;
        float boxY = Mathf.Max(screenMargin, Screen.height - boxHeight - _promptBottomOffset);

        GUI.Box(new Rect(boxX, boxY, boxWidth, boxHeight), message, style);
    }

    private bool IsLookingAtAvailableToolbox()
    {
        if (_interactionCamera == null)
            return false;

        Ray interactionRay = new Ray(_interactionCamera.transform.position, _interactionCamera.transform.forward);
        if (!Physics.Raycast(interactionRay, out RaycastHit hit, Mathf.Max(0.1f, _interactRange)))
            return false;

        PickupItem item = hit.collider.GetComponentInParent<PickupItem>();
        return item != null && item.GetComponent<ToolboxItem>() != null &&
               item.IsSpawned && item.HeldBy.Value == ulong.MaxValue;
    }
}
