using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UdonSharp;
using UdonSharpEditor;
using VRC.SDKBase;
using VRC.Udon;
using VRC.SDK3.ClientSim;
using SaccFlightAndVehicles;

namespace SaccFlightAI.Editor
{
    // 真实 Sacc 物理 + 编译后 Udon 导航的闭环全三维试飞验证套件。
    [InitializeOnLoad]
    public static class WaypointFlightProbe
    {
        private const string Key = "SaccFlightAI.WaypointProbe";
        private const string ExportAfterKey = "SaccFlightAI.WaypointProbe.ExportAfter";
        private const string PrevSceneKey = "SaccFlightAI.WaypointProbe.PrevScene";
        private const string Scene = "Assets/SaccFlightAI/Tests/WaypointTrial.unity";

        private static UdonBehaviour nav, air;
        private static UdonBehaviour[] pts = new UdonBehaviour[5];
        private static Transform[] ptTrans = new Transform[5];
        private static UdonBehaviour linked;
        private static Rigidbody body;
        private static float start, nextSample;
        private static double deadline;
        private static int phase, subphase, errors;
        private static int maxIdxReached;
        private static float minAltSeen, maxBankSeen, peakVertGSeen;
        private static bool sawReattack, sawLoopWrap;
        private static StringBuilder report = new StringBuilder();

        static WaypointFlightProbe()
        {
            EditorApplication.update += Tick;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        private static string FindExampleScene()
        {
            string[] candidates =
            {
                "Assets/SaccFlightAndVehicles1.8.1/SaccFlightAndVehicles/SaccFlightExample.unity",
                "Assets/SaccFlightAndVehicles/SaccFlightExample.unity"
            };
            foreach (string c in candidates)
            {
                if (File.Exists(Path.GetFullPath(c))) { return c; }
            }
            throw new FileNotFoundException("SaccFlightExample.unity not found.");
        }

        [MenuItem("SaccFlightAI/Run Full v0.4.0 Complex 3D Flight Suite")]
        public static void BuildAndRunMenu()
        {
            SessionState.SetBool(ExportAfterKey, false);
            BuildAndRun();
        }

        [MenuItem("SaccFlightAI/Run All (Repair Scene + 3D Flight Tests + Export v0.4.0)")]
        public static void RunAllMenu()
        {
            const string mainScene = "Assets/Scenes/VRCDefaultWorldScene.unity";
            if (EditorSceneManager.GetActiveScene().path != mainScene && File.Exists(Path.GetFullPath(mainScene)))
            {
                EditorSceneManager.OpenScene(mainScene);
            }
            SaccFlightAI.EditorTools.AI_PilotSetup.RepairCurrentScene();
            SaccFlightAI.EditorTools.AI_PilotSetup.CreateComplex3DTestRoute();
            SessionState.SetBool(ExportAfterKey, true);
            BuildAndRun();
        }

        public static void Build()
        {
            WaypointValidation.Prepare();
            string curPath = EditorSceneManager.GetActiveScene().path;
            if (!string.IsNullOrEmpty(curPath) && curPath != Scene)
            {
                SessionState.SetString(PrevSceneKey, curPath);
            }

            var scene = EditorSceneManager.OpenScene(FindExampleScene());
            EditorApplication.ExecuteMenuItem("SaccFlight/RenameLayers");

            SaccEntity entity = null;
            foreach (var candidate in UnityEngine.Object.FindObjectsOfType<SaccEntity>(true))
            {
                if (candidate.name.StartsWith("SF-1") && candidate.GetComponentInChildren<SaccAirVehicle>(true) != null)
                { entity = candidate; break; }
            }
            if (entity == null) throw new InvalidOperationException("No SF-1 found in example scene.");

            var flight = entity.GetComponentInChildren<SaccAirVehicle>(true);
            flight.RepeatingWorld = false;

            var navObject = new GameObject("WaypointNav_Probe");
            navObject.transform.SetParent(entity.transform, false);
            var navigation = navObject.AddUdonSharpComponent<DFUNC_WaypointNav>();
            navigation.SAVControl = flight;
            navigation.EntityControl = entity;
            navigation.CruiseControl = entity.GetComponentInChildren<DFUNC_Cruise>(true);
            navigation.BrakeControl = entity.GetComponentInChildren<DFUNC_Brake>(true);
            navigation.GearControl = entity.GetComponentInChildren<DFUNC_Gear>(true);
            navigation.LogStatus = false;

            var auxObject = new GameObject("WaypointLinkedFunction");
            auxObject.transform.SetParent(entity.transform, false);
            var aux = auxObject.AddUdonSharpComponent<DFUNC_ToggleBool>();
            aux.EntityControl = entity;
            aux.Dial_Funcon = new GameObject[0];
            aux.ToggleObjects = new GameObject[0];
            aux.ToggleObjects_Off = new GameObject[0];
            aux.ToggleEmission = new ParticleSystem[0];

            var wpList = new WaypointSettings[5];
            for (int i = 0; i < 5; i++)
            {
                var marker = new GameObject("WaypointProbeTarget_" + i);
                marker.transform.position = entity.transform.position + new Vector3(0, 1000, 2000 * (i + 1));
                var ws = marker.AddUdonSharpComponent<WaypointSettings>();
                ws.Speed = 160f;
                if (i == 0)
                {
                    ws.FunctionTargets = new UdonSharpBehaviour[] { aux };
                    ws.FunctionStates = new[] { true };
                }
                wpList[i] = ws;
                UdonSharpEditorUtility.CopyProxyToUdon(ws);
                EditorUtility.SetDirty(ws);
            }
            navigation.Waypoints = wpList;

            var extensions = entity.ExtensionUdonBehaviours ?? new UdonSharpBehaviour[0];
            Array.Resize(ref extensions, extensions.Length + 1);
            extensions[extensions.Length - 1] = navigation;
            entity.ExtensionUdonBehaviours = extensions;

            foreach (var proxy in new UdonSharpBehaviour[] { flight, navigation, entity, aux })
            {
                UdonSharpEditorUtility.CopyProxyToUdon(proxy);
                EditorUtility.SetDirty(proxy);
            }

            Directory.CreateDirectory("Assets/SaccFlightAI/Tests");
            EditorSceneManager.SaveScene(scene, Scene);
            AssetDatabase.SaveAssets();
            Debug.Log("WAYPOINT_TEST_SCENE_READY");
        }

        public static void Run()
        {
            WaypointValidation.Prepare();
            WaypointValidation.Run();
            if (UdonSharpProgramAsset.AnyUdonSharpScriptHasError()) throw new InvalidOperationException("Udon compile errors");
            EditorSceneManager.OpenScene(Scene);
            ClientSimSettings.Instance.enableClientSim = true;
            ClientSimSettings.Instance.spawnPlayer = true;
            SessionState.SetBool(Key, true);
            EditorApplication.isPlaying = true;
        }

        public static void BuildAndRun() { Build(); Run(); }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredEditMode) return;
            bool aborted = SessionState.GetBool(Key, false);
            if (aborted)
            {
                SessionState.SetBool(Key, false);
                Time.timeScale = 1f;
            }

