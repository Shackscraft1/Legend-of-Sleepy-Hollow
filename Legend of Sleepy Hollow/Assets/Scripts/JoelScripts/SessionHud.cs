using System;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TextCore;
using UnityEngine.UI;

public class SessionHud : MonoBehaviour
{
    [SerializeField] SessionManager _sessionManager;
    [SerializeField] Button _hostButton;
    [SerializeField] Button _clientButton;
    [SerializeField] Button _disconnectButton;
    [SerializeField] Button _returnButton;
    [SerializeField] TMP_Text _statusText;
    [SerializeField] string _overworldSceneName = PlayerRoster.OverworldScene;

    internal bool HasReturnButton => _returnButton != null;

    static readonly SessionManager.SessionChangedArgs Disconnected = new() { status = "Disconnected" };
    static readonly Color GhostPanel = new Color32(53, 48, 83, 255);
    static readonly Color GhostFrame = new Color32(161, 172, 238, 230);
    static readonly Color GhostControls = new Color32(86, 75, 136, 255);

    // Arcade's stamina and flashlight labels reach 225 units up on the same 1920x1080 scaler.
    float BottomInset => gameObject.scene.name == "3AM Arcade" ? 225f + 24f : 24f;

    RectTransform _sessionPanel;
    Image _panelImage;
    Image _factionFrame;
    Color _mortalPanel;
    Color _mortalFrame;
    Color _mortalControls;
    float _compactHeight;
    bool _connected;
    bool _spectral;
    Button _relayHostButton;
    Button _copyCodeButton;
    TMP_Text _copyCodeLabel;
    TMP_InputField _joinCode;

    OverworldSessionHandoff Handoff
    {
        get
        {
            var handoff = OverworldSessionHandoff.Local;
            return handoff != null && handoff.Handles(gameObject.scene.name) ? handoff : null;
        }
    }

    public enum SessionAction { Host, Client, Disconnect }

    public static EventHandler<SessionRequestedArgs> SessionRequested;

    public class SessionRequestedArgs : EventArgs
    {
        public SessionAction action;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetEvents() => SessionRequested = null;

    void Awake()
    {
        // OverworldJ has an inline copy of this panel; minigames get the prefab.
        // Shared legacy HUDs still serve any scenes outside Joel's handoff.
        if (!HasReturnButton && gameObject.scene.name != _overworldSceneName) return;

        _sessionPanel = (RectTransform)_statusText.transform.parent;
        _compactHeight = _sessionPanel.sizeDelta.y;
        _sessionPanel.anchorMin = _sessionPanel.anchorMax = _sessionPanel.pivot = Vector2.right;
        _sessionPanel.anchoredPosition = new Vector2(-24f, BottomInset);
        _panelImage = _sessionPanel.GetComponent<Image>();
        _factionFrame = _sessionPanel.Find("Faction Frame").GetComponent<Image>();
        _mortalPanel = _panelImage.color;
        _mortalFrame = _factionFrame.color;
        _mortalControls = _hostButton.image.color;

        _statusText.fontSizeMin = 14;
        _statusText.fontSizeMax = _statusText.fontSize;
        _statusText.enableAutoSizing = true;
        _statusText.overflowMode = TextOverflowModes.Ellipsis;
        // Alegreya's pair adjustments crowd the small status text.
        _statusText.fontFeatures.Remove(OTL_FeatureTag.kern);
        _statusText.characterSpacing = 3f;

        Transform controls = _hostButton.transform.parent;
        _relayHostButton = Instantiate(_hostButton, controls);
        _relayHostButton.name = "Host Relay Button";
        _relayHostButton.transform.SetSiblingIndex(_clientButton.transform.GetSiblingIndex());
        _relayHostButton.GetComponentInChildren<TMP_Text>().text = "Host via Relay";
        _hostButton.GetComponentInChildren<TMP_Text>().text = "Host Local";

        _joinCode = CreateJoinCodeInput(controls);
        _joinCode.transform.SetSiblingIndex(_clientButton.transform.GetSiblingIndex());

        _copyCodeButton = Instantiate(_hostButton, controls);
        _copyCodeButton.name = "Copy Relay Code Button";
        _copyCodeButton.transform.SetSiblingIndex(_disconnectButton.transform.GetSiblingIndex());
        _copyCodeLabel = _copyCodeButton.GetComponentInChildren<TMP_Text>();
    }

