using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(CanvasGroup))]
public class ScoreboardUI : MonoBehaviour
{
    [Serializable]
    class ScoreboardSlot
    {
        public RectTransform slot;
        public TMP_Text playerText;
        public TMP_Text timeAndPointsText;
        public Image background;
    }

    [Header("References")]
    [SerializeField] RaceProgressTracker _raceProgressTracker;
    [SerializeField] RectTransform _slotContainer;
    [SerializeField] RectTransform _scoreboardFrame;
    
    [Header("Sizing")]
    [SerializeField, Min(1)] int _startingSlotCapacity = 4;
    [SerializeField, Min(1f)] float _rowSpacing = 20f;

    const int MinimumVisibleSlots = 3;
    const float RefreshIntervalSeconds = 0.2f;
    float _nextRefreshTime;
    float _panelChromeHeight;
    CanvasGroup _canvasGroup;
    readonly List<ScoreboardSlot> _slots = new();
    readonly Color[] _placeColors = new Color[4];

    void Awake()
    {
        _canvasGroup = GetComponent<CanvasGroup>();

        if (_raceProgressTracker == null)
            _raceProgressTracker = FindFirstObjectByType<RaceProgressTracker>();

        if (_slotContainer == null)
        {
            Transform background = transform.Find("Background");
            _slotContainer = background as RectTransform;
        }

        if (_slotContainer == null)
        {
            Debug.LogError("ScoreboardUI needs its Background RectTransform assigned as Slot Container.", this);
            enabled = false;
            return;
        }

        if (_scoreboardFrame == null)
            _scoreboardFrame = _slotContainer.Find("Frame") as RectTransform;

        if (_scoreboardFrame != null)
            StretchFrameToBackground();

        LoadPlaceColors();
        FindSlots();

        _panelChromeHeight = Mathf.Max(0f, _slotContainer.rect.height - (_rowSpacing * _startingSlotCapacity));

        SetVisible(false);
    }

    void Update()
    {
        if (_raceProgressTracker == null || Time.unscaledTime < _nextRefreshTime)
            return;

        if (!_raceProgressTracker.RaceFinished)
        {
            _nextRefreshTime = Time.unscaledTime + RefreshIntervalSeconds;
            return;
        }

        // Final standings are immutable for this scene.
        enabled = false;
        IReadOnlyList<RaceProgressTracker.PlayerProgress> players = _raceProgressTracker.FinalPlayers;
        if (players.Count == 0) return;
        SetVisible(true);

        int visibleCount = Mathf.Max(MinimumVisibleSlots, players.Count);
        EnsureSlotCount(visibleCount);
        visibleCount = Mathf.Min(visibleCount, _slots.Count);

        if (visibleCount == 0)
            return;

        for (int i = 0; i < _slots.Count; i++)
        {
            ScoreboardSlot slot = _slots[i];
            bool showSlot = i < visibleCount;

            if (slot.slot != null)
                slot.slot.gameObject.SetActive(showSlot);

            if (!showSlot)
                continue;

            slot.slot.anchoredPosition = GetSlotPosition(i);

            if (i < players.Count)
            {
                RaceProgressTracker.PlayerProgress player = players[i];

                if (slot.playerText != null)
                {
                    slot.playerText.text = $"{i + 1}{GetPlaceSuffix(i + 1)} Place: {player.PlayerName}";
                }

                if (slot.timeAndPointsText != null)
                {
                    slot.timeAndPointsText.text = player.HasFinished ? $"{player.FinishTime:F3}s ({player.Points} points)" : $"{Mathf.RoundToInt(player.Progress)}% ({player.Points} points)";
                }
            }
            else
            {
                if (slot.playerText != null)
                {
                    slot.playerText.text =
                        $"{i + 1}{GetPlaceSuffix(i + 1)} Place: No Player";
                }

                if (slot.timeAndPointsText != null)
                    slot.timeAndPointsText.text = string.Empty;
            }

            if (slot.background != null)
                slot.background.color = GetPlaceColor(i);
        }

        float desiredHeight = _panelChromeHeight + (_rowSpacing * visibleCount);
        _slotContainer.SetSizeWithCurrentAnchors(
            RectTransform.Axis.Vertical,
            desiredHeight);
    }

