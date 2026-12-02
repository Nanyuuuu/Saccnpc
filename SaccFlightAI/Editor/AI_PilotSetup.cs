// ============================================================================
//  AI_PilotSetup.cs                                  SaccFlightAI  v0.1.0
// ----------------------------------------------------------------------------
//  AI_AltitudeHold 的配套编辑器工具。
//
//  菜单：SaccFlightAI → Setup Altitude Hold On Selected Vehicle
//    · 确保 UdonSharp 程序资产存在（手写 .cs 不会自动生成，这步不能省）
//    · 把 AI_AltitudeHold 挂到 SaccEntity 上
//    · 接线 SAVControl / EntityControl
//    · 找到载具上的 DFUNC_Cruise 并接到 CruiseControl（速度保持靠它）
//    · 重建 ExtensionUdonBehaviours 数组（顺手清空槽，幂等）
//    · 停用旧的 AI_Pilot，移除旧的 AI_AutoCruise
//
//  为什么必须是编辑器脚本：MCP / 运行时都无法设置组件间引用，
//  也无法往数组里塞元素。凡是接线，都得走这条menu。
// ============================================================================

using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UdonSharp;
using UdonSharpEditor;
using SaccFlightAndVehicles;
using SaccFlightAI;

namespace SaccFlightAI.EditorTools
{
    /// <summary>
    /// 一键把 AI_Pilot 装到载具上，并生成一整套调试可视化构件。
    ///
    /// 为什么需要编辑器脚本：SAVControl 是组件引用、ExtensionUdonBehaviours 是数组，
    /// 这两样都没法通过 MCP 工具可靠地接线，必须走编辑器 API。
    ///
    /// 用法：选中载具（或它的任意子物体）→ 菜单 SaccFlightAI → Setup AI Pilot On Selected Vehicle
    ///      不选中任何东西时，会自动找场景里第一个 SaccEntity。
    ///
    /// 首次使用需要跑两次：第一次创建 UdonSharp 程序资产，第二次才绑得上组件
    /// （UdonSharp 的类型查找表是静态缓存，要等一次域重载才会收录新资产）。
    /// </summary>
    public static class AI_PilotSetup
    {
        private const string MatFolder = "Assets/SaccFlightAI/Materials";
        private const string ProgramAssetFolder = "Assets/SaccFlightAI/Udon";
        private const string ProgramAssetPath = ProgramAssetFolder + "/AI_Pilot.asset";

        [MenuItem("SaccFlightAI/Setup AI Pilot On Selected Vehicle")]
        public static void SetupOnSelected()
        {
            // ---------- 0. UdonSharp 程序资产 ----------
            if (!EnsureProgramAsset(typeof(AI_Pilot), "AI_Pilot"))
            {
                return;
            }

            SaccEntity entity = ResolveEntity(out string how);
            if (entity == null)
            {
                Debug.LogError("[AI_PilotSetup] 场景里找不到 SaccEntity。请先往场景里摆一架载具。");
                return;
            }

            SaccAirVehicle sav = entity.GetComponentInChildren<SaccAirVehicle>(true);
            if (sav == null)
            {
                Debug.LogError("[AI_PilotSetup] 目标 " + entity.name + " 上找不到 SaccAirVehicle，它可能不是飞机而是车/船。");
                return;
            }

            Debug.Log("[AI_PilotSetup] 目标载具: " + entity.name + "（来源: " + how + "）");

            // ---------- 1. AI_Pilot 组件 ----------
            AI_Pilot ai = entity.GetComponent<AI_Pilot>();

            // 程序资产是后补的情况下，早先添加的组件 backing 是空的，必须删掉重建，
            // 否则 UdonSharp 会一直报 "Empty UdonBehaviour found"。
            if (ai != null && !IsBound(ai))
            {
                Debug.Log("[AI_PilotSetup] 检测到未绑定的 AI_Pilot（backing 为空），删除重建");
                Object.DestroyImmediate(ai);
                ai = null;
            }

            if (ai == null)
            {
                ai = entity.gameObject.AddComponent<AI_Pilot>();
                Undo.RegisterCreatedObjectUndo(ai, "Add AI_Pilot");
                Debug.Log("[AI_PilotSetup] 已添加 AI_Pilot 组件到 " + entity.name);
            }

            // ---------- 2. 接线 SAVControl ----------
            ai.SAVControl = sav;
            ai.AutoStart = true;
            ai.YieldToPilot = true;
            ai.LogStatus = true;
            ai.TargetAltitude = 100f;   // 首飞用个近一点的目标，方便观察

            // ---------- 3. 调试可视化构件 ----------
            ai.Dbg_AltitudeMarker = MakeCube("DBG_AltitudeMarker", new Color(0.2f, 0.6f, 1f),
                                             new Vector3(30f, 0.2f, 30f));
            ai.Dbg_ClimbCmdBar = MakeCube("DBG_ClimbCmdBar", new Color(0.2f, 1f, 0.4f),
                                          new Vector3(0.6f, 1f, 0.6f));
            ai.Dbg_ClimbActBar = MakeCube("DBG_ClimbActBar", new Color(1f, 0.85f, 0.2f),
                                          new Vector3(0.6f, 1f, 0.6f));
            ai.Dbg_BankCmdWing = MakeCube("DBG_BankCmdWing", new Color(0.2f, 1f, 0.4f),
                                          new Vector3(6f, 0.05f, 0.4f));
            ai.Dbg_BankActWing = MakeCube("DBG_BankActWing", new Color(1f, 0.85f, 0.2f),
                                          new Vector3(6f, 0.05f, 0.4f));
            ai.Dbg_HeadingArrow = MakeCube("DBG_HeadingArrow", new Color(1f, 0.3f, 0.3f),
                                           new Vector3(0.4f, 0.4f, 20f));
            ai.Dbg_WaypointBeam = MakeCube("DBG_WaypointBeam", new Color(1f, 0f, 1f),
                                           new Vector3(0.4f, 0.4f, 1f));

            // ---------- 4. 注册为 SaccEntity 扩展（否则收不到 SFEXT 事件）----------
            if (!IsRegistered(entity, ai))
            {
                List<UdonSharpBehaviour> list = new List<UdonSharpBehaviour>();
                if (entity.ExtensionUdonBehaviours != null)
                {
                    list.AddRange(entity.ExtensionUdonBehaviours);
                }
                list.Add(ai);
                entity.ExtensionUdonBehaviours = list.ToArray();
                EditorUtility.SetDirty(entity);
                Debug.Log("[AI_PilotSetup] 已注册到 Extension Udon Behaviours，当前共 "
                          + list.Count + " 项");
            }
            else
            {
                Debug.Log("[AI_PilotSetup] AI_Pilot 已在 Extension Udon Behaviours 中，跳过");
            }

            // ---------- 5. 保存改动 ----------
            EditorUtility.SetDirty(ai);
            EditorSceneManager.MarkSceneDirty(entity.gameObject.scene);

            Debug.Log("[AI_PilotSetup] 完成。直接 Play 即可观察；调试构件是场景根目录下的 DBG_* 物体。");
        }

