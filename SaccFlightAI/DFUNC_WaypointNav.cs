// SaccFlightAI v0.4.0 — 全向三维航路点自动飞行与无人 NPC 巡航系统。
// 基于全三维 L1 向量制导 + 倾侧转弯（BTT）法向过载/角速率串级控制律。
// 启动时自动读取 SaccAirVehicle 气动参数归一化基准增益，兼容各类固定翼载具。
// 支持 Fly-By 折角提前切弯、Fly-Over 严格过门、近距死区防绕圈重进近、循环航线与无人弹射自主飞行。
// Sacc 1.8.1 输入约定（实测验证）：x 负抬头/正低头、y 正右偏航、z 负右滚/正左滚。

using UdonSharp;
using UnityEngine;
using VRC.SDKBase;
using SaccFlightAndVehicles;

namespace SaccFlightAI
{
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    [DefaultExecutionOrder(-10)]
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
        [Tooltip("载具上的 DFUNC_Cruise（接管前确保关闭，避免油门冲突）")]
        public UdonSharpBehaviour CruiseControl;
        [Tooltip("可选：载具上的 DFUNC_Brake（无人模式下解除地面刹车并用于陡降超速减速）")]
        public UdonSharpBehaviour BrakeControl;
        [Tooltip("可选：载具上的 DFUNC_Gear（无人弹射升空后自动收起落架）")]
        public UdonSharpBehaviour GearControl;

        // ------------------------------------------------------------------
        // 航线与循环
        // ------------------------------------------------------------------
        [Header("逐航路点配置：在对应对象的 WaypointSettings 上编辑")]
        public WaypointSettings InitialWaypoint;
        public WaypointSettings[] Waypoints;
        [Tooltip("飞完最后一个航路点后无缝回到第一个有效航点循环巡航")]
        public bool LoopRoute = false;

        // ------------------------------------------------------------------
        // 模式与无人 NPC 自主起飞
        // ------------------------------------------------------------------
        [Header("飞行风格与无人 NPC 模式")]
        [Tooltip("0 = 战斗机全向 3D BTT（允许大坡度/越顶/高空倒扣 Split-S）；1 = 平稳正飞（限制坡度，适合运输/客机）")]
        public int FlightStyle = 0;
        [Tooltip("开启后作为无人 NPC 载具自动弹射升空并按航线巡航（锁定玩家操纵，重生后自动重飞）")]
        public bool UnmannedNPCMode = false;
        [Tooltip("无人模式下场景启动后延迟弹射起飞的秒数")]
        public float AutoStartDelay = 2f;
        [Tooltip("无人模式弹射初速（米/秒）")]
        public float LaunchSpeed = 180f;
        [Tooltip("无人弹射后无敌保护秒数（防止 Sacc 速度突变伤害判据秒杀载具）")]
        public float LaunchInvincibleTime = 5f;
        [Tooltip("无人模式下被击毁重生或重置后是否自动重新点火升空")]
        public bool AutoRestartOnRespawn = true;
        [Tooltip("玩家座舱 AP 模式下，玩家抓杆 / 抓油门时自动断开（无人模式下忽略）")]
        public bool DisengageOnPlayerInput = true;

        // ------------------------------------------------------------------
        // 通用气动自适应与三维制导调参
        // ------------------------------------------------------------------
        [Header("载具气动自适应")]
        [Tooltip("启动时自动读取 SaccAirVehicle 的三轴力矩/阻尼/推力并归一化增益")]
        public bool AutoAdaptVehicleGains = true;
        [Tooltip("俯仰响应倍率（微调内环灵敏度）")]
        public float PitchResponseScale = 1f;
        [Tooltip("滚转响应倍率（微调内环灵敏度）")]
        public float RollResponseScale = 1f;
        [Tooltip("偏航协调倍率")]
        public float YawResponseScale = 1f;

        [Header("三维 L1 向量制导与转弯控制")]
        [Tooltip("速度向量转向角速度增益（1/秒）：越大转弯越果断")]
        public float VectorGuidanceGain = 0.65f;
        [Tooltip("三维航段前视时间（秒）")]
        public float LookAheadTime = 3.5f;
        [Tooltip("最小前视距离（米）")]
        public float MinimumLookAhead = 180f;
        [Tooltip("前视距离相对转弯半径的下限倍数")]
        public float LookAheadTurnRadii = 0.85f;
        [Tooltip("平稳正飞模式下的最大坡度（度）；战斗机全向模式仅在平面规划时参考此值")]
        public float MaxBank = 75f;
        [Tooltip("未单独开启 SpecifyMaxG 时导航使用的最大安全机动过载（G）")]
        public float DefaultMaxG = 6f;
        [Tooltip("平稳正飞模式下最小正向升力过载（G），避免负 G 倒扣")]
        public float MinTransportG = 0.25f;
        [Tooltip("最低安全改出高度（地形/海平面以上米数），触发防撞地保护")]
        public float MinSafeAltitude = 120f;

        [Header("三轴内环基准参数（自动归一化前以 SF-1 为基准）")]
        public float PitchGGain = 0.14f;
        public float PitchQFeedforward = 0.25f;
        public float PitchRateDamp = 0.25f;
        public float PitchIntegralGain = 0.08f;
        public float RollGain = 0.018f;
        public float RollRateDamp = 0.09f;
        public bool YawCoordination = true;
        public float YawRateGain = 0.6f;
        public float SideslipGain = 0.05f;
        public float MaxYaw = 0.5f;

        [Header("指定攻角模式（WaypointSettings.SpecifyAoA 开启时）")]
        public float AoAGain = 0.1f;
        public float AoAIntegralGain = 0.015f;
        public float AoARateDamp = 0.025f;
        public float AoATargetSlewRate = 5f;
        public float GSoftBand = 0.5f;

        [Header("速度与能量保护")]
        public float SpeedProportional = 0.04f;
        public float SpeedIntegral = 0.03f;
        public float InitialThrottle = 0.65f;
        [Tooltip("陡降且油门归零后仍超目标空速此阈值时，施加可归还的空气阻力辅助控速")]
        public bool EnableDiveAirbrake = true;
        public float OverspeedAirbrakeBand = 15f;
        public float StallSpeed = 25f;
        public float FullAirspeed = 80f;

        [Header("航点捕获与防死锁重进近")]
        [Tooltip("默认水平捕获半径（米）；单点 CustomArriveRadius > 0 时优先用单点设置")]
        public float ArriveRadius = 150f;
        [Tooltip("默认垂直高度容差（米）；大俯仰航段会自动向三维等半径球过渡")]
        public float ArriveAltTolerance = 50f;
        [Tooltip("严格过门（FlyOver）错过进入死区后自动拉远重进近的最大次数；0 = 无限重试")]
        public int MaxReattackAttempts = 3;

        [Header("调试与状态遥测")]
        public bool LogStatus = true;
        public float LogInterval = 1f;
        public bool DBG_Active;
        public int DBG_State;
        public int DBG_Index;
        public bool DBG_AoAEnabled, DBG_MaxGEnabled;
        public float DBG_AoA, DBG_TargetAoA, DBG_G;
        public bool DBG_Reattacking;
        public float DBG_DesiredG, DBG_RollErr, DBG_Airbrake;

        // ------------------------------------------------------------------
        // 旧版名字航线兼容字段（保留用于迁移，Inspector 隐藏）
        // ------------------------------------------------------------------
        [HideInInspector] public string InitialWaypointName = "";
        [HideInInspector] public float InitialSpeed = 200f;
        [HideInInspector] public float InitialMaxG = 2f;
        [HideInInspector] public string[] WaypointNames;
        [HideInInspector] public float[] SegmentSpeed;
        [HideInInspector] public float[] SegmentMaxG;
        [HideInInspector] public UdonSharpBehaviour[] LinkTargets;
        [HideInInspector] public bool[] LinkStates;
        [HideInInspector] public bool[] InitialLinkStates;

        // SaccEntity.TellDFUNCsLR() 契约字段
        [System.NonSerialized] public bool LeftDial = false;
        [System.NonSerialized] public int DialPosition = -999;

