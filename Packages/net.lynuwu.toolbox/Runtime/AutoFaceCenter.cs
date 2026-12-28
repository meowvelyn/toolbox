#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using UnityEditor;

[ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(Camera))]
public sealed class AutoFaceCenter : MonoBehaviour, VRC.SDKBase.IEditorOnly
{
    public enum FramingMode { Center, LookAt }
    enum RefreshRate
    {
        [InspectorName("10 Hz")] Hz10 = 10,
        [InspectorName("24 Hz")] Hz24 = 24,
        [InspectorName("30 Hz")] Hz30 = 30,
        [InspectorName("60 Hz")] Hz60 = 60
    }

    [SerializeField] FramingMode mode = FramingMode.Center;
    [SerializeField, Tooltip("Follow changes automatically in Edit Mode.")]
    bool liveUpdate = false;
    [SerializeField, Tooltip("Target checks per second. The editor may run slower under load.")]
    RefreshRate refreshRate = RefreshRate.Hz10;
    [SerializeField] bool lockSize = false;
    [SerializeField, Tooltip("Avatar used for automatic targeting and mesh bounds. Defaults to the first active avatar in this scene.")]
    VRCAvatarDescriptor avatarOverride = null;
    [SerializeField, Tooltip("Aim at this transform instead of the detected face. Avatar mesh bounds still determine zoom.")]
    Transform targetOverride = null;

    public string Warning { get; private set; }
    internal event System.Action WarningChanged;
    double nextUpdate;
    readonly List<GameObject> roots = new List<GameObject>();
    readonly List<Renderer> renderers = new List<Renderer>();
    Dictionary<Renderer, Bounds> meshes = new Dictionary<Renderer, Bounds>();
    readonly List<Vector3> vertices = new List<Vector3>();
    [System.NonSerialized] Mesh scratch;
    readonly Dictionary<SkinnedMeshRenderer, SkinCache> skinCache = new Dictionary<SkinnedMeshRenderer, SkinCache>();
    VRCAvatarDescriptor measuredAvatar;
    Matrix4x4 lastRoot;
    int generation;
    bool usedEyeShortcut;
    bool framed;
    Vector3 lastCenter;
    (Vector3 position, Quaternion rotation, bool ortho, float size, float near, float far, FramingMode mode) lastView;

    void OnValidate()
    {
        framed = false;
        nextUpdate = 0;
    }

    void OnEnable()
    {
        nextUpdate = 0;
        EditorApplication.update += OnEditorUpdate;
    }

    void OnDisable()
    {
        EditorApplication.update -= OnEditorUpdate;
        ReleaseScratch();
    }

    void ReleaseScratch()
    {
        framed = false;
        measuredAvatar = null;
        skinCache.Clear();
        previous.Clear();
        if (scratch) DestroyImmediate(scratch);
        roots.Clear();
        renderers.Clear();
        meshes.Clear();
        vertices.Clear();
        vertices.TrimExcess();
    }

    void OnEditorUpdate()
    {
        if (!liveUpdate)
        {
            if (framed || scratch || measuredAvatar) ReleaseScratch();
            return;
        }
        if (!isActiveAndEnabled || EditorApplication.isPlayingOrWillChangePlaymode ||
            EditorApplication.isCompiling || EditorApplication.isUpdating ||
            !gameObject.scene.isLoaded || UnityEditor.SceneManagement.EditorSceneManager.IsPreviewScene(gameObject.scene))
            return;

        double now = EditorApplication.timeSinceStartup;
        if (now < nextUpdate) return;
        // Keep the cadence across uneven editor ticks, without catching up after a stall.
        double period = 1.0 / (int)refreshRate;
        nextUpdate = now - nextUpdate >= period ? now + period : nextUpdate + period;
        Frame(true);
    }

    // Defer rendering until Unity finishes attaching or resetting the component.
    void Reset()
    {
        EditorApplication.delayCall += () =>
        {
            if (this && isActiveAndEnabled)
                CenterFace();
        };
    }

    [ContextMenu("Center Face")]
    public void CenterFace()
    {
        try { Frame(false); }
        finally { if (!liveUpdate || !isActiveAndEnabled) ReleaseScratch(); }
    }

