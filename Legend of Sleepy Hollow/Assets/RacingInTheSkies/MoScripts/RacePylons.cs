using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public sealed class RacePylons : NetworkBehaviour
{
    [SerializeField] Transform obstacleRoot;
    [SerializeField] Material marking;
    [SerializeField] Material fabric;
    [SerializeField] float[] edgeStations;

    // Append the edge markers after the 88 authored pylons so their network
    // slots stay stable. The two masks cover up to 128 markers.
    readonly NetworkVariable<ulong> hiddenLow = new();
    readonly NetworkVariable<ulong> hiddenHigh = new();
    DisappearGameObject[] pylons;
    Mesh pylonMesh;

    void Awake()
    {
        Transform template = obstacleRoot.GetChild(0);
        for (int i = 0; i < edgeStations.Length; i++)
            Instantiate(template, obstacleRoot).name = i % 2 == 0 ? "Left edge pylon" : "Right edge pylon";

        pylonMesh = BuildPylonMesh();
        var materials = new[] { marking, fabric };
        pylons = new DisappearGameObject[obstacleRoot.childCount];
        for (int i = 0; i < pylons.Length; i++)
        {
            pylons[i] = obstacleRoot.GetChild(i).GetComponent<DisappearGameObject>();
            pylons[i].Initialize(this, i, pylonMesh, materials);
        }
    }

    internal void PositionEdges(RaceCourse course, float halfWidth, float ceiling)
    {
        // Stations lie between the existing walls. Cover one boundary at all
        // altitudes, leaving the middle and opposite lane open at each one.
        int first = pylons.Length - edgeStations.Length;
        for (int i = 0; i < edgeStations.Length; i++)
        {
            float x = edgeStations[i];
            float side = i % 2 == 0 ? 1f : -1f;
            float z = course.CenterZ(x) + side * (halfWidth - 1.5f);
            Transform marker = pylons[first + i].transform;
            marker.SetPositionAndRotation(new Vector3(x, ceiling * 0.5f, z), Quaternion.identity);
            marker.localScale = new Vector3(5f, ceiling + 1f, 6.5f);
        }
    }

    public override void OnNetworkSpawn()
    {
        hiddenLow.OnValueChanged += ApplyLow;
        hiddenHigh.OnValueChanged += ApplyHigh;
        if (IsServer)
        {
            hiddenLow.Value = 0;
            hiddenHigh.Value = 0;
        }
        else
        {
            ApplyLow(0, hiddenLow.Value);
            ApplyHigh(0, hiddenHigh.Value);
        }
    }

    public override void OnNetworkDespawn()
    {
        hiddenLow.OnValueChanged -= ApplyLow;
        hiddenHigh.OnValueChanged -= ApplyHigh;
        foreach (DisappearGameObject pylon in pylons)
            if (pylon != null)
                pylon.ResetObstacle();
    }

    public override void OnDestroy()
    {
        if (pylonMesh != null)
            Destroy(pylonMesh);
        base.OnDestroy();
    }

    internal void SetHidden(int index, bool hidden)
    {
        if (!IsSpawned || !IsServer)
            return;
        NetworkVariable<ulong> group = index < 64 ? hiddenLow : hiddenHigh;
        ulong bit = 1UL << (index % 64);
        group.Value = hidden ? group.Value | bit : group.Value & ~bit;
    }

    void ApplyLow(ulong before, ulong after) => ApplyVisibility(0, before, after);
    void ApplyHigh(ulong before, ulong after) => ApplyVisibility(64, before, after);

    void ApplyVisibility(int first, ulong before, ulong after)
    {
        ulong changed = before ^ after;
        int count = Mathf.Min(64, pylons.Length - first);
        for (int i = 0; i < count && changed != 0; i++, changed >>= 1, after >>= 1)
            if ((changed & 1) != 0)
                pylons[first + i].SetVisible((after & 1) == 0);
    }

    static Mesh BuildPylonMesh()
    {
        // Chamfered, striped inflatable air-race markers, kept within the
        // original unit box. Flat panels share one mesh and two materials.
        var rings = new[] { (-0.5f, 0.48f), (-0.38f, 0.5f), (-0.10f, 0.5f),
            (0.13f, 0.49f), (0.40f, 0.47f), (0.5f, 0.42f) };
        var vertices = new List<Vector3>(208);
        var stripe = new List<int>(96);
        var body = new List<int>(192);
        const int sides = 8;

        for (int band = 0; band < rings.Length - 1; band++)
        {
            List<int> triangles = band == 2 ? stripe : body;
            for (int face = 0; face < sides; face++)
            {
                int next = (face + 1) % sides;
                int v = vertices.Count;
                vertices.Add(RingPoint(rings[band], face));
                vertices.Add(RingPoint(rings[band], next));
                vertices.Add(RingPoint(rings[band + 1], face));
                vertices.Add(RingPoint(rings[band + 1], next));
                triangles.Add(v);
                triangles.Add(v + 1);
                triangles.Add(v + 2);
                triangles.Add(v + 1);
                triangles.Add(v + 3);
                triangles.Add(v + 2);
            }
        }

        for (int side = 0; side < 2; side++)
        {
            var ring = side == 0 ? rings[0] : rings[^1];
            int v = vertices.Count;
            vertices.Add(new Vector3(0f, ring.Item1, 0f));
            for (int face = 0; face < sides; face++)
                vertices.Add(RingPoint(ring, face));
            for (int face = 0; face < sides; face++)
            {
                int a = v + face + 1;
                int b = v + (face + 1) % sides + 1;
                body.Add(v);
                body.Add(side == 0 ? b : a);
                body.Add(side == 0 ? a : b);
            }
        }

        var mesh = new Mesh { name = "Striped air-race pylon", subMeshCount = 2 };
        mesh.SetVertices(vertices);
        mesh.SetTriangles(stripe, 0, false);
        mesh.SetTriangles(body, 1, false);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        mesh.UploadMeshData(true);
        return mesh;
    }

    static Vector3 RingPoint((float y, float radius) ring, int side)
    {
        float r = ring.radius;
        float c = r - 0.06f;
        return side switch
        {
            0 => new Vector3(-r, ring.y, -c),
            1 => new Vector3(-r, ring.y, c),
            2 => new Vector3(-c, ring.y, r),
            3 => new Vector3(c, ring.y, r),
            4 => new Vector3(r, ring.y, c),
            5 => new Vector3(r, ring.y, -c),
            6 => new Vector3(c, ring.y, -r),
            _ => new Vector3(-c, ring.y, -r),
        };
    }
}