            bool doExport = !aborted && SessionState.GetBool(ExportAfterKey, false);
            string prevScene = SessionState.GetString(PrevSceneKey, "");
            SessionState.SetBool(ExportAfterKey, false);
            SessionState.SetString(PrevSceneKey, "");

            if (!string.IsNullOrEmpty(prevScene) && File.Exists(Path.GetFullPath(prevScene)))
            {
                EditorSceneManager.OpenScene(prevScene);
            }
            if (doExport)
            {
                try { WaypointExport.Run(); }
                catch (Exception ex) { Debug.LogError("[WaypointFlightProbe] Export failed: " + ex); }
            }
        }

        private static void Tick()
        {
            if (!SessionState.GetBool(Key, false)) return;
            if (deadline == 0) deadline = EditorApplication.timeSinceStartup + 900;
            if (EditorApplication.timeSinceStartup > deadline) { Finish("Timeout"); return; }
            if (!EditorApplication.isPlaying || Networking.LocalPlayer == null || Time.time < 6) return;

            try
            {
                if (nav == null)
                {
                    var navigation = UnityEngine.Object.FindObjectOfType<DFUNC_WaypointNav>();
                    nav = UdonSharpEditorUtility.GetBackingUdonBehaviour(navigation);
                    air = UdonSharpEditorUtility.GetBackingUdonBehaviour(navigation.SAVControl);
                    for (int i = 0; i < 5; i++)
                    {
                        var go = GameObject.Find("WaypointProbeTarget_" + i);
                        pts[i] = UdonSharpEditorUtility.GetBackingUdonBehaviour(go.GetComponent<WaypointSettings>());
                        ptTrans[i] = go.transform;
                    }
                    linked = UdonSharpEditorUtility.GetBackingUdonBehaviour(GameObject.Find("WaypointLinkedFunction").GetComponent<DFUNC_ToggleBool>());
                    body = navigation.EntityControl.GetComponent<Rigidbody>();
                    var seat = navigation.EntityControl.GetComponentInChildren<VRCStation>(true);
                    if (seat != null) seat.UseStation(Networking.LocalPlayer);

                    Time.timeScale = 4;
                    air.SendCustomEvent("SFEXT_O_PilotEnter");
                    air.SendCustomEvent("SetEngineOn");
                    air.SendCustomEvent("SFEXT_O_TakeOwnership");
                    air.SetProgramVariable("Asleep", false);
                    air.SetProgramVariable("Wind", Vector3.zero);
                    air.SetProgramVariable("WindGustStrength", 0f);
                    var gear = navigation.EntityControl.GetComponentInChildren<DFUNC_Gear>(true);
                    if (gear != null) UdonSharpEditorUtility.GetBackingUdonBehaviour(gear).SendCustomEvent("SetGearUp");

                    ResetFlight(new Vector3(0, 1000, 0), Quaternion.Euler(-2, 0, 0), 160f);
                    SetSingleRoute(new Vector3(0, 1000, 20000), 160f, false);
                    phase = -1;
                    subphase = 0;
                    start = Time.time;
                    nextSample = 0f;
                    errors = 0;
                    report = new StringBuilder();
                    report.AppendLine("Actual Sacc physics + compiled Udon WaypointNav v0.4.0. Editor/ClientSim only.");
                    return;
                }

                if (phase == -1)
                {
                    if (Time.time - start < 1f) return;
                    nav.SendCustomEvent("SetNavOn");
                    Check((bool)nav.GetProgramVariable("DBG_Active"), "navigation engages");
                    Check((bool)linked.GetProgramVariable("AnimOn"), "per-point function enabled on target acquisition");
                    ControlMatrix();

                    // 开始 Phase 0：近距 5 点三维复杂折线连续切点 (800-1800m)
                    SetupPhase0();
                    return;
                }

                // 过程采样与极值追踪
                bool activeNow = (bool)nav.GetProgramVariable("DBG_Active");
                int idxNow = (int)nav.GetProgramVariable("DBG_Index");
                if (idxNow > maxIdxReached) maxIdxReached = idxNow;
                if (body.position.y < minAltSeen) minAltSeen = body.position.y;
                float bankMag = Mathf.Abs(Vector3.SignedAngle(Vector3.ProjectOnPlane(Vector3.up, body.transform.forward).normalized, body.transform.up, body.transform.forward));
                if (bankMag > maxBankSeen) maxBankSeen = bankMag;
                float vg = (float)air.GetProgramVariable("VertGs");
                if (Time.time - start > 3f && vg > peakVertGSeen) peakVertGSeen = vg;
                if ((bool)nav.GetProgramVariable("DBG_Reattacking")) sawReattack = true;
                if (phase == 4 && maxIdxReached >= 1 && idxNow == 0) sawLoopWrap = true;

                if (Time.time >= nextSample)
                {
                    nextSample = Time.time + 5f;
                    var command = (Vector3)air.GetProgramVariable("JoystickOverride");
                    Check(Finite(command.x) && Finite(command.y) && Finite(command.z), "finite commands phase " + phase + "." + subphase);
                    report.AppendLine("phase=" + phase + "." + subphase + " t=" + (Time.time - start).ToString("F1")
                        + " idx=" + idxNow + " pos=" + body.position + " spd=" + body.velocity.magnitude.ToString("F1")
                        + " G=" + vg.ToString("F2") + " AoA=" + ((float)nav.GetProgramVariable("DBG_AoA")).ToString("F1")
                        + " reatk=" + nav.GetProgramVariable("DBG_Reattacking") + " input=" + command);
                    File.WriteAllText(Path.GetFullPath("waypoint-flight-progress.txt"), report.ToString());
                }

                float elapsed = Time.time - start;
                float course = Mathf.Atan2(body.velocity.x, body.velocity.z) * Mathf.Rad2Deg;

                if (phase == 0)
                {
                    // 等待飞完 5 个复杂三维航点，最多 100s 模拟时间
                    if (activeNow && elapsed < 100f) return;
                    Check(maxIdxReached >= 4, "traversed all 5 short-leg 3D waypoints (maxIdx=" + maxIdxReached + ")");
                    Check(!activeNow, "released channels after final waypoint");
                    Check((float)air.GetProgramVariable("Health") > 0f, "survived short-leg 3D route");
                    SetupPhase1a();
                }
                else if (phase == 1 && subphase == 0)
                {
                    if (elapsed < 40f) return;
                    Check(Mathf.Abs(Mathf.DeltaAngle(course, 180f)) < 25f, "180deg high reversal course");
                    Check(Mathf.Abs(body.position.y - ptTrans[0].position.y) < 120f, "180deg high reversal descent");
                    SetupPhase1b();
                }
                else if (phase == 1 && subphase == 1)
                {
                    if (elapsed < 22f) return;
                    float rollDeg = Mathf.Abs(Vector3.SignedAngle(Vector3.ProjectOnPlane(Vector3.up, body.transform.forward).normalized, body.transform.up, body.transform.forward));
                    Check(minAltSeen > 60f, "low-altitude anti-CFIT protection (minAlt=" + minAltSeen.ToString("F1") + ")");
                    Check(rollDeg < 20f && Mathf.Abs(Mathf.DeltaAngle(course, 90f)) < 20f, "low-altitude inverted recovery & course");
                    SetupPhase2();
                }
                else if (phase == 2)
                {
                    if (activeNow && elapsed < 65f) return;
                    Check(sawReattack, "deadzone FlyOver triggered anti-orbit reattack");
                    Check(!activeNow, "anti-orbit reattack captured FlyOver target");
                    SetupPhase3a();
                }
                else if (phase == 3 && subphase == 0)
                {
                    if (elapsed < 28f) return;
                    Check(maxBankSeen < 72f, "SmoothTransport limits bank (max=" + maxBankSeen.ToString("F1") + ")");
                    Check(Mathf.Abs(Mathf.DeltaAngle(course, 90f)) < 25f, "SmoothTransport turns onto course");
                    SetupPhase3b();
                }
                else if (phase == 3 && subphase == 1)
                {
                    if (elapsed < 22f) return;
                    Check(peakVertGSeen <= 2.9f, "SpecifyMaxG 2G caps sustained G (peak=" + peakVertGSeen.ToString("F2") + ")");
                    SetupPhase3c();
                }
                else if (phase == 3 && subphase == 2)
                {
                    if (elapsed < 22f) return;
                    Check(Mathf.Abs((float)nav.GetProgramVariable("DBG_AoA") - 5f) < 1.5f, "specified positive +5 AoA capture");
                    SetupPhase3d();
                }
                else if (phase == 3 && subphase == 3)
                {
                    if (elapsed < 22f) return;
                    Check(Mathf.Abs((float)nav.GetProgramVariable("DBG_AoA") + 2f) < 1.5f, "specified negative -2 AoA capture");
                    SetupPhase3e();
                }
                else if (phase == 3 && subphase == 4)
                {
                    if (elapsed < 45f) return;
                    Check(Mathf.Abs(course) < 6f && Mathf.Abs(body.position.x) < 160f, "20 m/s crosswind leg tracking");
                    Check(Mathf.Abs((float)air.GetProgramVariable("AirSpeed") - 160f) < 15f, "crosswind airspeed control");
                    Check(Mathf.Abs(body.position.y - 1000f) < 60f, "crosswind altitude");
                    SetupPhase4();
                }
                else if (phase == 4 && subphase == 0)
                {
                    if (elapsed < 38f && !sawLoopWrap) return;
                    Check(sawLoopWrap, "Unmanned NPC LoopRoute wraps back to WP0");
                    nav.SendCustomEvent("SFEXT_O_JoystickGrabbed");
                    Check((bool)nav.GetProgramVariable("DBG_Active"), "Unmanned NPC ignores player joystick grab");
                    nav.SendCustomEvent("SFEXT_G_ReAppear");
                    Check(!(bool)nav.GetProgramVariable("DBG_Active"), "ReAppear resets nav before delayed relaunch");
                    subphase = 1;
                    start = Time.time;
                }
                else if (phase == 4 && subphase == 1)
                {
                    if (elapsed < 1.5f) return;
                    Check((bool)nav.GetProgramVariable("DBG_Active"), "Unmanned NPC auto-relaunches after respawn");
                    nav.SetProgramVariable("UnmannedNPCMode", false);
                    nav.SetProgramVariable("LoopRoute", false);
                    nav.SendCustomEvent("SetNavOff");
                    Check(!(bool)nav.GetProgramVariable("DBG_Active") &&
                        (int)air.GetProgramVariable("JoystickOverridden") == 0 &&
                        (int)air.GetProgramVariable("ThrottleOverridden") == 0 &&
                        (int)air.GetProgramVariable("KeepAwake") == 0 &&
                        (int)air.GetProgramVariable("DisableJoystickControl") == 0,
                        "clean release of all leases");
                    Check((float)air.GetProgramVariable("Health") > 0f, "aircraft survives full 3D flight suite");
                    Finish(null);
                }
            }
            catch (Exception error)
            {
                Finish(error.ToString());
            }
        }

