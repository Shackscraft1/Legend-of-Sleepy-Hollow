using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Unity.Profiling;
using UnityEngine.Rendering;

public class RoadMeshGeneratorStarter : MonoBehaviour
{
    public SplinePath splinePath;
    [Min(2)] public int rungs = 10;
    [Min(0f)] public float width = 3f;
    [Min(0f)] public float roadThickness;

    public List<Material> materials = new List<Material>(); // Material slot 0 is the main road. Each slot after 0 creates one more strip on both sides, using that slot's material
    [HideInInspector] public Material material; // material to use in case no material was assigned beforehand
    public List<float> bandWidths = new List<float>(); // List of widths for each band/road

    [Min(0f)] public float outerStripWidth = 5f;

    [Min(0.001f)] public float textureRepeatLength = 2f;
    public bool rebuildEveryFrame; // Now only rebuilds when something actually changed
    [SerializeField] bool _deferInitialBuild;

    internal bool InitialBuildFinished { get; private set; }
    internal bool HasMesh => _generatedMesh != null;

    static readonly ProfilerMarker BuildMarker = new("RoadMesh.Build");

    // Half-width from the spline center to the outside edge of all strips
    public float TotalHalfWidth => GetBandOuterEdgeOffset(MaterialBandCount - 1);
    public int BandCount => MaterialBandCount;

    MeshFilter _meshFilter;
    MeshRenderer _meshRenderer;
    Mesh _generatedMesh;

    // Buffers are kept between builds so a rebuild doesn't allocate
    readonly List<Vector3> _vertices = new List<Vector3>();
    readonly List<Vector2> _uvs = new List<Vector2>();
    List<int>[] _trianglesByBand = new List<int>[0];
    int[][] _segmentStartsByBand = new int[0][];
    Vector3[] _rungCenters = new Vector3[0];
    Vector3[] _rungRights = new Vector3[0];
    float[] _rungDistances = new float[0];
    Material[] _rendererMaterials = new Material[0];

    int _lastSignature;

    int MaterialBandCount => materials != null && materials.Count > 0 ? materials.Count : 1;

    // Returns the lateral distance from the spline center to a band's outer edge
    public float GetBandOuterEdgeOffset(int bandIndex)
    {
        int lastBand = Mathf.Clamp(bandIndex, 0, MaterialBandCount - 1);
        float edgeOffset = GetBandWidth(0) * 0.5f;

        for (int band = 1; band <= lastBand; band++)
            edgeOffset += GetBandWidth(band);

        return edgeOffset;
    }

    float GetBandWidth(int bandIndex)
    {
        float legacyWidth = bandIndex == 0 ? width : outerStripWidth;
        float value = bandWidths != null && bandIndex < bandWidths.Count ? bandWidths[bandIndex] : legacyWidth;

        return Mathf.Max(0f, value);
    }

    internal void GetRoadTopFrame(float parameter, out Vector3 center, out Vector3 tangent, out Vector3 side)
    {
        if (splinePath == null)
        {
            center = tangent = side = Vector3.zero;
            return;
        }

        center = splinePath.SamplePoint(parameter);
        tangent = splinePath.SampleTangent(parameter).normalized;
        side = Vector3.Cross(Vector3.up, tangent).normalized;
        if (side.sqrMagnitude < 0.001f)
            side = Vector3.right;
        center.y += Mathf.Max(0f, roadThickness);
    }

    IEnumerator Start()
    {
        if (_deferInitialBuild) yield return null;

        if (splinePath == null)
            splinePath = GetComponent<SplinePath>();

        _meshFilter = GetComponent<MeshFilter>();
        if (_meshFilter == null)
            _meshFilter = gameObject.AddComponent<MeshFilter>();

        _meshRenderer = GetComponent<MeshRenderer>();
        if (_meshRenderer == null)
            _meshRenderer = gameObject.AddComponent<MeshRenderer>();

        BuildRoadMesh();
        InitialBuildFinished = true;
    }

    void Update()
    {
        if (!rebuildEveryFrame || !InitialBuildFinished)
            return;

        // Checking a hash is far cheaper than rebuilding the mesh, so only rebuild on a real change
        if (ComputeSignature() != _lastSignature)
            BuildRoadMesh();
    }

    void OnDestroy()
    {
        if (_generatedMesh != null)
            Destroy(_generatedMesh);
    }