    void Frame(bool automatic)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;

        // An explicit aim point and manual zoom need no avatar measurements.
        var avatar = lockSize && targetOverride ? null : avatarOverride ? avatarOverride : FindAvatar();
        bool reuse = automatic && framed && ReferenceEquals(measuredAvatar, avatar);
        framed = false;
        if (!avatar && !targetOverride)
        {
            Warn("No VRC Avatar Descriptor found in this camera's scene.");
            return;
        }

        Vector3 center = default;
        bool eyesOnly = lockSize && !targetOverride && TryEyeCenter(avatar, out center) &&
                        HasFaceMesh(avatar);
        reuse &= eyesOnly == usedEyeShortcut;
        usedEyeShortcut = eyesOnly;
        if (!reuse)
        {
            skinCache.Clear();
            meshes.Clear();
        }
        measuredAvatar = avatar;
        if (avatar && !eyesOnly)
        {
            var root = avatar.transform.localToWorldMatrix;
            bool full = !automatic || (reuse && !lastRoot.Equals(root));
            lastRoot = root;
            if (full) generation++;
            renderers.Clear();
            avatar.GetComponentsInChildren(false, renderers);
            if (MeasureMeshes(avatar, full)) reuse = false;
        }
        if (targetOverride) center = targetOverride.position;
        else if (!eyesOnly && !TryCenter(avatar, out center))
        {
            Warn("No active face, lip sync or Body mesh, or head/eye bones found.");
            return;
        }

        var camera = GetComponent<Camera>();
        if (reuse && lastCenter.Equals(center) && lastView.Equals(View(camera)))
        {
            framed = true;
            return;
        }
        var position = transform.position;
        Quaternion rotation;
        float distance;
        if (mode == FramingMode.LookAt)
        {
            var direction = center - position;
            distance = direction.magnitude;
            if (distance < 0.00001f)
            {
                Warn("Look At needs a target away from the camera position.");
                return;
            }
            var upHint = Vector3.Cross(direction.normalized, Vector3.up).sqrMagnitude < 0.000001f
                ? Vector3.forward : Vector3.up;
            rotation = Quaternion.LookRotation(direction, upHint);
        }
        else
        {
            rotation = Quaternion.Euler(0f, 180f, 0f);
            distance = Mathf.Max(1f, camera.nearClipPlane + 0.1f, position.z - center.z);
            position = center + Vector3.forward * distance;
        }

        // Orthographic size is half the frame height. A 5% top margin leaves
        // 90% of that half-height between the center and the highest bound.
        float top = 0f;
        if (!lockSize)
        {
            var up = rotation * Vector3.up;
            var absUp = new Vector3(Mathf.Abs(up.x), Mathf.Abs(up.y), Mathf.Abs(up.z));
            foreach (var bounds in meshes.Values)
            {
                float height = Vector3.Dot(bounds.center - center, up) + Vector3.Dot(bounds.extents, absUp);
                top = Mathf.Max(top, height);
            }
        }

        if (distance <= camera.nearClipPlane || distance >= camera.farClipPlane)
            Warn("The target is outside the camera's clipping range. Check the near and far clip planes.");
        else if (!lockSize && top <= 0f)
            Warn("No active mesh extends above the target. Kept the current orthographic size.");
        else Warn(null);

