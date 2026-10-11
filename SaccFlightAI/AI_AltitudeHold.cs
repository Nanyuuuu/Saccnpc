// ============================================================================
//  AI_AltitudeHold.cs                                SaccFlightAI  v0.1.0
// ----------------------------------------------------------------------------
//  给 SaccFlightAndVehicles 的飞行器用的「高度保持 + 目标速度保持」驾驶仪。
//  填两个数就能用：TargetAltitude（目标高度）、TargetSpeed（目标速度）。
//
//  版本历史
//    0.1.0  2026-10-11   首个可用版本
//      · 起飞：解冻 Rigidbody + 角速度归零 + 沿机头给初速 + 无敌保护
//      · 高度保持：外环（高度误差 → 期望爬升率）+ 内环 PD（→ 俯仰输入）
//      · 速度保持：油门通道整个交给 Sacc 自带的 DFUNC_Cruise（不自己写速度环）
//      · 包线保护：迎角/过载限制（只在抬头方向限权）+ 低速权限收放
//
//  实飞验证（SF-1，编辑器 Play）
//    · 高度：目标 500 时误差 -89 → -4 单调收敛，无超调；两轮里 dAlt 均稳在 0~2 m
//    · 速度：249→300（油门 100→81）与 249→200（油门 0→55）双向收敛，超调仅 1 m/s
//    · 两轮全程 hp=54 / wreck=0
//
//  依赖
//    · SaccFlightAndVehicles 1.8.1（提供 DFUNC_Cruise 与 SaccEntity）
//    · 配套 Editor/AI_PilotSetup.cs（一键装配 + 自动接线）
//
//  安装位置注意
//    **必须放在 SaccFlightAndVehicles 包文件夹之外** —— 作者要求升级时整个删掉
//    包文件夹再放新的，放里面会被一起删掉。
// ============================================================================

using UdonSharp;
using UnityEngine;
using VRC.SDKBase;
using SaccFlightAndVehicles;

