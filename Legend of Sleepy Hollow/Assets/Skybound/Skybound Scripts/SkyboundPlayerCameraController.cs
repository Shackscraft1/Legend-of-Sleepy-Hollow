using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Netcode;
using Unity.Cinemachine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using TMPro;

[DefaultExecutionOrder(-100)]
public class SkyboundPlayerCameraController : NetworkBehaviour
{
    [SerializeField] private CinemachineCamera cam;
    private CinemachineInputAxisController lookInput;
    private Button resumeButton;
    private Image menu;
    private bool localControls;
    private bool wasCursorLocked;
    private int resumeFrame = -1;

    internal bool GameplayInputBlocked => menu != null && menu.gameObject.activeSelf ||
        resumeFrame == Time.frameCount;

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        if (cam == null) TryGetComponent(out cam);
        if (!IsOwner)
        {
            if (cam != null) cam.gameObject.SetActive(false);
            enabled = false;
            return;
        }

        if (cam != null)
            cam.TryGetComponent(out lookInput);
        localControls = true;
        SetCursorLocked(true);
    }

    internal void ResetFollow()
    {
        if (cam != null) cam.PreviousStateIsValid = false;
    }

    public override void OnNetworkDespawn()
    {
        ReleaseLocalControls();
        base.OnNetworkDespawn();
    }

    private void OnDisable() => ReleaseLocalControls();

    private void ReleaseLocalControls()
    {
        if (!localControls) return;
        localControls = false;
        if (menu != null) Destroy(menu.gameObject);
        SetCursorLocked(false);
    }

    private void Update()
    {
        if (!localControls) return;
        if (lookInput != null && !lookInput.enabled && !GameplayInputBlocked)
            lookInput.enabled = true;

        bool locked = Cursor.lockState == CursorLockMode.Locked;
        bool lockReleased = wasCursorLocked && !locked && !GameplayInputBlocked;
        wasCursorLocked = locked;
        if (!lockReleased && Keyboard.current?.escapeKey.wasPressedThisFrame != true) return;
        if (menu != null && menu.gameObject.activeSelf)
            Resume();
        else
            OpenMenu();
    }

    private void OpenMenu()
    {
        if (menu == null)
        {
            var style = SkyboundGamemanager.Instance.RankingsText;
            var canvas = style.canvas != null ? style.canvas : style.GetComponentInParent<Canvas>(true);
            menu = Create<Image>(canvas.transform, "Skybound menu", new Vector2(620f, 310f), Vector2.zero);
            menu.color = new Color(0.055f, 0.105f, 0.145f, 0.98f);
            AddLabel(menu.transform, style.font, "Skybound", 52f, 92f, 590f);
            AddLabel(menu.transform, style.font, "The race clock keeps running.", 28f, 27f, 590f);
            AddLabel(menu.transform, style.font, "Esc to resume", 24f, -111f, 590f);

            var background = Create<Image>(menu.transform, "Resume race", new Vector2(278f, 64f),
                new Vector2(0f, -47f));
            resumeButton = background.gameObject.AddComponent<Button>();
            resumeButton.targetGraphic = background;
            var colors = resumeButton.colors;
            colors.normalColor = new Color(0.12f, 0.31f, 0.39f);
            colors.highlightedColor = colors.selectedColor = new Color(0.18f, 0.42f, 0.52f);
            colors.pressedColor = colors.normalColor;
            resumeButton.colors = colors;
            resumeButton.onClick.AddListener(Resume);
            AddLabel(background.transform, style.font, "Resume race", 32f, 0f, 270f);
        }

        menu.gameObject.SetActive(true);
        if (lookInput != null) lookInput.enabled = false;
        SetCursorLocked(false);
        wasCursorLocked = false;
        EventSystem.current?.SetSelectedGameObject(resumeButton.gameObject);
    }

    private void Resume()
    {
        if (EventSystem.current?.currentSelectedGameObject == resumeButton.gameObject)
            EventSystem.current.SetSelectedGameObject(null);
        menu.gameObject.SetActive(false);
        resumeFrame = Time.frameCount;
        SetCursorLocked(true);
    }

    private static T Create<T>(Transform parent, string name, Vector2 size, Vector2 position) where T : Graphic
    {
        var child = new GameObject(name, typeof(RectTransform), typeof(T));
        child.layer = parent.gameObject.layer;
        var rect = (RectTransform)child.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = size;
        rect.anchoredPosition = position;
        return child.GetComponent<T>();
    }

    private static void AddLabel(Transform parent, TMP_FontAsset font, string text, float size, float y, float width)
    {
        var label = Create<TextMeshProUGUI>(parent, text, new Vector2(width, size + 12f), new Vector2(0f, y));
        label.font = font;
        label.fontSize = size;
        label.alignment = TextAlignmentOptions.Center;
        label.raycastTarget = false;
        label.SetText(text);
    }

    private static void SetCursorLocked(bool locked)
    {
        Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
        Cursor.visible = !locked;
    }
}