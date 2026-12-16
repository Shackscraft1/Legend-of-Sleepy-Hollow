using UnityEngine;
using Unity.Cinemachine;
using UnityEngine.InputSystem;

public class Zoomcam : MonoBehaviour
{
    private CinemachineCamera cam;

    public float zoomSpeed = 5f;
    public float minFOV = 30f;
    public float maxFOV = 70f;

    void Start()
    {
        cam = GetComponentInChildren<CinemachineCamera>(true);
    }

    void Update()
    {
        if (Cursor.lockState != CursorLockMode.Locked || Mouse.current == null || cam == null)
            return;
        float scroll = Mouse.current.scroll.ReadValue().y;
        if (!float.IsFinite(scroll) || scroll == 0f)
            return;
        var lens = cam.Lens;
        float step = Mathf.Clamp(scroll, -1f, 1f) * zoomSpeed;
        lens.FieldOfView = Mathf.Clamp(lens.FieldOfView - step, minFOV, maxFOV);
        cam.Lens = lens;
    }
}
