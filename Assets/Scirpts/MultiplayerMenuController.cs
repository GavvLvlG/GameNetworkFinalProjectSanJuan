using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Unity.Netcode;
using UnityEngine.SceneManagement;
using Unity.Netcode.Transports.UTP;

public interface IMultiplayerMenuController
{
    void QuitGame();
    void StartClientGame();
    void StartHostGame();
}

public class MultiplayerMenuController : MonoBehaviour, IMultiplayerMenuController
{
    [Header("UI Panels")]
    [SerializeField] private GameObject mainPanel;
    [SerializeField] private GameObject hostingPanel;
    [SerializeField] private GameObject lobbyPanel;

    [SerializeField] private string gameSceneName = "Gameplay";

    [Header("Inputs & Buttons")]
    [SerializeField] private TMP_InputField ipAddressInput;
    [SerializeField] private TMP_Text lobbyAddressText;
    [SerializeField] private Button hostButton;
    [SerializeField] private Button clientButton;
    [SerializeField] private Button continueToLobbyButton;

    private NetworkManager _subscribedNetworkManager;

    private void Start()
    {
        if (mainPanel == null || hostingPanel == null || lobbyPanel == null ||
            hostButton == null || clientButton == null || continueToLobbyButton == null)
        {
            Debug.LogError("Assign all panels and buttons in the Inspector.", this);
            enabled = false;
            return;
        }

        mainPanel.SetActive(true);
        hostingPanel.SetActive(false);
        lobbyPanel.SetActive(false);

        hostButton.onClick.AddListener(StartHostGame);
        clientButton.onClick.AddListener(StartClientGame);
        continueToLobbyButton.onClick.AddListener(OpenLobbyPanel);

        _subscribedNetworkManager = NetworkManager.Singleton;
        if (_subscribedNetworkManager != null)
        {
            _subscribedNetworkManager.OnClientConnectedCallback += OnClientConnected;
            _subscribedNetworkManager.OnClientDisconnectCallback += OnClientDisconnected;
        }
    }

    private void OnDestroy()
    {
        if (hostButton != null)
            hostButton.onClick.RemoveListener(StartHostGame);

        if (clientButton != null)
            clientButton.onClick.RemoveListener(StartClientGame);

        if (continueToLobbyButton != null)
            continueToLobbyButton.onClick.RemoveListener(OpenLobbyPanel);

        if (_subscribedNetworkManager != null)
        {
            _subscribedNetworkManager.OnClientConnectedCallback -= OnClientConnected;
            _subscribedNetworkManager.OnClientDisconnectCallback -= OnClientDisconnected;
        }
    }

