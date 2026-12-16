using TMPro;
using UnityEngine;

[RequireComponent(typeof(BoxCollider))]
public class FinishLineTrigger : MonoBehaviour
{
    [SerializeField] TMP_Text finishLineText;
    [SerializeField] AudioSource finishLineSound;
    Matrix4x4 worldToGate;
    Vector3 center;
    Vector3 halfSize;

    internal float FinishX { get; private set; }

    void Awake()
    {
        BoxCollider gate = GetComponent<BoxCollider>();
        worldToGate = gate.transform.worldToLocalMatrix;
        center = gate.center;
        halfSize = gate.size * 0.5f;
        FinishX = gate.transform.TransformPoint(center).x;
    }

    internal bool CrossedForward(Vector3 previous, Vector3 current)
    {
        Vector3 from = worldToGate.MultiplyPoint3x4(previous) - center;
        Vector3 to = worldToGate.MultiplyPoint3x4(current) - center;
        if (from.x >= 0f || to.x < 0f)
            return false;

        Vector3 crossing = Vector3.LerpUnclamped(from, to, -from.x / (to.x - from.x));
        return Mathf.Abs(crossing.y) <= halfSize.y && Mathf.Abs(crossing.z) <= halfSize.z;
    }

    internal void ShowResult(int score)
    {
        if (finishLineText == null) return;
        finishLineText.gameObject.SetActive(score != PlaneController.Racing);
        if (score == PlaneController.Racing)
            return;
        finishLineText.text = score == 100 ? "Finished • 100 points" : $"DNF • {score}% progress";
        if (score == 100)
            finishLineSound.Play();
    }
}
