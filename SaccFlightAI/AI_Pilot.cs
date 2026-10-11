
using UdonSharp;
using UnityEngine;
using VRC.SDKBase;

namespace SaccFlightAI
{
    /// <summary>
    /// 最小 AI 驾驶原型 —— 让 SaccFlightAndVehicles 的飞机在无人驾驶时自行平飞。
    ///
    /// 工作原理：
    ///   SaccAirVehicle 内置了官方的控制权覆盖机制（源码注释写明 "this should allow
    ///   remote piloting using extensions"）：
    ///       JoystickOverride   (Vector3) 覆盖操纵杆输入
    ///       JoystickOverridden (int)     计数器，>0 时覆盖生效
    ///       ThrottleOverride   (float)   覆盖油门 0..1
    ///       ThrottleOverridden (int)     计数器，>0 时覆盖生效
    ///   本脚本只是这套机制的消费者，因此不需要与控制输入采样抢执行顺序。
    ///
    /// 控制律（与包内 DFUNC_AltHold 的符号约定保持一致）：
    ///   航向误差 → 期望坡度 → 横滚输入   （压坡度转弯）
    ///   高度误差 → 期望爬升率 → 俯仰输入 （串级 P 控制）
    ///   偏航角速度 → 偏航阻尼             （协调转弯）
    ///
    /// 使用：
    ///   1. 把本脚本挂在载具 SaccEntity 的任意子物体上
    ///   2. SAVControl 指向同载具的 SaccAirVehicle 组件
    ///   3. 把本脚本加入 SaccEntity 的 Extension Udon Behaviours 数组
    ///   4. 可选：填 TargetPoint 让它飞向某个航点
    ///
    /// 注意：所有增益都需要在 Play 模式下试飞调整，默认值只是能起飞的起点。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.NoVariableSync)]
    public class AI_Pilot : UdonSharpBehaviour
    {
        [Header("接线")]
        [Tooltip("指向同载具上的 SaccAirVehicle 组件")]
        public UdonSharpBehaviour SAVControl;

        [Header("启动")]
        [Tooltip("进入世界后自动接管（仅网络所有者生效）")]
        public bool AutoStart = true;
        [Tooltip("接管前等待引擎启动的秒数")]
        public float StartDelay = 1f;
        [Tooltip("有人坐进驾驶位时自动让出控制权")]
        public bool YieldToPilot = true;

        [Header("飞行目标")]
        [Tooltip("留空则使用 TargetAltitude + TargetHeading；填入则朝该点飞行")]
        public Transform TargetPoint;
        [Tooltip("目标高度（米，世界 Y）")]
        public float TargetAltitude = 300f;
        [Tooltip("目标航向（度，0 = 世界 +Z）")]
        public float TargetHeading = 0f;

        [Header("控制增益（需在 Play 模式试飞调整）")]
        [Tooltip("高度误差 → 期望爬升率")]
        public float AltitudeToClimb = 0.5f;
        [Tooltip("期望爬升率上限（米/秒）")]
        public float MaxClimbRate = 40f;
        [Tooltip("爬升率误差 → 俯仰输入")]
        public float PitchGain = 0.05f;
        [Tooltip("航向误差 → 期望坡度（度/度）")]
        public float BankPerDegree = 0.02f;
        [Tooltip("最大坡度（度）")]
        public float MaxBank = 45f;
        [Tooltip("坡度误差 → 横滚输入")]
        public float RollGain = 0.03f;
        [Tooltip("偏航阻尼强度")]
        public float YawDamp = 0.5f;
        [Tooltip("俯仰角速度阻尼（微分时间常数 = 本值/PitchGain，应落在 0.1~1 秒）")]
        public float PitchDamp = 0.01f;
        [Tooltip("横滚角速度阻尼（微分时间常数 = 本值/RollGain，应落在 0.1~1 秒）")]
        public float RollDamp = 0.01f;
        [Tooltip("过载上限（G）。达到此值时抬头权限收到 0，数值抄自 DFUNC_AltHold")]
        public float GLimiter = 12f;
        [Tooltip("迎角上限（度）。达到此值时抬头权限收到 0，数值抄自 DFUNC_AltHold")]
        public float AoALimiter = 15f;
        [Tooltip("基础巡航油门 0..1")]
        public float CruiseThrottle = 0.85f;