        // ------------------------------------------------------------------
        // 内部状态
        // ------------------------------------------------------------------
        private const int ST_IDLE = 0;
        private const int ST_TO_INITIAL = 1;
        private const int ST_FOLLOWING = 2;

        private const int STYLE_FIGHTER_3D = 0;
        private const int STYLE_SMOOTH_TRANSPORT = 1;

        private int _state = ST_IDLE;
        private int _index;
        private Vector3 _initialPos;
        private bool _hasInitial;
        private Vector3[] _wpPos;
        private bool[] _wpValid;
        private int _wpCount;
        private bool _usePointReferences;
        private WaypointSettings _point;

        private bool _active;
        private bool _selected;
        private bool _triggerLastFrame;
        private bool _inVR;
        private bool _exploded;
        private bool _launchPending;
        private int _appliedLinkSeg = -2;
        private float _lastLogTime;

        private Rigidbody _rb;
        private Vector3 _legStart, _previousPosition;
        private Vector3 _levelUp = Vector3.up;
        private float _turnLatchSign = 1f;
        private float _rollLatchSign = 1f;

        // 重进近（Anti-Orbit）状态
        private bool _reattacking;
        private Vector3 _reattackDir = Vector3.forward;
        private float _reattackTargetDist;
        private int _reattackAttempts;

        // 通道租约记录（严格成对增减）
        private bool _holdJoystick;
        private bool _holdThrottle;
        private bool _holdKeepAwake;
        private bool _holdBrakeDisable;
        private bool _holdDisableStick;
        private bool _holdDisableThrottle;
        private bool _holdPreventEngine;
        private float _appliedExtraDrag;

        // 控制律内部状态
        private float _throttleCmd;
        private float _pitchIntegral;
        private float _aoaTarget, _aoaIntegral, _lastAoA, _aoaDerivative;
        private bool _aoaEnabled, _gEnabled, _previousAoAEnabled, _hasLastAoA;
        private float _maxG, _curTargetSpeed;

        // 自动校准后的有效增益与载具包线参数
        private bool _calibrated;
        private float _effPitchGGain, _effPitchQFF, _effPitchRateDamp, _effPitchIGain;
        private float _effRollGain, _effRollRateDamp;
        private float _effYawRateGain, _effSideslipGain;
        private float _effSpeedP, _effSpeedI;
        private float _vehicleThrottleStr = 20f;
        private float _vehicleMaxAoAPitch = 25f;
        private float _vehicleMaxGs = 40f;
        private float _vehicleSeaLevel = -10f;
        private float _vehicleAirbrakeStr = 4f;
        private float _stallGuardSpeed = 65f;

        // 遥测中间量
        private float _trimInput, _rollInput, _yawInput, _authority;
        private float _q, _p, _r, _slip, _qReq, _rReq;
        private float _desiredG, _rollErrDeg, _etaDeg;
        private float _groundFloorY;

        // ------------------------------------------------------------------
        // SaccEntity 扩展事件
        // ------------------------------------------------------------------

        public void SFEXT_L_EntityStart()
        {
            if (SAVControl != null)
            {
                _rb = (Rigidbody)SAVControl.GetProgramVariable("VehicleRigidbody");
            }
            if (EntityControl != null)
            {
                _inVR = EntityControl.InVR;
            }
            if (_rb == null && EntityControl != null)
            {
                _rb = EntityControl.GetComponent<Rigidbody>();
            }

            RefreshWaypoints();
            CalibrateFromVehicle();

            if (Dial_Funcon != null) { Dial_Funcon.SetActive(false); }

            if (UnmannedNPCMode && SAVControl != null && Networking.IsOwner(SAVControl.gameObject))
            {
                ScheduleUnmannedLaunch(Mathf.Max(0.1f, AutoStartDelay));
            }
        }

        public void SFEXT_O_PilotEnter()
        {
            if (EntityControl != null) { _inVR = EntityControl.InVR; }
            if (Dial_Funcon != null) { Dial_Funcon.SetActive(_active); }
        }

        public void SFEXT_O_PilotExit()
        {
            _selected = false;
            _triggerLastFrame = false;
            if (!UnmannedNPCMode) { SetNavOff(); }
        }

        public void SFEXT_O_TakeOwnership()
        {
            if (Dial_Funcon != null) { Dial_Funcon.SetActive(_active); }
            if (UnmannedNPCMode && !_active && !_exploded && !_launchPending && SAVControl != null && Networking.IsOwner(SAVControl.gameObject))
            {
                ScheduleUnmannedLaunch(0.5f);
            }
        }

        public void SFEXT_O_LoseOwnership()
        {
            _launchPending = false;
            SetNavOff();
        }

        public void SFEXT_G_Explode()
        {
            _exploded = true;
            _launchPending = false;
            SetNavOff();
        }

        public void SFEXT_G_ReAppear()
        {
            _exploded = false;
            SetNavOff();
            if (UnmannedNPCMode && AutoRestartOnRespawn && SAVControl != null && Networking.IsOwner(SAVControl.gameObject))
            {
                ScheduleUnmannedLaunch(0.35f);
            }
        }

        public void SFEXT_G_RespawnButton()
        {
            _exploded = false;
            SetNavOff();
            if (UnmannedNPCMode && AutoRestartOnRespawn && SAVControl != null && Networking.IsOwner(SAVControl.gameObject))
            {
                ScheduleUnmannedLaunch(0.35f);
            }
        }

        public void SFEXT_O_JoystickGrabbed()
        {
            if (UnmannedNPCMode || !DisengageOnPlayerInput || !_active) { return; }
            Debug.Log("[DFUNC_WaypointNav] 玩家抓住了操纵杆 —— 自动断开导航");
            SetNavOff();
        }

        public void SFEXT_O_ThrottleGrabbed()
        {
            if (UnmannedNPCMode || !DisengageOnPlayerInput || !_active) { return; }
            Debug.Log("[DFUNC_WaypointNav] 玩家抓住了油门 —— 自动断开导航");
            SetNavOff();
        }

        // ------------------------------------------------------------------
        // 圆盘协议与外部调用入口
        // ------------------------------------------------------------------

        public void DFUNC_Selected()
        {
            gameObject.SetActive(true);
            _selected = true;
            _triggerLastFrame = true;
        }

        public void DFUNC_Deselected()
        {
            _selected = false;
            _triggerLastFrame = false;
        }

        public void KeyboardInput()
        {
            if (UnmannedNPCMode) { return; }
            if (_active) { SetNavOff(); } else { SetNavOn(); }
        }

        public void SetBoolOn() { SetNavOn(); }
        public void SetBoolOff() { SetNavOff(); }

        private void ScheduleUnmannedLaunch(float delay)
        {
            if (_launchPending) { return; }
            _launchPending = true;
            SendCustomEventDelayedSeconds(nameof(DelayedUnmannedLaunch), Mathf.Max(0.05f, delay));
        }

        public void DelayedUnmannedLaunch()
        {
            _launchPending = false;
            if (!UnmannedNPCMode || _active || _exploded) { return; }
            LaunchUnmanned();
        }

        public void LaunchUnmanned()
        {
            if (_active || _exploded || SAVControl == null || EntityControl == null) { return; }
            if (!Networking.IsOwner(SAVControl.gameObject)) { return; }
            if (_rb == null) { _rb = (Rigidbody)SAVControl.GetProgramVariable("VehicleRigidbody"); }
            if (_rb == null) { _rb = EntityControl.GetComponent<Rigidbody>(); }
            if (_rb == null) { Debug.LogError("[DFUNC_WaypointNav] VehicleRigidbody 为空，无法弹射起飞"); return; }

            gameObject.SetActive(true);
            _rb.isKinematic = false;
            _rb.constraints = RigidbodyConstraints.None;
            _rb.angularVelocity = Vector3.zero;
            _rb.WakeUp();

            if (LaunchInvincibleTime > 0f)
            {
                EntityControl.SetInvincibleFor(LaunchInvincibleTime);
            }

            SAVControl.SendCustomEvent("SFEXT_O_TakeOwnership");
            SAVControl.SetProgramVariable("Asleep", false);

            float spd = Mathf.Max(40f, LaunchSpeed);
            Vector3 launchVel = _rb.transform.forward * spd;
            _rb.velocity = launchVel;
            SAVControl.SetProgramVariable("CurrentVel", launchVel);
            SAVControl.SetProgramVariable("LastFrameVel", launchVel);
            SAVControl.SetProgramVariable("AirVel", launchVel);
            SAVControl.SetProgramVariable("AirSpeed", spd);

            SetNavOn();

            if (GearControl != null && _active)
            {
                GearControl.SendCustomEvent("SetGearUp");
            }
        }