        private static void SetupPhase0()
        {
            nav.SendCustomEvent("SetNavOff");
            nav.SetProgramVariable("FlightStyle", 0);
            nav.SetProgramVariable("UnmannedNPCMode", false);
            nav.SetProgramVariable("LoopRoute", false);
            ResetFlight(new Vector3(0, 1000, 0), Quaternion.Euler(-2, 0, 0), 160f);

            Vector3[] wpPos =
            {
                new Vector3(0, 1000, 1400),
                new Vector3(1100, 1350, 2500),
                new Vector3(2100, 1050, 1300),
                new Vector3(900, 1420, 300),
                new Vector3(-400, 1150, 1100)
            };
            for (int i = 0; i < 5; i++)
            {
                ptTrans[i].position = wpPos[i];
                pts[i].SetProgramVariable("Speed", 160f);
                pts[i].SetProgramVariable("SpecifyMaxG", false);
                pts[i].SetProgramVariable("SpecifyAoA", false);
                pts[i].SetProgramVariable("FlyOver", i == 4);
                pts[i].SetProgramVariable("CustomArriveRadius", 0f);
                pts[i].SetProgramVariable("CustomAltTolerance", 0f);
            }
            SetActiveWaypoints(5);

            maxIdxReached = 0;
            minAltSeen = 99999f;
            nav.SendCustomEvent("SetNavOn");
            phase = 0; subphase = 0; start = Time.time; nextSample = 0f;
        }

