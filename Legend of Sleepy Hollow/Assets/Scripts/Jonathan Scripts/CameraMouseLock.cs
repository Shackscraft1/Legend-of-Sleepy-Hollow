using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

// Sample once before either owner controller handles movement and aim.
[DefaultExecutionOrder(-100)]
public class CameraMouseLock : MonoBehaviour
{
    private const float DegreesPerPixel = 0.08f;
    private Canvas crosshair;
    private int lockedFrames;
#if UNITY_WEBGL && !UNITY_EDITOR
    private bool previousStickyLock;
#endif

    internal Vector2 LookDelta { get; private set; }
    internal bool Locked => lockedFrames > 0;

    private void Awake()
    {
        // Only the owner's camera is activated. A screen-space canvas keeps the
        // sight on the optical axis regardless of zoom, resolution or aspect.
        crosshair = new GameObject("Crosshair", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>();
        crosshair.enabled = false;
        crosshair.transform.SetParent(transform, false);
        crosshair.renderMode = RenderMode.ScreenSpaceOverlay;
        AddStroke(16, 4, Color.black);
        AddStroke(4, 16, Color.black);
        AddStroke(14, 2, Color.white);
        AddStroke(2, 14, Color.white);
    }

    private void AddStroke(float width, float height, Color color)
    {
        var image = new GameObject("Stroke", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        image.raycastTarget = false;
        image.color = color;
        RectTransform rect = image.rectTransform;
        rect.SetParent(crosshair.transform, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = new Vector2(width, height);
    }

    private void OnEnable()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        // Browser Esc can release the pointer without delivering a key event.
        previousStickyLock = WebGLInput.stickyCursorLock;
        WebGLInput.stickyCursorLock = false;
#endif
        crosshair.enabled = true;
        Cursor.lockState = CursorLockMode.Locked;
    }

    private void Release()
    {
        lockedFrames = 0;
        LookDelta = Vector2.zero;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    private void OnDisable()
    {
        crosshair.enabled = false;
        Release();
#if UNITY_WEBGL && !UNITY_EDITOR
        WebGLInput.stickyCursorLock = previousStickyLock;
#endif
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused && isActiveAndEnabled) Release();
    }

    private void Update()
    {
        LookDelta = Vector2.zero;
        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;
        if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
        {
            Release();
            return;
        }

        if (Cursor.lockState != CursorLockMode.Locked || mouse == null || !Application.isFocused)
        {
            lockedFrames = 0;
            Cursor.visible = true;
            bool click = mouse != null && mouse.leftButton.wasPressedThisFrame &&
                (EventSystem.current == null || !EventSystem.current.IsPointerOverGameObject());
            if (Application.isFocused && (click || (keyboard != null && keyboard.qKey.wasPressedThisFrame)))
                Cursor.lockState = CursorLockMode.Locked;
            return;
        }

        // Capture is asynchronous on the web. Wait for actual lock and drop
        // the first motion event even if the cursor warp arrives after idle frames.
        Vector2 pixels = mouse.delta.ReadValue();
        if (lockedFrames < 2)
        {
            if (lockedFrames == 0) Cursor.visible = false;
            lockedFrames++;
            return;
        }
        if (lockedFrames == 2)
        {
            if (pixels != Vector2.zero) lockedFrames++;
            return;
        }
        if (!float.IsFinite(pixels.x) || !float.IsFinite(pixels.y) || pixels.sqrMagnitude > 512f * 512f)
            return;

        LookDelta = Vector2.ClampMagnitude(pixels * DegreesPerPixel, 24f);
    }
}
