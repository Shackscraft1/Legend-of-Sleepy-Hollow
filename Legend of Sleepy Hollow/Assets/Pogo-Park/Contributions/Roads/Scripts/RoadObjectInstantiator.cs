using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Unity.Profiling;

// Places one prefab per material band at regular distances along a SplinePath
// Each prefab is positioned relative to its band's outside edge
//
// Performance note: when the road changes, existing instances are moved to their
// new positions instead of being destroyed and instantiated again. Instances are
// only created or destroyed when the number of objects (or the prefab at a slot) changes.
public class RoadObjectInstantiator : MonoBehaviour
{
    [SerializeField] SplinePath _splinePath;
    [SerializeField] RoadMeshGeneratorStarter _roadMesh;
    public GameObject[] objectsToInstantiate;

    [Header("Placement")]
    [SerializeField, HideInInspector, Min(0)] int _objectCount = 1;
    [SerializeField, HideInInspector, Min(0f)] float _spacing = 5f;
    [SerializeField, HideInInspector, Min(0f)] float _startDistance = 1.75f;
    [SerializeField, Min(1)] int _instancesPerFrame = 10; // Number of spawned objects to create before continuing next frame
    [SerializeField, Min(0)] float _creationBudgetMs; // 0 uses only the instance limit
    [SerializeField] bool _alignToRoad = true;
    [SerializeField] bool _rebuildEveryFrame;

    [Header("Placement By Row")]
    [SerializeField, Min(0)] int[] _objectCountsByRow = new int[0]; // Number of objects to create in each prefab row
    [SerializeField, Min(0f)] float[] _startDistancesByRow = new float[0]; // Starting distance for each prefab row
    [SerializeField, Min(0f)] float[] _spacingsByRow = new float[0]; // Distance between objects in each prefab row
    [SerializeField] bool[] _randomizeYRotationByRow = new bool[0]; // Randomizes each object's Y rotation by up to 35 degrees

    [Header("Band Placement")]
    [SerializeField] float[] _bandInsets = new float[0]; // Inset for each band. Positive values move objects inward from the road edge, negative values place them outside the edge
    [SerializeField, HideInInspector] float _edgeInset = -1f;
    [SerializeField] bool _useLeftEdge;
    [SerializeField] bool _spawnOnBothSides;
    [SerializeField] bool[] _faceOppositeSideInwardByRow = new bool[0]; // One option per object row; rotates that row on the opposite side by 180 degrees

    [Header("Generated Objects")]
    [SerializeField] Transform _objectsParent;
    [SerializeField, HideInInspector] Transform _generatedObjects;

    struct Placement
    {
        public GameObject prefab;
        public Vector3 position;
        public Quaternion rotation;
    }

    // Reused every rebuild so no garbage is made
    readonly List<Placement> _placements = new List<Placement>();
    readonly List<Transform> _spawned = new List<Transform>();
    readonly List<GameObject> _spawnedPrefabs = new List<GameObject>();

    internal bool InitialBuildFinished { get; private set; }
    internal bool InitialBuildSucceeded { get; private set; }
    internal int PlannedCount => _placements.Count;
    internal int SpawnedCount => _spawned.Count;

    static readonly ProfilerMarker CollectMarker = new("RoadProps.Collect");
    static readonly ProfilerMarker InstantiateMarker = new("RoadProps.Instantiate");
    bool _needsRefresh = true;
    bool _clearedLeftovers;
    int _lastSettingsHash;
    int _rebuildSettingsHash;
    Coroutine _rebuildCoroutine;

    void OnValidate()
    {
        ResizeBandSettings();

        if (Application.isPlaying)
            _needsRefresh = true;
    }

    void ResizeBandSettings()
    {
        int rowCount = objectsToInstantiate != null ? objectsToInstantiate.Length : 0;

        ResizeIntArray(ref _objectCountsByRow, rowCount, _objectCount);
        ResizeFloatArray(ref _bandInsets, rowCount, _edgeInset);
        ResizeFloatArray(ref _startDistancesByRow, rowCount, _startDistance);
        ResizeFloatArray(ref _spacingsByRow, rowCount, _spacing);
        ResizeBoolArray(ref _faceOppositeSideInwardByRow, rowCount);
        ResizeBoolArray(ref _randomizeYRotationByRow, rowCount);
    }

