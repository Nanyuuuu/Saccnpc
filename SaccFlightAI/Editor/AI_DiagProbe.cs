#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using UdonSharp;
using VRC.Udon;
using SaccFlightAndVehicles;

namespace SaccFlightAI.Diagnostics
{
    /// <summary>
    /// 只读诊断探针 —— 专查「地面效应在 400 米高空被误触发」。
    ///
    /// 现另含**驾驶杆输出监控**（`STICK` 段）：每帧记录俯仰（竖直）与滚转（水平）
    /// 两个轴向的舵量，来源链路分层列出 ——
    ///   raw  = `RotationInputs`   （进入气动前那一刻的**生效**舵量；SAV L1380）
    ///   cmd  = `JoystickOverride` （外部脚本/AI 写入的**指令**）
    /// 两者只有 `joStk=1`（`JoystickOverridden` 计数 &gt; 0）时才相同；
    /// 不等即「有人拿走了操纵通道」，相等即「无人在管、读数为遥控/玩家的真实输入」。
    /// 归一后：俯仰 &gt; 0 = 低头、滚转 &lt; 0 = 右滚（均为实测约定，见 DFUNC_WaypointNav 文件头）。
    ///
    /// 为什么是纯静态的编辑器钩子，而不是挂 MonoBehaviour：
    /// 实测挂组件的路子踩了两个坑 —— ① 放在 Editor 程序集里的 MonoBehaviour 在
    /// Play 模式下收不到 Awake / FixedUpdate，物体建出来了但组件是空的；
    /// ② 挪进运行时程序集又会被过期的编译清单缠住。纯静态编辑器钩子两个坑都没有。
    ///
    /// 本探针**不写任何载具状态**。唯一一次反射调用 GroundEffect() 发生在每次采样
    /// 的最后，只为读回它算出的 VelLift / VelLiftMax；SaccAirVehicle 自己下一个
    /// FixedUpdate 会覆盖回去，污染窗口远小于一帧。
    ///
    /// 进 Play 自动开始，退 Play 自动收尾。数据落在 &lt;项目&gt;/Logs/AI_DiagProbe.log。
    /// 清理：删本文件即可。
    /// </summary>
    [InitializeOnLoad]
    public static class AI_DiagProbe
    {
        private const int GroundEffectLayers = 2065; // Default, Water and Environment
        private const float SampleInterval = 0.05f;
        private const string Prefix = "[AIPROBE]";

        private static Rigidbody _rb;
        private static MonoBehaviour _sav;
        private static UdonBehaviour _savUdon;      // ★ SAV 的 Udon 运行时（真正的数据源）
        private static UdonBehaviour _entityUdon;   // ★ SaccEntity 的 Udon 运行时
        private static Transform _geEmpty;
        private static float _maxDist = 7f;
        private static float _nextSample;
        private static int _samples;
        private static int _sentinelHits;
        private static int _geEngaged;
        private static int _deadReads;              // Udon 变量疑似全默认值的样本数
        private static StreamWriter _w;
        private static string _path;
        private static bool _resolved;
        private static string[] _badVars;            // Udon 里不存在的变量名（跳过，避免刷错误）
        private static Vector3 _lastVel;
        private static bool _hasLastVel;

