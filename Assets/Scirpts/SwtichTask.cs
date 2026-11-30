using UnityEngine;
using UnityEngine.InputSystem;

public class SwitchTask : MonoBehaviour
{
    public GameObject up;
    public GameObject on;
    public bool isOn;
    public bool isUp;

    private RectTransform rectTransform;
    private bool initialIsOn;
    private bool initialIsUp;

    private void Awake()
    {
        rectTransform = GetComponent<RectTransform>();
        initialIsOn = isOn;
        initialIsUp = isUp;
    }

    private void Start()
    {
        ApplyVisualState();
    }

    /// <summary>
    /// Restores this switch to its authored state and returns whether it starts on.
    /// </summary>
    public bool ResetTaskState()
    {
        isOn = initialIsOn;
        isUp = initialIsUp;
        ApplyVisualState();
        return isOn;
    }

    private void ApplyVisualState()
    {
        if (on != null)
            on.SetActive(isOn);

        if (up != null)
            up.SetActive(isUp);
    }

    private void Update()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null || !mouse.leftButton.wasPressedThisFrame || rectTransform == null)
            return;

        Vector2 pointerPosition = mouse.position.ReadValue();
        if (!RectTransformUtility.RectangleContainsScreenPoint(rectTransform, pointerPosition, null))
            return;

        isUp = !isUp;
        isOn = !isOn;

        if (on != null)
            on.SetActive(isOn);

        if (up != null)
            up.SetActive(isUp);

        if (SwitchCount.instance != null)
            SwitchCount.instance.SwitchChange(isOn ? 1 : -1);

        NotifyNetworkState();
    }

    private void NotifyNetworkState()
    {
        int onCount = SwitchCount.instance != null ? SwitchCount.instance.CurrentCount : (isOn ? 1 : 0);
        TaskMinigameEvents.NotifySwitchStateChanged(name, isOn, isUp, onCount);
    }

    /// <summary>
    /// Applies a synchronized switch value without publishing another network update.
    /// </summary>
    public static void ApplyNetworkState(string switchName, bool networkIsOn, bool networkIsUp, int onCount)
    {
        SwitchTask[] switchTasks = FindObjectsByType<SwitchTask>(FindObjectsSortMode.None);
        foreach (SwitchTask switchTask in switchTasks)
        {
            if (switchTask == null || switchTask.name != switchName)
                continue;

            switchTask.isOn = networkIsOn;
            switchTask.isUp = networkIsUp;
            if (switchTask.on != null)
                switchTask.on.SetActive(networkIsOn);
            if (switchTask.up != null)
                switchTask.up.SetActive(networkIsUp);
        }

        if (SwitchCount.instance != null)
            SwitchCount.instance.SetNetworkCount(onCount);
    }
}