        /// <summary>
        /// 装配「高度保持驾驶仪」：装 AI_AltitudeHold，清掉旧版发射器，
        /// 并停用自研的 AI_Pilot（避免多套控制律抢 JoystickOverride）。
        /// </summary>
        [MenuItem("SaccFlightAI/Setup Altitude Hold On Selected Vehicle")]
        public static void SetupAltitudeHold()
        {
            if (!EnsureProgramAsset(typeof(AI_AltitudeHold), "AI_AltitudeHold"))
            {
                return;
            }

            SaccEntity entity = ResolveEntity(out string how);
            if (entity == null)
            {
                Debug.LogError("[AI_PilotSetup] 场景里找不到 SaccEntity。");
                return;
            }

            SaccAirVehicle sav = entity.GetComponentInChildren<SaccAirVehicle>(true);
            if (sav == null)
            {
                Debug.LogError("[AI_PilotSetup] " + entity.name + " 上找不到 SaccAirVehicle。");
                return;
            }

            // 停用九轮那套全姿态控制器
            AI_Pilot oldPilot = entity.GetComponent<AI_Pilot>();
            if (oldPilot != null)
            {
                oldPilot.StopAI();
                oldPilot.AutoStart = false;
                oldPilot.enabled = false;
                EditorUtility.SetDirty(oldPilot);
                Debug.Log("[AI_PilotSetup] 已停用 AI_Pilot");
            }

            // 移除旧版发射器，避免它和高度保持抢 JoystickOverride / 油门
            AI_AutoCruise oldLauncher = entity.GetComponent<AI_AutoCruise>();
            if (oldLauncher != null)
            {
                Object.DestroyImmediate(oldLauncher);
                Debug.Log("[AI_PilotSetup] 已移除旧版 AI_AutoCruise（发射器）");
            }

            AI_AltitudeHold pilot = entity.GetComponent<AI_AltitudeHold>();
            if (pilot == null)
            {
                pilot = entity.gameObject.AddComponent<AI_AltitudeHold>();
                Undo.RegisterCreatedObjectUndo(pilot, "Add AI_AltitudeHold");
            }

            pilot.SAVControl = sav;
            pilot.EntityControl = entity;
            pilot.AutoStart = true;

            // 速度保持：把载具上 Sacc 自带的 DFUNC_Cruise 接进来，油门通道整个交给它。
            // 它住在 SaccEntity 的 Dial_Functions_L/R 数组里，所以 EntityControl 和
            // SFEXT_L_EntityStart 都收得到（SaccEntity L389-396 / L1217-1222）。
            DFUNC_Cruise cruise = entity.GetComponentInChildren<DFUNC_Cruise>(true);
            pilot.CruiseControl = cruise;
            if (cruise == null)
            {
                Debug.LogWarning("[AI_PilotSetup] 载具上没有 DFUNC_Cruise —— "
                    + "速度保持将退回固定油门 CruiseThrottle，TargetSpeed 不生效。");
            }
            else
            {
                EditorUtility.SetDirty(cruise);
                Debug.Log("[AI_PilotSetup] 已接上 DFUNC_Cruise（速度保持）。");
            }

            // 重建扩展数组：顺手清掉被删掉的 AI_AutoCruise 留下的空槽。
            // Unity 删除组件后数组里会留 null 引用，不清的话扩展事件循环会踩空。
            List<UdonSharpBehaviour> list = new List<UdonSharpBehaviour>();
            bool alreadyThere = false;
            int purged = 0;
            if (entity.ExtensionUdonBehaviours != null)
            {
                for (int i = 0; i < entity.ExtensionUdonBehaviours.Length; i++)
                {
                    UdonSharpBehaviour b = entity.ExtensionUdonBehaviours[i];
                    if (b == null) { purged++; continue; }
                    if (b == pilot) { alreadyThere = true; }
                    list.Add(b);
                }
            }
            if (!alreadyThere) { list.Add(pilot); }

            entity.ExtensionUdonBehaviours = list.ToArray();
            EditorUtility.SetDirty(entity);
            Debug.Log("[AI_PilotSetup] 扩展列表重建完成，共 " + list.Count
                + " 项（含 AI_AltitudeHold，清除空槽 " + purged + " 个）");

            EditorUtility.SetDirty(pilot);
            EditorSceneManager.MarkSceneDirty(entity.gameObject.scene);

            Debug.Log("[AI_PilotSetup] 高度保持装配完成：载具 " + entity.name + "（" + how
                + "），目标高度 " + pilot.TargetAltitude + " 米。Play 即生效。");
        }

        [MenuItem("SaccFlightAI/Remove AI Pilot Debug Objects")]
        public static void RemoveDebugObjects()
        {
            int removed = 0;
            foreach (string name in new[]
            {
                "DBG_AltitudeMarker", "DBG_ClimbCmdBar", "DBG_ClimbActBar",
                "DBG_BankCmdWing", "DBG_BankActWing", "DBG_HeadingArrow", "DBG_WaypointBeam"
            })
            {
                GameObject go = FindRootObject(name);
                while (go != null)
                {
                    Undo.DestroyObjectImmediate(go);
                    removed++;
                    go = FindRootObject(name);
                }
            }
            Debug.Log("[AI_PilotSetup] 已删除 " + removed + " 个调试构件");
        }

        // ------------------------------------------------------------------