    void ResizeIntArray(ref int[] values, int size, int defaultValue)
    {
        if (values == null)
            values = new int[0];

        int oldSize = values.Length;
        if (oldSize == size)
            return;

        Array.Resize(ref values, size);
        for (int i = oldSize; i < size; i++)
            values[i] = defaultValue;
    }

    void ResizeFloatArray(ref float[] values, int size, float defaultValue)
    {
        if (values == null)
            values = new float[0];

        int oldSize = values.Length;
        if (oldSize == size)
            return;

        Array.Resize(ref values, size);
        for (int i = oldSize; i < size; i++)
            values[i] = defaultValue;
    }

    void ResizeBoolArray(ref bool[] values, int size)
    {
        if (values == null)
            values = new bool[0];

        if (values.Length != size)
            Array.Resize(ref values, size);
    }

    void Start()
    {
        ResolveReferences();
        _needsRefresh = true;
        RefreshIfNeeded();
    }

    void OnDisable()
    {
        if (_rebuildCoroutine != null)
        {
            StopCoroutine(_rebuildCoroutine);
            _rebuildCoroutine = null;
            _needsRefresh = true;
        }
    }

    void Update()
    {
        // The road's own checkbox should keep its roadside objects in sync too
        bool refreshWhileEditing = _rebuildEveryFrame || (_roadMesh != null && _roadMesh.rebuildEveryFrame);

        if (refreshWhileEditing && SettingsHash() != _lastSettingsHash)
            _needsRefresh = true;

        if (_needsRefresh) RefreshIfNeeded();
    }

    void ResolveReferences()
    {
        if (_splinePath == null)
            _splinePath = GetComponent<SplinePath>();

        if (_roadMesh == null)
            _roadMesh = GetComponent<RoadMeshGeneratorStarter>();
    }

    void RefreshIfNeeded()
    {
        if (_rebuildCoroutine != null)
        {
            int currentSettingsHash = SettingsHash();
            if (currentSettingsHash != _rebuildSettingsHash)
            {
                StopCoroutine(_rebuildCoroutine);
                _rebuildCoroutine = null;
                _needsRefresh = true;
            }
            else
            {
                _needsRefresh = false;
                return;
            }
        }

        if (!_needsRefresh)
            return;

        _needsRefresh = false;
        _rebuildSettingsHash = SettingsHash();
        _rebuildCoroutine = StartCoroutine(RebuildObjectsOverFrames());
    }

    IEnumerator RebuildObjectsOverFrames()
    {
        yield return RebuildObjectsRoutine();
        _lastSettingsHash = SettingsHash();
        // Let StartCoroutine return its handle before this routine can finish
        yield return null;
        _rebuildCoroutine = null;
    }

    IEnumerator RebuildObjectsRoutine()
    {
        ResolveReferences();
        ResizeBandSettings();
        EnsureGeneratedObjectsParent();
        yield return ClearLeftoversOverFrames();

        // Work out where everything should go first, then move/create/destroy to match
        _placements.Clear();
        if (CollectPlacements())
        {
            yield return ApplyPlacementsOverFrames();
            InitialBuildSucceeded = true;
        }

        InitialBuildFinished = true;
    }

