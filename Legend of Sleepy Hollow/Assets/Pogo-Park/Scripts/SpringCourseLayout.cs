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

    Vector3 _straightStart;
    Bounds _straightBounds;
    Bounds _primaryBounds;
    RaceProgressTracker _progress;
    bool _ready;

    void Awake() => Loader.RegisterPreparation(this, Prepare);

    void Start()
    {
        if (!Loader.IsPreparing(gameObject.scene))
            Prepare();
    }

    float Prepare()
    {
        if (_ready)
            return 1f;

        _primaryBounds = bounds.BoardBounds;
        _straightStart = straightaway.TransformPoint(straightStart);
        _straightBounds = new Bounds(straightaway.TransformPoint(straightBoundsCenter), straightBoundsSize);
        _progress = GetComponent<RaceProgressTracker>();
        AddCheckpoint(primaryBoard, middleGate, 1, "Checkpoint");
        AddCheckpoint(primaryBoard, finalGate, 2, "Final stretch");

        // Prime the finish trigger and checkpoint label while the loading view is opaque.
        bool wasActive = straightaway.gameObject.activeSelf;
        straightaway.gameObject.SetActive(true);
        Transform alternateFinish = Instantiate(finishLine, straightaway.TransformPoint(straightFinish),
            finishLine.rotation, straightaway);
        alternateFinish.name = "Straightaway Finish";
        AddCheckpoint(straightaway, straightMiddle, 1, "Checkpoint");
        straightaway.gameObject.SetActive(wasActive);
        _progress.PrepareStraightRoute(_straightStart, alternateFinish.position);
        _ready = true;
        return 1f;
    }

    internal void Select(bool alternate)
    {
        // Direct hosting may spawn network objects before Start.
        Prepare();
        straightaway.gameObject.SetActive(alternate);
        spawns.SelectStart(alternate ? _straightStart : null);
        bounds.SetBoardBounds(alternate ? _straightBounds : _primaryBounds);
        _progress.SelectRoute(alternate);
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
        text.ForceMeshUpdate();
    }
}