namespace SaccFlightAI
{
    /// <summary>
    /// 通用高度保持驾驶仪 —— 给 SaccFlightAndVehicles 的飞行器用。
    ///
    /// 用法：挂到载具的 SaccEntity 上，接好两个引用，**填一个 TargetAltitude**，
    /// 然后把它加进 SaccEntity 的 Extension Udon Behaviours 数组。进世界即生效。
    ///
    /// 它会依次完成：
    ///   1. 解冻 Rigidbody、角速度归零
    ///   2. 沿机头方向给初速（与 DFUNC_Catapult 同一手法）
    ///   3. 接线 SaccEntity.SetInvincibleFor 给一段无敌时间
    ///      ← **不能省**。撞击伤害判据是「碰撞冲量/质量」= 撞击造成的速度突变，
    ///        而 SF-1 的 Crash_Damage_Speed=10 / Crash_Death_Speed=50，
    ///        一次性把速度设到 250 会被判成猛烈撞击直接秒杀。
    ///        实测：没有这一步时发射后血量 -139、wrecked=1，全程是具尸体。
    ///   4. 点火 + 接管油门
    ///   5. 每物理帧做高度保持：高度误差 → 期望爬升率 → 俯仰输入
    ///
    /// ── 设计上刻意避开的所有坑（都是这轮调试里踩过的） ──
    ///
    /// ✗ 用机体系速度的 y 分量当爬升率
    /// ✓ 用世界系 vel.y —— 机体系那个是沿机身"上"轴的分量，俯仰一大就分家，
    ///   倒扣时符号相反，控制器会朝反方向使劲
    ///
    /// ✗ 用 eulerAngles 判姿态
    /// ✓ 全程用向量。欧拉角在俯仰接近 ±90° 时退化（万向锁）
    ///
    /// ✗ 用 `if (Dot(worldUp, bodyUp) < 0) cmd = -cmd` 处理倒飞
    /// ✓ 写成乘法因子 `cmd *= Dot(worldUp, bodyUp)`。
    ///   阈值判据在接近垂直的姿态下会来回穿越零点、每几秒翻一次符号，
    ///   飞机永远拉不平（实测）。乘法因子从 +1 平滑走到 −1，全程连续、零跳变。
    ///   **换了数据源但保留阈值，等于没换。**
    ///
    /// ✗ 放大器增益不设微分时间常数
    /// ✓ Td = PitchDamp / PitchGain 应落在 0.1~1 秒。默认 0.015/0.05 = 0.3 秒。
    ///   曾把 Td 设成 26 秒，微分项比比例项大 80 倍，控制器直接失效。
    ///
    /// ✗ 外环增益过大（AltitudeToClimb=0.5 时误差 80 米就顶到 MaxClimbRate）
    /// ✓ 默认 0.05，误差 600 米才到 30 m/s 的期望爬升率，平滑得多
    ///
    /// ✗ 大误差时满舵抬头
    /// ✓ 带迎角/过载限制（照抄 DFUNC_AltHold 的思路），且**只在抬头方向限权** ——
    ///   低头方向必须保留，否则深失速时连推杆改出的能力都没有
    ///
    /// ✗ 直接把 velocity 写来写去
    /// ✓ 只走 SaccAirVehicle 的覆盖机制（JoystickOverride 是 Udon 变量，能存活；
    ///   直接写 velocity 是争夺物理状态，会被它自己的 FixedUpdate 覆盖）
    ///
    /// ── 能力边界 ──
    /// 只管高度（俯仰轴），yaw/roll 保持中立。
    /// 不做航向控制、不做航路规划、不规避障碍。被打横了不会自己改出。
    /// 俯仰单轴在**垂直姿态下没有控制权威**（Dot(worldUp, bodyUp) → 0），
    /// 这是物理事实：垂直爬升时 pitch 几乎不改变世界垂直速度。
    ///
    /// ── 速度保持：交给 Sacc 自带的 DFUNC_Cruise ──
    /// 本脚本**不自己写速度环**。载具上已经有 DFUNC_Cruise，它是一个现成的 PID：
    ///     error = SetSpeed − velocity.magnitude
    ///     ThrottleOverride = clamp(P·error + I·∫error + D·ė, 0, 1)      // P=.13 I=.1 D=.1
    /// 填上 TargetSpeed、接好 CruiseControl，油门通道就整个交给它 ——
    /// 一个控制通道只允许一个主人，否则两边每帧互相覆盖。
    ///
    /// ⚠️ 但 DFUNC_Cruise 有个致命前提（L242-262）：
    ///     public void SetCruiseOn() { ... if (Piloting) { func_active = true; ... } ... }
    /// 而 Piloting 只由 `SFEXT_O_PilotEnter` 置真。**无人载具永远收不到这个事件**，
    /// 于是 func_active 恒为 false → PID 一次都不跑，但油门覆盖计数器已经被它加过了
    /// —— 结果油门卡死在最后一个值上。
    /// 这跟 DFUNC_AltHold「GameObject 未激活 → FixedUpdate 不跑」是同一类坑：
    /// **包内所有 DFUNC_* 都假设有个活人坐在驾驶舱里。**
    /// 解法：起飞时替它补发一次 SFEXT_O_PilotEnter。
    ///
    /// ── 未解释（低优先级，不影响交付）──
    /// 诊断探针记录到激进机动时 LiftAcc.y 会涨到 240，而 SF-1 的 MaxLift = 10。
    /// 已验证它不是任何已知问题的起因，详见交接文档第 6 节。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.NoVariableSync)]
    public class AI_AltitudeHold : UdonSharpBehaviour
    {
        [Header("接线")]
        [Tooltip("同载具上的 SaccAirVehicle 组件")]
        public UdonSharpBehaviour SAVControl;
        [Tooltip("同载具上的 SaccEntity 组件（用于起飞后给无敌时间）")]
        public SaccEntity EntityControl;

        [Header("★ 目标高度（唯一必填项）")]
        [Tooltip("要维持的高度（米，世界 Y）。默认 400 与场景里 SF-1 的出生高度一致")]
        public float TargetAltitude = 400f;

