using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TextCore;
using UnityEngine.UI;

internal sealed class CabinVoteHud : MonoBehaviour
{
    static CabinVoteHud _current;

    Button _button;
    Image _panel;
    Image _promptHitArea;
    TMP_Text _label;
    bool _promptUsesKerning;
    GameObject _check;
    GameObject _countdownOverlay;
    Image _countdownPanel;
    TMP_Text _countdownLabel;
    int _seconds;
    bool _going;
    CabinMinigame _cabin;
    GameObject _resultOverlay;
    Image _resultPanel;
    TMP_Text _resultLabel;
    TMP_Text _resultHint;
    Button _restartButton;
    TMP_Text _restartLabel;
    Button _exitButton;
    TMP_Text _exitLabel;
    bool _resultDirty;
    bool _exiting;

    internal static void EnsureFor(Scene scene)
    {
        if (_current != null && _current.gameObject.scene == scene) return;
        var root = new GameObject("Cabin Vote HUD", typeof(RectTransform), typeof(Canvas),
            typeof(CanvasScaler), typeof(GraphicRaycaster));
        SceneManager.MoveGameObjectToScene(root, scene);
        _current = root.AddComponent<CabinVoteHud>();
    }

    void Awake()
    {
        ConfigureCanvas(gameObject, 20);

        var panel = new GameObject("Prompt", typeof(RectTransform), typeof(Image), typeof(Button));
        var rect = (RectTransform)panel.transform;
        rect.SetParent(transform, false);
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0f);
        rect.pivot = new Vector2(0.5f, 0f);
        rect.anchoredPosition = new Vector2(0f, 64f);
        rect.sizeDelta = new Vector2(480f, 88f);
        _panel = panel.GetComponent<Image>();
        _panel.type = Image.Type.Sliced;
        _button = panel.GetComponent<Button>();
        _button.targetGraphic = _panel;
        _button.onClick.AddListener(() => PlayerRoster.Local?.VoteForCabin(_cabin));

        _label = CreateLabel(rect, 27f);
        _promptUsesKerning = _label.fontFeatures.Contains(OTL_FeatureTag.kern);
        _check = new GameObject("Vote ready check", typeof(RectTransform));
        var checkRect = (RectTransform)_check.transform;
        checkRect.SetParent(rect, false);
        checkRect.anchoredPosition = new Vector2(-80f, -5f);
        AddCheckStroke(checkRect, 12f, 135f);
        AddCheckStroke(checkRect, 22f, 45f);
        _check.SetActive(false);
        panel.SetActive(false);

        // Separate topmost canvas with no GraphicRaycaster (even the panel passes input through).
        _countdownOverlay = new GameObject("Cabin Vote Countdown", typeof(RectTransform), typeof(Canvas),
            typeof(CanvasScaler));
        SceneManager.MoveGameObjectToScene(_countdownOverlay, gameObject.scene);
        ConfigureCanvas(_countdownOverlay, short.MaxValue);
        _countdownPanel = new GameObject("Countdown Panel", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        RectTransform countdownRect = _countdownPanel.rectTransform;
        countdownRect.SetParent(_countdownOverlay.transform, false);
        countdownRect.anchorMin = countdownRect.anchorMax = new Vector2(0.5f, 0.5f);
        countdownRect.sizeDelta = new Vector2(390f, 168f);
        _countdownPanel.type = Image.Type.Sliced;
        _countdownPanel.raycastTarget = false;
        _countdownLabel = CreateLabel(countdownRect, 82f);
        _countdownOverlay.SetActive(false);

        CreateResultOverlay();
    }

