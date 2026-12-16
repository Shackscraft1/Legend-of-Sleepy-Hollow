using TMPro;
using UnityEngine;

public sealed class SpringCourseLayout : MonoBehaviour
{
    [SerializeField] SpringPlayerSpawnPositionHandler spawns;
    [SerializeField] Transform primaryBoard;
    [SerializeField] Vector3 middleGate;
    [SerializeField] Vector3 finalGate;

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

        AddCheckpoint(primaryBoard, middleGate, 1, "Checkpoint");
        AddCheckpoint(primaryBoard, finalGate, 2, "Final stretch");
        _ready = true;
        return 1f;
    }

    internal void ResetRound()
    {
        // Direct hosting may spawn network objects before Start.
        Prepare();
        spawns.ResetRound();
        GetComponent<RaceProgressTracker>().ResetRound();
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
