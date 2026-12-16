using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/*
 * ScoreboardRow is one row in a team column: a username cell and a points cell.
 * The scoreboard scene prefab wires both TMP_Text fields in the inspector.
 */

public class ScoreboardRow : MonoBehaviour, IPointerEnterHandler, IPointerMoveHandler, IPointerExitHandler
{
    [SerializeField] TMP_Text _usernameText;
    [SerializeField] TMP_Text _pointsText;
    [SerializeField] Image _playerColor;
    const string UnderdogLink = "underdog";
    GameObject _tooltip;
    bool _hasUnderdogBadge;

    public void SetContent(string username, int points)
    {
        _usernameText.text = username;
        _pointsText.text = points.ToString();
    }

    internal void ShowUnderdogBadge()
    {
        _hasUnderdogBadge = true;
        _pointsText.text += $" <link={UnderdogLink}><color=#FFD77A>×2</color></link>";
        _pointsText.GetComponent<LayoutElement>().preferredWidth += 36f;
    }

    public void OnPointerEnter(PointerEventData eventData) => OnPointerMove(eventData);

    public void OnPointerMove(PointerEventData eventData)
    {
        if (!_hasUnderdogBadge) return;
        int link = TMP_TextUtilities.FindIntersectingLink(_pointsText, eventData.position, eventData.enterEventCamera);
        if (link < 0 || _pointsText.textInfo.linkInfo[link].GetLinkID() != UnderdogLink)
        {
            OnPointerExit(eventData);
            return;
        }
        if (_tooltip == null) CreateUnderdogTooltip();
        _tooltip.SetActive(true);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (_tooltip != null) _tooltip.SetActive(false);
    }

    void OnDisable()
    {
        if (_tooltip != null) _tooltip.SetActive(false);
    }

    void CreateUnderdogTooltip()
    {
        _tooltip = new GameObject("Underdog bonus", typeof(RectTransform), typeof(Canvas), typeof(Image));
        var rect = (RectTransform)_tooltip.transform;
        rect.SetParent(_pointsText.transform, false);
        rect.anchorMin = rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(1f, 0f);
        rect.anchoredPosition = new Vector2(0f, 6f);
        rect.sizeDelta = new Vector2(300f, 70f);
        var canvas = _tooltip.GetComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = _pointsText.canvas.sortingOrder + 1;
        var background = _tooltip.GetComponent<Image>();
        background.color = new Color32(29, 24, 36, 250);
        background.raycastTarget = false;

        var label = new GameObject("Explanation", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        label.rectTransform.SetParent(rect, false);
        label.rectTransform.anchorMin = Vector2.zero;
        label.rectTransform.anchorMax = Vector2.one;
        label.rectTransform.offsetMin = new Vector2(10f, 4f);
        label.rectTransform.offsetMax = new Vector2(-10f, -4f);
        label.font = _pointsText.font;
        label.fontSize = 21f;
        label.alignment = TextAlignmentOptions.Center;
        label.raycastTarget = false;
        label.text = "Smaller team: your last round counted twice for the team.";
    }

    public void SetPlayerColor(PlayerRoster roster, GameTeam team, byte colorIndex)
    {
        if (_playerColor == null || colorIndex == PlayerRoster.UnclaimedColorIndex) return;
        _playerColor.color = roster.GetPlayerColor(team, colorIndex);
    }
}