        [Header("空速保护")]
        [Tooltip("低于此空速时完全不给俯仰权限（米/秒）。操纵面没有权威时，满舵只会把飞机按在失速迎角上")]
        public float StallSpeed = 25f;
        [Tooltip("达到此空速时俯仰权限全开（米/秒）")]
        public float FullAirspeed = 70f;
        [Tooltip("目标空速（米/秒），低于它自动加油、高于它自动收油")]
        public float MinAirspeed = 80f;
        [Tooltip("空速每差 1 m/s 的油门修正量")]
        public float ThrottlePerMps = 0.015f;

        [Header("调试（只读，用于试飞观察）")]
        public bool DBG_Active;
        public bool DBG_Owner;
        public float DBG_Altitude;
        public float DBG_HeadingErr;
        public float DBG_BankErr;
        public float DBG_ClimbErr;
        public float DBG_LastPitchInput;
        public float DBG_LastRollInput;
        public float DBG_Airspeed;
        public float DBG_Authority;
        public float DBG_Throttle;
        public bool DBG_Inverted;
        [Tooltip("机身俯仰姿态（度）。Unity 约定：负值 = 机头朝上")]
        public float DBG_Pitch;
        [Tooltip("迎角/过载限制强度 0..1，1 = 不限权")]
        public float DBG_LimitStrength;
        [Tooltip("当前迎角绝对值（度）")]
        public float DBG_AoA;

        [Header("可视化构件（全部可选，留空则跳过该项）")]
        [Tooltip("目标高度指示物：会被摆到正上方/正下方 TargetAltitude 处")]
        public Transform Dbg_AltitudeMarker;
        [Tooltip("期望爬升率立柱：长度 ∝ 期望爬升率，向上=爬升")]
        public Transform Dbg_ClimbCmdBar;
        [Tooltip("实际爬升率立柱：长度 ∝ 真实垂直速度")]
        public Transform Dbg_ClimbActBar;
        [Tooltip("期望坡度翼：会横滚到期望坡度角（对准它的朝向 = 转向目标）")]
        public Transform Dbg_BankCmdWing;
        [Tooltip("当前坡度翼：会横滚到机身实际坡度，和上一个对比就能看出还差多少")]
        public Transform Dbg_BankActWing;
        [Tooltip("目标航向箭头：位置贴着飞机，朝向 = 期望航向")]
        public Transform Dbg_HeadingArrow;
        [Tooltip("航点连线：从飞机拉到 TargetPoint，只在填了 TargetPoint 时有用")]
        public Transform Dbg_WaypointBeam;

        [Header("可视化参数")]
        [Tooltip("爬升率立柱：每 1 m/s 对应多长（单位：米）")]
        public float BarLengthPerMps = 0.4f;
        [Tooltip("立柱最大长度")]
        public float BarMaxLength = 30f;
        [Tooltip("立柱粗细")]
        public float BarThickness = 0.6f;
        [Tooltip("坡度翼的翼展长度")]
        public float WingLength = 6f;
        [Tooltip("连线的粗细")]
        public float BeamThickness = 0.4f;
        [Tooltip("AI 接管时自动显示、释放时自动隐藏这些构件")]
        public bool HideVisualsWhenInactive = true;

        [Header("状态日志")]
        [Tooltip("定期往 Unity 控制台打一行飞行状态（调参时很有用）")]
        public bool LogStatus = false;
        [Tooltip("日志间隔（秒）")]
        public float LogInterval = 1f;

        private bool Active;
        private bool IsOwner;
        private bool HoldJoystick;
        private bool HoldThrottle;
        private Rigidbody VehicleRigidbody;

        // 控制律中间量（供可视化复用，避免重复计算）
        private float _desiredHeading;
        private float _desiredClimb;
        private float _desiredBank;
        private float _actualClimb;
        private float _actualBank;
        private Vector3 _lastBarOrigin;
        private float _lastLogTime;
        private float _lastBankErr;
        private float _lastClimbErr;
        private bool _hasLastErr;

        // ------------------------------------------------------------------
        // SaccEntity 扩展事件（由 SendEventToExtensions 调用，方法名不可改）
        // ------------------------------------------------------------------

