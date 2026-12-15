using TMPro;
using UnityEngine;

// Both boards share a session. The straightaway sits beyond the main board's walls.
public sealed class SpringCourseLayout : MonoBehaviour
{
    [SerializeField] SpringPlayerSpawnPositionHandler spawns;
    [SerializeField] FallRespawnTrigger bounds;
    [SerializeField] Transform primaryBoard;
    [SerializeField] Transform straightaway;
    [SerializeField] Transform finishLine;
    [SerializeField] Vector3 middleGate;
    [SerializeField] Vector3 finalGate;
    [SerializeField] Vector3 straightStart;
    [SerializeField] Vector3 straightMiddle;
    [SerializeField] Vector3 straightFinish;
    [SerializeField] Vector3 straightBoundsCenter;
    [SerializeField] Vector3 straightBoundsSize;

    Transform _straightFinish;
    Bounds _primaryBounds;
    RaceProgressTracker _progress;
    bool _ready;

    internal void Select(bool alternate)
    {
        if (!_ready)
        {
            _ready = true;
            _primaryBounds = bounds.BoardBounds;
            _progress = GetComponent<RaceProgressTracker>();
            AddCheckpoint(primaryBoard, middleGate, 1, "Checkpoint");
            AddCheckpoint(primaryBoard, finalGate, 2, "Final stretch");
            _straightFinish = Instantiate(finishLine, straightaway.TransformPoint(straightFinish),
                finishLine.rotation, straightaway);
            _straightFinish.name = "Straightaway Finish";
            AddCheckpoint(straightaway, straightMiddle, 1, "Checkpoint");
        }

        straightaway.gameObject.SetActive(alternate);
        Vector3? start = alternate ? straightaway.TransformPoint(straightStart) : null;
        spawns.SelectStart(start);
        bounds.SetBoardBounds(alternate
            ? new Bounds(straightaway.TransformPoint(straightBoundsCenter), straightBoundsSize)
            : _primaryBounds);
        _progress.SelectRoute(start, alternate ? _straightFinish.position : null);
    }

    internal void LockSpawns() => spawns.LockSpawns();

    void AddCheckpoint(Transform board, Vector3 localPosition, int order, string label)
    {
        var gate = new GameObject(label);
        gate.transform.SetParent(board, false);
        gate.transform.localPosition = localPosition;
        var trigger = gate.AddComponent<BoxCollider>();
        trigger.size = new Vector3(4f, 18f, 3f);
        trigger.isTrigger = true;
        gate.AddComponent<SpringCheckpoint>().Initialize(spawns, order);

        var sign = new GameObject("Checkpoint label");
        sign.transform.SetParent(gate.transform, false);
        sign.transform.localPosition = new Vector3(0f, 3.4f, -1.6f);
        var text = sign.AddComponent<TextMeshPro>();
        text.text = label;
        text.fontSize = 11f;
        text.alignment = TextAlignmentOptions.Center;
        text.color = new Color(0.55f, 1f, 0.78f);
        text.rectTransform.sizeDelta = new Vector2(20f, 3f);
    }
}
