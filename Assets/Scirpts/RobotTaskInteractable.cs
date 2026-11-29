using UnityEngine;

/// <summary>
/// Provides the scene destination and display name for a robot task interaction.
/// </summary>
public sealed class RobotTaskInteractable : MonoBehaviour
{
    [SerializeField] private string _taskScenePath;
    [SerializeField] private string _taskDisplayName;

    /// <summary>
    /// Gets the scene path to load for this task.
    /// </summary>
    public string TaskScenePath => _taskScenePath;

    /// <summary>
    /// Gets the display name for this task.
    /// </summary>
    public string TaskDisplayName => _taskDisplayName;
}
