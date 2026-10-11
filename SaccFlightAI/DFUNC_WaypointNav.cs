// ============================================================================
//  DFUNC_WaypointNav.cs                              SaccFlightAI  v0.2.1
// ----------------------------------------------------------------------------
//  圆盘菜单上的「航路点导航」。玩家在飞机上启用后：
//    1. 自动飞向地图作者设定的**初始航路点**
//    2. 到达后依次飞过**航路点序列**（A→B→C…，作者自由增删）
//    3. 每段可单独设定：预定速度、最大过载、圆盘上其他功能的状态
//    4. 列表跑完 / 玩家抓杆抓油门 → 自动断开，把操纵交还玩家
//
//  ★ 本脚本**自带完整控制律**，不依赖任何其他插件。
//    它是给**普通玩家飞机**用的 —— 那种飞机上没有、也不该有 NPC 自动驾驶脚本。
//
//    v0.2.0 曾把控制托管给 AI_AltitudeHold，那是错的：AI_AltitudeHold 是给无人
//    NPC 飞机用的，普通飞机不会挂它。更糟的是当它被**禁用**时，
//    SendCustomEvent 仍然送得到（Udon 事件不受组件 enabled 影响），它会照常占住
//    JoystickOverridden 计数却永远不写操纵杆 —— 控制权被锁死，导航彻底失灵。
//    （同款坑见 docs/sacc/03：DFUNC_AltHold 的 GameObject 未激活时 FixedUpdate 不跑。）
//
//  航路点用**实体名字**指定：作者在场景里摆好空物体，把名字填进来即可；
//  脚本在 SFEXT_L_EntityStart 时用 GameObject.Find 解析一次并缓存坐标。
//  （GameObject.Find 在 UdonSharp 里可用 —— SaccEntity.cs:557 就在用。）
//
//  ── 控制通道：一个通道一个主人 ──
//  本脚本独占 JoystickOverride（俯仰 + 滚转）。油门优先交给载具自带的
//  DFUNC_Cruise；没接就自己写 ThrottleOverride。两条都不会和别的脚本打架。
//
//  ── 符号都是实测定的，不要凭推导改 ──
//  SaccAirVehicle 的 RotationInputs：x 正 = 低头；z 负 = 右滚。这两个符号
//  在本项目里各写错过一次，都是因为靠推理而不是看开环响应。
//  要动任何一个控制轴的符号，先把它加进日志、测一次开环、再定。
// ============================================================================

using UdonSharp;
using UnityEngine;
using VRC.SDKBase;
using VRC.Udon;
using SaccFlightAndVehicles;

