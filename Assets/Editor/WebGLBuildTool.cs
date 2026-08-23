using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// One button that produces a WebGL build itch.io can actually host.
///
/// The settings below are not "sensible defaults" -- each one is a specific failure on itch.io
/// that it prevents, and the comment on each says which. They are re-applied on every build so a
/// stray change in the Player Settings window cannot quietly ship a broken upload.
/// </summary>
public static class WebGLBuildTool
{
    /// <summary>Where the build lands. index.html ends up at the root of this folder, which is what itch.io wants.</summary>
    public const string OutputDirectory = "Builds/WebGL";

    /// <summary>Name of the template folder under Assets/WebGLTemplates.</summary>
    public const string TemplateName = "Itch";

    /// <summary>Written next to the build so a watching process can tell what happened without the editor.</summary>
    const string StatusFile = "Builds/webgl-build-status.txt";

    [MenuItem("Tools/Build/WebGL for itch.io", false, 10)]
    public static void BuildMenu()
    {
        Build();
    }

    [MenuItem("Tools/Build/Apply itch.io WebGL settings (no build)", false, 11)]
    public static void ApplySettingsMenu()
    {
        ApplySettings();
        AssetDatabase.SaveAssets();
        Debug.Log("[WebGLBuildTool] itch.io WebGL settings applied.");
    }

    /// <summary>Entry point for -executeMethod in batch mode.</summary>
    public static void BuildFromCommandLine()
    {
        var report = Build();
        bool ok = report != null && report.summary.result == BuildResult.Succeeded;
        if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
    }

    public static BuildReport Build()
    {
        var scenes = EnabledScenes();
        if (scenes.Length == 0)
        {
            Debug.LogError("[WebGLBuildTool] No enabled scenes in Build Settings; there would be nothing to load.");
            WriteStatus("FAILED: no scenes in build settings");
            return null;
        }

        ApplySettings();

        string output = Path.GetFullPath(OutputDirectory);
        Directory.CreateDirectory(output);
        WriteStatus("RUNNING: started, target=WebGL, scenes=" + scenes.Length);

        var options = new BuildPlayerOptions
        {
            scenes = scenes,
            locationPathName = output,
            target = BuildTarget.WebGL,
            targetGroup = BuildTargetGroup.WebGL,
            options = BuildOptions.None,
        };

        Debug.Log("[WebGLBuildTool] Building " + scenes.Length + " scene(s) to " + output);

        BuildReport report;
        try
        {
            report = BuildPipeline.BuildPlayer(options);
        }
        catch (Exception e)
        {
            Debug.LogError("[WebGLBuildTool] Build threw: " + e);
            WriteStatus("FAILED: " + e.Message);
            return null;
        }

        var summary = report.summary;
        if (summary.result == BuildResult.Succeeded)
        {
            string line = "SUCCEEDED: " + (summary.totalSize / (1024 * 1024)) + " MB in " + summary.totalTime;
            Debug.Log("[WebGLBuildTool] " + line + " -> " + output);
            WriteStatus(line + "\npath=" + output);
        }
        else
        {
            string line = "FAILED: " + summary.result + ", " + summary.totalErrors + " error(s)";
            Debug.LogError("[WebGLBuildTool] " + line);
            WriteStatus(line);
        }

        return report;
    }