        private static void SetupPhase1a()
        {
            nav.SendCustomEvent("SetNavOff");
            ResetFlight(new Vector3(0, 1500, 0), Quaternion.identity, 165f);
            SetSingleRoute(new Vector3(0, 1100, -5200), 165f, true);
            nav.SendCustomEvent("SetNavOn");
            phase = 1; subphase = 0; start = Time.time; nextSample = 0f;
        }

        private static void SetupPhase1b()
        {
            nav.SendCustomEvent("SetNavOff");
            ResetFlight(new Vector3(-12000, 220, 12000), Quaternion.Euler(0, 90, 180), 160f);
            SetSingleRoute(new Vector3(-4000, 250, 12000), 160f, false);
            minAltSeen = 99999f;
            nav.SendCustomEvent("SetNavOn");
            phase = 1; subphase = 1; start = Time.time; nextSample = 0f;
        }

        private static void SetupPhase2()
        {
            nav.SendCustomEvent("SetNavOff");
            ResetFlight(new Vector3(0, 1000, 0), Quaternion.identity, 160f);
            SetSingleRoute(new Vector3(-300, 1180, -80), 160f, true);
            sawReattack = false;
            nav.SendCustomEvent("SetNavOn");
            phase = 2; subphase = 0; start = Time.time; nextSample = 0f;
        }