    // Hash of everything the mesh depends on
    int ComputeSignature()
    {
        unchecked
        {
            int hash = 17;
            hash = hash * 31 + rungs;
            hash = hash * 31 + width.GetHashCode();
            hash = hash * 31 + roadThickness.GetHashCode();
            hash = hash * 31 + outerStripWidth.GetHashCode();
            hash = hash * 31 + textureRepeatLength.GetHashCode();

            if (materials != null && materials.Count > 0)
            {
                hash = hash * 31 + materials.Count;

                for (int i = 0; i < materials.Count; i++)
                    hash = hash * 31 + (materials[i] != null ? materials[i].GetInstanceID() : 0);
            }
            else
            {
                hash = hash * 31 + (material != null ? material.GetInstanceID() : 0);
            }

            if (bandWidths != null)
            {
                for (int i = 0; i < bandWidths.Count; i++)
                    hash = hash * 31 + bandWidths[i].GetHashCode();
            }

            if (splinePath != null)
            {
                hash = hash * 31 + splinePath.samplesPerSegment;

                if (splinePath.points != null)
                {
                    for (int i = 0; i < splinePath.points.Length; i++)
                    {
                        Transform point = splinePath.points[i];
                        hash = hash * 31 + (point != null ? point.position.GetHashCode() : 0);
                    }
                }
            }

            return hash;
        }
    }

    void BuildRoadMesh()
    {
        using var _ = BuildMarker.Auto();
        if (splinePath == null)
        {
            Debug.LogError("RoadMeshGeneratorStarter needs a SplinePath reference.", this);
            return;
        }

        if (splinePath.points == null || splinePath.points.Length < 4 ||
            (splinePath.points.Length - 1) % 3 != 0)
        {
            Debug.LogError("SplinePath needs 3n + 1 control points before the road can be built.", this);
            return;
        }

        // Control points may have moved since SplinePath last built its lookup table
        splinePath.BuildDistanceTable();

        int rungCount = Mathf.Max(2, rungs);
        int bandCount = MaterialBandCount;
        float thickness = Mathf.Max(0f, roadThickness);

        // The mesh is stored in local space, so convert the world-up thickness offset too
        Vector3 localTopOffset = transform.InverseTransformVector(Vector3.up * thickness);

        float halfRoadWidth = GetBandWidth(0) * 0.5f;
        float uvRepeatLength = Mathf.Max(0.001f, textureRepeatLength);

        // Everything that depends only on the rung (not on the band or side) is worked out once here
        CacheRungData(rungCount);

        _vertices.Clear();
        _uvs.Clear();
        PrepareTriangleLists(bandCount);

        if (_segmentStartsByBand.Length != bandCount)
            _segmentStartsByBand = new int[bandCount][];

        for (int band = 0; band < bandCount; band++)
        {
            int sectionCount = band == 0 ? 1 : 2;

            if (_segmentStartsByBand[band] == null ||
                _segmentStartsByBand[band].Length != sectionCount)
            {
                _segmentStartsByBand[band] = new int[sectionCount];
            }
        }

        // One ribbon section per material: slot 0 is the main road; each later
        // slot adds a strip outside the previous strip on both sides
        for (int band = 0; band < bandCount; band++)
        {
            for (int sideIndex = 0; sideIndex < _segmentStartsByBand[band].Length; sideIndex++)
            {
                _segmentStartsByBand[band][sideIndex] = _vertices.Count;

                float leftOffset;
                float rightOffset;

                if (band == 0)
                {
                    leftOffset = -halfRoadWidth;
                    rightOffset = halfRoadWidth;
                }
                else
                {
                    float innerDistance = GetBandOuterEdgeOffset(band - 1);
                    float outerDistance = innerDistance + GetBandWidth(band);

                    if (sideIndex == 0)
                    {
                        leftOffset = -outerDistance;
                        rightOffset = -innerDistance;
                    }
                    else
                    {
                        leftOffset = innerDistance;
                        rightOffset = outerDistance;
                    }
                }

                for (int rung = 0; rung < rungCount; rung++)
                {
                    Vector3 centerPoint = _rungCenters[rung];
                    Vector3 right = _rungRights[rung];

                    Vector3 bottomLeft = centerPoint + right * leftOffset;
                    Vector3 bottomRight = centerPoint + right * rightOffset;
                    Vector3 topLeft = bottomLeft + localTopOffset;
                    Vector3 topRight = bottomRight + localTopOffset;

                    _vertices.Add(bottomLeft);
                    _vertices.Add(bottomRight);
                    _vertices.Add(topLeft);
                    _vertices.Add(topRight);

                    float v = _rungDistances[rung] / uvRepeatLength;
                    _uvs.Add(new Vector2(0f, v));
                    _uvs.Add(new Vector2(1f, v));
                    _uvs.Add(new Vector2(0f, v));
                    _uvs.Add(new Vector2(1f, v));
                }
            }
        }

        for (int band = 0; band < bandCount; band++)
        {
            List<int> triangles = _trianglesByBand[band];

            foreach (int segmentStart in _segmentStartsByBand[band])
            {
                for (int rung = 0; rung < rungCount - 1; rung++)
                {
                    int current = segmentStart + rung * 4;
                    int next = current + 4;

                    // Top surface for this material
                    AddQuad(triangles, current + 2, next + 2, current + 3, next + 3);

                    if (thickness > 0f)
                        AddQuad(triangles, current, current + 1, next, next + 1);
                }
            }
        }

        if (thickness > 0f)
        {
            int outerBand = bandCount - 1;
            List<int> outerTriangles = _trianglesByBand[outerBand];
            int leftOuterStart = _segmentStartsByBand[outerBand][0];
            int rightOuterStart = bandCount == 1 ? leftOuterStart : _segmentStartsByBand[outerBand][1];

            // Close the two outer side walls. Internal strip seams stay open so the generated surfaces join cleanly
            for (int rung = 0; rung < rungCount - 1; rung++)
            {
                int leftCurrent = leftOuterStart + rung * 4;
                int leftNext = leftCurrent + 4;
                int rightCurrent = rightOuterStart + rung * 4;
                int rightNext = rightCurrent + 4;

                AddQuad(outerTriangles, leftCurrent, leftNext, leftCurrent + 2, leftNext + 2);
                AddQuad(outerTriangles, rightCurrent + 1, rightCurrent + 3, rightNext + 1, rightNext + 3);
            }

            // End caps span the full width, from the far left edge to the far right
            int firstLeft = leftOuterStart;
            int firstRight = rightOuterStart + 1;
            int lastLeft = leftOuterStart + (rungCount - 1) * 4;
            int lastRight = rightOuterStart + (rungCount - 1) * 4 + 1;

            AddQuad(outerTriangles, firstLeft, firstLeft + 2, firstRight, firstRight + 2);
            AddQuad(outerTriangles, lastLeft, lastRight, lastLeft + 2, lastRight + 2);
        }

        // Reuse the same Mesh object instead of creating and destroying one per rebuild
        if (_generatedMesh == null)
        {
            _generatedMesh = new Mesh { name = "Generated Road Mesh" };
            _generatedMesh.MarkDynamic();
        }
        else
        {
            _generatedMesh.Clear();
        }

        _generatedMesh.indexFormat = _vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        _generatedMesh.subMeshCount = bandCount;
        _generatedMesh.SetVertices(_vertices);
        _generatedMesh.SetUVs(0, _uvs);

        for (int band = 0; band < bandCount; band++)
            _generatedMesh.SetTriangles(_trianglesByBand[band], band, false);

        _generatedMesh.RecalculateNormals();
        _generatedMesh.RecalculateBounds();

        if (_meshFilter.sharedMesh != _generatedMesh)
            _meshFilter.sharedMesh = _generatedMesh;

        _meshRenderer.sharedMaterials = GetRendererMaterials(bandCount);
        _lastSignature = ComputeSignature();
    }