    /// <summary>
    /// Everything that has to be true before the build starts. Grouped by the problem it solves.
    /// </summary>
    public static void ApplySettings()
    {
        var web = NamedBuildTarget.WebGL;

        // --- Delivery -------------------------------------------------------------------------
        // itch.io serves the build folder as static files and does not add a Content-Encoding
        // header. A plain Brotli build therefore dies on "Unable to parse Build/*.framework.js.br".
        // The fallback path teaches the loader to decompress in JavaScript when the header is
        // missing, and to use the fast native path when a host does send it. Smallest download
        // that still works everywhere.
        PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Brotli;
        PlayerSettings.WebGL.decompressionFallback = true;

        // Second and later visits load from IndexedDB rather than the network.
        PlayerSettings.WebGL.dataCaching = true;

        // Hashed filenames defeat itch.io's caching story and make a partial re-upload impossible.
        PlayerSettings.WebGL.nameFilesAsHashes = false;

        // --- Runtime --------------------------------------------------------------------------
        // SharedArrayBuffer needs COOP/COEP headers that itch.io does not send, so a threaded
        // build simply refuses to start there.
        PlayerSettings.WebGL.threadsSupport = false;

        // Explicitly thrown exceptions only: null-reference bugs still surface as real errors,
        // without the size and speed cost of full emscripten exception support.
        PlayerSettings.WebGL.exceptionSupport = WebGLExceptionSupport.ExplicitlyThrownExceptionsOnly;
        PlayerSettings.WebGL.debugSymbolMode = WebGLDebugSymbolMode.Off;
        PlayerSettings.WebGL.showDiagnostics = false;
        PlayerSettings.WebGL.linkerTarget = WebGLLinkerTarget.Wasm;

        // Ask the browser for the discrete GPU. A URP scene on an integrated chip is the other
        // half of every "the game runs at 10 fps in my browser" report.
        PlayerSettings.WebGL.powerPreference = WebGLPowerPreference.HighPerformance;

        // 32 MB start means this scene grows the heap a dozen times during load, and every growth
        // is a copy of the whole heap. Start where it will end up and grow geometrically after.
        PlayerSettings.WebGL.memoryGrowthMode = WebGLMemoryGrowthMode.Geometric;
        PlayerSettings.WebGL.initialMemorySize = 256;
        PlayerSettings.WebGL.maximumMemorySize = 2048;

        PlayerSettings.runInBackground = true;

        // --- Rendering ------------------------------------------------------------------------
        // The project renders in linear colour space, which WebGL 1 cannot do. Pinning WebGL 2
        // makes that a build-time decision rather than a black screen on someone's machine.
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.WebGL, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.WebGL, new[] { GraphicsDeviceType.OpenGLES3 });

        // Seeds Screen.width/height for the frames before the page reports the real canvas size.
        // 16:9 because that is the shape of the itch.io embed this template is written for.
        PlayerSettings.defaultWebScreenWidth = 1280;
        PlayerSettings.defaultWebScreenHeight = 720;

        // --- Code size ------------------------------------------------------------------------
        // Minimal, not High: the Input System and TextMeshPro both resolve types by name at
        // runtime, and aggressive stripping removes what only reflection can see.
        PlayerSettings.SetManagedStrippingLevel(web, ManagedStrippingLevel.Minimal);
        PlayerSettings.stripEngineCode = true;
        PlayerSettings.SetIl2CppCodeGeneration(web, Il2CppCodeGeneration.OptimizeSpeed);

        // --- Page -----------------------------------------------------------------------------
        // Assets/WebGLTemplates/Itch: a canvas that fills the itch.io iframe instead of the
        // fixed-size box with a Unity footer that the stock template draws.
        string template = "PROJECT:" + TemplateName;
        if (Directory.Exists(Path.Combine(Application.dataPath, "WebGLTemplates", TemplateName)))
            PlayerSettings.WebGL.template = template;
        else
            Debug.LogWarning("[WebGLBuildTool] Template " + template + " is missing; keeping " +
                             PlayerSettings.WebGL.template + ".");
    }

    static string[] EnabledScenes()
    {
        var list = new List<string>();
        foreach (var scene in EditorBuildSettings.scenes)
            if (scene.enabled && !string.IsNullOrEmpty(scene.path)) list.Add(scene.path);
        return list.ToArray();
    }

    static void WriteStatus(string text)
    {
        try
        {
            string path = Path.GetFullPath(StatusFile);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text + Environment.NewLine);
        }
        catch (Exception e)
        {
            Debug.LogWarning("[WebGLBuildTool] Could not write the status file: " + e.Message);
        }
    }
}