        // ------------------------------------------------------------------
        // 航点加载与气动参数自适应标定
        // ------------------------------------------------------------------

        public void RefreshWaypoints()
        {
            _hasInitial = InitialWaypoint != null;
            if (_hasInitial) { _initialPos = InitialWaypoint.transform.position; }
            else if (!string.IsNullOrEmpty(InitialWaypointName))
            {
                GameObject go = GameObject.Find(InitialWaypointName);
                if (go != null) { _initialPos = go.transform.position; _hasInitial = true; }
                else { Debug.LogWarning("[WaypointNav] 找不到初始航点：" + InitialWaypointName); }
            }

            _usePointReferences = Waypoints != null && Waypoints.Length > 0;
            _wpCount = _usePointReferences ? Waypoints.Length : (WaypointNames == null ? 0 : WaypointNames.Length);
            _wpPos = new Vector3[_wpCount];
            _wpValid = new bool[_wpCount];
            for (int i = 0; i < _wpCount; i++)
            {
                GameObject go = null;
                if (_usePointReferences)
                {
                    if (Waypoints[i] != null) { go = Waypoints[i].gameObject; }
                }
                else if (WaypointNames != null && i < WaypointNames.Length && !string.IsNullOrEmpty(WaypointNames[i]))
                {
                    go = GameObject.Find(WaypointNames[i]);
                }
                if (go != null)
                {
                    _wpPos[i] = go.transform.position;
                    _wpValid[i] = true;
                }
                else
                {
                    Debug.LogWarning("[WaypointNav] 跳过不存在的航点：" + i);
                }
            }
        }

        private float ReadSAVFloat(string name, float fallback)
        {
            if (SAVControl == null) { return fallback; }
            object v = SAVControl.GetProgramVariable(name);
            if (v == null) { return fallback; }
            return (float)v;
        }

        public void CalibrateFromVehicle()
        {
            float pitchScale = 1f;
            float rollScale = 1f;
            float yawScale = 1f;
            float speedScale = 1f;

            if (SAVControl != null)
            {
                _vehicleThrottleStr = Mathf.Max(2f, ReadSAVFloat("ThrottleStrength", 20f));
                _vehicleMaxAoAPitch = Mathf.Clamp(ReadSAVFloat("MaxAngleOfAttackPitch", 25f), 8f, 60f);
                _vehicleMaxGs = Mathf.Max(2f, ReadSAVFloat("MaxGs", 40f));
                _vehicleSeaLevel = ReadSAVFloat("SeaLevel", -10f);

                float pStr = Mathf.Max(0.2f, ReadSAVFloat("PitchStrength", 5f));
                float rStr = Mathf.Max(5f, ReadSAVFloat("RollStrength", 450f));
                float yStr = Mathf.Max(0.2f, ReadSAVFloat("YawStrength", 3f));

                float leverArm = 1f;
                object pmObj = SAVControl.GetProgramVariable("PitchMoment");
                if (pmObj != null && _rb != null)
                {
                    Transform pm = (Transform)pmObj;
                    if (pm != null)
                    {
                        float arm = Mathf.Abs(_rb.transform.InverseTransformPoint(pm.position).z);
                        if (arm > 0.25f) { leverArm = arm; }
                    }
                }
                // SF-1 基准：PitchStrength=5, RollStrength=450, YawStrength=3, ThrottleStrength=20
                if (AutoAdaptVehicleGains)
                {
                    // PitchMoment 为空时直接施加力矩，非空时按力臂放大（SF-1 典型力臂约 2~3m）
                    float refPitchEff = pmObj != null ? 10f : 5f;
                    pitchScale = Mathf.Clamp(refPitchEff / Mathf.Max(0.5f, pStr * leverArm), 0.35f, 3.0f);
                    rollScale = Mathf.Clamp(450f / rStr, 0.35f, 3.0f);
                    yawScale = Mathf.Clamp(3f / yStr, 0.35f, 3.0f);
                    speedScale = Mathf.Clamp(20f / _vehicleThrottleStr, 0.35f, 3.0f);
                }
            }

            if (BrakeControl != null)
            {
                object abObj = BrakeControl.GetProgramVariable("AirbrakeStrength");
                if (abObj != null) { _vehicleAirbrakeStr = Mathf.Max(0.5f, (float)abObj); }
            }

            float pUser = Mathf.Max(0.1f, PitchResponseScale) * pitchScale;
            float rUser = Mathf.Max(0.1f, RollResponseScale) * rollScale;
            float yUser = Mathf.Max(0.1f, YawResponseScale) * yawScale;

            _effPitchGGain = PitchGGain * pUser;
            _effPitchQFF = PitchQFeedforward * pUser;
            _effPitchRateDamp = PitchRateDamp * pUser;
            _effPitchIGain = PitchIntegralGain * pUser;

            _effRollGain = RollGain * rUser;
            _effRollRateDamp = RollRateDamp * rUser;

            _effYawRateGain = YawRateGain * yUser;
            _effSideslipGain = SideslipGain * yUser;

            _effSpeedP = SpeedProportional * speedScale;
            _effSpeedI = SpeedIntegral * speedScale;

            _stallGuardSpeed = Mathf.Max(FullAirspeed * 0.8f, StallSpeed * 2.2f);
            _calibrated = true;
        }

        // ------------------------------------------------------------------
        // 开关与租约管理
        // ------------------------------------------------------------------

        public void SetNavOn()
        {
            if (_active || _exploded) { return; }
            if (SAVControl == null || EntityControl == null) { return; }

            if (!_calibrated) { CalibrateFromVehicle(); }
            RefreshWaypoints();

            if (!_hasInitial && _wpCount == 0)
            {
                Debug.LogWarning("[DFUNC_WaypointNav] 没配任何航路点，无法启动");
                return;
            }
            if (_rb == null) { _rb = (Rigidbody)SAVControl.GetProgramVariable("VehicleRigidbody"); }
            if (_rb == null) { Debug.LogError("[DFUNC_WaypointNav] VehicleRigidbody 为空"); return; }
            if (!Networking.IsOwner(SAVControl.gameObject)) { return; }

            if (CruiseControl != null) { CruiseControl.SendCustomEvent("SetCruiseOff"); }
            if ((int)SAVControl.GetProgramVariable("JoystickOverridden") != 0 ||
                (int)SAVControl.GetProgramVariable("ThrottleOverridden") != 0)
            {
                return;
            }

            _index = 0;
            if (!_hasInitial && !FindValidPoint()) { return; }

            gameObject.SetActive(true);
            _legStart = _rb.position;
            _previousPosition = _rb.position;
            _reattacking = false;
            _reattackAttempts = 0;
            _pitchIntegral = 0f;
            _aoaIntegral = 0f;
            _previousAoAEnabled = false;
            _hasLastAoA = false;
            _aoaDerivative = 0f;

            _levelUp = Vector3.ProjectOnPlane(Vector3.up, _rb.transform.forward);
            if (_levelUp.sqrMagnitude < 0.01f) { _levelUp = _rb.transform.up; }
            _levelUp.Normalize();

            _active = true;
            _appliedLinkSeg = -2;

            SAVControl.SendCustomEvent("SetEngineOn");
            SAVControl.SendCustomEvent("SFEXT_L_SetEngineOn");
            AcquireControlLeases();

            if (Dial_Funcon != null) { Dial_Funcon.SetActive(true); }
            EntityControl.SendEventToExtensions("SFEXT_O_WaypointNavOn");

            _state = _hasInitial ? ST_TO_INITIAL : ST_FOLLOWING;
            ApplySegmentConfig();

            DBG_Active = true;
            DBG_State = _state;
            DBG_Index = _index;
            DBG_Reattacking = false;
        }

