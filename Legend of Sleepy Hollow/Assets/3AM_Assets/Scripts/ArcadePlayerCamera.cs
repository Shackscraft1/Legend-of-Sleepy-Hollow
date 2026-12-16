using UnityEngine;

[DefaultExecutionOrder(-50)]
public class ArcadePlayerCamera : MonoBehaviour
{
    [SerializeField] private Rigidbody body;
    [SerializeField] private Transform head;
    private CameraMouseLock cameraInput;
    private float pitch;

    private void Awake()
    {
        cameraInput = GetComponent<CameraMouseLock>();
    }

    private void Update()
    {
        Vector2 delta = cameraInput.LookDelta;
        if (delta.x != 0f)
            body.rotation *= Quaternion.AngleAxis(delta.x, Vector3.up);

        if (delta.y == 0f) return;
        pitch = Mathf.Clamp(pitch - delta.y, -85f, 85f);
        // The flashlight follows the head. It must not run a second look controller.
        head.localRotation = transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
    }
}