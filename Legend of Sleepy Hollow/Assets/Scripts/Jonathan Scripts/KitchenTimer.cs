using System.Collections.Generic;
using System.Text;
using TMPro;
using Unity.Netcode;
using UnityEngine;
public class KitchenTimer : NetworkBehaviour
{
    [SerializeField] private float timer = 5f;
    [SerializeField] private float timerSwitch = 5f;
    private readonly NetworkVariable<int> countdownSeconds = new(6);
    private readonly NetworkVariable<int> roundSeconds = new();
    private readonly NetworkVariable<bool> roundActive = new();
    private readonly NetworkVariable<bool> roundEnded = new();
    [SerializeField] public TextMeshProUGUI textMeshProUGUI;
    private readonly Dictionary<int, int> scores = new();
    private float countdownRemaining;
    private float roundRemaining;
    private float returnRemaining;
    private bool returned;
    [SerializeField] public TextMeshProUGUI timeText;
    internal bool RoundActive => IsSpawned && roundActive.Value && !roundEnded.Value;
    [SerializeField] public TextMeshProUGUI countDown;
    [SerializeField] private ReturnToOverworld returnToOverworld;

    internal Flame_KF[] Flames { get; private set; }

    private void Awake() => Flames = FindObjectsByType<Flame_KF>(FindObjectsSortMode.None);

    public override void OnNetworkSpawn()
    {
        if (IsServer)
        {
            countdownRemaining = 6f;
            roundRemaining = timer;
            returnRemaining = timerSwitch;
            countdownSeconds.Value = 6;
            roundSeconds.Value = Mathf.CeilToInt(timer);
        }

        if (textMeshProUGUI != null)
        {
            textMeshProUGUI.gameObject.SetActive(false);
        }
        countdownSeconds.OnValueChanged += DisplayCountdown;
        roundSeconds.OnValueChanged += DisplayTime;
        roundActive.OnValueChanged += UpdateClockVisibility;
        roundEnded.OnValueChanged += UpdateClockVisibility;
        DisplayCountdown(0, countdownSeconds.Value);
        DisplayTime(0, roundSeconds.Value);
        UpdateClockVisibility(false, false);
    }

    public override void OnNetworkDespawn()
    {
        countdownSeconds.OnValueChanged -= DisplayCountdown;
        roundSeconds.OnValueChanged -= DisplayTime;
        roundActive.OnValueChanged -= UpdateClockVisibility;
        roundEnded.OnValueChanged -= UpdateClockVisibility;
        scores.Clear();
    }

    private void Update()
    {
        if (!IsSpawned || !IsServer)
            return;

        if (roundEnded.Value)
        {
            if (!returned && (returnRemaining -= Time.unscaledDeltaTime) <= 0f)
            {
                returned = true;
                if (returnToOverworld != null)
                    returnToOverworld.ReturnToOverworldScene();
                else
                    PlayerRoster.ReturnToOverworld();
            }
            return;
        }

        if (!roundActive.Value)
        {
            if (!ReadyToStart())
                return;

            countdownRemaining = Mathf.Max(0f, countdownRemaining - Time.deltaTime);
            countdownSeconds.Value = Mathf.CeilToInt(countdownRemaining);
            if (countdownRemaining <= 0f)
            {
                foreach (ulong clientId in NetworkManager.ConnectedClientsIds)
                {
                    var player = PlayerRoster.Local?.FindByClientId(clientId);
                    if (player.HasValue)
                        RegisterPlayer(player.Value.PlayerId);
                }
                roundActive.Value = true;
                PublishScores();
            }
            return;
        }

        roundRemaining = Mathf.Max(0f, roundRemaining - Time.deltaTime);
        roundSeconds.Value = Mathf.CeilToInt(roundRemaining);
        if (roundRemaining <= 0f)
            FinishRound();
    }

    private bool ReadyToStart()
    {
        var handoff = OverworldSessionHandoff.Local;
        if (handoff != null && handoff.Manager == NetworkManager)
            return handoff.IsRoundReady;
#if UNITY_WEBGL && !UNITY_EDITOR
        return NetworkManager.ConnectedClientsIds.Count >= 1;
#else
        return NetworkManager.ConnectedClientsIds.Count >= 2;
#endif
    }

    internal void RegisterPlayer(int playerId)
    {
        if (IsSpawned && IsServer && !roundEnded.Value)
            scores.TryAdd(playerId, 0);
    }

    internal bool TryExtinguish(ulong clientId, Flame_KF flame)
    {
        if (!IsServer || !RoundActive)
            return false;

        var player = PlayerRoster.Local?.FindByClientId(clientId);
        if (!player.HasValue || !flame.TryExtinguish())
            return false;

        int playerId = player.Value.PlayerId;
        scores.TryGetValue(playerId, out int score);
        scores[playerId] = score + 1;
        PublishScores();
        return true;
    }

    private void PublishScores()
    {
        int best = 0;
        foreach (int count in scores.Values) best = Mathf.Max(best, count);
        foreach (var player in scores)
            PlayerRoster.Local.ReportRound(player.Key, PlayerRoster.ProgressPoints(player.Value, best),
                PlayerRoster.RoundStat.Fires, player.Value);
    }

    private void FinishRound()
    {
        if (roundEnded.Value)
            return;

        roundEnded.Value = true;
        roundActive.Value = false;
        var ranked = new List<KeyValuePair<int, int>>(scores);
        ranked.Sort((left, right) => left.Value == right.Value
            ? left.Key.CompareTo(right.Key) : right.Value.CompareTo(left.Value));

        int best = ranked.Count > 0 ? ranked[0].Value : 0;
        var result = new StringBuilder("Results");
        int place = 1;
        for (int i = 0; i < ranked.Count; i++)
        {
            var player = ranked[i];
            if (i > 0 && player.Value != ranked[i - 1].Value) place = i + 1;
            int points = PlayerRoster.ProgressPoints(player.Value, best);
            PlayerRoster.Local.ReportRound(player.Key, points, PlayerRoster.RoundStat.Fires, player.Value, final: true);

            var entry = PlayerRoster.Local?.FindByPlayerId(player.Key);
            string username = entry?.Username ?? $"Player {player.Key}";
            result.Append($"\n{place}. {username}: {player.Value} fires (+{points} pts)");
        }
        ShowResultsRpc(result.ToString());
    }

    private void DisplayCountdown(int previous, int seconds)
    {
        if (countDown != null)
            countDown.SetText("{0}", seconds);
    }

    private void DisplayTime(int previous, int seconds)
    {
        if (timeText != null)
            timeText.text = $"{seconds / 60:00}:{seconds % 60:00}";
    }

    private void UpdateClockVisibility(bool previous, bool current)
    {
        if (countDown != null)
            countDown.gameObject.SetActive(!roundActive.Value && !roundEnded.Value);
        if (timeText != null)
            timeText.gameObject.SetActive(!roundEnded.Value);
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void ShowResultsRpc(string result)
    {
        if (textMeshProUGUI == null)
            return;

        textMeshProUGUI.text = result;
        textMeshProUGUI.gameObject.SetActive(true);
    }
}
