using System;
using UnityEngine;

/// <summary>
/// Ensures the scene contains the required place nodes under a Places root.
/// Existing nodes are preserved, so this can safely run alongside place
/// objects created by the map builder or another place-management system.
/// </summary>
[DisallowMultipleComponent]
public sealed class PlaceNodeBootstrapper : MonoBehaviour
{
    private static readonly string[] RequiredPlaceNames =
    {
        "Nglegok",
        "Gandusari",
        "Ngebra (Garum)",
        "Talun",
        "Wlingi",
        "Kesamben",
        "Lodoyo",
        "Binangun",
        "Tambakrejo",
        "Tambakrejo Beach",
        "Serang",
        "Serang Beach",
        "Rejotangan",
        "Kelud Rim",
        "Kelud Summit"
    };

    [Tooltip("Existing Places container. If empty, the component looks for a scene object named 'Places'.")]
    [SerializeField] private Transform placesRoot;

    [Tooltip("Create a Places container under this GameObject if none exists in the scene.")]
    [SerializeField] private bool createRootIfMissing = true;

    [Tooltip("Optional spawner invoked after the required Place nodes are ensured.")]
    [SerializeField] private PlaceObjectSpawner objectSpawner;

    private void Awake()
    {
        EnsurePlaces();
    }

    /// <summary>
    /// Creates the Places root if needed and adds any missing direct-child nodes.
    /// Can also be called by an existing place manager after its own initialization.
    /// </summary>
    [ContextMenu("Ensure Required Place Nodes")]
    public void EnsurePlaces()
    {
        if (placesRoot == null)
        {
            GameObject existingRoot = GameObject.Find("Places");
            if (existingRoot != null)
            {
                placesRoot = existingRoot.transform;
            }
            else if (createRootIfMissing)
            {
                GameObject rootObject = new GameObject("Places");
                rootObject.transform.SetParent(transform, false);
                placesRoot = rootObject.transform;
            }
        }

        if (placesRoot == null)
        {
            Debug.LogWarning("PlaceNodeBootstrapper: no Places root is available; no nodes were created.", this);
            return;
        }

        int createdCount = 0;
        for (int i = 0; i < RequiredPlaceNames.Length; i++)
        {
            string placeName = RequiredPlaceNames[i];
            if (HasDirectChild(placesRoot, placeName))
                continue;

            GameObject placeNode = new GameObject(placeName);
            placeNode.transform.SetParent(placesRoot, false);
            createdCount++;
        }

        if (createdCount > 0)
            Debug.Log("PlaceNodeBootstrapper: created " + createdCount + " missing place node(s) under '" + placesRoot.name + "'.", this);

        if (objectSpawner != null)
            objectSpawner.SpawnTextLabels(placesRoot);
    }

    private static bool HasDirectChild(Transform parent, string childName)
    {
        for (int i = 0; i < parent.childCount; i++)
        {
            if (string.Equals(parent.GetChild(i).name, childName, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
