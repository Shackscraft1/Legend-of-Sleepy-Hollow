using UnityEngine;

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
    internal SkyboundFinishLine Finish { get; private set; }
    internal SpawnPoints SpawnPoints { get; private set; }

    private Segment[] segments;
    private float courseLength;
    private Mesh backdrop;

    internal void Initialize(Material backdropMaterial)
    {
        if (segments == null)
        {
            SpawnPoints = GetComponentInChildren<SpawnPoints>();
            Finish = GetComponentInChildren<SkyboundFinishLine>();
            Vector3 start = SpawnPoints.transform.position;
            segments = new Segment[intermediateWaypoints.Length + 1];
            for (int i = 0; i < segments.Length; i++)
            {
                Vector3 end = i < intermediateWaypoints.Length
                    ? transform.TransformPoint(intermediateWaypoints[i]) : Finish.transform.position;
                Vector3 delta = end - start;
                float length = delta.magnitude;
                segments[i] = new Segment
                {
                    Start = start,
                    Direction = delta / length,
                    Length = length,
                    DistanceFromStart = courseLength
                };
                courseLength += length;
                start = end;
            }
        }

        if (backdrop == null && backdropMaterial != null)
        {
            var bounds = new Bounds(transform.InverseTransformPoint(SpawnPoints.transform.position), Vector3.zero);
            foreach (Vector3 waypoint in intermediateWaypoints) bounds.Encapsulate(waypoint);
            bounds.Encapsulate(transform.InverseTransformPoint(Finish.transform.position));
            backdrop = SkyboundBackdrop.Create(transform, bounds, backdropMaterial);
        }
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