        public void SetNavOff()
        {
            if (!_active)
            {
                ReleaseControlLeases();
                return;
            }
            _active = false;
            _state = ST_IDLE;
            _reattacking = false;

            ReleaseControlLeases();

            if (Dial_Funcon != null) { Dial_Funcon.SetActive(false); }
            if (EntityControl != null) { EntityControl.SendEventToExtensions("SFEXT_O_WaypointNavOff"); }

            DBG_Active = false;
            DBG_State = _state;
            DBG_Reattacking = false;
            DBG_Airbrake = 0f;
        }

        private void AcquireControlLeases()
        {
            if (SAVControl == null) { return; }

            if (!_holdJoystick)
            {
                SAVControl.SetProgramVariable("JoystickOverridden",
                    (int)SAVControl.GetProgramVariable("JoystickOverridden") + 1);
                _holdJoystick = true;
            }
            if (!_holdThrottle)
            {
                SAVControl.SetProgramVariable("ThrottleOverridden",
                    (int)SAVControl.GetProgramVariable("ThrottleOverridden") + 1);
                _holdThrottle = true;
                float curThr = ReadSAVFloat("ThrottleInput", 0f);
                _throttleCmd = Mathf.Clamp01(curThr > 0.01f ? curThr : InitialThrottle);
                SAVControl.SetProgramVariable("ThrottleOverride", _throttleCmd);
            }

            if (UnmannedNPCMode)
            {
                if (!_holdKeepAwake)
                {
                    SAVControl.SetProgramVariable("KeepAwake",
                        (int)SAVControl.GetProgramVariable("KeepAwake") + 1);
                    _holdKeepAwake = true;
                }
                if (!_holdDisableStick)
                {
                    SAVControl.SetProgramVariable("DisableJoystickControl",
                        (int)SAVControl.GetProgramVariable("DisableJoystickControl") + 1);
                    _holdDisableStick = true;
                }
                if (!_holdDisableThrottle)
                {
                    SAVControl.SetProgramVariable("DisableThrottleControl",
                        (int)SAVControl.GetProgramVariable("DisableThrottleControl") + 1);
                    _holdDisableThrottle = true;
                }
                if (!_holdPreventEngine)
                {
                    SAVControl.SetProgramVariable("PreventEngineToggle",
                        (int)SAVControl.GetProgramVariable("PreventEngineToggle") + 1);
                    _holdPreventEngine = true;
                }
                if (BrakeControl != null && !_holdBrakeDisable)
                {
                    BrakeControl.SetProgramVariable("DisableGroundBrake",
                        (int)BrakeControl.GetProgramVariable("DisableGroundBrake") + 1);
                    _holdBrakeDisable = true;
                }
            }
        }

        private void ReleaseControlLeases()
        {
            if (SAVControl != null)
            {
                if (_appliedExtraDrag != 0f)
                {
                    SAVControl.SetProgramVariable("ExtraDrag",
                        Mathf.Max(0f, ReadSAVFloat("ExtraDrag", 1f) - _appliedExtraDrag));
                    _appliedExtraDrag = 0f;
                }
                if (_holdJoystick)
                {
                    _holdJoystick = false;
                    int remaining = Mathf.Max(0, (int)SAVControl.GetProgramVariable("JoystickOverridden") - 1);
                    SAVControl.SetProgramVariable("JoystickOverridden", remaining);
                    if (remaining == 0) { SAVControl.SetProgramVariable("JoystickOverride", Vector3.zero); }
                }
                if (_holdThrottle)
                {
                    _holdThrottle = false;
                    SAVControl.SetProgramVariable("ThrottleOverridden",
                        Mathf.Max(0, (int)SAVControl.GetProgramVariable("ThrottleOverridden") - 1));
                }
                if (_holdKeepAwake)
                {
                    _holdKeepAwake = false;
                    SAVControl.SetProgramVariable("KeepAwake",
                        Mathf.Max(0, (int)SAVControl.GetProgramVariable("KeepAwake") - 1));
                }
                if (_holdDisableStick)
                {
                    _holdDisableStick = false;
                    SAVControl.SetProgramVariable("DisableJoystickControl",
                        Mathf.Max(0, (int)SAVControl.GetProgramVariable("DisableJoystickControl") - 1));
                }
                if (_holdDisableThrottle)
                {
                    _holdDisableThrottle = false;
                    SAVControl.SetProgramVariable("DisableThrottleControl",
                        Mathf.Max(0, (int)SAVControl.GetProgramVariable("DisableThrottleControl") - 1));
                }
                if (_holdPreventEngine)
                {
                    _holdPreventEngine = false;
                    SAVControl.SetProgramVariable("PreventEngineToggle",
                        Mathf.Max(0, (int)SAVControl.GetProgramVariable("PreventEngineToggle") - 1));
                }
            }
            if (BrakeControl != null && _holdBrakeDisable)
            {
                _holdBrakeDisable = false;
                BrakeControl.SetProgramVariable("DisableGroundBrake",
                    Mathf.Max(0, (int)BrakeControl.GetProgramVariable("DisableGroundBrake") - 1));
            }
        }

        // ------------------------------------------------------------------
        // 状态机与主控制循环
        // ------------------------------------------------------------------

        private void Update()
        {
            if (!UnmannedNPCMode && _selected && _inVR)
            {
                float trigger = LeftDial
                    ? Input.GetAxisRaw("Oculus_CrossPlatform_PrimaryIndexTrigger")
                    : Input.GetAxisRaw("Oculus_CrossPlatform_SecondaryIndexTrigger");
                if (trigger > 0.75f)
                {
                    if (!_triggerLastFrame) { KeyboardInput(); }
                    _triggerLastFrame = true;
                }
                else
                {
                    _triggerLastFrame = false;
                }
            }

            if (!LogStatus || !_active || _rb == null) { return; }
            if (Time.time - _lastLogTime < LogInterval) { return; }
            _lastLogTime = Time.time;

            Vector3 target = CurTarget();
            float dist3 = Vector3.Distance(_rb.position, target);
            Debug.Log("[DFUNC_WaypointNav] st=" + _state + " idx=" + _index + "/" + _wpCount
                + " dist=" + Mathf.RoundToInt(dist3)
                + " dAlt=" + Mathf.RoundToInt(target.y - _rb.position.y)
                + " alt=" + Mathf.RoundToInt(_rb.position.y)
                + " spd=" + Mathf.RoundToInt(_rb.velocity.magnitude) + "/" + Mathf.RoundToInt(_curTargetSpeed)
                + " thr=" + Mathf.RoundToInt(_throttleCmd * 100)
                + " brk=" + _appliedExtraDrag.ToString("F2")
                + " eta=" + Mathf.RoundToInt(_etaDeg)
                + " rErr=" + Mathf.RoundToInt(_rollErrDeg)
                + " G=" + DBG_G.ToString("F2") + "/" + _desiredG.ToString("F2")
                + " aoa=" + DBG_AoA.ToString("F1")
                + " reatk=" + _reattacking + "(" + _reattackAttempts + ")"
                + " in=(" + _trimInput.ToString("F2") + "," + _yawInput.ToString("F2") + "," + _rollInput.ToString("F2") + ")");
        }

