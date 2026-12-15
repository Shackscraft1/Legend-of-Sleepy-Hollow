using TMPro;
using System;
using Unity.Netcode;
using UnityEngine;

// Countdown timer for the PogoPark game
[RequireComponent(typeof(NetworkObject))]
public class SpringTimer : NetworkBehaviour
{
    [SerializeField, Min(0f)] float timeLeft = 60f;
    [SerializeField] bool endGameWhenTimeRunsOut;
    [SerializeField] bool countdownTimer;
    [SerializeField, Min(0f)] float countdownTime = 3f;
    [SerializeField] TMP_Text timerText;
    [SerializeField] bool _debugLogs;
    [SerializeField] SpringCourseLayout _courseLayout;
    [SerializeField] CourseSelection _courseSelection;
    enum CourseSelection { Random, Inversion, Straightaway }
    readonly NetworkVariable<bool> _straightaway = new();

    const byte Waiting = 0;
    const byte Countdown = 1;
    const byte Running = 2;
    const byte Finished = 3;
    const byte Stopped = 4;

    const byte CountdownStartCue = 0;
    const byte CountdownTickCue = 1;
    const byte CountdownGoCue = 2;

    readonly NetworkVariable<float> _remainingTime = new NetworkVariable<float>(
        0f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    readonly NetworkVariable<byte> _state = new NetworkVariable<byte>(
        Waiting,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    float _serverRemainingTime;
    float _elapsedTime;
    int _lastLoggedSecond = -1;
    int _lastDisplayedSecond = -1;
    int _lastPublishedSecond = -1;
    int _lastCountdownAudioSecond = -1;

    public float TimeLeft => Mathf.Max(0f, _remainingTime.Value);
    public float ElapsedTime => _elapsedTime;
    public bool IsRunning => _state.Value == Countdown || _state.Value == Running;
    public bool HasExpired => _state.Value == Finished;
    public bool GameplayStarted => _state.Value == Running;

    public event Action TimerExpired;

    void Awake()
    {
        UpdateTimerText();
    }

    public override void OnNetworkSpawn()
    {
        _remainingTime.OnValueChanged += HandleRemainingTimeChanged;
        _state.OnValueChanged += HandleStateChanged;

        if (IsServer)
        {
            _state.Value = Waiting;
            _straightaway.Value = _courseSelection == CourseSelection.Straightaway ||
                _courseSelection == CourseSelection.Random && UnityEngine.Random.value >= 0.5f;
        }
        _straightaway.OnValueChanged += ChangeCourse;
        ChangeCourse(false, _straightaway.Value);
        UpdateTimerText();
    }

    void ChangeCourse(bool previous, bool selected) => _courseLayout?.Select(selected);

    void StartRound()
    {
        _courseLayout?.LockSpawns();
        if (Time.timeScale == 0f)
            Time.timeScale = 1f;

        _elapsedTime = 0f;
        _lastLoggedSecond = -1;
        _lastPublishedSecond = -1;

        if (countdownTimer && countdownTime > 0f)
        {
            _serverRemainingTime = countdownTime;
            _state.Value = Countdown;
            _lastCountdownAudioSecond = Mathf.CeilToInt(_serverRemainingTime);
        }
        else
        {
            _serverRemainingTime = Mathf.Max(0f, timeLeft);
            _state.Value = Running;
        }

        _remainingTime.Value = _serverRemainingTime;
        CountdownAudioRpc(_state.Value == Countdown ? CountdownStartCue : CountdownGoCue);
        UpdateTimerText();
    }

    public override void OnNetworkDespawn()
    {
        _remainingTime.OnValueChanged -= HandleRemainingTimeChanged;
        _state.OnValueChanged -= HandleStateChanged;
        _straightaway.OnValueChanged -= ChangeCourse;
        RoundResults = null;

        if (IsServer && Time.timeScale == 0f)
            Time.timeScale = 1f;
    }

    void Update()
    {
        if (!IsSpawned || !IsServer)
            return;

        if (_state.Value == Waiting)
        {
            if (OverworldSessionHandoff.Local is { } handoff &&
                handoff.Manager == NetworkManager && !handoff.IsRoundReady) return;
            StartRound();
            return;
        }

        if (_state.Value != Countdown && _state.Value != Running)
            return;

        float deltaTime = Time.deltaTime;
        _serverRemainingTime =
            Mathf.Max(0f, _serverRemainingTime - deltaTime);

        if (_state.Value == Running)
            _elapsedTime += deltaTime;

        int remainingSeconds = Mathf.CeilToInt(_serverRemainingTime);

        if (_state.Value == Countdown &&
            remainingSeconds > 0 &&
            remainingSeconds < _lastCountdownAudioSecond)
        {
            _lastCountdownAudioSecond = remainingSeconds;
            CountdownAudioRpc(CountdownTickCue);
        }

        if (remainingSeconds != _lastLoggedSecond)
        {
            _lastLoggedSecond = remainingSeconds;

            if (_debugLogs)
            {
                Debug.Log(
                    _state.Value == Countdown
                        ? $"Game starts in: {remainingSeconds}"
                        : $"Time remaining: {remainingSeconds}",
                    this);
            }
        }

        if (_serverRemainingTime <= 0f)
        {
            if (_state.Value == Countdown)
            {
                _elapsedTime = 0f;
                _serverRemainingTime = Mathf.Max(0f, timeLeft);
                _lastLoggedSecond = -1;
                _lastPublishedSecond = -1;
                _lastCountdownAudioSecond = -1;
                _state.Value = Running;
                _remainingTime.Value = _serverRemainingTime;

                UpdateTimerText();
                CountdownAudioRpc(CountdownGoCue);
            }
            else
            {
                _remainingTime.Value = 0f;
                _state.Value = Finished;
                TimerExpired?.Invoke();

                if (endGameWhenTimeRunsOut)
                {
                    if (_debugLogs)
                        Debug.Log("Game Over!", this);

                    Time.timeScale = 0f;
                }
            }

            return;
        }

        if (remainingSeconds != _lastPublishedSecond)
        {
            _lastPublishedSecond = remainingSeconds;
            _remainingTime.Value = _serverRemainingTime;
            UpdateTimerText();
        }
    }

    public void StopTimer()
    {
        if (!IsServer || !IsSpawned)
            return;

        if (_state.Value == Finished)
            return;

        _state.Value = Stopped;
        UpdateTimerText();
    }

    void HandleRemainingTimeChanged(float previousValue, float newValue)
    {
        UpdateTimerText();
    }

    void HandleStateChanged(byte previousValue, byte newValue)
    {
        _lastDisplayedSecond = -1;
        UpdateTimerText();

        if (newValue == Finished && !IsServer)
        {
            TimerExpired?.Invoke();

            if (endGameWhenTimeRunsOut)
                Time.timeScale = 0f;
        }
    }

    void UpdateTimerText()
    {
        if (timerText == null)
            return;

        if (_state.Value == Waiting)
        {
            timerText.text = "Waiting for host";
            return;
        }

        int displayedSeconds =
            Mathf.CeilToInt(Mathf.Max(0f, _remainingTime.Value));

        if (displayedSeconds == _lastDisplayedSecond)
            return;

        _lastDisplayedSecond = displayedSeconds;

        timerText.text = _state.Value == Countdown
            ? $"Starting in\n{displayedSeconds}"
            : $"Time\n{displayedSeconds / 60}:{displayedSeconds % 60:00}";
    }

    internal RaceProgressTracker.PlayerProgress[] RoundResults { get; private set; }

    internal void PublishRoundResults(RaceProgressTracker.PlayerProgress[] results)
    {
        RoundResults = results;
        StopTimer();
        RoundResultsRpc(results);
    }

    [Rpc(SendTo.NotServer)]
    void RoundResultsRpc(RaceProgressTracker.PlayerProgress[] results) => RoundResults = results;

    public void PlayPlayerFinishedSound(Vector3 position)
    {
        if (IsServer && IsSpawned)
            PlayerFinishedAudioRpc(position);
    }

    public void PlayVictorySound()
    {
        if (IsServer && IsSpawned)
            VictoryAudioRpc();
    }

    public void PlayRaceIncompleteSound()
    {
        if (IsServer && IsSpawned)
            RaceIncompleteAudioRpc();
    }

    public void PlayNoPlayersFinishedSound()
    {
        if (IsServer && IsSpawned)
            NoPlayersFinishedAudioRpc();
    }

    [Rpc(SendTo.ClientsAndHost)]
    void CountdownAudioRpc(byte cue)
    {
        SpringAudioManager manager = SpringAudioManager.Instance;

        if (manager == null)
            return;

        switch (cue)
        {
            case CountdownStartCue:
                manager.PlayCountdownStart();
                break;

            case CountdownTickCue:
                manager.PlayCountdownTick();
                break;

            case CountdownGoCue:
                manager.PlayCountdownGo();
                break;
        }
    }

    [Rpc(SendTo.ClientsAndHost)]
    void PlayerFinishedAudioRpc(Vector3 position)
    {
        SpringAudioManager.Instance?.PlayPlayerFinished(position);
    }

    [Rpc(SendTo.ClientsAndHost)]
    void VictoryAudioRpc()
    {
        SpringAudioManager.Instance?.PlayVictory();
    }

    [Rpc(SendTo.ClientsAndHost)]
    void RaceIncompleteAudioRpc()
    {
        SpringAudioManager.Instance?.PlayRaceIncomplete();
    }

    [Rpc(SendTo.ClientsAndHost)]
    void NoPlayersFinishedAudioRpc()
    {
        SpringAudioManager.Instance?.PlayNoPlayersFinished();
    }

    public float UpdateTimer()
    {
        return timeLeft;
    }
}