using UnityEngine;

public class SwitchCount : MonoBehaviour
{
    public static SwitchCount instance;

    public int switchCount;
    public GameObject wintext;

    private int onCount;
    private bool hasNotifiedCompletion;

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
}