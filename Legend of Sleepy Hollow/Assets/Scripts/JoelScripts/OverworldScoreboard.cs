using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/*
 * OverworldScoreboard is the chip in the top-left corner. Collapsed it shows
 * each team's total plus your name and points; hold Tab to open the full
 * two-column scoreboard, release to close it.
 */

public class OverworldScoreboard : ScoreboardUi
{
    [SerializeField] GameObject _expandedContent;
    [SerializeField] GameObject _chipContent;
    [SerializeField] Image _panelImage;

    [SerializeField] TMP_Text _chipMortal;
    [SerializeField] TMP_Text _chipGhost;
    [SerializeField] TMP_Text _chipMe;

    void Awake()
    {
        _chipContent.SetActive(true);
        _expandedContent.SetActive(false);
    }

    protected void OnEnable()
    {
        Subscribe();
        PlayerRoster.CabinProgressChanged += Refresh;
        Refresh();
    }

    protected void OnDisable()
    {
        Unsubscribe();
        PlayerRoster.CabinProgressChanged -= Refresh;
    }

    void Update()
    {
        SetExpanded(PlayerRoster.Local is not { IsMatchComplete: true } &&
            Keyboard.current != null && Keyboard.current.tabKey.isPressed);
    }

    void SetExpanded(bool open)
    {
        if (_expandedContent.activeSelf == open) return;

        _expandedContent.SetActive(open);
        _chipContent.SetActive(!open);
        _panelImage.enabled = !open;
        Refresh();
    }

    protected override void OnRefreshed(PlayerRoster roster, long mortalTotal, long ghostTotal)
    {
        _chipMortal.text = $"Mortals: {mortalTotal}";
        _chipGhost.text = $"Ghosts: {ghostTotal}";

        PlayerRosterEntry? me = roster?.FindByClientId(NetworkManager.Singleton.LocalClientId);
        _chipMe.text = me.HasValue ? $"{me.Value.Username}: {me.Value.Points}" : "You: 0";
    }
}