        /// <summary>
        /// 确保 AI_Pilot 有配套的 UdonSharp 程序资产。
        ///
        /// 手写的 .cs **不会**自动获得程序资产（只有走 Assets/Create/U# Script 才会成对生成）。
        /// 缺了它 UdonSharp 无法把组件编译成 Udon 行为，会报
        /// "Unable to find valid U# program asset associated with script"。
        ///
        /// 返回 false 表示「资产刚建好、但还没被 UdonSharp 的静态查找表收录」，
        /// 需要一次域重载之后再执行本菜单项。
        /// </summary>
        /// <summary>
        /// 把 DFUNC_WaypointNav 装到选中载具上：
        /// 建程序资产 → 加组件 → 接线 → 加进左手柄数组。
        /// </summary>
        [MenuItem("SaccFlightAI/Setup Waypoint Nav On Selected Vehicle")]
        public static void SetupWaypointNav()
        {
            SaccFlightAI.Editor.WaypointTools.Prepare();
            if (!EnsureProgramAsset(typeof(DFUNC_WaypointNav), "DFUNC_WaypointNav")) { return; }

            SaccEntity entity = ResolveEntity(out string how);
            if (entity == null) { Debug.LogError("[AI_PilotSetup] 场景里找不到 SaccEntity。"); return; }

            SaccAirVehicle sav = entity.GetComponentInChildren<SaccAirVehicle>(true);
            if (sav == null) { Debug.LogError("[AI_PilotSetup] " + entity.name + " 上找不到 SaccAirVehicle。"); return; }

            // 导航脚本自带完整控制律，**不依赖 AI_AltitudeHold**
            // （那是给无人 NPC 飞机用的，普通玩家飞机上不该有它）。
            DFUNC_WaypointNav nav = entity.GetComponent<DFUNC_WaypointNav>();
            if (nav == null)
            {
                nav = entity.gameObject.AddComponent<DFUNC_WaypointNav>();
                Undo.RegisterCreatedObjectUndo(nav, "Add DFUNC_WaypointNav");
            }

            nav.SAVControl = sav;
            nav.EntityControl = entity;

            // 自带速度控制；定速引用仅用于接管前关闭它。
            DFUNC_Cruise cruise = entity.GetComponentInChildren<DFUNC_Cruise>(true);
            nav.CruiseControl = cruise;
            nav.BrakeControl = entity.GetComponentInChildren<DFUNC_Brake>(true);
            nav.GearControl = entity.GetComponentInChildren<DFUNC_Gear>(true);
            if (cruise == null)
            {
                Debug.Log("[AI_PilotSetup] 未连接 DFUNC_Cruise，导航仍使用自带速度控制。");
            }
            else
            {
                EditorUtility.SetDirty(cruise);
            }
            EditorUtility.SetDirty(nav);

            // 若作为拨盘功能挂载，从 ExtensionUdonBehaviours 摘除重复项，避免 SFEXT_* 双倍派发
            DeduplicateExtension(entity, nav);

            // 拨盘高亮说明：DFUNC_Bomb **没有** Dial_Funcon（它不是切换型功能，
            // 全包只有少数几个 DFUNC 不带高亮物体），所以这里没有东西可以接管。
            // 本脚本的 Dial_Funcon 留空 = 开启时不会有图标点亮。
            // 需要点亮的话，作者自己做一个 AP 图标物体拖进 Dial_Funcon 即可。

            // 加进左手柄数组 —— 但**只在两个手柄都没有它的时候**。
            // 否则会把已经替换到右手柄（BOMB 原位）的那份又加回左手柄，
            // 结果导航同时挂在两个手柄上（真发生过）。
            bool already = InDial(entity.Dial_Functions_L, nav) || InDial(entity.Dial_Functions_R, nav);
            List<UdonSharpBehaviour> dial = new List<UdonSharpBehaviour>();
            int purged = 0;
            if (entity.Dial_Functions_L != null)
            {
                foreach (UdonSharpBehaviour b in entity.Dial_Functions_L)
                {
                    if (b == null) { purged++; continue; }
                    dial.Add(b);
                }
            }
            string where;
            if (already)
            {
                where = "已在拨盘里，保持原位不动";
            }
            else
            {
                dial.Add(nav);
                where = "追加到左手柄末尾";
            }
            entity.Dial_Functions_L = dial.ToArray();
            EditorUtility.SetDirty(entity);
            EditorSceneManager.MarkSceneDirty(entity.gameObject.scene);

            Debug.Log("[AI_PilotSetup] 航路点导航装配完成：载具 " + entity.name + "（" + how
                + "）。拨盘：" + where + "。左手柄 " + dial.Count + " 项（清空槽 " + purged + " 个），"
                + "右手柄 " + ((entity.Dial_Functions_R != null) ? entity.Dial_Functions_R.Length : 0) + " 项。");
        }

        private static bool InDial(UdonSharpBehaviour[] dial, UdonSharpBehaviour target)
        {
            if (dial == null) { return false; }
            foreach (UdonSharpBehaviour b in dial) { if (b == target) { return true; } }
            return false;
        }

        /// <summary>
        /// 生成一条演示用的**下降进近**航路点链，并把配置填进选中载具的导航脚本。
        /// 仅供测试；正式地图请自己摆点。
        /// </summary>
        [MenuItem("SaccFlightAI/Create Demo Waypoint Chain (Descent)")]
        public static void CreateDemoWaypoints()
        {
            SaccEntity entity = ResolveEntity(out string how);
            if (entity == null) { Debug.LogError("[AI_PilotSetup] 场景里找不到 SaccEntity。"); return; }

            DFUNC_WaypointNav nav = entity.GetComponent<DFUNC_WaypointNav>();
            if (nav == null)
            {
                Debug.LogError("[AI_PilotSetup] 选中的载具上还没有 DFUNC_WaypointNav，"
                    + "请先跑「Setup Waypoint Nav On Selected Vehicle」。");
                return;
            }

            if (nav.InitialWaypoint != null || (nav.Waypoints != null && nav.Waypoints.Length > 0))
            { Debug.LogWarning("[WaypointNav] 已有逐点配置，演示航线不覆盖现有配置。"); return; }
            // 一条从 400 m 缓降到 60 m 的直线进近航线，沿 +Z 铺开
            float[] ys = { 350f, 280f, 210f, 140f, 70f };
            float[] zs = { 1500f, 3000f, 4500f, 6000f, 7500f };
            int n = ys.Length;

            GameObject root = FindRootObject("AI_Waypoints");
            if (root == null) { root = new GameObject("AI_Waypoints"); Undo.RegisterCreatedObjectUndo(root, "Create AI_Waypoints"); }

            Transform[] made = new Transform[n];
            for (int i = 0; i < n; i++)
            {
                string nm = "WP" + (i + 1);
                Transform t = root.transform.Find(nm);
                if (t == null)
                {
                    GameObject g = new GameObject(nm);
                    g.transform.SetParent(root.transform, false);
                    Undo.RegisterCreatedObjectUndo(g, "Create " + nm);
                    t = g.transform;
                }
                t.position = new Vector3(0f, ys[i], zs[i]);
                made[i] = t;
            }

            // 初始航路点 = WP1，序列 = WP2..WP5
            nav.InitialWaypointName = made[0].name;
            nav.InitialSpeed = 200f;
            nav.InitialMaxG = 2.5f;

            int segs = n - 1;
            nav.WaypointNames = new string[segs];
            nav.SegmentSpeed = new float[segs];
            nav.SegmentMaxG = new float[segs];
            for (int i = 0; i < segs; i++)
            {
                nav.WaypointNames[i] = made[i + 1].name;
                nav.SegmentSpeed[i] = 160f;
                nav.SegmentMaxG[i] = 2f;
            }

            SaccFlightAI.Editor.WaypointTools.Migrate(nav);

            EditorUtility.SetDirty(nav);
            EditorSceneManager.MarkSceneDirty(entity.gameObject.scene);

            Debug.Log("[AI_PilotSetup] 演示航线已生成：初始点 " + made[0].name
                + "，之后 " + segs + " 段（" + string.Join(" → ", System.Array.ConvertAll(nav.WaypointNames, x => x)) + "）。"
                + " 高度 400 → 70 m，速度 200 → 160 m/s。");
        }