    // Fills _placements. Invalid setup leaves the currently spawned objects in place.
    bool CollectPlacements()
    {
        using var _ = CollectMarker.Auto();
        if (_splinePath == null)
        {
            Debug.LogError("RoadObjectInstantiator needs a SplinePath reference.", this);
            return false;
        }

        if (objectsToInstantiate == null || objectsToInstantiate.Length == 0)
        {
            _placements.Clear();
            return true;
        }

        if (_splinePath.points == null || _splinePath.points.Length < 4 ||
            (_splinePath.points.Length - 1) % 3 != 0)
        {
            Debug.LogError("SplinePath needs 3n + 1 control points before objects can be placed.", this);
            return false;
        }

        // The distance lookup must be rebuilt after control points move so the
        // placement distances continue to match the current curve
        _splinePath.BuildDistanceTable();
        float pathLength = _splinePath.TotalLength;

        if (_roadMesh == null)
        {
            Debug.LogError("Assign the RoadMeshGeneratorStarter so each object can be placed relative to its material band.", this);
            return false;
        }

        if (objectsToInstantiate.Length > _roadMesh.BandCount)
        {
            Debug.LogWarning("There are more object prefabs than road material bands. Add matching material bands or remove the extra prefabs.", this);
            return false;
        }

        for (int bandIndex = 0; bandIndex < objectsToInstantiate.Length; bandIndex++)
        {
            GameObject prefab = objectsToInstantiate[bandIndex];
            if (prefab == null)
                continue;

            int rowObjectCount = _objectCountsByRow[bandIndex];
            if (rowObjectCount <= 0)
                continue;

            int spawnedInRow = 0;
            float rowStartDistance = _startDistancesByRow[bandIndex];
            float rowSpacing = _spacingsByRow[bandIndex];

            // These only depend on the row, so they are worked out once per row
            float inset = _bandInsets != null && bandIndex < _bandInsets.Length ? _bandInsets[bandIndex] : _edgeInset;
            float offset = Mathf.Max(0f, _roadMesh.GetBandOuterEdgeOffset(bandIndex) - inset);
            // Keep the prefab root's authored Y offset; Instantiate's position argument otherwise replaces it
            Transform prefabTransform = prefab.transform;
            float prefabHeightOffset = prefabTransform.localPosition.y;
            Quaternion prefabLocalRotation = prefabTransform.localRotation;
            Quaternion prefabWorldRotation = prefabTransform.rotation;
            bool randomizeYRotation = _randomizeYRotationByRow[bandIndex];
            bool faceInwardOnOppositeSide = _faceOppositeSideInwardByRow != null && bandIndex < _faceOppositeSideInwardByRow.Length && _faceOppositeSideInwardByRow[bandIndex];

            for (int objectIndex = 0; objectIndex < rowObjectCount; objectIndex++)
            {
                float distance = rowStartDistance + objectIndex * rowSpacing;
                if (distance > pathLength)
                {
                    Debug.LogWarning($"Only spawned {spawnedInRow} instances for object row {bandIndex + 1}; its count and spacing exceed the spline length.", this);
                    break;
                }

                float parameter = _splinePath.ParameterAtDistance(distance);
                _roadMesh.GetRoadTopFrame(parameter, out Vector3 center, out Vector3 tangent, out Vector3 side);
                if (_roadMesh.splinePath != _splinePath)
                    tangent = _splinePath.SampleTangent(parameter).normalized;
                center.y += prefabHeightOffset;
                Vector3 lateral = side * offset;
                Quaternion roadRotation = tangent.sqrMagnitude > 0.001f ? Quaternion.LookRotation(tangent, Vector3.up) : Quaternion.identity;

                // Apply the prefab's rotation as an offset after aligning it to the road
                Quaternion rotation = _alignToRoad ? roadRotation * prefabLocalRotation : prefabWorldRotation;

                if (_spawnOnBothSides)
                {
                    Vector3 rightSidePosition = center + lateral;
                    Vector3 leftSidePosition = center - lateral;
                    Quaternion oppositeSideRotation = faceInwardOnOppositeSide ? Quaternion.AngleAxis(180f, Vector3.up) * rotation : rotation;

                    Quaternion rightRotation = AddRandomYRotation(rotation, randomizeYRotation, bandIndex, objectIndex, 0);
                    oppositeSideRotation = AddRandomYRotation(oppositeSideRotation, randomizeYRotation, bandIndex, objectIndex, 1);

                    _placements.Add(new Placement { prefab = prefab, position = rightSidePosition, rotation = rightRotation });
                    _placements.Add(new Placement { prefab = prefab, position = leftSidePosition, rotation = oppositeSideRotation });
                    spawnedInRow += 2;
                }
                else
                {
                    Vector3 position = _useLeftEdge ? center - lateral : center + lateral;
                    rotation = AddRandomYRotation(rotation, randomizeYRotation, bandIndex, objectIndex, _useLeftEdge ? 1 : 0);
                    _placements.Add(new Placement { prefab = prefab, position = position, rotation = rotation });
                    spawnedInRow++;
                }
            }
        }

        return true;
    }

