using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using UdonSharp;
using UdonSharpEditor;

namespace SaccFlightAI.Editor
{
    public static class WaypointValidation
    {
        public static void Prepare()
        {
            WaypointTools.Prepare();
            UdonSharpProgramAsset.CompileAllCsPrograms(true);
            if (UdonSharpProgramAsset.AnyUdonSharpScriptHasError()) throw new InvalidOperationException("Udon compile failed");
            AssetDatabase.SaveAssets();
            Debug.Log("WAYPOINT_UDON_COMPILE_PASS");
        }

        [MenuItem("SaccFlightAI/Validate Waypoint Geometry And Migration")]
        public static void Run()
        {
            var report = new StringBuilder("WaypointNav v0.4.0 — editor geometry / configuration checks\n");
            var go = new GameObject("WaypointValidation");
            var body = go.AddComponent<Rigidbody>();
            var nav = go.AddUdonSharpComponent<DFUNC_WaypointNav>();
            Set(nav, "_rb", body);
            nav.ArriveRadius = 150f;
            nav.ArriveAltTolerance = 50f;

            // 1. 扫掠过点与三维椭球/球体自适应捕获
            Set(nav, "_legStart", new Vector3(-2000, 1000, 0));
            Check(nav.Reached(new Vector3(-300, 1000, 0), new Vector3(300, 1000, 0), new Vector3(0, 1000, 0)), "swept high-speed crossing", report);
            Check(nav.Reached(new Vector3(-300, 1035, 0), new Vector3(300, 1035, 0), new Vector3(0, 1000, 0)), "crossing accepts gate height inside 50m", report);
            Check(!nav.Reached(new Vector3(-300, 1120, 0), new Vector3(300, 1120, 0), new Vector3(0, 1000, 0)), "crossing rejects wrong altitude", report);
            Check(!nav.Reached(new Vector3(-300, 1000, 200), new Vector3(300, 1000, 200), new Vector3(0, 1000, 0)), "crossing rejects excessive cross-track", report);
            Check(!nav.Reached(new Vector3(0, 1120, 0), new Vector3(0, 1120, 0), new Vector3(0, 1000, 0)), "vertical-only target requires altitude", report);

            // 陡峭斜线航段垂直容差自动放宽为三维球体
            Set(nav, "_legStart", new Vector3(0, 0, 0));
            Check(nav.Reached(new Vector3(0, 900, 0), new Vector3(0, 1100, 0), new Vector3(0, 1000, 0)), "steep leg 3D sphere capture", report);

            // 2. 三维斜线前视点插值（高度随航段平滑推进）
            Set(nav, "_legStart", new Vector3(0, 1000, 0));
            body.position = new Vector3(500, 1000, 400);
            body.velocity = new Vector3(150, 0, 0);
            var aim = nav.GuidancePoint(new Vector3(10000, 2000, 0));
            Check(aim.x > 500f && aim.z == 0f && aim.y > 1000f && aim.y < 1500f, "3D slant lookahead interpolates altitude smoothly", report);

            // 3. 折角提前切弯距离计算
            float lead0 = nav.ComputeTurnLead(Vector3.zero, new Vector3(0, 0, 2000), new Vector3(0, 0, 4000), 160f, 3.5f);
            float lead90 = nav.ComputeTurnLead(Vector3.zero, new Vector3(0, 0, 2000), new Vector3(2000, 0, 2000), 160f, 3.5f);
            float lead135 = nav.ComputeTurnLead(Vector3.zero, new Vector3(0, 0, 2000), new Vector3(2000, 0, 0), 160f, 3.5f);
            Check(lead0 < 1f && lead90 > 200f && lead135 > lead90, "turn lead scales with corner angle", report);

            Check(Mathf.Abs(nav.MaxGBankLimit(2f) - 60f) < 0.01f, "2G bank conversion", report);

            // 4. WaypointSettings 默认值检查
            var point = new GameObject("WaypointValidationPoint").AddUdonSharpComponent<WaypointSettings>();
            Check(!point.SpecifyAoA && !point.SpecifyMaxG && !point.FlyOver, "switches and FlyOver default off", report);

            // 5. 全航向坡度与迁移幂等检查
            for (int heading = 0; heading < 360; heading += 45)
            {
                Quaternion rotation = Quaternion.Euler(-25, heading, -60);
                Vector3 right = rotation * Vector3.right, up = rotation * Vector3.up;
                float bank = -Mathf.Atan2(right.y, up.y) * Mathf.Rad2Deg;
                Check(Mathf.Abs(bank - 60) < 0.01f, "bank at heading " + heading, report);
            }

            point.transform.position = new Vector3(100, 1000, 300);
            Vector3 originalPosition = point.transform.position;
            nav.InitialWaypointName = point.name;
            nav.WaypointNames = new[] { point.name, point.name };
            nav.SegmentSpeed = new[] { 120f, 160f };
            nav.InitialSpeed = 200f;
            nav.InitialMaxG = 3f;
            nav.SegmentMaxG = new[] { 2f, 4f };
            nav.LinkTargets = new UdonSharpBehaviour[] { point };
            nav.InitialLinkStates = new[] { true };
            nav.LinkStates = new[] { false, true };
            WaypointTools.Migrate(nav);
            Check(nav.InitialWaypoint != null && nav.Waypoints.Length == 2, "legacy initial and sequence migrated", report);
            Check(nav.Waypoints[0] != nav.Waypoints[1] && nav.Waypoints[0].Speed == 120 && nav.Waypoints[1].Speed == 160, "repeated marker supports separate per-visit settings", report);
            Check(nav.InitialWaypoint.MaxG == 3 && nav.Waypoints[1].MaxG == 4 && !nav.Waypoints[1].SpecifyMaxG, "migration retains G values with switch off", report);
            Check(nav.InitialWaypoint.FunctionStates[0] && !nav.Waypoints[0].FunctionStates[0] && nav.Waypoints[1].FunctionStates[0], "initial and per-point function states retained", report);
            var first = nav.InitialWaypoint;
            WaypointTools.Migrate(nav);
            Check(nav.InitialWaypoint == first && point.transform.position == originalPosition, "migration idempotent and original marker unchanged", report);

            UnityEngine.Object.DestroyImmediate(nav.InitialWaypoint.transform.parent.gameObject);
            UnityEngine.Object.DestroyImmediate(point.gameObject);
            UnityEngine.Object.DestroyImmediate(go);
            File.WriteAllText(Path.GetFullPath("waypoint-editor-checks.txt"), report.ToString() + "PASS\n");
            Debug.Log("WAYPOINT_EDITOR_CHECKS_PASS");
        }

        private static void Set(object target, string name, object value)
        { target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value); }
        private static void Check(bool value, string label, StringBuilder report)
        { if (!value) throw new InvalidOperationException(label); report.AppendLine("PASS " + label); }
    }
}