        /// <summary>
        /// 把载具拨盘上的 BOMB 功能就地替换成航路点导航（AP）。
        /// 先把导航从拨盘里摘掉，再放回原 BOMB 的位置，保证不重复。
        /// </summary>
        [MenuItem("SaccFlightAI/Replace Bomb With Waypoint Nav (Selected Vehicle)")]
        public static void ReplaceBombWithNav()
        {
            SaccEntity entity = ResolveEntity(out string how);
            if (entity == null) { Debug.LogError("[AI_PilotSetup] 场景里找不到 SaccEntity。"); return; }

            DFUNC_WaypointNav nav = entity.GetComponent<DFUNC_WaypointNav>();
            if (nav == null)
            {
                Debug.LogError("[AI_PilotSetup] 载具上没有 DFUNC_WaypointNav，"
                    + "请先跑「Setup Waypoint Nav On Selected Vehicle」。");
                return;
            }

            int replaced = 0;
            replaced += ReplaceInDial(ref entity.Dial_Functions_L, nav, "左手柄");
            replaced += ReplaceInDial(ref entity.Dial_Functions_R, nav, "右手柄");

            // ---------------------------------------------------------------
            // SAV_KeyboardControls 的 LfuncN / RfuncN 槽位也要一起换。
            // 它才是"按键触发拨盘功能"的注册表（SAV_KeyboardControls.cs:60-138，
            // 按下对应键就 SendCustomEvent("KeyboardInput")）。
            // 只换拨盘不换这里 = 按下的键仍然打到 Bomb 身上 = 崩。
            // ---------------------------------------------------------------
            SAV_KeyboardControls kb = entity.GetComponentInChildren<SAV_KeyboardControls>(true);
            int kbHits = 0;
            if (kb != null)
            {
                System.Type kbt = typeof(SAV_KeyboardControls);
                for (int i = 1; i <= 10; i++)
                {
                    kbHits += RewireKeySlot(kb, kbt, "Lfunc" + i, nav);
                    kbHits += RewireKeySlot(kb, kbt, "Rfunc" + i, nav);
                }
                EditorUtility.SetDirty(kb);
            }

            // ---------------------------------------------------------------
            // 把 DFUNC_Bomb **整个 GameObject 停用**（不删组件）。
            //
            // 为什么它必须处理：Bomb 被摘出拨盘后就再也收不到 SFEXT_L_EntityStart
            // —— SaccEntity 只广播给 ExtensionUdonBehaviours + 两个拨盘数组
            //（SaccEntity.cs:1335），于是它的 EntityControl 永远是 null，
            // 而 KeyboardInput() 一被调用就在 DFUNC_Bomb.cs:505 抛
            // NullReferenceException 并把整个 UdonBehaviour 永久 halt。
            //
            // 为什么是停用而不是删除：SF-1 是**预制体实例**，删组件会留下
            // "removed component" 覆写，UdonSharp 随后报
            // "Cannot upgrade scene behaviour ... its prefab must be upgraded"。
            // 停用 GameObject 同样能止住 Update()，且不碰预制体。
            // 按键注册表已经改指向本脚本，没人会再 SendCustomEvent 给 Bomb。
            // ---------------------------------------------------------------
            int bombDisabled = 0;
            DFUNC_Bomb[] bombs = entity.GetComponentsInChildren<DFUNC_Bomb>(true);
            foreach (DFUNC_Bomb b in bombs)
            {
                if (b.gameObject.activeSelf)
                {
                    Debug.Log("[AI_PilotSetup] 停用 DFUNC_Bomb 所在物体（已不在拨盘上，留着会在 EntityControl==null 时崩）: "
                        + b.gameObject.name);
                    Undo.RecordObject(b.gameObject, "Disable DFUNC_Bomb");
                    b.gameObject.SetActive(false);
                    bombDisabled++;
                }
            }

            EditorUtility.SetDirty(entity);
            EditorSceneManager.MarkSceneDirty(entity.gameObject.scene);

            if (replaced == 0 && kbHits == 0 && bombDisabled == 0)
            {
                Debug.LogWarning("[AI_PilotSetup] 没找到可替换的东西：两个拨盘里都没有名字带 Bomb 的功能，"
                    + "SAV_KeyboardControls 也在（" + (kb != null ? "有" : "无") + "）。"
                    + "左手柄 " + entity.Dial_Functions_L.Length + " 项，"
                    + "右手柄 " + entity.Dial_Functions_R.Length + " 项。");
            }
            else
            {
                Debug.Log("[AI_PilotSetup] BOMB → AP 完成：拨盘 " + replaced + " 处，"
                    + "按键注册表 " + kbHits + " 处，停用 Bomb 物体 " + bombDisabled + " 个。"
                    + " 左手柄 " + entity.Dial_Functions_L.Length + " 项，"
                    + "右手柄 " + entity.Dial_Functions_R.Length + " 项。");
            }
        }