    public void StartHostGame()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null)
        {
            Debug.LogError("No active NetworkManager found in the scene.", this);
            return;
        }

        if (networkManager.IsListening)
        {
            Debug.LogWarning("A network session is already active.", this);
            return;
        }

        if (networkManager.StartHost())
        {
            UpdateLobbyAddressForHost(networkManager);
            Debug.Log("Host started successfully.", this);
            OpenHostingPanel();
        }
        else
        {
            Debug.LogError("Failed to start host.", this);
        }
    }

    public void StartClientGame()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null)
        {
            Debug.LogError("No active NetworkManager found in the scene.", this);
            return;
        }

        if (networkManager.IsListening)
        {
            Debug.LogWarning("A network session is already active.", this);
            return;
        }

        if (ipAddressInput == null || string.IsNullOrWhiteSpace(ipAddressInput.text))
        {
            Debug.LogWarning("Enter the host IP address before joining.", this);
            return;
        }

        if (!TryParseHostAddress(ipAddressInput.text, out IPAddress targetAddress, out int? requestedPort) ||
            targetAddress.Equals(IPAddress.Any) || targetAddress.Equals(IPAddress.IPv6Any))
        {
            Debug.LogWarning("Enter a valid host IP, optionally with a port (for example, 192.168.1.10:7777).", this);
            return;
        }

        UnityTransport transport = networkManager.GetComponent<UnityTransport>();
        if (transport == null)
        {
            Debug.LogError("UnityTransport is missing from the NetworkManager.", this);
            return;
        }

        transport.ConnectionData.Address = targetAddress.ToString();
        if (requestedPort.HasValue)
            transport.ConnectionData.Port = (ushort)requestedPort.Value;

        if (networkManager.StartClient())
        {
            if (lobbyAddressText != null)
                lobbyAddressText.text = $"Connecting to host: {targetAddress}:{transport.ConnectionData.Port}";

            Debug.Log($"Client connection started for {targetAddress}:{transport.ConnectionData.Port}; waiting for host approval.", this);
        }
        else
        {
            Debug.LogError("Failed to start client.", this);
        }
    }

    private static bool TryParseHostAddress(string input, out IPAddress address, out int? port)
    {
        address = null;
        port = null;
        string value = input.Trim();
        if (string.IsNullOrEmpty(value))
            return false;

        if (value[0] == '[')
        {
            int closingBracket = value.IndexOf(']');
            if (closingBracket <= 1 || !IPAddress.TryParse(value.Substring(1, closingBracket - 1), out address))
                return false;

            string portSuffix = value.Substring(closingBracket + 1);
            if (portSuffix.Length == 0)
                return true;

            if (portSuffix[0] != ':' || !TryParsePort(portSuffix.Substring(1), out int parsedPort))
                return false;

            port = parsedPort;
            return true;
        }

        if (IPAddress.TryParse(value, out address))
            return true;

        int separatorIndex = value.LastIndexOf(':');
        if (separatorIndex <= 0 || value.IndexOf(':') != separatorIndex ||
            !IPAddress.TryParse(value.Substring(0, separatorIndex), out address) ||
            address.AddressFamily != AddressFamily.InterNetwork ||
            !TryParsePort(value.Substring(separatorIndex + 1), out int ipv4Port))
        {
            address = null;
            return false;
        }

        port = ipv4Port;
        return true;
    }

    private static bool TryParsePort(string value, out int port)
    {
        return int.TryParse(value, out port) && port > 0 && port <= 65535;
    }

    private void UpdateLobbyAddressForHost(NetworkManager networkManager)
    {
        if (lobbyAddressText == null)
            return;

        UnityTransport transport = networkManager.GetComponent<UnityTransport>();
        if (transport == null)
        {
            lobbyAddressText.text = "Host address unavailable.";
            return;
        }

        string localAddress = GetLocalIPv4Address();
        if (string.IsNullOrEmpty(localAddress))
        {
            lobbyAddressText.text = $"Host is listening on port {transport.ConnectionData.Port}, but no LAN address was found.";
            return;
        }

        lobbyAddressText.text = $"HOST IP: {localAddress}:{transport.ConnectionData.Port}\nShare this address with players on your local network.";
    }

    private static string GetLocalIPv4Address()
    {
        string fallbackAddress = null;

        try
        {
            foreach (NetworkInterface networkInterface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (networkInterface.OperationalStatus != OperationalStatus.Up ||
                    networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation addressInfo in networkInterface.GetIPProperties().UnicastAddresses)
                {
                    IPAddress address = addressInfo.Address;
                    if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
                        continue;

                    byte[] octets = address.GetAddressBytes();
                    if (octets[0] == 169 && octets[1] == 254)
                        continue;

                    if (octets[0] == 10 ||
                        (octets[0] == 192 && octets[1] == 168) ||
                        (octets[0] == 172 && octets[1] >= 16 && octets[1] <= 31))
                    {
                        return address.ToString();
                    }

                    if (fallbackAddress == null)
                        fallbackAddress = address.ToString();
                }
            }
        }
        catch (NetworkInformationException)
        {
            return fallbackAddress;
        }

        return fallbackAddress;
    }

    private void OnClientConnected(ulong clientId)
    {
        if (_subscribedNetworkManager == null)
            return;

        if (_subscribedNetworkManager.IsServer)
        {
            if (clientId != NetworkManager.ServerClientId)
                Debug.Log($"Remote client {clientId} connected; total players: {_subscribedNetworkManager.ConnectedClientsIds.Count}.", this);
            return;
        }

        if (clientId != _subscribedNetworkManager.LocalClientId)
            return;

        UnityTransport transport = _subscribedNetworkManager.GetComponent<UnityTransport>();
        if (lobbyAddressText != null)
        {
            string address = transport != null ? transport.ConnectionData.Address : "host";
            string endpoint = transport != null && address.Contains(":") && !address.StartsWith("[")
                ? $"[{address}]:{transport.ConnectionData.Port}"
                : transport != null ? $"{address}:{transport.ConnectionData.Port}" : address;
            lobbyAddressText.text = $"Connected to host: {endpoint}";
        }

        Debug.Log("Connected to host; opening lobby.", this);
        OpenLobbyPanel();
    }

    private void OnClientDisconnected(ulong clientId)
    {
        if (_subscribedNetworkManager == null || _subscribedNetworkManager.IsServer ||
            clientId != _subscribedNetworkManager.LocalClientId)
        {
            return;
        }

        Debug.LogWarning("Disconnected from the host. Return to the main menu and try again.", this);
        OpenMainPanel();
    }

    private void OpenHostingPanel()
    {
        mainPanel.SetActive(false);
        hostingPanel.SetActive(true);
        lobbyPanel.SetActive(false);
    }

    private void OpenLobbyPanel()
    {
        mainPanel.SetActive(false);
        hostingPanel.SetActive(false);
        lobbyPanel.SetActive(true);
    }

    private void OpenMainPanel()
    {
        mainPanel.SetActive(true);
        hostingPanel.SetActive(false);
        lobbyPanel.SetActive(false);
    }

    public void EnterGameScene()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsListening || !networkManager.IsHost)
        {
            Debug.LogWarning("Only the active host can start the game.", this);
            return;
        }

        if (networkManager.SceneManager == null || string.IsNullOrWhiteSpace(gameSceneName))
        {
            Debug.LogError("Network scene management or the gameplay scene name is not configured.", this);
            return;
        }

        SceneEventProgressStatus status = networkManager.SceneManager.LoadScene(gameSceneName, LoadSceneMode.Single);
        if (status != SceneEventProgressStatus.Started)
        {
            Debug.LogError($"Network scene load for '{gameSceneName}' did not start: {status}.", this);
            return;
        }

        Debug.Log($"Network scene load started for '{gameSceneName}' with {Mathf.Max(0, networkManager.ConnectedClientsIds.Count - 1)} remote client(s) connected.", this);
    }

    public void QuitGame()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager != null && networkManager.IsListening)
            networkManager.Shutdown();

        Application.Quit();
    }
}
