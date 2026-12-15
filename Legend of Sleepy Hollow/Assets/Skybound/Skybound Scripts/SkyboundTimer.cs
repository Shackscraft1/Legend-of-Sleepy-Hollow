using TMPro;
using Unity.Netcode;
using UnityEngine;

public class SkyboundTimer : NetworkBehaviour
{
    [SerializeField] private TextMeshProUGUI timerText;
    [SerializeField] private TextMeshProUGUI countdownText;
    [SerializeField] private float countdownSeconds = 10f;

    private readonly NetworkVariable<int> raceTime = new();
    private readonly NetworkVariable<int> countdown = new();

    internal float CountdownSeconds => countdownSeconds;

    public override void OnNetworkSpawn()
    {
        raceTime.OnValueChanged += UpdateTimerText;
        countdown.OnValueChanged += UpdateCountdownText;
        UpdateTimerText(0, raceTime.Value);
        UpdateCountdownText(0, countdown.Value);
    }

    public override void OnNetworkDespawn()
    {
        raceTime.OnValueChanged -= UpdateTimerText;
        countdown.OnValueChanged -= UpdateCountdownText;
        UpdateCountdownText(countdown.Value, 0);
    }

    internal void ShowRaceTime(int seconds)
    {
        if (raceTime.Value != seconds) raceTime.Value = seconds;
    }

    internal void ShowCountdown(int seconds)
    {
        if (countdown.Value != seconds) countdown.Value = seconds;
    }

    private void UpdateTimerText(int previous, int seconds)
    {
        if (timerText != null) timerText.SetText("{0:0}:{1:00}", seconds / 60, seconds % 60);
    }

    private void UpdateCountdownText(int previous, int seconds)
    {
        if (countdownText == null) return;
        if ((previous > 0) != (seconds > 0) || countdownText.gameObject.activeSelf != (seconds > 0))
            countdownText.gameObject.SetActive(seconds > 0);
        if (seconds > 0) countdownText.SetText("{0}", seconds);
    }
}