        private static void SetupPhase3a()
        {
            nav.SendCustomEvent("SetNavOff");
            nav.SetProgramVariable("FlightStyle", 1);
            nav.SetProgramVariable("MaxBank", 55f);
            ResetFlight(new Vector3(0, 1000, 0), Quaternion.identity, 160f);
            SetSingleRoute(new Vector3(8000, 1200, 0), 160f, false);
            maxBankSeen = 0f;
            nav.SendCustomEvent("SetNavOn");
            phase = 3; subphase = 0; start = Time.time; nextSample = 0f;
        }

        private static void SetupPhase3b()
        {
            nav.SendCustomEvent("SetNavOff");
            nav.SetProgramVariable("FlightStyle", 0);
            nav.SetProgramVariable("MaxBank", 75f);
            ResetFlight(new Vector3(0, 1000, 0), Quaternion.identity, 160f);
            SetSingleRoute(new Vector3(8000, 1000, 0), 160f, false);
            pts[0].SetProgramVariable("SpecifyMaxG", true);
            pts[0].SetProgramVariable("MaxG", 2f);
            peakVertGSeen = 0f;
            nav.SendCustomEvent("SetNavOn");
            phase = 3; subphase = 1; start = Time.time; nextSample = 0f;
        }

        private static void SetupPhase3c()
        {
            nav.SendCustomEvent("SetNavOff");
            ResetFlight(new Vector3(0, 1000, 0), Quaternion.identity, 160f);
            SetSingleRoute(new Vector3(0, 1000, 20000), 160f, false);
            pts[0].SetProgramVariable("SpecifyMaxG", false);
            pts[0].SetProgramVariable("SpecifyAoA", true);
            pts[0].SetProgramVariable("AoA", 5f);
            nav.SendCustomEvent("SetNavOn");
            phase = 3; subphase = 2; start = Time.time; nextSample = 0f;
        }