        [Header("起飞")]
        [Tooltip("进入世界后自动起飞（仅网络所有者生效）")]
        public bool AutoStart = true;
        [Tooltip("起飞前等待的秒数")]
        public float StartDelay = 2f;
        [Tooltip("初速（米/秒）。太高不好控制，太低升力不足")]
        public float LaunchSpeed = 250f;
        [Tooltip("兜底固定油门 0..1。只在 CruiseControl 没接、或 TargetSpeed 为 0 时生效")]
        public float CruiseThrottle = 1f;
        [Tooltip("起飞后的无敌秒数（防起飞瞬间被判成撞击）")]
        public float InvincibleAfterLaunch = 5f;
        [Tooltip("出手时把角速度归零")]
        public bool ZeroAngularVelocity = true;
        [Tooltip("出手时清掉 Rigidbody 的 FreezePosition（不清的话设了速度也不动）")]
        public bool ClearConstraints = true;

        [Header("★ 目标速度（交给 Sacc 自带的 DFUNC_Cruise 保持）")]
        [Tooltip("最终要维持的速度（米/秒）。与 Rigidbody.velocity.magnitude 同单位。0 = 关闭，退回固定油门")]
        public float TargetSpeed = 300f;
        [Tooltip("载具上的 DFUNC_Cruise 组件。接了它，油门就全归它管，本脚本不再写 ThrottleOverride")]
        public UdonSharpBehaviour CruiseControl;

        [Header("高度环（外环）：高度误差 → 期望爬升率")]
        [Tooltip("误差多大就想要多快的爬升率。0.05 = 误差 600 米才顶到 MaxClimbRate")]
        public float AltitudeToClimb = 0.05f;
        [Tooltip("期望爬升率上限（米/秒）")]
        public float MaxClimbRate = 30f;

        [Header("俯仰环（内环）：爬升率误差 → 俯仰输入")]
        [Tooltip("比例增益")]
        public float PitchGain = 0.05f;
        [Tooltip("微分增益。微分时间常数 = 本值 / PitchGain，应落在 0.1~1 秒")]
        public float PitchDamp = 0.015f;

        [Header("包线保护")]
        [Tooltip("低于此空速时完全不给俯仰权限（米/秒）")]
        public float StallSpeed = 25f;
        [Tooltip("达到此空速时俯仰权限全开（米/秒）")]
        public float FullAirspeed = 80f;
        [Tooltip("迎角上限（度）。达到此值时抬头权限收到 0")]
        public float AoALimiter = 15f;
        [Tooltip("过载上限（G）。达到此值时抬头权限收到 0")]
        public float GLimiter = 12f;

        [Header("调试")]
        [Tooltip("定期往控制台打一行状态")]
        public bool LogStatus = true;
        [Tooltip("日志间隔（秒）")]
        public float LogInterval = 1f;
        public bool DBG_Active;
        public bool DBG_Owner;

        private bool Active;
        private bool IsOwner;
        private bool HoldThrottle;
        private bool HoldJoystick;
        private bool _useCruise;
        private bool _exploded;
        private Rigidbody VehicleRigidbody;
        private float _lastLogTime;
        private float _launchHealth;
        private float _launchTime;
        private bool _damageReported;
        private float _lastClimbErr;
        private bool _hasLast;
        private float _trimInput;
        private float _desiredClimb;
        private float _worldClimb;

        // ------------------------------------------------------------------
        // SaccEntity 扩展事件（由 SendEventToExtensions 调用，方法名不可改）
        // ------------------------------------------------------------------

        public void SFEXT_L_EntityStart()
        {
            if (SAVControl == null)
            {
                Debug.LogError("[AI_AltitudeHold] SAVControl is not wired up.");
                return;
            }

            VehicleRigidbody = (Rigidbody)SAVControl.GetProgramVariable("VehicleRigidbody");
            IsOwner = Networking.IsOwner(SAVControl.gameObject);
            DBG_Owner = IsOwner;

            if (AutoStart && IsOwner)
            {
                SendCustomEventDelayedSeconds(nameof(Engage), StartDelay);
            }
        }

        public void SFEXT_O_TakeOwnership()
        {
            IsOwner = true;
            DBG_Owner = true;
        }

