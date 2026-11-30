using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Controls the Gameplay scene's all-tasks-complete panel and its navigation buttons.
/// </summary>
public sealed class LevelCompletionPanel : MonoBehaviour
{
    private const string CompletionPanelObjectName = "Game Over";
    private const string RestartButtonObjectName = "Restart";
    private const string MainMenuButtonObjectName = "Quit";

    [SerializeField] private string _gameplaySceneName = "Gameplay";
    [SerializeField] private string _mainMenuSceneName = "Menu";

    private GameObject _completionPanel;
    private Button _restartButton;
    private Button _mainMenuButton;
    private PlayerMovement _ownerMovement;
    private bool _ownerMovementWasEnabled;
    private bool _hasShownPanel;

    private void Awake()
    {
        Transform panelTransform = transform.Find(CompletionPanelObjectName);
        if (panelTransform == null)
        {
            Debug.LogError($"Could not find '{CompletionPanelObjectName}' under {name}.", this);
            return;
        }

        _completionPanel = panelTransform.gameObject;
        _restartButton = panelTransform.Find(RestartButtonObjectName)?.GetComponent<Button>();
        _mainMenuButton = panelTransform.Find(MainMenuButtonObjectName)?.GetComponent<Button>();

        if (_restartButton == null || _mainMenuButton == null)
            Debug.LogError("The completion panel needs Restart and Quit buttons.", this);

        if (_restartButton != null)
            _restartButton.onClick.AddListener(RestartLevel);

        if (_mainMenuButton != null)
            _mainMenuButton.onClick.AddListener(ReturnToMainMenu);

        _completionPanel.SetActive(false);
    }

    private void OnDestroy()
    {
        if (_restartButton != null)
            _restartButton.onClick.RemoveListener(RestartLevel);

        if (_mainMenuButton != null)
            _mainMenuButton.onClick.RemoveListener(ReturnToMainMenu);
    }

    /// <summary>
    /// Displays the completion panel, releases the cursor, and stops the local player's movement.
    /// </summary>
    public void ShowPanel()
    {
        if (_completionPanel == null || _hasShownPanel)
            return;

        _hasShownPanel = true;
        _completionPanel.SetActive(true);
        SetOwnerMovementEnabled(false);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    private void RestartLevel()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsListening)
        {
            SceneManager.LoadScene(_gameplaySceneName, LoadSceneMode.Single);
            return;
        }

        PlayerInteraction[] playerInteractions = FindObjectsByType<PlayerInteraction>(FindObjectsSortMode.None);
        foreach (PlayerInteraction playerInteraction in playerInteractions)
        {
            if (playerInteraction != null && playerInteraction.IsOwner)
            {
                playerInteraction.RequestLevelRestart(_gameplaySceneName);
                return;
            }
        }

        Debug.LogError("Could not find the local player's interaction component to restart the level.", this);
    }

    private void ReturnToMainMenu()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager != null && networkManager.IsListening)
            networkManager.Shutdown();

        SceneManager.LoadScene(_mainMenuSceneName, LoadSceneMode.Single);
    }

    private void SetOwnerMovementEnabled(bool isEnabled)
    {
        PlayerMovement[] playerMovements = FindObjectsByType<PlayerMovement>(FindObjectsSortMode.None);
        foreach (PlayerMovement playerMovement in playerMovements)
        {
            if (playerMovement == null || !playerMovement.IsOwner)
                continue;

            if (!isEnabled)
            {
                _ownerMovement = playerMovement;
                _ownerMovementWasEnabled = playerMovement.enabled;
                playerMovement.enabled = false;
            }
            else if (playerMovement == _ownerMovement)
            {
                playerMovement.enabled = _ownerMovementWasEnabled;
            }
        }
    }
}
