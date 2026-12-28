#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using UnityEditor;

[DisallowMultipleComponent, RequireComponent(typeof(Camera))]
public sealed class AutoFaceCenter : MonoBehaviour, VRC.SDKBase.IEditorOnly
{
    public string Warning { get; private set; }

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
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;

        Warning = null;
        var avatar = FindAvatar();
        if (!avatar)
        {
            Warn("No VRC Avatar Descriptor found in this camera's scene.");
            return;
        }

        var meshes = MeasureMeshes(avatar);
        if (!TryCenter(avatar, meshes, out var center))
        {
            Warn("No active face, lip sync or Body mesh, or head/eye bones found.");
            return;
        }

        var camera = GetComponent<Camera>();
        var forward = transform.forward;
        float distance = Mathf.Max(1f, camera.nearClipPlane + 0.1f,
            Vector3.Dot(center - transform.position, forward));
        var position = center - forward * distance;
        if (distance >= camera.farClipPlane)
        {
            Warn("The face is beyond the far clip plane. Increase Far Clip Plane.");
            return;
        }

        // Orthographic size is half the frame height. A 5% top margin leaves
        // 90% of that half-height between the center and the highest bound.
        var up = transform.up;
        var absUp = new Vector3(Mathf.Abs(up.x), Mathf.Abs(up.y), Mathf.Abs(up.z));
        float top = 0f;
        foreach (var bounds in meshes.Values)
        {
            float height = Vector3.Dot(bounds.center - center, up) + Vector3.Dot(bounds.extents, absUp);
            top = Mathf.Max(top, height);
        }

        Undo.RecordObjects(new Object[] { transform, camera }, "Center Face");
        transform.position = position;
        camera.orthographic = true;
        if (top > 0f) camera.orthographicSize = top / 0.9f;
        else Warn("No active mesh extends above the center. Kept the current orthographic size.");
        PrefabUtility.RecordPrefabInstancePropertyModifications(transform);
        PrefabUtility.RecordPrefabInstancePropertyModifications(camera);
    }

    void Warn(string message)
    {
        Warning = message;
        Debug.LogWarning(message, this);
    }

    VRCAvatarDescriptor FindAvatar()
    {
        foreach (var root in gameObject.scene.GetRootGameObjects())
        {
            var avatar = root.GetComponentInChildren<VRCAvatarDescriptor>();
            if (avatar && avatar.gameObject.activeInHierarchy) return avatar;
        }
        return null;
    }

    static Dictionary<Renderer, Bounds> MeasureMeshes(VRCAvatarDescriptor avatar)
    {
        var result = new Dictionary<Renderer, Bounds>();
        var vertices = new List<Vector3>();
        foreach (var renderer in avatar.GetComponentsInChildren<Renderer>())
        {
            if (!renderer.enabled || renderer.forceRenderingOff) continue;
            if (renderer is SkinnedMeshRenderer skin)
            {
                if (!skin.sharedMesh || skin.sharedMesh.vertexCount == 0) continue;
                if (skin.updateWhenOffscreen)
                {
                    result.Add(skin, skin.bounds);
                    continue;
                }

                // Switching Update When Offscreen on can return stale bounds until
                // the next skinning pass. Compute the current world AABB immediately.
                var scratch = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                try
                {
                    skin.BakeMesh(scratch, true);
                    scratch.GetVertices(vertices);
                    if (vertices.Count == 0) continue;
                    var matrix = skin.transform.localToWorldMatrix;
                    var bounds = new Bounds(matrix.MultiplyPoint3x4(vertices[0]), Vector3.zero);
                    for (int i = 1; i < vertices.Count; i++)
                        bounds.Encapsulate(matrix.MultiplyPoint3x4(vertices[i]));
                    result.Add(skin, bounds);
                }
                finally
                {
                    DestroyImmediate(scratch);
                }
            }
            else if (renderer is MeshRenderer && renderer.TryGetComponent(out MeshFilter filter)
                     && filter.sharedMesh && filter.sharedMesh.vertexCount > 0)
                result.Add(renderer, renderer.bounds);
        }
        return result;
    }

    static bool TryCenter(VRCAvatarDescriptor avatar, Dictionary<Renderer, Bounds> meshes, out Vector3 center)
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
            foreach (var mesh in avatar.GetComponentsInChildren<SkinnedMeshRenderer>())
                if (mesh.transform != avatar.transform && mesh.name == "Body")
                {
                    Include(mesh);
                    if (found) break;
                }

        var animator = avatar.GetComponent<Animator>();
        bool humanoid = animator && animator.avatar && animator.avatar.isValid && animator.isHuman;
        Transform Bone(HumanBodyBones bone) => humanoid ? animator.GetBoneTransform(bone) : null;
        var left = Bone(HumanBodyBones.LeftEye);
        var right = Bone(HumanBodyBones.RightEye);
        if (found)
        {
            if (!left || !right)
            {
                left = avatar.customEyeLookSettings.leftEye;
                right = avatar.customEyeLookSettings.rightEye;
            }
            center = left && right ? (left.position + right.position) * 0.5f : bounds.center;
            return true;
        }

        // Unity's Center handle uses the midpoint of the selection's extents.
        foreach (var bone in new[] { Bone(HumanBodyBones.Head), left, right })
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
    public override void OnInspectorGUI()
    {
        var component = (AutoFaceCenter)target;
        using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            if (GUILayout.Button("Center Face")) component.CenterFace();
        if (!string.IsNullOrEmpty(component.Warning))
            EditorGUILayout.HelpBox(component.Warning, MessageType.Warning);
    }
}
#endif
