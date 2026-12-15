using UnityEngine;

public sealed class RaceCourse : MonoBehaviour
{
    [SerializeField] SplinePath path;
    [SerializeField] Transform startLine;
    [SerializeField] FinishLineTrigger finishLine;
    [SerializeField, Min(1)] float flightHalfWidth = 10.75f;
    [SerializeField, Min(1)] float flightCeiling = 15f;

    Vector3[] samples;
    float sampleSpacing;
    float startDistance;
    float finishDistance;
    float lastFlightX;

    void Start()
    {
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
        int section = FindSection(position.x, out float fraction);
        float centerZ = Mathf.Lerp(samples[section].z, samples[section + 1].z, fraction);
        position.z = Mathf.Clamp(position.z, centerZ - flightHalfWidth, centerZ + flightHalfWidth);
        position.y = Mathf.Clamp(position.y, 0.9f, flightCeiling);
        return position;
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