    // Moves existing objects immediately and spreads creation or removal across frames
    IEnumerator ApplyPlacementsOverFrames()
    {
        int wanted = _placements.Count;
        int batchSize = Mathf.Max(1, _instancesPerFrame);
        int processedThisFrame = 0;
        int sharedCount = Mathf.Min(_spawned.Count, wanted);

        // Move existing instances immediately so road edits stay in sync while the path changes
        for (int i = 0; i < sharedCount; i++)
        {
            Placement placement = _placements[i];

            if (_spawned[i] != null && _spawnedPrefabs[i] == placement.prefab)
            {
                _spawned[i].SetPositionAndRotation(placement.position, placement.rotation);
                continue;
            }

            // Replace a slot only when its prefab changed or its instance was removed
            if (_spawned[i] != null)
                Destroy(_spawned[i].gameObject);

            Transform instance = InstantiatePlacement(placement);

            _spawned[i] = instance;
            _spawnedPrefabs[i] = placement.prefab;

            processedThisFrame++;
            if (processedThisFrame >= batchSize)
            {
                processedThisFrame = 0;
                yield return null;
            }
        }

        // Remove extra instances after all shared slots have been repositioned
        for (int i = _spawned.Count - 1; i >= wanted; i--)
        {
            if (_spawned[i] != null)
                Destroy(_spawned[i].gameObject);

            _spawned.RemoveAt(i);
            _spawnedPrefabs.RemoveAt(i);

            processedThisFrame++;
            if (processedThisFrame >= batchSize)
            {
                processedThisFrame = 0;
                yield return null;
            }
        }

        // Create any remaining instances, spreading those costly operations across frames
        if (_spawned.Capacity < wanted) _spawned.Capacity = wanted;
        if (_spawnedPrefabs.Capacity < wanted) _spawnedPrefabs.Capacity = wanted;
        double deadline = CreationDeadline();
        for (int i = _spawned.Count; i < wanted; i++)
        {
            Placement placement = _placements[i];
            Transform instance = InstantiatePlacement(placement);

            _spawned.Add(instance);
            _spawnedPrefabs.Add(placement.prefab);

            processedThisFrame++;
            if (i + 1 < wanted && (processedThisFrame >= batchSize ||
                (_creationBudgetMs > 0 && Time.realtimeSinceStartupAsDouble >= deadline)))
            {
                processedThisFrame = 0;
                yield return null;
                deadline = CreationDeadline();
            }
        }
    }

    double CreationDeadline() => _creationBudgetMs > 0
        ? Time.realtimeSinceStartupAsDouble + _creationBudgetMs * 0.001
        : 0;

    Transform InstantiatePlacement(Placement placement)
    {
        using var _ = InstantiateMarker.Auto();
        return Instantiate(placement.prefab, placement.position, placement.rotation, _generatedObjects).transform;
    }

    Quaternion AddRandomYRotation(Quaternion rotation, bool enabled, int rowIndex, int objectIndex, int sideIndex)
    {
        if (!enabled)
            return rotation;

        // Use stable per-instance random values so rebuilding the road does not reshuffle rotations
        unchecked
        {
            int seed = 17;
            seed = seed * 31 + rowIndex;
            seed = seed * 31 + objectIndex;
            seed = seed * 31 + sideIndex;
            System.Random random = new System.Random(seed);
            float angle = (float)(random.NextDouble() * 70.0 - 35.0);
            return Quaternion.AngleAxis(angle, Vector3.up) * rotation;
        }
    }

    void EnsureGeneratedObjectsParent()
    {
        // Keeping generated copies under this road object makes them follow it
        // when the road GameObject itself is moved
        Transform targetParent = _objectsParent != null ? _objectsParent : transform;
        if (_generatedObjects == null)
        {
            Transform existing = targetParent.Find("Generated Road Objects");
            if (existing != null)
                _generatedObjects = existing;
            else
            {
                GameObject container = new GameObject("Generated Road Objects");
                _generatedObjects = container.transform;
                _generatedObjects.SetParent(targetParent, false);
            }
        }
        else if (_generatedObjects.parent != targetParent)
        {
            _generatedObjects.SetParent(targetParent, false);
        }
    }

