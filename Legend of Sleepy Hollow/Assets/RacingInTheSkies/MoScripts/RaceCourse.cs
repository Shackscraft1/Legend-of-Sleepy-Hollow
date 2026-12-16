using System.Collections;
using Unity.Profiling;
using UnityEngine;

public sealed class RaceCourse : MonoBehaviour
{
    [SerializeField] SplinePath path;
    [SerializeField] Transform startLine;
    [SerializeField] FinishLineTrigger finishLine;
    [SerializeField] RoadMeshGeneratorStarter roadMesh;
    [SerializeField] RoadObjectInstantiator roadProps;
    [SerializeField, Min(1)] float flightHalfWidth = 10.75f;
    [SerializeField, Min(1)] float flightCeiling = 15f;

    Vector3[] samples;
    float sampleSpacing;
    float startDistance;
    float finishDistance;
    float lastFlightX;
    static readonly ProfilerMarker SampleMarker = new("RaceCourse.Sample");

    internal bool IsReady { get; private set; }
    internal bool PreparationFinished { get; private set; }

    void Awake() => Loader.RegisterPreparation(this, PreparationProgress);

    IEnumerator Start()
    {
        if (path == null || startLine == null || finishLine == null || roadMesh == null ||
            roadProps == null || path.SegmentCount == 0 || path.TotalLength <= 0f)
        {
            FinishPreparation(false);
            yield break;
        }

        BuildSamples();
        GetComponent<RacePylons>().PositionEdges(this, flightHalfWidth, flightCeiling);
        while (roadMesh != null && roadMesh.isActiveAndEnabled && roadProps != null &&
            roadProps.isActiveAndEnabled && (!roadMesh.InitialBuildFinished || !roadProps.InitialBuildFinished))
            yield return null;

        FinishPreparation(roadMesh != null && roadMesh.HasMesh && roadProps != null &&
            roadProps.InitialBuildSucceeded);
    }

    void FinishPreparation(bool succeeded)
    {
        IsReady = succeeded;
        PreparationFinished = true;
        if (succeeded)
            Debug.Log($"[RacePreparation] Course ready: road mesh, flight bounds, {roadProps.SpawnedCount}/{roadProps.PlannedCount} props (frame {Time.frameCount}).", this);
        else
            Debug.LogError("[RacePreparation] Could not prepare the course; the race will not start.", this);
    }

    float PreparationProgress()
    {
        if (PreparationFinished) return 1f;
        float props = roadProps != null && roadProps.PlannedCount > 0
            ? (float)roadProps.SpawnedCount / roadProps.PlannedCount
            : 0f;
        return (samples != null ? 0.05f : 0f) + (roadMesh != null && roadMesh.HasMesh ? 0.1f : 0f) + props * 0.84f;
    }

    void BuildSamples()
    {
        using var _ = SampleMarker.Auto();
        // MoScene is a single eastbound course. Cache equally spaced arc-length
        // samples once; their increasing world X lets us locate a section cheaply.
        int intervalCount = path.SegmentCount * path.samplesPerSegment;
        sampleSpacing = path.TotalLength / intervalCount;
        samples = new Vector3[intervalCount + 1];
        for (int i = 0; i <= intervalCount; i++)
            samples[i] = path.SamplePoint(path.ParameterAtDistance(i * sampleSpacing));

        startDistance = DistanceAt(startLine.position.x);
        finishDistance = DistanceAt(finishLine.FinishX);
        lastFlightX = finishLine.FinishX + 8f;
    }

    internal float Progress(float x) => Mathf.InverseLerp(startDistance, finishDistance, DistanceAt(x));

    internal Vector3 Constrain(Vector3 position)
    {
        position.x = Mathf.Clamp(position.x, samples[0].x, lastFlightX);
        float centerZ = CenterZ(position.x);
        position.z = Mathf.Clamp(position.z, centerZ - flightHalfWidth, centerZ + flightHalfWidth);
        position.y = Mathf.Clamp(position.y, 0.9f, flightCeiling);
        return position;
    }

    internal float CenterZ(float x)
    {
        int section = FindSection(x, out float fraction);
        return Mathf.Lerp(samples[section].z, samples[section + 1].z, fraction);
    }

    float DistanceAt(float x)
    {
        int section = FindSection(x, out float fraction);
        return (section + fraction) * sampleSpacing;
    }

    int FindSection(float x, out float fraction)
    {
        int low = 0;
        int high = samples.Length - 1;
        while (high - low > 1)
        {
            int middle = (low + high) / 2;
            if (samples[middle].x <= x)
                low = middle;
            else
                high = middle;
        }
        fraction = Mathf.InverseLerp(samples[low].x, samples[high].x, x);
        return low;
    }
}
