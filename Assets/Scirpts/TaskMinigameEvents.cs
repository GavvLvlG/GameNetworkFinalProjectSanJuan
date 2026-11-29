using UnityEngine;

/// <summary>
/// Publishes completion notifications for task minigames.
/// </summary>
public static class TaskMinigameEvents
{
    /// <summary>
    /// Occurs when a task minigame is completed.
    /// </summary>
    public static event System.Action TaskCompleted;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetEvents()
    {
        TaskCompleted = null;
    }

    /// <summary>
    /// Notifies listeners that a task minigame has been completed.
    /// </summary>
    public static void NotifyCompleted()
    {
        TaskCompleted?.Invoke();
    }
}