        private void FixedUpdate()
        {
            if (!_active || _rb == null || SAVControl == null) { return; }

            if (!Networking.IsOwner(SAVControl.gameObject) ||
                (int)SAVControl.GetProgramVariable("JoystickOverridden") != 1 ||
                (int)SAVControl.GetProgramVariable("ThrottleOverridden") != 1)
            {
                SetNavOff();
                return;
            }

            if (!_calibrated) { CalibrateFromVehicle(); }

            // ---- 1. 当前航点配置与速度读取 ----
            RefreshActiveSettings();
            float airspeed = ReadSAVFloat("AirSpeed", _rb.velocity.magnitude);
            _authority = Mathf.Clamp01((airspeed - StallSpeed) / Mathf.Max(1f, FullAirspeed - StallSpeed));

            // ---- 2. 航路点推进（含 Fly-By 提前切弯与防死锁重进近） ----
            Vector3 target = CurTarget();
            bool hasNext = HasNextWaypoint();
            bool strictFlyOver = (_point != null && _point.FlyOver) || !hasNext;
            float rH = (_point != null && _point.CustomArriveRadius > 0f) ? _point.CustomArriveRadius : ArriveRadius;
            float availTurnG = _gEnabled ? Mathf.Max(1.2f, _maxG) : Mathf.Min(DefaultMaxG, 4.5f);
            float turnRadius = EstimateTurnRadius(Mathf.Max(airspeed, 40f), availTurnG);

            bool shouldAdvance = Reached(_previousPosition, _rb.position, target);

            if (!shouldAdvance && !strictFlyOver && hasNext)
            {
                Vector3 nextPos = PeekNextTargetPos();
                float turnLead = ComputeTurnLead(_legStart, target, nextPos, airspeed, availTurnG);
                Vector3 legVec = target - _legStart;
                float legLen = legVec.magnitude;
                float along = legLen > 1f ? Vector3.Dot(_rb.position - _legStart, legVec / legLen) : 0f;
                float gate = Mathf.Max(rH, turnLead);
                if (Vector3.Distance(_rb.position, target) <= gate && along >= legLen - gate)
                {
                    shouldAdvance = true;
                }
            }

            if (shouldAdvance)
            {
                if (!AdvanceWaypoint(target)) { return; }
                RefreshActiveSettings();
                target = CurTarget();
                hasNext = HasNextWaypoint();
                strictFlyOver = (_point != null && _point.FlyOver) || !hasNext;
                rH = (_point != null && _point.CustomArriveRadius > 0f) ? _point.CustomArriveRadius : ArriveRadius;
            }
            _previousPosition = _rb.position;

            // ---- 3. 近距死区 Anti-Orbit 检测与引导点计算 ----
            Vector3 vel = _rb.velocity;
            float speed = vel.magnitude;
            Vector3 vHat = speed > 10f ? (vel / speed) : _rb.transform.forward;

            UpdateTerrainFloor();
            float reattackDist = Mathf.Max(turnRadius * 1.65f, rH * 2.5f);

            if (_reattacking)
            {
                float distNow = Vector3.Distance(_rb.position, target);
                if (distNow >= reattackDist * 0.95f)
                {
                    _reattacking = false;
                    _legStart = _rb.position;
                }
            }
            else if (strictFlyOver && speed > FullAirspeed * 0.6f)
            {
                Vector3 toTgt = target - _rb.position;
                float distNow = toTgt.magnitude;
                float deadzoneR = Mathf.Max(rH * 1.1f, turnRadius * 1.15f);
                if (distNow > 1f && distNow < deadzoneR)
                {
                    float ang = Vector3.Angle(vHat, toTgt / distNow);
                    if (ang > 80f)
                    {
                        _reattackAttempts++;
                        if (MaxReattackAttempts > 0 && _reattackAttempts > MaxReattackAttempts)
                        {
                            Debug.LogWarning("[DFUNC_WaypointNav] 严格过点 " + _index + " 重进近超限，跳过进入下一点");
                            if (!AdvanceWaypoint(target)) { return; }
                            RefreshActiveSettings();
                            target = CurTarget();
                        }
                        else
                        {
                            Vector3 outDir = Vector3.ProjectOnPlane(_rb.position - target, Vector3.up);
                            if (outDir.sqrMagnitude < 1f) { outDir = Vector3.ProjectOnPlane(vHat, Vector3.up); }
                            if (outDir.sqrMagnitude < 0.01f) { outDir = Vector3.forward; }
                            _reattackDir = outDir.normalized;
                            _reattackTargetDist = reattackDist;
                            _reattacking = true;
                        }
                    }
                }
            }

            DBG_Reattacking = _reattacking;
            Vector3 aimPoint = _reattacking
                ? (target + _reattackDir * _reattackTargetDist)
                : GuidancePoint(target);
            if (_reattacking)
            {
                aimPoint.y = Mathf.Max(target.y, _groundFloorY + MinSafeAltitude + 40f);
            }

            // ---- 4. 能量速度环（PI + 重力爬升前馈 + 可归还陡降减速） ----
            ApplySpeedControl(airspeed, vHat);

            // ---- 5. 全三维 BTT 向量制导与三轴内环控制 ----
            Apply3DGuidanceAndAxes(aimPoint, vel, speed, vHat, airspeed);

            SAVControl.SetProgramVariable("JoystickOverride",
                new Vector3(_trimInput, _yawInput, _rollInput));

            DBG_State = _state;
            DBG_Index = _index;
        }

        private void RefreshActiveSettings()
        {
            _curTargetSpeed = _point != null ? Mathf.Max(0f, _point.Speed) :
                ((_state == ST_TO_INITIAL) ? InitialSpeed : SegSpeed(_index));
            _gEnabled = _point != null && _point.SpecifyMaxG;
            _aoaEnabled = _point != null && _point.SpecifyAoA;
            _maxG = _gEnabled ? Mathf.Max(1.05f, _point.MaxG) : 0f;
            if (_aoaEnabled && !_previousAoAEnabled)
            {
                _aoaTarget = ReadAoA();
                _aoaIntegral = 0f;
                _hasLastAoA = false;
                _aoaDerivative = 0f;
            }
            _previousAoAEnabled = _aoaEnabled;
            DBG_AoAEnabled = _aoaEnabled;
            DBG_MaxGEnabled = _gEnabled;
        }

        private bool AdvanceWaypoint(Vector3 reachedTarget)
        {
            _legStart = reachedTarget;
            _reattacking = false;
            _reattackAttempts = 0;

            if (_state == ST_TO_INITIAL)
            {
                _state = ST_FOLLOWING;
                _index = 0;
                _appliedLinkSeg = -2;
            }
            else
            {
                _index++;
            }

            if (_state == ST_FOLLOWING && !FindValidPoint())
            {
                if (LoopRoute)
                {
                    _index = 0;
                    _appliedLinkSeg = -2;
                    if (_hasInitial)
                    {
                        _state = ST_TO_INITIAL;
                    }
                    else if (!FindValidPoint())
                    {
                        SetNavOff();
                        return false;
                    }
                }
                else
                {
                    Debug.Log("[DFUNC_WaypointNav] 航路点全部飞完 —— 自动断开，交还控制");
                    SetNavOff();
                    return false;
                }
            }

            ApplySegmentConfig();
            return true;
        }

        private bool FindValidPoint()
        {
            while (_index < _wpCount && !_wpValid[_index]) { _index++; }
            return _index < _wpCount;
        }

        private int FindFirstValidFrom(int startIdx)
        {
            for (int i = Mathf.Max(0, startIdx); i < _wpCount; i++)
            {
                if (_wpValid[i]) { return i; }
            }
            return -1;
        }

        private bool HasNextWaypoint()
        {
            if (_state == ST_TO_INITIAL)
            {
                return FindFirstValidFrom(0) >= 0;
            }
            if (FindFirstValidFrom(_index + 1) >= 0) { return true; }
            return LoopRoute && (_hasInitial || FindFirstValidFrom(0) >= 0);
        }

        private Vector3 PeekNextTargetPos()
        {
            if (_state == ST_TO_INITIAL)
            {
                int first = FindFirstValidFrom(0);
                if (first >= 0) { return GetWaypointPos(first); }
            }
            else
            {
                int next = FindFirstValidFrom(_index + 1);
                if (next >= 0) { return GetWaypointPos(next); }
                if (LoopRoute)
                {
                    if (_hasInitial) { return _initialPos; }
                    int first = FindFirstValidFrom(0);
                    if (first >= 0) { return GetWaypointPos(first); }
                }
            }
            return CurTarget();
        }

        private Vector3 GetWaypointPos(int idx)
        {
            if (_usePointReferences && idx >= 0 && idx < _wpCount && Waypoints[idx] != null)
            {
                return Waypoints[idx].transform.position;
            }
            if (idx >= 0 && idx < _wpCount) { return _wpPos[idx]; }
            return Vector3.zero;
        }

        private Vector3 CurTarget()
        {
            if (_point != null) { return _point.transform.position; }
            if (_state == ST_TO_INITIAL) { return _initialPos; }
            if (_index >= 0 && _index < _wpCount) { return _wpPos[_index]; }
            return (_rb != null) ? _rb.position : Vector3.zero;
        }

