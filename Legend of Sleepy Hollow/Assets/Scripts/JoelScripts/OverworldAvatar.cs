using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class OverworldAvatar : NetworkBehaviour
{
    [SerializeField] NetworkObject _player;
    [SerializeField] Renderer _originalBody;
    [SerializeField] GameObject _human;
    [SerializeField] GameObject _ghost;
    [SerializeField] Animator _ghostAnimator;
    [SerializeField] Animator _animator;
    [SerializeField] Renderer[] _shirtRenderers;
    [SerializeField] Renderer[] _ghostRenderers;
    [SerializeField] Renderer[] _outlineRenderers;
    [SerializeField] int _shirtMaterialIndex = 1;
    [SerializeField] AudioClip cabinEntry;
    [SerializeField] AudioSource playerAudioSource;

    static readonly int Speed = Animator.StringToHash("Speed");
    static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
    static readonly int EmissionColor = Shader.PropertyToID("_EmissionColor");
    static readonly int OutlineColor = Shader.PropertyToID("_HIghlight_Color");
    MaterialPropertyBlock _colorProperties;
    MaterialPropertyBlock _ghostColorProperties;
    MaterialPropertyBlock _outlineProperties;
    GameTeam _colorTeam;
    byte _colorIndex = PlayerRoster.UnclaimedColorIndex;
    bool _outlineActive;
    bool _outlineDirty;
    Vector3 _previousPosition;
    bool _visible;

    public override void OnNetworkSpawn() => Refresh();

    void OnEnable()
    {
        _colorProperties ??= new MaterialPropertyBlock();
        _ghostColorProperties ??= new MaterialPropertyBlock();
        _outlineProperties ??= new MaterialPropertyBlock();
        _outlineDirty = true;
        SetOutline(false);
        PlayerRoster.PlayerRosterUpdated += HandleRosterUpdated;
        SceneManager.activeSceneChanged += HandleSceneChanged;
        _previousPosition = _player.transform.position;
        Refresh();
    }

    void OnDisable()
    {
        PlayerRoster.PlayerRosterUpdated -= HandleRosterUpdated;
        SceneManager.activeSceneChanged -= HandleSceneChanged;
    }

    void HandleRosterUpdated(object sender, PlayerRoster.PlayerRosterUpdatedArgs e) => Refresh();
    void HandleSceneChanged(Scene previous, Scene next)
    {
        _outlineDirty = true;
        _previousPosition = _player.transform.position;
        Refresh();
    }

    void Refresh()
    {
        bool wasVisible = _visible;
        _visible = PlayerRoster.InOverworld;
        PlayerRosterEntry? player = PlayerRoster.Local?.FindByClientId(_player.OwnerClientId);
        bool ghost = player.HasValue && player.Value.Team == GameTeam.Ghost;
        _human.SetActive(_visible && !ghost);
        _ghost.SetActive(_visible && ghost);
        _originalBody.enabled = !_visible;
        if (!wasVisible && _visible) _previousPosition = _player.transform.position;
        if (!_visible && _outlineActive) SetOutline(false);
        if (_visible && player.HasValue && player.Value.ColorIndex != PlayerRoster.UnclaimedColorIndex)
            ApplyColor(player.Value);
    }

    void ApplyColor(PlayerRosterEntry player)
    {
        if (_colorIndex == player.ColorIndex && _colorTeam == player.Team) return;
        _colorIndex = player.ColorIndex;
        _colorTeam = player.Team;
        Color color = PlayerRoster.Local.GetPlayerColor(player.Team, player.ColorIndex);
        _colorProperties.SetColor(BaseColor, color);
        foreach (Renderer shirt in _shirtRenderers)
            shirt.SetPropertyBlock(_colorProperties, _shirtMaterialIndex);
        _ghostColorProperties.SetColor(BaseColor, color);
        _ghostColorProperties.SetColor(EmissionColor, color * 0.3f);
        foreach (Renderer ghost in _ghostRenderers)
            ghost.SetPropertyBlock(_ghostColorProperties);
        _outlineProperties.SetColor(OutlineColor, Color.Lerp(color, Color.white, 0.65f) * 2f);
        foreach (Renderer outline in _outlineRenderers)
            outline.SetPropertyBlock(_outlineProperties);
    }

    void SetOutline(bool inside)
    {
        _outlineActive = inside;
        foreach (Renderer outline in _outlineRenderers)
            outline.enabled = inside;
    }

    void LateUpdate()
    {
        if (!_visible || Time.deltaTime <= 0f) return;
        Vector3 position = _player.transform.position;
        Vector3 delta = position - _previousPosition;
        if (_outlineDirty || position != _previousPosition)
        {
            _outlineDirty = false;
            bool inside = CabinMinigame.IsInsideCabin(position);
            if (inside != _outlineActive)
            {
                SetOutline(inside);
                if (inside && _player.IsOwner) playerAudioSource.PlayOneShot(cabinEntry);
            }
        }
        delta.y = 0f;
        _previousPosition = position;
        Animator animator = _ghost.activeSelf ? _ghostAnimator : _animator;
        animator.SetFloat(Speed, Mathf.Min(delta.magnitude / Time.deltaTime, 4f), 0.1f, Time.deltaTime);
    }
}