    void CreateResultOverlay()
    {
        _resultOverlay = new GameObject("Match Results", typeof(RectTransform), typeof(Canvas),
            typeof(CanvasScaler), typeof(GraphicRaycaster));
        SceneManager.MoveGameObjectToScene(_resultOverlay, gameObject.scene);
        ConfigureCanvas(_resultOverlay, short.MaxValue);

        var backdrop = new GameObject("Modal Backdrop", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        RectTransform backdropRect = backdrop.rectTransform;
        backdropRect.SetParent(_resultOverlay.transform, false);
        backdropRect.anchorMin = Vector2.zero;
        backdropRect.anchorMax = Vector2.one;
        backdropRect.offsetMin = backdropRect.offsetMax = Vector2.zero;
        backdrop.color = new Color(0f, 0f, 0f, 0.78f);

        _resultPanel = new GameObject("Result Panel", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        RectTransform panel = _resultPanel.rectTransform;
        panel.SetParent(backdropRect, false);
        PlaceCentered(panel, new Vector2(640f, 352f), Vector2.zero);
        _resultPanel.type = Image.Type.Sliced;
        _resultPanel.raycastTarget = false;

        _resultLabel = CreateLabel(panel, 54f);
        PlaceCentered(_resultLabel.rectTransform, new Vector2(576f, 156f), new Vector2(0f, 57f));
        _resultHint = CreateLabel(panel, 25f);
        PlaceCentered(_resultHint.rectTransform, new Vector2(576f, 46f), new Vector2(0f, -48f));
        _restartButton = CreateResultButton(panel, "Restart", -118f, Restart, out _restartLabel);
        _exitButton = CreateResultButton(panel, "Exit", 118f, Exit, out _exitLabel);
        _resultOverlay.SetActive(false);
    }

    static void PlaceCentered(RectTransform rect, Vector2 size, Vector2 position)
    {
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = size;
        rect.anchoredPosition = position;
    }

    static Button CreateResultButton(RectTransform parent, string text, float x, UnityAction action, out TMP_Text label)
    {
        var root = new GameObject(text, typeof(RectTransform), typeof(Image), typeof(Button));
        RectTransform rect = (RectTransform)root.transform;
        rect.SetParent(parent, false);
        PlaceCentered(rect, new Vector2(216f, 60f), new Vector2(x, -110f));
        Image image = root.GetComponent<Image>();
        image.type = Image.Type.Sliced;
        Button button = root.GetComponent<Button>();
        button.targetGraphic = image;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.onClick.AddListener(action);
        label = CreateLabel(rect, 30f);
        label.text = text;
        return button;
    }

    static void ConfigureCanvas(GameObject root, int sortingOrder)
    {
        Canvas canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = sortingOrder;

        CanvasScaler scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 0.5f;
    }

    static TMP_Text CreateLabel(RectTransform parent, float fontSize)
    {
        var label = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TMP_Text>();
        RectTransform rect = label.rectTransform;
        rect.SetParent(parent, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(16f, 4f);
        rect.offsetMax = new Vector2(-16f, -4f);
        label.alignment = TextAlignmentOptions.Center;
        label.fontSize = fontSize;
        label.fontStyle = FontStyles.Bold;
        label.raycastTarget = false;
        return label;
    }

    static void AddCheckStroke(RectTransform parent, float width, float angle)
    {
        var stroke = new GameObject("Stroke", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        stroke.color = new Color32(111, 240, 124, 255);
        stroke.raycastTarget = false;
        RectTransform rect = stroke.rectTransform;
        rect.SetParent(parent, false);
        rect.pivot = new Vector2(0f, 0.5f);
        rect.sizeDelta = new Vector2(width, 4f);
        rect.localEulerAngles = new Vector3(0f, 0f, angle);
    }

    void OnEnable()
    {
        PlayerRoster.PlayerRosterUpdated += HandleRosterUpdated;
        OverworldRealm.Changed += RefreshTheme;
        OverworldSessionHandoff.TravelCommitted += HandleTravelCommitted;
    }

    void OnDisable()
    {
        PlayerRoster.PlayerRosterUpdated -= HandleRosterUpdated;
        OverworldRealm.Changed -= RefreshTheme;
        OverworldSessionHandoff.TravelCommitted -= HandleTravelCommitted;
        OverworldRealm.Local?.StopCountdownTick();
    }

    void OnDestroy()
    {
        Destroy(_countdownOverlay);
        Destroy(_resultOverlay);
    }

    void Start()
    {
        OverworldRealm realm = OverworldRealm.Local;
        _promptHitArea = OverworldSpringButton.Attach(_button, realm);
        OverworldSpringButton.Attach(_restartButton, realm);
        OverworldSpringButton.Attach(_exitButton, realm);
        RefreshTheme(OverworldRealm.LocalTeam);
    }

    void RefreshTheme(GameTeam team)
    {
        OverworldRealm realm = OverworldRealm.Local;
        if (realm == null) return;
        OverworldRealm.Theme theme = realm.ThemeFor(team);
        _panel.sprite = theme.button;
        _panel.color = theme.buttonColor;
        _countdownPanel.sprite = theme.panel;
        _countdownPanel.color = theme.panelColor;
        _label.font = _countdownLabel.font = realm.UiFont;
        _label.color = _countdownLabel.color = theme.text;
        _resultPanel.sprite = theme.panel;
        _resultPanel.color = theme.panelColor;
        _restartButton.image.sprite = _exitButton.image.sprite = theme.button;
        _restartButton.image.color = _exitButton.image.color = theme.buttonColor;
        _resultLabel.font = _resultHint.font = _restartLabel.font = _exitLabel.font = realm.UiFont;
        _resultLabel.color = _resultHint.color = _restartLabel.color = _exitLabel.color = theme.text;
    }

    void HandleRosterUpdated(object sender, PlayerRoster.PlayerRosterUpdatedArgs args) => _resultDirty = true;

    void UpdateResult(PlayerRoster roster, bool complete)
    {
        if (_resultOverlay.activeSelf != complete)
        {
            if (complete && EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            _resultOverlay.SetActive(complete);
            _resultDirty = true;
        }
        if (!complete) return;

        bool host = roster.IsServer;
        if (_restartButton.gameObject.activeSelf != host || _resultDirty)
        {
            _restartButton.gameObject.SetActive(host);
            _exitButton.image.rectTransform.anchoredPosition = new Vector2(host ? 118f : 0f, -110f);
#if UNITY_WEBGL && !UNITY_EDITOR
            _resultHint.text = "Restart or exit to the opening screen?";
#else
            _resultHint.text = host ? "Restart the match or exit the application?" : "Exit the application when you're ready.";
#endif
        }
        if (!_resultDirty) return;

        _resultDirty = false;
        roster.GetTeamTotals(out long mortal, out long ghost);
        string outcome = mortal == ghost ? "It's a tie!" : mortal > ghost ? "Mortals win!" : "Ghosts win!";
        _resultLabel.text = $"<size=27>MATCH COMPLETE</size>\n{outcome}\n<size=31>Mortals: {mortal}   |   Ghosts: {ghost}</size>";
    }

    static void Restart()
    {
        PlayerRoster roster = PlayerRoster.Local;
        if (roster != null && roster.IsServer) roster.RestartCompletedMatch();
    }

    void Exit()
    {
        if (_exiting || PlayerRoster.Local?.IsMatchComplete != true) return;
        _exiting = true;
        _restartButton.interactable = _exitButton.interactable = false;
        _resultHint.text = "Leaving the session...";
        // A Relay host publishes a handoff before stopping; a guest only stops its own connection.
        OverworldSessionHandoff handoff = OverworldSessionHandoff.Local;
        if (handoff != null) handoff.Disconnect();
        else SessionManager.Local?.Disconnect();
    }

    void UpdateCountdown(int seconds)
    {
        if (_going || seconds == _seconds) return;
        _seconds = seconds;
        _countdownOverlay.SetActive(seconds > 0);
        OverworldRealm realm = OverworldRealm.Local;
        if (seconds > 0)
        {
            _countdownLabel.SetText("<size=30>Minigame starts in</size>\n{0}", seconds);
            realm.PlayCountdownTick();
        }
        else realm.StopCountdownTick();
    }

    void HandleTravelCommitted(string _)
    {
        _going = true;
        _countdownLabel.SetText("GO!");
        _countdownOverlay.SetActive(true);
        OverworldRealm.Local.PlayGo();
    }

    void LateUpdate()
    {
        if (_exiting)
        {
            NetworkManager manager = NetworkManager.Singleton;
            if (manager != null && (manager.IsListening || manager.ShutdownInProgress)) return;
#if UNITY_WEBGL && !UNITY_EDITOR
            // Quit stops the WebGL loop without closing its tab. The disconnected
            // overworld is already the opening screen; release the modal instead.
            _exiting = false;
            _restartButton.interactable = _exitButton.interactable = true;
            _resultOverlay.SetActive(false);
#elif UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
            return;
        }

        PlayerRoster roster = PlayerRoster.Local;
        bool complete = roster?.IsMatchComplete == true;
        UpdateResult(roster, complete);

        UpdateCountdown(!complete && roster != null ? roster.CabinCountdownSeconds : 0);

        bool ready = false;
        CabinMinigame cabin = !complete && roster != null ? roster.LocalVotingCabin(out ready) : null;
        if (cabin == _cabin && ready == _check.activeSelf) return;

        _cabin = cabin;
        if (ready != _check.activeSelf)
        {
            // Keep the original prompt kerning outside the ready state.
            if (_promptUsesKerning)
            {
                if (ready) _label.fontFeatures.Remove(OTL_FeatureTag.kern);
                else _label.fontFeatures.Add(OTL_FeatureTag.kern);
            }
            _label.characterSpacing = ready ? 4f : 0f;
            _check.SetActive(ready);
        }
        _button.enabled = _promptHitArea.raycastTarget = cabin != null;
        _label.margin = ready ? new Vector4(54f, 0f, 0f, 0f) : Vector4.zero;
        _label.text = ready ? "Vote ready!" : cabin != null ? $"Vote for {cabin.DisplayName}" : "";
        _panel.gameObject.SetActive(cabin != null || ready);
    }
}
