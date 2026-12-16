using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

[RequireComponent(typeof(Camera), typeof(UniversalAdditionalCameraData))]
public sealed class MazeCurseView : MonoBehaviour
{
    static int _nextRound;

    readonly MirrorPass _mirrorPass = new();
    Camera _camera;
    UniversalAdditionalCameraData _cameraData;
    Quaternion _authoredRotation;
    Vector3 _screenRight;
    Vector3 _screenUp;

    internal bool IsMirrored { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetRoundSequence() => _nextRound = 1;

    void Awake()
    {
        _camera = GetComponent<Camera>();
        _cameraData = GetComponent<UniversalAdditionalCameraData>();
        _authoredRotation = transform.rotation;
        ApplyView(0, false);
    }

    void OnDisable() => ResetView();

    internal void BeginRound(int startingCorner)
    {
        // Four distinct camera headings by spawn slot. Over eight rounds each slot
        // sees all four quarter turns both with and without the reflection.
        int round = _nextRound;
        _nextRound = (round + 1) & 7;
        ApplyView((startingCorner + round) & 3, ((startingCorner + (round >> 2)) & 1) != 0);
    }

    internal void ResetView() => ApplyView(0, false);

    internal Vector3 ToWorldMotion(Vector2 input) => _screenRight * input.x + _screenUp * input.y;

    void ApplyView(int quarterTurns, bool mirrored)
    {
        if (IsMirrored != mirrored)
        {
            if (mirrored)
                RenderPipelineManager.beginCameraRendering += EnqueueMirror;
            else
                RenderPipelineManager.beginCameraRendering -= EnqueueMirror;
        }

        IsMirrored = mirrored;
        Quaternion rotation = Quaternion.AngleAxis(90f * quarterTurns, Vector3.up) * _authoredRotation;
        transform.rotation = rotation;
        _screenRight = rotation * (mirrored ? Vector3.left : Vector3.right);
        _screenUp = rotation * Vector3.up;
        _screenRight.y = _screenUp.y = 0f;
    }

    void EnqueueMirror(ScriptableRenderContext context, Camera camera)
    {
        if (camera == _camera)
            _cameraData.scriptableRenderer.EnqueuePass(_mirrorPass);
    }

    sealed class MirrorPass : ScriptableRenderPass
    {
        internal MirrorPass()
        {
            // Flip only the final world image, after temporal AA but before the
            // overlay HUD. This leaves winding, shadows and camera culling intact.
            renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
            requiresIntermediateTexture = true;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            TextureHandle source = resources.activeColorTexture;
            TextureDesc descriptor = graph.GetTextureDesc(source);
            descriptor.name = "Maze Curse Color";
            descriptor.clearBuffer = false;
            TextureHandle reflected = graph.CreateTexture(descriptor);
            // Do not bake the build machine's absolute CallerFilePath into the player.
            graph.AddBlitPass(source, reflected, new Vector2(-1f, 1f), Vector2.right,
                passName: "Maze Curse Mirror", file: "MazeCurseView.cs");
            resources.cameraColor = reflected;
        }
    }
}
