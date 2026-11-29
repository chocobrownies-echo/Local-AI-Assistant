using UnityEngine;
using UnityEngine.SceneManagement;

[DefaultExecutionOrder(-10000)]
[DisallowMultipleComponent]
public sealed class RoadSystemSelector : MonoBehaviour
{
    public enum RoadSystem
    {
        EasyRoads,
        RoadsV3,
        Both
    }

    [SerializeField] private RoadSystem activeRoadSystem = RoadSystem.EasyRoads;
    [SerializeField] private GameObject easyRoadsRoot;
    [SerializeField] private GameObject roadsV3Root;

    private void Awake()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (easyRoadsRoot == null)
            easyRoadsRoot = FindRoot(scene, "Blitar Road Network");
        if (roadsV3Root == null)
            roadsV3Root = FindRoot(scene, "Roads_V3");

        bool useEasyRoads = activeRoadSystem != RoadSystem.RoadsV3;
        bool useRoadsV3 = activeRoadSystem != RoadSystem.EasyRoads;

        SetRootActive(easyRoadsRoot, useEasyRoads, "Blitar Road Network");
        SetRootActive(roadsV3Root, useRoadsV3, "Roads_V3");
    }

    private static GameObject FindRoot(Scene scene, string rootName)
    {
        if (!scene.IsValid() || !scene.isLoaded)
            return null;

        GameObject[] roots = scene.GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
        {
            if (roots[i].name == rootName)
                return roots[i];
        }

        return null;
    }

    private static void SetRootActive(GameObject root, bool active, string rootName)
    {
        if (root == null)
        {
            Debug.LogWarning("RoadSystemSelector: couldn't find scene root '" + rootName + "'.", null);
            return;
        }

        if (root.activeSelf != active)
            root.SetActive(active);
    }
}
