
using UdonSharp;
using UnityEngine;
using VRC.SDKBase;
using SaccFlightAndVehicles;

namespace SaccFlightAI
{
    /// <summary>
    /// 纯载具发射器 —— 给飞机一个初速，然后**什么都不管**。
    ///
    /// 本版删掉了之前的俯仰配平控制器（方案 B）。现在的信条是：
    /// 飞机本来就是稳定的，只要给它足够的初速，气动升力自己会把高度托住，
    /// 不需要任何主动控制。
    ///
    /// 与 DFUNC_Catapult 用的是同一手法（VehicleRigidbody.velocity = launchVel）。
    /// 注意 SaccAirVehicle 里的 SetVel/VelToSet 包在 #if UNITY_EDITOR 内，
    /// 打包成 VRChat 世界后不生效，不能用。
    ///
    /// 本脚本只做四件事：
    ///   1. 清掉 Rigidbody 的 FreezePosition（否则设了速度也不动）
    ///   2. 角速度归零
    ///   3. 沿机头方向给初速  ← **唯一的调节旋钮**
    ///   4. 点火 + 接管油门（让速度别被阻力吃掉）
    ///
    /// 调节方法：看日志里的 dAlt（离出生点的高度偏差），
    ///   - dAlt 持续为负（往下掉）→ 调大 LaunchSpeed 或 CruiseThrottle
    ///   - dAlt 持续为正（往上飘）→ 调小
    /// 目标是把 dAlt 稳定在 ±10 米内。
    ///
    /// 已知边界：不做航向控制、不做横滚回正、不规避。被打偏或撞到东西就回不来。
    ///
    /// 命名说明：类名保留 AI_AutoCruise 是为了复用已有的 UdonSharp 程序资产和
    /// 组件接线（改名要重建一整套）。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.NoVariableSync)]
    public class AI_AutoCruise : UdonSharpBehaviour
    {
        [Header("接线")]
        [Tooltip("同载具上的 SaccAirVehicle 组件")]
        public UdonSharpBehaviour SAVControl;
        [Tooltip("同载具上的 SaccEntity 组件。发射后要调它的 SetInvincibleFor")]
        public SaccEntity EntityControl;

        [Header("发射")]
        [Tooltip("进入世界后自动发射（仅网络所有者生效）")]
        public bool AutoStart = true;
        [Tooltip("发射前等待的秒数（留给引擎启动和场景初始化）")]
        public float StartDelay = 2f;
        [Tooltip("初速（米/秒）。这是维持高度的主要旋钮：太慢升力不足会掉高度")]
        public float LaunchSpeed = 250f;
        [Tooltip("发射后保持的油门 0..1。速度被阻力吃掉时靠它补回来")]
        public float CruiseThrottle = 1f;
        [Tooltip("发射后的无敌秒数。**必填**：250 m/s 的初速会被撞击系统判成猛烈撞击"
            + "（Crash_Death_Speed 只有 50），没有这段无敌飞机一发射就死了")]
        public float InvincibleAfterLaunch = 3f;
        [Tooltip("出手时把角速度归零，避免带着残余自旋起飞")]
        public bool ZeroAngularVelocity = true;
        [Tooltip("出手时清掉 Rigidbody 的 FreezePosition 约束（不清的话设了速度也不动）")]
        public bool ClearConstraints = true;

        [Header("调试")]
        [Tooltip("定期往控制台打一行状态")]
        public bool LogStatus = true;
        [Tooltip("日志间隔（秒）")]
        public float LogInterval = 1f;
        public bool DBG_Launched;
        public bool DBG_Owner;

        private bool Active;
        private bool IsOwner;
        private bool HoldThrottle;
        private bool _exploded;
        private Rigidbody VehicleRigidbody;
        private float _lastLogTime;
        private float _spawnAltitude;
        private float _launchHealth;
        private float _launchTime;
        private bool _damageReported;

        // ------------------------------------------------------------------
        // SaccEntity 扩展事件（由 SendEventToExtensions 调用，方法名不可改）
        // ------------------------------------------------------------------

