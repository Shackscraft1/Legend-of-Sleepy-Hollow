using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

// Use -buildTarget Linux64 or Win64 -executeMethod RelayBuild.Run in the linked project.
internal static class RelayBuild
{
    public static void Run()
    {
        if (string.IsNullOrEmpty(Application.cloudProjectId))
            throw new InvalidOperationException("Unity Relay needs the linked Cloud project.");
        var target = EditorUserBuildSettings.activeBuildTarget;
        string file = target switch
        {
            BuildTarget.StandaloneLinux64 => "SleepyHollow.x86_64",
            BuildTarget.StandaloneWindows64 => "SleepyHollow.exe",
            _ => throw new NotSupportedException("Choose Linux64 or Win64 for a desktop release.")
        };
        var root = Environment.GetEnvironmentVariable("HOLLOW_DESKTOP_OUTPUT");
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root))
            throw new ArgumentException("Set HOLLOW_DESKTOP_OUTPUT to an absolute output directory.");
        var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
        if (scenes.Length == 0 || scenes[0] != "Assets/Scenes/OverworldJ.unity")
            throw new InvalidOperationException("The first scene must be the overworld.");
        var report = BuildPipeline.BuildPlayer(scenes, Path.Combine(root, file), target, BuildOptions.None);
        var result = report.summary;
        Debug.Log($"Relay release: {target} {result.result}, {result.totalErrors} errors, {result.totalWarnings} warnings");
        if (result.result != BuildResult.Succeeded || result.totalErrors != 0)
            throw new InvalidOperationException($"{target} release failed.");
    }
}
