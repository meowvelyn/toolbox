using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;

/// <summary>
/// Unity Editor tool to capture screenshots of MeshRenderers and SkinnedMeshRenderers
/// from AnimationClips, defining all mesh renderers at referenced paths.
///
/// Analyzes toggles in animations, clones the entire hierarchy, disables all renderers
/// by default, enables appropriate mesh renderers based on mode, and renders the group
/// to PNG with transparency.
///
/// Fits bounds with 5% border in the requested resolution and isolates the clone to
/// a temporary layer.
///
/// Optionally applies Modular Avatar post-processing (via the NDMF build pipeline)
/// to the clone before capturing, so MA tools such as Merge Armature, Material Swap,
/// Shape Changer, Mesh Cutter and Object Sync are reflected in the screenshot. This
/// only applies when the root object is a valid avatar root.
///
/// In folder mode, screenshots are sorted into subdirectories matching the relative
/// folder structure from the input.
///
/// Targets Unity 2021.3+ API. Does NOT modify original assets.
///
/// Capture Modes:
/// - Both: Mesh renderers at referenced paths, shown in their final clip visibility state.
/// - OnlyOn: Only mesh renderers under paths that end ENABLED in the animation
///   (have an m_IsActive/m_Enabled curve ending ON).
/// - OnlyOff: Only mesh renderers under paths that end DISABLED in the animation
///   (have an m_IsActive/m_Enabled curve ending OFF).
///
/// For inclusive toggles: when a parent path is referenced/toggled, includes ALL
/// supported mesh renderers in its subtree.
/// </summary>
public class ModelScreenshotter : EditorWindow
{
    // UI Fields for user input and settings
    private InputType inputType = InputType.AnimationClip;
    private AnimationClip selectedClip;
    private GameObject rootObject;
    private DefaultAsset inputFolder;
    private DefaultAsset outputFolder;
    private MeshCaptureMode captureMode = MeshCaptureMode.Both;
    private Camera selectedCamera;
    private int resolutionWidth = 1024;
    private int resolutionHeight = 1024;
    private bool applyMaPostProcessing = true;
    private bool preserveAaoRendererPaths = true;

    // True once NDMF generated temporary assets for the batch's processed source
    // hierarchy, so they can be cleaned up after the batch is done.
    private bool maProcessingApplied = false;

    private static Type NdmfProcessorType =>
        Type.GetType("nadena.dev.ndmf.AvatarProcessor, nadena.dev.ndmf");

    // Enums for UI options
    private enum InputType
    {
        AnimationClip,
        Folder,
        GameObject
    }

    private enum MeshCaptureMode
    {
        OnlyOn,
        OnlyOff,
        Both
    }

    // Temporary layer used to isolate the cloned object from the scene.
    private const int TempLayer = 31;

    [MenuItem("Toolbox/Model Screenshotter", false, 4)]
    private static void ShowWindow()
    {
        GetWindow<ModelScreenshotter>("ModelScreenshotter");
    }

