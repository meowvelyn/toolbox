#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Animations;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using static AvatarToolbox.MenuHandler;
using static AvatarToolbox.ParameterHandler;
using System.IO;
using System;
using System.Text.RegularExpressions;

[System.Serializable]
public class ParameterCondition
{
    public string parameterName;
    public AnimatorConditionMode conditionMode = AnimatorConditionMode.Equals;
    public float threshold = 0f;
}

public class AddBoolLayer : EditorWindow
{
    [Serializable]
    private class QuickOutfitItemOrder
    {
        public string outfitPath;
        public List<string> itemKeys = new List<string>();
    }

    private const string QuickOutfitEnableItemKey = "__ENABLE_TOGGLE__";

    // Avatar components
    private VRCAvatarDescriptor avatarDescriptor;
    private AnimatorController controller;
    private bool addToVRCMenu = false;
    private VRCExpressionsMenu vrcMenu;
    private VRCExpressionParameters vrcParameters;
    private string submenuName = "Bools";
    private string prefix = "bools/";

    // Selecting animations
    [SerializeField]
    private List<AnimationClip> animationClipsList = new List<AnimationClip>();

    // Multiple extra conditions
    [SerializeField]
    private List<ParameterCondition> extraConditions = new List<ParameterCondition>();

    // Quick Outfits fields
    private bool quickOutfits = false;
    private DefaultAsset animationsDirectory;
    private string selectedIntParameter;
    [SerializeField]
    private List<string> quickOutfitMenuOrder = new List<string>();
    [SerializeField]
    private List<QuickOutfitItemOrder> quickOutfitItemOrders = new List<QuickOutfitItemOrder>();
    [SerializeField]
    private List<string> expandedQuickOutfitMenus = new List<string>();

    private Vector2 scrollPosition;
    private Vector2 quickOutfitOrderScrollPosition;

    [MenuItem("Toolbox/Create Bool Layer", false, 3)]
    public static void ShowWindow()
    {
        EditorWindow.GetWindow<AddBoolLayer>("Create Bool Layers");
    }

    private SerializedObject serializedObject;
    private void OnEnable()
    {
        serializedObject = new SerializedObject(this);
    }

