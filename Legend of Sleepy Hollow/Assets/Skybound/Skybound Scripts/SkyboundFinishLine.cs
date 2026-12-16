using TMPro;
using Unity.Netcode;
using UnityEngine;

public class SkyboundFinishLine : NetworkBehaviour
{
    [SerializeField] private Mesh unitCube;
    [SerializeField] private Material frame;
    [SerializeField] private Material checks;

    internal void BuildGate()
    {
        // Local +Z is the direction of travel; the trigger's lower face sits
        // on the deck. All decoration is visual only, including the stripe.
        var trigger = GetComponent<BoxCollider>();
        float width = trigger.size.x;
        float height = trigger.size.y;
        Vector3 deck = trigger.center - Vector3.up * (height * 0.5f);
        var navy = new MaterialPropertyBlock();
        var gold = new MaterialPropertyBlock();
        navy.SetColor("_BaseColor", new Color32(32, 33, 65, 255));
        gold.SetColor("_BaseColor", new Color32(255, 173, 47, 255));

        for (int side = -1; side <= 1; side += 2)
        {
            Vector3 foot = deck + Vector3.right * (width * 0.5f * side);
            Block("Tower", foot + Vector3.up * (height * 0.5f), new Vector3(0.55f, height, 0.65f), navy);
            Block("Plinth", foot + Vector3.up * 0.36f, new Vector3(0.95f, 0.72f, 1f), navy);
            Block("Gold collar", foot + Vector3.up * 0.8f, new Vector3(0.8f, 0.16f, 0.85f), gold);
            Block("Gold inlay", foot + new Vector3(0f, height * 0.5f, -0.34f),
                new Vector3(0.12f, height - 2.2f, 0.04f), gold);
        }

        // The existing finish texture is tiled to 20 columns by two rows.
        Block("Finish stripe", deck + Vector3.up * 0.015f, new Vector3(width, width * 0.1f, 0.03f))
            .localRotation = Quaternion.Euler(90f, 0f, 0f);
        float span = width + 0.9f;
        float bandHeight = span * 0.1f;
        Vector3 beam = deck + Vector3.up * (height + bandHeight * 0.5f);
        Block("Checkered gantry", beam, new Vector3(span, bandHeight, 0.65f));
        Vector3 rail = new Vector3(span + 0.12f, 0.14f, 0.78f);
        Block("Lower trim", beam - Vector3.up * (bandHeight * 0.5f), rail, gold);
        Block("Upper trim", beam + Vector3.up * (bandHeight * 0.5f), rail, gold);
        Block("Sign rim", beam + Vector3.back * 0.4f, new Vector3(5.3f, 1.85f, 0.22f), gold);
        Block("Sign face", beam + Vector3.back * 0.54f, new Vector3(5.07f, 1.62f, 0.1f), navy);

        var label = new GameObject("Finish sign", typeof(RectTransform), typeof(TextMeshPro));
        label.transform.SetParent(transform, false);
        label.transform.localPosition = beam + Vector3.back * 0.62f;
        var text = label.GetComponent<TextMeshPro>();
        text.rectTransform.sizeDelta = new Vector2(5f, 1.6f);
        text.alignment = TextAlignmentOptions.Center;
        text.fontStyle = FontStyles.Bold | FontStyles.Italic;
        text.fontSize = 12f;
        text.color = new Color32(255, 245, 208, 255);
        text.text = "FINISH";
        text.ForceMeshUpdate();
    }

    private Transform Block(string part, Vector3 position, Vector3 size, MaterialPropertyBlock tint = null)
    {
        var block = new GameObject(part);
        block.transform.SetParent(transform, false);
        block.transform.localPosition = position;
        block.transform.localScale = size;
        block.AddComponent<MeshFilter>().sharedMesh = unitCube;
        var visual = block.AddComponent<MeshRenderer>();
        visual.sharedMaterial = tint == null ? checks : frame;
        if (tint != null) visual.SetPropertyBlock(tint);
        return block.transform;
    }

    private void OnTriggerEnter(Collider other)
    {
        if (other.TryGetComponent(out SkyboundPlayerController player))
            SkyboundGamemanager.Instance?.RegisterFinish(this, player);
    }
}