    TMP_InputField CreateJoinCodeInput(Transform controls)
    {
        var field = new GameObject("Relay Join Code", typeof(RectTransform), typeof(Image));
        field.SetActive(false);
        field.transform.SetParent(controls, false);
        Image image = field.GetComponent<Image>();
        image.sprite = _hostButton.image.sprite;
        image.type = _hostButton.image.type;
        image.color = _mortalControls;

        var viewport = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D));
        var rect = (RectTransform)viewport.transform;
        rect.SetParent(field.transform, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(8f, 0f);
        rect.offsetMax = new Vector2(-8f, 0f);

        var placeholder = AddInputText(rect, "Placeholder");
        placeholder.text = "Join code (blank = local)";
        placeholder.alpha = 0.65f;

        var input = field.AddComponent<TMP_InputField>();
        input.targetGraphic = image;
        input.textViewport = rect;
        input.textComponent = AddInputText(rect, "Code");
        input.placeholder = placeholder;
        return input;
    }

    TextMeshProUGUI AddInputText(RectTransform parent, string label)
    {
        var text = new GameObject(label, typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        text.rectTransform.SetParent(parent, false);
        text.rectTransform.anchorMin = Vector2.zero;
        text.rectTransform.anchorMax = Vector2.one;
        text.rectTransform.offsetMin = text.rectTransform.offsetMax = Vector2.zero;
        text.font = _statusText.font;
        text.fontSize = 20f;
        text.alignment = TextAlignmentOptions.Center;
        text.raycastTarget = false;
        text.richText = false;
        return text;
    }

    TextMeshProUGUI _roundScore;

    void ShowRoundScore(PlayerRoster.RoundStat stat, int count, int points, bool final)
    {
        if (_roundScore == null)
        {
            var panel = new GameObject("Personal round score", typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)panel.transform;
            rect.SetParent(_statusText.canvas.transform, false);
            // Both races have bottom-left clocks. Pogo also has a top-left leaderboard.
            Vector2 corner = gameObject.scene.name switch
            {
                "PogoParkTestingScene" => Vector2.one,
                "SkyboundPlaytest" => Vector2.up,
                _ => Vector2.zero
            };
            rect.anchorMin = rect.anchorMax = rect.pivot = corner;
            rect.anchoredPosition = new Vector2(corner.x == 1f ? -24f : 24f, corner.y == 1f ? -24f : BottomInset);
            rect.sizeDelta = new Vector2(332f, 92f);
            Image image = panel.GetComponent<Image>();
            image.color = new Color32(16, 19, 32, 222);
            image.raycastTarget = false;
            _roundScore = AddInputText(rect, "Your result");
            _roundScore.fontSize = 28f;
            _roundScore.enableAutoSizing = true;
            _roundScore.fontSizeMin = 18f;
            _roundScore.fontSizeMax = 28f;
        }
        _roundScore.color = final ? new Color32(255, 222, 145, 255) : Color.white;
        string format = stat switch
        {
            PlayerRoster.RoundStat.Machines => final ? "Machines repaired: {0}\nEarned: {1} / 100 pts" : "Machines repaired: {0}\nProjected: {1} / 100 pts",
            PlayerRoster.RoundStat.Fires => final ? "Fires out: {0}\nEarned: {1} / 100 pts" : "Fires out: {0}\nProjected: {1} / 100 pts",
            PlayerRoster.RoundStat.Corners => final ? "Corners: {0} / 4\nEarned: {1} / 100 pts" : "Corners: {0} / 4\nYour score: {1} / 100 pts",
            _ => final ? "Best progress: {1}%\nEarned: {1} / 100 pts" : "Best progress: {1}%\nYour score: {1} / 100 pts"
        };
        _roundScore.SetText(format, count, points);
    }

    void OnEnable()
    {
        _hostButton.onClick.AddListener(HandleHostClicked);
        _clientButton.onClick.AddListener(HandleClientClicked);
        _disconnectButton.onClick.AddListener(HandleDisconnectClicked);
        if (HasReturnButton) _returnButton.onClick.AddListener(HandleReturnClicked);
        if (gameObject.scene.name != _overworldSceneName)
            PlayerRoster.RoundScoreChanged += ShowRoundScore;
        if (_sessionPanel != null)
        {
            _relayHostButton.onClick.AddListener(HandleRelayHostClicked);
            _copyCodeButton.onClick.AddListener(HandleCopyCodeClicked);
            PlayerRoster.PlayerRosterUpdated += HandleRosterUpdated;
        }

        SessionManager.SessionChanged += HandleSessionChanged;
        OverworldSessionHandoff.StateChanged += HandleHandoffState;
        ApplyState(Handoff?.State ?? (SessionManager.Local != null ? SessionManager.Local : _sessionManager)?.State ?? Disconnected);
    }

    void OnDisable()
    {
        _hostButton.onClick.RemoveListener(HandleHostClicked);
        _clientButton.onClick.RemoveListener(HandleClientClicked);
        _disconnectButton.onClick.RemoveListener(HandleDisconnectClicked);
        if (HasReturnButton) _returnButton.onClick.RemoveListener(HandleReturnClicked);
        PlayerRoster.RoundScoreChanged -= ShowRoundScore;
        if (_sessionPanel != null)
        {
            _relayHostButton.onClick.RemoveListener(HandleRelayHostClicked);
            _copyCodeButton.onClick.RemoveListener(HandleCopyCodeClicked);
            PlayerRoster.PlayerRosterUpdated -= HandleRosterUpdated;
        }

        SessionManager.SessionChanged -= HandleSessionChanged;
        OverworldSessionHandoff.StateChanged -= HandleHandoffState;
    }

    void HandleHostClicked() => StartSession(true, false, "");
    void HandleRelayHostClicked() => StartSession(true, true, "");

    void HandleClientClicked()
    {
        string code = _joinCode != null ? _joinCode.text.Trim() : "";
        StartSession(false, code.Length != 0, code);
    }

    void StartSession(bool host, bool relay, string code)
    {
        var handoff = Handoff;
        if (handoff != null) handoff.StartDebugSession(host, relay, code);
        else Request(host ? SessionAction.Host : SessionAction.Client);
    }

    void HandleDisconnectClicked()
    {
        var handoff = Handoff;
        if (handoff != null) handoff.Disconnect();
        else Request(SessionAction.Disconnect);
    }

    void HandleCopyCodeClicked()
    {
        var handoff = Handoff;
        if (handoff != null) GUIUtility.systemCopyBuffer = handoff.RelayJoinCode;
    }

    void HandleReturnClicked()
    {
        var manager = NetworkManager.Singleton;
        if (manager == null || !manager.IsServer || gameObject.scene.name == _overworldSceneName)
            return;

        Time.timeScale = 1f;
        var handoff = Handoff;
        if (handoff != null && handoff.Manager == manager)
            handoff.Travel(_overworldSceneName);
        else if (PlayerRoster.Local != null)
            PlayerRoster.GoTo(_overworldSceneName);
        else if (manager.SceneManager != null)
            manager.SceneManager.LoadScene(_overworldSceneName, LoadSceneMode.Single);
    }

    void Request(SessionAction action) =>
        SessionRequested?.Invoke(this, new SessionRequestedArgs { action = action });

    void HandleSessionChanged(object sender, SessionManager.SessionChangedArgs state)
    {
        if (Handoff == null) ApplyState(state);
    }

    void HandleHandoffState(SessionManager.SessionChangedArgs state)
    {
        if (Handoff != null) ApplyState(state);
    }

    void ApplyState(SessionManager.SessionChangedArgs state)
    {
        var handoff = Handoff;
        var manager = NetworkManager.Singleton;
        bool travelling = handoff != null && handoff.IsTravelling;
        bool connecting = state.connecting || (handoff != null && handoff.IsStarting);
        bool idle = !state.connected && !connecting && !travelling;
        bool canReturn = state.connected && !travelling && manager != null && manager.IsServer &&
            handoff?.IsSplitRound != true && gameObject.scene.name != _overworldSceneName;

        _statusText.text = state.status;
        bool showConnectButtons = _sessionPanel == null ? !state.connected : idle;
        _hostButton.gameObject.SetActive(showConnectButtons);
        _clientButton.gameObject.SetActive(showConnectButtons);
        _hostButton.interactable = idle;
        _clientButton.interactable = idle;
        _disconnectButton.gameObject.SetActive(!travelling && (state.connected || connecting));
        if (HasReturnButton) _returnButton.gameObject.SetActive(canReturn);
        if (_sessionPanel == null) return;

        bool showDebug = idle && handoff != null;
        _relayHostButton.gameObject.SetActive(showDebug);
        _joinCode.gameObject.SetActive(showDebug);
        string relayCode = handoff?.RelayJoinCode;
        bool showCode = state.connected && !travelling && manager != null && manager.IsHost && !string.IsNullOrEmpty(relayCode);
        _copyCodeButton.gameObject.SetActive(showCode);
        if (showCode) _copyCodeLabel.text = $"Copy code: {relayCode}";
        if (!state.connected && _roundScore != null) Destroy(_roundScore.transform.parent.gameObject);
        _sessionPanel.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,
            showDebug ? 252f : showCode && canReturn ? 208f : _compactHeight);

        _connected = state.connected;
        RefreshTheme();
    }

