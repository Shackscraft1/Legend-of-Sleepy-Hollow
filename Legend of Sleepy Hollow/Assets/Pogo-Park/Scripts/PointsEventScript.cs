using UnityEngine;

// The finish flag reflects how many players have crossed.
[RequireComponent(typeof(Renderer))]
public class PointsEventScript : MonoBehaviour
{
    [SerializeField] RaceProgressTracker _raceProgressTracker;
    public Color defaultGlowColor = Color.red;
    public Color partiallyTriggeredGlowColor = new Color(1f, 0.55f, 0.05f, 1f);
    public Color triggeredGlowColor = Color.green;

    private Renderer cubeRenderer;
    private Material cubeMaterial;
    private Color currentGlowColor;
    private bool hasCurrentGlowColor;

    void Start()
    {
        // Get the cube's renderer and material
        cubeRenderer = GetComponent<Renderer>();
        cubeMaterial = cubeRenderer.material;

        if (_raceProgressTracker == null)
            _raceProgressTracker = FindFirstObjectByType<RaceProgressTracker>();

        // Enable emission keyword so glow works
        cubeMaterial.EnableKeyword("_EMISSION");

        // Set initial glow color
        SetGlow(defaultGlowColor);
    }

    void Update()
    {
        if (_raceProgressTracker == null)
            _raceProgressTracker = FindFirstObjectByType<RaceProgressTracker>();

        if (_raceProgressTracker == null)
            return;

        _raceProgressTracker.GetFinishCounts(
            out int totalPlayers,
            out int finishedPlayers);

        Color targetColor = defaultGlowColor;

        if (totalPlayers > 0 && finishedPlayers >= totalPlayers)
            targetColor = triggeredGlowColor;
        else if (finishedPlayers > 0)
            targetColor = partiallyTriggeredGlowColor;

        SetGlow(targetColor);
    }

    void SetGlow(Color glowColor)
    {
        if (hasCurrentGlowColor && currentGlowColor == glowColor)
            return;

        hasCurrentGlowColor = true;
        currentGlowColor = glowColor;
        cubeMaterial.SetColor("_EmissionColor", glowColor);
    }
}
