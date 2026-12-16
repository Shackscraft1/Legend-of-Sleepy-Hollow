using UnityEngine;
using TMPro;

public sealed class SkyboundCourse : MonoBehaviour
{
    private struct Segment
    {
        public Vector3 Start;
        public Vector3 Direction;
        public float Length;
        public float DistanceFromStart;
    }

    [SerializeField] private Vector3[] intermediateWaypoints;
    [SerializeField] private Vector3 checkpointDeck;
    [SerializeField] private Material checkpointMaterial;
    private Bounds checkpointZone;
    internal Vector3 CheckpointSpawn { get; private set; }
    internal float FallHeight { get; private set; }
    internal bool ContainsCheckpoint(Vector3 position) => checkpointZone.Contains(position);
    internal SkyboundFinishLine Finish { get; private set; }
    internal SpawnPoints SpawnPoints { get; private set; }

    private Segment[] segments;
    private float courseLength;
    private Mesh backdrop;

    internal void Initialize(Material backdropMaterial)
    {
        SpawnPoints = GetComponentInChildren<SpawnPoints>(true);
        Finish = GetComponentInChildren<SkyboundFinishLine>(true);
        Vector3 start = SpawnPoints.transform.position;
        var bounds = new Bounds(transform.InverseTransformPoint(start), Vector3.zero);
        segments = new Segment[intermediateWaypoints.Length + 1];
        for (int i = 0; i < segments.Length; i++)
        {
            Vector3 localEnd = i < intermediateWaypoints.Length
                ? intermediateWaypoints[i] : transform.InverseTransformPoint(Finish.transform.position);
            bounds.Encapsulate(localEnd);
            Vector3 end = transform.TransformPoint(localEnd);
            Vector3 delta = end - start;
            float length = delta.magnitude;
            segments[i] = new Segment
            {
                Start = start,
                Direction = delta.normalized,
                Length = length,
                DistanceFromStart = courseLength
            };
            courseLength += length;
            start = end;
        }

        if (backdropMaterial != null) backdrop = SkyboundBackdrop.Create(transform, bounds, backdropMaterial);
        FallHeight = transform.TransformPoint(bounds.min).y - 25f;
        BuildCheckpoint();
        Finish.BuildGate();
    }

    private void BuildCheckpoint()
    {
        var deck = GameObject.CreatePrimitive(PrimitiveType.Cube);
        deck.name = "Mid-course checkpoint";
        deck.transform.SetParent(transform, false);
        deck.transform.localPosition = checkpointDeck - Vector3.up * 0.25f;
        deck.transform.localScale = new Vector3(6f, 0.5f, 7f);
        deck.GetComponent<MeshRenderer>().sharedMaterial = checkpointMaterial;

        Vector3 top = transform.TransformPoint(checkpointDeck);
        CheckpointSpawn = top + Vector3.up * 1.5f;
        checkpointZone = new Bounds(top + Vector3.up * 3.5f, new Vector3(7f, 8f, 9f));

        var label = new GameObject("Checkpoint sign", typeof(RectTransform), typeof(TextMeshPro));
        label.transform.SetParent(transform, false);
        label.transform.localPosition = checkpointDeck + Vector3.up * 3.6f;
        label.transform.localRotation = Quaternion.Euler(0f, -90f, 0f);
        var text = label.GetComponent<TextMeshPro>();
        text.text = "CHECKPOINT";
        text.fontSize = 8;
        text.alignment = TextAlignmentOptions.Center;
        text.rectTransform.sizeDelta = new Vector2(7f, 1f);
        text.color = new Color32(253, 235, 180, 255);
    }

    internal float ProgressAt(Vector3 position)
    {
        // Use the nearest section in 3D, not distance to the finish. Map 1's
        // low outbound and raised return lanes overlap in the horizontal plane.
        const float spawnGraceDistance = 5f;
        float nearestSquared = 14f * 14f;
        float progressDistance = 0f;
        for (int i = 0; i < segments.Length; i++)
        {
            ref readonly Segment segment = ref segments[i];
            Vector3 offset = position - segment.Start;
            float along = Mathf.Clamp(Vector3.Dot(offset, segment.Direction), 0f, segment.Length);
            Vector3 fromRoute = offset - segment.Direction * along;
            if (fromRoute.y < -4f || fromRoute.sqrMagnitude >= nearestSquared) continue;
            nearestSquared = fromRoute.sqrMagnitude;
            progressDistance = segment.DistanceFromStart + along;
        }
        return Mathf.Clamp01((progressDistance - spawnGraceDistance) / (courseLength - spawnGraceDistance));
    }

    private void OnDestroy()
    {
        if (backdrop != null) Destroy(backdrop);
    }
}