        /// <summary>按键注册表里某个槽位指向 Bomb 的话，改成指向 nav</summary>
        private static int RewireKeySlot(SAV_KeyboardControls kb, System.Type kbt, string fieldName, UdonSharpBehaviour nav)
        {
            System.Reflection.FieldInfo f = kbt.GetField(fieldName,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (f == null) { return 0; }

            UdonSharpBehaviour cur = f.GetValue(kb) as UdonSharpBehaviour;
            if (cur == null) { return 0; }
            if (cur.GetType().Name == "DFUNC_Bomb" || cur.GetType().Name.Contains("Bomb"))
            {
                f.SetValue(kb, nav);
                Debug.Log("[AI_PilotSetup] 按键注册表 " + fieldName + "：" + cur.GetType().Name + " → DFUNC_WaypointNav");
                return 1;
            }
            return 0;
        }

        /// <summary>把 dial 里所有名字带 Bomb 的项换成 nav；同时把 nav 的旧位置摘掉。</summary>
        private static int ReplaceInDial(ref UdonSharpBehaviour[] dial, UdonSharpBehaviour nav, string label)
        {
            if (dial == null) { return 0; }

            // 先确认这个拨盘里**真的有** Bomb 可换。没有就整支不动 ——
            // 否则会把已经安放好的 nav 摘掉却无处可放，导航就掉出拨盘了（真发生过）。
            int bombCount = 0;
            foreach (UdonSharpBehaviour b in dial)
            {
                if (b == null) { continue; }
                string n = b.GetType().Name;
                if (n == "DFUNC_Bomb" || n.Contains("Bomb")) { bombCount++; }
            }
            if (bombCount == 0) { return 0; }

            int hits = 0;
            int removed = 0;
            List<UdonSharpBehaviour> outp = new List<UdonSharpBehaviour>();
            foreach (UdonSharpBehaviour b in dial)
            {
                if (b == null) { continue; }
                if (b == nav)
                {
                    // 旧位置摘掉：只在 BOMB 的位置放回一份，避免同时挂在两个拨盘上。
                    removed++;
                    continue;
                }

                string tn = b.GetType().Name;
                if (tn == "DFUNC_Bomb" || tn.Contains("Bomb"))
                {
                    outp.Add(nav);
                    hits++;
                    Debug.Log("[AI_PilotSetup] " + label + "：" + tn + " → DFUNC_WaypointNav");
                }
                else
                {
                    outp.Add(b);
                }
            }
            if (hits > 0 || removed > 0)
            {
                dial = outp.ToArray();
                if (removed > 0)
                {
                    Debug.Log("[AI_PilotSetup] " + label + "：从旧位置摘除 DFUNC_WaypointNav " + removed + " 处");
                }
            }
            return hits;
        }

        /// <summary>
        /// 把导航放回右手柄，位置取按键注册表里那个槽位的下标。
        /// 按键槽位和拨盘格子本来就该对应（RfuncN ↔ 下标 N-1），用它当依据最稳。
        /// </summary>
        [MenuItem("SaccFlightAI/Restore Waypoint Nav To Right Dial (Selected Vehicle)")]
        public static void RestoreNavToRightDial()
        {
            SaccEntity entity = ResolveEntity(out string how);
            if (entity == null) { Debug.LogError("[AI_PilotSetup] 场景里找不到 SaccEntity。"); return; }

            DFUNC_WaypointNav nav = entity.GetComponent<DFUNC_WaypointNav>();
            if (nav == null) { Debug.LogError("[AI_PilotSetup] 载具上没有 DFUNC_WaypointNav。"); return; }

            // 从按键注册表反推格子号
            int slot = -1;
            SAV_KeyboardControls kb = entity.GetComponentInChildren<SAV_KeyboardControls>(true);
            if (kb != null)
            {
                System.Type kbt = typeof(SAV_KeyboardControls);
                for (int i = 1; i <= 10 && slot < 0; i++)
                {
                    System.Reflection.FieldInfo f = kbt.GetField("Rfunc" + i,
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    if (f == null) { continue; }
                    if ((f.GetValue(kb) as UdonSharpBehaviour) == nav) { slot = i - 1; }
                }
            }

            List<UdonSharpBehaviour> outp = new List<UdonSharpBehaviour>();
            int cut = -1;
            if (entity.Dial_Functions_R != null)
            {
                for (int i = 0; i < entity.Dial_Functions_R.Length; i++)
                {
                    UdonSharpBehaviour b = entity.Dial_Functions_R[i];
                    if (b == null) { continue; }
                    if (b == nav) { continue; }   // 旧位置摘掉
                    if (cut < 0 && slot >= 0 && i >= slot) { cut = outp.Count; }
                    outp.Add(b);
                }
            }
            if (cut < 0) { cut = outp.Count; }
            outp.Insert(cut, nav);

            entity.Dial_Functions_R = outp.ToArray();
            EditorUtility.SetDirty(entity);
            EditorSceneManager.MarkSceneDirty(entity.gameObject.scene);

            Debug.Log("[AI_PilotSetup] 导航已放回右手柄第 " + cut + " 格（按键注册表说它在 Rfunc" + (slot + 1)
                + "）。右手柄现在 " + outp.Count + " 项，左手柄 "
                + ((entity.Dial_Functions_L != null) ? entity.Dial_Functions_L.Length : 0) + " 项。");
        }

        /// <summary>
        /// 把航路点导航从**左手柄**摘掉（保留右手柄那份）。
        /// 用在「装配时加到了左手柄，但其实应该待在 BOMB 原来的右手柄位置」这种情况。
        /// </summary>
        [MenuItem("SaccFlightAI/Purge Waypoint Nav From Left Dial (Selected Vehicle)")]
        public static void PurgeNavFromLeftDial()
        {
            SaccEntity entity = ResolveEntity(out string how);
            if (entity == null) { Debug.LogError("[AI_PilotSetup] 场景里找不到 SaccEntity。"); return; }

            DFUNC_WaypointNav nav = entity.GetComponent<DFUNC_WaypointNav>();
            if (nav == null) { Debug.LogError("[AI_PilotSetup] 载具上没有 DFUNC_WaypointNav。"); return; }

            int n = PurgeFromDial(ref entity.Dial_Functions_L, nav, "左手柄");
            EditorUtility.SetDirty(entity);
            EditorSceneManager.MarkSceneDirty(entity.gameObject.scene);
            Debug.Log("[AI_PilotSetup] 左手柄摘除 " + n + " 处。左手柄现在 "
                + entity.Dial_Functions_L.Length + " 项，右手柄 " + entity.Dial_Functions_R.Length + " 项。");
        }

        private static int PurgeFromDial(ref UdonSharpBehaviour[] dial, UdonSharpBehaviour nav, string label)
        {
            if (dial == null) { return 0; }
            int removed = 0;
            List<UdonSharpBehaviour> outp = new List<UdonSharpBehaviour>();
            foreach (UdonSharpBehaviour b in dial)
            {
                if (b == null) { continue; }
                if (b == nav) { removed++; continue; }
                outp.Add(b);
            }
            if (removed > 0)
            {
                dial = outp.ToArray();
                Debug.Log("[AI_PilotSetup] " + label + "：摘除 DFUNC_WaypointNav " + removed + " 处");
            }
            return removed;
        }

        private static int DeduplicateExtension(SaccEntity entity, UdonSharpBehaviour target)
        {
            if (entity == null || entity.ExtensionUdonBehaviours == null || target == null) { return 0; }
            int removed = 0;
            List<UdonSharpBehaviour> list = new List<UdonSharpBehaviour>();
            foreach (UdonSharpBehaviour b in entity.ExtensionUdonBehaviours)
            {
                if (b == null || b == target) { if (b == target) removed++; continue; }
                list.Add(b);
            }
            if (removed > 0 || list.Count != entity.ExtensionUdonBehaviours.Length)
            {
                entity.ExtensionUdonBehaviours = list.ToArray();
                EditorUtility.SetDirty(entity);
            }
            return removed;
        }

        [MenuItem("SaccFlightAI/Setup Unmanned NPC Waypoint Flight")]
        public static void SetupUnmannedNPC()
        {
            SaccFlightAI.Editor.WaypointTools.Prepare();
            if (!EnsureProgramAsset(typeof(DFUNC_WaypointNav), "DFUNC_WaypointNav")) { return; }

            SaccEntity entity = ResolveEntity(out string how);
            if (entity == null) { Debug.LogError("[AI_PilotSetup] 场景里找不到 SaccEntity。"); return; }
            SaccAirVehicle sav = entity.GetComponentInChildren<SaccAirVehicle>(true);
            if (sav == null) { Debug.LogError("[AI_PilotSetup] 找不到 SaccAirVehicle。"); return; }

            DFUNC_WaypointNav nav = entity.GetComponent<DFUNC_WaypointNav>();
            if (nav == null)
            {
                nav = entity.gameObject.AddComponent<DFUNC_WaypointNav>();
                Undo.RegisterCreatedObjectUndo(nav, "Add DFUNC_WaypointNav");
            }

            nav.SAVControl = sav;
            nav.EntityControl = entity;
            nav.CruiseControl = entity.GetComponentInChildren<DFUNC_Cruise>(true);
            nav.BrakeControl = entity.GetComponentInChildren<DFUNC_Brake>(true);
            nav.GearControl = entity.GetComponentInChildren<DFUNC_Gear>(true);
            nav.UnmannedNPCMode = true;
            nav.LoopRoute = true;
            nav.AutoAdaptVehicleGains = true;

            PurgeFromDial(ref entity.Dial_Functions_L, nav, "左手柄");
            PurgeFromDial(ref entity.Dial_Functions_R, nav, "右手柄");
            if (!IsRegistered(entity, nav))
            {
                List<UdonSharpBehaviour> ext = new List<UdonSharpBehaviour>();
                if (entity.ExtensionUdonBehaviours != null)
                {
                    foreach (var b in entity.ExtensionUdonBehaviours) { if (b != null) ext.Add(b); }
                }
                ext.Add(nav);
                entity.ExtensionUdonBehaviours = ext.ToArray();
            }

            UdonSharpEditorUtility.CopyProxyToUdon(nav);
            UdonSharpEditorUtility.CopyProxyToUdon(entity);
            EditorUtility.SetDirty(nav);
            EditorUtility.SetDirty(entity);
            EditorSceneManager.MarkSceneDirty(entity.gameObject.scene);
            Debug.Log("[AI_PilotSetup] 无人 NPC 自动航点巡航装配完成：" + entity.name + "（" + how + "）。");
        }

        [MenuItem("SaccFlightAI/Repair & Sync Current Scene WaypointNav")]
        public static void RepairCurrentScene()
        {
            SaccFlightAI.Editor.WaypointTools.Prepare();
            RemoveDebugObjects();

            int repaired = 0;
            foreach (DFUNC_WaypointNav nav in Object.FindObjectsOfType<DFUNC_WaypointNav>(true))
            {
                SaccEntity entity = nav.EntityControl != null ? nav.EntityControl : nav.GetComponentInParent<SaccEntity>();
                if (entity == null) { continue; }
                SaccAirVehicle sav = nav.SAVControl as SaccAirVehicle;
                if (sav == null) { sav = entity.GetComponentInChildren<SaccAirVehicle>(true); }

                nav.SAVControl = sav;
                nav.EntityControl = entity;
                nav.CruiseControl = entity.GetComponentInChildren<DFUNC_Cruise>(true);
                nav.BrakeControl = entity.GetComponentInChildren<DFUNC_Brake>(true);
                nav.GearControl = entity.GetComponentInChildren<DFUNC_Gear>(true);
                nav.AutoAdaptVehicleGains = true;
                nav.FlightStyle = 0;
                nav.PitchResponseScale = 1f;
                nav.RollResponseScale = 1f;
                nav.YawResponseScale = 1f;
                nav.VectorGuidanceGain = 0.65f;
                nav.LookAheadTime = 3.5f;
                nav.MinimumLookAhead = 180f;
                nav.LookAheadTurnRadii = 0.85f;
                nav.MaxBank = 75f;
                nav.DefaultMaxG = 6f;
                nav.MinTransportG = 0.25f;
                nav.MinSafeAltitude = 120f;
                nav.PitchGGain = 0.14f;
                nav.PitchQFeedforward = 0.25f;
                nav.PitchRateDamp = 0.25f;
                nav.PitchIntegralGain = 0.08f;
                nav.RollGain = 0.018f;
                nav.RollRateDamp = 0.09f;
                nav.YawCoordination = true;
                nav.YawRateGain = 0.6f;
                nav.SideslipGain = 0.05f;
                nav.MaxYaw = 0.5f;
                nav.SpeedProportional = 0.04f;
                nav.SpeedIntegral = 0.03f;
                nav.InitialThrottle = 0.65f;
                nav.EnableDiveAirbrake = true;
                nav.OverspeedAirbrakeBand = 15f;
                nav.ArriveRadius = 150f;
                nav.ArriveAltTolerance = 50f;
                nav.MaxReattackAttempts = 3;
                nav.LoopRoute = true;
                nav.UnmannedNPCMode = false;

                // 拨盘与扩展列表去重：若位于拨盘，则从 ExtensionUdonBehaviours 摘除
                if (nav.Dial_Funcon == null && !InDial(entity.Dial_Functions_R, nav) && !InDial(entity.Dial_Functions_L, nav))
                {
                    if (!IsRegistered(entity, nav))
                    {
                        var ext = new List<UdonSharpBehaviour>();
                        if (entity.ExtensionUdonBehaviours != null)
                        {
                            foreach (var b in entity.ExtensionUdonBehaviours) { if (b != null) ext.Add(b); }
                        }
                        ext.Add(nav);
                        entity.ExtensionUdonBehaviours = ext.ToArray();
                    }
                }
                else
                {
                    PurgeFromDial(ref entity.Dial_Functions_L, nav, "左手柄");
                    DeduplicateExtension(entity, nav);
                }

                // 清理拨盘空槽
                entity.Dial_Functions_L = CleanNulls(entity.Dial_Functions_L);
                entity.Dial_Functions_R = CleanNulls(entity.Dial_Functions_R);
                entity.ExtensionUdonBehaviours = CleanNulls(entity.ExtensionUdonBehaviours);

                UdonSharpEditorUtility.CopyProxyToUdon(nav);
                UdonSharpEditorUtility.CopyProxyToUdon(entity);
                EditorUtility.SetDirty(nav);
                EditorUtility.SetDirty(entity);

                SAV_KeyboardControls kb = entity.GetComponentInChildren<SAV_KeyboardControls>(true);
                if (kb != null)
                {
                    UdonSharpEditorUtility.CopyProxyToUdon(kb);
                    EditorUtility.SetDirty(kb);
                }
                repaired++;
            }

            foreach (WaypointSettings wp in Object.FindObjectsOfType<WaypointSettings>(true))
            {
                UdonSharpEditorUtility.CopyProxyToUdon(wp);
                EditorUtility.SetDirty(wp);
            }

            EditorSceneManager.MarkAllScenesDirty();
            EditorSceneManager.SaveOpenScenes();
            Debug.Log("[AI_PilotSetup] 场景 WaypointNav 修复与 Udon 同步完成，共处理 " + repaired + " 架载具。");
        }

        [MenuItem("SaccFlightAI/Create Complex 3D Test Route")]
        public static void CreateComplex3DTestRoute()
        {
            SaccFlightAI.Editor.WaypointTools.Prepare();
            SaccEntity entity = ResolveEntity(out string how);
            if (entity == null) { Debug.LogError("[AI_PilotSetup] 场景里找不到 SaccEntity。"); return; }

            DFUNC_WaypointNav nav = entity.GetComponent<DFUNC_WaypointNav>();
            if (nav == null)
            {
                Debug.LogError("[AI_PilotSetup] 选中载具上没有 DFUNC_WaypointNav，请先执行 Setup Waypoint Nav。");
                return;
            }

            GameObject root = FindRootObject("AI_Waypoints");
            if (root == null)
            {
                root = new GameObject("AI_Waypoints");
                Undo.RegisterCreatedObjectUndo(root, "Create AI_Waypoints");
            }
            root.transform.position = Vector3.zero;

            // 6 个三维复杂机动航点：平飞对准 → 斜向65°右爬(+360m) → 110°右急转俯冲(-300m) → 100°右爬严格过门(+440m) → S弯左俯(-400m) → 130°左掉头闭合循环
            Vector3[] positions = new[]
            {
                new Vector3(0f, 220f, 1400f),
                new Vector3(1200f, 580f, 2600f),
                new Vector3(2400f, 280f, 1600f),
                new Vector3(1100f, 720f, 400f),
                new Vector3(-800f, 320f, 1200f),
                new Vector3(-900f, 220f, 200f)
            };
            float[] speeds = { 160f, 170f, 180f, 160f, 175f, 155f };
            bool[] flyOvers = { false, false, false, true, false, true };

            Material gateMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/SaccFlightAI/Materials/Dbg_3399FF.mat");
            if (gateMat == null) { gateMat = GetMaterial(new Color(0.2f, 0.6f, 1f)); }

            WaypointSettings[] created = new WaypointSettings[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                string wpName = "WP" + (i + 1);
                Transform t = root.transform.Find(wpName);
                GameObject go;
                if (t == null)
                {
                    go = new GameObject(wpName);
                    go.transform.SetParent(root.transform, false);
                    Undo.RegisterCreatedObjectUndo(go, "Create " + wpName);
                }
                else
                {
                    go = t.gameObject;
                }
                go.transform.position = positions[i];
                if (i + 1 < positions.Length)
                {
                    Vector3 fwd = positions[i + 1] - positions[i];
                    if (fwd.sqrMagnitude > 1f) { go.transform.rotation = Quaternion.LookRotation(fwd.normalized, Vector3.up); }
                }
                else
                {
                    Vector3 fwd = positions[0] - positions[i];
                    if (fwd.sqrMagnitude > 1f) { go.transform.rotation = Quaternion.LookRotation(fwd.normalized, Vector3.up); }
                }

                // 保留/重建视觉门框 Cube（纯视觉，关闭碰撞体）
                Transform cubeT = go.transform.Find("Cube");
                GameObject cube;
                if (cubeT == null)
                {
                    cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    cube.name = "Cube";
                    cube.transform.SetParent(go.transform, false);
                }
                else
                {
                    cube = cubeT.gameObject;
                }
                cube.layer = 31;
                cube.transform.localPosition = Vector3.zero;
                cube.transform.localRotation = Quaternion.identity;
                cube.transform.localScale = new Vector3(400f, 100f, 1f);
                Collider col = cube.GetComponent<Collider>();
                if (col != null) { col.enabled = false; }
                Renderer rend = cube.GetComponent<Renderer>();
                if (rend != null && gateMat != null) { rend.sharedMaterial = gateMat; }

                WaypointSettings ws = go.GetComponent<WaypointSettings>();
                if (ws == null) { ws = UdonSharpUndo.AddComponent<WaypointSettings>(go); }
                ws.Speed = speeds[i];
                ws.SpecifyMaxG = false;
                ws.MaxG = 4f;
                ws.SpecifyAoA = false;
                ws.AoA = 5f;
                ws.FlyOver = flyOvers[i];
                ws.CustomArriveRadius = 0f;
                ws.CustomAltTolerance = 0f;
                UdonSharpEditorUtility.CopyProxyToUdon(ws);
                EditorUtility.SetDirty(ws);
                created[i] = ws;
            }

            nav.InitialWaypoint = created[0];
            var seq = new WaypointSettings[created.Length - 1];
            for (int i = 1; i < created.Length; i++) { seq[i - 1] = created[i]; }
            nav.Waypoints = seq;
            nav.LoopRoute = true;
            nav.UnmannedNPCMode = false;
            UdonSharpEditorUtility.CopyProxyToUdon(nav);
            EditorUtility.SetDirty(nav);
            EditorSceneManager.MarkSceneDirty(entity.gameObject.scene);
            EditorSceneManager.SaveOpenScenes();
            Debug.Log("[AI_PilotSetup] 复杂三维测试航线已创建并保存（WP1..WP6，含斜爬/急转俯冲/S弯/严格过门与循环）。");
        }

        private static UdonSharpBehaviour[] CleanNulls(UdonSharpBehaviour[] arr)
        {
            if (arr == null) { return new UdonSharpBehaviour[0]; }
            var list = new List<UdonSharpBehaviour>();
            foreach (var b in arr) { if (b != null) list.Add(b); }
            return list.ToArray();
        }

        private static bool EnsureProgramAsset(System.Type behaviourType, string assetName)
        {
            string path = ProgramAssetFolder + "/" + assetName + ".asset";
            UdonSharpProgramAsset existing = AssetDatabase.LoadAssetAtPath<UdonSharpProgramAsset>(path);

            if (existing == null || existing.sourceCsScript == null)
            {
                MonoScript script = FindScript(behaviourType, assetName);
                if (script == null)
                {
                    Debug.LogError("[AI_PilotSetup] 找不到 " + assetName + ".cs 的 MonoScript，无法创建程序资产。");
                    return false;
                }

                if (!AssetDatabase.IsValidFolder(ProgramAssetFolder))
                {
                    AssetDatabase.CreateFolder("Assets/SaccFlightAI", "Udon");
                }

                UdonSharpProgramAsset created = ScriptableObject.CreateInstance<UdonSharpProgramAsset>();
                created.sourceCsScript = script;
                AssetDatabase.CreateAsset(created, path);
                AssetDatabase.SaveAssets();
                Debug.Log("[AI_PilotSetup] 已创建 UdonSharp 程序资产: " + path);
            }

            // UdonSharp 的类型查找表是静态缓存，新建的资产要等一次域重载才会被收录
            if (UdonSharpEditorUtility.GetUdonSharpProgramAsset(behaviourType) == null)
            {
                Debug.LogWarning("[AI_PilotSetup] UdonSharp 尚未收录 " + assetName + " 的程序资产。"
                    + "请等 Unity 完成一次脚本重载，然后**再执行一次本菜单项**。");
                return false;
            }

            return true;
        }

        private static MonoScript FindScript(System.Type behaviourType, string assetName)
        {
            string[] guids = AssetDatabase.FindAssets(assetName + " t:MonoScript");
            for (int i = 0; i < guids.Length; i++)
            {
                MonoScript ms = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(guids[i]));
                if (ms != null && ms.GetClass() == behaviourType)
                {
                    return ms;
                }
            }
            return null;
        }

        private static SaccEntity ResolveEntity(out string how)
        {
            how = "场景查找";
            GameObject sel = Selection.activeGameObject;
            if (sel != null)
            {
                SaccEntity bySelf = sel.GetComponent<SaccEntity>();
                if (bySelf != null) { how = "选中物体自身"; return bySelf; }

                SaccEntity byParent = sel.GetComponentInParent<SaccEntity>();
                if (byParent != null) { how = "选中物体的父级"; return byParent; }

                SaccEntity byChild = sel.GetComponentInChildren<SaccEntity>();
                if (byChild != null) { how = "选中物体的子级"; return byChild; }
            }

            return Object.FindObjectOfType<SaccEntity>();
        }

        /// <summary>组件背后的 UdonBehaviour 是否已经绑定了程序资产。</summary>
        private static bool IsBound(AI_Pilot ai)
        {
            var backing = UdonSharpEditorUtility.GetBackingUdonBehaviour(ai);
            return backing != null && backing.programSource != null;
        }

        private static bool IsRegistered(SaccEntity entity, UdonSharpBehaviour behaviour)
        {
            if (entity.ExtensionUdonBehaviours == null) { return false; }
            for (int i = 0; i < entity.ExtensionUdonBehaviours.Length; i++)
            {
                if (entity.ExtensionUdonBehaviours[i] == behaviour) { return true; }
            }
            return false;
        }

        private static Transform MakeCube(string name, Color color, Vector3 scale)
        {
            // 幂等：同名的已存在就复用。本菜单项可能被执行多次（例如首次需
            // 先创建 UdonSharp 程序资产、重载后再跑一次），无脑 CreatePrimitive
            // 会不断堆积垃圾物体。
            GameObject existing = FindRootObject(name);
            if (existing != null)
            {
                existing.transform.localScale = scale;
                Renderer existingRenderer = existing.GetComponent<Renderer>();
                if (existingRenderer != null) { existingRenderer.sharedMaterial = GetMaterial(color); }
                return existing.transform;
            }

            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;

            // 调试构件不参与任何物理，否则会干扰载具的射线检测
            Collider col = go.GetComponent<Collider>();
            if (col != null) { Object.DestroyImmediate(col); }

            go.transform.localScale = scale;

            Renderer rend = go.GetComponent<Renderer>();
            if (rend != null)
            {
                rend.sharedMaterial = GetMaterial(color);
            }

            Undo.RegisterCreatedObjectUndo(go, "Create Debug Visual");
            return go.transform;
        }

        /// <summary>按名字找场景根物体，包含未激活的（GameObject.Find 找不到隐藏物体）。</summary>
        private static GameObject FindRootObject(string name)
        {
            UnityEngine.SceneManagement.Scene scene =
                UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            GameObject[] roots = scene.GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
            {
                if (roots[i].name == name) { return roots[i]; }
            }
            return null;
        }

        private static Material GetMaterial(Color color)
        {
            if (!AssetDatabase.IsValidFolder(MatFolder))
            {
                if (!AssetDatabase.IsValidFolder("Assets/SaccFlightAI"))
                {
                    AssetDatabase.CreateFolder("Assets", "SaccFlightAI");
                }
                AssetDatabase.CreateFolder("Assets/SaccFlightAI", "Materials");
            }

            string path = MatFolder + "/Dbg_" + ColorUtility.ToHtmlStringRGB(color) + ".mat";
            Material existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null) { return existing; }

            Shader shader = Shader.Find("Unlit/Color");
            if (shader == null) { shader = Shader.Find("Universal Render Pipeline/Unlit"); }
            if (shader == null) { shader = Shader.Find("Standard"); }

            Material mat = new Material(shader);
            // 兼容内置管线(_Color)与 URP(_BaseColor)
            if (mat.HasProperty("_BaseColor")) { mat.SetColor("_BaseColor", color); }
            if (mat.HasProperty("_Color")) { mat.SetColor("_Color", color); }

            AssetDatabase.CreateAsset(mat, path);
            AssetDatabase.SaveAssets();
            return mat;
        }
    }
}