    private void OnGUI()
    {
        inputType = (InputType)EditorGUILayout.EnumPopup(
            "Input Type",
            inputType
        );

        rootObject = (GameObject)EditorGUILayout.ObjectField(
            "Root GameObject (Prefab)",
            rootObject,
            typeof(GameObject),
            true
        );

        if (inputType == InputType.AnimationClip)
        {
            selectedClip = (AnimationClip)EditorGUILayout.ObjectField(
                "Animation Clip",
                selectedClip,
                typeof(AnimationClip),
                false
            );
        }
        else if (inputType == InputType.Folder)
        {
            inputFolder = FolderField("Input Folder", inputFolder);
        }

        outputFolder = FolderField("Output Folder", outputFolder);

        if (inputType != InputType.GameObject)
        {
            captureMode = (MeshCaptureMode)EditorGUILayout.EnumPopup(
                "Capture Meshes",
                captureMode
            );
        }

        selectedCamera = (Camera)EditorGUILayout.ObjectField(
            "Scene Camera",
            selectedCamera,
            typeof(Camera),
            true
        );

        EditorGUILayout.BeginHorizontal();

        EditorGUILayout.LabelField(
            "Resolution",
            GUILayout.Width(70)
        );

        resolutionWidth = EditorGUILayout.IntField(
            "",
            resolutionWidth,
            GUILayout.Width(50)
        );

        EditorGUILayout.LabelField(
            "x",
            GUILayout.Width(10)
        );

        resolutionHeight = EditorGUILayout.IntField(
            "",
            resolutionHeight,
            GUILayout.Width(50)
        );

        EditorGUILayout.EndHorizontal();

        using (new EditorGUI.DisabledGroupScope(NdmfProcessorType == null))
        {
            applyMaPostProcessing = EditorGUILayout.Toggle(
                new GUIContent(
                    "Apply MA Post-Processing",
                    "Runs the Modular Avatar / NDMF build on a clone of the root object " +
                    "before capturing, so MA post-processing tools (Merge Armature, Material " +
                    "Swap, Shape Changer, Mesh Cutter, Object Sync, etc.) are applied to the " +
                    "screenshot. Only takes effect when the root object is a valid avatar " +
                    "(e.g. has a VRC avatar descriptor); plain outfits/models are captured " +
                    "as-is."
                ),
                applyMaPostProcessing
            );
        }
        if (NdmfProcessorType == null)
            EditorGUILayout.HelpBox("Install NDMF to enable avatar post-processing.", MessageType.Info);
        using (new EditorGUI.DisabledGroupScope(!applyMaPostProcessing || NdmfProcessorType == null))
        {
            preserveAaoRendererPaths = EditorGUILayout.Toggle(
                new GUIContent("Preserve AAO renderer paths",
                    "Removes Trace And Optimize and Merge Skinned Mesh from the temporary clone before the NDMF build. " +
                    "Other AAO operations, including polygon removal, remain enabled."),
                preserveAaoRendererPaths);
        }

        EditorGUILayout.Space();

        if (GUILayout.Button("Process") && ValidateInputs())
        {
            Process();
        }

        if (GUILayout.Button("Test on Selected Prefab"))
        {
            TestOnSelectedPrefab();
        }
    }

    /// <summary>
    /// Draws a project folder picker and rejects non-folder assets.
    /// </summary>
    private DefaultAsset FolderField(string label, DefaultAsset folder)
    {
        EditorGUI.BeginChangeCheck();
        var selected = (DefaultAsset)EditorGUILayout.ObjectField(
            label, folder, typeof(DefaultAsset), false);
        if (!EditorGUI.EndChangeCheck())
            return folder;

        if (selected == null || !string.IsNullOrEmpty(GetFolderAssetPath(selected)))
            return selected;

        ShowNotification(new GUIContent("Select a project folder."));
        return folder;
    }

    private static string GetFolderAssetPath(DefaultAsset folder)
    {
        if (folder == null)
            return "";

        string path = AssetDatabase.GetAssetPath(folder);
        return AssetDatabase.IsValidFolder(path) ? path : "";
    }

    private string outputFolderPath
    {
        get
        {
            string path = GetFolderAssetPath(outputFolder);
            return string.IsNullOrEmpty(path)
                ? ""
                : GetPhysicalFolderPath(path);
        }
    }

    private static string GetPhysicalFolderPath(string path)
    {
        if (path.StartsWith("Packages/", StringComparison.Ordinal))
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
            if (package == null)
                return "";

            string relativePath = path.Substring(package.assetPath.Length).TrimStart('/');
            return Path.GetFullPath(Path.Combine(package.resolvedPath, relativePath));
        }

