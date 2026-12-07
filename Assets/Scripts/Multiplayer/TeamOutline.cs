using System.Collections.Generic;
using UnityEngine;

/// <summary>Creates back-face expanded renderers for an x-ray-free team outline.</summary>
public sealed class TeamOutline : MonoBehaviour
{
    [SerializeField, Min(0.001f)] private float width = 0.025f;
    private readonly List<Material> runtimeMaterials = new();

    public void Build(Color color)
    {
        Clear();
        Shader shader = Shader.Find("HideAndKill/TeamOutline");
        if (shader == null) { Debug.LogWarning("TeamOutline shader was not found.", this); return; }
        foreach (SkinnedMeshRenderer source in GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!source.enabled || source.sharedMesh == null) continue;
            GameObject shell = new GameObject(source.name + " Outline", typeof(SkinnedMeshRenderer));
            shell.transform.SetParent(source.transform.parent, false);
            // The shell is a sibling so it uses the same skinned local space.
            shell.transform.localPosition = source.transform.localPosition;
            shell.transform.localRotation = source.transform.localRotation;
            shell.transform.localScale = source.transform.localScale;
            SkinnedMeshRenderer outline = shell.GetComponent<SkinnedMeshRenderer>();
            outline.sharedMesh = source.sharedMesh; outline.bones = source.bones; outline.rootBone = source.rootBone;
            outline.localBounds = source.localBounds; outline.localBounds.Expand(width * 2f); outline.updateWhenOffscreen = source.updateWhenOffscreen;
            outline.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; outline.receiveShadows = false;
            outline.sharedMaterial = MakeMaterial(shader, color);
        }
        foreach (MeshRenderer source in GetComponentsInChildren<MeshRenderer>(true))
        {
            MeshFilter filter = source.GetComponent<MeshFilter>();
            if (!source.enabled || filter == null || filter.sharedMesh == null) continue;
            GameObject shell = new GameObject(source.name + " Outline", typeof(MeshFilter), typeof(MeshRenderer));
            shell.transform.SetParent(source.transform, false);
            shell.GetComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            MeshRenderer outline = shell.GetComponent<MeshRenderer>();
            outline.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; outline.receiveShadows = false;
            outline.sharedMaterial = MakeMaterial(shader, color);
        }
    }

    private Material MakeMaterial(Shader shader, Color color)
    {
        Material material = new Material(shader) { name = "Runtime Team Outline", hideFlags = HideFlags.DontSave };
        material.SetColor("_OutlineColor", color); material.SetFloat("_OutlineWidth", width);
        runtimeMaterials.Add(material); return material;
    }
    private void Clear()
    {
        foreach (Transform child in transform)
            if (child.name.EndsWith(" Outline")) Destroy(child.gameObject);
        foreach (Material material in runtimeMaterials) if (material != null) Destroy(material);
        runtimeMaterials.Clear();
    }
    private void OnDestroy() { foreach (Material material in runtimeMaterials) if (material != null) Destroy(material); }
}