    void HandleRosterUpdated(object sender, PlayerRoster.PlayerRosterUpdatedArgs state) => RefreshTheme();

    void RefreshTheme()
    {
        var manager = NetworkManager.Singleton;
        var roster = PlayerRoster.Local;
        bool spectral = _connected && manager != null && roster != null &&
            roster.FindByClientId(manager.LocalClientId)?.Team == GameTeam.Ghost;
        if (spectral == _spectral) return;
        _spectral = spectral;

        _panelImage.color = spectral ? GhostPanel : _mortalPanel;
        _factionFrame.color = spectral ? GhostFrame : _mortalFrame;
        Color controls = spectral ? GhostControls : _mortalControls;
        _disconnectButton.image.color = controls;
        if (HasReturnButton) _returnButton.image.color = controls;
        _copyCodeButton.image.color = controls;
    }

    public static void SuppressLegacyConnections(Scene scene)
    {
        if (scene.name == PlayerRoster.OverworldScene) return;

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            // ArcadeGameManager owns NetworkUI and the cached Button listeners.
            // Hiding this child leaves those listeners and DefaultUI intact.
            if (scene.name == "3AM Arcade" && root.name == "Canvas")
                Hide(root.transform.Find("NetworkUI"));

            // BasicSessionHud only issues OnGUI connection commands and labels.
            foreach (var hud in root.GetComponentsInChildren<BasicSessionHud>(true))
                hud.enabled = false;

            // Keep MazeSessionHud running to drive the winner label.
            foreach (var hud in root.GetComponentsInChildren<MazeSessionHud>(true))
            {
                Hide(hud.transform.Find("Connection Controls"));
                Hide(hud.transform.Find("Status"));
            }

            foreach (var hud in root.GetComponentsInChildren<SessionHud>(true))
            {
                if (hud.HasReturnButton) continue;
                hud.enabled = false;
                Hide(hud._hostButton);
                Hide(hud._clientButton);
                Hide(hud._disconnectButton);
                Hide(hud._statusText);
            }
        }
    }

    static void Hide(Component widget)
    {
        if (widget != null) widget.gameObject.SetActive(false);
    }
}