namespace SaccFlightAI
{
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    public class DFUNC_WaypointNav : UdonSharpBehaviour
    {
        // ------------------------------------------------------------------
        // 接线（装配菜单自动填）
        // ------------------------------------------------------------------
        [Header("接线")]
        [Tooltip("同载具上的 SaccAirVehicle")]
        public UdonSharpBehaviour SAVControl;
        [Tooltip("同载具上的 SaccEntity")]
        public SaccEntity EntityControl;
        [Tooltip("圆盘上「本功能已开启」的高亮物体")]
        public GameObject Dial_Funcon;

        // ------------------------------------------------------------------
        // 航路点
        // ------------------------------------------------------------------
        [Header("★ 初始航路点（启用后先飞到这里；留空则直接进序列）")]
        [Tooltip("场景里作为初始航路点的实体名字")]
        public string InitialWaypointName = "";
        [Tooltip("飞向初始航路点时的预定速度（米/秒）")]
        public float InitialSpeed = 200f;
        [Tooltip("飞向初始航路点时的最大过载（G）")]
        public float InitialMaxG = 2f;

        [Header("★ 航路点序列（A→B→C…；自由增删。留空即只飞初始点）")]
        [Tooltip("每段的**目标**航路点实体名。第 0 段 = 初始点→WaypointNames[0]")]
        public string[] WaypointNames;
        [Tooltip("每段的预定速度（米/秒）。长度不足时沿用最后一项")]
        public float[] SegmentSpeed;
        [Tooltip("每段的最大过载（G）。长度不足时沿用最后一项")]
        public float[] SegmentMaxG;

        // ------------------------------------------------------------------
        // 联动其他功能
        // ------------------------------------------------------------------
        [Header("航段中要联动的其他功能（所有航段共用这份列表）")]
        [Tooltip("勾选「本段要开启」的功能。按 DFUNC 的 SetBoolOn / SetBoolOff 协议驱动")]
        public UdonSharpBehaviour[] LinkTargets;
        [Tooltip("行优先展平：第 s 段第 i 个功能的状态 = LinkStates[s * LinkTargets.Length + i]。\nUdon 不支持二维数组，所以摊平成一维。")]
        public bool[] LinkStates;
        [Tooltip("初始航段的联动状态（长度 = LinkTargets.Length）")]
        public bool[] InitialLinkStates;

        // ------------------------------------------------------------------
        // 速度控制（本脚本自带，**不用 DFUNC_Cruise**）
        // ------------------------------------------------------------------
        // 曾经把油门托管给 DFUNC_Cruise，结果是「引擎有音效但 HUD 无推力」。
        // 原因链：
        //   1. DFUNC_Cruise 的 FixedUpdate 有门条件 `if (func_active)`，
        //      而 func_active 只在 SetCruiseOn() 里、且当时 Piloting 为真时才置位。
        //   2. 一旦它没在跑，ThrottleOverride 就没人写、停在 0。
        //   3. SAV:1334/1376 是 `ThrottleInput = PlayerThrottle =
        //      Mathf.Min(ThrottleOverride, Fuel * LowFuelDivider)`
        //      —— 油门被覆盖时 PlayerThrottle **完全**由 ThrottleOverride 决定。
        //      ⇒ 0 油门 ⇒ 无推力，而引擎已经点着（所以有音效）。
        //
        // 顺带记一笔：L1334 那个 `Fuel * LowFuelDivider` 因子意味着
        // **燃料低于 LowFuel 时推力会被按比例压低，烧光则归零**，
        // 而引擎声照旧 —— 症状和上面一模一样。所以日志里带了 fuel。
        [Header("速度控制（自带积分环，油门归本脚本管）")]
        [Tooltip("载具上的 DFUNC_Cruise。**只用来确保它是关的**（避免两个脚本抢油门通道），可以不接")]
        public UdonSharpBehaviour CruiseControl;
        [Tooltip("速度环积分增益（每秒）。空速误差 × 本值 × dt 累加进油门")]
        public float SpeedIntegral = 0.02f;
        [Tooltip("接管时油门的起始值 0..1。一般不用改")]
        public float InitialThrottle = 0.6f;

        // ------------------------------------------------------------------
        // 控制律参数（本脚本自带）
        // ------------------------------------------------------------------
        [Header("高度环：高度误差 → 期望爬升率")]
        [Tooltip("误差多大就想要多快的爬升率。时间常数 ≈ 1 / 本值（秒）。\n0.3 → 3.3 秒，能在一个航段内基本消掉高度台阶；\n0.05 → 20 秒，飞完一整段才改掉三成，永远追不上航路点高度（曾经就是这个值）")]
        public float AltitudeToClimb = 0.3f;
        [Tooltip("期望爬升率上限（米/秒）")]
        public float MaxClimbRate = 60f;

        [Header("俯仰环：爬升率误差 → 俯仰（PD）")]
        [Tooltip("比例增益")]
        public float PitchGain = 0.08f;
        [Tooltip("误差微分的增益。它其实是爬升率的加速度，物理上最贴切，但差分噪声大")]
        public float PitchDamp = 0.02f;
        [Tooltip("★ 真实俯仰角速率阻尼（直接取 Rigidbody 的 q，不用差分）。\n无噪声、无相位滞后 —— 这是把响应做快的关键。\n符号已**实测**：抬头时 q 为负，与舵量同号，所以这里用「减」")]
        public float PitchRateDamp = 0.15f;
        [Tooltip("误差微分的低通滤波系数（0~1，越小越平滑）。有了角速率阻尼后可以调大，减少滞后")]
        public float DFilterAlpha = 0.5f;

        [Header("★ 转弯补偿：俯仰与滚转的联动")]
        [Tooltip("坡度造成的升力损失补回多少。0 = 不补（会在转弯时掉高度），1 = 全额补（要求 n = 1/cos φ）")]
        public float TurnCompGain = 1.0f;
        [Tooltip("★ 转弯补偿的上限。\n(1/cos φ − 1) 在大坡度时会爆掉：60° 是 1.0，70° 是 1.92，89° 是 191。\n不封顶的话坡度一大抬头指令就打满，飞机直接翻跟头 —— \n这正是「俯仰和滚转不联动」的真凶。")]
        public float MaxTurnComp = 0.6f;
        [Tooltip("俯仰权限下限。坡度 60° 时 cos=0.5 会把最大抬头量砍半，\n而恰恰是这时最需要拉起来。用这个下限保住权限（0.5 = 最多衰减到一半）")]
        public float MinPitchAuth = 0.5f;

        [Header("滚转环：坡度误差 → 滚转（PD）")]
        [Tooltip("航向误差 → 期望坡度（度误差 × 本值 = 度坡度）")]
        public float HeadingToBank = 1.5f;
        [Tooltip("坡度硬上限（度）。实际还受该段最大过载换算出的限制")]
        public float MaxBank = 70f;
        [Tooltip("比例增益")]
        public float RollGain = 0.035f;
        [Tooltip("误差微分的增益（坡度误差的导数）")]
        public float RollDamp = 0.01f;
        [Tooltip("★ 真实滚转角速率阻尼（直接取 Rigidbody 的 p）。\n符号已**实测**：右滚时 p 为正，而负舵量才是右滚 —— 两者**异号**，所以这里用「加」")]
        public float RollRateDamp = 0.08f;
        [Tooltip("高度误差大于此值时限制坡度（米）。\n高度差很大时先爬/降、少压坡度，避免「一边猛转一边猛掉」")]
        public float BankLimitAltitudeErr = 150f;

        [Header("★ 协调转弯（方向舵）")]
        [Tooltip("用方向舵让机头跟着转弯，消除侧滑。关掉的话偏航通道恒为 0（旧行为）")]
        public bool YawCoordination = true;
        [Tooltip("偏航角速率环增益：让实际偏航角速率 r 追上转弯要求的 g·tan φ / V")]
        public float YawRateGain = 0.6f;
        [Tooltip("侧滑修正增益：把机身系速度的横向分量压到 0（协调转弯的定义）")]
        public float SideslipGain = 0.05f;
        [Tooltip("方向舵权限上限。方向舵是辅助通道，不该抢主操纵的权限")]
        public float MaxYaw = 0.5f;

        [Header("包线保护")]
        [Tooltip("低于此空速时完全不给操纵权限（米/秒）")]
        public float StallSpeed = 25f;
        [Tooltip("达到此空速时权限全开（米/秒）")]
        public float FullAirspeed = 80f;
        [Tooltip("迎角上限（度）。达到此值时抬头权限收到 0")]
        public float AoALimiter = 15f;
        [Tooltip("过载上限（G）。达到此值时抬头权限收到 0")]
        public float GLimiter = 12f;

        // ------------------------------------------------------------------
        // 行为
        // ------------------------------------------------------------------
        [Header("行为")]
        [Tooltip("**水平**距离小于此值、且垂直误差也达标，才算到达（米）")]
        public float ArriveRadius = 150f;
        [Tooltip("到达还要求**垂直**误差小于此值（米）。\n曾经只看三维距离，结果高度还没到位就被判成到达、直接切下一段")]
        public float ArriveAltTolerance = 20f;
        [Tooltip("玩家抓杆 / 抓油门时自动断开（推荐开）")]
        public bool DisengageOnPlayerInput = true;

        [Header("调试")]
        [Tooltip("定期往控制台打一行状态")]
        public bool LogStatus = true;
        [Tooltip("日志间隔（秒）")]
        public float LogInterval = 1f;
        public bool DBG_Active;
        public int DBG_State;
        public int DBG_Index;

        // ------------------------------------------------------------------
        // 框架契约字段
        // ------------------------------------------------------------------
        // SaccEntity.TellDFUNCsLR() 启动时会往每个拨盘功能里写这两个
        //（SaccEntity.cs:1174-1183），用来告诉功能自己挂在哪个手柄的第几格。
        // 写不存在的字段在 Udon 里是**静默无效**的，所以缺了不会报错 ——
        // 但保持契约一致，将来要读"我在哪个手柄"时就不用回头补。
        [System.NonSerialized] public bool LeftDial = false;
        [System.NonSerialized] public int DialPosition = -999;

        // ------------------------------------------------------------------
        // 内部状态
        // ------------------------------------------------------------------
        private const int ST_IDLE = 0;
        private const int ST_TO_INITIAL = 1;
        private const int ST_FOLLOWING = 2;

        private int _state = ST_IDLE;
        private int _index;
        private Vector3 _initialPos;
        private bool _hasInitial;
        private Vector3[] _wpPos;
        private int _wpCount;
        private bool _active;
        private float _lastLogTime;
        private int _appliedLinkSeg = -2;

        private Rigidbody _rb;
        private bool _holdJoystick;
        private bool _holdThrottle;
        private float _throttleCmd;

        private float _lastClimbErr;
        private bool _hasLastClimb;
        private float _lastBankErr;
        private bool _hasLastBank;
        private float _dPitch;        // 滤波后的俯仰误差微分
        private float _dRoll;         // 滤波后的坡度误差微分
        private float _turnComp;      // 当前转弯补偿量
        private float _q;             // 机身俯仰角速率（绕右轴）
        private float _p;             // 机身滚转角速率（绕前轴）
        private float _r;             // 机身偏航角速率（绕上轴）
        private float _slip;          // 机身横向速度（协调转弯时要压到 0）
        private float _yawInput;      // 方向舵指令
        private float _rRequired;     // 转弯要求的偏航角速率
        private float _pitchAuth;     // 俯仰权限（含下限）

        private float _trimInput;
        private float _rollInput;
        private float _authority;
        private float _bankNow;
        private float _desiredBank;
        private float _headingErr;
        private float _desiredClimb;
        private float _worldClimb;
        private float _curTargetSpeed;
        private float _curMaxGBank;

        // ------------------------------------------------------------------
        // SaccEntity 扩展事件
        // ------------------------------------------------------------------

        public void SFEXT_L_EntityStart()
        {
            if (SAVControl != null)
            {
                _rb = (Rigidbody)SAVControl.GetProgramVariable("VehicleRigidbody");
            }

            // 解析初始航路点
            _hasInitial = false;
            if (!string.IsNullOrEmpty(InitialWaypointName))
            {
                GameObject go = GameObject.Find(InitialWaypointName);
                if (go != null) { _initialPos = go.transform.position; _hasInitial = true; }
                else { Debug.LogWarning("[DFUNC_WaypointNav] 找不到初始航路点: " + InitialWaypointName); }
            }

            // 解析航路点序列
            if (WaypointNames == null) { _wpCount = 0; _wpPos = new Vector3[0]; }
            else
            {
                _wpCount = WaypointNames.Length;
                _wpPos = new Vector3[_wpCount];
                for (int i = 0; i < _wpCount; i++)
                {
                    string n = WaypointNames[i];
                    if (string.IsNullOrEmpty(n)) { continue; }
                    GameObject go = GameObject.Find(n);
                    if (go != null) { _wpPos[i] = go.transform.position; }
                    else { Debug.LogWarning("[DFUNC_WaypointNav] 找不到航路点 " + i + ": " + n); }
                }
            }

            if (Dial_Funcon) { Dial_Funcon.SetActive(false); }
        }

        public void SFEXT_O_PilotEnter()
        {
            if (Dial_Funcon) { Dial_Funcon.SetActive(_active); }
        }

        public void SFEXT_O_PilotExit()
        {
            SetNavOff();
        }

        public void SFEXT_O_TakeOwnership()
        {
            if (Dial_Funcon) { Dial_Funcon.SetActive(_active); }
        }

        public void SFEXT_O_LoseOwnership()
        {
            SetNavOff();
        }

        public void SFEXT_G_Explode()
        {
            SetNavOff();
        }

        // ------------------------------------------------------------------
        // 玩家接管信号 —— 用框架自己的事件，不自己读按键
        //   SaccAirVehicle.cs:1029 "first frame you gripped joystick"
        //   SaccAirVehicle.cs:1125 throttle grabbed
        // ------------------------------------------------------------------

        public void SFEXT_O_JoystickGrabbed()
        {
            if (!DisengageOnPlayerInput || !_active) { return; }
            Debug.Log("[DFUNC_WaypointNav] 玩家抓住了操纵杆 —— 自动断开导航");
            SetNavOff();
        }

        public void SFEXT_O_ThrottleGrabbed()
        {
            if (!DisengageOnPlayerInput || !_active) { return; }
            Debug.Log("[DFUNC_WaypointNav] 玩家抓住了油门 —— 自动断开导航");
            SetNavOff();
        }

        // ------------------------------------------------------------------
        // 圆盘协议
        // ------------------------------------------------------------------

        public void DFUNC_Selected() { gameObject.SetActive(true); }

        public void DFUNC_Deselected() { }

        /// <summary>圆盘上按一下这个功能（键盘 / VR 都走这里）</summary>
        public void KeyboardInput()
        {
            if (_active) { SetNavOff(); } else { SetNavOn(); }
        }

        // 框架的布尔通道协议（DFUNC_ToggleBool 等也用同一套）
        public void SetBoolOn() { SetNavOn(); }
        public void SetBoolOff() { SetNavOff(); }

        // ------------------------------------------------------------------
        // 开关
        // ------------------------------------------------------------------

        public void SetNavOn()
        {
            if (_active) { return; }
            if (SAVControl == null) { return; }
            if (!_hasInitial && _wpCount == 0)
            {
                Debug.LogWarning("[DFUNC_WaypointNav] 没配任何航路点，无法启动");
                return;
            }
            if (_rb == null) { _rb = (Rigidbody)SAVControl.GetProgramVariable("VehicleRigidbody"); }
            if (_rb == null) { Debug.LogError("[DFUNC_WaypointNav] VehicleRigidbody 为空"); return; }
            if (!Networking.IsOwner(SAVControl.gameObject)) { return; }

            _active = true;
            _appliedLinkSeg = -2;
            _hasLastClimb = false;
            _hasLastBank = false;

            // 本脚本不依赖任何外部脚本，所以引擎也得自己保证是开的。
            // （AI_AltitudeHold 原来负责点火，现在它不参与。）
            SAVControl.SendCustomEvent("SFEXT_L_SetEngineOn");

            // ---- 接管操纵杆（本脚本独占：俯仰 + 滚转）----
            SAVControl.SetProgramVariable("JoystickOverridden",
                (int)SAVControl.GetProgramVariable("JoystickOverridden") + 1);
            _holdJoystick = true;

            // ---- 油门：**本脚本独占** ----
            // 先确保 DFUNC_Cruise 是关的：它开着的话两边都会写 ThrottleOverride，
            // 谁最后写谁赢，行为不可预测。
            if (CruiseControl != null)
            {
                CruiseControl.SendCustomEvent("SetCruiseOff");
            }
            SAVControl.SetProgramVariable("ThrottleOverridden",
                (int)SAVControl.GetProgramVariable("ThrottleOverridden") + 1);
            _holdThrottle = true;
            // 从当前实际油门起步，避免接管瞬间推力跳变
            float curThr = (float)SAVControl.GetProgramVariable("ThrottleInput");
            _throttleCmd = Mathf.Clamp01(curThr > 0.01f ? curThr : InitialThrottle);
            SAVControl.SetProgramVariable("ThrottleOverride", _throttleCmd);

            if (Dial_Funcon) { Dial_Funcon.SetActive(true); }
            EntityControl.SendEventToExtensions("SFEXT_O_WaypointNavOn");

            _state = _hasInitial ? ST_TO_INITIAL : ST_FOLLOWING;
            _index = 0;
            ApplySegmentConfig();

            DBG_Active = true;
            DBG_State = _state;
            DBG_Index = _index;
        }

        public void SetNavOff()
        {
            if (!_active) { return; }
            _active = false;
            _state = ST_IDLE;

            if (_holdJoystick && SAVControl != null)
            {
                _holdJoystick = false;
                SAVControl.SetProgramVariable("JoystickOverride", Vector3.zero);
                SAVControl.SetProgramVariable("JoystickOverridden",
                    Mathf.Max(0, (int)SAVControl.GetProgramVariable("JoystickOverridden") - 1));
            }
            if (_holdThrottle && SAVControl != null)
            {
                _holdThrottle = false;
                SAVControl.SetProgramVariable("ThrottleOverridden",
                    Mathf.Max(0, (int)SAVControl.GetProgramVariable("ThrottleOverridden") - 1));
            }

            if (Dial_Funcon) { Dial_Funcon.SetActive(false); }
            if (EntityControl != null) { EntityControl.SendEventToExtensions("SFEXT_O_WaypointNavOff"); }

            DBG_Active = false;
            DBG_State = _state;
        }

        // ------------------------------------------------------------------
        // 状态机 + 控制
        // ------------------------------------------------------------------

        private void FixedUpdate()
        {
            if (!_active || _rb == null) { return; }

            // ---- 航路点推进 ----
            Vector3 target = CurTarget();
            if (ArrivedAt(_rb.position, target))
            {
                if (_state == ST_TO_INITIAL) { _state = ST_FOLLOWING; _index = 0; _appliedLinkSeg = -2; }
                else { _index++; }
                ApplySegmentConfig();

                if (_state == ST_FOLLOWING && _index >= _wpCount)
                {
                    Debug.Log("[DFUNC_WaypointNav] 航路点全部飞完 —— 自动断开，交还玩家");
                    SetNavOff();
                    return;
                }
                target = CurTarget();
            }

            // ---- 本段的速度 / 坡度上限 ----
            _curTargetSpeed = (_state == ST_TO_INITIAL) ? InitialSpeed : SegSpeed(_index);
            float maxG = (_state == ST_TO_INITIAL) ? InitialMaxG : SegMaxG(_index);
            _curMaxGBank = MaxGBankLimit(maxG);

            // ---- 速度环：空速误差 → 油门（积分） ----
            // 纯积分：巡航控制本来就是"误差驱动油门"，不需要比例项，
            // 纯积分还能天然避免稳态误差。SpeedIntegral 决定收敛快慢。
            float spdErr = _curTargetSpeed - _rb.velocity.magnitude;
            _throttleCmd = Mathf.Clamp01(_throttleCmd + spdErr * SpeedIntegral * Time.fixedDeltaTime);
            SAVControl.SetProgramVariable("ThrottleOverride", _throttleCmd);

            // ---- 控制律 ----
            // 先算滚转（顺带得到当前坡度），俯仰通道要用它做转弯补偿
            ApplyRoll(target);
            ApplyPitch(target.y);
            ApplyYaw();

            SAVControl.SetProgramVariable("JoystickOverride",
                new Vector3(_trimInput, _yawInput, _rollInput));

            DBG_State = _state;
            DBG_Index = _index;
        }

        /// <summary>
        /// 到达判定：**水平**距离与**垂直**误差两个条件都满足才算到。
        ///
        /// 曾经只看三维距离 —— 飞机还在爬升/下降途中（只差垂直那一段）就被判成
        /// 到达、直接切下一段，于是永远到不了航路点设定的高度。
        /// </summary>
        private bool ArrivedAt(Vector3 pos, Vector3 target)
        {
            float dy = target.y - pos.y;
            Vector3 flat = target - pos;
            flat.y = 0f;
            if (flat.magnitude > ArriveRadius) { return false; }
            return Mathf.Abs(dy) <= ArriveAltTolerance;
        }

        private Vector3 CurTarget()
        {
            if (_state == ST_TO_INITIAL) { return _initialPos; }
            if (_index < _wpCount) { return _wpPos[_index]; }
            return (_rb != null) ? _rb.position : Vector3.zero;
        }

        // ==================================================================
        // 控制律（本脚本自带，不依赖任何外部插件）
        // ==================================================================

        private void ApplyPitch(float targetY)
        {
            Vector3 vel = _rb.velocity;
            float speed = vel.magnitude;
            if (speed < 1f) { _trimInput = 0f; _worldClimb = 0f; _turnComp = 0f; return; }

            Transform t = _rb.transform;

            // 真实机身角速率（绕右轴 = 俯仰），从 Rigidbody 直接取，不用差分
            _q = t.InverseTransformDirection(_rb.angularVelocity).x;

            // 爬升率取**世界系**垂直速度（机体系那个俯仰一大就与世界垂直分家）
            float climb = vel.y;
            _worldClimb = climb;

            // ---------- 外环：高度误差 → 期望爬升率 ----------
            float altErr = targetY - _rb.position.y;
            float desiredClimb = Mathf.Clamp(altErr * AltitudeToClimb, -MaxClimbRate, MaxClimbRate);
            _desiredClimb = desiredClimb;

            // ---------- ★ 转弯补偿：俯仰与滚转联动的关键 ----------
            // 坡度 φ 时升力被倾斜，垂直分量只剩 cos φ。要维持高度就得把升力
            // 拉到 1/cos φ 倍 —— 也就是额外正过载，对应额外抬头。
            // 不补这一项，每次压坡度都会先掉高度，高度环只能事后补救，
            // 表现出来就是"俯仰和滚转不联动"。
            float cosB = Mathf.Max(Mathf.Cos(Mathf.Abs(_bankNow) * Mathf.Deg2Rad), 0.2f);
            _turnComp = Mathf.Min(((1f / cosB) - 1f) * TurnCompGain, MaxTurnComp);

            // ---------- 内环：爬升率误差 → 俯仰（PD） ----------
            float climbErr = desiredClimb - climb;

            float rawD = 0f;
            if (_hasLastClimb) { rawD = (climbErr - _lastClimbErr) / Time.fixedDeltaTime; }
            _lastClimbErr = climbErr;
            _hasLastClimb = true;
            // 低通滤波：差分噪声大，滤掉之后才能把比例增益提上去换取响应速度
            _dPitch = Mathf.Lerp(_dPitch, rawD, DFilterAlpha);

            // 负号：RotationInputs.x **正 = 低头**（实测，见文件头）
            // 转弯补偿要的是**抬头**，所以是减。
            //
            // 阻尼项 `- q * PitchRateDamp`：q 与舵量**同号**（实测：抬头时 q<0），
            // 所以正在抬头（q<0）时这一项为正 —— 把抬头指令往回拉，即"接近目标就收手"。
            // 用真实角速率而不是误差差分：没有差分噪声，也没有相位滞后，
            // 因此可以同时把比例增益开大，响应就快了。
            float cmd = Mathf.Clamp(
                -(climbErr * PitchGain + _dPitch * PitchDamp)
                - _q * PitchRateDamp
                - _turnComp, -1f, 1f);

            // ---------- 包线保护：迎角 / 过载 ----------
            // 只在**抬头**方向限权。低头方向必须保留，否则深失速时无法推杆改出。
            float aoa = Mathf.Abs((float)SAVControl.GetProgramVariable("AngleOfAttack"));
            float vertGs = (float)SAVControl.GetProgramVariable("VertGs");
            float aoaStr = Mathf.Clamp(1f - aoa / Mathf.Max(1f, AoALimiter), 0f, 1f);
            float gStr = Mathf.Clamp(1f - vertGs / Mathf.Max(1f, GLimiter), 0f, 1f);
            if (cmd < 0f) { cmd *= Mathf.Min(aoaStr, gStr); }   // cmd<0 = 抬头方向

            // 低速限权
            _authority = Mathf.Clamp01((speed - StallSpeed) / Mathf.Max(1f, FullAirspeed - StallSpeed));
            cmd *= _authority;

            // ---------- 姿态投影：连续，无阈值 ----------
            // 机身 pitch 输入让速度沿 transform.up 变化；想让航迹抬起来就是想让
            // 速度往世界 up 走。指令 = 世界意图 × Dot(worldUp, bodyUp)。
            // Dot 从 +1 平滑走到 −1，倒扣时自动变号 —— 没有任何 ±90° 的跳变。
            //
            // ⚠️ 但不能让它把权限削得太狠：坡度 60° 时 cos = 0.5，最大抬头量只剩一半，
            // 而**恰恰是这时候最需要拉起来**（见上面转弯补偿为何存在）。
            // 所以保号、但给一个下限，MinPitchAuth = 0.5 表示最多衰减到一半。
            float proj = Vector3.Dot(Vector3.up, t.up);
            _pitchAuth = Mathf.Sign(proj) * Mathf.Max(Mathf.Abs(proj), MinPitchAuth);
            cmd *= _pitchAuth;

            _trimInput = cmd;
        }

        private void ApplyRoll(Vector3 target)
        {
            _rollInput = 0f;
            _bankNow = 0f;
            _desiredBank = 0f;
            _headingErr = 0f;

            Transform t = _rb.transform;

            // 真实机身角速率（绕前轴 = 滚转）
            _p = t.InverseTransformDirection(_rb.angularVelocity).z;

            // 当前坡度（连续，倒扣时给 ±180）。全用向量，不用欧拉角 ——
            // 包内 DFUNC_AltHold 的滚转读 eulerAngles.z，那只在偏航 ≈0/180 时正确。
            _bankNow = -Mathf.Atan2(
                Vector3.Dot(t.right, Vector3.up),
                Vector3.Dot(t.up, Vector3.up)) * Mathf.Rad2Deg;

            Vector3 toFlat = Vector3.ProjectOnPlane(target - _rb.position, Vector3.up);
            Vector3 fwdFlat = Vector3.ProjectOnPlane(t.forward, Vector3.up);
            if (toFlat.sqrMagnitude < 0.01f || fwdFlat.sqrMagnitude < 0.0001f) { return; }
            _headingErr = Vector3.SignedAngle(fwdFlat, toFlat, Vector3.up);

            float limit = Mathf.Min(MaxBank, Mathf.Max(0f, _curMaxGBank));

            // ★ 高度差很大时先别压大坡度 —— 一边猛转一边猛掉是"不联动"的另一面。
            //   坡度越大垂直升力越少，本来就在爬/降的时候就该先解决高度。
            float altErr = target.y - _rb.position.y;
            if (BankLimitAltitudeErr > 1f)
            {
                float k = Mathf.Clamp01(1f - Mathf.Abs(altErr) / BankLimitAltitudeErr);
                limit *= Mathf.Lerp(0.25f, 1f, k);
            }

            _desiredBank = Mathf.Clamp(_headingErr * HeadingToBank, -limit, limit);

            float bankErr = Mathf.DeltaAngle(_bankNow, _desiredBank);
            float rawD = 0f;
            if (_hasLastBank) { rawD = (bankErr - _lastBankErr) / Time.fixedDeltaTime; }
            _lastBankErr = bankErr;
            _hasLastBank = true;
            _dRoll = Mathf.Lerp(_dRoll, rawD, DFilterAlpha);   // 同样低通

            // 负号：RotationInputs.z **负 = 右滚**（实测，见文件头）。
            // 曾用正号，飞机从 0° 一路滚到 173° 倒扣 —— 因为靠推导定号而定反了。
            //
            // 阻尼项 `+ p * RollRateDamp`：p 与舵量**异号**（实测：右滚时 p>0，而右滚要负舵量），
            // 所以正在右滚（p>0）时这一项为正 —— 把右滚指令往回拉，即"接近目标就收手"。
            float roll = Mathf.Clamp(
                -(bankErr * RollGain + _dRoll * RollDamp)
                + _p * RollRateDamp, -1f, 1f);
            roll *= _authority;

            // ⚠️ 这里**刻意不做** Dot(worldUp, bodyUp) 投影 —— 与俯仰相反。
            // 俯仰输入绕机身**右**轴，改的是世界垂直速度分量，垂直姿态下权限真归零；
            // 但滚转输入绕机身**前**轴，改的是坡度，**任何姿态下都有效**。
            // 一度把俯仰那套投影照搬过来，结果刀锋姿态下滚转权限被削没 → 回不了正 →
            // 俯仰权限同时归零 → 一路俯冲掉到 -10000 m。
            _rollInput = roll;
        }

        /// <summary>
        /// 协调转弯的方向舵。
        ///
        /// 转弯时水平升力分量把航迹弯过来，速率是 ω = g·tan φ / V。
        /// **机头必须以同样的速率转**，否则机头指向和航迹分家 = 侧滑，
        /// 表现为"机身斜着蹭过去"，既费阻力又难看。方向舵就是干这个的。
        ///
        /// 两条误差合起来驱动：
        ///   ① 角速率环：让实际偏航角速率 r 追上 g·tan φ / V
        ///   ② 侧滑环：把机身系速度的横向分量压到 0（这就是"协调"的定义）
        ///
        /// ── 符号依据（注意：**不是裸推导**）──
        /// Unity 左手系里绕某轴正向旋转会让另外两轴按 X→Y→Z→X 轮转。
        /// 这条规律用**两个实测点**验证过：
        ///   绕 X 正转 → Y(上) 转向 Z(前) → 机头下压 ✅ 与实测"x>0=低头"吻合
        ///   绕 Z 正转 → X(右) 转向 Y(上) → 右翼上扬 = 左滚 ✅ 与实测"z>0=左滚"吻合
        /// 所以绕 Y 正转 → Z(前) 转向 X(右) → **机头右偏**，即 y>0 = 右偏航。
        /// r 取自同一根轴，符号一致；右坡度时 tan φ > 0，要求右偏，也对得上。
        ///
        /// ⚠️ 如果实测发现方向反了（飞机转弯时机头朝外偏），把 YawRateGain 和
        ///    SideslipGain 同时取负即可 —— 看日志里的 yaw= / r= / slip= 一眼可辨。
        /// </summary>
        private void ApplyYaw()
        {
            _yawInput = 0f;
            _r = 0f;
            _slip = 0f;
            _rRequired = 0f;
            if (!YawCoordination) { return; }

            Transform t = _rb.transform;
            Vector3 localVel = t.InverseTransformDirection(_rb.velocity);

            _r = t.InverseTransformDirection(_rb.angularVelocity).y;   // 偏航角速率
            _slip = localVel.x;                                         // 机体横向速度

            float speed = localVel.magnitude;
            if (speed < 1f) { return; }

            // 转弯要求的偏航角速率：ω = g·tan φ / V
            float bankRad = _bankNow * Mathf.Deg2Rad;
            _rRequired = 9.81f * Mathf.Tan(bankRad) / speed;

            float yaw = (_rRequired - _r) * YawRateGain + _slip * SideslipGain;
            yaw = Mathf.Clamp(yaw, -MaxYaw, MaxYaw);
            _yawInput = yaw * _authority;
        }

        /// <summary>
        /// 最大过载 → 坡度上限。
        /// 水平定常转弯：升力的垂直分量抵消重力 ⇒ n = 1 / cos(bank)
        /// ⇒ bank = acos(1 / n)。物理换算，不是经验系数。
        /// </summary>
        public float MaxGBankLimit(float maxG)
        {
            if (maxG <= 1f) { return 0f; }
            float c = 1f / maxG;
            if (c > 1f) { c = 1f; }
            return Mathf.Acos(c) * Mathf.Rad2Deg;
        }

        private float SegSpeed(int i)
        {
            if (SegmentSpeed == null || SegmentSpeed.Length == 0) { return InitialSpeed; }
            if (i >= SegmentSpeed.Length) { return SegmentSpeed[SegmentSpeed.Length - 1]; }
            return SegmentSpeed[i];
        }

        private float SegMaxG(int i)
        {
            if (SegmentMaxG == null || SegmentMaxG.Length == 0) { return InitialMaxG; }
            if (i >= SegmentMaxG.Length) { return SegmentMaxG[SegmentMaxG.Length - 1]; }
            return SegmentMaxG[i];
        }

        /// <summary>把当前段的「其他功能状态」施加下去</summary>
        private void ApplySegmentConfig()
        {
            if (LinkTargets == null || LinkTargets.Length == 0) { return; }
            int n = LinkTargets.Length;

            bool[] src;
            int row;
            if (_state == ST_TO_INITIAL) { src = InitialLinkStates; row = -1; }
            else { src = LinkStates; row = _index; }

            int key = (_state == ST_TO_INITIAL) ? -1 : _index;
            if (key == _appliedLinkSeg) { return; }
            _appliedLinkSeg = key;

            for (int i = 0; i < n; i++)
            {
                UdonSharpBehaviour t = LinkTargets[i];
                if (t == null) { continue; }

                bool want = false;
                if (src != null)
                {
                    int at = (row < 0) ? i : (row * n + i);
                    if (at >= 0 && at < src.Length) { want = src[at]; }
                }

                if (want) { t.SendCustomEvent("SetBoolOn"); }
                else { t.SendCustomEvent("SetBoolOff"); }
            }
        }

        // ------------------------------------------------------------------

        private void Update()
        {
            if (!LogStatus || !_active || _rb == null) { return; }
            if (Time.time - _lastLogTime < LogInterval) { return; }
            _lastLogTime = Time.time;

            Vector3 target = CurTarget();
            Vector3 flat = target - _rb.position;
            flat.y = 0f;
            Debug.Log("[DFUNC_WaypointNav] state=" + _state + " idx=" + _index + "/" + _wpCount
                + " dist=" + Mathf.RoundToInt(flat.magnitude)
                + " dAlt=" + Mathf.RoundToInt(target.y - _rb.position.y)
                + " alt=" + Mathf.RoundToInt(_rb.position.y)
                + " climb=" + Mathf.RoundToInt(_worldClimb) + "/" + Mathf.RoundToInt(_desiredClimb)
                + " spd=" + Mathf.RoundToInt(_rb.velocity.magnitude) + "/" + Mathf.RoundToInt(_curTargetSpeed)
                + " thr=" + Mathf.RoundToInt(_throttleCmd * 100)
                + " bank=" + Mathf.RoundToInt(_bankNow) + "/" + Mathf.RoundToInt(_desiredBank)
                + " hdg=" + Mathf.RoundToInt(_headingErr)
                + " trim=" + Mathf.RoundToInt(_trimInput * 100)
                + " roll=" + Mathf.RoundToInt(_rollInput * 100)
                + " tc=" + Mathf.RoundToInt(_turnComp * 100)
                + " q=" + _q.ToString("F2") + " p=" + _p.ToString("F2") + " r=" + _r.ToString("F2")
                + " yaw=" + Mathf.RoundToInt(_yawInput * 100)
                + " slip=" + _slip.ToString("F1") + "/" + _rRequired.ToString("F2")
                + " auth=" + _pitchAuth.ToString("F2")
                + " fuel=" + Mathf.RoundToInt((float)SAVControl.GetProgramVariable("Fuel"))
                + " vs=" + Mathf.RoundToInt(_rb.velocity.y));
        }
    }
}