    void CacheRungData(int rungCount)
    {
        if (_rungCenters.Length != rungCount)
        {
            _rungCenters = new Vector3[rungCount];
            _rungRights = new Vector3[rungCount];
            _rungDistances = new float[rungCount];
        }

        float totalLength = splinePath.TotalLength;

        for (int rung = 0; rung < rungCount; rung++)
        {
            float fraction = rung / (float)(rungCount - 1);
            float distance = totalLength * fraction;
            float u = splinePath.ParameterAtDistance(distance);
            Vector3 centerPoint = splinePath.SamplePoint(u);
            Vector3 tangent = splinePath.SampleTangent(u).normalized;
            Vector3 right = Vector3.Cross(Vector3.up, tangent).normalized;

            // Spline samples are world-space, but mesh vertices are local-space
            // Convert them so the road object's transform is applied only once
            _rungCenters[rung] = transform.InverseTransformPoint(centerPoint);
            _rungRights[rung] = transform.InverseTransformVector(right);
            _rungDistances[rung] = distance;
        }
    }

    void PrepareTriangleLists(int bandCount)
    {
        if (_trianglesByBand.Length != bandCount)
        {
            _trianglesByBand = new List<int>[bandCount];

            for (int band = 0; band < bandCount; band++)
                _trianglesByBand[band] = new List<int>();
        }
        else
        {
            for (int band = 0; band < bandCount; band++)
                _trianglesByBand[band].Clear();
        }
    }

    Material[] GetRendererMaterials(int count)
    {
        if (_rendererMaterials.Length != count)
            _rendererMaterials = new Material[count];

        if (materials != null && materials.Count > 0)
        {
            for (int i = 0; i < count; i++)
                _rendererMaterials[i] = i < materials.Count ? materials[i] : null;
        }
        else
        {
            _rendererMaterials[0] = material;
        }

        return _rendererMaterials;
    }

    static void AddQuad(List<int> triangles, int a, int b, int c, int d)
    {
        triangles.Add(a);
        triangles.Add(b);
        triangles.Add(c);
        triangles.Add(b);
        triangles.Add(d);
        triangles.Add(c);
    }
}