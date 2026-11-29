using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Differentiates EasyRoads3D road classes (Primary / Regular / Village) by their baked
/// line markings. Generates marking textures procedurally, builds URP/Lit materials from
/// them, and assigns the right material to every ER road object by name.
///
/// Usage: EastJavaRacing > Apply Road Class Materials (EasyRoads)
/// </summary>
public static class ERRoadClassMaterials
{
    // ------------------------------------------------------------- classification

    /// <summary>Road names that must always use a specific class, checked with Contains().</summary>
    static readonly (string namePart, RoadClass cls)[] NameOverrides =
    {
        ("National", RoadClass.Primary),
    };

    static readonly string[] RegularNameHints = { "City Road", " to " }; // "Bilitar to Srenget", "Blitar City Road 1", ...

    enum RoadClass { Primary, Regular, Village }

    const string NetworkRootName = "Blitar Road Network";
    const string RoadObjectsContainer = "Road Objects";

    const string GeneratedDir = "Assets/Materials/Generated";
    const string RegularMaterialPath = "Assets/Materials/RegularRoad_Asphalt.mat";
    const string VillageMaterialPath = "Assets/Materials/VillageRoad_Asphalt.mat";

    // ------------------------------------------------------------- menu

    [MenuItem("EastJavaRacing/Apply Road Class Materials (EasyRoads)")]
    public static void Apply()
    {
        var regular = CreateRoadMaterial(RegularMaterialPath, GenerateMarkingTexture("RegularRoad_Lines", whiteEdges: true));
        var village = CreateRoadMaterial(VillageMaterialPath, GeneratePlainTexture("VillageRoad_Aspahlt"));
        var primary = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/PrimaryRoad_Asphalt.mat");
        if (primary == null)
        {
            Debug.LogError("ERRoadClassMaterials: PrimaryRoad_Asphalt.mat missing — run 'EastJavaRacing > Apply Asphalt to Primary Roads' first.");
            return;
        }

        var root = GameObject.Find(NetworkRootName);
        if (root == null)
        {
            Debug.LogError($"ERRoadClassMaterials: no '{NetworkRootName}' object in scene.");
            return;
        }

        // Roads live under <root>/Road Objects (see hierarchy in the ER network root).
        Transform container = null;
        foreach (Transform child in root.transform)
            if (child.name == RoadObjectsContainer) { container = child; break; }
        if (container == null) container = root.transform; // fall back to scanning everything

        int primaryCount = 0, regularCount = 0, villageCount = 0;
        foreach (var road in container.GetComponentsInChildren<Transform>(true))
        {
            if (road == container) continue;
            // ER road objects carry a MeshRenderer + ERRoadExt; skip connection/marker helpers.
            var meshRenderer = road.GetComponent<MeshRenderer>();
            if (meshRenderer == null) continue;

            var cls = Classify(road.name);
            meshRenderer.sharedMaterial = cls == RoadClass.Primary ? primary
                                        : cls == RoadClass.Regular ? regular
                                        : village;
            EditorUtility.SetDirty(meshRenderer);

            if (cls == RoadClass.Primary) primaryCount++;
            else if (cls == RoadClass.Regular) regularCount++;
            else villageCount++;
        }

        AssetDatabase.SaveAssets();
        Debug.Log($"ERRoadClassMaterials: applied — {primaryCount} primary, {regularCount} regular, {villageCount} village. Save the scene to persist.");
    }

    static RoadClass Classify(string roadName)
    {
        foreach (var (part, cls) in NameOverrides)
            if (roadName.Contains(part)) return cls;
        foreach (var hint in RegularNameHints)
            if (roadName.Contains(hint)) return RoadClass.Regular;
        return RoadClass.Village; // road_00xx and anything unnamed
    }

    // ------------------------------------------------------------- materials

