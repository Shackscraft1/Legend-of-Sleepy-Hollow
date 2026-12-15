using TMPro;
using Unity.Netcode;
using UnityEngine;

public class MazePlayerNameLabel : MonoBehaviour
{
    [SerializeField] TextMeshProUGUI _label;
    [SerializeField] float _heightAbovePlayer = 5f;

    NetworkObject _playerObject;
    Transform _cameraTransform;
    MazeCurseView _view;
    Transform _labelTransform;
    Vector3 _labelScale;
    bool _mirrored;

    void Start()
    {
        _playerObject = GetComponentInParent<NetworkObject>();
        Camera camera = Camera.main;
        if (camera != null)
        {
            _cameraTransform = camera.transform;
            camera.TryGetComponent(out _view);
        }
        _labelTransform = _label.transform;
        _labelScale = _labelTransform.localScale;
        PlayerRoster.PlayerRosterUpdated += HandleRosterUpdated;
        ApplyText();
    }

    void OnDestroy()
    {
        PlayerRoster.PlayerRosterUpdated -= HandleRosterUpdated;
    }

    void HandleRosterUpdated(object sender, PlayerRoster.PlayerRosterUpdatedArgs e)
    {
        ApplyText();
    }

    void ApplyText()
    {
        if (_playerObject == null || _label == null) return;

        PlayerRosterEntry? entry = PlayerRoster.Local?.FindByClientId(_playerObject.OwnerClientId);
        _label.text = entry.HasValue ? entry.Value.Username : $"Player {_playerObject.OwnerClientId}";
    }

    void LateUpdate()
    {
        if (_cameraTransform == null || _playerObject == null) return;

        transform.position = _playerObject.transform.position + Vector3.up * _heightAbovePlayer;
        _labelTransform.rotation = _cameraTransform.rotation;

        bool mirrored = _view != null && _view.IsMirrored;
        if (_mirrored != mirrored)
        {
            _mirrored = mirrored;
            Vector3 scale = _labelScale;
            if (mirrored)
                scale.x = -scale.x;
            _labelTransform.localScale = scale;
        }
    }
}