        // ------------------------------------------------------------------
        // 三维几何与切弯计算（公开供编辑器测试与 Gizmo 预览调用）
        // ------------------------------------------------------------------

        public float EstimateTurnRadius(float speed, float maxG)
        {
            float gLat = 9.81f * Mathf.Sqrt(Mathf.Max(0.25f, maxG * maxG - 1f));
            return Mathf.Clamp((speed * speed) / Mathf.Max(2f, gLat), 80f, 2500f);
        }

        public Vector3 GuidancePoint(Vector3 target)
        {
            Vector3 pos = _rb != null ? _rb.position : transform.position;
            Vector3 vel = _rb != null ? _rb.velocity : Vector3.forward * 150f;
            Vector3 leg = target - _legStart;
            float length = leg.magnitude;
            if (length < 1f) { return target; }

            Vector3 direction = leg / length;
            float along = Vector3.Dot(pos - _legStart, direction);
            float speed = vel.magnitude;
            float look = Mathf.Max(MinimumLookAhead, speed * LookAheadTime);
            float planG = _gEnabled ? Mathf.Max(1.2f, _maxG) : Mathf.Min(DefaultMaxG, 3.5f);
            float radius = EstimateTurnRadius(Mathf.Max(speed, 40f), planG);
            look = Mathf.Max(look, radius * Mathf.Max(0f, LookAheadTurnRadii));

            return _legStart + direction * Mathf.Clamp(along + look, 0f, length);
        }

        public float ComputeTurnLead(Vector3 prevTarget, Vector3 curTarget, Vector3 nextTarget, float speed, float maxG)
        {
            Vector3 inVec = curTarget - prevTarget;
            Vector3 outVec = nextTarget - curTarget;
            float inLen = inVec.magnitude;
            float outLen = outVec.magnitude;
            if (inLen < 1f || outLen < 1f) { return 0f; }

            float cosAng = Mathf.Clamp(Vector3.Dot(inVec / inLen, outVec / outLen), -0.98f, 1f);
            float cornerRad = Mathf.Acos(cosAng);
            if (cornerRad < 0.05f) { return 0f; }

            float planG = Mathf.Clamp(maxG, 1.3f, 4.5f);
            float radius = EstimateTurnRadius(Mathf.Max(speed, 40f), planG);
            float lead = radius * Mathf.Tan(Mathf.Min(cornerRad * 0.5f, 1.15f));
            float maxLegLead = Mathf.Min(inLen * 0.42f, outLen * 0.42f);
            return Mathf.Clamp(lead, 0f, Mathf.Min(maxLegLead, radius * 1.4f));
        }

        public bool Reached(Vector3 previous, Vector3 current, Vector3 target)
        {
            Vector3 delta = current - previous;
            float fraction = delta.sqrMagnitude > 0.0001f
                ? Mathf.Clamp01(Vector3.Dot(target - previous, delta) / delta.sqrMagnitude)
                : 1f;
            Vector3 nearest = Vector3.Lerp(previous, current, fraction);
            Vector3 diff = target - nearest;

            float rH = (_point != null && _point.CustomArriveRadius > 0f) ? _point.CustomArriveRadius : ArriveRadius;
            float rV = (_point != null && _point.CustomAltTolerance > 0f) ? _point.CustomAltTolerance : ArriveAltTolerance;
            rH = Mathf.Max(1f, rH);
            rV = Mathf.Max(1f, rV);

            Vector3 leg = target - _legStart;
            float steep = leg.sqrMagnitude > 1f ? Mathf.Abs(leg.y) / leg.magnitude : 0f;
            float effV = Mathf.Lerp(rV, rH, steep);
            if (_aoaEnabled) { effV = Mathf.Max(effV, rH * 3f); }

            float flatSq = diff.x * diff.x + diff.z * diff.z;
            float norm = flatSq / (rH * rH) + (diff.y * diff.y) / (effV * effV);
            return norm <= 1f;
        }

        public float MaxGBankLimit(float maxG)
        {
            if (maxG <= 1f) { return 0f; }
            float c = Mathf.Clamp01(1f / maxG);
            return Mathf.Acos(c) * Mathf.Rad2Deg;
        }

        // ------------------------------------------------------------------
        // 速度与能量保护环
        // ------------------------------------------------------------------

        private void ApplySpeedControl(float airspeed, Vector3 vHat)
        {
            float spdErr = _curTargetSpeed - airspeed;
            // 重力沿飞行航迹的切向阻力前馈（爬升加推力、俯冲收油门）
            float gravPitchFF = (9.81f * vHat.y) / Mathf.Max(4f, _vehicleThrottleStr);
            float pTerm = spdErr * _effSpeedP;
            float iNext = Mathf.Clamp(_throttleCmd + spdErr * _effSpeedI * Time.fixedDeltaTime, 0f, 1f);
            float rawThr = iNext + pTerm + gravPitchFF;
            if ((rawThr > 0f && rawThr < 1f) || (spdErr * (_throttleCmd - 0.5f) < 0f))
            {
                _throttleCmd = iNext;
            }
            float finalThr = Mathf.Clamp01(_throttleCmd + pTerm + gravPitchFF);
            SAVControl.SetProgramVariable("ThrottleOverride", finalThr);

            // 陡降超速可逆阻力辅助
            float wantExtraDrag = 0f;
            if (EnableDiveAirbrake && finalThr < 0.05f && airspeed > _curTargetSpeed + OverspeedAirbrakeBand)
            {
                float over = airspeed - (_curTargetSpeed + OverspeedAirbrakeBand);
                float frac = Mathf.Clamp01(over / Mathf.Max(10f, OverspeedAirbrakeBand * 2f));
                wantExtraDrag = _vehicleAirbrakeStr * frac;
            }
            if (Mathf.Abs(wantExtraDrag - _appliedExtraDrag) > 0.001f)
            {
                float curExtra = ReadSAVFloat("ExtraDrag", 1f);
                float updated = Mathf.Max(0f, curExtra - _appliedExtraDrag + wantExtraDrag);
                SAVControl.SetProgramVariable("ExtraDrag", updated);
                _appliedExtraDrag = wantExtraDrag;
            }
            DBG_Airbrake = _appliedExtraDrag;
        }

        // ------------------------------------------------------------------
        // 全三维 BTT 向量制导与三轴控制律
        // ------------------------------------------------------------------

        private float ReadAoA()
        {
            return ReadSAVFloat("AngleOfAttackPitch", 0f) + ReadSAVFloat("ZeroLiftAoA", 0f);
        }

        private void UpdateTerrainFloor()
        {
            _groundFloorY = _vehicleSeaLevel;
            if (_rb == null) { return; }
            RaycastHit hit;
            if (Physics.Raycast(_rb.position, Vector3.down, out hit, 1500f, 2065, QueryTriggerInteraction.Ignore))
            {
                if (hit.point.y > _groundFloorY) { _groundFloorY = hit.point.y; }
            }
        }