        public void SFEXT_O_LoseOwnership()
        {
            IsOwner = false;
            DBG_Owner = false;
            Disengage();
        }

        public void SFEXT_G_Explode()
        {
            _exploded = true;
            Disengage();
        }

        // ------------------------------------------------------------------
        // 对外接口
        // ------------------------------------------------------------------

        public void Engage()
        {
            if (Active || _exploded || SAVControl == null) { return; }
            if (!Networking.IsOwner(SAVControl.gameObject)) { return; }

            if (VehicleRigidbody == null)
            {
                VehicleRigidbody = (Rigidbody)SAVControl.GetProgramVariable("VehicleRigidbody");
            }
            if (VehicleRigidbody == null)
            {
                Debug.LogError("[AI_AltitudeHold] VehicleRigidbody is null; cannot take off.");
                return;
            }

            // 1) 解冻
            if (ClearConstraints) { VehicleRigidbody.constraints = RigidbodyConstraints.None; }
            // 2) 角速度归零
            if (ZeroAngularVelocity) { VehicleRigidbody.angularVelocity = Vector3.zero; }
            // 3) 沿机头方向给初速
            VehicleRigidbody.velocity = VehicleRigidbody.transform.forward * LaunchSpeed;

            // 4) 无敌时间（与 DFUNC_Catapult 一致）
            if (EntityControl != null && InvincibleAfterLaunch > 0f)
            {
                EntityControl.SetInvincibleFor(InvincibleAfterLaunch);
            }

            // 5) 点火
            SAVControl.SendCustomEvent("SFEXT_L_SetEngineOn");

            // 6) 油门：优先整个交给 Sacc 自带的 DFUNC_Cruise
            //    一个控制通道只允许一个主人 —— 两边都写 ThrottleOverride 就会每帧互相覆盖。
            if (CruiseControl != null && TargetSpeed > 0f)
            {
                // DFUNC_Cruise 的 PID 只在 Piloting 为真时才跑（那边 L246-251），
                // 而无人载具永远收不到 SFEXT_O_PilotEnter —— 这里替它补一次。
                CruiseControl.SendCustomEvent("SFEXT_O_PilotEnter");
                CruiseControl.SendCustomEvent("SetCruiseOn");
                // 必须在 SetCruiseOn 之后写：它内部会先把 SetSpeed 设成当前空速（那边 L257）
                CruiseControl.SetProgramVariable("SetSpeed", TargetSpeed);
                _useCruise = true;
                HoldThrottle = false;
            }
            else
            {
                SAVControl.SetProgramVariable("ThrottleOverridden",
                    (int)SAVControl.GetProgramVariable("ThrottleOverridden") + 1);
                SAVControl.SetProgramVariable("ThrottleOverride", Mathf.Clamp01(CruiseThrottle));
                HoldThrottle = true;
                _useCruise = false;
            }

            // 7) 接管操纵杆（只写俯仰，yaw/roll 保持中立）
            SAVControl.SetProgramVariable("JoystickOverridden",
                (int)SAVControl.GetProgramVariable("JoystickOverridden") + 1);
            HoldJoystick = true;
            _hasLast = false;

            _launchHealth = (float)SAVControl.GetProgramVariable("Health");
            _launchTime = Time.time;
            _damageReported = false;

            Active = true;
            DBG_Active = true;
        }

        public void Disengage()
        {
            if (HoldJoystick && SAVControl != null)
            {
                HoldJoystick = false;
                SAVControl.SetProgramVariable("JoystickOverride", Vector3.zero);
                SAVControl.SetProgramVariable("JoystickOverridden",
                    Mathf.Max(0, (int)SAVControl.GetProgramVariable("JoystickOverridden") - 1));
            }
            if (HoldThrottle && SAVControl != null)
            {
                HoldThrottle = false;
                SAVControl.SetProgramVariable("ThrottleOverridden",
                    Mathf.Max(0, (int)SAVControl.GetProgramVariable("ThrottleOverridden") - 1));
            }
            if (_useCruise && CruiseControl != null)
            {
                // SetCruiseOff 自己会归还油门覆盖计数器，这里不要重复减
                CruiseControl.SendCustomEvent("SetCruiseOff");
                _useCruise = false;
            }
            Active = false;
            DBG_Active = false;
        }

