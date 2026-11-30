using UnityEngine;

public class SwitchCount : MonoBehaviour
{
    public static SwitchCount instance;

    public int switchCount;
    public GameObject wintext;

    private int onCount;
    private bool hasNotifiedCompletion;

    public int CurrentCount => onCount;

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }

        instance = this;

        if (wintext != null)
            wintext.SetActive(false);
    }
    private void OnEnable()
    {
        if (instance == null || instance == this)
            instance = this;
    }

    private void OnDisable()
    {
        if (instance == this)
            instance = null;
    }
    /// <summary>
    /// Applies a local switch delta and notifies listeners when the task becomes complete.
    /// </summary>
    public void SwitchChange(int points)
    {
        onCount = Mathf.Max(0, onCount + points);

        if (switchCount > 0 && onCount >= switchCount)
        {
            if (wintext != null)
                wintext.SetActive(true);

            if (!hasNotifiedCompletion)
            {
                hasNotifiedCompletion = true;
                TaskMinigameEvents.NotifyCompleted();
            }
        }
        else if (wintext != null)
        {
            wintext.SetActive(false);
        }
    }

    /// <summary>
    /// Resets the switch counter and restores completion feedback for a fresh task session.
    /// </summary>
    public void ResetTaskState(int count)
    {
        onCount = Mathf.Max(0, count);
        hasNotifiedCompletion = false;
        bool isComplete = switchCount > 0 && onCount >= switchCount;
        if (wintext != null)
            wintext.SetActive(isComplete);

        if (isComplete)
        {
            hasNotifiedCompletion = true;
            TaskMinigameEvents.NotifyCompleted();
        }
    }

    /// <summary>
    /// Applies a host-synchronized switch count without raising another completion event.
    /// </summary>
    public void SetNetworkCount(int count)
    {
        onCount = Mathf.Max(0, count);
        bool isComplete = switchCount > 0 && onCount >= switchCount;
        if (wintext != null)
            wintext.SetActive(isComplete);
        hasNotifiedCompletion |= isComplete;
    }
}
