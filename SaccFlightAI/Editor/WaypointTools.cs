using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UdonSharp;
using UdonSharpEditor;

namespace SaccFlightAI.Editor
{
    public static class WaypointTools
    {
        public static void Prepare()
        {
            EnsureAsset(typeof(WaypointSettings), "WaypointSettings");
            EnsureAsset(typeof(DFUNC_WaypointNav), "DFUNC_WaypointNav");
            AssetDatabase.SaveAssets();
        }

        private static void EnsureAsset(Type type, string name)
        {
            string path = "Assets/SaccFlightAI/Udon/" + name + ".asset";
            if (AssetDatabase.LoadAssetAtPath<UdonSharpProgramAsset>(path) != null) return;
            MonoScript script = AssetDatabase.LoadAssetAtPath<MonoScript>("Assets/SaccFlightAI/" + name + ".cs");
            if (script == null || script.GetClass() != type) throw new InvalidOperationException("Missing script: " + name);
            if (!AssetDatabase.IsValidFolder("Assets/SaccFlightAI/Udon")) AssetDatabase.CreateFolder("Assets/SaccFlightAI", "Udon");
            var asset = ScriptableObject.CreateInstance<UdonSharpProgramAsset>();
            asset.sourceCsScript = script;
            asset.ScriptVersion = UdonSharpProgramVersion.CurrentVersion;
            AssetDatabase.CreateAsset(asset, path);
        }

        [MenuItem("SaccFlightAI/Add Waypoint Settings To Selected Object")]
        public static void AddSelected()
        {
            if (Application.isPlaying || Selection.activeGameObject == null) return;
            Prepare();
            var go = Selection.activeGameObject;
            if (go.GetComponent<WaypointSettings>() == null) UdonSharpUndo.AddComponent<WaypointSettings>(go);
            EditorSceneManager.MarkSceneDirty(go.scene);
        }

        [MenuItem("SaccFlightAI/Migrate Selected Nav To Per-Waypoint Settings")]
        public static void MigrateSelected()
        {
            var selected = Selection.activeGameObject;
            var nav = selected == null ? null : selected.GetComponentInParent<DFUNC_WaypointNav>();
            if (nav == null && selected != null) nav = selected.GetComponentInChildren<DFUNC_WaypointNav>(true);
            if (nav == null) { Debug.LogError("请选择有 WaypointNav 的载具"); return; }
            Migrate(nav);
        }

        public static void Migrate(DFUNC_WaypointNav nav)
        {
            if (Application.isPlaying) throw new InvalidOperationException("Exit Play before migration.");
            if (nav.InitialWaypoint != null || (nav.Waypoints != null && nav.Waypoints.Length > 0))
            { Debug.Log("[WaypointNav] 已有逐点配置，保留现有配置。"); return; }
            Prepare();
            var names = new List<string>();
            bool initial = !string.IsNullOrEmpty(nav.InitialWaypointName);
            if (initial) names.Add(nav.InitialWaypointName);
            if (nav.WaypointNames != null) names.AddRange(nav.WaypointNames);
            if (names.Count == 0) throw new InvalidOperationException("No legacy route configured.");
            var source = new List<GameObject>();
            // 所有名字先解析成功才开始编辑，避免半完成迁移。
            foreach (string name in names)
            {
                GameObject found = null;
                int count = 0;
                foreach (Transform t in UnityEngine.Object.FindObjectsOfType<Transform>(true))
                    if (t.name == name && t.gameObject.scene == nav.gameObject.scene) { found = t.gameObject; count++; }
                if (count != 1) throw new InvalidOperationException("航点名字必须唯一且存在：" + name);
                source.Add(found);
            }
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Migrate waypoint settings");
            Undo.RecordObject(nav, "Assign waypoint settings");
            var root = new GameObject(nav.name + "_WaypointConfig");
            Undo.RegisterCreatedObjectUndo(root, "Create waypoint group");
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, nav.gameObject.scene);
            var points = new List<WaypointSettings>();
            for (int i = 0; i < names.Count; i++)
            {
                bool first = initial && i == 0;
                int row = initial ? i - 1 : i;
                var go = new GameObject(names[i] + "_Config_" + i);
                Undo.RegisterCreatedObjectUndo(go, "Create waypoint");
                go.transform.SetParent(root.transform, false);
                go.transform.position = source[i].transform.position;
                var point = UdonSharpUndo.AddComponent<WaypointSettings>(go);
                point.Speed = first ? nav.InitialSpeed : Read(nav.SegmentSpeed, row, nav.InitialSpeed);
                point.MaxG = first ? nav.InitialMaxG : Read(nav.SegmentMaxG, row, nav.InitialMaxG);
                // 新的限制开关默认关闭，保留旧值供作者自行开启。
                point.SpecifyMaxG = false;
                point.SpecifyAoA = false;
                point.FlyOver = false;
                point.FunctionTargets = nav.LinkTargets == null ? new UdonSharpBehaviour[0] : (UdonSharpBehaviour[])nav.LinkTargets.Clone();
                point.FunctionStates = new bool[point.FunctionTargets.Length];
                point.FunctionOnEvents = new string[point.FunctionTargets.Length];
                point.FunctionOffEvents = new string[point.FunctionTargets.Length];
                bool[] states = first ? nav.InitialLinkStates : nav.LinkStates;
                for (int j = 0; j < point.FunctionStates.Length; j++)
                {
                    int at = first ? j : row * point.FunctionStates.Length + j;
                    point.FunctionStates[j] = states != null && at < states.Length && states[at];
                    DefaultEvents(point.FunctionTargets[j], out point.FunctionOnEvents[j], out point.FunctionOffEvents[j]);
                }
                UdonSharpEditorUtility.CopyProxyToUdon(point);
                EditorUtility.SetDirty(point);
                if (first) nav.InitialWaypoint = point; else points.Add(point);
            }
            nav.Waypoints = points.ToArray();
            nav.AutoAdaptVehicleGains = true;
            UdonSharpEditorUtility.CopyProxyToUdon(nav);
            EditorUtility.SetDirty(nav);
            EditorSceneManager.MarkSceneDirty(nav.gameObject.scene);
            Undo.CollapseUndoOperations(group);
            Debug.Log("[WaypointNav] 已迁移为逐点设置；原标记保留，G / 攻角 / FlyOver 开关默认关闭。");
        }

