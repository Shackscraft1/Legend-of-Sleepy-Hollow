using System.Collections;
using TMPro;
using UnityEngine;

public class LoaderCallback : MonoBehaviour
{
    [SerializeField] TMP_Text _loadingText;

    string _stage;
    int _percent = -1;

    IEnumerator Start()
    {
        if (!Loader.AttachView(this)) yield break;

        // This component lives on the root overlay Canvas. Do not keep the loading camera,
        // EventSystem or other scene objects alive alongside the destination.
        DontDestroyOnLoad(gameObject);
        yield return Loader.LoadTarget(this);
        Loader.ReleaseView(this);
        Destroy(gameObject);
    }

    void OnDestroy() => Loader.ReleaseView(this);

    internal void ShowLoading(string scene, int percent) => Show("LOADING", scene, percent);
    internal void ShowPreparing(string scene, int percent) => Show("PREPARING", scene, percent);

    void Show(string stage, string scene, int percent)
    {
        if (stage == _stage && percent == _percent) return;
        _stage = stage;
        _percent = percent;
        _loadingText.text = $"{stage} {scene}... {percent}%";
    }
}