        public void SFEXT_L_EntityStart()
        {
            if (SAVControl == null)
            {
                Debug.LogError("[AI_AutoCruise] SAVControl is not wired up.");
                return;
            }

            VehicleRigidbody = (Rigidbody)SAVControl.GetProgramVariable("VehicleRigidbody");
            IsOwner = Networking.IsOwner(SAVControl.gameObject);
            DBG_Owner = IsOwner;

            if (AutoStart && IsOwner)
            {
                SendCustomEventDelayedSeconds(nameof(EngageCruise), StartDelay);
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
            ReleaseThrottle();
            Active = false;
            DBG_Launched = false;
        }

        public void SFEXT_G_Explode()
        {
            _exploded = true;
            ReleaseThrottle();
            Active = false;
            DBG_Launched = false;
        }

        // ------------------------------------------------------------------
        // 对外接口
        // ------------------------------------------------------------------

        public void EngageCruise()
        {
            if (Active || _exploded || SAVControl == null)
            {
                return;
            }

            if (!Networking.IsOwner(SAVControl.gameObject))
            {
                return;
            }

            if (VehicleRigidbody == null)
            {
                VehicleRigidbody = (Rigidbody)SAVControl.GetProgramVariable("VehicleRigidbody");
            }
            if (VehicleRigidbody == null)
            {
                Debug.LogError("[AI_AutoCruise] VehicleRigidbody is null; cannot launch.");
                return;
            }

            // 记录出生点高度，作为高度偏差的基准
            _spawnAltitude = VehicleRigidbody.position.y;

            // 1) 解冻
            if (ClearConstraints)
            {
                VehicleRigidbody.constraints = RigidbodyConstraints.None;
            }

            // 2) 角速度归零
            if (ZeroAngularVelocity)
            {
                VehicleRigidbody.angularVelocity = Vector3.zero;
            }

            // 3) 沿机头方向给初速 —— 唯一的调节旋钮
            VehicleRigidbody.velocity = VehicleRigidbody.transform.forward * LaunchSpeed;

            // 4) 点火 + 接管油门
            SAVControl.SendCustomEvent("SFEXT_L_SetEngineOn");
            SAVControl.SetProgramVariable("ThrottleOverridden",
                (int)SAVControl.GetProgramVariable("ThrottleOverridden") + 1);
            SAVControl.SetProgramVariable("ThrottleOverride", Mathf.Clamp01(CruiseThrottle));
            HoldThrottle = true;

            // 5) 无敌时间 —— **这一步不能省**。
            //    撞击伤害的判据是「碰撞冲量 / 质量」，也就是撞击造成的速度突变；
            //    SF-1 上 Crash_Damage_Speed=10、Crash_Death_Speed=50，
            //    而我们一次性把速度设到 LaunchSpeed（250），会被判成猛烈撞击直接秒杀。
            //    实测：没有这一步时发射后血量是 -139、wrecked=1，飞机全程是具尸体。
            //    包内弹射器就是这么防的（DFUNC_Catapult.cs:364），这里与它保持一致。
            if (EntityControl != null && InvincibleAfterLaunch > 0f)
            {
                EntityControl.SetInvincibleFor(InvincibleAfterLaunch);
            }

            // 记录发射时的血量，用于检测发射阶段有没有被扣血
            _launchHealth = (float)SAVControl.GetProgramVariable("Health");
            _launchTime = Time.time;
            _damageReported = false;

            Active = true;
            DBG_Launched = true;
        }

        public void ReleaseThrottle()
        {
            if (!HoldThrottle || SAVControl == null) { return; }
            HoldThrottle = false;
            SAVControl.SetProgramVariable("ThrottleOverridden",
                Mathf.Max(0, (int)SAVControl.GetProgramVariable("ThrottleOverridden") - 1));
        }

        public void ToggleLaunch()
        {
            if (Active)
            {
                ReleaseThrottle();
                Active = false;
                DBG_Launched = false;
            }
            else
            {
                EngageCruise();
            }
        }

        // ------------------------------------------------------------------

        private void FixedUpdate()
        {
            // 只有油门需要维持 —— 它是 Udon 变量，写一次就在；
            // 而直接写 velocity 是争夺物理状态，会被 SaccAirVehicle 的 FixedUpdate 覆盖。
            if (!Active || !HoldThrottle || SAVControl == null) { return; }
            SAVControl.SetProgramVariable("ThrottleOverride", Mathf.Clamp01(CruiseThrottle));
        }

        private void Update()
        {
            if (!Active || SAVControl == null) { return; }

            // 掉血检测：只在第一次掉血时报一次，带时间戳 —— 这能直接证明
            // 「发射瞬间被判定成撞击」这个假设是否成立，以及无敌时间有没有生效。
            if (!_damageReported)
            {
                float hpNow = (float)SAVControl.GetProgramVariable("Health");
                if (hpNow < _launchHealth)
                {
                    _damageReported = true;
                    Debug.LogWarning("[AI_AutoCruise] 发射后掉血！"
                        + Mathf.RoundToInt(_launchHealth) + " -> " + Mathf.RoundToInt(hpNow)
                        + "（损失 " + Mathf.RoundToInt(_launchHealth - hpNow) + " 点）"
                        + " 距发射 " + Mathf.RoundToInt(Time.time - _launchTime) + " 秒");
                }
            }

            if (!LogStatus || VehicleRigidbody == null) { return; }
            if (Time.time - _lastLogTime < LogInterval) { return; }
            _lastLogTime = Time.time;

            // dAlt 是唯一需要看的指标：离出生点的高度偏差（米）
            float dAlt = VehicleRigidbody.position.y - _spawnAltitude;
            Debug.Log("[AI_AutoCruise] dAlt=" + Mathf.RoundToInt(dAlt)
                + " alt=" + Mathf.RoundToInt(VehicleRigidbody.position.y)
                + " spd=" + Mathf.RoundToInt(VehicleRigidbody.velocity.magnitude)
                + " hp=" + Mathf.RoundToInt((float)SAVControl.GetProgramVariable("Health"))
                + " wreck=" + (((bool)SAVControl.GetProgramVariable("wrecked")) ? "1" : "0"));
        }
    }
}