        return Path.GetFullPath(Path.Combine(Directory.GetParent(Application.dataPath).FullName, path));
    }

    private bool ValidateInputs()
    {
        if (string.IsNullOrEmpty(outputFolderPath))
        {
            EditorUtility.DisplayDialog(
                "Error",
                "Select an output folder.",
                "OK"
            );

            return false;
        }

        if (!rootObject)
        {
            EditorUtility.DisplayDialog(
                "Error",
                "Select a Root GameObject (Prefab).",
                "OK"
            );

            return false;
        }

        if (inputType == InputType.AnimationClip && !selectedClip)
        {
            EditorUtility.DisplayDialog(
                "Error",
                "Select an AnimationClip.",
                "OK"
            );

            return false;
        }

        if (
            inputType == InputType.Folder &&
            string.IsNullOrEmpty(GetFolderAssetPath(inputFolder))
        )
        {
            EditorUtility.DisplayDialog(
                "Error",
                "Select an input folder.",
                "OK"
            );

            return false;
        }

        if (!selectedCamera)
        {
            EditorUtility.DisplayDialog(
                "Error",
                "Select a scene camera.",
                "OK"
            );

            return false;
        }

        if (resolutionWidth <= 0 || resolutionHeight <= 0)
        {
            EditorUtility.DisplayDialog(
                "Error",
                "Resolution must be greater than zero.",
                "OK"
            );

            return false;
        }

        Directory.CreateDirectory(outputFolderPath);

        return true;
    }

    private void Process()
    {
        try
        {
            List<ClipTarget> targets =
                CollectClipTargets();

            if (targets.Count == 0)
            {
                EditorUtility.DisplayDialog(
                    "Info",
                    "No supported mesh renderers found.",
                    "OK"
                );

                return;
            }

            // The Modular Avatar / NDMF build is applied once to a single source
            // hierarchy, then reused for every clip, rather than re-running the build
            // once per animation.
            GameObject sourceRoot =
                BuildProcessedSource();

            try
            {
                foreach (var target in targets)
                {
                    CaptureClipScreenshot(
                        target,
                        sourceRoot
                    );
                }

                AssetDatabase.Refresh();
            }
            finally
            {
                CleanupProcessedSource(
                    sourceRoot
                );
            }
        }
        catch (Exception e)
        {
            Debug.LogError(
                "Error during processing: " + e
            );
        }
    }

    /// <summary>
    /// Builds a cloned source hierarchy, applying Modular Avatar post-processing to it
    /// once. Every screenshot is captured from an Instantiate() of this hierarchy, so
    /// the MA / NDMF build only runs a single time instead of once per animation.
    /// </summary>
    private GameObject BuildProcessedSource(GameObject sourceObject = null)
    {
        sourceObject = sourceObject != null ? sourceObject : rootObject;
        GameObject source =
            GameObject.Instantiate(
                sourceObject,
                Vector3.zero,
                Quaternion.identity
            );

        source.name =
            sourceObject.name;

        if (applyMaPostProcessing && preserveAaoRendererPaths && NdmfProcessorType != null)
            RemoveAaoPathChangingComponents(source);

        ApplyMaPostProcessing(
            source
        );

        return source;
    }

    private static void RemoveAaoPathChangingComponents(GameObject root)
    {
        // AAO is optional. Match only these components so mesh edits such as
        // RemoveZeroSizedPolygon and RemoveMeshByMask still run on the clone.
        foreach (var component in root.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (component == null)
                continue;

            string typeName = component.GetType().FullName;
            if (typeName == "Anatawa12.AvatarOptimizer.TraceAndOptimize" ||
                typeName == "Anatawa12.AvatarOptimizer.MergeSkinnedMesh")
                DestroyImmediate(component);
        }
    }

    /// <summary>
    /// Destroys the processed source hierarchy and cleans up any NDMF temporary assets
    /// generated while building it.
    /// </summary>
    private void CleanupProcessedSource(
        GameObject sourceRoot
    )
    {
        if (sourceRoot != null)
            DestroyImmediate(sourceRoot);

        if (maProcessingApplied)
        {
            try
            {
                NdmfProcessorType?.GetMethod("CleanTemporaryAssets", Type.EmptyTypes)
                    .Invoke(null, null);
            }
            catch (Exception e)
            {
                Debug.LogWarning(
                    "ModelScreenshotter: failed to clean up NDMF temporary " +
                    "assets: " +
                    e.Message
                );
            }

            maProcessingApplied = false;
        }
    }

    /// <summary>
    /// Collects all supported mesh renderer paths for the selected input.
    /// </summary>
    private List<ClipTarget> CollectClipTargets()
    {
        Dictionary<AnimationClip, HashSet<string>> clipPaths =
            new Dictionary<AnimationClip, HashSet<string>>();

        Dictionary<AnimationClip, string> clipSubDirs =
            new Dictionary<AnimationClip, string>();

        if (inputType == InputType.AnimationClip)
        {
            clipPaths[selectedClip] = new HashSet<string>();
            clipSubDirs[selectedClip] = "";

            var referencedPaths =
                AnimationUtility
                    .GetCurveBindings(selectedClip)
                    .Select(b => b.path)
                    .Distinct();

            var analyzed =
                AnalyzeAnimationClip(selectedClip);

            foreach (var path in referencedPaths)
            {
                if (analyzed.endStates.ContainsKey(path))
                {
                    bool endOn =
                        analyzed.endStates[path];

                    bool shouldIncludePath = false;

                    if (captureMode == MeshCaptureMode.Both)
                    {
                        shouldIncludePath = true;
                    }
                    else if (
                        captureMode == MeshCaptureMode.OnlyOn &&
                        endOn
                    )
                    {
                        shouldIncludePath = true;
                    }
                    else if (
                        captureMode == MeshCaptureMode.OnlyOff &&
                        !endOn
                    )
                    {
                        shouldIncludePath = true;
                    }

                    if (shouldIncludePath)
                    {
                        var rendererPaths =
                            FindMeshRendererPathsInClipSubtree(
                                selectedClip,
                                path,
                                rootObject
                            );

                        foreach (var rendererPath in rendererPaths)
                        {
                            clipPaths[selectedClip].Add(
                                rendererPath
                            );
                        }
                    }
                }
                else if (captureMode == MeshCaptureMode.Both)
                {
                    var rendererPaths =
                        FindMeshRendererPathsInClipSubtree(
                            selectedClip,
                            path,
                            rootObject
                        );

                    foreach (var rendererPath in rendererPaths)
                    {
                        clipPaths[selectedClip].Add(
                            rendererPath
                        );
                    }
                }
            }
        }
        else if (inputType == InputType.Folder)
        {
            string relativeInputPath = GetFolderAssetPath(inputFolder);

            if (!AssetDatabase.IsValidFolder(relativeInputPath))
            {
                return new List<ClipTarget>();
            }

            var assets =
                AssetDatabase.FindAssets(
                    "t:AnimationClip",
                    new[] { relativeInputPath }
                );

            foreach (var guid in assets)
            {
                var path =
                    AssetDatabase.GUIDToAssetPath(guid);

                var clip =
                    AssetDatabase.LoadAssetAtPath<AnimationClip>(
                        path
                    );

                if (clip == null)
                    continue;

                clipPaths[clip] =
                    new HashSet<string>();

                string relativeClipPath =
                    path.Substring(relativeInputPath.TrimEnd('/').Length).TrimStart('/');

                string subDir =
                    Path.GetDirectoryName(relativeClipPath)?
                        .Replace("\\", "/")
                    ?? "";

                clipSubDirs[clip] = subDir;

                var referencedPaths =
                    AnimationUtility
                        .GetCurveBindings(clip)
                        .Select(b => b.path)
                        .Distinct();

                var analyzed =
                    AnalyzeAnimationClip(clip);

                foreach (var p in referencedPaths)
                {
                    if (analyzed.endStates.ContainsKey(p))
                    {
                        bool endOn =
                            analyzed.endStates[p];

                        bool shouldIncludePath = false;

                        if (captureMode == MeshCaptureMode.Both)
                        {
                            shouldIncludePath = true;
                        }
                        else if (
                            captureMode == MeshCaptureMode.OnlyOn &&
                            endOn
                        )
                        {
                            shouldIncludePath = true;
                        }
                        else if (
                            captureMode == MeshCaptureMode.OnlyOff &&
                            !endOn
                        )
                        {
                            shouldIncludePath = true;
                        }

                        if (shouldIncludePath)
                        {
                            var rendererPaths =
                                FindMeshRendererPathsInClipSubtree(
                                    clip,
                                    p,
                                    rootObject
                                );

                            foreach (var rendererPath in rendererPaths)
                            {
                                clipPaths[clip].Add(
                                    rendererPath
                                );
                            }
                        }
                    }
                    else if (
                        captureMode == MeshCaptureMode.Both
                    )
                    {
                        var rendererPaths =
                            FindMeshRendererPathsInClipSubtree(
                                clip,
                                p,
                                rootObject
                            );

                        foreach (var rendererPath in rendererPaths)
                        {
                            clipPaths[clip].Add(
                                rendererPath
                            );
                        }
                    }
                }
            }
        }
        else if (inputType == InputType.GameObject)
        {
            var rendererPaths =
                rootObject
                    .GetComponentsInChildren<Renderer>(true)
                    .Where(IsSupportedMeshRenderer)
                    .Where(r =>
                        IsEffectivelyActive(r.transform) &&
                        r.enabled
                    )
                    .Select(r =>
                        GetGameObjectPathRelative(
                            r.transform,
                            rootObject.transform
                        )
                    )
                    .ToList();

            if (rendererPaths.Count > 0)
            {
                return new List<ClipTarget>
                {
                    new ClipTarget(
                        null,
                        rendererPaths,
                        "",
                        rootObject.name
                    )
                };
            }

            return new List<ClipTarget>();
        }

        return clipPaths
            .Where(kvp => kvp.Value.Count > 0)
            .Select(kvp =>
                new ClipTarget(
                    kvp.Key,
                    kvp.Value.ToList(),
                    clipSubDirs.TryGetValue(
                        kvp.Key,
                        out string subDir
                    )
                        ? subDir
                        : ""
                )
            )
            .ToList();
    }

    /// <summary>
    /// Determines whether a Renderer is a supported mesh renderer.
    /// </summary>
    private static bool IsSupportedMeshRenderer(Renderer renderer)
    {
        return renderer is MeshRenderer ||
               renderer is SkinnedMeshRenderer;
    }

    /// <summary>
    /// Analyzes an AnimationClip for paths with active/enabled curves,
    /// determining their end state at clip.length.
    /// </summary>
    private static bool IsActiveBinding(EditorCurveBinding binding)
    {
        return binding.type == typeof(GameObject) && binding.propertyName == "m_IsActive";
    }

    private static bool IsRendererEnabledBinding(EditorCurveBinding binding)
    {
        return binding.type != null && typeof(Renderer).IsAssignableFrom(binding.type) &&
            binding.propertyName == "m_Enabled";
    }

    private (
        Dictionary<string, bool> endStates,
        Dictionary<string, bool> toggles
    ) AnalyzeAnimationClip(AnimationClip clip)
    {
        var endStates = new Dictionary<string, bool>();
        var toggles = new Dictionary<string, bool>();

        foreach (var group in AnimationUtility.GetCurveBindings(clip)
                     .Where(b => IsActiveBinding(b) || IsRendererEnabledBinding(b))
                     .GroupBy(b => b.path))
        {
            bool startOn = true;
            bool endOn = true;
            bool found = false;
            foreach (var binding in group)
            {
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                if (curve == null || curve.length == 0)
                    continue;

                found = true;
                startOn &= curve.Evaluate(0f) > 0.5f;
                endOn &= curve.Evaluate(clip.length) > 0.5f;
            }

            if (!found)
                continue;

            endStates[group.Key] = endOn;
            if (startOn != endOn)
                toggles[group.Key] = endOn;
        }

        return (endStates, toggles);
    }

    /// <summary>
    /// Finds all MeshRenderers and SkinnedMeshRenderers in the subtree
    /// represented by an animation path.
    /// </summary>
    private List<string> FindMeshRendererPathsInClipSubtree(
        AnimationClip clip,
        string path,
        GameObject root
    )
    {
        List<string> rendererPaths =
            new List<string>();

        Transform t =
            TraverseToPath(
                root.transform,
                path
            );

        if (t == null)
            return rendererPaths;

        var renderers =
            t.GetComponentsInChildren<Renderer>(true);

        foreach (var renderer in renderers)
        {
            if (!IsSupportedMeshRenderer(renderer))
                continue;

            rendererPaths.Add(
                GetGameObjectPathRelative(
                    renderer.transform,
                    root.transform
                )
            );
        }

        return rendererPaths;
    }

    /// <summary>
    /// Traverses a Transform hierarchy using a slash-separated path.
    /// </summary>
    private Transform TraverseToPath(
        Transform root,
        string path
    )
    {
        var parts =
            path.Split('/');

        Transform current =
            root;

        foreach (var part in parts)
        {
            if (string.IsNullOrEmpty(part))
                continue;

            Transform child =
                current.Find(part);

            if (child == null)
                return null;

            current = child;
        }

        return current;
    }

    /// <summary>
    /// Checks whether a Transform and all its parents are active.
    /// </summary>
    private bool IsEffectivelyActive(Transform t)
    {
        while (t != null)
        {
            if (!t.gameObject.activeSelf)
                return false;

            t = t.parent;
        }

        return true;
    }

    /// <summary>
    /// Captures a screenshot for a ClipTarget.
    /// </summary>
    private void CaptureClipScreenshot(
        ClipTarget target,
        GameObject baseRoot
    )
    {
        GameObject tempRoot =
            GameObject.Instantiate(
                baseRoot,
                Vector3.zero,
                Quaternion.identity
            );

        tempRoot.name =
            baseRoot.name;

        try
        {
            SetLayerRecursively(
                tempRoot,
                TempLayer
            );

            // Apply the clip's visibility, then reveal the selected hierarchy.
            ApplyClipVisibility(tempRoot, target.clip);
            var renderHierarchy = ActivateRenderHierarchy(tempRoot.transform, target.rendererPaths);

            var allRenderers = tempRoot.GetComponentsInChildren<Renderer>(true);
            foreach (var renderer in allRenderers)
                renderer.enabled = false;

            // Enable only the selected mesh renderers.
            var supportedRenderers =
                tempRoot
                    .GetComponentsInChildren<Renderer>(true)
                    .Where(IsSupportedMeshRenderer)
                    .ToArray();

            int enabledCount = 0;

            foreach (var renderer in supportedRenderers)
            {
                if (renderer is SkinnedMeshRenderer smr)
                {
                    smr.updateWhenOffscreen = true;
                }

                bool shouldEnable = renderHierarchy.Contains(renderer.transform);

                renderer.enabled =
                    shouldEnable;

                if (shouldEnable)
                    enabledCount++;
            }

            if (enabledCount == 0)
            {
                Debug.LogWarning("ModelScreenshotter: no selected meshes found for " + target.name + ".");
                return;
            }

            Bounds meshBounds =
                CalculateWorldBounds(
                    tempRoot
                );

            Camera tempCam =
                CreateTemporaryCamera(
                    selectedCamera,
                    meshBounds,
                    resolutionWidth,
                    resolutionHeight
                );

            RenderTexture rt =
                new RenderTexture(
                    resolutionWidth,
                    resolutionHeight,
                    24,
                    RenderTextureFormat.ARGB32
                );

            tempCam.targetTexture =
                rt;

            var previousRenderTexture = RenderTexture.active;
            Texture2D tex = null;
            try
            {
                RenderTexture.active = rt;

                tempCam.Render();

                tex =
                    new Texture2D(
                        rt.width,
                        rt.height,
                        TextureFormat.ARGB32,
                        false
                    );

                tex.ReadPixels(
                    new Rect(
                        0,
                        0,
                        rt.width,
                        rt.height
                    ),
                    0,
                    0
                );

                tex.Apply();

                string outputDir =
                    string.IsNullOrEmpty(target.subDir)
                        ? outputFolderPath
                        : Path.Combine(
                            outputFolderPath,
                            target.subDir
                        );

                Directory.CreateDirectory(
                    outputDir
                );

                string baseName =
                    target.clip != null
                        ? target.clip.name
                        : target.name;

                var invalidFileNameChars = Path.GetInvalidFileNameChars();
                string safeName = new string(baseName.Select(character =>
                    invalidFileNameChars.Contains(character) ? '_' : character).ToArray()).Trim().Trim('.');
                string fileName = (string.IsNullOrEmpty(safeName) ? "Screenshot" : safeName) + ".png";

                string fullPath =
                    Path.Combine(
                        outputDir,
                        fileName
                    );

                File.WriteAllBytes(
                    fullPath,
                    tex.EncodeToPNG()
                );

            }
            finally
            {
                RenderTexture.active = previousRenderTexture;
                if (tex != null)
                    DestroyImmediate(tex);

                if (rt != null)
                {
                    if (tempCam != null)
                        tempCam.targetTexture = null;

                    rt.Release();
                    DestroyImmediate(rt);
                }

                if (tempCam != null)
                    DestroyImmediate(
                        tempCam.gameObject
                    );
            }
        }
        finally
        {
            if (tempRoot != null)
                DestroyImmediate(tempRoot);
        }
    }

    private void ApplyClipVisibility(GameObject root, AnimationClip clip)
    {
        if (clip == null)
            return;

        foreach (var binding in AnimationUtility.GetCurveBindings(clip))
        {
            bool isActive = IsActiveBinding(binding);
            bool isRendererEnabled = IsRendererEnabledBinding(binding);
            if (!isActive && !isRendererEnabled)
                continue;

            var curve = AnimationUtility.GetEditorCurve(clip, binding);
            if (curve == null || curve.length == 0)
                continue;

            bool enabled = curve.Evaluate(clip.length) > 0.5f;
            if (isActive)
            {
                var target = TraverseToPath(root.transform, binding.path);
                if (target != null)
                    target.gameObject.SetActive(enabled);
            }
            else if (AnimationUtility.GetAnimatedObject(root, binding) is Renderer renderer)
            {
                renderer.enabled = enabled;
            }
        }
    }

    private HashSet<Transform> ActivateRenderHierarchy(Transform root, IEnumerable<string> paths)
    {
        var renderHierarchy = new HashSet<Transform>();
        foreach (string path in paths)
        {
            Transform selected = TraverseToPath(root, path);
            if (selected == null)
                continue;

            // A selected object includes every descendant, even inactive ones.
            foreach (Transform child in selected.GetComponentsInChildren<Transform>(true))
            {
                renderHierarchy.Add(child);
                if (!child.gameObject.activeSelf)
                    child.gameObject.SetActive(true);
            }

            // An inactive ancestor would still hide the selected object.
            for (Transform parent = selected.parent; parent != null; parent = parent.parent)
            {
                if (!parent.gameObject.activeSelf)
                    parent.gameObject.SetActive(true);
            }
        }
        return renderHierarchy;
    }

    private void SetLayerRecursively(
        GameObject go,
        int layer
    )
    {
        go.layer = layer;

        foreach (Transform child in go.transform)
        {
            SetLayerRecursively(
                child.gameObject,
                layer
            );
        }
    }

    /// <summary>
    /// Applies Modular Avatar / NDMF post-processing to the given avatar clone before
    /// it is rendered, so MA post-processing tools are reflected in the screenshot.
    ///
    /// No-ops if post-processing is disabled or the object is not a valid avatar root.
    /// Failures are logged but do not abort the capture; the unprocessed clone is still
    /// rendered as a fallback.
    /// </summary>
    private void ApplyMaPostProcessing(
        GameObject avatarRoot
    )
    {
        if (!applyMaPostProcessing)
            return;

        if (avatarRoot == null)
            return;

        var processorType = NdmfProcessorType;
        if (processorType == null)
            return;

        try
        {
            if (!(bool)processorType.GetMethod("CanProcessObject", new[] { typeof(GameObject) })
                    .Invoke(null, new object[] { avatarRoot }))
            {
                // Not a valid avatar root (e.g. a plain outfit / model), so there is
                // no Modular Avatar build to apply. Render the clone as-is.
                return;
            }

            object platform = null;
            var assembly = processorType.Assembly;
            var platformType = assembly.GetType("nadena.dev.ndmf.platform.INDMFPlatformProvider", true);

            try
            {
                platform =
                    assembly.GetType("nadena.dev.ndmf.platform.PlatformRegistry", true)
                        .GetMethod("GetPrimaryPlatformForAvatar", new[] { typeof(GameObject) })
                        .Invoke(null, new object[] { avatarRoot });
            }
            catch (Exception e)
            {
                Debug.LogWarning(
                    "ModelScreenshotter: failed to resolve MA build platform; " +
                    "falling back to ambient platform: " +
                    e.Message
                );
            }

            if (platform == null)
                platform = assembly.GetType("nadena.dev.ndmf.platform.AmbientPlatform", true)
                    .GetProperty("CurrentPlatform").GetValue(null);

            maProcessingApplied = true;
            processorType.GetMethod("ProcessAvatar", new[] { typeof(GameObject), platformType })
                .Invoke(null, new[] { avatarRoot, platform });
        }
        catch (Exception e)
        {
            Debug.LogWarning(
                "ModelScreenshotter: Modular Avatar post-processing failed; " +
                "rendering unprocessed clone. " +
                e
            );
        }
    }

    /// <summary>
    /// Calculates combined world bounds of all enabled supported mesh renderers.
    /// </summary>
    private Bounds CalculateWorldBounds(
        GameObject obj
    )
    {
        Renderer[] renderers =
            obj
                .GetComponentsInChildren<Renderer>(true)
                .Where(r =>
                    r.enabled &&
                    IsSupportedMeshRenderer(r)
                )
                .ToArray();

        if (renderers.Length == 0)
        {
            return new Bounds(
                Vector3.zero,
                Vector3.one
            );
        }

        Bounds combinedBounds =
            renderers[0].bounds;

        for (int i = 1; i < renderers.Length; i++)
        {
            combinedBounds.Encapsulate(
                renderers[i].bounds
            );
        }

        return combinedBounds;
    }

    /// <summary>
    /// Creates a temporary orthographic camera fitted to the mesh bounds.
    /// </summary>
    private Camera CreateTemporaryCamera(
        Camera source,
        Bounds meshBounds,
        int width,
        int height
    )
    {
        GameObject camObj =
            new GameObject("TempCam");

        Camera tempCam =
            camObj.AddComponent<Camera>();

        tempCam.CopyFrom(source);

        tempCam.orthographic = true;
        tempCam.clearFlags =
            CameraClearFlags.SolidColor;

        tempCam.backgroundColor =
            new Color(0, 0, 0, 0);

        tempCam.nearClipPlane =
            -1000f;

        tempCam.farClipPlane =
            1000f;

        tempCam.cullingMask =
            1 << TempLayer;

        tempCam.transform.rotation =
            Quaternion.LookRotation(
                source.transform.forward,
                source.transform.up
            );

        Vector3 expandedExtents =
            meshBounds.extents * 1.1f;

        Vector3 center =
            meshBounds.center;

        float aspectRatio =
            (float)width / height;

        float orthoHeight =
            Mathf.Max(
                expandedExtents.y,
                expandedExtents.x / aspectRatio
            );

        tempCam.orthographicSize =
            orthoHeight;

        float backDistance =
            expandedExtents.magnitude * 2f;

        tempCam.transform.position =
            center -
            tempCam.transform.forward *
            backDistance;

        return tempCam;
    }

    /// <summary>
    /// Builds a slash-separated path relative to a root Transform.
    /// </summary>
    private string GetGameObjectPathRelative(
        Transform t,
        Transform root
    )
    {
        if (t == root)
            return "";

        string path =
            t.name;

        while (
            t.parent != null &&
            t.parent != root
        )
        {
            t = t.parent;

            path =
                t.name +
                "/" +
                path;
        }

        return path;
    }

    [System.Serializable]
    private class ClipTarget
    {
        public AnimationClip clip;

        public List<string> rendererPaths;

        public string subDir;

        public string displayName;

        public string name =>
            displayName ??
            clip?.name ??
            "UnknownClip";

        public ClipTarget(
            AnimationClip clip,
            List<string> rendererPaths,
            string subDir = "",
            string displayName = null
        )
        {
            this.clip = clip;
            this.rendererPaths =
                rendererPaths;
            this.subDir =
                subDir;
            this.displayName =
                displayName;
        }

        public override bool Equals(
            object obj
        )
        {
            return obj is ClipTarget other &&
                   clip == other.clip;
        }

        public override int GetHashCode()
        {
            return clip?.GetHashCode() ?? 0;
        }
    }

    /// <summary>
    /// Captures all supported mesh renderers from the selected prefab.
    /// </summary>
    private void TestOnSelectedPrefab()
    {
        var selected =
            Selection.activeGameObject;

        if (
            selected == null ||
            !PrefabUtility.IsPartOfRegularPrefab(
                selected
            )
        )
        {
            EditorUtility.DisplayDialog(
                "Error",
                "Select a prefab in the scene.",
                "OK"
            );

            return;
        }

        var renderers =
            selected
                .GetComponentsInChildren<Renderer>(true)
                .Where(IsSupportedMeshRenderer)
                .ToArray();

        if (renderers.Length == 0)
            return;

        var target =
            new ClipTarget(
                null,
                renderers
                    .Select(r =>
                        GetGameObjectPathRelative(
                            r.transform,
                            selected.transform
                        )
                    )
                    .ToList(),
                "",
                "Test"
            );

        // Apply MA post-processing once (reusing the normal source flow) and capture.
        GameObject sourceRoot =
            BuildProcessedSource(selected);

        try
        {
            CaptureClipScreenshot(
                target,
                sourceRoot
            );
        }
        finally
        {
            CleanupProcessedSource(
                sourceRoot
            );
        }
    }
}
