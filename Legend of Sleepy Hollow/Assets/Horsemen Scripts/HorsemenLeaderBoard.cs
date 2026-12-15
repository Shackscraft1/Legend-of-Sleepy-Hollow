using System.Collections.Generic;
using TMPro;
using UnityEngine;

public class HorsemenLeaderBoard : MonoBehaviour
{
    // Start is called once before the first execution of Update after the MonoBehaviour is created
   [SerializeField] HorsemenGameManager gameManager;
    [SerializeField] RectTransform _slotContainer;
    [SerializeField] RectTransform _slotTemplate;

    const float RefreshIntervalSeconds = 0.2f;
    float _nextRefreshTime;
    Vector2 _templatePosition;

    readonly List<LeaderboardRow> _rows = new();

    class LeaderboardRow
    {
        public RectTransform Transform;
        public TMP_Text Text;
    }

    void Awake()
    {
    

       
    }

    void Update()
    {
     

        
    }

    void EnsureRowCount(int count)
    {
        while (_rows.Count < count)
        {
            RectTransform rowTransform = Instantiate(_slotTemplate, _slotContainer);
            rowTransform.name = $"Leaderboard Slot {_rows.Count + 1}";
            rowTransform.gameObject.SetActive(true);

            LeaderboardRow row = CreateRow(rowTransform);
            if (row == null)
                return;

            _rows.Add(row);
        }
    }

    LeaderboardRow CreateRow(RectTransform rowTransform)
    {
        TMP_Text text = rowTransform.GetComponentInChildren<TMP_Text>(true);
        if (text == null)
        {
            Debug.LogError("The leaderboard slot template needs a TextMeshPro UI child.", rowTransform);
            return null;
        }

        return new LeaderboardRow
        {
            Transform = rowTransform,
            Text = text
        };
    }
}