    // On the first build, remove anything left in the container from before (e.g. saved in the scene)
    // After that, the instantiator tracks its own instances and reuses them
    IEnumerator ClearLeftoversOverFrames()
    {
        if (_clearedLeftovers || _generatedObjects == null)
            yield break;

        int batchSize = Mathf.Max(1, _instancesPerFrame);
        int clearedThisFrame = 0;

        while (_generatedObjects.childCount > 0)
        {
            Transform child = _generatedObjects.GetChild(_generatedObjects.childCount - 1);
            child.SetParent(null);
            Destroy(child.gameObject);

            clearedThisFrame++;
            if (clearedThisFrame >= batchSize)
            {
                clearedThisFrame = 0;
                yield return null;
            }
        }

        _clearedLeftovers = true;
    }

    int SettingsHash()
    {
        unchecked
        {
            int hash = 17;
            hash = hash * 31 + (_splinePath != null ? _splinePath.GetInstanceID() : 0);
            hash = hash * 31 + (_roadMesh != null ? _roadMesh.GetInstanceID() : 0);
            hash = hash * 31 + _objectCount;
            hash = hash * 31 + _spacing.GetHashCode();
            hash = hash * 31 + _startDistance.GetHashCode();
            hash = hash * 31 + _instancesPerFrame;
            hash = hash * 31 + _creationBudgetMs.GetHashCode();
            hash = hash * 31 + _alignToRoad.GetHashCode();
            hash = hash * 31 + _rebuildEveryFrame.GetHashCode();
            hash = hash * 31 + _useLeftEdge.GetHashCode();
            hash = hash * 31 + _spawnOnBothSides.GetHashCode();
            hash = hash * 31 + _edgeInset.GetHashCode();
            hash = hash * 31 + (_objectsParent != null ? _objectsParent.GetInstanceID() : 0);

            if (_objectCountsByRow != null)
            {
                foreach (int objectCount in _objectCountsByRow)
                    hash = hash * 31 + objectCount;
            }

            if (_bandInsets != null)
            {
                foreach (float inset in _bandInsets)
                    hash = hash * 31 + inset.GetHashCode();
            }

            if (_faceOppositeSideInwardByRow != null)
            {
                foreach (bool faceInward in _faceOppositeSideInwardByRow)
                    hash = hash * 31 + faceInward.GetHashCode();
            }

            if (_startDistancesByRow != null)
            {
                foreach (float startDistance in _startDistancesByRow)
                    hash = hash * 31 + startDistance.GetHashCode();
            }

            if (_spacingsByRow != null)
            {
                foreach (float spacing in _spacingsByRow)
                    hash = hash * 31 + spacing.GetHashCode();
            }

            if (_randomizeYRotationByRow != null)
            {
                foreach (bool randomize in _randomizeYRotationByRow)
                    hash = hash * 31 + randomize.GetHashCode();
            }

            if (objectsToInstantiate != null)
            {
                foreach (GameObject prefab in objectsToInstantiate)
                {
                    hash = hash * 31 + (prefab != null ? prefab.GetInstanceID() : 0);
                    if (prefab != null)
                    {
                        hash = hash * 31 + prefab.transform.localPosition.GetHashCode();
                        hash = hash * 31 + prefab.transform.localRotation.GetHashCode();
                        hash = hash * 31 + prefab.transform.localScale.GetHashCode();
                    }
                }
            }

            if (_roadMesh != null)
            {
                hash = hash * 31 + _roadMesh.width.GetHashCode();
                hash = hash * 31 + _roadMesh.TotalHalfWidth.GetHashCode();
                hash = hash * 31 + _roadMesh.roadThickness.GetHashCode();
                hash = hash * 31 + _roadMesh.rebuildEveryFrame.GetHashCode();
                hash = hash * 31 + _roadMesh.BandCount;
                for (int band = 0; band < _roadMesh.BandCount; band++)
                    hash = hash * 31 + _roadMesh.GetBandOuterEdgeOffset(band).GetHashCode();
            }

            if (_splinePath != null)
            {
                hash = hash * 31 + _splinePath.samplesPerSegment;
                if (_splinePath.points != null)
                {
                    foreach (Transform point in _splinePath.points)
                        hash = hash * 31 + (point != null ? point.position.GetHashCode() : 0);
                }
            }

            return hash;
        }
    }
}