        private static void SetupPhase3d()
        {
            nav.SendCustomEvent("SetNavOff");
            ResetFlight(new Vector3(0, 10000, 0), Quaternion.identity, 160f);
            SetSingleRoute(new Vector3(0, 10000, 20000), 160f, false);
            pts[0].SetProgramVariable("SpecifyAoA", true);
            pts[0].SetProgramVariable("AoA", -2f);
            nav.SendCustomEvent("SetNavOn");
            phase = 3; subphase = 3; start = Time.time; nextSample = 0f;
        }

        private static void SetupPhase3e()
        {
            nav.SendCustomEvent("SetNavOff");
            ResetFlight(new Vector3(0, 1000, 0), Quaternion.Euler(-2, 0, 0), 160f);
            air.SetProgramVariable("Wind", new Vector3(20, 0, 0));
            SetSingleRoute(new Vector3(0, 1000, 20000), 160f, false);
            nav.SendCustomEvent("SetNavOn");
            phase = 3; subphase = 4; start = Time.time; nextSample = 0f;
        }

        private static void SetupPhase4()
        {
            nav.SendCustomEvent("SetNavOff");
            air.SetProgramVariable("Wind", Vector3.zero);
            air.SendCustomEvent("SFEXT_O_PilotExit");
            ResetFlight(new Vector3(0, 50, 0), Quaternion.identity, 0f);
            air.SetProgramVariable("Piloting", false);

            ptTrans[0].position = new Vector3(0, 800, 1500);
            ptTrans[1].position = new Vector3(1200, 800, 1500);
            for (int i = 0; i < 2; i++)
            {
                pts[i].SetProgramVariable("Speed", 160f);
                pts[i].SetProgramVariable("SpecifyMaxG", false);
                pts[i].SetProgramVariable("SpecifyAoA", false);
                pts[i].SetProgramVariable("FlyOver", false);
            }
            SetActiveWaypoints(2);
            nav.SetProgramVariable("UnmannedNPCMode", true);
            nav.SetProgramVariable("LoopRoute", true);
            nav.SetProgramVariable("AutoRestartOnRespawn", true);
            nav.SetProgramVariable("LaunchSpeed", 170f);
            maxIdxReached = 0;
            sawLoopWrap = false;

            nav.SendCustomEvent("LaunchUnmanned");
            Check((bool)nav.GetProgramVariable("DBG_Active"), "Unmanned NPC catapult launches without pilot");
            Check((int)air.GetProgramVariable("KeepAwake") > 0 &&
                (int)air.GetProgramVariable("DisableJoystickControl") > 0, "Unmanned NPC acquires KeepAwake and StickLock");

            phase = 4; subphase = 0; start = Time.time; nextSample = 0f;
        }