        private static float Read(float[] values, int index, float fallback)
        { return values == null || values.Length == 0 ? fallback : values[Mathf.Min(index, values.Length - 1)]; }

        public static void DefaultEvents(UdonSharpBehaviour target, out string on, out string off)
        {
            string name = target == null ? "" : target.GetType().Name;
            switch (name)
            {
                case "DFUNC_Gear": on = "SetGearDown"; off = "SetGearUp"; break;
                case "DFUNC_Flaps": on = "SetFlapsOn"; off = "SetFlapsOff"; break;
                default: on = "SetBoolOn"; off = "SetBoolOff"; break;
            }
        }
    }

    [CustomEditor(typeof(WaypointSettings))]
    public class WaypointSettingsEditor : UnityEditor.Editor
    {
        private bool customEvents;
        public override void OnInspectorGUI()
        {
            if (UdonSharpGUI.DrawDefaultUdonSharpBehaviourHeader(target)) return;
            serializedObject.Update();
            EditorGUILayout.HelpBox("以下设置在飞机开始飞向本点时生效。指定攻角替代高度控制；启用最大 G 时最大 G 优先。", MessageType.Info);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("Speed"), new GUIContent("目标速度（米/秒）"));
            DrawOptional("SpecifyMaxG", "MaxG", "指定最大过载", "最大过载（G）");
            DrawOptional("SpecifyAoA", "AoA", "指定飞行攻角", "攻角（度）");

            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("过点与捕获设置", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("FlyOver"), new GUIContent("严格过门（Fly-Over）"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("CustomArriveRadius"), new GUIContent("自定义水平捕获半径（0=默认）"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("CustomAltTolerance"), new GUIContent("自定义垂直高度容差（0=默认）"));

            EditorGUILayout.Space(4f);
            var targets = serializedObject.FindProperty("FunctionTargets");
            var states = serializedObject.FindProperty("FunctionStates");
            var onEvents = serializedObject.FindProperty("FunctionOnEvents");
            var offEvents = serializedObject.FindProperty("FunctionOffEvents");
            int count = Mathf.Max(0, EditorGUILayout.IntField("联动功能数量", targets.arraySize));
            if (count != targets.arraySize) targets.arraySize = count;
            if (states.arraySize != count)
            {
                int old = states.arraySize; states.arraySize = count;
                for (int i = old; i < count; i++) states.GetArrayElementAtIndex(i).boolValue = false;
            }
            onEvents.arraySize = offEvents.arraySize = count;
            for (int i = 0; i < count; i++)
            {
                EditorGUILayout.BeginHorizontal();
                var reference = targets.GetArrayElementAtIndex(i);
                var oldTarget = reference.objectReferenceValue;
                EditorGUILayout.PropertyField(reference, new GUIContent("功能 " + (i + 1)));
                var state = states.GetArrayElementAtIndex(i);
                state.boolValue = EditorGUILayout.ToggleLeft("开启", state.boolValue, GUILayout.Width(65f));
                EditorGUILayout.EndHorizontal();
                if (oldTarget != reference.objectReferenceValue || string.IsNullOrEmpty(onEvents.GetArrayElementAtIndex(i).stringValue))
                {
                    WaypointTools.DefaultEvents(reference.objectReferenceValue as UdonSharpBehaviour, out string on, out string off);
                    onEvents.GetArrayElementAtIndex(i).stringValue = on;
                    offEvents.GetArrayElementAtIndex(i).stringValue = off;
                }
            }
            customEvents = EditorGUILayout.Foldout(customEvents, "自定义功能事件（高级）");
            if (customEvents)
                for (int i = 0; i < count; i++)
                {
                    EditorGUILayout.PropertyField(onEvents.GetArrayElementAtIndex(i), new GUIContent("功能 " + (i + 1) + " 开启事件"));
                    EditorGUILayout.PropertyField(offEvents.GetArrayElementAtIndex(i), new GUIContent("功能 " + (i + 1) + " 关闭事件"));
                }
            serializedObject.ApplyModifiedProperties();
        }

        private void DrawOptional(string flag, string value, string flagLabel, string valueLabel)
        {
            var enabled = serializedObject.FindProperty(flag);
            EditorGUILayout.PropertyField(enabled, new GUIContent(flagLabel));
            using (new EditorGUI.DisabledScope(!enabled.boolValue))
                EditorGUILayout.PropertyField(serializedObject.FindProperty(value), new GUIContent(valueLabel));
        }

        [DrawGizmo(GizmoType.Selected | GizmoType.NonSelected)]
        private static void DrawPoint(WaypointSettings point, GizmoType type)
        {
            Vector3 p = point.transform.position;
            Gizmos.color = point.FlyOver ? new Color(1f, 0.55f, 0.1f, 0.9f) : new Color(0.2f, 0.9f, 1f, 0.9f);
            Gizmos.DrawWireSphere(p, point.CustomArriveRadius > 0f ? point.CustomArriveRadius : 20f);
            Gizmos.DrawSphere(p, 5f);
            if ((type & GizmoType.Selected) != 0)
            {
                string tag = point.FlyOver ? " [Fly-Over]" : " [Fly-By]";
                Handles.Label(p + Vector3.up * 15f, point.name + tag + " (" + point.Speed.ToString("F0") + "m/s)");
            }
        }

        [DrawGizmo(GizmoType.Selected | GizmoType.NonSelected)]
        private static void DrawRoute(DFUNC_WaypointNav nav, GizmoType type)
        {
            var pts = new List<WaypointSettings>();
            if (nav.InitialWaypoint != null) pts.Add(nav.InitialWaypoint);
            if (nav.Waypoints != null)
            {
                foreach (var wp in nav.Waypoints)
                {
                    if (wp != null) pts.Add(wp);
                }
            }
            if (pts.Count == 0) return;

            for (int i = 0; i < pts.Count; i++)
            {
                Vector3 cur = pts[i].transform.position;
                float r = pts[i].CustomArriveRadius > 0f ? pts[i].CustomArriveRadius : nav.ArriveRadius;
                Gizmos.color = pts[i].FlyOver ? new Color(1f, 0.5f, 0.1f, 0.35f) : new Color(0.2f, 0.9f, 1f, 0.25f);
                Gizmos.DrawWireSphere(cur, Mathf.Max(10f, r));

                if (i == 0)
                {
                    Gizmos.color = new Color(0.4f, 1f, 0.5f, 0.5f);
                    Gizmos.DrawLine(nav.transform.position, cur);
                }
                if (i + 1 < pts.Count)
                {
                    Vector3 nxt = pts[i + 1].transform.position;
                    DrawLegWithArrow(cur, nxt, new Color(0.25f, 0.95f, 1f, 0.85f));
                }
            }
            if (nav.LoopRoute && pts.Count >= 2)
            {
                DrawLegWithArrow(pts[pts.Count - 1].transform.position, pts[0].transform.position, new Color(0.95f, 0.85f, 0.25f, 0.7f));
            }
        }

        private static void DrawLegWithArrow(Vector3 a, Vector3 b, Color color)
        {
            Gizmos.color = color;
            Gizmos.DrawLine(a, b);
            Vector3 d = b - a;
            float len = d.magnitude;
            if (len < 20f) return;
            Vector3 dir = d / len;
            Vector3 mid = (a + b) * 0.5f;
            Vector3 side = Vector3.Cross(dir, Vector3.up);
            if (side.sqrMagnitude < 0.01f) side = Vector3.Cross(dir, Vector3.right);
            side.Normalize();
            float head = Mathf.Clamp(len * 0.06f, 15f, 60f);
            Gizmos.DrawLine(mid, mid - dir * head + side * (head * 0.45f));
            Gizmos.DrawLine(mid, mid - dir * head - side * (head * 0.45f));
        }
    }
}
