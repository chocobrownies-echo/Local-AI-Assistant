// Road Maker: draw and edit roads directly in the Scene view.
// Menu: EastJavaRacing > Road Maker
//
// How it works:
//   - Pick a RoadPath (or press New Road), then click the terrain to add waypoints.
//   - Drag the round handles to move waypoints; they snap to the terrain.
//   - The road mesh is rebuilt live (mesh + collider + painted lines).
//   - New roads go into "Roads_Custom" so rebuilding Blitar Raya V03 won't delete them.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public class RoadMakerWindow : EditorWindow
{
    const string CUSTOM_ROOT_NAME = "Roads_Custom";
    const float SNAP_LIFT = 0.25f;

    RoadPath road;
    RoadBuilder builder;

    bool drawMode;
    bool insertAfterSelected = true;
    bool showHandles = true;
    bool autoRebuild = true;
    bool followSelection = true;
    int selectedWaypoint = -1;
    float handleScale = 1f;
    Vector2 scroll;

    string newRoadName = "";
    RoadPath.RoadClass newRoadClass = RoadPath.RoadClass.B_Regional;

    [MenuItem("EastJavaRacing/Road Maker")]
    static void Open()
    {
        var window = GetWindow<RoadMakerWindow>("Road Maker");
        window.minSize = new Vector2(350f, 560f);
        window.Show();
    }

    // Used by RoadPathEditor's "Open in Road Maker" button.
    public static void OpenRoad(RoadPath rp)
    {
        var window = GetWindow<RoadMakerWindow>("Road Maker");
        window.minSize = new Vector2(350f, 560f);
        window.SetRoad(rp);
        window.Show();
        window.Focus();
    }

    void OnEnable()
    {
        SceneView.duringSceneGui += OnSceneGUI;
        Selection.selectionChanged += OnSelectionChanged;
    }

    void OnDisable()
    {
        SceneView.duringSceneGui -= OnSceneGUI;
        Selection.selectionChanged -= OnSelectionChanged;
    }

    // ------------------------------------------------------------------
    //  Window GUI
    // ------------------------------------------------------------------
    void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);

        EditorGUILayout.Space(4f);
        EditorGUILayout.HelpBox(
            "Pick a road, then click the terrain in the Scene view to add waypoints.\n" +
            "Drag the round handles to move them. Press Esc to stop drawing.",
            MessageType.Info);

        DrawRoadPicker();

        if (road != null)
        {
            EditorGUILayout.Space(6f);
            DrawRoadSettings();
            EditorGUILayout.Space(8f);
            DrawWaypointTools();
            EditorGUILayout.Space(8f);
            DrawBuildTools();
        }

        EditorGUILayout.Space(10f);
        DrawCreateRoad();

        EditorGUILayout.EndScrollView();
    }

    void DrawRoadPicker()
    {
        EditorGUILayout.LabelField("Active Road", EditorStyles.boldLabel);

        EditorGUI.BeginChangeCheck();
        var picked = (RoadPath)EditorGUILayout.ObjectField("Road", road, typeof(RoadPath), true);
        if (EditorGUI.EndChangeCheck()) SetRoad(picked);

        EditorGUILayout.BeginHorizontal();
        followSelection = GUILayout.Toggle(followSelection, "Follow selection", EditorStyles.miniButton);
        if (GUILayout.Button("Select in Hierarchy", EditorStyles.miniButton) && road != null)
            Selection.activeGameObject = road.gameObject;
        EditorGUILayout.EndHorizontal();

        if (road == null)
        {
            EditorGUILayout.HelpBox("No road selected. Choose one above or create a new one below.", MessageType.None);
            return;
        }

        bool newDraw = GUILayout.Toggle(drawMode, drawMode ? "■ Stop Drawing (Esc)" : "✎ Draw Road", "Button", GUILayout.Height(28f));
        if (newDraw != drawMode)
        {
            drawMode = newDraw;
            if (drawMode) FocusSceneView();
        }
    }

    void DrawRoadSettings()
    {
        var so = new SerializedObject(road);
        so.Update();

        EditorGUILayout.LabelField("Road Settings", EditorStyles.boldLabel);
        EditorGUILayout.PropertyField(so.FindProperty("roadId"), new GUIContent("Road Id"));

        EditorGUI.BeginChangeCheck();
        EditorGUILayout.PropertyField(so.FindProperty("roadClass"));
        EditorGUILayout.PropertyField(so.FindProperty("width"));
        EditorGUILayout.PropertyField(so.FindProperty("loop"));
        EditorGUILayout.PropertyField(so.FindProperty("terrainMode"), new GUIContent("Terrain Mode"));
        EditorGUILayout.PropertyField(so.FindProperty("maxGradePercent"), new GUIContent("Max Grade %"));
        EditorGUILayout.PropertyField(so.FindProperty("gizmoColor"));
        if (EditorGUI.EndChangeCheck())
        {
            so.ApplyModifiedProperties();
            RebuildRoad(road);
        }

        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Primary")) ApplyPreset(road, RoadPath.RoadClass.A_Primary);
        if (GUILayout.Button("Regional")) ApplyPreset(road, RoadPath.RoadClass.B_Regional);
        if (GUILayout.Button("Village")) ApplyPreset(road, RoadPath.RoadClass.C_Village);
        EditorGUILayout.EndHorizontal();
    }

    void DrawWaypointTools()
    {
        var t = road.transform;
        int n = t.childCount;

        EditorGUILayout.LabelField("Waypoints (" + n + ")", EditorStyles.boldLabel);

        if (n > 0)
        {
            float length = 0f;
            for (int i = 0; i < n - 1; i++)
                length += Vector3.Distance(t.GetChild(i).position, t.GetChild(i + 1).position);
            if (road.loop && n > 2)
                length += Vector3.Distance(t.GetChild(n - 1).position, t.GetChild(0).position);
            EditorGUILayout.LabelField("Length", (length / 1000f).ToString("0.00") + " km");
        }

        // Waypoint list
        const float listHeight = 132f;
        EditorGUILayout.BeginVertical(GUI.skin.box);
        var listScroll = Vector2.zero;
        var listRect = GUILayoutUtility.GetRect(10f, listHeight, GUILayout.ExpandWidth(true));
        float contentHeight = Mathf.Max(listHeight, n * 20f);
        var viewRect = new Rect(0f, 0f, listRect.width - 18f, contentHeight);
        listScroll = GUI.BeginScrollView(listRect, listScroll, viewRect);
        for (int i = 0; i < n; i++)
        {
            var child = t.GetChild(i);
            var row = new Rect(0f, i * 20f, viewRect.width, 19f);
            var style = (i == selectedWaypoint) ? EditorStyles.toolbarButton : EditorStyles.label;
            if (GUI.Button(row, "   " + child.name + "    " + FormatXZ(child.position), style))
                SelectWaypoint(i, false);
        }
        GUI.EndScrollView();
        EditorGUILayout.EndVertical();

        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("+ End")) AddWaypointAtEnd(road);
        GUI.enabled = n > 0;
        if (GUILayout.Button("+ After")) AddWaypointAfterSelected(road);
        if (GUILayout.Button("Delete")) DeleteSelectedWaypoint(road);
        GUI.enabled = true;
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.BeginHorizontal();
        insertAfterSelected = GUILayout.Toggle(insertAfterSelected, "Click inserts after selected", EditorStyles.miniButton);
        showHandles = GUILayout.Toggle(showHandles, "Handles", EditorStyles.miniButton);
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.BeginHorizontal();
        GUI.enabled = n > 0;
        if (GUILayout.Button("Snap to Terrain")) SnapAllToTerrain(road);
        if (GUILayout.Button("Reverse")) ReverseRoad(road);
        GUI.enabled = n >= 3;
        if (GUILayout.Button("Smooth Profile + Reduce Points (40 m)")) SmoothRoad(road);
        GUI.enabled = true;
        EditorGUILayout.EndHorizontal();
    }

    void DrawBuildTools()
    {
        EditorGUILayout.LabelField("Mesh", EditorStyles.boldLabel);

        EditorGUILayout.BeginHorizontal();
        autoRebuild = GUILayout.Toggle(autoRebuild, "Auto rebuild", EditorStyles.miniButton);
        handleScale = EditorGUILayout.Slider(handleScale, 0.4f, 2.5f, GUILayout.Width(150f));
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Rebuild This Road", GUILayout.Height(24f))) RebuildRoad(road);
        if (GUILayout.Button("Rebuild All Roads", GUILayout.Height(24f))) RebuildAllRoads();
        EditorGUILayout.EndHorizontal();

        if (builder == null)
            EditorGUILayout.HelpBox("No RoadBuilder linked yet — it will be created on first rebuild.", MessageType.None);
    }

    void DrawCreateRoad()
    {
        EditorGUILayout.LabelField("New Road", EditorStyles.boldLabel);

        newRoadName = EditorGUILayout.TextField("Name", newRoadName);
        newRoadClass = (RoadPath.RoadClass)EditorGUILayout.EnumPopup("Class", newRoadClass);

        if (GUILayout.Button("Create Road & Start Drawing", GUILayout.Height(28f)))
            CreateRoad();

        if (road != null && GUILayout.Button("Duplicate Active Road"))
            DuplicateRoad(road);
    }

    // ------------------------------------------------------------------
    //  Scene view
    // ------------------------------------------------------------------
    void OnSceneGUI(SceneView view)
    {
        if (road == null) return;

        DrawPreviewLine();
        if (showHandles) DrawWaypointHandles();

        if (drawMode) HandleDrawing(view);

        if (drawMode)
        {
            Handles.BeginGUI();
            var rect = new Rect(10f, 10f, 360f, 44f);
            GUI.Box(rect, GUIContent.none);
            GUI.Label(new Rect(rect.x + 8f, rect.y + 3f, rect.width - 16f, 40f),
                "ROAD MAKER — click terrain to add a waypoint\nEsc stops drawing",
                EditorStyles.boldLabel);
            Handles.EndGUI();
        }
    }

    void DrawPreviewLine()
    {
        var t = road.transform;
        int n = t.childCount;
        if (n < 2) return;

        // Draw along the road deck, not raw waypoint chords: straight lines
        // between sparse waypoints float over valleys on hills and make a
        // terrain-conforming road look like it's drifting.
        var pts = road.SampleDeck(15f).ToArray();
        if (pts.Length < 2) return;

        Handles.color = road.gizmoColor;
        Handles.DrawAAPolyLine(10f, pts);
        if (road.loop && n > 2)
            Handles.DrawAAPolyLine(10f, pts[pts.Length - 1], pts[0]);
    }

    void DrawWaypointHandles()
    {
        var t = road.transform;

        for (int i = 0; i < t.childCount; i++)
        {
            var child = t.GetChild(i);
            Vector3 p = child.position;

            Handles.color = (i == selectedWaypoint)
                ? new Color(0.2f, 0.9f, 1f)
                : road.gizmoColor;

            EditorGUI.BeginChangeCheck();
            // Draw Unity's XYZ move gizmo at each waypoint instead of a sphere-only
            // FreeMoveHandle. This makes each waypoint directly editable in 3D.
            Vector3 moved = Handles.PositionHandle(p, child.rotation);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(child, "Move Road Waypoint");
                // Keep terrain snapping for horizontal edits, but don't discard an
                // intentional vertical drag on the Y axis.
                child.position = Mathf.Abs(moved.y - p.y) > 0.001f
                    ? moved
                    : SnapToTerrain(moved);
                selectedWaypoint = i;
                EditorUtility.SetDirty(child);
                if (autoRebuild) RebuildRoad(road, true);
                EditorSceneManager.MarkSceneDirty(road.gameObject.scene);
                SceneView.RepaintAll();
                Repaint();
            }
        }
    }

    void HandleDrawing(SceneView view)
    {
        var e = Event.current;

        if (e.type == EventType.Layout)
            HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));

        if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
        {
            drawMode = false;
            e.Use();
            Repaint();
            return;
        }

        if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && !e.control && !e.command)
        {
            if (TryGetPointUnderMouse(e.mousePosition, out Vector3 hit))
            {
                AddWaypointAtPosition(road, hit);
                e.Use();
                view.Repaint();
                return;
            }
        }

        // Rubber band from the last waypoint to the mouse cursor.
        if (TryGetPointUnderMouse(e.mousePosition, out Vector3 cursor))
        {
            var t = road.transform;
            int n = t.childCount;
            Handles.color = new Color(road.gizmoColor.r, road.gizmoColor.g, road.gizmoColor.b, 0.85f);
            if (n > 0 && !road.loop)
                Handles.DrawDottedLine(t.GetChild(n - 1).position, cursor, 5f);

            float size = HandleUtility.GetHandleSize(cursor) * 0.12f * handleScale;
            Handles.SphereHandleCap(0, cursor, Quaternion.identity, size, EventType.Repaint);

            if (e.type == EventType.MouseMove) view.Repaint();
        }
    }

    // ------------------------------------------------------------------
    //  Road / waypoint operations
    // ------------------------------------------------------------------
    void SetRoad(RoadPath rp)
    {
        road = rp;
        builder = FindBuilder(rp);
        selectedWaypoint = -1;
        Repaint();
        SceneView.RepaintAll();
    }

    void OnSelectionChanged()
    {
        if (!followSelection || drawMode) return;
        var go = Selection.activeGameObject;
        if (go == null) return;

        var rp = go.GetComponent<RoadPath>();
        if (rp == null) rp = go.GetComponentInParent<RoadPath>();
        if (rp != null && rp != road)
        {
            SetRoad(rp);
            selectedWaypoint = IndexOfChild(road, go);
        }
    }

    void SelectWaypoint(int index, bool frame)
    {
        selectedWaypoint = index;
        if (road == null || index < 0 || index >= road.transform.childCount) return;

        var child = road.transform.GetChild(index);
        Selection.activeGameObject = child.gameObject;
        if (frame && SceneView.lastActiveSceneView != null)
            SceneView.lastActiveSceneView.Frame(new Bounds(child.position, Vector3.one * 120f), false);
        Repaint();
    }

    static int IndexOfChild(RoadPath rp, GameObject go)
    {
        if (rp == null || go == null) return -1;
        var t = go.transform;
        while (t != null && t.parent != rp.transform) t = t.parent;
        return t == null ? -1 : t.GetSiblingIndex();
    }

    void AddWaypointAtEnd(RoadPath rp)
    {
        var t = rp.transform;
        int n = t.childCount;

        // The mouse is over the window when this button is clicked, so extrapolate
        // 200 m past the last waypoint instead of ray-casting.
        Vector3 pos = (n > 0)
            ? SnapToTerrain(t.GetChild(n - 1).position + Extrapolate(rp))
            : ScenePivot();

        selectedWaypoint = n;
        AddWaypointAtPosition(rp, pos);
    }

    void AddWaypointAfterSelected(RoadPath rp)
    {
        int n = rp.transform.childCount;
        if (n == 0) { AddWaypointAtEnd(rp); return; }

        int index = (selectedWaypoint >= 0 && selectedWaypoint < n) ? selectedWaypoint + 1 : n;
        Vector3 a = rp.transform.GetChild(Mathf.Max(0, index - 1)).position;
        Vector3 b = rp.transform.GetChild(Mathf.Min(n - 1, index)).position;
        Vector3 pos = SnapToTerrain(Vector3.Lerp(a, b, 0.5f) + Extrapolate(rp));

        selectedWaypoint = index;
        AddWaypointAtPosition(rp, pos);
    }

    void AddWaypointAtPosition(RoadPath rp, Vector3 world)
    {
        var t = rp.transform;
        int n = t.childCount;
        int index = (insertAfterSelected && selectedWaypoint >= 0 && selectedWaypoint < n && drawMode)
            ? selectedWaypoint + 1
            : n;

        var go = new GameObject("WP");
        Undo.RegisterCreatedObjectUndo(go, "Add Road Waypoint");
        go.transform.SetParent(t, false);
        go.transform.position = SnapToTerrain(world);
        go.transform.SetSiblingIndex(index);

        RenameWaypoints(rp);
        selectedWaypoint = index;
        Selection.activeGameObject = go;

        if (autoRebuild) RebuildRoad(rp, true);
        else EditorSceneManager.MarkSceneDirty(rp.gameObject.scene);

        GuideLight();
        SceneView.RepaintAll();
        Repaint();
    }

    void DeleteSelectedWaypoint(RoadPath rp)
    {
        int n = rp.transform.childCount;
        if (n == 0) return;

        int index = (selectedWaypoint >= 0 && selectedWaypoint < n) ? selectedWaypoint : n - 1;
        var child = rp.transform.GetChild(index).gameObject;
        Undo.DestroyObjectImmediate(child);

        RenameWaypoints(rp);
        selectedWaypoint = Mathf.Clamp(index - 1, -1, rp.transform.childCount - 1);

        if (autoRebuild) RebuildRoad(rp, true);
        else EditorSceneManager.MarkSceneDirty(rp.gameObject.scene);

        SceneView.RepaintAll();
        Repaint();
    }

    void SnapAllToTerrain(RoadPath rp)
    {
        Undo.RegisterFullObjectHierarchyUndo(rp.gameObject, "Snap Road to Terrain");
        var t = rp.transform;
        for (int i = 0; i < t.childCount; i++)
            t.GetChild(i).position = SnapToTerrain(t.GetChild(i).position);

        if (autoRebuild) RebuildRoad(rp, true);
        else EditorSceneManager.MarkSceneDirty(rp.gameObject.scene);

        SceneView.RepaintAll();
    }

    void ReverseRoad(RoadPath rp)
    {
        var t = rp.transform;
        int n = t.childCount;
        if (n < 2) return;

        Undo.RegisterFullObjectHierarchyUndo(rp.gameObject, "Reverse Road");

        var children = new Transform[n];
        for (int i = 0; i < n; i++) children[i] = t.GetChild(i);
        for (int i = 0; i < n; i++) children[n - 1 - i].SetSiblingIndex(i);

        RenameWaypoints(rp);
        selectedWaypoint = (selectedWaypoint < 0) ? -1 : (n - 1 - selectedWaypoint);

        if (autoRebuild) RebuildRoad(rp, true);
        else EditorSceneManager.MarkSceneDirty(rp.gameObject.scene);

        SceneView.RepaintAll();
    }

    void SmoothRoad(RoadPath rp)
    {
        const float smoothRadius = 40f;
        const float simplifyTolerance = 5f;
        var original = rp.GetPoints();
        if (original.Length < 3) return;

        var smoothed = SmoothHeights(original, smoothRadius);
        var keep = SimplifyHorizontal(smoothed, simplifyTolerance);
        if (keep.Count < 2) return;

        Undo.RegisterFullObjectHierarchyUndo(rp.gameObject, "Smooth Road");

        for (int i = rp.transform.childCount - 1; i >= 0; i--)
            Undo.DestroyObjectImmediate(rp.transform.GetChild(i).gameObject);

        EditorUtility.SetDirty(rp);
        foreach (int index in keep)
        {
            var go = new GameObject("WP");
            Undo.RegisterCreatedObjectUndo(go, "Smooth Road");
            go.transform.SetParent(rp.transform, false);
            go.transform.position = smoothed[index];
        }

        RenameWaypoints(rp);
        selectedWaypoint = -1;

        // Roads ride the grade-limited deck (see RoadPath.SampleDeck), so
        // re-carve the ground under the new simplified path; otherwise the
        // rebuilt mesh floats above or clips through terrain. See RoadTerrainCarver.
        var terrain = Terrain.activeTerrain;
        if (terrain != null) RoadTerrainCarver.ConformOne(terrain, rp);

        if (autoRebuild) RebuildRoad(rp, true);
        else EditorSceneManager.MarkSceneDirty(rp.gameObject.scene);

        SceneView.RepaintAll();
        Repaint();
    }

    // Low-pass waypoint height by traveled distance while leaving the plan-view path untouched.
    static Vector3[] SmoothHeights(Vector3[] points, float radius)
    {
        var result = (Vector3[])points.Clone();
        var distance = new float[points.Length];
        for (int i = 1; i < points.Length; i++)
            distance[i] = distance[i - 1] + Vector2.Distance(
                new Vector2(points[i - 1].x, points[i - 1].z),
                new Vector2(points[i].x, points[i].z));

        float sigma = Mathf.Max(1f, radius * 0.5f);
        for (int i = 1; i < points.Length - 1; i++)
        {
            float weightedHeight = 0f, totalWeight = 0f;
            for (int j = 0; j < points.Length; j++)
            {
                float d = Mathf.Abs(distance[j] - distance[i]);
                if (d > radius) continue;
                float weight = Mathf.Exp(-(d * d) / (2f * sigma * sigma));
                weightedHeight += points[j].y * weight;
                totalWeight += weight;
            }
            if (totalWeight > 0f) result[i].y = weightedHeight / totalWeight;
        }
        return result;
    }

    // Ramer-Douglas-Peucker simplification in the horizontal plane keeps bends but
    // removes the thousands of near-redundant points created by repeated smoothing.
    static List<int> SimplifyHorizontal(Vector3[] points, float tolerance)
    {
        var keep = new bool[points.Length];
        keep[0] = keep[points.Length - 1] = true;
        var stack = new Stack<Vector2Int>();
        stack.Push(new Vector2Int(0, points.Length - 1));
        float toleranceSq = tolerance * tolerance;

        while (stack.Count > 0)
        {
            Vector2Int range = stack.Pop();
            Vector3 a = points[range.x], b = points[range.y];
            Vector2 ab = new Vector2(b.x - a.x, b.z - a.z);
            float lengthSq = ab.sqrMagnitude;
            float greatestSq = toleranceSq;
            int greatestIndex = -1;
            for (int i = range.x + 1; i < range.y; i++)
            {
                Vector3 p = points[i];
                Vector2 ap = new Vector2(p.x - a.x, p.z - a.z);
                float t = lengthSq > 0f ? Mathf.Clamp01(Vector2.Dot(ap, ab) / lengthSq) : 0f;
                float distanceSq = (ap - ab * t).sqrMagnitude;
                if (distanceSq > greatestSq)
                {
                    greatestSq = distanceSq;
                    greatestIndex = i;
                }
            }
            if (greatestIndex < 0) continue;
            keep[greatestIndex] = true;
            stack.Push(new Vector2Int(range.x, greatestIndex));
            stack.Push(new Vector2Int(greatestIndex, range.y));
        }

        var result = new List<int>();
        for (int i = 0; i < keep.Length; i++)
            if (keep[i]) result.Add(i);
        return result;
    }

    static void RenameWaypoints(RoadPath rp)
    {
        for (int i = 0; i < rp.transform.childCount; i++)
            rp.transform.GetChild(i).name = "WP" + i.ToString("00");
    }

    // ------------------------------------------------------------------
    //  Create / duplicate
    // ------------------------------------------------------------------
    void CreateRoad()
    {
        var root = GameObject.Find(CUSTOM_ROOT_NAME);
        if (root == null)
        {
            root = new GameObject(CUSTOM_ROOT_NAME);
            Undo.RegisterCreatedObjectUndo(root, "Create Roads Root");
        }

        string baseName = string.IsNullOrWhiteSpace(newRoadName) ? "Custom_Road" : newRoadName.Trim();
        string unique = GameObjectUtility.GetUniqueNameForSibling(root.transform, baseName);

        var go = new GameObject(unique);
        Undo.RegisterCreatedObjectUndo(go, "Create Road");
        Undo.SetTransformParent(go.transform, root.transform, "Create Road");

        var rp = Undo.AddComponent<RoadPath>(go);
        rp.roadId = unique;
        ApplyPreset(rp, newRoadClass);

        var meshGO = new GameObject(unique + "_Mesh");
        Undo.RegisterCreatedObjectUndo(meshGO, "Create Road");
        Undo.SetTransformParent(meshGO.transform, root.transform, "Create Road");
        meshGO.transform.position = Vector3.zero;
        var rb = Undo.AddComponent<RoadBuilder>(meshGO);
        rb.path = rp;
        rb.roadWidth = rp.width;
        rb.surfaceColor = rp.gizmoColor;

        newRoadName = "";
        SetRoad(rp);
        drawMode = true;
        Selection.activeGameObject = go;

        EditorSceneManager.MarkSceneDirty(go.scene);
        SceneView.RepaintAll();
        FocusSceneView();
        Repaint();
    }

    void DuplicateRoad(RoadPath src)
    {
        if (src == null) return;

        var parent = src.transform.parent;
        var clone = Object.Instantiate(src.gameObject, parent);
        Undo.RegisterCreatedObjectUndo(clone, "Duplicate Road");
        clone.name = GameObjectUtility.GetUniqueNameForSibling(parent, src.name);

        var rp = clone.GetComponent<RoadPath>();
        rp.roadId = clone.name;

        // Clone the mesh object too so the copy has its own builder.
        var srcBuilder = FindBuilder(src);
        if (srcBuilder != null)
        {
            var meshClone = Object.Instantiate(srcBuilder.gameObject, srcBuilder.transform.parent);
            Undo.RegisterCreatedObjectUndo(meshClone, "Duplicate Road");
            meshClone.name = clone.name + "_Mesh";
            var rb = meshClone.GetComponent<RoadBuilder>();
            rb.path = rp;
            rb.roadWidth = rp.width;
            SetRoad(rp);
            RebuildRoad(rp, true);
        }
        else
        {
            SetRoad(rp);
            RebuildRoad(rp, true);
        }

        SetRoad(rp);
        Selection.activeGameObject = clone;
        EditorSceneManager.MarkSceneDirty(clone.scene);
        SceneView.RepaintAll();
        Repaint();
    }

    static void ApplyPreset(RoadPath rp, RoadPath.RoadClass cls)
    {
        Undo.RecordObject(rp, "Road Preset");
        rp.roadClass = cls;
        switch (cls)
        {
            case RoadPath.RoadClass.A_Primary:
                rp.width = 14f;
                rp.gizmoColor = new Color(0.95f, 0.36f, 0.05f);
                break;
            case RoadPath.RoadClass.B_Regional:
                rp.width = 9f;
                rp.gizmoColor = new Color(0.96f, 0.72f, 0.28f);
                break;
            default:
                rp.width = 6f;
                rp.gizmoColor = new Color(0.96f, 0.96f, 0.92f);
                break;
        }
        EditorUtility.SetDirty(rp);
    }

    // ------------------------------------------------------------------
    //  Mesh rebuilding
    // ------------------------------------------------------------------
    static RoadBuilder FindBuilder(RoadPath rp)
    {
        if (rp == null) return null;

        var builders = Object.FindObjectsByType<RoadBuilder>(FindObjectsInactive.Include);
        foreach (var b in builders)
            if (b != null && b.path == rp) return b;

        var parent = rp.transform.parent;
        if (parent != null)
        {
            var sibling = parent.Find(rp.name + "_Mesh");
            if (sibling != null) return sibling.GetComponent<RoadBuilder>();
        }

        return null;
    }

    static RoadBuilder EnsureBuilder(RoadPath rp)
    {
        var rb = FindBuilder(rp);
        if (rb != null) return rb;

        var go = new GameObject(rp.name + "_Mesh");
        Undo.RegisterCreatedObjectUndo(go, "Create Road Mesh");
        if (rp.transform.parent != null)
            Undo.SetTransformParent(go.transform, rp.transform.parent, "Create Road Mesh");
        go.transform.position = Vector3.zero;

        rb = Undo.AddComponent<RoadBuilder>(go);
        rb.path = rp;
        rb.roadWidth = rp.width;
        return rb;
    }

    void RebuildRoad(RoadPath rp, bool quiet = false)
    {
        if (rp == null) return;
        if (rp.transform.childCount < 2) return;

        var rb = EnsureBuilder(rp);
        if (rb == null) return;

        if (rb.path != rp) rb.path = rp;
        rb.roadWidth = rp.width;
        if (road == rp) builder = rb;

        Undo.RecordObject(rb, "Rebuild Road Mesh");
        rb.Rebuild();
        EditorUtility.SetDirty(rb);
        if (rb.GetComponent<MeshFilter>() != null)
            EditorUtility.SetDirty(rb.GetComponent<MeshFilter>());
        EditorSceneManager.MarkSceneDirty(rp.gameObject.scene);

        if (!quiet)
        {
            SetRoad(rp);
            SceneView.RepaintAll();
        }
    }

    void RebuildAllRoads()
    {
        var roads = Object.FindObjectsByType<RoadPath>(FindObjectsInactive.Include);

        int count = 0;
        foreach (var rp in roads)
        {
            if (rp == null || rp.transform.childCount < 2) continue;
            RebuildRoad(rp, true);
            count++;
        }

        Debug.Log("Road Maker: rebuilt " + count + " road meshes.");
        SetRoad(road);
        SceneView.RepaintAll();
    }

    // ------------------------------------------------------------------
    //  Helpers
    // ------------------------------------------------------------------
    static Vector3 SnapToTerrain(Vector3 p)
    {
        var t = Terrain.activeTerrain;
        if (t == null) return p;

        Vector3 origin = t.transform.position;
        Vector3 size = t.terrainData.size;
        float x = Mathf.Clamp(p.x, origin.x, origin.x + size.x);
        float z = Mathf.Clamp(p.z, origin.z, origin.z + size.z);
        float y = t.SampleHeight(new Vector3(x, 0f, z)) + origin.y;

        return new Vector3(x, y + SNAP_LIFT, z);
    }

    static bool TryGetPointUnderMouse(Vector2 guiPoint, out Vector3 world)
    {
        world = Vector3.zero;

        Ray ray = HandleUtility.GUIPointToWorldRay(guiPoint);
        var hits = Physics.RaycastAll(ray, 200000f);
        if (hits == null || hits.Length == 0) return false;

        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        // Prefer the terrain collider over road meshes / props.
        foreach (var h in hits)
            if (h.collider is TerrainCollider)
            {
                world = h.point;
                return true;
            }

        world = hits[0].point;
        return true;
    }

    static Vector3 Extrapolate(RoadPath rp)
    {
        var t = rp.transform;
        int n = t.childCount;
        if (n < 2) return Vector3.forward * 200f;

        Vector3 d = t.GetChild(n - 1).position - t.GetChild(n - 2).position;
        d.y = 0f;
        if (d.sqrMagnitude < 0.01f) return Vector3.forward * 200f;
        return d.normalized * 200f;
    }

    static Vector3 ScenePivot()
    {
        var sv = SceneView.lastActiveSceneView;
        if (sv == null) return Vector3.zero;
        return SnapToTerrain(sv.pivot);
    }

    static string FormatXZ(Vector3 p)
    {
        return p.x.ToString("0") + ", " + p.z.ToString("0");
    }

    static void FocusSceneView()
    {
        if (SceneView.lastActiveSceneView != null)
            SceneView.lastActiveSceneView.Focus();
    }

    void GuideLight()
    {
        if (SceneView.lastActiveSceneView != null)
            SceneView.lastActiveSceneView.Repaint();
    }
}