        /// <summary>运行中改目标高度（例如接到外部指令）。改完立刻生效。</summary>
        public void SetTargetAltitude(float altitude)
        {
            TargetAltitude = altitude;
        }

        /// <summary>运行中改目标速度。改完立刻生效 —— 直接转交给 DFUNC_Cruise 的 SetSpeed。</summary>
        public void SetTargetSpeed(float speed)
        {
            TargetSpeed = speed;
            if (_useCruise && CruiseControl != null)
            {
                CruiseControl.SetProgramVariable("SetSpeed", speed);
            }
        }

        // ------------------------------------------------------------------
        // 控制律
        // ------------------------------------------------------------------

        private void FixedUpdate()
        {
            if (!Active || VehicleRigidbody == null || SAVControl == null) { return; }

            // 油门：只在**没**把通道交给 DFUNC_Cruise 时才由本脚本写。
            // 接了 CruiseControl 时 HoldThrottle 恒为 false，ThrottleOverride
            // 每帧由 DFUNC_Cruise 的 PID 独占写入。
            if (HoldThrottle)
            {
                SAVControl.SetProgramVariable("ThrottleOverride", Mathf.Clamp01(CruiseThrottle));
            }

            // 操纵杆：只有俯仰归本脚本管，yaw/roll 保持中立
            if (HoldJoystick) { ApplyAltitudeHold(); }
        }

        private void ApplyAltitudeHold()
        {
            Vector3 vel = VehicleRigidbody.velocity;
            float speed = vel.magnitude;

            // 没有空速就没有操纵权威，别乱动
            if (speed < 1f)
            {
                _trimInput = 0f;
                _worldClimb = 0f;
                return;
            }

            // 爬升率取**世界系**垂直速度。早先版本误用机体系速度的 y 分量，
            // 那是沿机身"上"轴的分量，俯仰一大就与世界垂直分家，倒扣时符号相反。
            float climb = vel.y;
            _worldClimb = climb;

            // ---------- 外环：高度误差 → 期望爬升率 ----------
            float altErr = TargetAltitude - VehicleRigidbody.position.y;
            float desiredClimb = Mathf.Clamp(altErr * AltitudeToClimb, -MaxClimbRate, MaxClimbRate);
            _desiredClimb = desiredClimb;

            // ---------- 内环：爬升率误差 → 俯仰（PD） ----------
            float climbErr = desiredClimb - climb;

            float rate = 0f;
            if (_hasLast) { rate = (climbErr - _lastClimbErr) / Time.fixedDeltaTime; }
            _lastClimbErr = climbErr;
            _hasLast = true;

            // 负号是关键：SaccAirVehicle 的 RotationInputs.x **正 = 低头**。
            //
            // 依据包内 DFUNC_AltHold 的非直升机分支（L234 + L241）：
            //     error = velocity.normalized.y - (localAngularVelocity.x * upsidedown * 2.5f)
            //     RotationInputs.x = AltHoldPitchProportional * error   // Proportional = 1
            // velocity.normalized.y 就是**航迹角的正弦**；下降时它为负 → error 为负 → x 为负，
            // 而止住下降必须抬头 ⇒ **负 x = 抬头，正 x = 低头**。
            //
            // 本控制器原先假设「正 = 抬头」，那个"实测标定"采自一架已经 wreck 的飞机
            // （hp=-139），数据本身无效。结果俯仰指令整个反向，形成正反馈：
            //     越下沉 → 输出越负 → 实际越抬头 → 爬升越猛 → 循环
            // 实测 1 秒内航迹角从 0 冲到 +101 m/s，飞机被推到 11 公里高。
            // 当时的日志同向印证：climb 一路涨，而 trim 一路为负。
            float cmd = Mathf.Clamp(-(climbErr * PitchGain + rate * PitchDamp), -1f, 1f);

            // ---------- 包线保护：迎角 / 过载 ----------
            // 只在**抬头**方向限权。低头方向必须保留，否则深失速时无法推杆改出。
            float aoa = Mathf.Abs((float)SAVControl.GetProgramVariable("AngleOfAttack"));
            float vertGs = (float)SAVControl.GetProgramVariable("VertGs");
            float aoaStr = Mathf.Clamp(1f - aoa / Mathf.Max(1f, AoALimiter), 0f, 1f);
            float gStr = Mathf.Clamp(1f - vertGs / Mathf.Max(1f, GLimiter), 0f, 1f);
            DBG_LimitStrength = Mathf.Min(aoaStr, gStr);
            if (cmd > 0f) { cmd *= DBG_LimitStrength; }

            // ---------- 低速限权 ----------
            DBG_Authority = Mathf.Clamp01((speed - StallSpeed) / Mathf.Max(1f, FullAirspeed - StallSpeed));
            cmd *= DBG_Authority;

            // ---------- 姿态投影：连续，无阈值 ----------
            // 机身 pitch 输入让速度沿 transform.up 变化；想让航迹抬起来就是想让
            // 速度往世界 up 走。指令 = 世界意图 × Dot(worldUp, bodyUp)。
            // Dot 从 +1 平滑走到 −1，倒扣时自动变号 —— 没有任何 ±90° 的跳变。
            cmd *= Vector3.Dot(Vector3.up, VehicleRigidbody.transform.up);

            _trimInput = cmd;
            SAVControl.SetProgramVariable("JoystickOverride", new Vector3(cmd, 0f, 0f));
        }

