using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using Unity.Collections;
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
    private const ulong NoTaskOwnerClientId = ulong.MaxValue;
    private const string LightTaskRootName = "Light Task";
    private const string SteeringTaskRootName = "Steering Task";
    private const string WireTaskRootName = "Wire Task";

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
    private readonly NetworkVariable<FixedString512Bytes> _networkTaskScenePath = new NetworkVariable<FixedString512Bytes>(writePerm: NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<ulong> _networkTaskOwnerClientId = new NetworkVariable<ulong>(NoTaskOwnerClientId, writePerm: NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> _networkGameOver = new NetworkVariable<bool>(writePerm: NetworkVariableWritePermission.Server);
    private readonly NetworkList<FixedString512Bytes> _networkCompletedTaskPaths = new NetworkList<FixedString512Bytes>();
    private readonly NetworkList<FixedString512Bytes> _networkTaskVisualStates = new NetworkList<FixedString512Bytes>();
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
    private bool _wasCursorVisible;
    private CursorLockMode _previousCursorLockState;
    private string _requestedTaskScenePath;
    private GameObject _activeTaskRoot;
    private Coroutine _completionRoutine;
    private Coroutine _taskVisualRefreshRoutine;
    private RobotTaskInteractable _targetedRobot;
    private bool _showCompletionAfterTaskClose;
    private float _nextSteeringSyncTime;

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
        _networkTaskScenePath.OnValueChanged += OnNetworkTaskScenePathChanged;
        _networkTaskOwnerClientId.OnValueChanged += OnNetworkTaskOwnerClientIdChanged;
        _networkGameOver.OnValueChanged += OnNetworkGameOverChanged;
        _networkCompletedTaskPaths.OnListChanged += OnNetworkCompletedTaskPathsChanged;
        _networkTaskVisualStates.OnListChanged += OnNetworkTaskVisualStatesChanged;

        if (IsServer && IsOwner && SceneManager.GetActiveScene().name == GameplaySceneName)
            ResetServerGameState();
        else if (IsServer && !IsOwner)
            CopyServerGameStateToThisPlayer();

        if (!IsOwner)
            return;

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
        TaskMinigameEvents.SwitchStateChanged += OnSwitchStateChanged;
        TaskMinigameEvents.SteeringStateChanged += OnSteeringStateChanged;
        TaskMinigameEvents.WireConnected += OnWireConnected;
        RefreshReplicatedLocalState();
    }

    public override void OnNetworkDespawn()
    {
        _networkTaskScenePath.OnValueChanged -= OnNetworkTaskScenePathChanged;
        _networkTaskOwnerClientId.OnValueChanged -= OnNetworkTaskOwnerClientIdChanged;
        _networkGameOver.OnValueChanged -= OnNetworkGameOverChanged;
        _networkCompletedTaskPaths.OnListChanged -= OnNetworkCompletedTaskPathsChanged;
        _networkTaskVisualStates.OnListChanged -= OnNetworkTaskVisualStatesChanged;

        if (IsOwner)
        {
            TaskMinigameEvents.TaskCompleted -= OnMinigameTaskCompleted;
            TaskMinigameEvents.SwitchStateChanged -= OnSwitchStateChanged;
            TaskMinigameEvents.SteeringStateChanged -= OnSteeringStateChanged;
            TaskMinigameEvents.WireConnected -= OnWireConnected;
        }

        _rotateAction?.Disable();
        _interactAction = null;
        _lookAction = null;
        _heldItem = null;
        _pickupPending = false;
        _targetedRobot = null;
        IsRotatingItem = false;
        FinishTaskSessionLocal();
    }

    public override void OnDestroy()
    {
        TaskMinigameEvents.TaskCompleted -= OnMinigameTaskCompleted;
        TaskMinigameEvents.SwitchStateChanged -= OnSwitchStateChanged;
        TaskMinigameEvents.SteeringStateChanged -= OnSteeringStateChanged;
        TaskMinigameEvents.WireConnected -= OnWireConnected;
        _rotateAction?.Dispose();
        base.OnDestroy();
    }

    private void Update()
    {
        if (!IsOwner)
            return;

        UpdatePickupRequestState();

        if (_taskSessionActive || _levelCompletePanelShown)
        {
            if (_taskSessionActive && _networkTaskOwnerClientId.Value == OwnerClientId &&
                Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
                RequestCloseTaskSession();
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
        if (_taskSessionActive || string.IsNullOrWhiteSpace(taskScenePath))
            return;

        if (!TryGetTaskRootName(taskScenePath, out _) || !IsGameplayTaskPath(taskScenePath))
        {
            Debug.LogError($"Task path '{taskScenePath}' is not a registered Gameplay task.", this);
            return;
        }

        if (IsServer)
            StartTaskSessionOnServer(taskScenePath);
        else
            RequestTaskSessionRpc(taskScenePath);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void RequestTaskSessionRpc(string taskScenePath)
    {
        StartTaskSessionOnServer(taskScenePath);
    }

    private void StartTaskSessionOnServer(string taskScenePath)
    {
        if (!IsServer || !IsSpawned || string.IsNullOrWhiteSpace(taskScenePath))
            return;

        PlayerInteraction hostState = GetHostPlayerInteraction();
        if (hostState == null || hostState._networkGameOver.Value || !string.IsNullOrEmpty(hostState._networkTaskScenePath.Value.ToString()))
            return;

        if (!TryGetTaskRootName(taskScenePath, out _) || !IsGameplayTaskPath(taskScenePath))
        {
            Debug.LogWarning($"Rejected task request for unregistered Gameplay path '{taskScenePath}'.", this);
            return;
        }

        hostState.SetServerTaskScenePath(taskScenePath, OwnerClientId);
        hostState.SetServerTaskVisualStateList(null);
        PrepareLocalOwnerForTask(taskScenePath, OwnerClientId);
    }

    private void PrepareLocalOwnerForTask(string taskScenePath, ulong taskOwnerClientId)
    {
        PlayerInteraction localOwner = GetLocalOwnerPlayerInteraction();
        if (localOwner != null && localOwner.OwnerClientId == taskOwnerClientId)
            localOwner.BeginTaskSessionLocal(taskScenePath);
    }

    private void BeginTaskSessionLocal(string taskScenePath)
    {
        if (!IsOwner || string.IsNullOrWhiteSpace(taskScenePath) || _networkTaskOwnerClientId.Value != OwnerClientId)
            return;

        if (_taskSessionActive && string.Equals(_requestedTaskScenePath, taskScenePath, StringComparison.OrdinalIgnoreCase))
            return;

        if (_taskSessionActive)
            FinishTaskSessionLocal();

        if (!TryGetTaskRootName(taskScenePath, out string rootName))
            return;

        _taskSessionActive = true;
        _taskCloseRequested = false;
        _requestedTaskScenePath = taskScenePath;
        _activeTaskRoot = FindGameplayTaskRoot(rootName);
        _showCompletionAfterTaskClose = false;
        SuspendPlayerControls();

        if (_activeTaskRoot == null)
        {
            Debug.LogError($"Gameplay scene is missing the task canvas root '{rootName}'.", this);
            return;
        }

        _activeTaskRoot.SetActive(true);
        ResetTaskRootState(_activeTaskRoot);
        ScheduleNetworkTaskVisualStateApply();
    }

    private static void ResetTaskRootState(GameObject taskRoot)
    {
        SwitchTask[] switches = taskRoot.GetComponentsInChildren<SwitchTask>(true);
        int initialOnCount = 0;
        foreach (SwitchTask switchTask in switches)
        {
            if (switchTask != null && switchTask.ResetTaskState())
                initialOnCount++;
        }

        SwitchCount switchCount = taskRoot.GetComponentInChildren<SwitchCount>(true);
        if (switchCount != null)
            switchCount.ResetTaskState(initialOnCount);

        StabilizeSteering[] steeringTasks = taskRoot.GetComponentsInChildren<StabilizeSteering>(true);
        foreach (StabilizeSteering steeringTask in steeringTasks)
        {
            if (steeringTask != null)
                steeringTask.ResetTaskState();
        }

        WireTask[] wireTasks = taskRoot.GetComponentsInChildren<WireTask>(true);
        foreach (WireTask wireTask in wireTasks)
        {
            if (wireTask != null)
                wireTask.ResetTaskState();
        }
    }

    private static bool TryGetTaskRootName(string taskScenePath, out string rootName)
    {
        int separatorIndex = Mathf.Max(taskScenePath.LastIndexOf('/'), taskScenePath.LastIndexOf('\\'));
        string fileName = separatorIndex >= 0 ? taskScenePath.Substring(separatorIndex + 1) : taskScenePath;

        if (string.Equals(fileName, "Task Test.unity", StringComparison.OrdinalIgnoreCase))
            rootName = LightTaskRootName;
        else if (string.Equals(fileName, "Task test 3.unity", StringComparison.OrdinalIgnoreCase))
            rootName = SteeringTaskRootName;
        else if (string.Equals(fileName, "Tast 2.unity", StringComparison.OrdinalIgnoreCase))
            rootName = WireTaskRootName;
        else
        {
            rootName = null;
            return false;
        }

        return true;
    }

    private static GameObject FindGameplayTaskRoot(string rootName)
    {
        Scene gameplayScene = SceneManager.GetSceneByName(GameplaySceneName);
        if (!gameplayScene.IsValid() || !gameplayScene.isLoaded)
            return null;

        foreach (GameObject root in gameplayScene.GetRootGameObjects())
        {
            if (root != null && string.Equals(root.name, rootName, StringComparison.Ordinal))
                return root;
        }

        return null;
    }

    private bool IsGameplayTaskPath(string taskScenePath)
    {
        Scene gameplayScene = SceneManager.GetSceneByName(GameplaySceneName);
        if (!gameplayScene.IsValid() || !gameplayScene.isLoaded)
            return false;

        foreach (GameObject root in gameplayScene.GetRootGameObjects())
        {
            RobotTaskInteractable[] robotTasks = root.GetComponentsInChildren<RobotTaskInteractable>(true);
            foreach (RobotTaskInteractable robotTask in robotTasks)
            {
                if (robotTask != null && string.Equals(robotTask.TaskScenePath, taskScenePath, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    private void OnMinigameTaskCompleted()
    {
        if (!IsOwner || !_taskSessionActive || _networkTaskOwnerClientId.Value != OwnerClientId || _taskCloseRequested)
            return;

        if (_completionRoutine != null)
            StopCoroutine(_completionRoutine);

        _completionRoutine = StartCoroutine(CloseAfterCompletionPrompt());
    }

    private IEnumerator CloseAfterCompletionPrompt()
    {
        yield return new WaitForSecondsRealtime(_completionDisplaySeconds);
        _completionRoutine = null;
        if (string.IsNullOrWhiteSpace(_requestedTaskScenePath) || _taskCloseRequested)
            yield break;

        _taskCloseRequested = true;
        if (IsServer)
            CompleteTaskSessionOnServer(_requestedTaskScenePath);
        else
            RequestTaskCompletionRpc(_requestedTaskScenePath);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void RequestTaskCompletionRpc(string taskScenePath)
    {
        CompleteTaskSessionOnServer(taskScenePath);
    }

    private void CompleteTaskSessionOnServer(string taskScenePath)
    {
        if (!IsServer)
            return;

        PlayerInteraction hostState = GetHostPlayerInteraction();
        if (hostState == null || hostState._networkTaskOwnerClientId.Value != OwnerClientId ||
            !string.Equals(hostState._networkTaskScenePath.Value.ToString(), taskScenePath, StringComparison.OrdinalIgnoreCase))
            return;

        hostState.AddServerCompletedTask(taskScenePath);
        bool allTasksCompleted = hostState.HaveCompletedAllRobotTasks();
        hostState.SetServerGameOver(allTasksCompleted);
        hostState.SetServerTaskScenePath(string.Empty);
        hostState.SetServerTaskVisualStateList(null);
    }

    private void RequestCloseTaskSession()
    {
        if (!_taskSessionActive || _taskCloseRequested || string.IsNullOrWhiteSpace(_requestedTaskScenePath))
            return;

        _taskCloseRequested = true;
        if (IsServer)
            CloseTaskSessionOnServer(_requestedTaskScenePath);
        else
            RequestCloseTaskSessionRpc(_requestedTaskScenePath);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void RequestCloseTaskSessionRpc(string taskScenePath)
    {
        CloseTaskSessionOnServer(taskScenePath);
    }

    private void CloseTaskSessionOnServer(string taskScenePath)
    {
        if (!IsServer)
            return;

        PlayerInteraction hostState = GetHostPlayerInteraction();
        if (hostState == null || hostState._networkTaskOwnerClientId.Value != OwnerClientId ||
            !string.Equals(hostState._networkTaskScenePath.Value.ToString(), taskScenePath, StringComparison.OrdinalIgnoreCase))
            return;

        hostState.SetServerTaskScenePath(string.Empty);
        hostState.SetServerTaskVisualStateList(null);
    }


    private void OnNetworkTaskScenePathChanged(FixedString512Bytes previousValue, FixedString512Bytes newValue)
    {
        RefreshTaskSessionFromNetwork();
    }

    private void OnNetworkTaskOwnerClientIdChanged(ulong previousValue, ulong newValue)
    {
        RefreshTaskSessionFromNetwork();
    }

    private void RefreshTaskSessionFromNetwork()
    {
        if (!IsOwner)
            return;

        string taskScenePath = _networkTaskScenePath.Value.ToString();
        if (!string.IsNullOrEmpty(taskScenePath) && _networkTaskOwnerClientId.Value == OwnerClientId)
        {
            BeginTaskSessionLocal(taskScenePath);
            return;
        }

        if (!_taskSessionActive)
            return;

        bool showCompletionPanel = _showCompletionAfterTaskClose || _networkGameOver.Value;
        FinishTaskSessionLocal();
        if (showCompletionPanel)
            ShowLevelCompletionPanel();
    }

    private void OnNetworkGameOverChanged(bool previousValue, bool newValue)
    {
        if (!IsOwner)
            return;

        _showCompletionAfterTaskClose = newValue && _taskSessionActive;
        if (newValue && !_taskSessionActive)
            ShowLevelCompletionPanel();
        else if (!newValue)
            _levelCompletePanelShown = false;
    }

    private void OnNetworkCompletedTaskPathsChanged(NetworkListEvent<FixedString512Bytes> changeEvent)
    {
        _completedTaskScenePaths.Clear();
        foreach (FixedString512Bytes taskPath in _networkCompletedTaskPaths)
            _completedTaskScenePaths.Add(taskPath.ToString());
    }

    private void OnNetworkTaskVisualStatesChanged(NetworkListEvent<FixedString512Bytes> changeEvent)
    {
        if (IsOwner && _taskSessionActive && _activeTaskRoot != null && _activeTaskRoot.activeInHierarchy)
            ScheduleNetworkTaskVisualStateApply();
    }

    private void RefreshReplicatedLocalState()
    {
        OnNetworkCompletedTaskPathsChanged(default);
        RefreshTaskSessionFromNetwork();
        if (_networkGameOver.Value)
        {
            if (_taskSessionActive)
                _showCompletionAfterTaskClose = true;
            else
                ShowLevelCompletionPanel();
        }
        ScheduleNetworkTaskVisualStateApply();
    }

    private static PlayerInteraction GetHostPlayerInteraction()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || networkManager.SpawnManager == null)
            return null;

        NetworkObject hostPlayer = networkManager.SpawnManager.GetPlayerNetworkObject(NetworkManager.ServerClientId);
        return hostPlayer != null ? hostPlayer.GetComponent<PlayerInteraction>() : null;
    }

    private static PlayerInteraction GetLocalOwnerPlayerInteraction()
    {
        PlayerInteraction[] interactions = FindObjectsByType<PlayerInteraction>(FindObjectsSortMode.None);
        foreach (PlayerInteraction interaction in interactions)
        {
            if (interaction != null && interaction.IsSpawned && interaction.IsOwner && interaction.IsClient)
                return interaction;
        }

        return null;
    }

    private static PlayerInteraction[] GetServerPlayerInteractions()
    {
        PlayerInteraction[] interactions = FindObjectsByType<PlayerInteraction>(FindObjectsSortMode.None);
        List<PlayerInteraction> serverInteractions = new List<PlayerInteraction>(interactions.Length);
        foreach (PlayerInteraction interaction in interactions)
        {
            if (interaction != null && interaction.IsSpawned && interaction.IsServer)
                serverInteractions.Add(interaction);
        }

        return serverInteractions.ToArray();
    }

    private void ResetServerGameState()
    {
        foreach (PlayerInteraction interaction in GetServerPlayerInteractions())
        {
            interaction._networkTaskScenePath.Value = default;
            interaction._networkTaskOwnerClientId.Value = NoTaskOwnerClientId;
            interaction._networkGameOver.Value = false;
            interaction._networkCompletedTaskPaths.Clear();
            interaction._networkTaskVisualStates.Clear();
            interaction._completedTaskScenePaths.Clear();
        }
    }

    private void CopyServerGameStateToThisPlayer()
    {
        PlayerInteraction hostState = GetHostPlayerInteraction();
        if (hostState == null || hostState == this)
            return;

        _networkTaskOwnerClientId.Value = hostState._networkTaskOwnerClientId.Value;
        _networkTaskScenePath.Value = hostState._networkTaskScenePath.Value;
        _networkGameOver.Value = hostState._networkGameOver.Value;
        _networkCompletedTaskPaths.Clear();
        foreach (FixedString512Bytes taskPath in hostState._networkCompletedTaskPaths)
            _networkCompletedTaskPaths.Add(taskPath);
        _networkTaskVisualStates.Clear();
        foreach (FixedString512Bytes taskState in hostState._networkTaskVisualStates)
            _networkTaskVisualStates.Add(taskState);
        OnNetworkCompletedTaskPathsChanged(default);
    }

    private void SetServerTaskScenePath(string taskScenePath, ulong taskOwnerClientId = NoTaskOwnerClientId)
    {
        bool isOpeningSession = !string.IsNullOrEmpty(taskScenePath);
        FixedString512Bytes value = isOpeningSession ? new FixedString512Bytes(taskScenePath) : default;
        foreach (PlayerInteraction interaction in GetServerPlayerInteractions())
        {
            if (isOpeningSession)
            {
                interaction._networkTaskOwnerClientId.Value = taskOwnerClientId;
                interaction._networkTaskScenePath.Value = value;
            }
            else
            {
                interaction._networkTaskScenePath.Value = default;
                interaction._networkTaskOwnerClientId.Value = NoTaskOwnerClientId;
            }
        }
    }

    private void SetServerGameOver(bool isGameOver)
    {
        foreach (PlayerInteraction interaction in GetServerPlayerInteractions())
            interaction._networkGameOver.Value = isGameOver;
    }

    private void AddServerCompletedTask(string taskScenePath)
    {
        FixedString512Bytes taskPath = new FixedString512Bytes(taskScenePath);
        foreach (PlayerInteraction interaction in GetServerPlayerInteractions())
        {
            interaction._completedTaskScenePaths.Add(taskScenePath);
            if (!interaction._networkCompletedTaskPaths.Contains(taskPath))
                interaction._networkCompletedTaskPaths.Add(taskPath);
        }
    }

    private void SetServerCompletedTasksEmpty()
    {
        foreach (PlayerInteraction interaction in GetServerPlayerInteractions())
        {
            interaction._networkCompletedTaskPaths.Clear();
            interaction._completedTaskScenePaths.Clear();
        }
    }

    private void SetServerTaskVisualStateList(string serializedState)
    {
        foreach (PlayerInteraction interaction in GetServerPlayerInteractions())
        {
            interaction._networkTaskVisualStates.Clear();
            if (!string.IsNullOrEmpty(serializedState))
                interaction._networkTaskVisualStates.Add(new FixedString512Bytes(serializedState));
        }
    }

    private void SetServerTaskVisualState(string key, string value, ulong taskOwnerClientId)
    {
        PlayerInteraction hostState = GetHostPlayerInteraction();
        if (hostState == null || hostState._networkTaskOwnerClientId.Value != taskOwnerClientId ||
            string.IsNullOrEmpty(hostState._networkTaskScenePath.Value.ToString()))
            return;

        string serialized = string.IsNullOrEmpty(value) ? null : $"{key}={value}";
        foreach (PlayerInteraction interaction in GetServerPlayerInteractions())
        {
            int existingIndex = -1;
            for (int index = 0; index < interaction._networkTaskVisualStates.Count; index++)
            {
                string existing = interaction._networkTaskVisualStates[index].ToString();
                int separator = existing.IndexOf('=');
                if (separator > 0 && string.Equals(existing.Substring(0, separator), key, StringComparison.Ordinal))
                {
                    existingIndex = index;
                    break;
                }
            }

            if (serialized == null)
            {
                if (existingIndex >= 0)
                    interaction._networkTaskVisualStates.RemoveAt(existingIndex);
            }
            else if (existingIndex >= 0)
            {
                interaction._networkTaskVisualStates[existingIndex] = new FixedString512Bytes(serialized);
            }
            else
            {
                interaction._networkTaskVisualStates.Add(new FixedString512Bytes(serialized));
            }
        }
    }

    private void OnSwitchStateChanged(string switchName, bool isOn, bool isUp, int onCount)
    {
        if (!IsOwner || !_taskSessionActive || string.IsNullOrEmpty(switchName))
            return;

        string value = $"{(isOn ? 1 : 0)}|{(isUp ? 1 : 0)}|{onCount}";
        if (IsServer)
            SetServerTaskVisualState($"switch|{switchName}", value, OwnerClientId);
        else
            SubmitTaskVisualStateRpc($"switch|{switchName}", value);
    }

    private void OnSteeringStateChanged(Vector2 anchoredPosition, bool isCompleted)
    {
        if (!IsOwner || !_taskSessionActive || (!isCompleted && Time.unscaledTime < _nextSteeringSyncTime))
            return;

        _nextSteeringSyncTime = Time.unscaledTime + 0.08f;
        string value = $"{anchoredPosition.x.ToString(CultureInfo.InvariantCulture)}|{anchoredPosition.y.ToString(CultureInfo.InvariantCulture)}|{(isCompleted ? 1 : 0)}";
        if (IsServer)
            SetServerTaskVisualState("steering|Crosshair", value, OwnerClientId);
        else
            SubmitTaskVisualStateRpc("steering|Crosshair", value);
    }

    private void OnWireConnected(string wireName)
    {
        if (!IsOwner || !_taskSessionActive || string.IsNullOrEmpty(wireName))
            return;

        if (IsServer)
            SetServerTaskVisualState($"wire|{wireName}", "1", OwnerClientId);
        else
            SubmitTaskVisualStateRpc($"wire|{wireName}", "1");
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void SubmitTaskVisualStateRpc(string key, string value)
    {
        PlayerInteraction hostState = GetHostPlayerInteraction();
        if (hostState == null || hostState._networkTaskOwnerClientId.Value != OwnerClientId ||
            string.IsNullOrEmpty(hostState._networkTaskScenePath.Value.ToString()))
            return;

        hostState.SetServerTaskVisualState(key, value, OwnerClientId);
    }

    private void ScheduleNetworkTaskVisualStateApply()
    {
        if (!IsOwner || _taskVisualRefreshRoutine != null)
            return;

        _taskVisualRefreshRoutine = StartCoroutine(ApplyNetworkTaskVisualStatesNextFrame());
    }

    private IEnumerator ApplyNetworkTaskVisualStatesNextFrame()
    {
        yield return null;
        _taskVisualRefreshRoutine = null;
        ApplyNetworkTaskVisualStates();
    }

    private void ApplyNetworkTaskVisualStates()
    {
        if (!IsOwner || !_taskSessionActive || _activeTaskRoot == null || !_activeTaskRoot.activeInHierarchy)
            return;

        foreach (FixedString512Bytes stateEntry in _networkTaskVisualStates)
        {
            string state = stateEntry.ToString();
            int separator = state.IndexOf('=');
            if (separator <= 0)
                continue;

            string key = state.Substring(0, separator);
            string[] values = state.Substring(separator + 1).Split('|');
            if (key.StartsWith("switch|", StringComparison.Ordinal) && values.Length >= 3 &&
                int.TryParse(values[0], out int isOn) && int.TryParse(values[1], out int isUp) && int.TryParse(values[2], out int onCount))
            {
                SwitchTask.ApplyNetworkState(key.Substring("switch|".Length), isOn != 0, isUp != 0, onCount);
            }
            else if (key == "steering|Crosshair" && values.Length >= 3 &&
                     float.TryParse(values[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                     float.TryParse(values[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) &&
                     int.TryParse(values[2], out int completed))
            {
                StabilizeSteering.ApplyNetworkState(new Vector2(x, y), completed != 0);
            }
            else if (key.StartsWith("wire|", StringComparison.Ordinal))
            {
                WireTask.ApplyNetworkConnection(key.Substring("wire|".Length));
            }
        }
    }

    private void FinishTaskSessionLocal()
    {
        if (_completionRoutine != null)
        {
            StopCoroutine(_completionRoutine);
            _completionRoutine = null;
        }

        if (_taskVisualRefreshRoutine != null)
        {
            StopCoroutine(_taskVisualRefreshRoutine);
            _taskVisualRefreshRoutine = null;
        }

        if (_activeTaskRoot != null)
            _activeTaskRoot.SetActive(false);

        _activeTaskRoot = null;
        _taskSessionActive = false;
        _taskCloseRequested = false;
        _requestedTaskScenePath = null;
        _showCompletionAfterTaskClose = false;
        RestorePlayerControls();
    }

    private void ShowLevelCompletionPanel()
    {
        if (!IsOwner || _levelCompletePanelShown)
            return;

        _levelCompletePanelShown = true;
        LevelCompletionPanel completionPanel = FindFirstObjectByType<LevelCompletionPanel>();
        if (completionPanel != null)
            completionPanel.ShowPanel();
        else
            Debug.LogError("Gameplay scene is missing the LevelCompletionPanel component.", this);
    }

    private static void RequestServerRestart(string gameplaySceneName)
    {
        PlayerInteraction hostState = GetHostPlayerInteraction();
        if (hostState != null)
            hostState.RestartGameplayOnServer(gameplaySceneName);
    }

    private void RestartGameplayOnServer(string gameplaySceneName)
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (!IsServer || networkManager == null || !networkManager.IsListening || networkManager.SceneManager == null)
        {
            Debug.LogError("A listening host with network scene management is required to restart multiplayer gameplay.", this);
            return;
        }

        SetServerTaskScenePath(string.Empty);
        SetServerGameOver(false);
        SetServerCompletedTasksEmpty();
        SetServerTaskVisualStateList(null);

        SceneEventProgressStatus status = networkManager.SceneManager.LoadScene(gameplaySceneName, LoadSceneMode.Single);
        if (status != SceneEventProgressStatus.Started)
            Debug.LogError($"Network restart to '{gameplaySceneName}' failed to start: {status}.", this);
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
    /// Requests a host-authoritative restart so every connected player returns to the same gameplay state.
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
            RestartGameplayOnServer(gameplaySceneName);
        else
            RequestLevelRestartRpc(gameplaySceneName);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void RequestLevelRestartRpc(string gameplaySceneName)
    {
        RequestServerRestart(gameplaySceneName);
    }

    private void SuspendPlayerControls()
    {
        if (_taskControlsSuspended)
            return;

        _taskControlsSuspended = true;
        _wasMovementEnabled = _playerMovement != null && _playerMovement.enabled;
        _previousCursorLockState = Cursor.lockState;
        _wasCursorVisible = Cursor.visible;

        if (_playerMovement != null)
            _playerMovement.enabled = false;

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    private void RestorePlayerControls()
    {
        if (!_taskControlsSuspended)
            return;

        if (_playerMovement != null)
            _playerMovement.enabled = _wasMovementEnabled;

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