        private void Apply3DGuidanceAndAxes(Vector3 aimPoint, Vector3 vel, float speed, Vector3 vHat, float airspeed)
        {
            Transform t = _rb.transform;
            Vector3 pos = _rb.position;

            // 机体系真实角速率（已对照 SaccAirVehicle.cs 实测标定符号）
            // _q: 负=抬头, _r: 正=右偏, _p: 正=左滚 / 负=右滚
            Vector3 omegaLocal = t.InverseTransformDirection(_rb.angularVelocity);
            _q = omegaLocal.x;
            _r = omegaLocal.y;
            _p = omegaLocal.z;

            Vector3 airVel = (Vector3)SAVControl.GetProgramVariable("AirVel");
            Vector3 localAirVel = t.InverseTransformDirection(airVel);
            _slip = localAirVel.x;

            float aoaPitch = ReadSAVFloat("AngleOfAttackPitch", 0f);
            float zeroLift = ReadSAVFloat("ZeroLiftAoA", 0f);
            float geoAoA = aoaPitch + zeroLift;
            float gs = ReadSAVFloat("VertGs", 1f);
            DBG_AoA = geoAoA;
            DBG_G = gs;

            // 1. 期望三维速度转向向量
            Vector3 toAim = aimPoint - pos;
            float toAimDist = toAim.magnitude;
            Vector3 uAim = toAimDist > 0.5f ? (toAim / toAimDist) : t.forward;

            float eta = Vector3.Angle(vHat, uAim) * Mathf.Deg2Rad;
            _etaDeg = eta * Mathf.Rad2Deg;

            Vector3 turnAxis = Vector3.Cross(vHat, uAim);
            float axisSq = turnAxis.sqrMagnitude;
            if (axisSq < 1e-4f)
            {
                if (eta < 0.1f)
                {
                    turnAxis = Vector3.zero;
                }
                else
                {
                    // 180° 正后方奇点：高空正后下方优先 Split-S，其余保持锁定盘旋方向避免左右摆动
                    if (FlightStyle == STYLE_FIGHTER_3D && aimPoint.y < pos.y - 120f && pos.y > _groundFloorY + MinSafeAltitude + 350f)
                    {
                        turnAxis = -t.right;
                    }
                    else
                    {
                        turnAxis = Vector3.up * _turnLatchSign;
                    }
                }
            }
            else
            {
                turnAxis /= Mathf.Sqrt(axisSq);
                if (Mathf.Abs(turnAxis.y) > 0.25f) { _turnLatchSign = turnAxis.y > 0f ? 1f : -1f; }
            }

            Vector3 omegaDes = turnAxis * (eta * Mathf.Max(0.1f, VectorGuidanceGain));
            Vector3 aTurn = Vector3.Cross(omegaDes, vHat * Mathf.Max(speed, 30f));

            Vector3 gVec = new Vector3(0f, -9.81f, 0f);
            Vector3 gPerp = gVec - Vector3.Dot(gVec, vHat) * vHat;
            Vector3 aLiftReq = aTurn - gPerp;

            // 2. 有效过载包线计算（含动态防撞地底线）
            float availMaxG = _gEnabled
                ? Mathf.Max(1.05f, _maxG)
                : Mathf.Min(Mathf.Max(1.5f, DefaultMaxG), _vehicleMaxGs * 0.8f);
            // 低速时限制不可能达成的超高过载需求，避免大攻角失速
            float aeroCapG = Mathf.Clamp(0.8f + (airspeed / Mathf.Max(40f, FullAirspeed)) * 2.5f, 1.2f, availMaxG);
            if (!_gEnabled) { availMaxG = Mathf.Min(availMaxG, aeroCapG); }

            // 防撞地底线（CFIT Protection，含滚转改平提前量）
            float vDown = Mathf.Max(0f, -vel.y);
            float pullCap = Mathf.Max(9.81f, (availMaxG - 1f) * 9.81f);
            float minFloor = _groundFloorY + MinSafeAltitude + (vDown * vDown) / (2f * pullCap) + vDown * 1.2f;
            bool floorActive = pos.y < minFloor + 100f;
            if (floorActive)
            {
                float urgency = Mathf.Clamp01((minFloor + 100f - pos.y) / 100f);
                float minUpAccel = Mathf.Lerp(9.81f * 1.15f, Mathf.Min(availMaxG, 5.5f) * 9.81f, urgency);
                if (aLiftReq.y < minUpAccel)
                {
                    aLiftReq.y = minUpAccel;
                }
                if (urgency > 0.25f)
                {
                    float horizKeep = Mathf.Clamp01(1f - (urgency - 0.25f) / 0.65f);
                    aLiftReq.x *= horizKeep;
                    aLiftReq.z *= horizKeep;
                }
            }

            // 3. 平稳正飞模式约束（限制坡度且禁止倒扣）
            if (FlightStyle == STYLE_SMOOTH_TRANSPORT && !floorActive)
            {
                float minUp = 9.81f * Mathf.Clamp(MinTransportG, 0.1f, 0.9f);
                if (aLiftReq.y < minUp) { aLiftReq.y = minUp; }
                float maxLat = aLiftReq.y * Mathf.Tan(Mathf.Clamp(MaxBank, 5f, 82f) * Mathf.Deg2Rad);
                float latMag = Mathf.Sqrt(aLiftReq.x * aLiftReq.x + aLiftReq.z * aLiftReq.z);
                if (latMag > maxLat && latMag > 0.001f)
                {
                    float s = maxLat / latMag;
                    aLiftReq.x *= s;
                    aLiftReq.z *= s;
                }
            }

            // 过载幅值硬限幅
            float maxLiftAccel = availMaxG * 9.81f;
            float liftMag = aLiftReq.magnitude;
            if (liftMag > maxLiftAccel && liftMag > 0.001f)
            {
                aLiftReq *= (maxLiftAccel / liftMag);
            }

            // 4. 由限幅后的总升力向量反解实际可达航迹角速度及机体系前馈
            Vector3 aNetPerp = aLiftReq + gPerp;
            Vector3 omegaReq = Vector3.Cross(vHat, aNetPerp) / Mathf.Max(20f, speed);
            _qReq = Vector3.Dot(omegaReq, t.right);
            _rReq = _aoaEnabled ? 0f : Vector3.Dot(omegaReq, t.up);

            // 5. 滚转内环：将机身 +Y 对准期望升力平面
            Vector3 refUp = Mathf.Abs(t.forward.y) < 0.9f
                ? Vector3.ProjectOnPlane(Vector3.up, t.forward)
                : Vector3.ProjectOnPlane(_levelUp, t.forward);
            if (refUp.sqrMagnitude < 0.0001f) { refUp = t.up; }
            refUp.Normalize();
            _levelUp = refUp;

            Vector3 desiredUp;
            if (_aoaEnabled)
            {
                // 攻角模式下俯仰由攻角独占，滚转仅按水平航向误差做正飞坡度转向
                float desBank = 0f;
                if (Mathf.Abs(t.forward.y) < 0.7f)
                {
                    Vector3 flatAim = Vector3.ProjectOnPlane(aimPoint - pos, Vector3.up);
                    Vector3 flatVel = Vector3.ProjectOnPlane(vHat, Vector3.up);
                    if (flatAim.sqrMagnitude > 1f && flatVel.sqrMagnitude > 0.04f)
                    {
                        float hdgErr = Vector3.SignedAngle(flatVel, flatAim, Vector3.up);
                        float bankCap = Mathf.Clamp(MaxBank, 15f, 60f);
                        desBank = Mathf.Clamp(hdgErr * 1.5f, -bankCap, bankCap);
                    }
                }
                desiredUp = (Quaternion.AngleAxis(-desBank, t.forward) * refUp).normalized;
            }
            else
            {
                // 小偏角轻微下压时保持正飞基准，避免近 0G 处期望升力方向翻转引发滚转抖动
                Vector3 rollSource = aLiftReq;
                if (eta < 0.30f && !floorActive && aLiftReq.y > -5.5f && Mathf.Abs(t.forward.y) < 0.8f)
                {
                    if (rollSource.y < 4.5f) { rollSource.y = 4.5f; }
                }
                Vector3 liftPerpFwd = Vector3.ProjectOnPlane(rollSource, t.forward);
                float liftPerpMag = liftPerpFwd.magnitude;
                if (liftPerpMag > 7f)
                {
                    desiredUp = liftPerpFwd / liftPerpMag;
                }
                else if (liftPerpMag > 1.5f)
                {
                    float w = Mathf.Clamp01((liftPerpMag - 1.5f) / 5.5f);
                    desiredUp = Vector3.Slerp(refUp, liftPerpFwd / liftPerpMag, w).normalized;
                }
                else
                {
                    desiredUp = refUp;
                }

                // 若目标几乎直行（小偏角）且非倒飞，优先平稳回正
                if (aTurn.magnitude < 1.5f && Mathf.Abs(t.forward.y) < 0.85f && !floorActive)
                {
                    desiredUp = refUp;
                }
            }

            float rollErr = Vector3.SignedAngle(t.up, desiredUp, t.forward);
            // ±180° 倒扣回正迟滞：避免在 ±179° 处来回翻滚方向
            if (Mathf.Abs(rollErr) > 170f)
            {
                rollErr = Mathf.Abs(rollErr) * _rollLatchSign;
            }
            else if (Mathf.Abs(rollErr) > 15f)
            {
                _rollLatchSign = rollErr >= 0f ? 1f : -1f;
            }
            _rollErrDeg = rollErr;
            DBG_RollErr = _rollErrDeg;

            // ★ 修正滚转角速率阻尼符号：在 SaccAirVehicle 中 RotationInputs.z 正 = 左滚（p > 0），负 = 右滚（p < 0）
            // rollErr 与 _p 同号，故阻尼必须为「- _p * _effRollRateDamp」（v0.3.0 的 + p 是正反馈）
            float rollCmd = Mathf.Clamp(rollErr * _effRollGain - _p * _effRollRateDamp, -1f, 1f);
            _rollInput = Sanitize(rollCmd) * _authority;

            // 6. 俯仰内环（攻角模式 vs 三维 BTT 法向过载模式）
            float pitchCmd;
            if (_aoaEnabled)
            {
                _pitchIntegral = 0f;
                _aoaTarget = Mathf.MoveTowards(_aoaTarget, Mathf.Clamp(_point.AoA, -85f, 85f),
                    Mathf.Max(0.1f, AoATargetSlewRate) * Time.fixedDeltaTime);
                float aoaErr = _aoaTarget - geoAoA;
                float rate = _hasLastAoA ? (geoAoA - _lastAoA) / Time.fixedDeltaTime : 0f;
                _aoaDerivative = Mathf.Lerp(_aoaDerivative, rate, 0.2f);
                _lastAoA = geoAoA;
                _hasLastAoA = true;

                float nextI = Mathf.Clamp(_aoaIntegral + aoaErr * AoAIntegralGain * Time.fixedDeltaTime, -0.5f, 0.5f);
                float aoaQDamp = _q * (_effPitchRateDamp * 0.2f);
                float rawAoA = -(aoaErr * AoAGain + nextI) + _aoaDerivative * AoARateDamp - aoaQDamp;
                if ((Mathf.Abs(rawAoA) < 1f && (!_gEnabled || rawAoA >= 0f || gs < _maxG - GSoftBand)) || aoaErr * _aoaIntegral < 0f)
                {
                    _aoaIntegral = nextI;
                }
                pitchCmd = -(aoaErr * AoAGain + _aoaIntegral) + _aoaDerivative * AoARateDamp - aoaQDamp;
                _desiredG = gs;
            }
            else
            {
                _aoaIntegral = 0f;
                float nReqBody = Vector3.Dot(aLiftReq, t.up) / 9.81f;

                // 滚转尚未对齐转弯平面时先卸载，避免机翼朝错方向猛拉偏航/砸地
                float align = Vector3.Dot(t.up, desiredUp);
                if (align < 0.1f)
                {
                    nReqBody = Mathf.Clamp(nReqBody, 0f, 0.4f);
                }
                else if (align < 0.7f && nReqBody > 1f)
                {
                    float gate = Mathf.Clamp01((align - 0.1f) / 0.6f);
                    nReqBody = Mathf.Lerp(0.5f, nReqBody, gate);
                }

                // 陡爬低速保底：空速掉近失速时压低爬升请求
                if (airspeed < _stallGuardSpeed && t.forward.y > 0.15f && !floorActive)
                {
                    float lowFrac = Mathf.Clamp01((_stallGuardSpeed - airspeed) / Mathf.Max(10f, _stallGuardSpeed - StallSpeed));
                    nReqBody = Mathf.Min(nReqBody, Mathf.Lerp(1.2f, 0.2f, lowFrac));
                }

                _desiredG = nReqBody;
                float gErr = nReqBody - gs;
                float qErr = _q - _qReq;

                float nextI = Mathf.Clamp(_pitchIntegral + gErr * _effPitchIGain * Time.fixedDeltaTime, -0.45f, 0.45f);
                float rawPitch = -(gErr * _effPitchGGain) + _qReq * _effPitchQFF - qErr * _effPitchRateDamp - nextI;
                if ((Mathf.Abs(rawPitch) < 0.98f && (!_gEnabled || rawPitch >= 0f || gs < _maxG - GSoftBand)) || gErr * _pitchIntegral < 0f)
                {
                    _pitchIntegral = nextI;
                }

                pitchCmd = -(gErr * _effPitchGGain) + _qReq * _effPitchQFF - qErr * _effPitchRateDamp - _pitchIntegral;

                // 自动迎角防失速保护（不干涉手动开启的 SpecifyAoA）
                float safeAoA = Mathf.Max(8f, _vehicleMaxAoAPitch * 0.82f);
                if (pitchCmd < 0f && aoaPitch > safeAoA * 0.7f)
                {
                    float aoaFrac = Mathf.Clamp01((safeAoA - aoaPitch) / Mathf.Max(1f, safeAoA * 0.3f));
                    pitchCmd *= aoaFrac;
                    if (aoaPitch > safeAoA * 1.05f)
                    {
                        pitchCmd = Mathf.Max(pitchCmd, Mathf.Clamp((aoaPitch - safeAoA) * 0.04f, 0f, 0.35f));
                    }
                }
            }
            DBG_DesiredG = _desiredG;

            pitchCmd = Mathf.Clamp(pitchCmd, -1f, 1f) * _authority;
            if (_gEnabled && pitchCmd < 0f)
            {
                pitchCmd *= Mathf.Clamp01((_maxG - gs) / Mathf.Max(0.01f, GSoftBand));
            }
            _trimInput = Sanitize(pitchCmd);

            // 7. 偏航协调内环
            if (YawCoordination && speed > 5f)
            {
                float yawCmd = (_rReq - _r) * _effYawRateGain + _slip * _effSideslipGain;
                yawCmd = Mathf.Clamp(yawCmd, -MaxYaw, MaxYaw);
                _yawInput = Sanitize(yawCmd) * _authority;
            }
            else
            {
                _yawInput = 0f;
            }
        }

