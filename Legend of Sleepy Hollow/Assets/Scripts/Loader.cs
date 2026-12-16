using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class Loader
{
    const string LoadingSceneName = "LoadingScene";

    static string _targetSceneName;
    static bool _loading;
    static bool _prepared;

    static LoaderCallback _view;
    static readonly List<(MonoBehaviour owner, Func<float> progress)> Preparations = new();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetState()
    {
        _targetSceneName = null;
        _loading = false;
        _prepared = false;
        _view = null;
        Preparations.Clear();
    }

    public static bool CanLoad(string targetSceneName)
    {
        if (string.IsNullOrWhiteSpace(targetSceneName))
        {
            Debug.LogError("Cannot load a scene when the target scene name is empty.");
            return false;
        }

        if (targetSceneName == LoadingSceneName)
        {
            Debug.LogError($"'{LoadingSceneName}' is a transition scene and cannot be a load target.");
            return false;
        }

        if (!Application.CanStreamedLevelBeLoaded(targetSceneName))
        {
            Debug.LogError($"Target scene '{targetSceneName}' is missing from the Scene List.");
            return false;
        }

        if (!Application.CanStreamedLevelBeLoaded(LoadingSceneName))
        {
            Debug.LogError($"Loading scene '{LoadingSceneName}' is missing from the Scene List.");
            return false;
        }

        return true;
    }

    public static void Load(string targetSceneName)
    {
        if (!CanLoad(targetSceneName)) return;
        if (_loading)
        {
            Debug.LogWarning($"A scene transition to '{_targetSceneName}' is already in progress.");
            return;
        }

        _loading = true;
        _targetSceneName = targetSceneName;
        AsyncOperation operation = SceneManager.LoadSceneAsync(LoadingSceneName, LoadSceneMode.Single);
        if (operation == null)
        {
            ResetState();
            Debug.LogError($"Could not start loading scene '{LoadingSceneName}'.");
        }
    }

    internal static bool IsPreparing(Scene scene) => _loading && !_prepared && IsTarget(scene);

    static bool IsTarget(Scene scene) => scene.name == _targetSceneName ||
        scene.path == _targetSceneName || scene.path == _targetSceneName + ".unity";

    // Register in Awake, before sceneLoaded. A value of 1 means the local scene is ready.
    internal static void RegisterPreparation(MonoBehaviour owner, Func<float> progress)
    {
        if (IsPreparing(owner.gameObject.scene))
            Preparations.Add((owner, progress));
    }

    internal static bool AttachView(LoaderCallback view)
    {
        if (!_loading)
        {
            Debug.LogError("LoadingScene was opened without a target scene. Use Loader.Load(sceneName).");
            return false;
        }

        if (_view != null) return false;
        _view = view;
        return true;
    }

    internal static void ReleaseView(LoaderCallback view)
    {
        if (ReferenceEquals(_view, view)) ResetState();
    }

    internal static IEnumerator LoadTarget(LoaderCallback view)
    {
        string target = _targetSceneName;
        view.ShowLoading(target, 0);
        // Present the persistent view before asking Unity to deserialize the destination.
        yield return null;

        // Netcode and OverworldSessionHandoff depend on Single and its sceneLoaded event.
        AsyncOperation operation = SceneManager.LoadSceneAsync(target, LoadSceneMode.Single);
        if (operation == null)
        {
            Debug.LogError($"Could not start loading scene '{target}'.");
            yield break;
        }

        while (!operation.isDone)
        {
            view.ShowLoading(target, Mathf.Min(99, Mathf.FloorToInt(operation.progress * (100f / 0.9f))));
            yield return null;
        }

        Scene destination = SceneManager.GetActiveScene();
        if (!IsTarget(destination)) yield break;
        Debug.Log($"[SceneLoad] {destination.name}: activated under the loading view (frame {Time.frameCount}).");

        while (SceneManager.GetActiveScene() == destination)
        {
            float progress = 0;
            int count = 0;
            bool ready = true;
            foreach (var preparation in Preparations)
            {
                if (preparation.owner == null || !preparation.owner.isActiveAndEnabled ||
                    preparation.owner.gameObject.scene != destination) continue;
                float value = Mathf.Clamp01(preparation.progress());
                progress += value;
                count++;
                ready &= value >= 1f;
            }
            if (ready) break;

            view.ShowPreparing(target, Mathf.FloorToInt(progress * 100f / count));
            yield return null;
        }

        if (SceneManager.GetActiveScene() != destination) yield break;
        // Release StartDestination, not the overlay. The host still needs to spawn
        // the player, select a course and render its first frame.
        _prepared = true;
        view.ShowPreparing(target, 100);
        yield return null;
        var session = OverworldSessionHandoff.Local;
        float deadline = Time.realtimeSinceStartup + 10f;
        while (session != null && (session.IsTravelling || session.IsStarting) &&
            SceneManager.GetActiveScene() == destination && Time.realtimeSinceStartup < deadline)
            yield return null;
        yield return null;
        if (SceneManager.GetActiveScene() == destination)
            Debug.Log($"[SceneLoad] {destination.name}: revealing prepared scene (frame {Time.frameCount}).");
    }
}
