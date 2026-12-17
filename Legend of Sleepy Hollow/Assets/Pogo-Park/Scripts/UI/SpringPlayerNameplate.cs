using System.Collections.Generic;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

// Displays the Overworld roster name above this networked player
public class SpringPlayerNameplate : NetworkBehaviour
{
    [Header("Nameplate UI")]
    [SerializeField] private TMP_Text _nameText;
    [SerializeField] private Image _nameBackground;
    [SerializeField] private Transform _nameCanvas;
    [SerializeField] private bool _faceMainCamera = true;

    [Header("Team Background Colors")]
    [SerializeField] private Color _mortalColor = new Color32(0x7C, 0xFF, 0x7C, 0xFF);
    [SerializeField] private Color _ghostColor = new Color32(0x00, 0xF5, 0xFF, 0xFF);

    private Camera _mainCamera;
    private static readonly List<SpringPlayerNameplate> Plates = new(4);

    public override void OnNetworkSpawn()
    {
        _mainCamera = Camera.main;
        Plates.Add(this);
        PlayerRoster.PlayerRosterUpdated += HandleRosterUpdated;
        RefreshName();
    }

    public override void OnNetworkDespawn()
    {
        PlayerRoster.PlayerRosterUpdated -= HandleRosterUpdated;
        Plates.Remove(this);
    }

    private void LateUpdate()
    {
        if (!IsSpawned || !_faceMainCamera || _nameCanvas == null)
            return;

        if (_mainCamera == null)
            _mainCamera = Camera.main;

        if (_mainCamera != null)
            _nameCanvas.rotation = _mainCamera.transform.rotation;

        if (_nameBackground == null) return;
        bool visible = IsOwner || !OverlapsPriorityLabel();
        if (_nameCanvas.gameObject.activeSelf != visible)
            _nameCanvas.gameObject.SetActive(visible);
    }

    // The course is side-on. At shared starts and checkpoints keep the local
    // name readable; break ties between remote plates by stable network ID.
    private bool OverlapsPriorityLabel()
    {
        var plate = _nameBackground.rectTransform;
        var size = plate.rect.size;
        foreach (var other in Plates)
        {
            if (other == null || !other.IsSpawned || other._nameBackground == null ||
                (!other.IsOwner && other.OwnerClientId >= OwnerClientId)) continue;
            var delta = plate.InverseTransformPoint(other._nameBackground.rectTransform.position);
            if (Mathf.Abs(delta.x) < size.x && Mathf.Abs(delta.y) < size.y) return true;
        }
        return false;
    }

    private void HandleRosterUpdated(object sender, PlayerRoster.PlayerRosterUpdatedArgs args)
    {
        RefreshName();
    }

    private void RefreshName()
    {
        if (_nameText == null || !IsSpawned)
            return;

        PlayerRoster roster = PlayerRoster.Local;
        if (roster == null)
            return;

        PlayerRosterEntry? entry = roster.FindByClientId(OwnerClientId);
        if (!entry.HasValue)
            return;

        string username = entry.Value.Username;
        if (string.IsNullOrWhiteSpace(username))
            username = MakeDefaultName(roster, entry.Value.Team);

        _nameText.text = username;

        if (_nameBackground != null)
            _nameBackground.color = GetTeamColor(entry.Value.Team);
    }

    private Color GetTeamColor(GameTeam team)
    {
        return team switch
        {
            GameTeam.Mortal => _mortalColor,
            GameTeam.Ghost => _ghostColor,
            _ => Color.white
        };
    }

    private string MakeDefaultName(PlayerRoster roster, GameTeam team)
    {
        string teamName = team switch
        {
            GameTeam.Mortal => "Mortal",
            GameTeam.Ghost => "Ghost",
            _ => "Player"
        };

        int teamNumber = 0;
        NetworkManager manager = NetworkManager.Singleton;

        if (manager != null && manager.SpawnManager != null)
        {
            foreach (NetworkObject playerObject in manager.SpawnManager.SpawnedObjectsList)
            {
                if (playerObject == null ||
                    !playerObject.IsPlayerObject ||
                    playerObject.OwnerClientId > OwnerClientId)
                {
                    continue;
                }

                PlayerRosterEntry? otherEntry = roster.FindByClientId(playerObject.OwnerClientId);

                if (otherEntry.HasValue && otherEntry.Value.Team == team)
                    teamNumber++;
            }
        }

        // This can happen briefly while the player's NetworkObject is spawning
        if (teamNumber == 0)
            teamNumber = 1;

        return $"{teamName} {teamNumber}";
    }
}