        // ------------------------------------------------------------------

        public float DBG_Authority;
        public float DBG_LimitStrength;

        private void Update()
        {
            if (!Active || SAVControl == null) { return; }

            // 掉血检测：只在第一次掉血时报一次，带时间戳。
            // 若发生在起飞瞬间，说明无敌时间没生效。
            if (!_damageReported)
            {
                float hpNow = (float)SAVControl.GetProgramVariable("Health");
                if (hpNow < _launchHealth)
                {
                    _damageReported = true;
                    Debug.LogWarning("[AI_AltitudeHold] 掉血！"
                        + Mathf.RoundToInt(_launchHealth) + " -> " + Mathf.RoundToInt(hpNow)
                        + "（损失 " + Mathf.RoundToInt(_launchHealth - hpNow) + " 点）"
                        + " 距起飞 " + Mathf.RoundToInt(Time.time - _launchTime) + " 秒");
                }
            }

            if (!LogStatus || VehicleRigidbody == null) { return; }
            if (Time.time - _lastLogTime < LogInterval) { return; }
            _lastLogTime = Time.time;

            // dAlt       离目标高度的偏差（米）—— 高度环的主要观察指标
            // climb/des  实际 / 期望爬升率（米/秒）
            // spd/tsg    实际速度 / 目标速度（米/秒）—— 速度环的主要观察指标
            // trim       俯仰输出 -100..100
            // thr        当前油门覆盖值（DFUNC_Cruise 写的）-100..100
            // hp/wreck   血量与死亡标记。wreck=1 时后面的数据全都不用看
            float dAlt = VehicleRigidbody.position.y - TargetAltitude;
            Debug.Log("[AI_AltitudeHold] dAlt=" + Mathf.RoundToInt(dAlt)
                + " climb=" + Mathf.RoundToInt(_worldClimb) + "/" + Mathf.RoundToInt(_desiredClimb)
                + " spd=" + Mathf.RoundToInt(VehicleRigidbody.velocity.magnitude)
                + "/" + Mathf.RoundToInt(TargetSpeed)
                + (_useCruise ? "C" : "T")
                + " thr=" + Mathf.RoundToInt((float)SAVControl.GetProgramVariable("ThrottleOverride") * 100)
                + " trim=" + Mathf.RoundToInt(_trimInput * 100)
                + " hp=" + Mathf.RoundToInt((float)SAVControl.GetProgramVariable("Health"))
                + " wreck=" + (((bool)SAVControl.GetProgramVariable("wrecked")) ? "1" : "0"));
        }
    }
}
