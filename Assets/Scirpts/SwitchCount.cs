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


    public void SetNetworkCount(int count)
    {
        onCount = Mathf.Max(0, count);
        bool isComplete = switchCount > 0 && onCount >= switchCount;
        if (wintext != null)
            wintext.SetActive(isComplete);
        hasNotifiedCompletion |= isComplete;
    }
}