    private void OnGUI()
    {
        avatarDescriptor = EditorGUILayout.ObjectField("Avatar Descriptor", avatarDescriptor, typeof(VRCAvatarDescriptor), true) as VRCAvatarDescriptor;
        controller = GetFxController(avatarDescriptor);
        vrcMenu = avatarDescriptor != null ? avatarDescriptor.expressionsMenu : null;
        vrcParameters = avatarDescriptor != null ? avatarDescriptor.expressionParameters : null;
        if (avatarDescriptor != null && controller == null)
            EditorGUILayout.LabelField("No editable animator controller found on the FX playable layer.");

        GUI.enabled = avatarDescriptor != null;
        addToVRCMenu = EditorGUILayout.Toggle("Add to VRChat Menu", addToVRCMenu);
        if (addToVRCMenu && avatarDescriptor != null)
        {
            if (vrcMenu == null)
                EditorGUILayout.LabelField("No Expressions Menu found.");
            if (vrcParameters == null)
                EditorGUILayout.LabelField("No Expression Parameters found.");
            submenuName = EditorGUILayout.TextField("Submenu Name", submenuName);
        }

        quickOutfits = EditorGUILayout.Toggle("Quick Outfits", quickOutfits);

        if (!quickOutfits)
        {
            prefix = EditorGUILayout.TextField("Prefix", prefix);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Extra Conditions", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("If the condition is a bool:");
            EditorGUILayout.LabelField("Use \'If 0\' for true, and \'If Not 0\' for false");
            if (controller != null)
            {
                string[] parameterOptions = controller.parameters.Select(p => p.name).ToArray();
                for (int i = 0; i < extraConditions.Count; i++)
                {
                    EditorGUILayout.BeginVertical("box");
                    if (parameterOptions.Length > 0)
                    {
                        int currentIndex = System.Array.IndexOf(parameterOptions, extraConditions[i].parameterName);
                        if (currentIndex < 0) currentIndex = 0;
                        currentIndex = EditorGUILayout.Popup("Parameter", currentIndex, parameterOptions);
                        extraConditions[i].parameterName = parameterOptions[currentIndex];
                    }
                    else
                    {
                        extraConditions[i].parameterName = EditorGUILayout.TextField("Parameter", extraConditions[i].parameterName);
                    }
                    extraConditions[i].conditionMode = (AnimatorConditionMode)EditorGUILayout.EnumPopup("Condition Mode", extraConditions[i].conditionMode);
                    extraConditions[i].threshold = EditorGUILayout.FloatField("Threshold", extraConditions[i].threshold);
                    if (GUILayout.Button("Remove Condition"))
                    {
                        extraConditions.RemoveAt(i);
                        i--;
                    }
                    EditorGUILayout.EndVertical();
                }
                if (GUILayout.Button("Add Extra Condition"))
                {
                    extraConditions.Add(new ParameterCondition());
                }
            }
            else
            {
                EditorGUILayout.HelpBox("Animator Controller not found.", MessageType.Info);
            }

            EditorGUILayout.Space();
            scrollPosition = EditorGUILayout.BeginScrollView(scrollPosition);
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("animationClipsList"), true);
            serializedObject.ApplyModifiedProperties();
            EditorGUILayout.EndScrollView();
        }
        else
        {
            animationsDirectory = EditorGUILayout.ObjectField("Animations Directory", animationsDirectory, typeof(DefaultAsset), false) as DefaultAsset;
            if (controller != null)
            {
                var intParams = controller.parameters.Where(p => p.type == AnimatorControllerParameterType.Int).Select(p => p.name).ToArray();
                if (intParams.Length > 0)
                {
                    int currentIndex = System.Array.IndexOf(intParams, selectedIntParameter);
                    if (currentIndex < 0) currentIndex = 0;
                    currentIndex = EditorGUILayout.Popup("Integer Parameter", currentIndex, intParams);
                    selectedIntParameter = intParams[currentIndex];
                }
                else
                {
                    selectedIntParameter = null;
                    EditorGUILayout.HelpBox("No integer parameters found in the animator controller.", MessageType.Warning);
                }
            }
            else
            {
                EditorGUILayout.HelpBox("Animator Controller not found.", MessageType.Info);
            }

            string directoryPath = animationsDirectory != null ? AssetDatabase.GetAssetPath(animationsDirectory) : null;
            if (!string.IsNullOrEmpty(directoryPath) && AssetDatabase.IsValidFolder(directoryPath))
            {
                if (expandedQuickOutfitMenus == null)
                    expandedQuickOutfitMenus = new List<string>();

                var outfitPreview = ApplyQuickOutfitMenuOrder(GetQuickOutfitDirectories(true, false));
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Menu Order Preview", EditorStyles.boldLabel);
                EditorGUILayout.HelpBox("Use Up and Down to order outfits and items inside them. Folder numbers still set the integer value.", MessageType.Info);

                quickOutfitOrderScrollPosition = EditorGUILayout.BeginScrollView(quickOutfitOrderScrollPosition, GUILayout.MaxHeight(300));
                if (outfitPreview.Count == 0)
                {
                    EditorGUILayout.HelpBox("No numbered outfit folders with .anim clips found. Name folders like '0. Outfit Name'.", MessageType.Info);
                }
                else
                {
                    bool orderChanged = false;
                    for (int i = 0; i < outfitPreview.Count; i++)
                    {
                        EditorGUILayout.BeginHorizontal("box");
                        bool wasExpanded = expandedQuickOutfitMenus.Contains(outfitPreview[i].path);
                        bool isExpanded = EditorGUILayout.Foldout(wasExpanded,
                            $"{i + 1}. {outfitPreview[i].name} (int {outfitPreview[i].index}, {outfitPreview[i].clips.Count + 1} items)", true);
                        if (isExpanded != wasExpanded)
                        {
                            if (isExpanded)
                                expandedQuickOutfitMenus.Add(outfitPreview[i].path);
                            else
                                expandedQuickOutfitMenus.Remove(outfitPreview[i].path);
                        }
                        using (new EditorGUI.DisabledScope(i == 0))
                        {
                            if (GUILayout.Button("Up", GUILayout.Width(44)))
                            {
                                MoveQuickOutfitMenuItem(i, i - 1);
                                orderChanged = true;
                            }
                        }
                        using (new EditorGUI.DisabledScope(i == outfitPreview.Count - 1))
                        {
                            if (GUILayout.Button("Down", GUILayout.Width(54)))
                            {
                                MoveQuickOutfitMenuItem(i, i + 1);
                                orderChanged = true;
                            }
                        }
                        EditorGUILayout.EndHorizontal();
                        if (orderChanged)
                            break;

                        if (isExpanded)
                        {
                            bool itemOrderChanged = false;
                            var submenuItemOrder = GetQuickOutfitMenuItemOrder(outfitPreview[i].path, outfitPreview[i].clips);
                            for (int itemIndex = 0; itemIndex < submenuItemOrder.Count; itemIndex++)
                            {
                                string itemKey = submenuItemOrder[itemIndex];
                                string itemName = itemKey == QuickOutfitEnableItemKey
                                    ? "Enable"
                                    : outfitPreview[i].clips.First(clip => NormalizeQuickOutfitAssetPath(AssetDatabase.GetAssetPath(clip)) == itemKey).name;
                                EditorGUILayout.BeginHorizontal();
                                GUILayout.Space(18);
                                EditorGUILayout.LabelField($"{itemIndex + 1}. {itemName}");
                                using (new EditorGUI.DisabledScope(itemIndex == 0))
                                {
                                    if (GUILayout.Button("Up", GUILayout.Width(44)))
                                    {
                                        MoveQuickOutfitSubmenuItem(submenuItemOrder, itemIndex, itemIndex - 1);
                                        itemOrderChanged = true;
                                    }
                                }
                                using (new EditorGUI.DisabledScope(itemIndex == submenuItemOrder.Count - 1))
                                {
                                    if (GUILayout.Button("Down", GUILayout.Width(54)))
                                    {
                                        MoveQuickOutfitSubmenuItem(submenuItemOrder, itemIndex, itemIndex + 1);
                                        itemOrderChanged = true;
                                    }
                                }
                                EditorGUILayout.EndHorizontal();
                                if (itemOrderChanged)
                                    break;
                            }
                            if (itemOrderChanged)
                            {
                                orderChanged = true;
                                break;
                            }
                        }
                    }
                    if (orderChanged)
                        Repaint();
                }
                EditorGUILayout.EndScrollView();
            }
        }