        static AI_DiagProbe()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            Debug.Log(Prefix + " state -> " + state);
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                _samples = 0; _sentinelHits = 0; _geEngaged = 0; _nextSample = 0f;
                _resolved = false; _sav = null; _rb = null; _geEmpty = null;
                _savUdon = null; _entityUdon = null; _deadReads = 0; _badVars = null;
                _hasLastVel = false;
                CloseWriter();
            }
            else if (state == PlayModeStateChange.EnteredEditMode)
            {
                Finish();
            }
        }

        private static void Tick()
        {
            if (!Application.isPlaying) { return; }

            float now = Time.realtimeSinceStartup;
            if (now < _nextSample) { return; }
            _nextSample = now + SampleInterval;
            _samples++;

            if (_w == null) { OpenWriter(); }

            if (!_resolved)
            {
                try
                {
                    Resolve();
                }
                catch (Exception e)
                {
                    Debug.LogError(Prefix + " Resolve threw: " + e);
                    Line("!! Resolve threw: " + e.Message);
                }
                if (!_resolved) { return; }
            }

            try
            {
                Sample();
            }
            catch (Exception e)
            {
                Debug.LogError(Prefix + " sample threw: " + e);
            }
        }

        private static void OpenWriter()
        {
            try
            {
                string root = Directory.GetParent(Application.dataPath).FullName;
                string dir = Path.Combine(root, "Logs");
                Directory.CreateDirectory(dir);
                _path = Path.Combine(dir, "AI_DiagProbe.log");
                if (File.Exists(_path)) { File.Delete(_path); }
                _w = new StreamWriter(_path, true);
                Line("=== AI_DiagProbe start " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===");
                Debug.Log(Prefix + " log file: " + _path);
            }
            catch (Exception e)
            {
                Debug.LogError(Prefix + " cannot open log file: " + e);
            }
        }

        private static void CloseWriter()
        {
            if (_w != null) { _w.Flush(); _w.Close(); _w = null; }
        }

        private static void Finish()
        {
            Line("=== end samples=" + _samples + " hits=" + _sentinelHits + " GEengaged=" + _geEngaged + " ===");
            CloseWriter();
            Debug.Log(Prefix + " finished: samples=" + _samples + " rayHits=" + _sentinelHits + " GEengaged=" + _geEngaged);
        }

        private static void Line(string s)
        {
            if (_w == null) { return; }
            _w.WriteLine(s);
            _w.Flush();
        }

        private static void Resolve()
        {
            // 按**组件类型**找载具，不依赖名字也不依赖 Find 的搜索范围。
            MonoBehaviour sav = null;
            Rigidbody rb = null;
            int scanned = 0;

            var all = Resources.FindObjectsOfTypeAll<MonoBehaviour>();
            for (int i = 0; i < all.Length; i++)
            {
                var mb = all[i];
                if (mb == null) { continue; }
                if (mb.GetType().Name != "SaccAirVehicle") { continue; }
                if (mb.gameObject == null || !mb.gameObject.scene.IsValid()) { continue; }

                // 只认真正在飞的那一个：其 Rigidbody（向上找）必须是已解冻的
                var candRb = mb.GetComponent<Rigidbody>();
                if (candRb == null) { candRb = mb.GetComponentInParent<Rigidbody>(); }
                string tag = "  candidate SaccAirVehicle on '" + mb.gameObject.name + "'"
                    + " active=" + mb.gameObject.activeInHierarchy
                    + " rb=" + (candRb != null ? candRb.gameObject.name : "NULL")
                    + " rbPos=" + (candRb != null ? V3(candRb.position) : "-")
                    + " constraints=" + (candRb != null ? candRb.constraints.ToString() : "-")
                    + " mass=" + (candRb != null ? candRb.mass.ToString("0") : "-")
                    + " Lift=" + Str(Fld(mb, "Lift"))
                    + " MaxLift=" + Str(Fld(mb, "MaxLift"))
                    + " Pitching=" + (Fld(mb, "PitchMoment") != null ? "yes" : "no");
                Line(tag);

                if (candRb == null) { continue; }
                if (candRb.constraints != RigidbodyConstraints.None) { continue; } // 还锁着 = 不是在飞的那架
                scanned++;
                if (sav == null) { sav = mb; rb = candRb; }
            }

            if (sav == null)
            {
                if ((_samples % 8) == 1) { Line("resolve: no FLYING SaccAirVehicle yet (samples=" + _samples + ")"); }
                return;
            }

            // ★ 关键：C# 代理组件上的字段**不是运行时的值**。
            // 曾经读 `Fld(_sav,"AirSpeed")` 得到 0.0，而同一行 rb.velocity 明明是 182.5 ——
            // 代理字段只在编辑期 CopyUdonToProxy 时写过一次，之后就不再更新。
            // 项目里既有的探针（AI_NavTestProbe / WaypointFlightProbe）都用 UdonBehaviour
            // + GetProgramVariable 读运行时，这里同样照做。读不到才退回代理字段。
            UdonBehaviour savUd = UdonOf(sav.gameObject);
            UdonBehaviour entUd = null;
            var entity = sav.GetComponentInParent<SaccEntity>();
            if (entity != null) { entUd = UdonOf(entity.gameObject); }

            _sav = sav;
            _rb = rb;
            _savUdon = savUd;
            _entityUdon = entUd;

            // 地面效应那两个 Transform 只在**画出来的世界**里存在。
            // 场景真的跑起来时 Sacc 会在运行时把它们设成 null（实测 CenterOfThrust/Lift/Drag
            // 全是 NULL），只在编辑期的 prefab 上才看得到坐标 —— 两种都记一份，免得误判。
            if (savUd != null)
            {
                _geEmpty = savUd.GetProgramVariable("GroundEffectEmpty") as Transform;
                if (_geEmpty == null)
                {
                    var geProxy = Fld(sav, "GroundEffectEmpty") as Transform;
                    if (geProxy != null)
                    {
                        Line("  note: 运行时 GroundEffectEmpty=null；代理上为 '" + geProxy.name + "'" + V3(geProxy.position));
                        _geEmpty = geProxy;
                    }
                }
                object md = savUd.GetProgramVariable("GroundEffectMaxDistance");
                if (md != null) { _maxDist = Convert.ToSingle(md); }
            }
            if (_geEmpty == null) { _geEmpty = Fld(sav, "GroundEffectEmpty") as Transform; }
            if (_maxDist <= 0f) { object md2 = Fld(sav, "GroundEffectMaxDistance"); if (md2 != null) { _maxDist = Convert.ToSingle(md2); } }

            _resolved = true;
            string info = "RESOLVED candidates=" + scanned
                + " obj=" + _sav.gameObject.name
                + " savType=" + _sav.GetType().FullName
                + " savUd=" + (savUd != null ? "yes" : "NULL")
                + " entUd=" + (entUd != null ? "yes" : "NULL")
                + " rb=" + (_rb != null)
                + " geEmpty=" + (_geEmpty != null ? "'" + _geEmpty.name + "'" + V3(_geEmpty.position) : "NULL")
                + " maxDist=" + _maxDist.ToString("0.0")
                + " mask=" + GroundEffectLayers
                + " GELiftMax=" + Str(Num("GroundEffectLiftMax"))
                + " GEStrength=" + Str(Num("GroundEffectStrength"))
                + " mass=" + (_rb != null ? _rb.mass.ToString("0.0") : "-")
                + " useGravity=" + (_rb != null ? _rb.useGravity.ToString() : "-")
                + " constraints=" + (_rb != null ? _rb.constraints.ToString() : "-");
            Line(info);
            Debug.Log(Prefix + " " + info);

            // ★ 数据源自证：Udon 与代理各读一遍，指出谁是真的。
            Line("  source: udon.AirSpeed=" + Str(Num("AirSpeed")) + " proxy.AirSpeed=" + Str(Fld(_sav, "AirSpeed")));
            if (savUd == null)
            {
                Line("  !! savUd=NULL —— 只读得到代理字段，数字不可信。");
                Debug.LogWarning(Prefix + " SAV 的 UdonBehaviour 没找到，数据源仍是代理字段。");
            }

            // 施力点：CenterOfThrust 存在与否会改变力施加的参考系
            Line("  dbg:" + Tf("CenterOfThrust") + Tf("CenterOfLift") + Tf("CenterOfDrag")
                + Tf("CenterOfMass") + Tf("PitchMoment") + Tf("YawMoment")
                + " | rbGo=" + (_rb != null ? _rb.gameObject.name : "-")
                + " rbPos=" + (_rb != null ? V3(_rb.position) : "-"));
        }

        /// <summary>
        /// 找 UdonSharpBehaviour 的 Udon 运行时：优先用 UdonSharp 自己的反向指针，
        /// 找不到则回退到“同一物体上哪一个 UdonBehaviour 的 programSource 指向这个类型”。
        /// </summary>
        private static UdonBehaviour UdonOf(GameObject go)
        {
            if (go == null) { return null; }

            var uds = go.GetComponents<UdonBehaviour>();
            for (int i = 0; i < uds.Length; i++)
            {
                if (uds[i] == null) { continue; }
                object owner = Fld(uds[i], "backingBehaviour");   // UdonSharpBehaviour.backingBehaviour
                if (owner is GameObject og && og == go) { return uds[i]; }
            }

            // 回退：按 programSource 的类型名匹配
            for (int i = 0; i < uds.Length; i++)
            {
                if (uds[i] == null) { continue; }
                var src = UdonSourceName(uds[i]);
                if (src == null) { continue; }
                if (go.GetComponent(src) != null) { return uds[i]; }
            }
            return null;
        }

        /// <summary>程序名：优先 programSource.name，回退 UdonBehaviour.programSourceFile.name。</summary>
        private static string UdonSourceName(UdonBehaviour ud)
        {
            object ps = Fld(ud, "programSource");
            if (ps is UnityEngine.Object o1) { return o1.name; }
            object psf = Fld(ud, "programSourceFile");
            if (psf is UnityEngine.Object o2) { return o2.name; }
            return null;
        }

        private static string Tf(string name)
        {
            var t = Fld(_sav, name) as Transform;
            return " " + name + "=" + (t != null ? V3(t.position) : "NULL");
        }

        private static void Sample()
        {
            Vector3 pos = _rb.position;
            Vector3 vel = _rb.velocity;
            Vector3 up = _rb.transform.up;

            var sb = new StringBuilder(768);
            sb.Append("t=").Append(Time.time.ToString("0.00"));
            sb.Append(" y=").Append(pos.y.ToString("0.0"));
            sb.Append(" x=").Append(pos.x.ToString("0.0"));
            sb.Append(" z=").Append(pos.z.ToString("0.0"));
            sb.Append(" vy=").Append(vel.y.ToString("0.00"));
            sb.Append(" spd=").Append(vel.magnitude.ToString("0.0"));
            sb.Append(" up=").Append(V3(up));
            sb.Append(" fwd=").Append(V3(_rb.transform.forward));
            sb.Append(" hp=").Append(Num("Health").ToString("0"));
            sb.Append(" wreck=").Append(Bool("wrecked") ? "1" : "0");

            // ---- 实测加速度 dV/dt（用固定步长，不用编辑器帧时间） ----
            float dt = Time.fixedDeltaTime;
            Vector3 accel = Vector3.zero;
            if (_hasLastVel) { accel = (vel - _lastVel) / dt; }
            _lastVel = vel; _hasLastVel = true;
            sb.Append(" | OBSacc=").Append(V3(accel));
            sb.Append(" a.y=").Append(accel.y.ToString("0.00"));
            sb.Append(" dt=").Append(dt.ToString("0.0000"));

            // ---- 引擎自己上报的各项（H1/H4/H5 判别） ----
            sb.Append(" Atmos=").Append(Num("Atmosphere").ToString("0.000"));
            sb.Append(" AirSpd=").Append(Num("AirSpeed").ToString("0.0"));
            sb.Append(" AoA=").Append(Num("AngleOfAttack").ToString("0.0"));
            sb.Append(" vGs=").Append(Num("VertGs").ToString("0.0"));
            sb.Append(" EngOut=").Append(Num("EngineOutput").ToString("0.00"));
            sb.Append(" engOn=").Append(Bool("_EngineOn") ? "1" : "0");   // ★ EngineOn 是属性，Udon 里只有 _EngineOn

            // ---- 驾驶杆输出监控（竖直 = 俯仰 / 水平 = 滚转） ----
            // 分层：cmd = 外部脚本写入的指令；raw = 进了气动的生效舵量（SAV L1380）。
            // joStk=1 时 raw 逐字等于 cmd；joStk=0 时 raw 才是"真正在驾机的那双手"。
            Vector3 rot = Vec("RotationInputs");
            Vector3 joy = Vec("JoystickOverride");
            float stkVertRaw = rot.x;                       // 归一：>0 = 低头
            float stkHorzRaw = rot.z;                       // 归一：<0 = 右滚
            float stkVertCmd = joy.x;
            float stkHorzCmd = joy.z;
            bool joyOwned = Num("JoystickOverridden") > 0f;
            bool thrOwned = Num("ThrottleOverridden") > 0f;
            sb.Append(" | STICK vert(raw/cmd)=").Append(stkVertRaw.ToString("0.00")).Append("/").Append(stkVertCmd.ToString("0.00"))
              .Append(" horz(raw/cmd)=").Append(stkHorzRaw.ToString("0.00")).Append("/").Append(stkHorzCmd.ToString("0.00"))
              .Append(" |v|=").Append(Mathf.Abs(stkVertRaw).ToString("0.00"))
              .Append(" |h|=").Append(Mathf.Abs(stkHorzRaw).ToString("0.00"));
            sb.Append(" joyOwn=").Append(joyOwned ? "1" : "0");
            sb.Append(" joyCnt=").Append(Num("JoystickOverridden").ToString("0"));
            // 俯仰真正的物理输入是 pitch = RotationInputs.x * PitchStrength（L1981），
            // 舵量小不代表气动力矩小，所以把这条乘积也摆出来。
            sb.Append(" pitchTorque=").Append((stkVertRaw * Num("PitchStrength")).ToString("0.00"));
            sb.Append(" thr=").Append(Num("ThrottleInput").ToString("0.000"));
            sb.Append(" thrOwn=").Append(thrOwned ? "1" : "0");
            sb.Append(" thrCnt=").Append(Num("ThrottleOverridden").ToString("0"));
            sb.Append(" thrOv=").Append(Num("ThrottleOverride").ToString("0.000"));

            // ---- 力与推力：LiftAcc/ThrustAcc 就是施加到刚体上的加速度 ----
            sb.Append(" | LiftAcc=").Append(V3(Vec("LiftAcc")));
            sb.Append(" ThrustAcc=").Append(V3(Vec("ThrustAcc")));
            sb.Append(" velLift=").Append(Num("VelLift").ToString("0.00000"));

            // ---- 复算 SaccAirVehicle 的升力公式，逐项对账 ----
            // 直译自 L1459-1467 / L1506-1512：
            //   SpeedLiftFactor_pd = AlternateLift ? |downspeed|*Lift
            //                                      : min(AirSpeed*AirSpeed*Lift, PitchDown ? MaxLift*0.8 : MaxLift)
            //   LiftAcc.y = downspeed * ExtraLift * SpeedLiftFactor_pd * AoALiftPitch
            sb.Append(" || MaxLift=").Append(Num("MaxLift").ToString("0.0"));
            sb.Append(" Lift=").Append(Num("Lift").ToString("0.00000"));
            sb.Append(" altLift=").Append(Bool("AlternateLift") ? "1" : "0");
            sb.Append(" pitchDown=").Append(Bool("PitchDown") ? "1" : "0");
            sb.Append(" extraLift=").Append(Num("ExtraLift").ToString("0.00"));
            sb.Append(" aoaLiftPitch=").Append(Num("AoALiftPitch").ToString("0.000"));
            sb.Append(" allGs=").Append(Num("AllGs").ToString("0.0"));

            Vector3 airVel = Vec("AirVel");
            float sideSpd = Vector3.Dot(airVel, _rb.transform.right);
            float downSpd = -Vector3.Dot(airVel, _rb.transform.up);
            float liftCoeff = Num("Lift");
            float maxLift = Num("MaxLift");
            bool pitchDown = Bool("PitchDown");
            float speedLiftFactorPd = Bool("AlternateLift")
                ? Mathf.Abs(downSpd) * liftCoeff
                : Mathf.Min(Num("AirSpeed") * Num("AirSpeed") * liftCoeff, pitchDown ? maxLift * 0.8f : maxLift);
            float liftYComputed = downSpd * Num("ExtraLift") * speedLiftFactorPd * Num("AoALiftPitch");

            sb.Append(" | airVel=").Append(V3(airVel));
            sb.Append(" sideSpd=").Append(sideSpd.ToString("0.0"));
            sb.Append(" downSpd=").Append(downSpd.ToString("0.0"));
            sb.Append(" slfPd=").Append(speedLiftFactorPd.ToString("0.000"));
            sb.Append(" liftYcalc=").Append(liftYComputed.ToString("0.00"));
            sb.Append(" liftYactual=").Append(Vec("LiftAcc").y.ToString("0.00"));
            sb.Append(" MASS=").Append((_rb != null ? _rb.mass.ToString("0") : "-"));
            sb.Append(" grav=").Append(Physics.gravity.y.ToString("0.00"));
            // 引擎施加的竖直加速度 = 旋转到世界系的 LiftAcc.y + 重力
            float engineAY = (_rb.transform.up.y * Vec("LiftAcc").y) + Physics.gravity.y;
            sb.Append(" engA.y=").Append(engineAY.ToString("0.00"));
            sb.Append(" obsA.y=").Append(accel.y.ToString("0.00"));
            sb.Append(" resid=").Append((accel.y - engineAY).ToString("0.00"));

            // ---- 照抄 SaccAirVehicle 的那条射线：同起点、同方向、同遮罩、同距离 ----
            if (_geEmpty != null)
            {
                Vector3 origin = _geEmpty.position;
                Vector3 dir = -up;
                sb.Append(" | o=").Append(V3(origin));
                sb.Append(" d=").Append(V3(dir));

                RaycastHit hit;
                if (Physics.Raycast(origin, dir, out hit, _maxDist, GroundEffectLayers, QueryTriggerInteraction.Collide))
                {
                    _sentinelHits++;
                    sb.Append(" RAY=HIT d=").Append(hit.distance.ToString("0.00"));
                    sb.Append(" obj=").Append(hit.collider.gameObject.name);
                    sb.Append(" layer=").Append(hit.collider.gameObject.layer);
                    sb.Append(" trig=").Append(hit.collider.isTrigger ? "1" : "0");
                    sb.Append(" pt=").Append(V3(hit.point));
                    sb.Append(" parent=").Append(hit.collider.transform.parent == null ? "<none>" : hit.collider.transform.parent.name);
                }
                else
                {
                    sb.Append(" RAY=MISS");
                }
            }
            else
            {
                sb.Append(" | GroundEffectEmpty=NULL");
            }

            // ---- VelLift / VelLiftMax：直接问 GroundEffect() 要答案 ----
            object vlBefore = Fld(_sav, "VelLift");
            object vlmBefore = Fld(_sav, "VelLiftMax");
            sb.Append(" | VelLift=").Append(Str(vlBefore));
            sb.Append(" VelLiftMax=").Append(Str(vlmBefore));

            float geRet = CallGroundEffect();
            object vlAfter = Fld(_sav, "VelLift");
            object vlmAfter = Fld(_sav, "VelLiftMax");
            sb.Append(" || GEret=").Append(geRet.ToString("0.0000"));
            sb.Append(" VL_after=").Append(Str(vlAfter));
            sb.Append(" VLM_after=").Append(Str(vlmAfter));
            if (!Equals(vlBefore, vlAfter) || !Equals(vlmBefore, vlmAfter)) { _geEngaged++; }

            // ---- 数据源自证 ----
            // 曾经整篇 AirSpeed/EngineOutput/AllGs 全是 0，而同一行 rb.velocity=182.5 ——
            // 那是因为读的是 C# 代理字段。真实飞行中 AirSpeed 必然非零，
            // 机身速度大于 5 m/s 却没有空速，就是"读错源"的哨兵。
            if (Num("AirSpeed") <= 0f && _rb.velocity.magnitude > 5f) { _deadReads++; }
            sb.Append(" | src savUd=").Append(_savUdon != null ? "ok" : "NULL")
              .Append(" deadReads=").Append(_deadReads);

            sb.Append(" | hits=").Append(_sentinelHits);
            sb.Append(" GEengaged=").Append(_geEngaged);
            sb.Append(" n=").Append(_samples);

            Line(sb.ToString());
        }

        private static float CallGroundEffect()
        {
            try
            {
                MethodInfo mi = _sav.GetType().GetMethod("GroundEffect",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (mi == null) { return -1f; }
                object[] args = new object[]
                {
                    false,
                    _geEmpty != null ? _geEmpty.position : _rb.position,
                    -_rb.transform.up,
                    4f,
                    1f
                };
                object r = mi.Invoke(_sav, args);
                return r == null ? -1f : Convert.ToSingle(r);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Prefix + " GroundEffect() invoke failed: " + e.GetType().Name + " " + e.Message);
                return -2f;
            }
        }

        private static object Fld(object obj, string name)
        {
            if (obj == null) { return null; }
            Type t = obj.GetType();
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            FieldInfo fi = t.GetField(name, F);
            if (fi != null) { return fi.GetValue(obj); }
            fi = t.GetField("_" + name, F);
            if (fi != null) { return fi.GetValue(obj); }
            return null;
        }

        /// <summary>
        /// 读 Udon 运行时的变量。**这才是载具状态的真相**；读不到时才退回代理字段，
        /// 而退回来的值可能是编辑期残留（表现为整片 0），所以调用方要留意 source 自证行。
        ///
        /// ⚠️ 名字必须是 Udon **变量**名。`public bool EngineOn { get; set; }` 这种属性
        /// 在 Udon 里没有符号（只有它的后备变量 `_EngineOn`）—— 实测踩过，且
        /// `GetProgramVariable` 会**自己往控制台刷一条巨长的"可用符号"错误**。
        /// 本版 SDK 既没有 `HasProgramVariable`（编译不过），所以改成：
        /// 首次失败记下名字并在本卷内永久跳过，同时只警告一次，绝不逐帧刷屏。
        /// </summary>
        private static object Get(string name)
        {
            if (_savUdon == null || name == null) { return null; }

            string[] old = _badVars ?? new string[0];
            for (int i = 0; i < old.Length; i++)
            {
                if (old[i] == name) { return null; }        // 已知没有：跳过，避免刷错误
            }

            try
            {
                object v = _savUdon.GetProgramVariable(name);
                if (v != null) { return v; }
                // 返回 null 也可能是真有这么个变量、值就是 null，这里保守地不记为坏名。
                return null;
            }
            catch (Exception e)
            {
                string[] grown = new string[old.Length + 1];
                for (int i = 0; i < old.Length; i++) { grown[i] = old[i]; }
                grown[old.Length] = name;
                _badVars = grown;
                Debug.LogWarning(Prefix + " Udon 里没有变量 '" + name + "'（不是变量名而是属性名？）"
                    + " —— 已加入跳过名单，本卷不再重试。 " + e.GetType().Name);
                return null;
            }
        }

        private static float Num(string name)
        {
            object v = Get(name);
            if (v == null) { v = Fld(_sav, name); }        // 退路：代理字段
            if (v == null) { return -999f; }
            try { return Convert.ToSingle(v); } catch { return -999f; }
        }

        private static Vector3 Vec(string name)
        {
            object v = Get(name);
            if (v == null) { v = Fld(_sav, name); }
            return v is Vector3 ? (Vector3)v : Vector3.zero;
        }

        private static bool Bool(string name)
        {
            object v = Get(name);
            if (v == null) { v = Fld(_sav, name); }
            return v != null && Convert.ToBoolean(v);
        }

        private static string Str(object o)
        {
            if (o == null) { return "null"; }
            if (o is float f) { return f.ToString("0.00000"); }
            return o.ToString();
        }

        private static string V3(Vector3 v)
        {
            return "(" + v.x.ToString("0.00") + "," + v.y.ToString("0.00") + "," + v.z.ToString("0.00") + ")";
        }
    }
}
#endif