        float size = top > 0f ? top / 0.9f : camera.orthographicSize;
        bool move = mode == FramingMode.Center && transform.position != position;
        bool rotate = (transform.forward - rotation * Vector3.forward).sqrMagnitude > 1e-10f ||
                      (transform.up - rotation * Vector3.up).sqrMagnitude > 1e-10f;
        bool resize = !lockSize && !Mathf.Approximately(size, camera.orthographicSize);
        bool setProjection = !camera.orthographic;
        bool changed = move || rotate || resize || setProjection;
        if (changed && !automatic) Undo.RecordObjects(new Object[] { transform, camera }, "Center Face");
        if (move) transform.position = position;
        if (rotate) transform.rotation = rotation;
        if (move || rotate) PrefabUtility.RecordPrefabInstancePropertyModifications(transform);
        if (resize || setProjection)
        {
            if (setProjection) camera.orthographic = true;
            if (resize) camera.orthographicSize = size;
            PrefabUtility.RecordPrefabInstancePropertyModifications(camera);
        }
        // Compare against the applied world pose, not the pre-framing position.
        lastView = View(camera);
        lastCenter = center;
        framed = true;
        if (automatic && changed)
        {
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
            EditorApplication.QueuePlayerLoopUpdate();
        }
    }

    void Warn(string message)
    {
        if (Warning == message) return;
        Warning = message;
        if (message != null) Debug.LogWarning(message, this);
        WarningChanged?.Invoke();
    }

    VRCAvatarDescriptor FindAvatar()
    {
        gameObject.scene.GetRootGameObjects(roots);
        foreach (var root in roots)
        {
            var avatar = root.GetComponentInChildren<VRCAvatarDescriptor>();
            if (avatar && avatar.gameObject.activeInHierarchy) return avatar;
        }
        return null;
    }

    (Vector3, Quaternion, bool, float, float, float, FramingMode) View(Camera camera) =>
        (transform.position, transform.rotation, camera.orthographic, camera.orthographicSize,
            camera.nearClipPlane, camera.farClipPlane, mode);

    // Cache only the bones that can influence this mesh. Non-readable meshes
    // use every assigned bone, so they can still be measured safely.
    sealed class SkinCache
    {
        public readonly Mesh mesh;
        public readonly int revision;
        public readonly int meshRevision;
        public Bounds bounds;
        public int generation = -1;
        readonly Transform[] bones;
        readonly Matrix4x4[] pose;
        readonly float[] weights;
        Matrix4x4 world;
        readonly Transform rootBone;

        public SkinCache(SkinnedMeshRenderer skin, Mesh source, int rendererVersion, int meshVersion)
        {
            mesh = source;
            revision = rendererVersion;
            meshRevision = meshVersion;
            rootBone = skin.rootBone;
            bones = Influences(source, skin.bones);
            pose = new Matrix4x4[bones.Length];
            weights = new float[source.blendShapeCount];
        }

        static Transform[] Influences(Mesh source, Transform[] all)
        {
            if (!source.isReadable || all.Length == 0) return all;
            var used = new bool[all.Length];
            int count = 0;
            // Unity owns this view. Consume it before returning.
            foreach (var weight in source.GetAllBoneWeights())
            {
                if (weight.weight <= 0f) continue;
                int index = weight.boneIndex;
                if ((uint)index >= all.Length) return all;
                if (used[index]) continue;
                used[index] = true;
                count++;
            }
            if (count == 0 || count == all.Length) return all;
            var result = new Transform[count];
            int next = 0;
            for (int i = 0; i < all.Length; i++)
                if (used[i]) result[next++] = all[i];
            return result;
        }

        public bool PoseChanged(SkinnedMeshRenderer skin, Matrix4x4 matrix)
        {
            bool changed = !world.Equals(matrix);
            world = matrix;
            for (int i = 0; i < bones.Length; i++)
            {
                var bone = bones[i];
                var current = bone ? bone.localToWorldMatrix : default;
                if (pose[i].Equals(current)) continue;
                changed = true;
                pose[i] = current;
            }
            for (int i = 0; i < weights.Length; i++)
            {
                float value = skin.GetBlendShapeWeight(i);
                if (weights[i] == value) continue;
                changed = true;
                weights[i] = value;
            }
            return changed;
        }

        public bool Matches(SkinnedMeshRenderer skin, Mesh source, int rendererVersion, int meshVersion) =>
            mesh == source && revision == rendererVersion && meshRevision == meshVersion &&
            rootBone == skin.rootBone && weights.Length == source.blendShapeCount;
    }

    bool MeasureSkin(SkinnedMeshRenderer skin, Mesh source, bool full, out Bounds bounds)
    {
        var matrix = skin.transform.localToWorldMatrix;
        SkinCache entry = null;
        if (!full)
        {
            int revision = EditorUtility.GetDirtyCount(skin);
            int meshRevision = EditorUtility.GetDirtyCount(source);
            if (!skinCache.TryGetValue(skin, out entry) || !entry.Matches(skin, source, revision, meshRevision))
            {
                entry = new SkinCache(skin, source, revision, meshRevision);
                skinCache[skin] = entry;
            }
            if (!entry.PoseChanged(skin, matrix) && entry.generation == generation)
            {
                bounds = entry.bounds;
                return true;
            }
            entry.generation = -1;
        }

        // Full avatar movement takes the original path without per-bone scans.
        if (!scratch) scratch = new Mesh { hideFlags = HideFlags.HideAndDontSave };
        skin.BakeMesh(scratch, true);
        scratch.GetVertices(vertices);
        bounds = default;
        if (vertices.Count == 0) return false;
        bounds = WorldBounds(vertices, matrix);
        if (entry != null)
        {
            entry.bounds = bounds;
            entry.generation = generation;
        }
        return true;
    }

    Dictionary<Renderer, Bounds> previous = new Dictionary<Renderer, Bounds>();

    bool MeasureMeshes(VRCAvatarDescriptor avatar, bool full)
    {
        (previous, meshes) = (meshes, previous);
        meshes.Clear();
        bool changed = full;
        foreach (var renderer in renderers)
        {
            if (!Eligible(renderer, avatar)) continue;
            Bounds bounds;
            if (renderer is SkinnedMeshRenderer skin)
            {
                var source = skin.sharedMesh;
                if (!source || source.vertexCount == 0) continue;
                if (skin.updateWhenOffscreen)
                {
                    skinCache.Remove(skin);
                    bounds = skin.bounds;
                }
                else if (!MeasureSkin(skin, source, full, out bounds)) continue;
            }
            else if (renderer is MeshRenderer && renderer.TryGetComponent(out MeshFilter filter)
                     && filter.sharedMesh && filter.sharedMesh.vertexCount > 0)
                bounds = renderer.bounds;
            else continue;
            meshes.Add(renderer, bounds);
            if (!changed && (!previous.TryGetValue(renderer, out var old) || !old.Equals(bounds)))
                changed = true;
        }
        return changed || meshes.Count != previous.Count;
    }

    static bool Eligible(Renderer renderer, VRCAvatarDescriptor avatar) =>
        renderer.transform != avatar.transform && renderer.gameObject.activeInHierarchy &&
        renderer.enabled && !renderer.forceRenderingOff;

    bool HasFaceMesh(VRCAvatarDescriptor avatar)
    {
        bool Valid(SkinnedMeshRenderer skin) => skin && Eligible(skin, avatar) &&
            skin.transform.IsChildOf(avatar.transform) && skin.sharedMesh && skin.sharedMesh.vertexCount > 0;

        // Only existence matters here. All three sources use the same eye midpoint.
        if (Valid(avatar.VisemeSkinnedMesh)) return true;
        using (var descriptor = new SerializedObject(avatar))
        {
            var tracking = descriptor.FindProperty("faceTrackingMeshes");
            if (tracking != null && tracking.isArray)
                for (int i = 0; i < tracking.arraySize; i++)
                    if (Valid(tracking.GetArrayElementAtIndex(i).objectReferenceValue as SkinnedMeshRenderer))
                        return true;
        }
        avatar.GetComponentsInChildren(false, renderers);
        foreach (var renderer in renderers)
            if (renderer is SkinnedMeshRenderer skin && skin.name == "Body" && Valid(skin)) return true;
        return false;
    }

    static Transform Bone(Animator animator, HumanBodyBones bone) =>
        animator && animator.avatar && animator.avatar.isValid && animator.isHuman
            ? animator.GetBoneTransform(bone) : null;

    static bool TryEyeCenter(VRCAvatarDescriptor avatar, out Vector3 center)
    {
        var animator = avatar.GetComponent<Animator>();
        var left = Bone(animator, HumanBodyBones.LeftEye);
        var right = Bone(animator, HumanBodyBones.RightEye);
        if (!left || !right)
        {
            left = avatar.customEyeLookSettings.leftEye;
            right = avatar.customEyeLookSettings.rightEye;
        }
        center = default;
        if (!left || !right) return false;
        center = (left.position + right.position) * 0.5f;
        return true;
    }

    static Bounds WorldBounds(List<Vector3> points, Matrix4x4 m)
    {
        // Inline MultiplyPoint3x4 in the hot loop. Transforming local bounds
        // corners instead of vertices would overestimate rotated meshes.
        var first = m.MultiplyPoint3x4(points[0]);
        float minX = first.x, minY = first.y, minZ = first.z;
        float maxX = minX, maxY = minY, maxZ = minZ;
        int count = points.Count;
        for (int i = 1; i < count; i++)
        {
            var v = points[i];
            float x = m.m00 * v.x + m.m01 * v.y + m.m02 * v.z + m.m03;
            float y = m.m10 * v.x + m.m11 * v.y + m.m12 * v.z + m.m13;
            float z = m.m20 * v.x + m.m21 * v.y + m.m22 * v.z + m.m23;
            if (x < minX) minX = x; else if (x > maxX) maxX = x;
            if (y < minY) minY = y; else if (y > maxY) maxY = y;
            if (z < minZ) minZ = z; else if (z > maxZ) maxZ = z;
        }
        var bounds = new Bounds();
        bounds.SetMinMax(new Vector3(minX, minY, minZ), new Vector3(maxX, maxY, maxZ));
        return bounds;
    }

    bool TryCenter(VRCAvatarDescriptor avatar, out Vector3 center)
    {
        Bounds bounds = default;
        bool found = false;
        void Include(SkinnedMeshRenderer mesh)
        {
            if (!mesh || !meshes.TryGetValue(mesh, out var measured)) return;
            if (found) bounds.Encapsulate(measured);
            else bounds = measured;
            found = true;
        }

        // SDK 3.10.5 predates this serialized list. Keep the older SDK fallbacks available.
        using (var descriptor = new SerializedObject(avatar))
        {
            var tracking = descriptor.FindProperty("faceTrackingMeshes");
            if (tracking != null && tracking.isArray)
                for (int i = 0; i < tracking.arraySize; i++)
                    Include(tracking.GetArrayElementAtIndex(i).objectReferenceValue as SkinnedMeshRenderer);
        }
        if (!found) Include(avatar.VisemeSkinnedMesh);
        if (!found)
            foreach (var renderer in renderers)
                if (renderer is SkinnedMeshRenderer mesh && mesh.name == "Body")
                {
                    Include(mesh);
                    if (found) break;
                }

        if (found)
        {
            if (!TryEyeCenter(avatar, out center)) center = bounds.center;
            return true;
        }

        var animator = avatar.GetComponent<Animator>();
        var left = Bone(animator, HumanBodyBones.LeftEye);
        var right = Bone(animator, HumanBodyBones.RightEye);
        // Unity's Center handle uses the midpoint of the selection's extents.
        foreach (var bone in new[] { Bone(animator, HumanBodyBones.Head), left, right })
        {
            if (!bone) continue;
            if (found) bounds.Encapsulate(bone.position);
            else bounds = new Bounds(bone.position, Vector3.zero);
            found = true;
        }
        center = bounds.center;
        return found;
    }
}