    void StretchFrameToBackground()
    {
        if (_scoreboardFrame.parent != _slotContainer)
            _scoreboardFrame.SetParent(_slotContainer, false);

        _scoreboardFrame.anchorMin = Vector2.zero;
        _scoreboardFrame.anchorMax = Vector2.one;
        _scoreboardFrame.pivot = new Vector2(0.5f, 0.5f);
        _scoreboardFrame.offsetMin = Vector2.zero;
        _scoreboardFrame.offsetMax = Vector2.zero;
        _scoreboardFrame.anchoredPosition = Vector2.zero;
        _scoreboardFrame.localScale = Vector3.one;
        _scoreboardFrame.localRotation = Quaternion.identity;
        _scoreboardFrame.SetAsFirstSibling();
    }

    void FindSlots()
    {
        for (int i = 0; i < _slotContainer.childCount; i++)
        {
            if (_slotContainer.GetChild(i) is not RectTransform slotTransform)
                continue;

            TMP_Text playerText = null;
            TMP_Text timeAndPointsText = null;
            TMP_Text[] texts = slotTransform.GetComponentsInChildren<TMP_Text>(true);

            foreach (TMP_Text text in texts)
            {
                string name = text.name.ToLowerInvariant();
                if (name.Contains("time") || name.Contains("score") || name.Contains("progress"))
                    timeAndPointsText = text;
                else if (name.Contains("player") || name.Contains("name"))
                    playerText = text;
                else if (playerText == null)
                    playerText = text;
                else if (timeAndPointsText == null)
                    timeAndPointsText = text;
            }

            if (playerText == null)
                continue;

            _slots.Add(new ScoreboardSlot
            {
                slot = slotTransform,
                playerText = playerText,
                timeAndPointsText = timeAndPointsText,
                background = slotTransform.GetComponent<Image>()
            });

            slotTransform.gameObject.SetActive(false);
        }

        if (_slots.Count == 0)
            Debug.LogError("ScoreboardUI could not find any slot rows under Background.", this);
    }

    void EnsureSlotCount(int count)
    {
        if (_slots.Count == 0)
            return;

        RectTransform template = _slots[0].slot;

        while (_slots.Count < count)
        {
            RectTransform slotTransform = Instantiate(template, _slotContainer, false);
            slotTransform.name = $"Scoreboard Slot {_slots.Count + 1}";

            TMP_Text playerText = null;
            TMP_Text timeAndPointsText = null;
            foreach (TMP_Text text in slotTransform.GetComponentsInChildren<TMP_Text>(true))
            {
                string name = text.name.ToLowerInvariant();
                if (name.Contains("time") || name.Contains("score") || name.Contains("progress"))
                    timeAndPointsText = text;
                else if (name.Contains("player") || name.Contains("name"))
                    playerText = text;
                else if (playerText == null)
                    playerText = text;
                else if (timeAndPointsText == null)
                    timeAndPointsText = text;
            }

            if (playerText == null)
            {
                Debug.LogError("The scoreboard slot template needs a player name TextMeshPro child.", slotTransform);
                Destroy(slotTransform.gameObject);
                return;
            }

            _slots.Add(new ScoreboardSlot
            {
                slot = slotTransform,
                playerText = playerText,
                timeAndPointsText = timeAndPointsText,
                background = slotTransform.GetComponent<Image>()
            });

            slotTransform.gameObject.SetActive(false);
        }
    }

    Vector2 GetSlotPosition(int index)
    {
        Vector2 firstRowPosition = _slots[0].slot.anchoredPosition;
        return firstRowPosition + Vector2.down * (_rowSpacing * index);
    }

    void LoadPlaceColors()
    {
        _placeColors[0] = ParseColor("#FFEB04");
        _placeColors[1] = ParseColor("#FF8C00");
        _placeColors[2] = ParseColor("#B0E0E6");
        _placeColors[3] = ParseColor("#B2B2B2");
    }

    static Color ParseColor(string htmlColor)
    {
        ColorUtility.TryParseHtmlString(htmlColor, out Color color);
        return color;
    }

    Color GetPlaceColor(int index)
    {
        return _placeColors[Mathf.Min(index, _placeColors.Length - 1)];
    }

    void SetVisible(bool visible)
    {
        if (_canvasGroup == null)
            return;

        _canvasGroup.alpha = visible ? 1f : 0f;
        _canvasGroup.interactable = visible;
        _canvasGroup.blocksRaycasts = visible;
    }

    static string GetPlaceSuffix(int place)
    {
        int lastTwoDigits = place % 100;
        if (lastTwoDigits >= 11 && lastTwoDigits <= 13)
            return "th";

        return (place % 10) switch
        {
            1 => "st",
            2 => "nd",
            3 => "rd",
            _ => "th"
        };
    }
}
