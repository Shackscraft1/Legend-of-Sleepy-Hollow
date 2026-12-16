using UnityEngine;

[RequireComponent(typeof(BoxCollider))]
public sealed class SpringCeilingSpikes : MonoBehaviour
{
    [SerializeField] Material spikeMaterial;
    const int SpikeCount = 5;
    Mesh _mesh;

    void Awake()
    {
        var box = GetComponent<BoxCollider>();
        Vector3 min = box.center - box.size * 0.5f;
        Vector3 max = box.center + box.size * 0.5f;
        float width = box.size.x / SpikeCount;
        var vertices = new Vector3[SpikeCount * 12];
        var triangles = new int[vertices.Length];

        // Each face has its own vertices so the orange teeth keep sharp edges.
        for (int i = 0; i < SpikeCount; i++)
        {
            float left = min.x + i * width;
            float right = left + width;
            var tip = new Vector3(left + width * 0.5f, min.y, box.center.z);
            var nearLeft = new Vector3(left, max.y, min.z);
            var nearRight = new Vector3(right, max.y, min.z);
            var farLeft = new Vector3(left, max.y, max.z);
            var farRight = new Vector3(right, max.y, max.z);
            int v = i * 12;
            vertices[v] = nearLeft;
            vertices[v + 1] = nearRight;
            vertices[v + 2] = tip;
            vertices[v + 3] = nearRight;
            vertices[v + 4] = farRight;
            vertices[v + 5] = tip;
            vertices[v + 6] = farRight;
            vertices[v + 7] = farLeft;
            vertices[v + 8] = tip;
            vertices[v + 9] = farLeft;
            vertices[v + 10] = nearLeft;
            vertices[v + 11] = tip;
        }
        for (int i = 0; i < triangles.Length; i++)
            triangles[i] = i;

        _mesh = new Mesh { name = "Ceiling Release Spikes", vertices = vertices, triangles = triangles };
        _mesh.RecalculateNormals();
        _mesh.UploadMeshData(true);
        gameObject.AddComponent<MeshFilter>().sharedMesh = _mesh;
        gameObject.AddComponent<MeshRenderer>().sharedMaterial = spikeMaterial;
    }

    void OnDestroy() => Destroy(_mesh);

    void OnTriggerEnter(Collider other) => Release(other);
    void OnTriggerStay(Collider other) => Release(other);

    static void Release(Collider other)
    {
        var player = other.GetComponentInParent<SpringPlayerMovementInput>();
        if (player == null || !player.IsServer || !player.IsSpawned || player.HasFinished || !player.IsGravityInverted)
            return;

        player.SetGravityInverted(false);
        Rigidbody body = player.Body;
        Vector3 velocity = body.linearVelocity;
        if (velocity.y > 0f)
            body.linearVelocity = new Vector3(velocity.x, 0f, velocity.z);
    }
}
