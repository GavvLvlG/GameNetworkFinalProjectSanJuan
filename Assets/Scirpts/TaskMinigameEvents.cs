using System;
using UnityEngine;

/// <summary>
/// Publishes task completion and local puzzle-state changes for multiplayer synchronization.
/// </summary>
public static class TaskMinigameEvents
{
    /// <summary>
    /// Occurs when a task minigame is completed.
    /// </summary>
    public static event Action TaskCompleted;
    public static event Action<string, bool, bool, int> SwitchStateChanged;
    public static event Action<Vector2, bool> SteeringStateChanged;
    public static event Action<string> WireConnected;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetEvents()
    {
        TaskCompleted = null;
        SwitchStateChanged = null;
        SteeringStateChanged = null;
        WireConnected = null;
    }

    /// <summary>
    /// Notifies listeners that a task minigame has been completed.
    /// </summary>
    public static void NotifyCompleted()
    {
        TaskCompleted?.Invoke();
    }

    /// <summary>
    /// Reports a switch state and current task count for host-authoritative synchronization.
    /// </summary>
    public static void NotifySwitchStateChanged(string switchName, bool isOn, bool isUp, int onCount)
    {
        SwitchStateChanged?.Invoke(switchName, isOn, isUp, onCount);
    }

    /// <summary>
    /// Reports steering pointer progress for synchronization to other clients.
    /// </summary>
    public static void NotifySteeringStateChanged(Vector2 anchoredPosition, bool isCompleted)
    {
        SteeringStateChanged?.Invoke(anchoredPosition, isCompleted);
    }

    /// <summary>
    /// Reports that a wire pair has been connected in the task scene.
    /// </summary>
    public static void NotifyWireConnected(string wireName)
    {
        WireConnected?.Invoke(wireName);
    }
}
