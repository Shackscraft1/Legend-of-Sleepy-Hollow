using UnityEngine;
using UnityEngine.Rendering;

internal static class SkyboundBackdrop
{
    internal static Mesh Create(Transform parent, Bounds course, Material material)
    {
        const int sectors = 32;
        const int rings = 5;
        var vertices = new Vector3[rings * sectors];
        var triangles = new int[(rings - 1) * sectors * 6];
        for (int i = 0; i < sectors; i++)
        {
            float angle = i * (2f * Mathf.PI / sectors);
            float x = Mathf.Cos(angle), z = Mathf.Sin(angle);
            float ridge = Mathf.Cos(angle * 5f + 0.4f) * 9f + Mathf.Sin(angle * 11f) * 4f;
            float crest = Mathf.Sin(angle * 7f + 1.3f) * 15f + Mathf.Cos(angle * 3f) * 11f;
            SetVertex(0, 50f, -74f);
            SetVertex(1, 83f + ridge, -31f + ridge);
            SetVertex(2, 107f, -62f);
            SetVertex(3, 160f + crest, -16f + crest);
            SetVertex(4, 217f, -82f);

            void SetVertex(int ring, float clearance, float elevation)
            {
                vertices[ring * sectors + i] = new Vector3(
                    course.center.x + x * (course.extents.x + clearance), course.min.y + elevation,
                    course.center.z + z * (course.extents.z + clearance));
            }
        }

        int index = 0;
        for (int ring = 0; ring < rings - 1; ring++)
        {
            for (int i = 0; i < sectors; i++)
            {
                int start = ring * sectors + i;
                int next = ring * sectors + (i + 1) % sectors;
                triangles[index++] = start;
                triangles[index++] = next;
                triangles[index++] = start + sectors;
                triangles[index++] = next;
                triangles[index++] = next + sectors;
                triangles[index++] = start + sectors;
            }
        }

        var mesh = new Mesh { name = "Hollow ridgelines", vertices = vertices, triangles = triangles };
        mesh.RecalculateNormals();
        mesh.UploadMeshData(true);

        var landscape = new GameObject("Hollow ridgelines");
        landscape.transform.SetParent(parent, false);
        landscape.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = landscape.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        return mesh;
    }
}
