using UnityEngine;

[RequireComponent(typeof(Renderer))]
public class CornerVisual : MonoBehaviour
{
    [SerializeField, Range(0, 3)]
    int _cornerIndex;

    [SerializeField]
    Material _reachedMaterial;

    Renderer _renderer;
    Material _unreachedMaterial;
    bool _isReached;

    internal int Index => _cornerIndex;

    void Awake()
    {
        _renderer = GetComponent<Renderer>();
        _unreachedMaterial = _renderer.sharedMaterial;
    }

    internal void ResetReached()
    {
        if (!_isReached)
            return;

        _renderer.sharedMaterial = _unreachedMaterial;
        _isReached = false;
    }

    internal bool SetReached()
    {
        if (_isReached)
            return false;

        if (_reachedMaterial == null)
        {
            Debug.LogError(
                $"Reached material is not assigned for maze corner {_cornerIndex}.",
                this
            );
            return false;
        }

        _renderer.sharedMaterial = _reachedMaterial;
        _isReached = true;
        return true;
    }
}
