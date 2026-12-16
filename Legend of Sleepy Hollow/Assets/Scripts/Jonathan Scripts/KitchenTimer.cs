using System.Collections.Generic;
using System.Text;
using TMPro;
using Unity.Netcode;
using UnityEngine;
public class KitchenTimer : NetworkBehaviour
{
    [SerializeField] private float timer = 5f;
    [SerializeField] private float timerSwitch = 5f;
    [SerializeField, Min(1)] private int scoreCap = 20;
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
        scores[playerId] = ++score;
        if (score >= scoreCap)
            FinishRound();
        return true;
    }

    private void FinishRound()
    {
        if (roundEnded.Value)
            return;

        roundEnded.Value = true;
        roundActive.Value = false;
        var ranked = new List<KeyValuePair<int, int>>(scores);
        ranked.Sort((left, right) => right.Value.CompareTo(left.Value));

        // As before, the server draws randomly for ties; now each tied group gets unique places.
        bool usedTieBreaker = false;
        for (int start = 0; start < ranked.Count;)
        {
            int end = start + 1;
            while (end < ranked.Count && ranked[end].Value == ranked[start].Value)
                end++;

            for (int i = end - 1; i > start; i--)
            {
                int draw = Random.Range(start, i + 1);
                (ranked[i], ranked[draw]) = (ranked[draw], ranked[i]);
                usedTieBreaker = true;
            }
            start = end;
        }

        var result = new StringBuilder(usedTieBreaker ? "Results (ties drawn by lot)" : "Results");
        for (int place = 0; place < ranked.Count && place < 4; place++)
        {
            var player = ranked[place];
            int points = 100 - 25 * place;
            PlayerRoster.AddPoints(player.Key, points);

            var entry = PlayerRoster.Local?.FindByPlayerId(player.Key);
            string username = entry?.Username ?? $"Player {player.Key}";
            result.Append($"\n{place + 1}. {username}: {player.Value} fires (+{points} pts)");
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