        private float Sanitize(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) { return 0f; }
            return v;
        }

        private void OnDisable() { SetNavOff(); }

        // ------------------------------------------------------------------
        // 逐航路点功能联动
        // ------------------------------------------------------------------

        private float SegSpeed(int i)
        {
            if (SegmentSpeed == null || SegmentSpeed.Length == 0) { return InitialSpeed; }
            if (i >= SegmentSpeed.Length) { return SegmentSpeed[SegmentSpeed.Length - 1]; }
            return SegmentSpeed[i];
        }

        private void ApplySegmentConfig()
        {
            _point = _state == ST_TO_INITIAL ? InitialWaypoint :
                (_usePointReferences && _index >= 0 && _index < _wpCount ? Waypoints[_index] : null);

            if (_point != null)
            {
                for (int i = 0; _point.FunctionTargets != null && i < _point.FunctionTargets.Length; i++)
                {
                    UdonSharpBehaviour linked = _point.FunctionTargets[i];
                    if (linked == null || linked == this || linked == SAVControl || linked == CruiseControl ||
                        _point.FunctionStates == null || i >= _point.FunctionStates.Length) { continue; }
                    bool enabled = _point.FunctionStates[i];
                    string[] events = enabled ? _point.FunctionOnEvents : _point.FunctionOffEvents;
                    string eventName = events != null && i < events.Length ? events[i] : "";
                    if (string.IsNullOrEmpty(eventName)) { eventName = enabled ? "SetBoolOn" : "SetBoolOff"; }
                    linked.SendCustomEvent(eventName);
                }
                return;
            }

            if (LinkTargets == null || LinkTargets.Length == 0) { return; }
            int n = LinkTargets.Length;
            bool[] src = (_state == ST_TO_INITIAL) ? InitialLinkStates : LinkStates;
            int row = (_state == ST_TO_INITIAL) ? -1 : _index;
            int key = (_state == ST_TO_INITIAL) ? -1 : _index;
            if (key == _appliedLinkSeg) { return; }
            _appliedLinkSeg = key;

            for (int i = 0; i < n; i++)
            {
                UdonSharpBehaviour t = LinkTargets[i];
                if (t == null || t == this || t == SAVControl || t == CruiseControl) { continue; }
                int stateIndex = row < 0 ? i : row * n + i;
                if (src == null || stateIndex < 0 || stateIndex >= src.Length) { continue; }
                if (src[stateIndex]) { t.SendCustomEvent("SetBoolOn"); }
                else { t.SendCustomEvent("SetBoolOff"); }
            }
        }
    }
}
