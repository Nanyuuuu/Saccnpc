# 02 · DFUNC 武器类

> 覆盖范围：`SaccFlightAndVehicles/Scripts/DFUNC/` 下的 6 个文件
> 版本：SaccFlightAndVehicles 1.8.1（UdonSharp / VRChat Udon）
> 行号均指本组文件内的行号，标注为 `L1234`。

---

## 一句话职责

DFUNC（Dial FUNCtion）是**挂在座舱拨盘上的「武器操作面板」**：它只管**选武器、读扳机、放冷却/弹药、把弹丸（或粒子）甩出去并通知全车**——**不负责伤害判定**。所有命中与伤害都在被 `Instantiate` 出来的武器脚本（`SAV_AAMController` / `SAV_AGMController` / `SAV_BombController` / `SAV_HitScanShot`）里完成。

---

## DFUNC 的通用约定（所有 DFUNC 共有的结构/生命周期）

### 1. 它住在哪、怎么被调用

| 项目 | 说明 |
|---|---|
| 挂载点 | **不在 `SaccEntity.ExtensionUdonBehaviours` 里**（源码注释明说 "excluding DFUNCs"）。DFUNC 数组是 `SaccEntity.Dial_Functions_L` / `Dial_Functions_R`，对应左右手拨盘 |
| 仍会收到 SFEXT_* | `SaccEntity.SendEventToExtensions()`（[SaccEntity.cs:1217-1226](../../../../unity/project/map2/Assets/SaccFlightAndVehicles1.8.1/SaccFlightAndVehicles/Scripts/SaccEntity.cs#L1217)）在遍历完 `ExtensionUdonBehaviours` 后**额外遍历两个 Dial 数组**，所以 DFUNC 照收所有广播事件 |
| 仍会拿到 EntityControl | `SaccEntity.Start()` 里 `TellDFUNCsLR()` 之后也对两个 Dial 数组 `SetProgramVariable("EntityControl", this)`（[SaccEntity.cs:389-396](../../../../unity/project/map2/Assets/SaccFlightAndVehicles1.8.1/SaccFlightAndVehicles/Scripts/SaccEntity.cs#L389)） |
| 必须有的字段 | `public SaccEntity EntityControl;` + `public bool LeftDial = false;` + `public int DialPosition = -999;`（后两者标 `[System.NonSerialized]`，由 `TellDFUNCsLR()` 写入，`LeftDial=true` 表示左手拨盘 → 用它来决定读哪个 VR 扳机轴） |

### 2. 生命周期（按时间顺序）

```
Unity Start
 └─ SaccEntity.Start()
     ├─ IsOwner = localPlayer.isMaster / true   ← 早于本步骤
     ├─ SetProgramVariable("EntityControl", this)  ← 注入
     ├─ TellDFUNCsLR()                             ← 写入 LeftDial / DialPosition
     └─ SendEventToExtensions("SFEXT_L_EntityStart")   ← ★ DFUNC 做初始化（缓存引用、预实例化弹丸）

玩家上机（本地）
 ├─ SFEXT_O_PilotEnter   ← 仅**本地玩家/拥有者**收到（O = Owner/Local）
 ├─ SFEXT_G_PilotEnter   ← 全员收到（G = Global）；numUsers++，只在 0→1 时 SetActive(true)
 ├─ …若干次 DFUNC_Selected() / DFUNC_Deselected()（拨盘切换）
 └─ SFEXT_O_PilotExit / SFEXT_G_PilotExit  （numUsers--，0 时 SetActive(false)）
```

**关键点：`SFEXT_L_EntityStart` 是 DFUNC 唯一可靠的初始化时机**。不要用 `Start()`——`EntityControl` 还没注入。

### 3. 五个必须实现的方法

| 方法 | 谁调、什么时候 | 典型职责 | 注意事项 |
|---|---|---|---|
| `SFEXT_L_EntityStart()` | 车辆初始化，一次 | 缓存 `EntityControl.XXX`、算 `reloadspeed`、预实例化弹丸、把 HUD 文本/相机/屏幕关掉 | 此时 `EntityControl.IsOwner` 已有效 |
| `DFUNC_Selected()` | 拨盘选中（`SaccEntity` 调用） | 打开瞄准屏/相机、`func_active = true`、广播动画 bool 开 | **必须把人身上/车上的可见物件打开**，因为基类物件平时是 `SetActive(false)` 的 |
| `DFUNC_Deselected()` | 拨盘切走 | 关屏关相机、清 `func_active`、广播动画 bool 关 | 不要在这是把 `gameObject.SetActive(false)`——除非你的 DFUNC 语义是"选中才需要存在"（Laser 就这么干，L110-159） |
| `SFEXT_O_PilotEnter()` / `SFEXT_O_PilotExit()` | 本地上/下机 | 置 `Piloting` / `Pilot` 标志、`UpdateAmmoVisuals()`、重置扳机边沿检测 | **`TriggerLastFrame = true`** 是常见写法：上机时如果扳机已经按下，不要立刻走火 |
| `KeyboardInput()` | `SAV_KeyboardControls` 按键触发（也可被其他 DFUNC `SendCustomEvent`） | 默认实现是"切换本功能选中态" | 见下 |

`KeyboardInput()` 的标准骨架（AAM / AGM / Gun / Laser 四个文件一字不差；Flares 没实现 `KeyboardInput`，Bomb 走 `KeyboardInput_InstantFire` 分支）：

```csharp
public void KeyboardInput()
{
    if (EntityControl.VehicleSeats[EntityControl.MySeat].PassengerFunctions)
    { EntityControl.VehicleSeats[EntityControl.MySeat].PassengerFunctions.ToggleStickSelection(this); }
    else
    { EntityControl.ToggleStickSelection(this); }
}
```

`ToggleStickSelection()`（[SaccEntity.cs:1364](../../../../unity/project/map2/Assets/SaccFlightAndVehicles1.8.1/SaccFlightAndVehicles/Scripts/SaccEntity.cs#L1364)）就是 `Array.IndexOf` 在 `Dial_Functions_L` / `Dial_Functions_R` 里找你，**切换对应侧的选中槽位**（同一个再按一次 = 取消选中）。所以 **DFUNC 必须被塞进 Dial 数组，否则 `ToggleStickSelection` 找不到它、键盘键直接失效**。例外：`DFUNC_Bomb.KeyboardInput_InstantFire` 打开时绕过选中、直接开火（Bomb L497-514）。

### 4. 两种输入读取方式（照抄即可）

**（a）持续输入 → 边沿检测**（Gun / Bomb / AAM / Laser / Flares 通用）

```csharp
float Trigger;
if (LeftDial) Trigger = Input.GetAxisRaw("Oculus_CrossPlatform_PrimaryIndexTrigger");
else          Trigger = Input.GetAxisRaw("Oculus_CrossPlatform_SecondaryIndexTrigger");

if (Trigger > 0.75f || Input.GetKey(FireKey))
{
    if (!TriggerLastFrame) { /* 首次按下：走 Fire */ }
    else if (/* 连发条件：Time.time - LastFireTime > HoldDelay */) { /* 按住连发 */ }
    TriggerLastFrame = true;
}
else { TriggerLastFrame = false; }
```

- 阈值统一 `0.75`，轴名必须按 `LeftDial` 二选一。
- `TriggerLastFrame` 是**每个 DFUNC 自己的私有字段**，不参与同步。
- 桌面端还有 `FireNowKey`（未选中也能开火）和 `DT_UseToFire`（用 `OnPickupUseDown` 开火）两条旁路，见 Gun L283 / Bomb L352。

**（b）手持（pickup）模式**：不用 VR 轴，读 `PickupTrigger`，由 `SFEXT_O_OnPickupUseDown/Up` 置 1/0（AAM L279-286、AGM L580-587、Bomb L268-277、Gun L486-493）。手持模式还需要把 `SFEXT_O_OnPickup` → `SFEXT_O_PilotEnter`、`SFEXT_O_OnDrop` → `SFEXT_O_PilotExit` 转发（Gun L494-504），并且 `SFEXT_G_OnPickup/OnDrop` → `SFEXT_G_PilotEnter/PilotExit`。

### 5. 网络同步的三条铁律

1. **只有拥有者跑逻辑**。判据是 `EntityControl.IsOwner`。非拥有者的副本只做"读同步量 → 插值/显示"。
2. **开火用 `SendCustomNetworkEvent(NetworkEventTarget.All, nameof(X_Event), 参数)`**，接收方（包括本机）都从同步量里取状态，**参数只能传"开火那一刻的快照"**（AAM 传 `AAMTarget`，AGM 传锁定点世界坐标）——因为所有客户端都会执行这段"开火"，所以要保证它们放出的弹丸路径一致。
3. **`[NetworkCallable]` 方法内部临时翻转 `IsOwner`**——这是本组最普遍的套路（AAM L613-624、AGM L483-492、Bomb L304-319、Laser L286-296）：

```csharp
bool swappedOwner = false;
if (NetworkCalling.CallingPlayer.isLocal != IsOwner) { IsOwner = !IsOwner; swappedOwner = true; }
... // 这里放弹丸，弹丸脚本会读 IsOwner 决定自己是不是"权威弹丸"
if (swappedOwner) IsOwner = !IsOwner;
```

原因：**射手不一定是脚本拥有者**（乘客功能 / 多人同车）。弹丸脚本要拿到"正确的拥有者"，否则它在别人机器上算，或者根本不动。

### 6. 命名约定

| 前缀 | 含义 |
|---|---|
| `SFEXT_L_` | Local：只有本机（通常是拥有者）收到 |
| `SFEXT_O_` | Owner：拥有者相关（上/下机、接管所有权、手持拿起） |
| `SFEXT_G_` | Global：全员收到（爆炸、重生、补给、起飞/着陆……） |
| `SFEXT_P_` | Passenger：乘客座位相关 |
| `X_Event()` | 被 `SendCustomNetworkEvent(... All ...)` 广播的方法体，通常标 `[NetworkCallable]` |
| `X_Owner()` | 只在拥有者本地跑的前置/判定层 |

### 7. 照着写一个新 DFUNC 的最小骨架

```csharp
[UdonBehaviourSyncMode(BehaviourSyncMode.NoVariableSync)]   // 没同步量就用这个，省带宽
public class DFUNC_MyWeapon : UdonSharpBehaviour
{
    public UdonSharpBehaviour SAVControl;        // SaccAirVehicle（读 CurrentVel / Taxiing / FinalWind）
    public KeyCode FireKey = KeyCode.Space;
    [System.NonSerialized] public bool LeftDial = false;
    [System.NonSerialized] public int DialPosition = -999;
    [System.NonSerialized] public SaccEntity EntityControl;

    private bool Piloting, Selected, TriggerLastFrame;

    public void SFEXT_L_EntityStart() { /* 缓存 EntityControl.XXX；预实例化弹丸到 transform 下 */ }
    public void SFEXT_O_PilotEnter() { Piloting = true; TriggerLastFrame = true; }
    public void SFEXT_O_PilotExit()  { Piloting = false; Selected = false; }
    public void SFEXT_G_PilotEnter() { /* numUsers++ → SetActive(true) */ }
    public void SFEXT_G_PilotExit()  { /* numUsers-- → SetActive(false) */ }
    public void DFUNC_Selected()   { Selected = true;  /* 开 HUD/相机 */ }
    public void DFUNC_Deselected() { Selected = false; /* 关 HUD/相机 */ }
    public void SFEXT_G_Explode()  { /* 弹药回满、动画归位 */ }
    public void SFEXT_G_RespawnButton() { /* 同上 */ }
    public void SFEXT_G_ReSupply() { /* 回复数发弹药 */ }
    public void SFEXT_G_ReArm() { SFEXT_G_ReSupply(); }
    public void KeyboardInput() { /* 见上面的标准骨架 */ }
    private void Update() { if (!Piloting) return; /* 读扳机 → TryToFire() */ }
}
```

**顺序很重要**：`SFEXT_L_EntityStart` 里做缓存 → `SFEXT_O_PilotEnter` 里做"人会用到的东西" → `Update` 里只读输入与开火 → 开火走 `_Owner()` → `_Event()` 网络广播。

---

## 武器总览表

| 文件 | 武器 | 触发方式 | 目标获取 | 制导 / 命中判定 | 弹药管理 |
|---|---|---|---|---|---|
| `DFUNC_AAM.cs` | 空空导弹（雷达/红外/其他） | 选中后 `Trigger>0.75` 或 `FireKey`；边沿触发（不连发） | `SaccEntity.AAMTargets[]` 数组轮询（每帧查 1 个），射线验 LOS，锁定角 `AAMLockAngle`(15°) | **无制导**——DFUNC 只放弹丸；制导在 `SAV_AAMController` | `NumAAM` 整数；`AAMLockTime` 锁定延迟；`AAMLaunchDelay` 发射间隔；`ReSupply` 回 `floor(FullAAMs/FullReloadTimeSec)` |
| `DFUNC_Gun.cs` | 机炮 | 选中后**按住**即持续开火（`Selected` 为真就每帧扣弹药） | 同 AAM 的 `AAMTargets[]` 轮询，但切换角放宽到 70° | **命中在别处**：机炮伤害由粒子/`SAV_HitScanShot` 负责；DFUNC 只提供 `_firing` 同步量和前导瞄准点 | `GunAmmoInSeconds` **按秒计**，开火时每帧 `-= deltaTime`；`FullReloadTimeSec` 决定补给速度 |
| `DFUNC_AGM.cs` | 空地导弹（电视/激光制导） | **双击**扳机：单击 = 锁定，双击(间隔<0.4s) = 发射 | ① `SphereCastAll(半径 150)` 打 `AGMTargetsLayer`(1<<26) 找最小偏角目标（<5°）② 否则 `RaycastLock()` 打到哪锁哪 | 锁定点 = `TrackedTransform + TrackedObjectOffset`（局部坐标），发射时把**世界坐标**当参数广播；制导在 `SAV_AGMController` | `NumAGM` 整数；`AGMUnlocking` 单击后 0.4s 自动解锁 |
| `DFUNC_Bomb.cs` | 炸弹 / 火箭巢 / 机炮吊舱 | 按下即投，可按住按 `BombHoldDelay` 连投 | **无**（无制导） | 命中在 `SAV_BombController`（碰撞/水/寿命）；DFUNC 只把刚体摆到位并给它初速 | `NumBomb` 整数；`BombDelay` 最小间隔、`BombHoldDelay` 连投间隔；`FireSyncDelegate` 可把同步委托给炮塔脚本 |
| `DFUNC_Laser.cs` | 激光指示 / 电视制导炸弹（AtG 吊舱） | 选中后 `PostLateUpdate` 读扳机，单击（`FireDelay` 冷却） | **无目标数组**：相机 `AtGCam` 的朝向就是弹丸朝向；相机可停在被瞄准的点上（dolly zoom） | 命中在弹丸脚本；DFUNC 只把 `Bomb` 实例摆到 `LaserBarrel` 的位姿上 | `FireDelay` 秒冷却（**不是弹药数**）；`TriggerFireDelay` 可选延迟发火 |
| `DFUNC_Flares.cs` | 干扰弹 / 箔条 | 选中后按住即投，`FlareHoldDelay` 节流 | **无** | **无伤害**：只往 `SaccAirVehicle` 加干扰计数，由导弹脚本读 | `NumFlares` 整数；每发 `FlareActiveTime` 秒后 `SendCustomEventDelayedSeconds("RemoveFlare")` 减回去 |

---

## 每个文件逐个讲

### `DFUNC_AAM.cs`（740 行）

**同步模式**：`NoVariableSync` —— 除了 `_AAMLocked` 之外**没有任何 `[UdonSynced]` 变量**。AAM 的"锁定"是靠 `SendCustomNetworkEvent(All, nameof(AAMLockedTrue/False))` 广播出去的瞬时事件，不是持久状态。

**目标从哪来**：`EntityControl.AAMTargets`（`GameObject[]`，来自 `SaccEntity`，L122-123）。**没有触发器、没有 OnTriggerStay**——纯粹是一个手填数组 + 每帧射线。

**锁定流程（`FixedUpdate`，L417-576）**：

1. **候选扫描（每帧只查 1 个）**：`AAMTargetChecker` 每帧 +1，绕圈遍历数组（L494-500）。
2. **候选必须满足**（L466-479）：
   - `Physics.Raycast(HudControlPosition, 方向, ∞, 133137, QueryTriggerInteraction.Collide)` **命中**，且 `hitnext.collider.gameObject.layer == EntityControl.OutsideVehicleLayer`（默认 17）→ **LOS 判定**。`HudControlPosition` = HUD 控件的世界坐标，没配则用**本地玩家头部**位置。
   - `NextTargetAngle < AAMLockAngle`（默认 15°，相对 `TargetingTransform.forward`，默认 = 车头）
   - `NextTargetAngle < AAMCurrentTargetAngle`（**必须比当前目标更正对**）
   - 距离 `< AAMMaxTargetDistance`（默认 6000）
   - 目标父物体有 `SaccAirVehicle` 时额外要求：`HighAspectPreventLock` 时后半球不可锁；红外弹（`MissileType==1`）要求目标 `_EngineOn`
3. **强制换目标的旁路**（L474-479，注意这半段是 `||` 关系，**优先级高于上面全部条件**）：当前目标在滑行 / 红外弹且当前目标发动机关机且未坠毁 / 当前目标 `!activeInHierarchy` / 当前目标被遮挡 >0.25s。
4. **锁定计时**（L522-556）：当前目标满足"没被遮挡 + 距离够 + 有效"，且角度 `< AAMLockAngle` 且 `(NumAAM > 0 || AllowNoAmmoLock)` 时 `AAMLockTimer += fixedDeltaTime`。
5. **判定锁上**（L334-350）：`AAMLockTimer > 阈值`。
   - **红外弹（`MissileType==1`）阈值随目标油门变**：`AAMLockTime / (AfterburnerOn ? LockTimeABDivide : Clamp(target.EngineOutput/target.ThrottleAfterburnerPoint, LockTimeMinDivide, 1))`。开加力锁得最快，油门越低锁得越慢（有下限）。
   - 其他类型就是固定 `AAMLockTime`（默认 1.5s）。
   - **目标不是 `SaccAirVehicle`（假靶子）时**：只用固定 `AAMLockTime`。
6. **遮挡宽限**：`AAMTargetObscuredDelay` 累加/清零（L517-520），只有 `< 0.25s` 才算有目标——所以目标短暂钻进地形后重新露头不会打断锁定。

**开火（L360-373 → L703-716）**：
- `LaunchAAM_Owner()` 检查 `NumAAM > 0 && AAMLocked && Time.time - AAMLastFiredTime > AAMLaunchDelay`。
- 通过后 `SendCustomNetworkEvent(All, nameof(LaunchAAMs_Event), AAMTarget)`——**把目标索引当参数传**，这样别人的机器也用同一个目标。
- `LoseLockWhenFired` 或"打完最后一发"会清锁定并广播 `AAMLockedFalse`。
- 广播完成后 `EntityControl.SendEventToExtensions("SFEXT_O_AAMLaunch")`（L714）。

**弹丸放置（L626-677）**：走对象池——`transform.childCount - NumChildrenStart > 0` 就复用子物体，否则 `Instantiate`。摆到 `AAMLaunchPoint`。
- 自己是拥有者时，用**刚体的位姿**反推发射点（`InverseTransformDirection` 而不是 `InverseTransformPoint`，为了对齐物理帧）；不是拥有者时用 transform 位姿 + `CurrentVel * Time.deltaTime` 补偿。
- 最后 `USB.SendCustomEvent("EnableWeapon")`——**这就是"点燃引信"的唯一接口**。

**锁定告警（L543-547）**：每秒一次 `SendCustomNetworkEvent(Others, nameof(TargetedAlarm), AAMTarget)`；接收端 `TargetedAlarm`（L718-728）算一下索引对应的目标，给目标的 `SaccEntity` 发 `SFEXT_L_AAMTargeted` → `SAV_EffectsController` 播"被锁定"告警。注意 `NetworkEventTarget.Others`——**发射方自己不播**。

**`PitBullIndicator`（L49-50）**：不是 DFUNC 自己用的，是给 `SAV_AAMController`（FOX-3 主动弹）在进入自导段时点亮的指示灯，DFUNC 只声明字段。

**热键**：`KeyboardInput()` L692-702 是标准切换选中。

---

### `DFUNC_Gun.cs`（634 行）

**同步模式**：`Manual`。唯一的同步量是 `_firing`（`[UdonSynced, FieldChangeCallback]`，L59），setter 顺带（L61-87）：
- 在拥有者且 `RecoilForce > 0` 时，开火 → `EntityControl.KeepAwake_++`、停火 → `--`，**用后坐力来阻止车辆休眠**（别忘了这个副作用，写别的武器同理）。
- 设动画 bool `GunFiringBoolName`。

**弹药 = 秒**（L34）：`[UdonSynced] public float GunAmmoInSeconds = 12`。开火时每帧 `GunAmmoInSeconds = Mathf.Max(GunAmmoInSeconds - DeltaTime, 0)`（L309），**拥有者同步它**，别人靠 `OnDeserialization()` → `UpdateAmmoVisuals()` 更新弹药条（`AmmoBars[i].localScale.x` 按比例缩放，L202-208）。

**开火判定（`LateUpdate` L279-329）**：
```
Piloting && (Selected || Input.GetKey(FireNowKey) || (!inVR && DT_UseToFire))
  ├─ 手持/桌面旁路 → Trigger = PickupTrigger
  ├─ 否则 Selected → VR 扳机轴
  └─ (!Grounded || AllowFiringGrounded)
     && (Trigger > 0.75 || FireKey || FireNowKey)
     && GunAmmoInSeconds > 0
        → DisallowFireIfWind && FinalWind.sqrMagnitude > 0 ? return
        → Firing = true; RequestSerialization();
        → 扣弹药
```
- **没有"点射/连发"的概念**——只要按住且还有弹药就一直烧。`Firing` 想停的条件写在 `else` 分支（L311-318）。
- **`OnDisable()` 里强制 `Firing = false`**（L330-333），注释解释了原因。

**后坐力（`FixedUpdate` L349-359）**：`_firing && EntityControl.IsOwner` 时：
- 没配 `GunRecoilEmpty` → `AddRelativeForce(-Vector3.forward * RecoilForce, ForceMode.Acceleration)`
- 配了 → `AddForceAtPosition(-GunRecoilEmpty.forward * RecoilForce, GunRecoilEmpty.position, ...)`（**会带来旋转**）

**目标指示（`FixedUpdate` L360-481 + `Hud()` L518-574）**：这段是从老 AAM 目标逻辑抄来的，**锁定角放宽到 70°**（L406），没有 `AAMLockTime`，只要在角度内且没被遮挡就直接 `GUNHasTarget = true`。用途只有一个：给 `TargetIndicator`（方框）和 `GUNLeadIndicator`（前置量光环）定位。

**前置量算法（L544-561）**：位置差分估目标相对速度（`GunLeadResponsiveness` 平滑）→ `vintercept()` 解二次方程求交汇时间 → 加**弹道下坠** `-Physics.gravity.y * 0.5 * t²`。
- `BulletSpeed` **必须填成你粒子系统的实际飞行速度**，否则前置量是错的（L516-517 tooltip 明说）。
- `vintercept()` L577-611 是"not mine"的通用交汇解。

**`OnPickupUseDown` 系列（L486-504）**：手持模式下把自己伪装成上/下机。

**所有权接管（L250-268）**：`SFEXT_O_TakeOwnership` 里非常小心——如果刚上机（`MyEnterTime == Time.time`）就直接返回；否则按 `Piloting` 决定要 `Set_Active` 还是 `Set_Inactive`（**别人超时掉线时武器可能还在开火，接管后必须广播停火**），并校正 HUD 选中态。

**热键**：L622-632 标准切换选中。

---

### `DFUNC_AGM.cs`（594 行）

**同步模式**：`NoVariableSync`——`AGMLocked` 是纯本地状态。

**双阶段扳机（`Update` L332-408）**，这是 6 个文件里最特殊的交互：

| 情况 | 行为 |
|---|---|
| 未锁定 + 单击 | **尝试锁定**（下方流程） |
| 已锁定 + 单击 | `AGMUnlocking = 1`，开始 0.4s 倒计时 |
| 已锁定 + 0.4s 内再按（双击） | **发射** |
| 已锁定 + 单击后等 0.4s 没按 | **解锁**（L321-331，播 `AGMUnlock`） |

`TriggerTapTime` 由每帧累加，发射后 `+= 0.4f` 防止连点被当成多次双击（L348）。

**锁定流程（L355-399）**：
1. 先 `Physics.Raycast(AtGCam.position, AtGCam.forward, ∞, 2065, ...)` 求相机到地形/水的距离 `spherecastLength`——**只用于限制下面的 SphereCast 长度**。
2. `Physics.SphereCastAll(AtGCam.position, 150, AtGCam.forward, spherecastLength, AGMTargetsLayer)`（`AGMTargetsLayer` 默认 `1<<26`）。**半径 150 的球**，注释自己吐槽 "the spherecastall should really be a cone but this works for now"（L380）。
3. 命中多个时，取**与准星夹角最小**的那个（`angle < targetangle` 循环比较，L370-379），`SetTarget(target.collider.transform.position, true)`。
4. 最小夹角 `> 5°` → 退回 `RaycastLock()`；否则 `AGMLocked = true`。
5. 一个都没命中 → `RaycastLock()`。
6. `RaycastLock()`（L289-302）：`Raycast(AtGCam.position, AtGCam.forward, ∞, LockableLayermask & ~(1 << EntityControl.OnboardVehicleLayer), Ignore)`——**把自己车的层去掉**，打哪锁哪，并点亮 `Dial_Funcon`。

**锁定点的表达方式（这是本文档最值得记的一点）**：DFUNC 从不存"世界坐标"，而是存**"某个 Transform + 该 Transform 局部空间里的偏移"**：
- `TrackedTransform_Local` / `TrackedObjectOffset_Local`（本地锁定的结果）
- `TrackedTransform` / `TrackedObjectOffset`（网络同步过来的结果）
- `SetTarget(inputLocation, local)`（L87-134）用 `SphereCastAll(inputLocation, 150, Vector3.up, 0, LockableLayermask, Ignore)` **在锁定点周围找最近的碰撞体**，并把偏移换算成那个碰撞体的局部坐标。
  - 非凸 `MeshCollider` 无法用 `ClosestPoint`，退化成"用 collider 的 transform.position 算距离"（L100-103）。
  - 一个都没找到（高空/海面/纯地形）→ 退化成 `transform.root`（L121-133），注释坦白"extreme lag/late joiners"。

**发射（L480-493）**：`LaunchAGM_Owner()`（L588-592）广播 `LaunchAGMs_Event(TrackedTransform_Local.TransformPoint(TrackedObjectOffset_Local))`——**参数是开火那一刻的世界坐标**。接收端 `SetTarget(inputLocation, false)` 重新求一次局部表示，再 `LaunchAGM()`。

**相机 / 屏幕（L410-478）**：
- 未锁定：相机朝 `TargetingTransform`（配了）/ 手持时车头 / VR 手握持 / 桌面头部；`Slerp` 平滑（`CamTurnSmoothness`）。
- **dolly zoom**：转动快于 2.5°/帧 就缩到 FOV 80，否则按 `Atan(CamZoomScale*0.5/dist)` 推近（L451-469）。
- 已锁定（L470-477）：相机 `LookAt` 锁定点，FOV 按 `ATan(60*0.5/dist)` 做 dolly zoom。

**弹药**：`NumAGM` 整数；`ReSupply` 回 `floor(FullAGMs / FullReloadTimeSec)`。`SetTarget` 在 `SFEXT_L_EntityStart` 里先把 `TrackedTransform = transform` 防 null（L148）。

---

### `DFUNC_Bomb.cs`（516 行）

**同步模式**：未标 `[UdonBehaviourSyncMode]` → **默认（Manual）**。实际上没有任何需要同步的变量——弹丸投放在所有客户端各自执行同一段确定性代码。

**投弹（`Update` L349-384 → `TryToFire` L278-284 → `LaunchBomb_Owner` L285-296）**：
- 边沿触发走 `TryToFire()`：检查 `NumBomb > 0`、`AllowFiringWhenGrounded || !Taxiing`、`Time.time - LastBombDropTime > BombDelay`。
- 按住持续触发走 `LaunchBomb_Owner()` 直连，节流是 `BombHoldDelay`（L375）。
- `SFEXT_L_EntityStart` 里强制 `BombHoldDelay = Max(BombHoldDelay, BombDelay)`（L104）。

**`FireSyncDelegate`（L77-79）**：把它指向 `EXT_Turret` 之类的脚本，投弹的同步就交给对方（`FireSyncDelegate.SendCustomEvent("DelegateFire")` → 对方向回调 `DelegatedFire()` L297-300）。**用途：炮塔的朝向是它自己同步的，如果 DFUNC 自己广播，弹丸落点会和炮塔朝向对不上。**配了它就能把 DFUNC 设成 `None` 同步模式。

**弹丸放置（L390-439）**：
- 对象池：`transform.childCount - NumChildrenStart > 0` 就取 `GetChild(NumChildrenStart)`；池空了才 `Instantiate`。`NumPreInstatiated`（默认 5）决定 `SFEXT_L_EntityStart` 预造几个（`Min(FullBombs, NumPreInstatiated)`）。
- 位置来自 `BombLaunchPoints[BombPoint]`，每次投弹 `BombPoint++` 并在末尾回绕（L437-438）——**这就是"多挂架轮流投放"**。
- **刚体摆放的同一个坑**：`EntityControl.IsOwner && IsOwner`（两者可能不同，乘客功能时）时用 `VehicleRigid.rotation/position` 重算；否则直接用 transform。（注意这里用的是 `InverseTransformDirection` 而不是 `InverseTransformPoint`，L406——和 AAM/AGM 一致。）
- `BombInheritVelocity`（默认 true）：`BombRB.velocity = SAVControl.CurrentVel` 或 `VehicleRigid.velocity`。**没有 `SAVControl` 时回退到刚体速度**。
- 最后 `EnableWeapon`；若 `EntityControl.dead && DropBombOnDeath_InstantExplode` 则立刻 `SendCustomEvent("Explode")`（L432-435）。

**后坐力 / 推进（L440-444）**：`EntityControl.IsOwner && !Held && Recoil > 0` 时 `VehicleRigid.AddForceAtPosition(-RecoilDirection.forward * Recoil, RecoilDirection.position, ForceMode.VelocityChange)`。注释说明 `RecoilDirection` 默认就是 `VehicleTransform`，**因为用的是"本 transform 的 backward"**——想让它往前推就得自己摆一个反向的 transform（L50 tooltip）。不是领航状态还会先发 `SFEXT_L_WakeUp`（车辆可能休眠中）。

**音效（L445-472）**：`LaunchSound_Interior` 配了的话，会通过 `SAV_SoundController`（找不到就退 `SGV_EffectsController`）的 `AllDoorsClosed` 决定**用舱内音还是舱外音**；各有一组 `AudioClip[]` 随机取一个。

**投弹后的 HUD / 动画**：`UpdateAmmoVisuals()` 同时刷 `Animator.SetFloat(AnimFloatName, NumBomb/FullBombs)`、`Text`、`TextMeshPro`、`TextMeshProUGUI` 四种显示（L338-344）。

**死亡投弹（L225-238）**：`DropBombOnDeath` 时 `SFEXT_G_Explode` 里先投一发再立刻把弹药回满——用来做"载具爆炸时掉一颗炸弹"。

**手持模式（L267-337）**：`Held` 标志 + `SFEXT_G_OnPickup/OnDrop` 也会调 `SFEXT_G_PilotEnter/Exit`。`SFEXT_G_PilotEnter` 里有一大段和 `EntityControl.EntityPickup` 互动的代码（把车辆层设成 9、把碰撞体设成 trigger 或整个禁用），**这是让"手持炸弹"不会把自己车撞飞的黑魔法**，退出时在 `SFEXT_G_PilotExit` / `SFEXT_G_RespawnButton` 里还原（L148-188、L246-254）。

---

### `DFUNC_Laser.cs`（355 行）

**同步模式**：`Manual`。同步量只有 `GunRotation`（`Vector2`，装 `LaserBarrel` 的 x/y 欧拉角，L51）。

**这是一个"AtG 吊舱 + 炸弹投放器"**：DFUNC 本身不造成伤害，它做两件事——把 `AtGCam` 当作瞄准镜、把 `Bomb` 实例摆到 `LaserBarrel` 位姿上（L297-328）。

**`PostLateUpdate()` 是全部逻辑（L167-260）**：
- `func_active`（= 被选中）才跑。
- 扳机（`FireKey` / VR 轴）边沿触发，冷却 `Time.time - FiredTime > FireDelay`（默认 3s），并且 `AllowFiringWhenGrounded || !Taxiing`。
- **相机朝向**：VR 用左右手（`* Quaternion.Euler(0, 60, 0)` 硬编码的 60° 偏置）；桌面用头部朝向（`StickATGScrToFace_DT` 时把 `AtGScreen` 也贴到脸前 `ATGScrDist` 处）；编辑器里用车头。
- `AGMCamRotSlerper = Slerp(..., ZoomLevel * 220f * DeltaTime)`，`ZoomLevel = AtGCam.fieldOfView / 90`——**FOV 越小转得越慢**（放大后瞄准更稳）。
- 把 `AtGCam` 的局部 z 欧拉角抹成 0（L226-229）去掉滚转。
- `LaserBarrel.rotation = AtGCam.transform.rotation`（L231）——**炮口永远和瞄具同向，没有独立瞄准。**
- **Dolly zoom（L234-246）**：转动 < 2.5°/帧 时按 `Atan(100*0.5/dist)` 推近（那个 100 是"目标距离上相机视锥的高度"）；转得快就拉回 FOV 80。
- **每 0.3s `RequestSerialization()`**（L247-253）同步炮口朝向——**不做插值以外的高频同步**。
- 非选中状态（L255-259）：`Slerp` 把 `LaserBarrel` 拉向同步来的 `GunRotation`。

**开火（L261-296）**：`PullTrigger()` → 若 `TriggerFireDelay == 0` 直接 `FireLaser_Owner()`，否则先广播 `FireLaser_SoundEvent`（**让别人先听到充能声**），再 `SendCustomEventDelayedSeconds(nameof(FireLaser_Owner), TriggerFireDelay)`。

**`FireLaser()`（L297-328）**：投弹和 AAM/AGM 一样走对象池；位置姿态直接取 `LaserBarrel`；初速取 `SAVControl.CurrentVel`；**另外还会遍历 `ToggleBoolDisabler[]`，把里面任何 `AnimOn == true` 的 DFUNC 通过 `SendCustomEvent("SetBoolOff")` 关掉**（L320-327）——交叉关闭动画开关的机制。

**`SetBoolOn/Off` 用 `boolOnTimes` 计数（L329-342）**：多人/多次选中时不要互相踩掉动画 bool。

**`SFEXT_G_PilotEnter` 里的 `boolOnTimes = 0`**（L127）是退出前的归零，和上面的计数配合。

---

### `DFUNC_Flares.cs`（201 行）

**同步模式**：`NoVariableSync`。

**核心机制（L138-191）**：每发干扰弹做三件事：
1. `NumFlares--`，播 `FlareLaunch`，刷 HUD。
2. 触发粒子：`SequentialLaunch` 时逐个轮流 `Emit`（`NextFlare` 索引循环）；否则**所有 `FlareParticles` 各 `Emit` 一次**。`Emit` 数量优先取粒子系统 `emission.GetBurst(0).count.constant`（**让粒子系统和 HUD 上的"每发几颗"保持一致**），没有 burst 配置就 `Emit(1)`。
3. **把 `SaccAirVehicle` 的干扰计数 +1**：
   ```csharp
   private string[] CMTypes = { "NumActiveChaff", "NumActiveFlares", "NumActiveOtherCM" };
   SAVControl.SetProgramVariable(CMTypes[FlareType], (int)...GetProgramVariable(...) + 1);
   SendCustomEventDelayedSeconds("RemoveFlare", FlareActiveTime);   // FlareActiveTime 秒后 -1
   ```
   `FlareType` 0/1/2 → 箔条/红外/其他，对应 `SaccAirVehicle.NumActiveChaff / NumActiveFlares / NumActiveOtherCM`（[SaccAirVehicle.cs:491-493](../../../../unity/project/map2/Assets/SaccFlightAndVehicles1.8.1/SaccFlightAndVehicles/Scripts/SaccAirVehicle/SaccAirVehicle.cs#L491)）。
4. `EntityControl.SendEventToExtensions("SFEXT_G_LaunchFlare")`（L186）——**注意这里发的是 G_ 事件，但代码在 `LaunchFlare()` 里，而 `LaunchFlare()` 是被 `LaunchFlare_Owner()`（`SendCustomNetworkEvent All`）调用的，所以在所有客户端各发一次是吻合的。**

**发射节流（L107-136）**：首次按下立刻发一发，之后按住时每 `FlareHoldDelay`（默认 0.3s）发一发。`LaunchFlare_Owner()` 里循环 `NumFlare_PerShot` 次（L192-199）。

**补给（L99-106）**：每收到一次 `SFEXT_G_ReSupply` 回 `Max(Floor(reloadspeed), 1)` 发，**至少 1 发**；只有"没满"时才 `EntityControl.ReSupplied++`（让补给站判断是不是还需要继续供弹）。

**这个文件是"消耗品加/减计数"范式最干净的样例**：任何会影响导弹行为的干扰物都该这么写——**加一个瞬时计数，`SendCustomEventDelayedSeconds` 定时减回去**，读的人（`SAV_AAMController`）只看计数值。

---

## 关键字段速查

### 所有 DFUNC 都有的三个注入字段

| 字段 | 类型 | 谁写 | 说明 |
|---|---|---|---|
| `EntityControl` | `SaccEntity` | `SaccEntity.Start()` 的 `TellDFUNCsLR()` 路径 | `[System.NonSerialized]`；`SFEXT_L_EntityStart` 时才保证有效 |
| `LeftDial` | `bool` | `TellDFUNCsLR()` | true = 左拨盘 → 读 `Oculus_CrossPlatform_PrimaryIndexTrigger`；false → `Secondary` |
| `DialPosition` | `int` | `TellDFUNCsLR()` | 拨盘上的位置，本组 6 个文件都没用 |
| `SAVControl` | `UdonSharpBehaviour` | 编辑器里拖 | 指向同车的 `SaccAirVehicle`。**用 `GetProgramVariable` 读 `CurrentVel` / `Taxiing` / `FinalWind`**，不是强类型 |

### 各文件的专属关键字段

| 文件 | 字段 | 作用 |
|---|---|---|
| AAM | `AAMLockAngle`(15) / `AAMLockTime`(1.5) / `LockTimeABDivide`(2) / `LockTimeMinDivide`(.2) | 锁定锥角与锁定耗时（红外弹随油门缩短） |
| AAM | `AAMMaxTargetDistance`(6000) | 可锁定最大距离 |
| AAM | `MissileType`(0雷达/1红外/2其他) | **决定锁定条件**（红外要目标引擎开着）**和 `SAV_AAMController` 用哪个干扰计数做对抗** |
| AAM | `SendLockWarning` / `LoseLockWhenFired` / `AllowNoAmmoLock` / `HighAspectPreventLock` | 行为开关 |
| AAM | `AAMLaunchPoint` / `AAMInheritVelocity` / `AAM`(预制体) | 弹丸投放 |
| AAM | `AAMIdle` / `AAMTargeting` / `AAMTargetLock` | 三段**音效 GameObject 开关**（不是 AudioSource 播放，是 `SetActive`） |
| Gun | `GunAmmoInSeconds`(12) | `[UdonSynced]` 弹药，**单位是秒** |
| Gun | `_firing` / `Firing` | `[UdonSynced]` + `FieldChangeCallback`；顺带 `KeepAwake_++/--` 和动画 bool |
| Gun | `RecoilForce` / `GunRecoilEmpty` | 后坐力大小与作用点（后者非空则会旋转） |
| Gun | `BulletSpeed` | 前置量光环要用，**必须和粒子速度一致** |
| Gun | `TargetingTransform` | 目标判定用哪个 forward（默认车头） |
| AGM | `AGMTargetsLayer`(1<<26) | SphereCast 找"高价值目标"的层 |
| AGM | `LockableLayermask`(默认含 Default/Environment/Walkthrough/OnBoardVehicle) | 打地锁地的层 |
| AGM | `TrackedTransform` / `TrackedObjectOffset`（+ `_Local` 版本） | 锁定点 = `Transform.TransformPoint(Offset)` |
| AGM | `AGMUnlocking` / `AGMUnlockTimer` / `TriggerTapTime` | 双击时序状态机 |
| Bomb | `BombLaunchPoints[]` / `BombPoint` | 多挂架轮流投放 |
| Bomb | `BombDelay` / `BombHoldDelay` | 最小间隔 / 按住连投间隔 |
| Bomb | `FireSyncDelegate` | 把同步委托给炮塔脚本 |
| Bomb | `WorldParent` | 弹丸的父级（移动原点系统用）；不填则 `SetParent(null)` |
| Laser | `FireDelay`(3) / `TriggerFireDelay` | **冷却秒数**（不是弹药）/ 发火延迟 |
| Laser | `LaserBarrel` / `AtGCam` / `AtGScreen` | 炮口、瞄准镜、屏幕 |
| Laser | `GunRotation` | `[UdonSynced] Vector2`，炮口朝向的 x/y 欧拉角 |
| Laser | `StickATGScrToFace_DT` / `ATGScrDist` | 桌面端把屏幕贴在脸前 |
| Flares | `FlareType`(0/1/2) | 对应 `NumActiveChaff` / `NumActiveFlares` / `NumActiveOtherCM` |
| Flares | `FlareActiveTime`(4) | 干扰生效时长，到点 `RemoveFlare()` |
| Flares | `FlareHoldDelay`(.3) / `NumFlare_PerShot` / `SequentialLaunch` | 连投节流 / 每次几发 / 逐个轮流还是全放 |
| 全部 | `FullReloadTimeSec` + `FullXXX` + `reloadspeed = FullXXX / FullReloadTimeSec` | 补给速率范式 |

---

## 收到的事件（SFEXT_*）

下表只列**这 6 个文件里真正实现了的方法**（`√` = 实现了）。空格 = 没实现（`SendCustomEvent` 对不存在的方法是无害的）。

| 事件 | AAM | Gun | AGM | Bomb | Laser | Flares | 语义 |
|---|:--:|:--:|:--:|:--:|:--:|:--:|---|
| `SFEXT_L_EntityStart` | √ | √ | √ | √ | √ | √ | 初始化（唯一可靠的时机） |
| `SFEXT_O_PilotEnter` | √ | √ | √ | √ | √ | √ | 本地上机 |
| `SFEXT_O_PilotExit` | √ | √ | √ | √ | √ | √ | 本地下机 |
| `SFEXT_G_PilotEnter` | √ | √ | √ | √ | √ | √ | 全员：`numUsers++`，0→1 时 `SetActive(true)` |
| `SFEXT_G_PilotExit` | √ | √ | √ | √ | √ | √ | 全员：`numUsers--`，1→0 时 `SetActive(false)` |
| `SFEXT_P_PassengerEnter` | √ | | √ | √ | | | 乘客上机，刷弹药显示 |
| `SFEXT_G_Explode` | √ | √ | √ | √ | √ | √ | 爆炸：弹回满 + 动画归位（+ Bomb 可掉一颗） |
| `SFEXT_G_RespawnButton` | √ | √ | √ | √ | √ | √ | 重生：弹回满 |
| `SFEXT_G_ReSupply` | √ | √ | √ | √ | | √ | 补给站供弹：回 `Max(Floor(reloadspeed),1)` |
| `SFEXT_G_ReArm` | √ | √ | √ | √ | | √ | 直接转发到 `ReSupply()` |
| `SFEXT_O_TakeOwnership` / `SFEXT_O_LoseOwnership` | √ | √ | √ | √ | | | 所有权转移：维护 `IsOwner` |
| `SFEXT_O_OnPickup` / `SFEXT_O_OnDrop` | √ | √ | √ | √ | | | 手持模式：转发到 PilotEnter/Exit |
| `SFEXT_G_OnPickup` / `SFEXT_G_OnDrop` | √ | √ | √ | √ | | | 手持模式全局对应 |
| `SFEXT_O_OnPickupUseDown` / `Up` | √ | √ | √ | √ | | | 手持扳机 |
| `SFEXT_G_TouchDown` / `SFEXT_G_TakeOff` | √/— | √/√ | | | | | Gun 用它维护 `Grounded`；AAM 触地清锁定计时 |

**被调用的自定义方法（非 SFEXT_，由别的脚本直呼）**：

| 方法 | 谁调 | 用途 |
|---|---|---|
| `DFUNC_Selected()` / `DFUNC_Deselected()` | `SaccEntity` 拨盘逻辑 | 切换武器 |
| `KeyboardInput()` | `SAV_KeyboardControls` | 键盘快捷键 |
| `ReInitNumMissiles()` / `ReInitNumFlares()` / `ReInitAmmo()` | 外部改车 | 改完 `FullXXX` 后重算补给速率 |
| `DelegatedFire()` | `FireSyncDelegate` 脚本 | 委托开火（Bomb） |
| `EnableWeapon` | **DFUNC 发出**，弹丸脚本实现 | 点燃弹丸（不是 DFUNC 收的） |

---

## 发出的事件

### 广播给全车的 `SFEXT_*`

| 事件 | 发出者 | 行号 | 说明 |
|---|---|---|---|
| `SFEXT_G_LaunchFlare` | Flares | L186 | 每发干扰弹一次（在 All 网络事件里，所以各客户端各发一次） |
| `SFEXT_O_AAMLaunch` | AAM | L714 | **只在拥有者本地发**；`SAV_SyncScript` 等用它做同步/特效 |
| `SFEXT_O_AGMLaunch` | AGM | L350 | 仅 `IsOwner`（L349 包着） |
| `SFEXT_O_BombLaunch` | Bomb | L477 | 仅 `IsOwner` |
| `SFEXT_L_AAMTargeted` | AAM → **目标方**的 `SaccEntity` | L727 | 发给**被锁定那辆车**（`AAMCurrentTargetSAVControl.EntityControl.SendEventToExtensions`），且只有对方舱内有人（`InVehicle`）才发。`SAV_EffectsController` 收到后播锁定告警 |
| `SFEXT_L_WakeUp` | Bomb | L442 | 投弹前若本机不是领航者，先把车唤醒 |

### 网络事件（`SendCustomNetworkEvent`）

| 目标 | 方法 | 发出者 | 说明 |
|---|---|---|---|
| All | `LaunchAAMs_Event(ushort TargetID)` | AAM L707 | 传目标索引 |
| All | `AAMLockedTrue` / `AAMLockedFalse` | AAM L354-356、L712 | 同步"锁上/脱锁"的瞬时事件（`AAMLockedTrue` 有 `[NetworkCallable]`，`AAMLockedFalse` 没有——见"存疑"） |
| Others | `TargetedAlarm(ushort TargetID)` | AAM L545 | 每秒一次，只发给**其他**玩家（发射方自己不播告警） |
| All | `LaunchAGMs_Event(Vector3)` | AGM L591 | 传锁定点世界坐标 |
| All | `LaunchBombs_Event` | Bomb L290 | 无参数 |
| All | `LaunchFlare_Owner` | Flares L124、L129 | 命名带 `_Owner` 但其实是 All 广播 |
| All | `FireLaser_SoundEvent` / `FireLaser_Event` | Laser L270、L276 | 声音与弹丸分开广播（声音可以提前） |
| All | `SetBoolOn` / `SetBoolOff(bool LeaveOn)` | 5 个文件 | 动画 bool，用 `boolOnTimes` 引用计数 |

### 对弹丸的调用

`USB.SendCustomEvent("EnableWeapon")` —— AAM L674 / AGM L538 / Bomb L431 / Laser L318。
**这是 DFUNC 与武器脚本之间唯一的耦合点。**`EnableWeapon` 由 `SAV_AAMController` / `SAV_AGMController` / `SAV_BombController` / `SAV_HitScanShot` 实现；Bomb 在载具已死且 `DropBombOnDeath_InstantExplode` 时还会额外 `SendCustomEvent("Explode")`。

### 对 `SaccAirVehicle` 的写入

| 写入 | 发出者 | 说明 |
|---|---|---|
| `SetProgramVariable(CMTypes[FlareType], n+1 / n-1)` | Flares L184、L190 | 干扰计数 |
| `SetProgramVariable("ReSupplied", n+1)` | 所有用整数的 DFUNC | 让补给站知道还需不需要继续供弹 |
| `EntityControl.KeepAwake_++ / --` | Gun L71、L79 | 直接字段自增（不是 `SetProgramVariable`），开火时不让车休眠 |

---

## 与其他子系统的接口

```
                     ┌──────────────────────┐
                     │      SaccEntity      │  IsOwner / AAMTargets[] / CenterOfMass
                     │  Dial_Functions_L/R  │  OutsideVehicleLayer=17 / OnboardVehicleLayer=31
                     └───────┬──────────────┘  SendEventToExtensions() / SetProgramVariable("EntityControl")
                             │  (SFEXT_* 广播 + 字段注入)
        ┌────────────────────┼────────────────────┐
        │                    │                    │
   ┌────▼─────┐    ┌─────────▼────────┐   ┌───────▼───────┐
   │  DFUNC_* │───▶│ 弹丸（Instantiate）│──▶│ 命中 & 伤害    │
   │ (本组 6) │    │ EnableWeapon      │   │ 在这里！       │
   └────┬─────┘    └───────────────────┘   └───────────────┘
        │
        ├─▶ SaccAirVehicle：GetProgramVariable("CurrentVel" / "Taxiing" / "FinalWind")
        │                  SetProgramVariable("ReSupplied" / "NumActiveFlares" / ...)
        │                  EntityControl.KeepAwake_
        ├─▶ SAV_KeyboardControls：SendCustomEvent("KeyboardInput")
        ├─▶ SAV_SoundController / SGV_EffectsController：GetProgramVariable("AllDoorsClosed")
        ├─▶ EXT_Turret（FireSyncDelegate）：SendCustomEvent("DelegateFire")
        └─▶ HUD 元素：UnityEngine.UI.Text / TMP_Text / Transform（弹药条、目标框）
```

### 接口清单（按"你要对接谁"来查）

| 对象 | 接口 | 方向 | 备注 |
|---|---|---|---|
| `SaccEntity` | `EntityControl.IsOwner` / `.InVR` / `.Holding` / `.InVehicle` / `.dead` / `.Piloting` / `.Occupied` / `.MySeat` / `.MyEnterTime` / `.VehicleSeats[]` / `.CenterOfMass` / `.OutsideVehicleLayer` / `.OnboardVehicleLayer` / `.IsOwner` / `.AAMTargets[]` / `.KeepAwake_` | 读 | 强类型字段，直接点 |
| `SaccEntity` | `SendEventToExtensions(name)` / `SetProgramVariable` / `GetProgramVariable` / `GetExtention(typeName)` | 调 | `GetExtention` 会同时搜 `ExtensionUdonBehaviours` + 两个 Dial 数组 |
| `SaccEntity` | `ToggleStickSelection(UdonSharpBehaviour)` | 调 | 键盘切换选中 |
| `SaccAirVehicle`（`SAVControl`） | `GetProgramVariable("CurrentVel")` → `Vector3` | 读 | 弹丸初速 |
| | `GetProgramVariable("Taxiing")` → `bool` | 读 | 地面禁射 |
| | `GetProgramVariable("FinalWind")` → `Vector3` | 读 | `DisallowFireIfWind` 时判 `sqrMagnitude > 0` |
| | `AAMCurrentTargetSAVControl` / `.AfterburnerOn` / `.EngineOutput` / `.ThrottleAfterburnerPoint` / `._EngineOn` / `.EntityControl._dead` / `.EntityControl.wrecked` | 读 | **AAM 锁定条件**，直接强类型访问 |
| | `SetProgramVariable("ReSupplied", int)` | 写 | 补给计数 |
| | `SAVControl.SetProgramVariable(CMTypes[FlareType], int)` | 写 | 干扰计数 |
| `SAV_KeyboardControls` | `SendCustomEvent("KeyboardInput")` | 收 | 键位配在 `Lfunc1..10` / `Rfunc1..10` |
| 弹丸脚本 | `EnableWeapon` / `Explode` | 发 | 见上文 |
| `EXT_Turret` 等 | `DelegateFire` / 回调 `DelegatedFire()` | 双向 | Bomb 的 `FireSyncDelegate` |
| `SAV_SoundController` / `SGV_EffectsController` | `GetProgramVariable("AllDoorsClosed")` | 读 | 决定舱内外音（Bomb） |
| HUD | `UnityEngine.UI.Text`、`TMPro.TextMeshPro`、`TMPro.TextMeshProUGUI`、`Transform[] AmmoBars`、`Transform TargetIndicator/GUNLeadIndicator/AAMTargetIndicator` | 写 | 三种文本组件各有一个字段 |
| 弹丸层 | `SaccEntity` / `SAV_*Controller` 内的命中判定（`WeaponDamageVehicle`、`AAMDamage` 等） | **本组不涉及** | 见 `SAV_HitScanShot.cs:75` 的 raycast、`:110` 的 `BeamDamage / Armor`、`SAV_AAMController.cs:634-717` 的伤害公式 |

**伤害链路（本组之外，但必须知道）**：
- **机炮**：命中靠粒子/`SAV_HitScanShot` 自己 `Raycast(141329)`，伤害 `= BeamDamage / 目标 Armor`，经 `WeaponDamageVehicle()`；水面/爆炸半径走 `SplashDamage`。
- **导弹/炸弹**：`SAV_AAMController` / `SAV_AGMController` / `SAV_BombController` 里 `AAMDamage`（可选 `AAMDamage_AbsoluteMode` × `FullHealth`）× 距离衰减 / `Armor`。
- **导弹对抗**：`SAV_AAMController` 读目标 `SaccAirVehicle` 的 `MissilesIncomingHeat/Radar/Other` 与 `NumActiveFlares/Chaff/OtherCM`，本组 Flares 写的就是后者。

---

## 坑与陷阱

### 通用坑

1. **`SFEXT_L_EntityStart` 之前一切都是 null**。`EntityControl` 是在 `SaccEntity.Start()` 里注入的（[SaccEntity.cs:389-396](../../../../unity/project/map2/Assets/SaccFlightAndVehicles1.8.1/SaccFlightAndVehicles/Scripts/SaccEntity.cs#L389)）。在 `Start()` / `Awake()` 里用 `EntityControl` 必然空引用。
2. **DFUNC 不进 `ExtensionUdonBehaviours`**。放进去了会收到两次事件（两个数组都被遍历），而且 `TellDFUNCsLR()` 不会给你设 `LeftDial`，VR 扳机就会一直读右手轴。
3. **不塞进 Dial 数组 → 键盘键完全失效**。`ToggleStickSelection()` 靠 `Array.IndexOf` 找你，找不到就什么都不干，也不报错。
4. **`ToggleStickSelection()` 是"切换"，不是"选中"**。同一个键按第二次会取消选中。想重入就要自己处理 `Selected` 状态。
5. **`TriggerLastFrame` 必须在上机时置 true**（AAM L191、AGM L269、Bomb L206、Laser L98）。否则玩家上机时如果 VR 扳机已经按着，会立刻走火。
6. **`NumPreInstatiated` 只是个预造数，不是上限**。池空了就 `Instantiate`，所以理论上可以无限造（会一直涨 `transform.childCount`）。对象池的判据是 `transform.childCount - NumChildrenStart`，**`NumChildrenStart` 必须在任何 `Instantiate` 之前取**（都在 `SFEXT_L_EntityStart` 里，顺序是对的）——你自己写的话千万别先造弹丸再记 `NumChildrenStart`。
7. **`DisallowFireIfWind` 的实现是 `return`，不是"跳过这一帧"**。在 AAM L364-368 里它直接 `return` 掉整个 `Update()`，会顺带跳过 `Hud()` 和音效状态更新；在 Gun L298-302 里它 `return` 掉整个 `LateUpdate()`——**`_firing` 会保持上一次的值不变，如果风是"开火中途"才出现的，武器会卡在持续开火状态**。写新武器时建议改成只跳过开火分支。
8. **`[NetworkCallable]` 的覆盖不一致**。`AAMLockedFalse`（L735）没有 `[NetworkCallable]`，但它也被 `SendCustomNetworkEvent(All, ...)` 调用（L356、L712）。`AAMLockedTrue`（L730）有。这看起来是有意为之（也许旧版 SDK 兼容），但**如果你在新版 SDK 上遇到"脱锁事件只有本地生效"的怪现象，这里是第一个要查的地方**。
9. **`NetworkCalling.InNetworkCall` 只在 Bomb 里判**。Bomb L306 用 `if (NetworkCalling.InNetworkCall)` 包住 IsOwner 翻转，AAM/AGM/Laser 直接就用 `NetworkCalling.CallingPlayer`。**别照抄 Bomb 那半句**——它是为了应对 `LaunchBombs_Event` 也会被本地直呼的场景。
10. **`CurrentVel` 读的是 `SAVControl.GetProgramVariable("CurrentVel")`，不是刚体速度**。而且这一串代码在"拥有者路径"和"非拥有者路径"下**取位姿的方式不同**（拥有者用刚体位姿，非拥有者用 transform 位姿 + 速度外推）——这是为了对齐物理帧，改动时两边都要看。
11. **`SendCustomEventDelayedSeconds` 的定时器不随对象销毁取消**。Flares L185 用它在 `FlareActiveTime` 后减计数；如果这期间车辆重生/爆炸（L94-98 把 `NumFlares` 回满了但**没有清掉待触发的 `RemoveFlare`**），计数会被多减一次，可能变成负数。`NumActiveFlares` 是给导弹做对抗判定的，负数会让干扰永远生效或行为诡异。
12. **补给速度有下限**：`Max(Floor(reloadspeed), 1)`——所以只要补给站还在发 `SFEXT_G_ReSupply`，**每轮至少回 1 发**。`reloadspeed` 本身可能 < 1（小弹药量 / 长补给时间），此时 `FullReloadTimeSec` 完全不准（tooltip 自己承认 "Can be inaccurate because it can only reload by integers per resupply"）。
13. **`ReSupplied++` 的条件各文件不一**：Gun 是 `if (SAVControl && GunAmmoInSeconds != FullGunAmmoInSeconds)`，Bomb 是 `if (SAVControl && NumBomb != FullBombs)`，AAM/AGM 没有 `SAVControl &&` 这半句（AAM L244-245）——AAM/AGM 如果 `SAVControl` 只被赋值成 `UdonSharpBehaviour` 强类型引用（实际是 `SaccAirVehicle`），`!=` 比较是安全的，但**语义上不一致**，排查"补给站不停供弹"时要一个个看。

### AAM 专属

14. **`Update()` 里 `if (NumAAMTargets != 0)` 包住了开火逻辑**（L332）：**场景里没配任何 `AAMTargets` 时，AAM 根本开不了火**，即使配置看起来全对。这是最容易踩的一个坑。
15. **`AAMTargets[AAMTarget]` 的越界风险**：`FixedUpdate` L423 无条件访问 `AAMTargets[AAMTarget]`，如果 `AAMTargets.Length == 0` 就是空数组访问。有 `AAMTarget` 默认 0 和 `NumAAMTargets` 两种保护路径，但**只有 `Update` 里那个检查**。
16. **目标数组的轮询索引有个小 bug**（L494-500）：当 `AAMTargetChecker == AAMTarget` 且**还没到数组末尾**时，`AAMTargetChecker++` 被执行两次（`else if` 落到 `else if (AAMTargetChecker > NumAAMTargets - 1)` 之前先自增），会**跳过一个目标**。影响是"某个目标可能要多等一圈才被检查到"，不是功能性错误，但如果你在调"为什么这个目标锁不上"要记得。
17. **`TriggerLastFrame` 会阻止换目标**（L481 `if (!TriggerLastFrame)`）：**按住扳机的时候不切目标**。这是故意的（开火瞬间不许目标跳），但它同时意味着"按住扳机 + 想把准心挪到下一个目标"无效。
18. **红外弹的锁定速度依赖目标脚本**：`AAMCurrentTargetSAVControl.AfterburnerOn` / `.EngineOutput` / `.ThrottleAfterburnerPoint` 都是**强类型访问 `SaccAirVehicle`**。目标不是 `SaccAirVehicle` 会走 `? :` 的 null 分支（安全）；但**如果目标车的 `ThrottleAfterburnerPoint` 是 0**，`EngineOutput / 0` 会得到 `Infinity`，`Clamp(Infinity, LockTimeMinDivide, 1)` = 1 → 锁定时间等于 `AAMLockTime`。**不会崩，但会比你期望的慢。**
19. **`TargetedAlarm` 广播给 `Others`，但接收方会用收到的索引去查自己场景里的 `AAMTargets[TargetID]`**（L718-724）。**所有人的 `AAMTargets` 数组顺序必须完全一致**，否则告警会发错人。这也是"目标数组是手工维护"的代价。
20. **`SENDTARGETED_INTERVAL = 1`**：锁定告警每秒一次，别期望它跟锁定音效同步。
21. **`AAMLocked` 是 `FieldChangeCallback` 属性**（L92-104），setter 会写动画 bool。直接改 `_AAMLocked` 会绕过动画。

### Gun 专属

22. **机炮没有弹药数，只有"秒"**。UI 上的弹药条读的是 `GunAmmoInSeconds / FullGunAmmoInSeconds`，所以显示的"剩余百分比"实际是"还能开火多久"，跟现实中弹数没关系。
23. **`Firing` 的 setter 有副作用**（L61-87）：会动 `EntityControl.KeepAwake_`。`OnDisable()` 里再设一次 `Firing = false`（L330-333）——**如果你在别处直接改 `_firing`，`KeepAwake_` 计数就会永久失衡，车会一直醒着（性能问题）或永远睡下去（武器不工作）**。
24. **`Grounded` 完全靠 `SFEXT_G_TouchDown / TakeOff` 维护**，初始值是 `false`（= 在空中）。如果车辆初始化时没有正确发出起飞/触地事件，`AllowFiringGrounded` 的行为就是错的。
25. **前置量光环要填 `BulletSpeed`**。留 0 的话 `vintercept()` 走 `missilespeed <= 0` 分支，算出的交汇时间会趋于无穷/巨大，光环会飞到天上去（L579-580 有保护但结果没意义）。
26. **`HUDControl` 没配时用本地玩家头部位姿**做目标角度基准（L365、L522）。**这意味着瞄准判定跟着玩家的头转，而不是跟着飞机**——配 `TargetingTransform` 是唯一能固定"机身朝向"的办法。

### AGM 专属

27. **`SphereCastAll` 那个 `150` 是半径，单位是米**。也就是说目标离准星 150m 以内都可能被选中，然后取"夹角最小"的。这不是"瞄准锥"，是"球"——注释自己承认（L380）。
28. **`LockableLayermask` 里必须包含你自己车的层，然后代码会把 `OnboardVehicleLayer` 减掉**（L293）。如果你把 `LockableLayermask` 配成不含自己车的层，`RaycastLock` 反而会穿过自己车打到后面的东西；如果配了个包含自己车但 `OnboardVehicleLayer` 设错，你就会锁住自己。
29. **非凸 MeshCollider 的最近点算不准**（L100-103）。用 `collider.transform.position` 代替 `ClosestPoint`——**大块地形的锁定点会偏到地形的原点**。这是已知妥协。
30. **`SetTarget` 找不到碰撞体时退化到 `transform.root`**（L121-133）。AGM 自己的 `transform.root` 可能是车辆或者空物体（取决于层级）——高空锁地时锁定点会飘。注释说 "hopefully a non-moving object"。
31. **锁定点用局部坐标存储是刻意的**：它让"锁定后移动的物体"（船、升降台）能被正确跟踪。**不要改成存世界坐标**，否则移动平台上投出的导弹会偏。
32. **双击阈值 0.4s 是硬编码的**（L336、L321），而且 `TriggerTapTime` 每帧累加。**帧率低或手速慢就锁不上/发射不出**，VR 里尤其难受。
33. **`AGMUnlocking` 逻辑要求"已锁定 + 单击"才进入倒计时**；连续乱按会导致"解锁 → 重新锁定"来回跳（每次都要重走射线）。这是设计如此，不是 bug，但对玩家不友好。

### Bomb 专属

34. **`Recoil` 用的是 `-RecoilDirection.forward`**（L443），方向默认就是车头，所以 `Recoil > 0` 是**往后推**（后坐力）。想让它"往前推"得摆一个反向的 transform。tooltip 说得很清楚但很容易看漏。
35. **`Recoil` 只在 `EntityControl.IsOwner` 时施加**（L440），而**弹药/弹丸投放是所有客户端都执行的**。所以非拥有者的画面里弹丸会往下掉，但没有车辆被推动——**这是设计（只有拥有者跑物理），别以为是同步 bug**。
36. **`WorldParent` 不填就 `SetParent(null)`**（L398）。本来是"移动原点系统（moving origin）"的支持；如果你的场景车辆本身在动（比如在移动的航母上），**不填 `WorldParent` 的话弹丸会跟着航母走，效果完全错**。
37. **手持模式改车辆层与碰撞体**（L156-188）。退出时靠 `SFEXT_G_PilotExit` 和 `SFEXT_G_RespawnButton` 双保险还原。**如果你在手持状态下直接 `SetActive(false)`（比如 `SFEXT_G_PilotExit` 里 numUsers 归零时的路径），还原代码也会跑**——但如果你用别的方式销毁/禁用了炸弹 DFUNC，车辆的层和碰撞体就可能永久停在错误状态。

### Laser 专属

38. **`FireDelay` 是冷却，不是弹数**。把 `FireDelay` 配成 0 会变成按住无限连发（因为边沿检测每秒能触发很多次……实际受 `TriggerLastFrame` 限制，但确实可以很快）。
39. **`FireLaser_Owner` 用 `SendCustomEventDelayedSeconds` 延迟调用**（L271）。如果在这段时间里玩家下机/切武器，**事件照样会触发**，弹丸从一个已经不存在的状态里发出来——配 `TriggerFireDelay > 0` 时要小心。
40. **`ToggleBoolDisabler` 会在开火时把别人的动画 bool 关掉**（L320-327）。如果你的 DFUNC 有自己的 `AnimOn` 变量且不希望被关，就别把它放进这个数组。
41. **`PostLateUpdate` 里每帧 `RequestSerialization()` 只有 0.3s 节流**（L247-253）。`GunRotation` 是 `UdonSynced`，高延迟下炮口会"跳"。这是默认配置下的已知妥协。
42. **`Bomb` 为 null 时 `SFEXT_L_EntityStart` 里 `NumChildrenStart` 的用途失效**（L90-95 只在 `if (Bomb)` 里实例化），但 `NumChildrenStart` 无论如何都记了（L76）。无害，但别指望"池里有东西"。

### Flares 专属

43. **`SequentialLaunch` 的"超时重置"判断写反了**（L147）：`if (Time.time - FlareLaunchTime > 5) { NextFlare = 0; }`——`FlareLaunchTime` 在 L140 刚被赋成 `Time.time`，所以这个条件**永远为假**。`NextFlare` 只会在数组末尾回绕，不会因为"很久没发射"而重置到第 1 个发射点。**想让序列每次从头开始，需要另存一个"上次发射时间"再比较。**
44. **`FlareParticles[x]` 没有 null 检查**（L150 的 SequentialLaunch 分支里有 `if (FlareParticles[NextFlare])`，但 L176 的非序列分支没有）。数组里留空槽会空引用。
45. **`NumFlares` 在 `SFEXT_G_RespawnButton` / `SFEXT_G_Explode` 里被回满，但已在计时中的 `RemoveFlare` 不会取消**（见通用坑 11）。
46. **`SFEXT_G_LaunchFlare` 是 G_ 前缀但只在 All 网络事件路径里发**（L186）。如果你手写代码"本地"调用 `LaunchFlare()`，事件就会在本地多发一次。
47. **`FlareType` 的 `CMTypes` 映射（L32）是 `NumActiveChaff / NumActiveFlares / NumActiveOtherCM`**，而 AAM 的 `MissileType` 是 `0=Radar, 1=Heat, 2=Other`。**索引是一致的**（0 配 0、1 配 1、2 配 2），所以 `FlareType` 和 `MissileType` 同号才会互相克制——配错就完全失效且没有任何报错。
48. **`LaunchKey`（默认 X）和拨盘 `Selected` 是"或"关系**（L110）。**意味着这个键在没选中武器时也能放干扰弹**——如果你把 X 键同时配给了别的功能就会撞车。

### 跨文件的共性坑

49. **`SetProgramVariable` 传错类型不会报错，只会静默变成默认值**。本组大量使用 `(int)SAVControl.GetProgramVariable("NumActiveFlares")` 这种写法——**如果变量名拼错了，`GetProgramVariable` 返回 null，cast 会得到 0 或抛异常**，行为不可预期。改这些代码时务必对照 `SaccAirVehicle` 里的真实字段名。
50. **`AnimFiredTriggerName != string.Empty` → `DoAnimFiredTrigger`**（AAM L132、AGM L154、Bomb L114、Laser L77）——**留空字符串就完全不会触发动画**。`DoAnimBool` 是个独立的开关，两者互不影响，很容易只配了一个。

---

## 存疑 / 没看懂的地方

1. **`AAMLockedFalse` 没有 `[NetworkCallable]`**（L735）却被 `SendCustomNetworkEvent(NetworkEventTarget.All, ...)` 调用（L356、L712）。我不知道这是 VRChat SDK 的某个版本兼容写法、还是漏标。**没有实测验证过"多人环境下脱锁事件是否真的发到了其他人"。**
2. **AAM 目标扫描的换目标条件，优先级与"是否要求 LOS"很难定论**（L466-479）。整个 `if` 的实际结合方式是：
   `( A && B && C && D && E && F ) || G || H || I`
   其中 A=LOS 成功、B=射线命中层 == `OutsideVehicleLayer`、C=角度 < `AAMLockAngle`、D=比当前目标更正对、E=距离够、F=`!NextTargetSAVControl || (aspect/engine 检查)`；G/H/I 是"当前目标滑行 / 发动机关机 / 已消失 / 被遮挡"的旁路。

   由此有两个可验证的结论：
   - **左侧为假时 G/H/I 仍能让整个条件成立**，所以 A（LOS）并不总是必要条件。其中 H 要求 `!AAMTargets[AAMTarget].activeInHierarchy`，而候选刚被 `if (TargetChecker.activeInHierarchy)` 检查过，H 在"候选 == 当前目标"时恒为假；真正会绕过 LOS 的只有 I（当前目标被遮挡 >0.25s）。**也就是说：当一个已经被遮挡超时的目标还挂着时，代码允许把一个"同样被遮挡"的候选换进来，只要求 C/D/E/F 成立。** 看起来是"目标钻进地形时赶紧换一个"的有意设计，代价是这条路径上 LOS 没被验证。
   - **F 里的 `!NextTargetSAVControl` 在 `||` 左端**，候选是"没有父级 / 父级不是 `SaccAirVehicle`"的假靶子时 aspect/engine 检查会被跳过（合理），但它**不能**单独救活一个角度或距离不满足的候选——这点和我第一遍读出来的不一样，记在这里防止误读。
3. **`Gun.vintercept()` 在 `missilespeed <= 0` 时 `return (tgtorg - fireorg).magnitude / missilespeed`**（L579-580）——分母是 0，结果是 `Infinity` 或 `NaN`。注释没解释，我怀疑这是遗留的防崩写法（`FireDelay` 那个变量名在 L580 也叫 `missilespeed`，是从别的脚本抄过来的）。**`BulletSpeed = 0` 时期望什么行为，我没找到答案。**
4. **`DFUNC_Laser` 的 `NumChildrenStart` 和 `InstantiateWeapon()` 的池**：`SFEXT_L_EntityStart` 里 `NumChildrenStart = transform.childCount`（L76）之后才 `Instantiate`（L80-85）。但 `Laser` 的 `InstantiateWeapon()` **没有** `SetActive(false)`，而 `FireLaser()` 里会 `NewBomb.SetActive(true)`（L310）。**默认预制体是不是自带的 inactive？没验证。**如果不 inactive，一上机就会在炮口看到一个没发射的弹丸。
5. **`DFUNC_AGM` 的 `SFEXT_G_TouchDown` 没实现**（AAM 有、Gun 有），所以触摸地面不会清 AGM 的锁定计时/状态。不确定是有意（TV 制导本来就不该因为触地脱锁）还是遗漏。
6. **`AGM` 的 `AtGCam.transform.LookAt(...)` 用的是 `TrackedTransform_Local`**（L472）——**本地锁定的结果**。多人环境下别人锁定的目标点在你的机器上不存在（`TrackedTransform` 才是同步来的），所以**非拥有者看到的相机指向可能是错的**。我没有找到把 `TrackedTransform` 用于相机的地方，怀疑这是个 bug（或者非拥有者根本不跑这段代码——但 `func_active` 只由 `DFUNC_Selected()` 控制，而选中是本地行为……**待验证**）。
7. **`DFUNC_Bomb` 没标 `[UdonBehaviourSyncMode]`**（L11），即默认 `Manual`。但整个文件没有 `[UdonSynced]` 字段，也没有 `RequestSerialization()` 调用。**这是"应该改成 NoVariableSync 但忘了"还是别的机制依赖 Manual？** 直接改同步模式前建议先确认 Bomb 预制体上没有别的脚本依赖同步。
8. **`DFUNC_Gun` 的 `Selected_HUD` / `Set_Active` / `Set_Inactive` 被 `SendCustomNetworkEvent(All)` 调用**（L133、L140 等），但它们**都没有 `[NetworkCallable]` 标注**（L220、L229、L239、L244）。同样地，`DFUNC_Gun` 用的是 `[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]` + `_firing`。**这些"没标注却被网络调用"的方法在本组里出现了 4 处**（Gun 的 4 个、AAM 的 `AAMLockedFalse`），规律不明。
9. **`DFUNC_Flares` 的 `SFEXT_G_PilotEnter/Exit` 里 `gameObject.SetActive`**（L70、L77）会把这个 DFUNC 的整个物体（包括 `HUDText_flare_ammo`！）关掉。**如果 HUD 文本是这个 DFUNC 的子物体，没上机时它就不可见**——但别的 DFUNC 的 HUD 文本字段（如 `HUDText_Bomb_ammo`）也在类似结构里。**没验证预制体层级，不确定这是设计还是踩坑。**
10. **`DFUNC_Bomb` 的 `KeyboardInput_InstantFire` 走 `TryToFire()`（L501），而 `TryToFire` 里 `NumBomb--` 最终会走到 `LaunchBomb()`**。但 `KeyboardInput` 路径**不会**设 `TriggerLastFrame`、也**不会**走 `Update` 里 `DisallowFireIfWind` 的检查（L368-372 在 `Update` 里）。**风场禁用对该路径无效。** 这个我是从代码结构推断的，没实测。
11. **各个 `ReSupply()` 都用 `Mathf.Max(Mathf.Floor(reloadspeed), 1)`**，但 **Gun 例外**：Gun 用的是 `GunAmmoInSeconds + reloadspeed`（浮点累加，L190）。所以**只有机炮的补给是连续可调的**，其余四种都被"整数化"卡住了。这是不是有意的（机炮是连续量）？看起来是，但值得在改补给节奏时留意。
12. **`DFUNC_AAM` 的 `_AAMLocked` 是 `[System.NonSerialized]` 且没有 `[UdonSynced]`**（L92），但 `AAMLockedTrue/False` 是网络事件。**这意味着"锁定"不是持久同步状态，晚加入的玩家不会知道别人锁定了谁。** 对玩法影响应该在"被锁定告警"上——新加入者不会收到告警直到下一次每秒广播。**没验证。**
13. **`DFUNC_Laser` 没有 `SFEXT_O_TakeOwnership/LoseOwnership` 处理**（其他 4 个都有），也没用 `EntityControl.IsOwner` 做任何判断，`IsOwner` 是本地的 `[System.NonSerialized]` 字段（L52）且只在 `SFEXT_O_PilotEnter/Exit` 里改。**所有权中途转移时 Laser 的 `IsOwner` 会不一致**——影响的是 `FireLaser_Event` 里的 owner 交换逻辑（L286-296）。**没实测过表现为什。**
14. **`DFUNC_Flares` 的 `LaunchKey` 在 VR 里也是 `Input.GetKey`**，也就是说 **VR 玩家要么靠拨盘选中，要么靠键盘**。`Update` 的 `if (Input.GetKey(LaunchKey) || Selected)` 在 VR 默认 `Selected == false` 时会读 VR 轴——**但 `LaunchKey` 本身在 VR 手柄上按不到**。所以 VR 玩家必须用拨盘。这是设计（我不确定）。
15. **`SaccEntity.OutsideVehicleLayer` 默认 17、`OnboardVehicleLayer` 默认 31，而 AAM 的 LOS 射线层掩码是硬编码的 `133137`**（不读任何配置）。**如果你把车辆放在别的层、或者项目里层索引被改过，LOS 判定和 AGM 的层掩码（`2065`、`141329` 等）都会失效。** 这些魔数在本组里出现 6 次以上，改层要全局搜。