    static Material CreateRoadMaterial(string path, Texture2D baseMap)
    {
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Standard"); // same fallback as BlitarRayaV03Builder
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path).Replace('\\', '/'));
            material = new Material(shader);
            AssetDatabase.CreateAsset(material, path);
        }

        var normal = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/EasyRoads3D/textures/roads/road_N.png");
        if (baseMap != null)
        {
            if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", baseMap);
            if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", baseMap);
        }
        if (normal != null)
        {
            if (material.HasProperty("_BumpMap")) material.SetTexture("_BumpMap", normal);
            if (material.HasProperty("_BumpScale")) material.SetFloat("_BumpScale", 0.35f);
            material.EnableKeyword("_NORMALMAP");
        }
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
        if (material.HasProperty("_Color")) material.SetColor("_Color", Color.white);
        if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0.18f);
        EditorUtility.SetDirty(material);
        return material;
    }

    // ------------------------------------------------------------- texture generation
    // Layout matches ER full-width road UVs: u spans the road width, v tiles along the
    // road length, so edge/center lines run vertically (along v) in the texture.

    const int Size = 512;
    const float EdgeInsetU = 0.03f;   // line center inset from each road edge, in u
    const float LineWidthU = 0.025f;  // line half-width, in u (≈0.25 m on a 10 m road)
    const float DashDuty = 0.35f;     // fraction of v that is painted (dash)

    static Color32 Orange = new Color32(232, 116, 28, 255);   // GT4-style warm edge line
    static Color32 White = new Color32(235, 235, 228, 255);

    /// <summary>Asphalt with solid edge lines and a dashed center line.</summary>
    static Texture2D GenerateMarkingTexture(string assetName, bool whiteEdges)
    {
        var tex = new Texture2D(Size, Size, TextureFormat.RGBA32, true)
        {
            name = assetName,
            wrapMode = TextureWrapMode.Repeat,
            filterMode = FilterMode.Bilinear,
            anisoLevel = 4,
        };
        var edgeColor = whiteEdges ? White : Orange;
        var pixels = new Color32[Size * Size];
        var rng = new System.Random(assetName.GetHashCode());

        for (int y = 0; y < Size; y++)
        {
            bool dashOn = (y % 64) < (int)(64 * DashDuty); // dashed center, ~35% duty
            for (int x = 0; x < Size; x++)
            {
                float u = x / (float)(Size - 1);
                var c = AsphaltPixel(rng);

                if (InLine(u, EdgeInsetU)) c = edgeColor;
                if (InLine(u, 1f - EdgeInsetU)) c = edgeColor;
                if (dashOn && InLine(u, 0.5f)) c = White;

                pixels[y * Size + x] = c;
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(true);
        return SaveTexture(tex, assetName);
    }

    /// <summary>Plain worn asphalt, no markings (village roads).</summary>
    static Texture2D GeneratePlainTexture(string assetName)
    {
        var tex = new Texture2D(Size, Size, TextureFormat.RGBA32, true)
        {
            name = assetName,
            wrapMode = TextureWrapMode.Repeat,
            filterMode = FilterMode.Bilinear,
            anisoLevel = 4,
        };
        var pixels = new Color32[Size * Size];
        var rng = new System.Random(assetName.GetHashCode());

        for (int i = 0; i < pixels.Length; i++)
        {
            var c = AsphaltPixel(rng);
            // darker, patchier surface so village roads read as worn/gravel-ish
            byte wear = (byte)(rng.Next(0, 32) - 16);
            c.r = ClampByte(c.r + wear); c.g = ClampByte(c.g + wear); c.b = ClampByte(c.b + wear);
            pixels[i] = c;
        }
        tex.SetPixels32(pixels);
        tex.Apply(true);
        return SaveTexture(tex, assetName);
    }

    static Color32 AsphaltPixel(System.Random rng)
    {
        const byte baseGray = 104;
        int n = rng.Next(-14, 15);
        return new Color32(ClampByte(baseGray + n), ClampByte(baseGray + n), ClampByte(baseGray + n - 2), 255);
    }

    static bool InLine(float u, float center) =>
        Mathf.Abs(u - center) < LineWidthU;

    static byte ClampByte(int v) => (byte)Mathf.Clamp(v, 0, 255);

    static Texture2D SaveTexture(Texture2D tex, string assetName)
    {
        Directory.CreateDirectory(GeneratedDir);
        string path = $"{GeneratedDir}/{assetName}.png";
        File.WriteAllBytes(path, tex.EncodeToPNG());
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.wrapMode = TextureWrapMode.Repeat;
        importer.filterMode = FilterMode.Bilinear;
        importer.anisoLevel = 4;
        importer.sRGBTexture = true;
        importer.mipmapEnabled = true;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }
}
