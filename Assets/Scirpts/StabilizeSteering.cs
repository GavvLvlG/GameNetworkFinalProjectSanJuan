using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public class StabilizeSteering : MonoBehaviour, IDragHandler, IEndDragHandler
{
    [Header("UI References")]
    public RectTransform crosshair;
    public Image crosshairImage;
    public GameObject completionPrompt;

    [Header("Settings")]
    [Min(0f)]
    public float snapDistance = 20f;
    public Color lockedColor = Color.green;

    private Canvas parentCanvas;
    private RectTransform steeringTarget;
    private Vector2 initialAnchoredPosition;
    private Color initialCrosshairColor;
    private bool isCompleted;

    private void Awake()
    {
        if (crosshair == null)
        {
            Debug.LogError($"{nameof(StabilizeSteering)} requires a crosshair RectTransform.", this);
            enabled = false;
            return;
        }

        Transform targetTransform = crosshair.parent != null ? crosshair.parent.Find("Steering Target") : null;
        if (targetTransform == null && crosshair.parent != null)
            targetTransform = crosshair.parent.Find("SterringTAsk");

        steeringTarget = targetTransform as RectTransform;
        if (steeringTarget == null)
        {
            Debug.LogError($"{nameof(StabilizeSteering)} could not find the steering target RectTransform.", this);
            enabled = false;
            return;
        }

        parentCanvas = crosshair.GetComponentInParent<Canvas>();
        initialAnchoredPosition = crosshair.anchoredPosition;
        initialCrosshairColor = crosshairImage != null ? crosshairImage.color : Color.white;
    }

    private void Start()
    {
        if (completionPrompt != null)
            completionPrompt.SetActive(false);
    }

    /// <summary>
    /// Restores the steering minigame to its authored crosshair position and visual state.
    /// </summary>
    public void ResetTaskState()
    {
        isCompleted = false;
        if (crosshair != null)
            crosshair.anchoredPosition = initialAnchoredPosition;
        if (crosshairImage != null)
            crosshairImage.color = initialCrosshairColor;
        if (completionPrompt != null)
            completionPrompt.SetActive(false);
    }

    /// <summary>
    /// Moves the crosshair in response to a pointer drag.
    /// </summary>
    public void OnDrag(PointerEventData eventData)
    {
        if (isCompleted)
            return;

        float scaleFactor = parentCanvas != null ? Mathf.Max(parentCanvas.scaleFactor, 0.0001f) : 1f;
        crosshair.anchoredPosition += eventData.delta / scaleFactor;
        CheckTargetAlignment();
        if (!isCompleted)
            TaskMinigameEvents.NotifySteeringStateChanged(crosshair.anchoredPosition, false);
    }

    /// <summary>
    /// Checks whether the final dragged position completes the steering task.
    /// </summary>
    public void OnEndDrag(PointerEventData eventData)
    {
        if (!isCompleted)
            CheckTargetAlignment();
    }

    private void CheckTargetAlignment()
    {
        float distanceToTarget = Vector2.Distance(crosshair.position, steeringTarget.position);
        if (distanceToTarget <= snapDistance)
            CompleteTask();
    }

    private void CompleteTask()
    {
        if (isCompleted)
            return;

        isCompleted = true;
        TaskMinigameEvents.NotifyCompleted();
        crosshair.position = steeringTarget.position;

        if (crosshairImage != null)
            crosshairImage.color = lockedColor;

        if (completionPrompt != null)
            completionPrompt.SetActive(true);

        TaskMinigameEvents.NotifySteeringStateChanged(crosshair.anchoredPosition, true);
        Debug.Log("Steering Stabilized! Task Complete.", this);
    }

    /// <summary>
    /// Applies synchronized steering progress without triggering local completion events.
    /// </summary>
    public static void ApplyNetworkState(Vector2 anchoredPosition, bool completed)
    {
        StabilizeSteering[] steeringTasks = FindObjectsByType<StabilizeSteering>(FindObjectsSortMode.None);
        foreach (StabilizeSteering steeringTask in steeringTasks)
        {
            if (steeringTask == null || steeringTask.crosshair == null)
                continue;

            steeringTask.crosshair.anchoredPosition = anchoredPosition;
            if (!completed)
                continue;

            steeringTask.isCompleted = true;
            if (steeringTask.crosshairImage != null)
                steeringTask.crosshairImage.color = steeringTask.lockedColor;
            if (steeringTask.completionPrompt != null)
                steeringTask.completionPrompt.SetActive(true);
        }
    }
}
