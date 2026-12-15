using UnityEngine;
using System.Collections.Generic;

public class ArcadeMap : MonoBehaviour
{
    [Header("Arcade Map Reference")]
    [SerializeField] private Transform arcadeMap;
    
    private RectTransform arcadeMapRect;
    
    private float arcadeWidth = 150f;
    private float arcadeHeight = 150f;

    [Header("Player Tracker")]
    [SerializeField] private RectTransform playerTracker;

    [Header("Monster Tracker")]
    [SerializeField] private RectTransform monsterTracker;

    [Header("Trackers")]
    private readonly Dictionary<ArcadePlayer, RectTransform> playerTrackers = new();
    private readonly Dictionary<ArcadeMonster, RectTransform> monsterTrackers = new();
    private readonly List<ArcadePlayer> removedPlayers = new();
    private readonly List<ArcadeMonster> removedMonsters = new();
    
    private void Awake()
    {
        arcadeMapRect = GetComponent<RectTransform>();
    }

    private void Update()
    {
        TrackObjects(ArcadePlayer.SpawnedPlayers, playerTrackers, removedPlayers, playerTracker);
        TrackObjects(ArcadeMonster.SpawnedMonsters, monsterTrackers, removedMonsters, monsterTracker);
    }

    private void TrackObjects<T>(HashSet<T> spawned, Dictionary<T, RectTransform> trackers,
        List<T> removed, RectTransform template) where T : MonoBehaviour
    {
        foreach (T target in spawned)
        {
            if (!trackers.TryGetValue(target, out RectTransform tracker))
            {
                tracker = Instantiate(template, arcadeMapRect);
                tracker.localRotation = Quaternion.identity;
                tracker.gameObject.SetActive(true);
                trackers.Add(target, tracker);
            }

            UpdateTrackerPosition(target.transform, tracker);
        }

        foreach (T target in trackers.Keys)
        {
            if (!spawned.Contains(target))
            {
                removed.Add(target);
            }
        }

        foreach (T target in removed)
        {
            Destroy(trackers[target].gameObject);
            trackers.Remove(target);
        }
        removed.Clear();
    }

    private void UpdateTrackerPosition(Transform target, RectTransform tracker)
    {
        Vector3 position = arcadeMap.InverseTransformPoint(target.position);

        float x = Mathf.Clamp(position.x / arcadeWidth, -0.5f, 0.5f);
        float y = Mathf.Clamp(position.z / arcadeHeight, -0.5f, 0.5f);

        float arcadeX = x * arcadeMapRect.rect.width;
        float arcadeY = y * arcadeMapRect.rect.height;

        tracker.anchoredPosition = new Vector2(arcadeX, arcadeY);
    }
}