[CustomEditor(typeof(AutoFaceCenter))]
internal sealed class AutoFaceCenterEditor : Editor
{
    void OnEnable()
    {
        if (target is AutoFaceCenter component) component.WarningChanged += Repaint;
    }

    void OnDisable()
    {
        if (target is AutoFaceCenter component) component.WarningChanged -= Repaint;
    }

    public override void OnInspectorGUI()
    {
        var component = (AutoFaceCenter)target;
        using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("mode"));
            var live = serializedObject.FindProperty("liveUpdate");
            EditorGUILayout.PropertyField(live);
            if (live.boolValue) EditorGUILayout.PropertyField(serializedObject.FindProperty("refreshRate"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("avatarOverride"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("targetOverride"));
            var sizeLock = serializedObject.FindProperty("lockSize");
            bool locked = GUILayout.Toggle(sizeLock.boolValue,
                new GUIContent("Lock Size", "Keep the camera's orthographic size editable while aiming."), "Button");
            if (locked != sizeLock.boolValue) sizeLock.boolValue = locked;
            serializedObject.ApplyModifiedProperties();
            if (GUILayout.Button("Center Face")) component.CenterFace();
        }
        if (!string.IsNullOrEmpty(component.Warning))
            EditorGUILayout.HelpBox(component.Warning, MessageType.Warning);
    }
}
#endif