        private static void SetActiveWaypoints(int count)
        {
            var existing = nav.GetProgramVariable("Waypoints") as Array;
            Type elemType = existing != null ? existing.GetType().GetElementType() : typeof(Component);
            Array arr = Array.CreateInstance(elemType, count);
            for (int i = 0; i < count; i++) arr.SetValue(pts[i], i);
            nav.SetProgramVariable("Waypoints", arr);
        }

        private static void SetSingleRoute(Vector3 pos, float speed, bool flyOver)
        {
            SetActiveWaypoints(1);
            ptTrans[0].position = pos;
            pts[0].SetProgramVariable("Speed", speed);
            pts[0].SetProgramVariable("SpecifyMaxG", false);
            pts[0].SetProgramVariable("SpecifyAoA", false);
            pts[0].SetProgramVariable("FlyOver", flyOver);
            pts[0].SetProgramVariable("CustomArriveRadius", 0f);
            pts[0].SetProgramVariable("CustomAltTolerance", 0f);
        }

        private static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }

        private static void ControlMatrix()
        {
            report.AppendLine("Compiled Udon snapshot matrix; injected state, not flight proof.");
            int count = 0;
            foreach (float heading in new float[] { -179, -90, 0, 90, 179 })
                foreach (float pitch in new float[] { -89, -45, 0, 45, 89 })
                    foreach (float bank in new float[] { -179, -90, -60, 0, 60, 90, 179 })
                    {
                        body.transform.SetPositionAndRotation(new Vector3(0, 1000, 0), Quaternion.Euler(pitch, heading, bank));
                        body.rotation = body.transform.rotation;
                        body.velocity = body.transform.forward * 150f;
                        body.angularVelocity = Vector3.zero;
                        air.SetProgramVariable("AirSpeed", 150f);
                        air.SetProgramVariable("AirVel", body.velocity);
                        air.SetProgramVariable("AngleOfAttackPitch", 0f);
                        air.SetProgramVariable("VertGs", 1f);
                        nav.SetProgramVariable("_previousPosition", body.position);
                        nav.SendCustomEvent("_fixedUpdate");
                        Vector3 input = (Vector3)air.GetProgramVariable("JoystickOverride");
                        if (!Finite(input.x) || !Finite(input.y) || !Finite(input.z) ||
                            Mathf.Abs(input.x) > 1f || Mathf.Abs(input.y) > 0.501f || Mathf.Abs(input.z) > 1f)
                        {
                            throw new InvalidOperationException("Nonfinite/out-of-range snapshot at " + heading + "/" + pitch + "/" + bank);
                        }
                        count++;
                    }
            Check(count == 175, "175 arbitrary attitude Udon snapshots finite and bounded");

            // 滚转阻尼符号实测：右滚时 angularVelocity.z < 0，阻尼必须给出正舵量对抗右滚
            body.transform.SetPositionAndRotation(new Vector3(0, 1000, 0), Quaternion.identity);
            body.rotation = Quaternion.identity;
            body.velocity = Vector3.forward * 150f;
            body.angularVelocity = new Vector3(0f, 0f, -3f);
            air.SetProgramVariable("AirSpeed", 150f);
            air.SetProgramVariable("AirVel", body.velocity);
            air.SetProgramVariable("VertGs", 1f);
            ptTrans[0].position = new Vector3(0, 1000, 20000);
            nav.SendCustomEvent("_fixedUpdate");
            Check(((Vector3)air.GetProgramVariable("JoystickOverride")).z > 0.05f, "roll damping opposes right roll (_p < 0 => +z)");
            body.angularVelocity = Vector3.zero;

            // SpecifyMaxG 与 SpecifyAoA 验证
            ptTrans[0].position = new Vector3(0, 1500, 5000);
            air.SetProgramVariable("VertGs", 3f);
            pts[0].SetProgramVariable("SpecifyMaxG", true);
            pts[0].SetProgramVariable("MaxG", 2f);
            nav.SendCustomEvent("_fixedUpdate");
            Check(((Vector3)air.GetProgramVariable("JoystickOverride")).x >= -0.001f, "specified G blocks further positive-G pull");

            pts[0].SetProgramVariable("SpecifyMaxG", false);
            pts[0].SetProgramVariable("SpecifyAoA", true);
            pts[0].SetProgramVariable("AoA", -2f);
            air.SetProgramVariable("AngleOfAttackPitch", 5f);
            air.SetProgramVariable("VertGs", 1f);
            nav.SendCustomEvent("_fixedUpdate");
            nav.SetProgramVariable("_aoaTarget", -2f);
            nav.SendCustomEvent("_fixedUpdate");
            Check(((Vector3)air.GetProgramVariable("JoystickOverride")).x > 0f, "negative AoA target commands push from positive AoA");

            air.SetProgramVariable("ZeroLiftAoA", -3f);
            air.SetProgramVariable("AngleOfAttackPitch", 8f);
            nav.SendCustomEvent("_fixedUpdate");
            Check(Mathf.Abs((float)nav.GetProgramVariable("DBG_AoA") - 5f) < 0.001f, "geometric AoA restores nonzero zero-lift offset");
            air.SetProgramVariable("ZeroLiftAoA", 0f);
            pts[0].SetProgramVariable("SpecifyAoA", false);

            nav.SendCustomEvent("SetNavOff");
            Check((int)air.GetProgramVariable("JoystickOverridden") == 0 && (int)air.GetProgramVariable("ThrottleOverridden") == 0, "release after matrix");

            // 竞争控制权测试
            nav.SendCustomEvent("SetNavOn");
            air.SetProgramVariable("JoystickOverridden", 2);
            air.SetProgramVariable("ThrottleOverridden", 2);
            Vector3 other = new Vector3(.2f, .1f, .3f);
            air.SetProgramVariable("JoystickOverride", other);
            nav.SendCustomEvent("_fixedUpdate");
            Check(!(bool)nav.GetProgramVariable("DBG_Active") &&
                (int)air.GetProgramVariable("JoystickOverridden") == 1 &&
                (int)air.GetProgramVariable("ThrottleOverridden") == 1 &&
                ((Vector3)air.GetProgramVariable("JoystickOverride")) == other,
                "competing controller preserves other lease and command");
            air.SetProgramVariable("JoystickOverridden", 0);
            air.SetProgramVariable("ThrottleOverridden", 0);

            foreach (string action in new[] { "SFEXT_O_PilotExit", "SFEXT_O_LoseOwnership", "SFEXT_G_RespawnButton", "_onDisable" })
            {
                nav.SendCustomEvent("SetNavOn");
                nav.SendCustomEvent(action);
                Check(!(bool)nav.GetProgramVariable("DBG_Active") &&
                    (int)air.GetProgramVariable("JoystickOverridden") == 0 &&
                    (int)air.GetProgramVariable("ThrottleOverridden") == 0,
                    "release on " + action);
            }
        }

        private static void ResetFlight(Vector3 position, Quaternion rotation, float speed)
        {
            body.isKinematic = false;
            body.constraints = RigidbodyConstraints.None;
            body.useGravity = true;
            body.transform.SetPositionAndRotation(position, rotation);
            body.position = position;
            body.rotation = rotation;
            body.velocity = rotation * Vector3.forward * speed;
            body.angularVelocity = Vector3.zero;
            air.SetProgramVariable("CurrentVel", body.velocity);
            air.SetProgramVariable("LastFrameVel", body.velocity);
            air.SetProgramVariable("IsOwner", true);
            air.SetProgramVariable("Piloting", true);
            air.SetProgramVariable("Taxiing", false);
            air.SetProgramVariable("AirSpeed", speed);
            air.SetProgramVariable("AirVel", body.velocity);
            if (nav != null) { nav.SetProgramVariable("_exploded", false); }
        }

        private static void Check(bool condition, string label)
        {
            report.AppendLine((condition ? "PASS " : "FAIL ") + label);
            if (!condition) errors++;
        }

        private static void Finish(string error)
        {
            if (error != null) { report.AppendLine(error); errors++; }
            report.AppendLine("Errors=" + errors);
            File.WriteAllText(Path.GetFullPath("waypoint-flight-checks.txt"), report.ToString());
            SessionState.SetBool(Key, false);
            if (nav != null)
            {
                nav.SetProgramVariable("UnmannedNPCMode", false);
                nav.SetProgramVariable("LoopRoute", false);
                nav.SendCustomEvent("SetNavOff");
            }
            Time.timeScale = 1f;
            Debug.Log("WAYPOINT_FLIGHT_ERRORS=" + errors);
            EditorApplication.isPlaying = false;
            if (Application.isBatchMode)
            {
                EditorApplication.delayCall += () => EditorApplication.Exit(errors == 0 ? 0 : 1);
            }
        }
    }
}