        public void SFEXT_L_EntityStart()
        {
            if (SAVControl == null)
            {
                Debug.LogError("[AI_Pilot] SAVControl is not wired up; the AI cannot work.");
                return;
            }

            VehicleRigidbody = (Rigidbody)SAVControl.GetProgramVariable("VehicleRigidbody");
            IsOwner = Networking.IsOwner(SAVControl.gameObject);
            DBG_Owner = IsOwner;

            if (AutoStart && IsOwner)
            {
                SendCustomEventDelayedSeconds(nameof(StartAI), StartDelay);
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
            StopAI();
        }

        public void SFEXT_O_PilotEnter()
        {
            if (YieldToPilot)
            {
                StopAI();
            }
        }

        public void SFEXT_G_Explode()
        {
            StopAI();
        }

        // ------------------------------------------------------------------
        // 对外接口
        // ------------------------------------------------------------------

        public void StartAI()
        {
            if (Active || SAVControl == null)
            {
                return;
            }

            // 只有网络所有者能驱动物理
            if (!Networking.IsOwner(SAVControl.gameObject))
            {
                return;
            }

            Active = true;
            DBG_Active = true;

            // 点火（SaccAirVehicle 提供的扩展事件，抓钩脚本也用它）
            SAVControl.SendCustomEvent("SFEXT_L_SetEngineOn");

            // 请求接管油门与操纵杆（计数器 +1）
            SAVControl.SetProgramVariable("ThrottleOverridden",
                (int)SAVControl.GetProgramVariable("ThrottleOverridden") + 1);
            HoldThrottle = true;

            SAVControl.SetProgramVariable("JoystickOverridden",
                (int)SAVControl.GetProgramVariable("JoystickOverridden") + 1);
            HoldJoystick = true;

            if (HideVisualsWhenInactive)
            {
                SetVisualsActive(true);
            }
        }

        public void StopAI()
        {
            if (!Active)
            {
                return;
            }

            Active = false;
            DBG_Active = false;
            ReleaseOverrides();

            if (HideVisualsWhenInactive)
            {
                SetVisualsActive(false);
            }
        }

        public void ToggleAI()
        {
            if (Active) { StopAI(); } else { StartAI(); }
        }

        private void ReleaseOverrides()
        {
            if (SAVControl == null)
            {
                return;
            }

            if (HoldJoystick)
            {
                HoldJoystick = false;
                SAVControl.SetProgramVariable("JoystickOverride", Vector3.zero);
                SAVControl.SetProgramVariable("JoystickOverridden",
                    Mathf.Max(0, (int)SAVControl.GetProgramVariable("JoystickOverridden") - 1));
            }

            if (HoldThrottle)
            {
                HoldThrottle = false;
                SAVControl.SetProgramVariable("ThrottleOverridden",
                    Mathf.Max(0, (int)SAVControl.GetProgramVariable("ThrottleOverridden") - 1));
            }
        }

        // ------------------------------------------------------------------
        // 控制律
        // ------------------------------------------------------------------

        private void FixedUpdate()
        {
            if (!Active || !IsOwner || VehicleRigidbody == null || SAVControl == null)
            {
                return;
            }

            Quaternion rot = VehicleRigidbody.rotation;
            Quaternion invRot = Quaternion.Inverse(rot);

            Vector3 worldVelocity = VehicleRigidbody.velocity;
            Vector3 localAngularVelocity = invRot * VehicleRigidbody.angularVelocity;

            // 高度控制必须用**世界**垂直速度。早先版本误用了机体系速度的 y 分量，
            // 那是沿机身"上"轴的分量 —— 俯仰一大就与世界垂直分家，倒扣时符号相反，
            // 于是控制器朝反方向使劲，飞机翻过去后再也回不来。
            float worldClimb = worldVelocity.y;
            float airspeed = worldVelocity.magnitude;

            // 坡度：分两层处理。
            //   bankRaw (-180..180) 是**真实坡度**，横滚误差必须用它算 —— 这样倒扣时
            //   误差是 ±180°，会立刻产生满舵横滚把飞机翻回来。
            //   早先版本把 |bank|>90 折叠掉再算误差，结果倒扣平飞时 bank 显示 4°、
            //   误差只有 2°，控制器以为一切正常，完全不发横滚指令 —— 飞机就倒扣着
            //   一路垂直俯冲（实测第八轮：-5613 米，pit=85°，INV 每秒翻转）。
            //   折叠后的 bank 只用于倒飞判别和可视化。
            float bankRaw = rot.eulerAngles.z;
            if (bankRaw > 180f) { bankRaw -= 360f; }

            float bank = bankRaw;
            bool inverted = false;
            if (bank > 90f) { bank -= 180f; inverted = true; }
            else if (bank < -90f) { bank += 180f; inverted = true; }
            DBG_Inverted = inverted;

            // 俯仰姿态：Unity 里绕 +X 旋转是低头，所以负值 = 机头朝上
            float pitchDeg = rot.eulerAngles.x;
            if (pitchDeg > 180f) { pitchDeg -= 360f; }
            DBG_Pitch = pitchDeg;

            // ---------- 目标航向 ----------
            float desiredHeading = TargetHeading;
            if (TargetPoint != null)
            {
                Vector3 toTarget = Vector3.ProjectOnPlane(TargetPoint.position - VehicleRigidbody.position, Vector3.up);
                if (toTarget.sqrMagnitude > 1f)
                {
                    desiredHeading = Quaternion.LookRotation(toTarget, Vector3.up).eulerAngles.y;
                }
            }

            float headingErr = Mathf.DeltaAngle(rot.eulerAngles.y, desiredHeading);
            DBG_HeadingErr = headingErr;

            // 航向误差 → 期望坡度（压坡度转弯）
            float desiredBank = Mathf.Clamp(headingErr * BankPerDegree, -MaxBank, MaxBank);
            // 用真实坡度算角差：倒扣时得到 ±180°，自动触发满舵翻回
            float bankErr = Mathf.DeltaAngle(bankRaw, desiredBank);
            DBG_BankErr = bankErr;

            // ---------- 高度（串级 P：高度误差 → 期望爬升率 → 俯仰） ----------
            float altitude = VehicleRigidbody.position.y;
            DBG_Altitude = altitude;

            float desiredClimb = Mathf.Clamp((TargetAltitude - altitude) * AltitudeToClimb,
                                             -MaxClimbRate, MaxClimbRate);
            float climbErr = desiredClimb - worldClimb;
            DBG_ClimbErr = climbErr;
            DBG_Airspeed = airspeed;

            // ---------- 低速俯仰限权 ----------
            // 空速不足时操纵面没有权威，满舵抬头毫无意义，只会把飞机按在失速迎角上。
            // 按空速线性放开：StallSpeed 以下完全不给，FullAirspeed 以上全给。
            float authority = Mathf.Clamp01((airspeed - StallSpeed) / Mathf.Max(1f, FullAirspeed - StallSpeed));
            DBG_Authority = authority;

            // ---------- 输出（PD 控制）----------
            // 符号由实测标定（第二/三轮试飞）：RotationInputs.x 为正是**抬头**、为负是低头。
            // 证据：机身正立且无 INV 时 x=+1.0 对应爬升 +60~70 m/s；
            //       切到 x=-1.0 立即转入俯冲，速度由 80 升到 116 m/s。
            //
            // 必须带微分项：高速下操纵面权限很大，纯 P 让两个轴都退化成满舵极限环
            // （实测第三轮：坡度与爬升率都在 ±90 量级反复横跳，飞机持续翻滚）。
            float deltaTime = Time.fixedDeltaTime;
            float bankRate = 0f;
            float climbRate = 0f;
            if (_hasLastErr)
            {
                bankRate = (bankErr - _lastBankErr) / deltaTime;
                climbRate = (climbErr - _lastClimbErr) / deltaTime;
            }
            _lastBankErr = bankErr;
            _lastClimbErr = climbErr;
            _hasLastErr = true;

            // ---------- 迎角 / 过载限制 ----------
            // 抄包内 DFUNC_AltHold 的现成做法：迎角或过载接近上限时按比例收回俯仰权限。
            // 没有它，大高度误差下控制器会持续满舵抬头，把飞机按过临界迎角 →
            // 升力崩溃 → 越拉越掉（实测第七轮：迎角约 35°、以 25° 下降角下坠）。
            //
            // 与 AltHold 的区别：只在**抬头**方向限权。低头方向必须保留，
            // 否则深失速时连推杆改出的能力都没有了。
            float limitStrength = 1f;
            float vertGs = (float)SAVControl.GetProgramVariable("VertGs");
            float aoaAbs = Mathf.Abs((float)SAVControl.GetProgramVariable("AngleOfAttack"));
            float gStrength = Mathf.Clamp(-(vertGs / Mathf.Max(0.01f, GLimiter)) + 1f, 0f, 1f);
            float aoaStrength = Mathf.Clamp(-(aoaAbs / Mathf.Max(0.01f, AoALimiter)) + 1f, 0f, 1f);
            limitStrength = Mathf.Min(gStrength, aoaStrength);
            DBG_LimitStrength = limitStrength;
            DBG_AoA = aoaAbs;

            Vector3 inputs = Vector3.zero;
            float pitchCmd = Mathf.Clamp(climbErr * PitchGain + climbRate * PitchDamp, -1f, 1f) * authority;
            // pitchCmd 为正 = "我想爬升"（正常姿态下就是抬头）。
            // 限权先于倒飞翻转，作用的是"世界意图"而不是机身符号。
            if (pitchCmd > 0f) { pitchCmd *= limitStrength; }
            if (inverted) { pitchCmd = -pitchCmd; }   // 倒飞时"抬头"在世界系里是向下
            inputs.x = pitchCmd;
            inputs.z = Mathf.Clamp(-(bankErr * RollGain + bankRate * RollDamp), -1f, 1f);
            inputs.y = Mathf.Clamp(-localAngularVelocity.y * YawDamp, -1f, 1f);

            // ---------- 油门跟随空速 ----------
            // 慢了加油、快了收油，避免在失速边缘徘徊。
            float throttle = Mathf.Clamp01(CruiseThrottle + (MinAirspeed - airspeed) * ThrottlePerMps);
            DBG_Throttle = throttle;

            DBG_LastPitchInput = inputs.x;
            DBG_LastRollInput = inputs.z;

            SAVControl.SetProgramVariable("JoystickOverride", inputs);
            SAVControl.SetProgramVariable("ThrottleOverride", throttle);

            // 缓存中间量给可视化用
            _desiredHeading = desiredHeading;
            _desiredClimb = desiredClimb;
            _desiredBank = desiredBank;
            _actualClimb = worldClimb;
            _actualBank = bankRaw;   // 记录真实坡度，倒扣时一眼可见

            UpdateVisuals();
            LogStatusIfDue(altitude, headingErr, bankErr, climbErr);
        }

        // ------------------------------------------------------------------
        // 可视化
        //
        // 说明：Udon 不支持 OnDrawGizmos / Debug.DrawLine（编辑器 API 会被剥离），
        // 所以这里用真实的 GameObject 来表达：一个默认 Cube 沿轴向拉伸即可当
        // 立柱或连线用，纯 Transform 操作，完全在 Udon 支持范围内。
        //
        // 这些构件建议**放在场景根目录**、不要做成载具的子物体，否则会继承
        // 载具的旋转和缩放，画出来的方向就不对了。
        // ------------------------------------------------------------------

        private void UpdateVisuals()
        {
            Vector3 origin = VehicleRigidbody.position;

            // 目标高度指示物：贴着飞机水平位置，立在目标高度上
            if (Dbg_AltitudeMarker != null)
            {
                Dbg_AltitudeMarker.position = new Vector3(origin.x, TargetAltitude, origin.z);
            }

            // 两根爬升率立柱：一期望一实际，对比看就知道俯仰指令从哪来
            UpdateBar(Dbg_ClimbCmdBar, origin, _desiredClimb);
            UpdateBar(Dbg_ClimbActBar, origin, _actualClimb);

            // 两片坡度翼：期望坡度 vs 当前坡度
            UpdateWing(Dbg_BankCmdWing, origin, _desiredHeading, _desiredBank);
            UpdateWing(Dbg_BankActWing, origin, _desiredHeading, _actualBank);

            // 目标航向箭头
            if (Dbg_HeadingArrow != null)
            {
                Dbg_HeadingArrow.position = origin;
                Dbg_HeadingArrow.rotation = Quaternion.Euler(0f, _desiredHeading, 0f);
            }

            // 航点连线
            if (Dbg_WaypointBeam != null && TargetPoint != null)
            {
                UpdateBeam(Dbg_WaypointBeam, origin, TargetPoint.position);
            }
        }

        /// <summary>把 Cube 拉伸成一根从 origin 出发的竖直立柱，长度表示数值大小。</summary>
        private void UpdateBar(Transform bar, Vector3 origin, float value)
        {
            if (bar == null) { return; }

            float length = Mathf.Clamp(Mathf.Abs(value) * BarLengthPerMps, 0.01f, BarMaxLength);
            Vector3 direction = value >= 0f ? Vector3.up : Vector3.down;

            bar.position = origin + direction * (length * 0.5f);
            bar.rotation = Quaternion.identity;
            bar.localScale = new Vector3(BarThickness, length, BarThickness);
        }

        /// <summary>把 Cube 拉伸成一片水平机翼，绕航向轴横滚到指定坡度角。</summary>
        private void UpdateWing(Transform wing, Vector3 origin, float heading, float bankAngle)
        {
            if (wing == null) { return; }

            wing.position = origin;
            wing.rotation = Quaternion.Euler(0f, heading, bankAngle);
            wing.localScale = new Vector3(WingLength, 0.05f, 0.4f);
        }

        /// <summary>把 Cube 拉伸成 A→B 的连线。</summary>
        private void UpdateBeam(Transform beam, Vector3 from, Vector3 to)
        {
            if (beam == null) { return; }

            Vector3 delta = to - from;
            float length = delta.magnitude;
            if (length < 0.01f)
            {
                beam.position = from;
                beam.localScale = Vector3.zero;
                return;
            }

            beam.position = from + delta * 0.5f;
            beam.rotation = Quaternion.LookRotation(delta, Vector3.up);
            beam.localScale = new Vector3(BeamThickness, BeamThickness, length);
        }

        private void LogStatusIfDue(float altitude, float headingErr, float bankErr, float climbErr)
        {
            if (!LogStatus) { return; }
            if (Time.time - _lastLogTime < LogInterval) { return; }
            _lastLogTime = Time.time;

            // 全部转成整数再拼接：避免依赖 Udon 里不确定的浮点格式化
            Debug.Log("[AI_Pilot] alt=" + Mathf.RoundToInt(altitude)
                + "/" + Mathf.RoundToInt(TargetAltitude)
                + " spd=" + Mathf.RoundToInt(DBG_Airspeed)
                + " pit=" + Mathf.RoundToInt(DBG_Pitch)
                + " clim=" + Mathf.RoundToInt(_actualClimb) + "/" + Mathf.RoundToInt(_desiredClimb)
                + " bank=" + Mathf.RoundToInt(_actualBank) + "/" + Mathf.RoundToInt(_desiredBank)
                + " hdg=" + Mathf.RoundToInt(headingErr)
                + " auth=" + Mathf.RoundToInt(DBG_Authority * 100)
                + " lim=" + Mathf.RoundToInt(DBG_LimitStrength * 100)
                + " aoa=" + Mathf.RoundToInt(DBG_AoA)
                + " thr=" + Mathf.RoundToInt(DBG_Throttle * 100)
                + " in=" + Mathf.RoundToInt(DBG_LastPitchInput * 100) + "/" + Mathf.RoundToInt(DBG_LastRollInput * 100)
                + (DBG_Inverted ? " INV" : ""));
        }

        /// <summary>统一开关所有可视化构件。</summary>
        public void SetVisualsActive(bool visible)
        {
            SetOneActive(Dbg_AltitudeMarker, visible);
            SetOneActive(Dbg_ClimbCmdBar, visible);
            SetOneActive(Dbg_ClimbActBar, visible);
            SetOneActive(Dbg_BankCmdWing, visible);
            SetOneActive(Dbg_BankActWing, visible);
            SetOneActive(Dbg_HeadingArrow, visible);
            SetOneActive(Dbg_WaypointBeam, visible);
        }

        private void SetOneActive(Transform target, bool visible)
        {
            if (target == null) { return; }
            target.gameObject.SetActive(visible);
        }
    }
}
