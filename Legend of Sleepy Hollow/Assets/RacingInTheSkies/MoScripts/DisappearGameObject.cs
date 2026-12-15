using System.Collections;
using UnityEngine;

public class DisappearGameObject : MonoBehaviour
{
    RacePylons race;
    int index;
    MeshRenderer visual;
    Collider hitbox;
    Coroutine reset;

    internal void Initialize(RacePylons manager, int slot, Mesh mesh, Material[] materials)
    {
        race = manager;
        index = slot;
        visual = GetComponent<MeshRenderer>();
        hitbox = GetComponent<Collider>();
        GetComponent<MeshFilter>().sharedMesh = mesh;
        visual.sharedMaterials = materials;
        visual.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    void OnCollisionEnter(Collision collision)
    {
        if (race == null || !race.IsServer || reset != null ||
            collision.gameObject.GetComponentInParent<PlaneController>() == null) return;
        SetVisible(false);
        race.SetHidden(index, true);
        reset = StartCoroutine(Restore());
    }

    IEnumerator Restore()
    {
        yield return new WaitForSeconds(3f);
        reset = null;
        SetVisible(true);
        race.SetHidden(index, false);
    }

    internal void ResetObstacle()
    {
        if (reset != null) StopCoroutine(reset);
        reset = null;
        SetVisible(true);
    }

    internal void SetVisible(bool visible)
    {
        visual.enabled = visible;
        hitbox.enabled = visible;
    }
}
