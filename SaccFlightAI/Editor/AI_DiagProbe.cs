#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace SaccFlightAI.Diagnostics
{
    /// <summary>
    /// 只读诊断探针 —— 专查「地面效应在 400 米高空被误触发」。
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
        private static Transform _geEmpty;
        private static float _maxDist = 7f;
        private static float _nextSample;
        private static int _samples;
        private static int _sentinelHits;
        private static int _geEngaged;
        private static StreamWriter _w;
        private static string _path;
        private static bool _resolved;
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

            _sav = sav;
            _rb = rb;
            _geEmpty = Fld(_sav, "GroundEffectEmpty") as Transform;
            object md = Fld(_sav, "GroundEffectMaxDistance");
            if (md != null) { _maxDist = Convert.ToSingle(md); }

            _resolved = true;
            string info = "RESOLVED candidates=" + scanned
                + " obj=" + _sav.gameObject.name
                + " savType=" + _sav.GetType().FullName
                + " rb=" + (_rb != null)
                + " geEmpty=" + (_geEmpty != null ? "'" + _geEmpty.name + "'" + V3(_geEmpty.position) : "NULL")
                + " maxDist=" + _maxDist
                + " mask=" + GroundEffectLayers
                + " GELiftMax=" + Str(Fld(_sav, "GroundEffectLiftMax"))
                + " GEStrength=" + Str(Fld(_sav, "GroundEffectStrength"))
                + " mass=" + (_rb != null ? _rb.mass.ToString("0.0") : "-")
                + " useGravity=" + (_rb != null ? _rb.useGravity.ToString() : "-")
                + " constraints=" + (_rb != null ? _rb.constraints.ToString() : "-");
            Line(info);
            Debug.Log(Prefix + " " + info);

            // 施力点：CenterOfThrust 存在与否会改变力施加的参考系
            Line("  dbg:" + Tf("CenterOfThrust") + Tf("CenterOfLift") + Tf("CenterOfDrag")
                + Tf("CenterOfMass") + Tf("PitchMoment") + Tf("YawMoment")
                + " | rbGo=" + (_rb != null ? _rb.gameObject.name : "-")
                + " rbPos=" + (_rb != null ? V3(_rb.position) : "-"));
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
            sb.Append(" engOn=").Append(Bool("EngineOn") ? "1" : "0");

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

        private static float Num(string name)
        {
            object v = Fld(_sav, name);
            return v == null ? -999f : Convert.ToSingle(v);
        }

        private static Vector3 Vec(string name)
        {
            object v = Fld(_sav, name);
            return v is Vector3 ? (Vector3)v : Vector3.zero;
        }

        private static bool Bool(string name)
        {
            object v = Fld(_sav, name);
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