        GUI.enabled =
            controller != null &&
            (!addToVRCMenu || (vrcMenu != null && vrcParameters != null && submenuName != null)) &&
            (!quickOutfits || (animationsDirectory != null &&
                AssetDatabase.IsValidFolder(AssetDatabase.GetAssetPath(animationsDirectory)) &&
                !string.IsNullOrEmpty(selectedIntParameter)));

        if (GUILayout.Button("Add Layers"))
        {
            if (!quickOutfits && !ValidateParameters(controller, addToVRCMenu ? vrcParameters : null,
                animationClipsList.Where(clip => clip != null).Select(clip => (prefix + clip.name, false))))
                return;

            Undo.RecordObject(controller, "Add Bool Layers");
            if (addToVRCMenu)
            {
                Undo.RecordObject(vrcMenu, "Add Bool Layers");
                Undo.RecordObject(vrcParameters, "Add Bool Layers");
            }
            AddNewBoolLayers();
            EditorUtility.SetDirty(controller);
            if (addToVRCMenu)
            {
                EditorUtility.SetDirty(vrcMenu);
                EditorUtility.SetDirty(vrcParameters);
            }
            animationClipsList.Clear();
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }
    }

    private void AddNewBoolLayers()
    {
        if (!quickOutfits)
        {
            foreach (var animationClip in animationClipsList)
            {
                if (animationClip == null)
                    continue;

                AnimatorControllerLayer newLayer = controller.layers.FirstOrDefault(layer => layer.name == (prefix + animationClip.name));
                if (newLayer == null)
                {
                    newLayer = new AnimatorControllerLayer
                    {
                        name = prefix + animationClip.name,
                        stateMachine = new AnimatorStateMachine
                        {
                            name = animationClip.name,
                            hideFlags = HideFlags.HideInHierarchy
                        }
                    };
                    if (AssetDatabase.GetAssetPath(controller) != "")
                        AssetDatabase.AddObjectToAsset(newLayer.stateMachine, AssetDatabase.GetAssetPath(controller));
                    newLayer.defaultWeight = 1f;
                    controller.AddLayer(newLayer);
                }
                else
                {
                    foreach (ChildAnimatorState state in newLayer.stateMachine.states)
                        newLayer.stateMachine.RemoveState(state.state);
                }

                newLayer.stateMachine.entryPosition = new Vector3(490, 0);
                newLayer.stateMachine.exitPosition = new Vector3(490, 50);
                newLayer.stateMachine.anyStatePosition = new Vector3(50, 0);

                newLayer.stateMachine.AddState("Default", new Vector3(250, 0)).writeDefaultValues = true;

                string animationName = animationClip.name;
                AnimatorState animationState = newLayer.stateMachine.AddState(animationName, new Vector3(250, 50));
                animationState.motion = animationClip;
                animationState.writeDefaultValues = true;

                CreateAnimatorTransitions(newLayer.stateMachine, newLayer.name, extraConditions);

                if (addToVRCMenu)
                {
                    AddExpressionParameter(vrcParameters, prefix + animationClip.name, "bool");
                    AddControl(vrcMenu, submenuName, animationClip.name, prefix + animationClip.name, 1.0F);
                }

                Debug.Log($"Successfully added layer <color=#54e354>{newLayer.name}</color>");
            }
        }
        else
        {
            var validDirs = GetQuickOutfitDirectories(true, true);
            if (validDirs.Count == 0 || validDirs.Select(dir => dir.index).Distinct().Count() != validDirs.Count ||
                validDirs.Select(dir => dir.name).Distinct().Count() != validDirs.Count)
            {
                Debug.LogError("Quick Outfits needs at least one outfit and unique folder indices and names.");
                return;
            }

            validDirs = ApplyQuickOutfitMenuOrder(validDirs);

            var requested = validDirs.SelectMany(dir => dir.clips.Select(clip => ($"{dir.name}/{clip.name}", false)))
                .Append((selectedIntParameter, true));
            if (!ValidateParameters(controller, addToVRCMenu ? vrcParameters : null, requested))
                return;

            Debug.Log($"Total valid directories: {validDirs.Count}");

            if (addToVRCMenu)
            {
                AddExpressionParameter(vrcParameters, selectedIntParameter, "int");
                // Build outfit submenus in memory
                var outfitMenus = new List<(string name, VRCExpressionsMenu menu)>();
                string menuBasePath = Path.GetDirectoryName(AssetDatabase.GetAssetPath(vrcMenu)).Replace("\\", "/");
                string submenuFolder = AssetDatabase.IsValidFolder($"{menuBasePath}/Submenu") ? $"{menuBasePath}/Submenu" : menuBasePath;
                if (!AssetDatabase.IsValidFolder($"{submenuFolder}/{submenuName}"))
                {
                    AssetDatabase.CreateFolder(submenuFolder, submenuName);
                }
                string outfitSubmenuPath = $"{submenuFolder}/{submenuName}";

                foreach (var (index, name, path, clips) in validDirs)
                {
                    VRCExpressionsMenu outfitMenu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
                    outfitMenu.name = name;

                    // Add menu controls in the user-selected submenu order.
                    foreach (string itemKey in GetQuickOutfitMenuItemOrder(path, clips))
                    {
                        if (itemKey == QuickOutfitEnableItemKey)
                        {
                            // Keep the Enable toggle available for every outfit index, including zero.
                            outfitMenu.controls.Add(new VRCExpressionsMenu.Control()
                            {
                                name = "Enable",
                                type = VRCExpressionsMenu.Control.ControlType.Toggle,
                                parameter = new VRCExpressionsMenu.Control.Parameter() { name = selectedIntParameter },
                                value = index
                            });
                        }
                        else
                        {
                            var clip = clips.First(animationClip => NormalizeQuickOutfitAssetPath(AssetDatabase.GetAssetPath(animationClip)) == itemKey);
                            string layerName = $"{name}/{clip.name}";
                            AddExpressionParameter(vrcParameters, layerName, "bool");
                            outfitMenu.controls.Add(new VRCExpressionsMenu.Control()
                            {
                                name = clip.name,
                                type = VRCExpressionsMenu.Control.ControlType.Toggle,
                                parameter = new VRCExpressionsMenu.Control.Parameter() { name = layerName },
                                value = 1.0F
                            });
                        }
                    }
                    Debug.Log($"Outfit menu for '{name}' has {outfitMenu.controls.Count} controls before paging");

                    // Create asset for outfitMenu
                    string assetPath = $"{outfitSubmenuPath}/{name}.asset";
                    AssetDatabase.CreateAsset(outfitMenu, AssetDatabase.GenerateUniqueAssetPath(assetPath));

                    // Page the outfit submenu if necessary
                    PageMenuIfNeeded(outfitMenu, name, outfitSubmenuPath);
                    Debug.Log($"Outfit menu for '{name}' has {outfitMenu.controls.Count} controls after paging");

                    outfitMenus.Add((name, outfitMenu));

                    EditorUtility.SetDirty(outfitMenu);
                }

                // Create root submenu
                VRCExpressionsMenu rootSubmenu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
                rootSubmenu.name = submenuName;

                string rootAssetPath = $"{submenuFolder}/{submenuName}.asset";
                AssetDatabase.CreateAsset(rootSubmenu, AssetDatabase.GenerateUniqueAssetPath(rootAssetPath));

                // Add controls for each outfit submenu
                foreach (var (name, menu) in outfitMenus)
                {
                    rootSubmenu.controls.Add(new VRCExpressionsMenu.Control()
                    {
                        name = name,
                        type = VRCExpressionsMenu.Control.ControlType.SubMenu,
                        subMenu = menu
                    });
                }
                Debug.Log($"Added {rootSubmenu.controls.Count} controls to root submenu '{submenuName}' before paging");

                // Page the root submenu if necessary
                PageMenuIfNeeded(rootSubmenu, submenuName, submenuFolder);
                Debug.Log($"Root submenu '{submenuName}' has {rootSubmenu.controls.Count} controls after paging");

                // Add root submenu to main menu if not already present
                SetSubmenuControl(vrcMenu, rootSubmenu, submenuName);

                EditorUtility.SetDirty(rootSubmenu);
            }

            // Create animator layers (unchanged)
            foreach (var (index, name, path, clips) in validDirs)
            {
                string tempPrefix = $"{name}/";
                var tempExtra = new List<ParameterCondition>
                {
                    new ParameterCondition
                    {
                        parameterName = selectedIntParameter,
                        conditionMode = AnimatorConditionMode.Equals,
                        threshold = index
                    }
                };

                foreach (var animationClip in clips)
                {
                    string layerName = tempPrefix + animationClip.name;

                    AnimatorControllerLayer newLayer = controller.layers.FirstOrDefault(layer => layer.name == layerName);
                    if (newLayer == null)
                    {
                        newLayer = new AnimatorControllerLayer
                        {
                            name = layerName,
                            stateMachine = new AnimatorStateMachine
                            {
                                name = animationClip.name,
                                hideFlags = HideFlags.HideInHierarchy
                            }
                        };
                        if (AssetDatabase.GetAssetPath(controller) != "")
                            AssetDatabase.AddObjectToAsset(newLayer.stateMachine, AssetDatabase.GetAssetPath(controller));
                        newLayer.defaultWeight = 1f;
                        controller.AddLayer(newLayer);
                    }
                    else
                    {
                        foreach (ChildAnimatorState state in newLayer.stateMachine.states)
                            newLayer.stateMachine.RemoveState(state.state);
                    }

                    newLayer.stateMachine.entryPosition = new Vector3(490, 0);
                    newLayer.stateMachine.exitPosition = new Vector3(490, 50);
                    newLayer.stateMachine.anyStatePosition = new Vector3(50, 0);

                    newLayer.stateMachine.AddState("Default", new Vector3(250, 0)).writeDefaultValues = true;

                    AnimatorState animationState = newLayer.stateMachine.AddState(animationClip.name, new Vector3(250, 50));
                    animationState.motion = animationClip;
                    animationState.writeDefaultValues = true;

                    CreateAnimatorTransitions(newLayer.stateMachine, layerName, tempExtra);

                    Debug.Log($"Successfully added layer <color=#54e354>{newLayer.name}</color>");
                }
            }
        }
    }

    private List<(int index, string name, string path, List<AnimationClip> clips)> GetQuickOutfitDirectories(bool loadClips, bool logWarnings)
    {
        var outfits = new List<(int index, string name, string path, List<AnimationClip> clips)>();
        string directoryPath = animationsDirectory != null ? AssetDatabase.GetAssetPath(animationsDirectory) : null;
        if (string.IsNullOrEmpty(directoryPath) || !Directory.Exists(directoryPath))
        {
            if (logWarnings)
                Debug.LogError("Selected Animations Directory does not exist.");
            return outfits;
        }

        var regex = new Regex(@"^(\d+)\. (.+)$");
        foreach (var directory in Directory.GetDirectories(directoryPath))
        {
            string directoryName = Path.GetFileName(directory);
            var match = regex.Match(directoryName);
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out int index) || index > 255)
            {
                if (logWarnings)
                    Debug.LogWarning($"Directory '{directoryName}' does not match the required naming pattern (e.g., '0. Set 1') and will be skipped.");
                continue;
            }

            string name = match.Groups[2].Value;
            string[] animationFiles = Directory.GetFiles(directory, "*.anim", SearchOption.TopDirectoryOnly)
                .OrderBy(file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var clips = new List<AnimationClip>();
            if (loadClips)
            {
                clips = animationFiles
                    .Select(file =>
                    {
                        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(file.Replace('\\', '/'));
                        if (clip == null && logWarnings)
                            Debug.LogWarning($"Failed to load animation clip at {file}");
                        return clip;
                    })
                    .Where(clip => clip != null)
                    .ToList();
            }

            bool hasClips = loadClips ? clips.Count > 0 : animationFiles.Length > 0;
            if (!hasClips)
            {
                if (logWarnings)
                    Debug.LogWarning($"No animation clips found in directory '{name}' (index {index}). Skipping.");
                continue;
            }

            outfits.Add((index, name, directory.Replace('\\', '/'), clips));
            if (logWarnings)
                Debug.Log($"Directory '{name}' (index {index}) has {clips.Count} animation clips.");
        }

        outfits.Sort((a, b) => a.index.CompareTo(b.index));
        return outfits;
    }

    private List<(int index, string name, string path, List<AnimationClip> clips)> ApplyQuickOutfitMenuOrder(
        List<(int index, string name, string path, List<AnimationClip> clips)> outfits)
    {
        if (quickOutfitMenuOrder == null)
            quickOutfitMenuOrder = new List<string>();

        quickOutfitMenuOrder.RemoveAll(path => !outfits.Any(outfit => outfit.path == path));
        foreach (var outfit in outfits)
        {
            if (!quickOutfitMenuOrder.Contains(outfit.path))
                quickOutfitMenuOrder.Add(outfit.path);
        }

        var orderedOutfits = quickOutfitMenuOrder
            .Select(path => outfits.First(outfit => outfit.path == path))
            .ToList();

        return orderedOutfits
            .Select(outfit => (
                index: outfit.index,
                name: outfit.name,
                path: outfit.path,
                clips: ApplyQuickOutfitItemOrder(outfit.path, outfit.clips)))
            .ToList();
    }

    private List<string> GetQuickOutfitMenuItemOrder(string outfitPath, List<AnimationClip> clips)
    {
        if (quickOutfitItemOrders == null)
            quickOutfitItemOrders = new List<QuickOutfitItemOrder>();

        var itemOrder = quickOutfitItemOrders.FirstOrDefault(order => order != null && order.outfitPath == outfitPath);
        if (itemOrder == null)
        {
            itemOrder = new QuickOutfitItemOrder { outfitPath = outfitPath };
            quickOutfitItemOrders.Add(itemOrder);
        }
        if (itemOrder.itemKeys == null)
            itemOrder.itemKeys = new List<string>();

        var currentKeys = new List<string> { QuickOutfitEnableItemKey };
        currentKeys.AddRange(clips.Select(clip => NormalizeQuickOutfitAssetPath(AssetDatabase.GetAssetPath(clip))));
        itemOrder.itemKeys.RemoveAll(key => !currentKeys.Contains(key));
        foreach (string key in currentKeys)
        {
            if (!itemOrder.itemKeys.Contains(key))
                itemOrder.itemKeys.Add(key);
        }

        return itemOrder.itemKeys;
    }

    private List<AnimationClip> ApplyQuickOutfitItemOrder(string outfitPath, List<AnimationClip> clips)
    {
        var clipByPath = clips.ToDictionary(
            clip => NormalizeQuickOutfitAssetPath(AssetDatabase.GetAssetPath(clip)),
            clip => clip);
        return GetQuickOutfitMenuItemOrder(outfitPath, clips)
            .Where(key => key != QuickOutfitEnableItemKey)
            .Select(key => clipByPath[key])
            .ToList();
    }

    private static string NormalizeQuickOutfitAssetPath(string path)
    {
        return string.IsNullOrEmpty(path) ? path : path.Replace('\\', '/');
    }

    private void MoveQuickOutfitMenuItem(int sourceIndex, int destinationIndex)
    {
        if (sourceIndex < 0 || sourceIndex >= quickOutfitMenuOrder.Count ||
            destinationIndex < 0 || destinationIndex >= quickOutfitMenuOrder.Count)
            return;

        string path = quickOutfitMenuOrder[sourceIndex];
        quickOutfitMenuOrder.RemoveAt(sourceIndex);
        quickOutfitMenuOrder.Insert(destinationIndex, path);
    }

    private static void MoveQuickOutfitSubmenuItem(List<string> itemOrder, int sourceIndex, int destinationIndex)
    {
        if (sourceIndex < 0 || sourceIndex >= itemOrder.Count ||
            destinationIndex < 0 || destinationIndex >= itemOrder.Count)
            return;

        string itemKey = itemOrder[sourceIndex];
        itemOrder.RemoveAt(sourceIndex);
        itemOrder.Insert(destinationIndex, itemKey);
    }

    private void PageMenuIfNeeded(VRCExpressionsMenu menu, string menuName, string parentPath)
    {
        var queue = new Queue<VRCExpressionsMenu>();
        queue.Enqueue(menu);

        while (queue.Count > 0)
        {
            var currentMenu = queue.Dequeue();
            while (currentMenu.controls.Count > 8)
            {
                VRCExpressionsMenu newPage = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
                int pageNum = 2; // Default to 2
                // Calculate page number based on existing pages
                var existingPages = currentMenu.controls.Where(c => c.type == VRCExpressionsMenu.Control.ControlType.SubMenu && c.name.StartsWith("Page ")).ToList();
                if (existingPages.Count > 0)
                {
                    pageNum = existingPages.Count + 2; // Next number after the existing ones
                }
                newPage.name = $"{menuName.Replace("Page", "").Trim()}Page{pageNum}";
                string pagePath = $"{parentPath}/{newPage.name}.asset";
                AssetDatabase.CreateAsset(newPage, AssetDatabase.GenerateUniqueAssetPath(pagePath));

                // Compute moveCount: leave 7 controls + 1 page control = 8 total in currentMenu
                int moveCount = currentMenu.controls.Count - 7; // Leave 7 regular controls
                // Move the excess controls to newPage
                if (moveCount > 0)
                {
                    for (int i = 7; i < currentMenu.controls.Count; i++)
                    {
                        newPage.controls.Add(currentMenu.controls[i]);
                    }
                    currentMenu.controls.RemoveRange(7, moveCount);
                }

                // Add the page control to currentMenu (after removing, so it now has 7 regular + 1 page = 8)
                currentMenu.controls.Add(new VRCExpressionsMenu.Control()
                {
                    name = $"Page {pageNum}",
                    type = VRCExpressionsMenu.Control.ControlType.SubMenu,
                    subMenu = newPage
                });

                // Queue newPage for further processing if it exceeds 8
                queue.Enqueue(newPage);
                EditorUtility.SetDirty(newPage);
            }
            EditorUtility.SetDirty(currentMenu);
        }
    }

    private void CreateAnimatorTransitions(AnimatorStateMachine layerStateMachine, string layerName, List<ParameterCondition> extraConditionsToUse)
    {
        AddControllerParameter(controller, layerName, "bool");

        ChildAnimatorState animationChildState = layerStateMachine.states.FirstOrDefault(state => state.state.name != "Default");
        if (animationChildState.state == null)
            return;

        AnimatorStateTransition defaultToAnimation = layerStateMachine.defaultState.AddTransition(animationChildState.state);
        defaultToAnimation.AddCondition(AnimatorConditionMode.If, 0, layerName);
        defaultToAnimation.hasExitTime = false;
        defaultToAnimation.duration = 0.0F;

        AnimatorStateTransition animationToDefaultBase = animationChildState.state.AddTransition(layerStateMachine.defaultState);
        animationToDefaultBase.AddCondition(AnimatorConditionMode.IfNot, 0, layerName);
        animationToDefaultBase.hasExitTime = false;
        animationToDefaultBase.duration = 0.0F;

        foreach (var cond in extraConditionsToUse)
        {
            if (!string.IsNullOrEmpty(cond.parameterName))
            {
                defaultToAnimation.AddCondition(cond.conditionMode, cond.threshold, cond.parameterName);
                AnimatorStateTransition extraTransition = animationChildState.state.AddTransition(layerStateMachine.defaultState);
                extraTransition.AddCondition(InvertCondition(cond.conditionMode), cond.threshold, cond.parameterName);
                extraTransition.hasExitTime = false;
                extraTransition.duration = 0.0F;
            }
        }
    }

    private AnimatorConditionMode InvertCondition(AnimatorConditionMode mode)
    {
        switch (mode)
        {
            case AnimatorConditionMode.If:
                return AnimatorConditionMode.IfNot;
            case AnimatorConditionMode.IfNot:
                return AnimatorConditionMode.If;
            case AnimatorConditionMode.Greater:
                return AnimatorConditionMode.Less;
            case AnimatorConditionMode.Less:
                return AnimatorConditionMode.Greater;
            case AnimatorConditionMode.Equals:
                return AnimatorConditionMode.NotEqual;
            case AnimatorConditionMode.NotEqual:
                return AnimatorConditionMode.Equals;
            default:
                return mode;
        }
    }
}
#endif
