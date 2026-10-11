# 03 · DFUNC 飞行系统类

> 本文件是 `SaccFlightAndVehicles 1.8.1` 通读系列的第 3 篇，负责 **`Scripts/DFUNC/` 里的飞行系统 11 个文件**。
> **读源码时间**：2026-10-11 ｜ **范围**：11 个文件 / 3,002 行（Catapult 440、AltHold 408、Brake 319、Canopy 314、Cruise 308、Flaps 279、Hook 242、VTOLAngle 226、Gear 200、Limits 193、ThreeDThrustToggle 73）
> 事件前缀、`SendEventToExtensions` 派发路径、拨盘机制见 `00-总览与SaccEntity.md`；武器类 DFUNC 见 `02`。
> 为核实**事件名与计数器语义**，另外对 `SaccEntity.cs` / `SaccAirVehicle.cs` / `SaccGroundVehicle.cs` 做了 5 次定向 grep（正文中凡引用它们都标了行号）；除此之外没有读本组以外的源码。

---

## 一句话职责

`DFUNC_*` 是**挂在载具左右拨盘上的单个飞行子功能**。每个文件一个"开关式功能件"，套路完全统一：自己读 VR 扳机 / 键盘 → 自己往 `SAVControl`（`SaccAirVehicle` / `SaccSeaVehicle` / `SaccGroundVehicle`）写程序变量 → 自己收发 `SFEXT_*` 事件 → 自己点亮一个 MFD 图标（`Dial_Funcon`）。

本组 11 个是**飞行辅助与机体机构**（不含武器/雷达/干扰弹，那些在 `02`）：

- **自动驾驶/辅助**：`AltHold`（三轴自动驾驶 + 直升机悬停）、`Cruise`（定速巡航）、`Limits`（G/AoA 限制器）
- **机构与气动**：`Gear`（起落架）、`Flaps`（襟翼）、`Brake`（气动刹车 + 地面刹车）、`Canopy`（座舱盖）、`VTOLAngle`（VTOL 角度轴）、`ThreeDThrustToggle`（3D 推力开关）
- **起飞/拦阻**：`Catapult`（弹射器）、`Hook`（尾钩拦阻索）

### 统一契约（11 个文件全都遵守）

| 成员 | 类型 | 作用 | 谁写 |
|---|---|---|---|
| `SAVControl` | `UdonSharpBehaviour` | 载具主控（**所有跨脚本通信都靠它的 `Set/GetProgramVariable`**） | Inspector |
| `EntityControl` | `SaccEntity` | 中枢：事件总线、拥有者、中心点、座位 | SaccEntity L385-400 |
| `LeftDial` / `DialPosition` | `bool` / `int` | 在哪个拨盘、第几格 | SaccEntity `TellDFUNCsLR()` |
| `Dial_Funcon`(+`_Array`) | `GameObject` | MFD 上的"功能已开"图标（`_Array` = 多块 MFD） | 各 DFUNC 自己 |
| `DFUNC_Selected()` / `DFUNC_Deselected()` | 事件 | 拨盘选中/取消（VR 里同时兼"脚本开关"：多数文件在 Selected 里 `SetActive(true)`、Deselected 里 `SetActive(false)`） | 拨盘控制脚本 |
| `KeyboardInput()` | 事件 | 键盘按下时调一次（**唯一例外是 `Brake`**，它自己读 `KeyCode`，见下） | 键盘控制脚本 |
| `SFEXT_L_EntityStart()` | 事件 | 唯一初始化入口 | SaccEntity L418 |

> ⚠️ DFUNC **不在** `ExtensionUdonBehaviours[]` 里，但照样收到全部 `SFEXT_*` —— 因为 `SendEventToExtensions` 也遍历 `Dial_Functions_L/R`（见 `00`）。
> ⚠️ 本组代码**大量把 `gameObject.SetActive()` 当"这个功能现在要不要跑"的总开关**（`Update`/`FixedUpdate` 会自动停，而自定义事件照收）。改这些脚本时别乱动 active 状态。

---

## 每个文件逐个讲

### 总表

| 文件 | 行 | Sync 模式 | 状态真源 | 开关入口 | 主要改动 SAVControl 的变量 | 备注 |
|---|---|---|---|---|---|---|
| `DFUNC_Catapult.cs` | 440 | NoVariableSync | 本地布尔（网络事件传播） | 拨盘扳机 / `AutoLaunch` / `KeyboardInput` | `DisableTaxiRotation`、`DisablePhysicsApplication`、`Taxiinglerper` | 唯一带 `[DefaultExecutionOrder(10000)]`；直接改 `Transform`+`Rigidbody` |
| `DFUNC_AltHold.cs` | 408 | NoVariableSync | 本地布尔 | 拨盘扳机 / `KeyboardInput` | `JoystickOverride(r)`、`ThrottleOverride(r)` | **三轴 PID，写在 `FixedUpdate`** |
| `DFUNC_Brake.cs` | 319 | **Manual** | `BrakeInput`（唯一同步变量） | 拨盘扳机**按住** / 自己的 `KeyCode` | `ExtraDrag` | 地面刹车 + 气动刹车 |
| `DFUNC_Canopy.cs` | 314 | NoVariableSync | 本地布尔 | 拨盘扳机 / `KeyboardInput` | `ExtraDrag`；座位 `numOpenDoors` | 破舱、自动关舱、舱盖音效 |
| `DFUNC_Cruise.cs` | 308 | **None** | 本地布尔 + `SetSpeed` | 拨盘扳机 / `KeyboardInput` | `ThrottleOverride(r)`、`PlayerThrottle` | **完全不联网** |
| `DFUNC_Flaps.cs` | 279 | NoVariableSync | 本地布尔 | 拨盘扳机 / `KeyboardInput` | `ExtraDrag/ExtraLift/ExtraVelLift/MaxLift/VelStraightenStr*` | 加性记账最多 |
| `DFUNC_Hook.cs` | 242 | NoVariableSync | 本地布尔 | 拨盘扳机 / `KeyboardInput` | 直接改 `Rigidbody.velocity`；反手锁 Brake | 射线抓拦阻索 |
| `DFUNC_VTOLAngle.cs` | 226 | **Manual** | `VTOLAngle`（唯一同步变量） | 拨盘扳机 / `PageUp`/`PageDown` | `VTOLAngle`、`VTOLAngleInput`、`VTOLenabled` | 唯一有插值/外推的非拥有者侧 |
| `DFUNC_Gear.cs` | 200 | NoVariableSync | 本地布尔 | 拨盘扳机 / `KeyboardInput` | `ExtraDrag`、`DisableGroundDetection` | 收轮时关地面探测 |
| `DFUNC_Limits.cs` | 193 | NoVariableSync | 本地布尔 | 拨盘扳机 / `KeyboardInput` | `Limits`（0..1） | 只算，执行在 SAV |
| `DFUNC_ThreeDThrustToggle.cs` | 73 | **None** | 转交 `SAV_ThreeDThrust` | 拨盘扳机 / `KeyboardInput` | `_ThreeDThrustActive`（别的脚本） | 最小的一个，也最糙 |

### DFUNC_Catapult.cs（440 行）

- **探测**：`OnTriggerEnter` L184-268。**只有 `Piloting` 为真（=驾驶者本人在座）才可能挂弹射器**（L187）。命中要求 `layer == CatapultLayer`（默认 24，L22）且与弹射器前向夹角 `< MaxAttachAngle`（默认 15°，L20）。
- **两种碰撞盒**：拥有者用"小盒"（x/z 归零，L84-90，精确对齐），非拥有者用 8×40 的大盒（L77-83）去找弹射器。`SFEXT_L_EntityStart` L74 初始化成小盒。
- **对齐**：`AlignToCatapult`（默认 true，L33）在挂上瞬间把飞机旋转吸附到弹射器朝向（**保留自己的俯仰角**，L210），并把位置推到弹射器正上方、再把弹射器对到探测器的 Z 位置（L219-226）。
- **挂上后的锁定**：L237-246 分别给 `SaccEntity`/`SAVControl`/`Gear` 加锁（`DisableTaxiRotation`+1、`DisablePhysicsApplication`+1、`GearFunc.DisableGearToggle`+1），并让载具无敌 `GsAveragingTime*2` 秒（L248-249，防止瞬时停止吃 G 伤害）。这些 +1 由 `DisableOverrides()`（L370-387）配对 -1。
- **锁定期每帧**：`Update` L323-328 把飞机硬钉在弹射器上（位置/旋转/速度/角速度全清）。**只有拥有者会跑这段**（`Piloting && OnCatapult`，非拥有者的 `Piloting` 是 false）。
- **发射判定很怪**：`!CatapultTransform.gameObject.activeInHierarchy`（L330）——弹射器靠"动画结束时把自己 GameObject 关掉"来宣告完成。速度取上一帧位移差 `/DeltaTime`（L339），**世界作者可以在弹射器 Animator 所在 GameObject 的名字里写 `speed=25` 来强制指定发射速度**（L342-355，`Contains("speed=")` + `Split("=")` + `float.TryParse`）。
- **网络**：`CatapultLockIn` / `LaunchCatapult` / `CatapultLockOff` 都是 `SendCustomNetworkEvent(All)`；非拥有者收到 `CatapultLockIn` 后走 `EnableToFindAnimator()`（L152-170）——**打开 3 秒**，用大碰撞盒去缓存弹射器的 `Animator`，然后自行关闭。3 秒内没摸到任何弹射器 → 非拥有者没有发射动画，也不解析 `speed=`。
- 发事件：`SFEXT_O_LaunchFromCatapult`（L406，拥有者）+ `SFEXT_G_LaunchFromCatapult`（L417，所有人）、`SFEXT_G_CatapultLockIn/LockOff`（L431/L437）。
- **`AutoLaunch`**（L26-30）：不用拨盘、自动发射；`AutoLaunchDelay` 至少给 1 秒（注释说是留给同步）。

### DFUNC_AltHold.cs（408 行）→ 见下一节详解

### DFUNC_Brake.cs（319 行）

- **两个刹车共用一个 `BrakeInput`（0..1，唯一的 `UdonSynced` 变量）**：`AirbrakeStrength`（默认 4，当"阻力"用）与 `GroundBrakeStrength`（默认 6，当"力"用）。
- **输入**：`Selected`（拨盘选中）时读 VR 扳机当"按住"（L184-193）；同时**自己直读键盘 `KeyboardControl`（默认 `B`，L20/L195）**——全组唯一这么做的，原因见它的 Tooltip：键盘控制脚本只能发事件、而刹车需要"按住"。
- **地面刹车**（L200-230，只在 `Taxiing`）：在 `GroundBrakeForcePosition`（默认 `EntityControl.CenterOfMass`，L70）施加 `ForceMode.VelocityChange` 的力；`Speed < GroundBrakeSpeed`（默认 40 m/s）才生效；若脚下压着刚体（`GDHitRigidbody`，船/移动平台）则把目标速度对齐到那个刚体的速度而不是 0。
- **气动刹车**：不施力，改 `ExtraDrag`（L236-241）——**"先减去上一帧加的、再加这一帧的"**（`LastDrag`）。
- **非拥有者侧只为了动画**：`EnableForAnimation()`（L138-146）由网络事件打开、3 秒后自关（L300-309），声音在远端本地播放。
- 反手锁接口：别的脚本可以 `DisableGroundBrake`+1 关掉地面刹车（`_DisableGroundBrake` 用 FieldChangeCallback 同步，L32-42），`Hook` 就是这么干的。

### DFUNC_Canopy.cs（314 行）

- **初始状态是"开舱"**：`SFEXT_L_EntityStart` 里延迟 **10 秒**调 `CanopyOpeningStart`（L62），注释明说是因为 `SendEventToExtensions` 的事件顺序不保证、必须错开一帧以上。`eventRunOnce`（L217）保证只做一次。
- **开/关**：`CanopyOpening` L184 / `CanopyClosing` L218，都是 `SendCustomNetworkEvent(All)`；两者都用 `[CanopyOpen/CanopyBroken]` 做早退保护（幂等）。
- **副作用记账**（± 成对，用 `DragApplied` 等布尔防重复）：
  - `ExtraDrag += CanopyDragMulti-1`（L60 已经把 Inspector 值减 1）
  - 座位 `numOpenDoors` ±1（L200-213 / L235-248）：`EffectedSeats` 为空则改**所有**座位（默认空）
  - `SoundControl.SendCustomEventDelayedSeconds("UpdateDoorsOpen", …)`（L214/L249）：打开/关闭的**延迟值分别用 `CanopyOpenTime` / `CanopyCloseTime`**
- **自动逻辑**（`Update` L163-173，**所有客户端都跑**）：`AirSpeed > CanopyBreakSpeed`（50）→ 破舱；`AirSpeed > CanopyAutoCloseSpeed`（20）→ 自动关。
- 破舱 `CanopyBreakOff` L273-290：Animator bool `canopybroken`，也加阻力。
- `CanopyCloseOnEnter` / `CanopyOpenOnExit`（默认都 false）在进出座时自动开关舱（L83-95）。
- 事件出口全是**延迟 1 帧**的转发方法（L252-268，注释解释原因）。

### DFUNC_Cruise.cs（308 行）→ 见下一节详解

### DFUNC_Flaps.cs（279 行）

- **默认状态 = 放下**（`DefaultFlapsOff=false` → `SFEXT_L_EntityStart` L73 调 `SetFlapsOn`）。
- 5 种效果同时记账（Inspector 里的"倍率"在 `SFEXT_L_EntityStart` L62-64 被换算成**加性增量**）：
  `ExtraDrag`、`ExtraLift`、`ExtraVelLift`、`MaxLift`（+`FlapsExtraMaxLift`）、`VelStraightenStrPitch/Yaw`（×`FlapsStraightenMulti`）。
- **升力跟攻角走**：`Update` L136-164 里，若 `SAVControl.PitchDown`（负攻角）就**摘掉** `ExtraLift`/`MaxLift`，攻角回正再加回来。
- **状态不联网**：`SetFlapsOn/Off` 既被本地直接调（`SFEXT_L_EntityStart`/`SFEXT_G_Explode`/`SFEXT_G_RespawnButton`），也被网络事件调（`ToggleFlaps` L255-265、`SFEXT_O_OnPlayerJoined` L266-277）。迟到玩家靠 `OnPlayerJoined` 里"当前状态 ≠ 默认状态"才补播一次网络事件。
- 事件出口：`SFEXT_O_FlapsOn` / `SFEXT_O_FlapsOff`（L250 / L209）。
- 桌面玩家收起襟翼时会把整个 GameObject 关掉（L208，前提是自己是拥有者）。

### DFUNC_Hook.cs（242 行）

- **抓索**：`HookDown && !Hooked` 时从 `HookDetector` 向下 `Physics.Raycast(…, 2f, HookCableLayer)`（L126）；命中 → 记录 `HookedLoc`/`HookedTime`，广播 `SetHooked`（放 `hooked` 动画 trigger）。
- **拦阻**（`FixedUpdate` L158-172，**要求 `Taxiing`**）：`velocity += -CurrentVel.normalized * HookedBrakeStrength * DeltaTime`（默认 55），速度小于该值就直接置零 → **停住**。
- **绷断**：`Vector3.Distance(position, HookedLoc) > HookedCableSnapDistance`（默认 120 m）→ 按"本应 2 秒停住、还剩多少时间"扣血（L141-146：`HookedDelta=0` 时直接掉满血），2 秒内没停住才扣、5 秒内才放拉索声（L153-154）。
- **反手锁刹车**：抓索期间 `DisableBrake()` 给 `BrakeFunction.DisableGroundBrake` +1（L221-228），释放时 -1。
- 事件出口：`SFEXT_O_HookDown` / `SFEXT_O_HookUp`（L205 / L217）。
- ⚠️ 放下尾钩时给 `Dial_Funcon_Array` 传的是 **GameObject 而不是 bool**（L181/L188：`SetActive(Dial_Funcon)`），UdonSharp 会当"`Dial_Funcon != null`"处理 → **数组里的图标恒为 true**。

### DFUNC_VTOLAngle.cs（226 行）

- 同步链：**输入 → `SAVControl.VTOLAngleInput` → `SAVControl.VTOLAngle` → 本脚本的同步字段 `VTOLAngle` → `RequestSerialization`**（L90/L96-97/L175）。
- 拥有者 `LateUpdate` L84-144：`PageUp/PageDown`（可改）或 VR 扳机+手部 Z 位移改角度；非 VR 时**不需要选中拨盘也一直可用**（`!InVR || Selected`，L88）。
- 限速同步：调整期间每 `SyncUpdateRate`（默认 0.25 s）同步一次，停止后再补一次（L127-142）。
- 非拥有者 `LateUpdate` L145-176：`Mathf.MoveTowards` 平滑追 `NewVTOLAngle`；`VTOL360` 打开时做**最短路径绕圈**处理（L147-170）。
- `OnDeserialization` L178-204 只对非拥有者做事。
- ⚠️ 同名程序变量：本脚本有自己的 `VTOLAngle`，`SAVControl` 也有 `VTOLAngle`，靠 `Get/SetProgramVariable` 区分对象，读代码时极易混。

### DFUNC_Gear.cs（200 行）

- 初始**放下**：`SFEXT_L_EntityStart` 调 `SetGearDown()`（L50，字段初值 `GearUp=true` 所以这个调用会真的执行）。
- `SetGearUp` L130-153 / `SetGearDown` L154-175 都是**加性记账**：`ExtraDrag ± (LandingGearDragMulti-1)`（默认 1.3→0.3），收起时把 `SAVControl.DisableGroundDetection` **+1**（并清 `GroundedLastFrame`/`GDHitRigidbody`）——**收起落架 = 关掉地面探测**。
- `ToggleGear` L176-190：`AllowToggleGrounded`（默认 true）为真就跳过下望射线；否则用 `Physics.Raycast(CenterOfMass, -up, GearCheckDistance, 133121)` 检查净空。
- 收放间隔：`AllowToggleDuringTransition`（默认 true）为真就直接放行，否则要等 `TransitionLength`（默认 5 s）。
- `DisableGearToggle`（int + FieldChangeCallback，L36-45）是给别人的锁（`Catapult` L234/L374 用它）；`KeyboardInput`/`Update` 检查 `_DisableGearToggle`。
- 事件出口：`SFEXT_G_GearUp` / `SFEXT_G_GearDown`（L151 / L173）。
- 迟到玩家对齐：`SFEXT_O_OnPlayerJoined` L191-197 **只在"轮子已收起"时**补发 `SetGearUp`（因为新实例的默认状态是"放下"）。

### DFUNC_Limits.cs（193 行）

- 唯一输出：`SAVControl.Limits`（0..1，**乘在操纵权限上的系数**，SAV 侧执行），只在 `FlightLimitsEnabled && Piloting && !Grounded` 时刷新（L154）。
- 两个限制器：G 限制（`VertGs`）与 AoA 限制（`AngleOfAttack`），取 `Mathf.Min`（L167）。
- **默认参数几乎等于关掉 G 限制**：`GLimiter_Begin_Pos=35`、`GLimiter_Pos=40`（L19-21）；真正起作用的是 AoA：`10 → 14`（L27-29）。负 G 的默认值 -1 会在 `SFEXT_L_EntityStart` L50-54 被镜像成正值的对称值。
- 开关：`ToggleLimits` L180-191，**重新打开的条件是 `VTOLAngle == VTOLDefaultValue`**（L184）——VTOL 没回默认位就开不了。
- 落地/入水时 `Limits` 强制复位成 1（L173/L175）；`SetLimitsOff` 也复位（L114）。
- `SFEXT_O_EnterVTOL` → 强制关掉限制（L83-87）。
- 事件出口：`SFEXT_O_LimitsOn` / `SFEXT_O_LimitsOff`（L104 / L115）。

### DFUNC_ThreeDThrustToggle.cs（73 行）

- 全部逻辑就是 `ToggleThreeD()`（L18-23）：读 `SAV_ThreeDThrust._ThreeDThrustActive` 取反后写回、顺便切 `Dial_Funcon`。
- 触发点：VR 扳机（`Update` L54-71）、`KeyboardInput`、`SFEXT_G_Explode`/`SFEXT_G_RespawnButton`（L40-53，只在"当前是开的"时关掉它）。
- ⚠️ `SFEXT_L_EntityStart` 里 `Dial_Funcon.SetActive(...)` **没有空判断**（L26），忘了拖引用就会报错；其余 10 个文件全都写了 `if (Dial_Funcon)`。
- ⚠️ 切换只发生在**按下的那个客户端**，没有网络事件、没有 `OnPlayerJoined` 补偿。

---

## 自动驾驶与辅助系统（AltHold / Cruise）详解

两个脚本长得像、**但控制的目标量完全不同**，先看对照：

| | `DFUNC_AltHold` | `DFUNC_Cruise` |
|---|---|---|
| 写哪个变量 | `JoystickOverride`（Vector3，三轴） + 直升机模式下 `ThrottleOverride` | 只写 `ThrottleOverride`（float） |
| 抢哪个计数器 | `JoystickOverridden`（操纵杆）+ `ThrottleOverridden`（直升机） | `ThrottleOverridden` |
| 执行位置 | **`FixedUpdate` L215**（物理帧，`if (AltHold && IsOwner)`） | **`FixedUpdate` L214**（`if (func_active)`） |
| 目标 | 定姿态：止住高度变化 / 定高（非直升机）、悬停（直升机） | 定速：`SetSpeed` 对比 `velocity.magnitude` |
| 状态"跑起来"的前置 | `AltHold=true` + GameObject 为 active + `IsOwner` | `func_active=true`，**只在 `Piloting` 为真时才可能被置真** |
| 同步 | 无（网络事件传播） | 无（完全本地，连 `OnPlayerJoined` 补偿都没有） |
| 开关入口 | `ActivateAltHold`/`DeactivateAltHold`（public）、`ToggleAltHold`（**private**）、拨盘、`KeyboardInput` | `SetCruiseOn`/`SetCruiseOff`（public）、拨盘、`KeyboardInput` |

### AltHold 控制律（`FixedUpdate` L215-330）

前置量（L219-224）：`DeltaTime = Time.fixedDeltaTime`；`localAngularVelocity` = 机体坐标角速度；`localVelocity` = 机体坐标速度；`upsidedown = Dot(Vector3.up, rot*Vector3.up) > 0 ? 1 : -1`（倒飞时取 -1）。

**① 俯仰（唯一一个"两个模式不同"的轴）**

```
非直升机 L234:  error = velocity.normalized.y - (localAngularVelocity.x * upsidedown * 2.5f)
                ↑ 目标：世界竖直速度分量 → 0（止住爬升/下降）
直升机   L230:  MovementErrorz = Clamp(Clamp(localVelocity.z*AutoHoverStrengthPitch(5),
                                -AutoHoverMaxAngleSpeedPitch(20), +20), -AutoHoverMaxPitch(10), +10)
                error = SignedAngle(rot*forward, ProjectOnPlane(rot*forward, up), rot*right) - MovementErrorz
                ↑ 目标：姿态角 → 0（改平），并叠加"前飞就往后仰"的速度前馈
PID      L237-244: I += error*dt（无夹具，L238 的 clamp 被注释掉了）
                D = (error - lastError)/dt
                x = Clamp(Pp*error + Pi*I + Pd*D, -1, 1)
默认增益           Pp = AltHoldPitchProportional = 1，Pi = 1，Pd = .1（Inspector，L20-24）
```
- **符号约定（正 = 低头）**：下降时 `velocity.y<0` → `error<0` → `x<0`；而"止住下降"必须抬头 ⇒ **`RotationInputs.x < 0` 才代表抬头，`>0` 代表低头**。直升机分支同理（`SignedAngle` 在抬头时为负）。所以第一次读到 `error` 的名字会反直觉，别照着"error 为正 = 要往上"去改。
- `- (localAngularVelocity.x * upsidedown * 2.5f)` 是**硬编码的阻尼项**（不是可调增益），系数 2.5 与 `Pd` 无关。

**② 滚转（L246-271）**

```
errorRoll = rotation.eulerAngles.z，>180 时减 360
直升机 L252: errorRoll -= Clamp(Clamp(localVelocity.x, -AutoHoverMaxAngleSpeedRoll(20), +20)
                                * AutoHoverStrengthRoll(5), -AutoHoverMaxRoll(10), +10)   // 侧滑前馈
非直升机 L256-266: |errorRoll|>90 视为倒飞 → 折半并把 x 反向
errorRoll = -errorRoll                                    // L268 取反
z = Clamp(Rp*errorRoll + Rd*D, -1, 1)
默认 Rp = AltHoldRollProportional = .01，Rd = .1（L26-27）
```
> ⚠️ 用的是**世界欧拉角的 Z 分量**当滚转角——只有在偏航 ≈ 0/180 时才成立；偏航 ±90（朝东/朝西）时滚转跑到 `eulerAngles.x` 上，改平行为会出错。见坑 8。

**③ 偏航（L273-277）**：`errorYaw = -localAngularVelocity.y` → **纯粹把偏航角速度压到 0**（没有航向保持），`Yp = 15`、`Yd = .1`。

**④ 内部 G/AoA 限制（L279-287，仅非直升机）**：给自己算一个 `Limits`
`GLimitStrength = Clamp(-VertGs/GLimiter(12) + 1, 0, 1)`、`AoALimitStrength = Clamp(-|AoA|/AoALimiter(15) + 1, 0, 1)`，取小后**只乘在俯仰上**（`x *= Limits`）。注释写着这是"旧版飞行限制实现"，与 `DFUNC_Limits` 那套无关。

**⑤ 输出**：`SAVControl.JoystickOverride = RotationInputs`（L289）。

**⑥ 直升机模式的油门（L290-328）**

```
if (HelicopterMode)
  if (EngineOn)
    if (!InVR && Piloting)                       // L294 桌面：Shift/Ctrl = 临时交还油门
       按下 Shift|Ctrl → ThrottleOverridden-1；否则 Cruise 开着就 +1
    SetSpeed = 0;                                 // ⚠️ L317 每帧无条件清零！
    error = SetSpeed - velocity.y                 // 目标竖直速度 0 = 悬停
    CruiseIntegrator += error*dt，Clamp(Min=-5, Max=5)
    ThrottleOverride = Clamp(Cp*error + Ci*I + Cd*D, 0, 1)
    默认 Cp = CruiseProportional = .1，Ci = .1，Cd = .6（L34-38）
```
> ⚠️ **`SetSpeed = 0`（L317）在读取前无条件执行，所以 `SetCruiseOn()` 里那句 `SetSpeed = AirSpeed`（L339）是死赋值** —— 直升机的"巡航"实际是"**竖直速度=0 的悬停保持**"，不是定速巡航。想做成定速巡航必须改 L317。

### AltHold 状态机

```
                EngineOff(在机上) / TouchDown / 进VTOL / 拨盘再按一次 / KeyboardInput
   ┌──────────────────────────────────────────────┐
   ▼                                              │
[OFF] ──ActivateAltHold()──► [ON] ──(AltHold=true, 计数器 +1, 拨盘+MFD 亮, 发 SFEXT_G_AltHoldOn)
   ▲  │                        │
   │  │                        ├─ SFEXT_O_JoystickGrabbed : 积分器清零、StickHeld=true、
   │  │                        │    **计数器 -1**（玩家临时拿回操纵）——但 AltHold 仍是 ON，PID 还在算
   │  │                        └─ SFEXT_O_JoystickDropped : StickHeld=false、**计数器 +1**（自动驾驶再接管）
   │  └──DeactivateAltHold()────┘   (L171-190: 计数器 -1、JoystickOverride=Vector3.zero、
   │                                积分器清零、发 SFEXT_G_AltHoldOff；直升机模式顺带 SetCruiseOff)
   └── SFEXT_G_EngineOff / G_TouchDown(网络广播) / O_EnterVTOL / O_PilotExit?（**不关**，见坑 9）
```

**要让它真的跑起来，必须同时满足 4 件事（少一件就是"开了没反应"）**：

1. `AltHold == true`（`ActivateAltHold()`）
2. **GameObject 是 active**（`FixedUpdate` 才会被 Unity 调用）—— `ActivateAltHold()` 自己**不做**这一步
3. `EntityControl.IsOwner`（非拥有者只改状态、不跑控制律）
4. `JoystickOverridden` 计数器 > 0（否则 SAV 根本不读 `JoystickOverride`；`ActivateAltHold` 在 `StickHeld` 为真时**不会**加这个计数）

**从外部接管的正确写法**（例如给 AI/NPC 驾驶写扩展）：

```csharp
// 高度保持：补上 ToggleAltHold 里少做的那一步
altHold.gameObject.SetActive(true);
altHold.SendCustomEvent("ActivateAltHold");        // 或直接 altHold.ActivateAltHold();
altHold.SendCustomEvent("SFEXT_O_JoystickDropped"); // 仅在"确实要它接管操纵杆"时补一刀：
                                                   // ActivateAltHold 在 StickHeld=true 时不会 +1 计数器
// 关闭：直接 DeactivateAltHold() 即可（它自己会 SetActive(false)，VR 选中拨盘时除外）
```

> ℹ️ `ToggleAltHold()` 是 **private**（L379），外部调不到；`KeyboardInput()`/拨盘走的是 `ToggleAltHold`，外部请用 `ActivateAltHold`/`DeactivateAltHold`。
> ℹ️ **NPC/AI 驾驶**：`AltHold` 的 `Piloting` 字段只被 `SFEXT_O_PilotEnter` 置真（L89/L97），它只影响桌面 Shift/Ctrl 与 `SetCruiseOn` 的调用；`Cruise` 则**完全**依赖它（见下）。所以如果你不是让真人坐上驾驶座，请自己把 `SFEXT_O_PilotEnter` 送进 `Dial_Functions_L/R`。

### Cruise 控制律与状态机（`DFUNC_Cruise.cs`）

```
FixedUpdate L214-229（只在 func_active 时）:
    error = SetSpeed - VehicleRigidbody.velocity.magnitude        // L219 注意：用速度大小，不是 AirSpeed
    I += error*dt, Clamp(Min=-10, Max=10)
    D = Clamp((error-lastError)/dt, DerivMin=-1000, DerivMax=0)   // ⚠️ DerivMax=0 ⇒ D 项永远 ≤ 0
    ThrottleOverride = Clamp(Cp*error + Ci*I + Cd*D, 0, 1)
    默认 Cp = .13, Ci = .1, Cd(Derivative) = .1
```

```
[OFF] ──SetCruiseOn()──► [ON]
        L242-262: 若 Piloting → func_active=true（桌面还 SetActive(true)）
                  **无条件**给 ThrottleOverridden +1
                  SetSpeed = SAVControl.AirSpeed     ← 外部想设目标速度必须在**这之后**
                  Cruise=true，图标亮，发 SFEXT_O_CruiseEnabled
   │
   ├─ LateUpdate 每帧改 SetSpeed：
   │    桌面 L203-207：`=` 加、`-` 减（Hold，10/s），按住 Shift 是 3 倍速
   │    VR   L146-174：选中拨盘 + 扣扳机时，用**手部 Z 位移**连续覆盖 SetSpeed（`SpeedZeroPoint`）
   │                  （0.4 秒内第二次点扳机 = 关巡航，L163-166）
   │    桌面 L181-200：Shift/Ctrl = **临时交还油门**（计数器 -1），松开再接管
   │
   └─SetCruiseOff() L263-283：若 Piloting → func_active=false（桌面 SetActive(false)）
                              计数器 -1、PlayerThrottle = ThrottleInput、Cruise=false、发 SFEXT_O_CruiseDisabled
     自动触发：EngineOff、G_Explode、G_TouchDown（除非 AllowCruiseGrounded）、进 VTOL、开始反推、O_LoseOwnership
```

**外部接管的坑（这是本组最实用的一条）**：

```csharp
// ❌ 无人载具（没有真人当驾驶员）上这么写 = 油门卡住
cruise.SendCustomEvent("SetCruiseOn");
// → Piloting=false ⇒ func_active 永远是 false ⇒ PID 一次都不跑 ⇒ ThrottleOverride 永不写入
// → 但 ThrottleOverridden 计数器已经 +1 ⇒ SAV 忽略玩家/系统的真实油门输入（读到的 ThrottleOverride 是陈旧值）
```

正确做法（三选一）：
1. **让 `Piloting` 为真**：自己发 `SFEXT_O_PilotEnter` 给 `Dial_Functions_L/R`（推荐，等价于"AI 坐进驾驶座"）。
2. 用 `SetProgramVariable("Piloting", true)`（Udon 里 private 字段也是变量，能写；但依赖变量表命名，属于 hack）。
3. **绕开 `DFUNC_Cruise`**：自己往 `SAVControl` 写 `ThrottleOverride` 并自己维护 `ThrottleOverridden` 计数（或用 `AltHold` 的直升机 `SetCruiseOn`，它不检查 Piloting）。

**无论哪条路径，退出时一定要把计数器还回去**：`SetCruiseOff()` 的减计数**不受 `Piloting` 限制**（L272-276），是唯一的安全回收口。

---

## 起飞与着陆链路（Catapult / Hook / Gear / Flaps / Brake）

### 谁给谁加锁（全是 +1/-1 计数器，靠"只加一次"的布尔配对）

```
DFUNC_Catapult ──+1──► SAVControl.DisableTaxiRotation        （挂弹射器期间禁用转向，L239/379）
               ──+1──► SAVControl.DisablePhysicsApplication   （钉在弹射器上，L244/384）
               ──+1──► DFUNC_Gear.DisableGearToggle           （不许收轮，L234/374）
               ──invincible=true──► SaccEntity                  （L248；发射时 SetInvincibleFor(L364)）
DFUNC_Hook     ──+1──► DFUNC_Brake.DisableGroundBrake         （拦阻期间禁地面刹车，L225/233）
DFUNC_Gear     ──+1──► SAVControl.DisableGroundDetection      （收起落架 = 关地面探测，L136/160）
```
> 三个锁都走 `SetProgramVariable("X", (int)GetProgramVariable("X") ± 1)`，目标脚本用 `FieldChangeCallback` 同步出一个 `bool _X` 给其它代码用（`Brake` L32-42、`Gear` L35-45）。**这些计数器都不联网**，每个客户端各持一份，靠网络事件让各端做同样的 ±1。

### 弹射起飞（Catapult）

```
驾驶者把飞机开/滑到弹射器上（非拥有者用大碰撞盒帮忙找）
  → OnTriggerEnter：layer 命中 + 夹角 < 15° + 有人驾驶
  → 对齐吸附（保留俯仰）→ OnCatapult=true、三把锁 +1、无敌 2×GsAveragingTime
  → 广播 CatapultLockIn（所有人：动画 bool oncatapult、弹射器锁定音、MFD 图标、ShouldTeleport）
  → 每帧把飞机钉在弹射器上（只有拥有者跑）
  → 触发发射：拨盘扳机（扳机 > 0.75，L308-319）/ KeyboardInput / AutoLaunch 计时或全油门
  → CatapultLaunchNow：Launching=true，广播 LaunchCatapult（飞机 Animator 触发 catapultlaunch、
    弹射器 Animator 触发 "launch"），发 SFEXT_O/G_LaunchFromCatapult
  → 弹射器 GameObject 被关闭 ⇒ 下一帧 Update 里发射：velocity = 弹射器位移差/Δt（可被 GameObject 名
    里的 speed=NN 覆盖）、angularVelocity = 弹射器转角差/Δt、三把锁 -1、再无敌 2×GsAveragingTime
  → deadfalse()（延迟事件）解开无敌；若此时已不在驾驶座，顺手补一次 SFEXT_O_PilotExit 清理
```

### 着陆 / 拦阻（Gear + Flaps + Brake + Hook）

```
进场：放起落架（SetGearDown）→ 阻力 +0.3、重新打开地面探测、Dial 图标亮、发 SFEXT_G_GearDown
      放襟翼（SetFlapsOn）→ 阻力 +0.4、升力 +0.35、MaxLift +、VelStraighten ×
      刹车：空中只有气动阻力（ExtraDrag += AirbrakeStrength*BrakeInput）；
            一旦 Taxiing 且 Speed < 40 m/s → 地面刹车在重心处施力（脚下有刚体则对齐该刚体速度）
      尾钩：HookDown 且探测器下 2 m 内有 HookCableLayer → Hooked
            → 拦阻期间钳制 Brake 的地面刹车（谁也别抢）
            → 每物理帧按 55 m/s² 反向减速，速度低于一帧的削减量就硬置零
            → 拖出 120 m 还没停 → 按剩余时间扣血 + 放拉索声 + 释放
落水：SFEXT_G_TouchDownWater → Brake 切 WaterBrakeStrength（默认 1，需要 FloatScript）
触地：SFEXT_G_TouchDown → AltHold 关自己、Cruise 关自己、Limits 把 Limits 复位成 1、Brake 换回地面刹车强度
```

---

## 关键字段速查

### 1) 读取 `SAVControl` 的程序变量（`GetProgramVariable`）

| 变量名 | 类型 | 谁读 | 备注 |
|---|---|---|---|
| `VehicleRigidbody` | Rigidbody | AltHold L71、Cruise L58 | |
| `ControlsRoot` | Transform | Cruise L57、VTOL L42 | VR 手部位置的参考基点 |
| `AirSpeed` | float | Canopy L165/169、Cruise L257、AltHold L339 | m/s |
| `Speed` | float | Brake L176、Canopy L297、Hook L163 | |
| `CurrentVel` | Vector3 | Brake L177/207/283、Hook L165 | 世界速度 |
| `Taxiing` | bool | Brake、Hook、Gear L178、Cruise | 地面/水面 |
| `Piloting` | bool | Brake L179、Hook L179/186、Cruise L160/234、AltHold L387 | ⚠️ SAV 自己的标志，与 `AltHold`/`Cruise` 的**私有同名字段不是一回事** |
| `InVTOL` | bool | Cruise L160/234、AltHold L387 | |
| `Floating` | bool | Brake L86 | 水刹 |
| `GDHitRigidbody` | Rigidbody | Brake L204/280、Gear 写 | 脚下刚体 |
| `ExtraDrag` | float | Brake L236-241、Canopy、Flaps、Gear | **加性累加器**，所有人都在 ± |
| `ExtraLift` / `ExtraVelLift` / `MaxLift` | float | Flaps | 同上 |
| `VelStraightenStrPitch` / `VelStraightenStrYaw` | float | Flaps L67-68/196-197/237-238 | |
| `VertGs` / `AngleOfAttack` | float | AltHold L283-284、Limits L160/166 | |
| `Health` / `FullHealth` | float | Canopy L125、Hook L144（写） | |
| `VTOLAngle` / `VTOLAngleInput` / `VTOLDefaultValue` / `VTOLMaxAngle` / `VTOLMinAngle` / `VTOL360` / `VTOLenabled` / `VTOLAngleTurnRate` | float/bool | VTOL L41-51、Limits L184 | |
| `ThrottleInput` / `ThrottleOverride` / `ThrottleOverridden` / `PlayerThrottle` | float/float/int/float | AltHold、Cruise | |
| `JoystickOverride` / `JoystickOverridden` | Vector3 / int | AltHold | |
| `DisableTaxiRotation` / `DisablePhysicsApplication` | int | Catapult L239-245/379-384 | |
| `DisableGroundDetection` / `GroundedLastFrame` | int / bool | Gear L136-138/160 | |
| `Limits` | float | Limits L114/167/173 | 0..1 |
| `GsAveragingTime` | float | Catapult L249/364 | 无敌时长 = ×2 |
| `RotMultiMaxSpeed` | float | Brake L63 | 刹车音音量归一化 |
| `PitchDown` | bool | Flaps L138 | 负攻角 |
| `ThrottleSensitivity` | float | VTOL L44 | |

跨脚本**计数器语义**（已 grep 核实）：`SaccAirVehicle` L558/L578、`SaccSeaVehicle` L384/L404 用 `FieldChangeCallback` 维护 `_ThrottleOverridden`/`_JoystickOverridden`（`>0` 才生效，L1208/1234/1333/1374/1378），并在**跨过 0 时**额外发 `SFEXT_O_ThrottleOverridden_Activated/Deactivated`、`SFEXT_O_JoystickOverridden_Activated/Deactivated`（L565-589）。⚠️ `SaccGroundVehicle` L1345-1346 是**裸 int，没有回调也没有那两个事件**。

### 2) 写入 `SAVControl` 的程序变量（`SetProgramVariable`）

| 变量名 | 类型 | 写者（行号） |
|---|---|---|
| `JoystickOverride` | Vector3 | AltHold L289（写值）、L184（归零） |
| `JoystickOverridden` | int | AltHold L141/151/161/181 |
| `ThrottleOverride` | float | AltHold L326、Cruise L227 |
| `ThrottleOverridden` | int | AltHold L301/311/336/350/363/371、Cruise L186/196/254/274/288/296 |
| `PlayerThrottle` | float | AltHold L353、Cruise L277 |
| `ExtraDrag` | float | Brake L241、Canopy L196/232/287、Flaps L181/222、Gear L147/169 |
| `ExtraLift` | float | Flaps L142/155/186/227 |
| `ExtraVelLift` | float | Flaps L191/232 |
| `MaxLift` | float | Flaps L147/160/202/243 |
| `VelStraightenStrPitch/Yaw` | float | Flaps L196-197/237-238 |
| `Limits` | float | Limits L114/167/173 |
| `Health` | float | Hook L144 |
| `VTOLAngle` / `VTOLAngleInput` / `VTOLenabled` | float/bool | VTOL L46/97/121/175/208/213 |
| `DisableTaxiRotation` / `DisablePhysicsApplication` | int | Catapult L239/244/379/384 |
| `DisableGroundDetection` / `GroundedLastFrame` / `GDHitRigidbody` | int/bool/Rigidbody | Gear L136-138/160 |
| `Taxiinglerper` | float | Catapult L337 |
| `DisableGearToggle`（对象是 `GearFunc`） | int | Catapult L234/374 |
| `DisableGroundBrake`（对象是 `BrakeFunction`） | int | Hook L225/233 |

### 3) 各文件的可调参数默认值

| 文件 | 参数（默认值） |
|---|---|
| AltHold | `GLimiter=12`、`AoALimiter=15`、俯仰 `P=1/I=1/D=.1`、滚转 `P=.01/D=.1`、偏航 `P=15/D=.1`、`HelicopterMode=false`、巡航 `P=.1/I=.1/D=.6`、`CruiseIntegratorMax/Min=±5`、悬停 `StrengthPitch/Roll=5`、`MaxPitch/Roll=10`、`MaxAngleSpeedPitch/Roll=20` |
| Cruise | `CruiseProportional=.13`、`CruiseIntegral=.1`、`Integrator ±10`、`Derivative=.1`、`DerivMax=0`、`DerivMin=-1000`、`speedMultiplier=1.9438445`（m/s→节）、`AllowCruiseGrounded=false` |
| Brake | `AirbrakeStrength=4`、`GroundBrakeStrength=6`、`WaterBrakeStrength=1`、`GroundBrakeSpeed=40`、`NoPilotAlwaysGroundBrake=true`、`KeyboardControl=B` |
| Canopy | `CanopyOpenTime=0`、`CanopyCloseTime=1.8`、`CanopyBreakSpeed=50`、`CanopyAutoCloseSpeed=20`、`CanopyDragMulti=1.2`、`AnimCanopyBool="canopyopen"`、`AnimCanopyBroken="canopybroken"`、`CanopyCanBreakOff=false` |
| Catapult | `MaxAttachAngle=15`、`CatapultLayer=24`、`AutoLaunch=false`、`AutoLaunchDelay=1`、`AnimTriggerLaunchName="catapultlaunch"`、`AlignToCatapult=true` |
| Flaps | `AnimatorBool="flaps"`、`DefaultFlapsOff=false`、`FlapsDragMulti=1.4`、`FlapsLiftMulti=1.35`、`FlapsVelLiftMulti=1`、`FlapsExtraMaxLift=0`、`FlapsStraightenMulti=1` |
| Gear | `LandingGearDragMulti=1.3`、`AllowToggleGrounded=true`、`GearCheckDistance=2`、`AllowToggleDuringTransition=true`、`TransitionLength=5`、遮罩硬编码 `133121` |
| Hook | `HookedBrakeStrength=55`、`HookedCableSnapDistance=120`、探测器向下 `2f`、`HookCableLayer` |
| Limits | `DefaultLimitsOn=true`、`GLimiter_Begin_Pos=35`、`GLimiter_Pos=40`、`Begin_Neg=-1`、`Neg=-1`（会被镜像）、`AoALimiter_Begin=10`、`AoALimiter=14` |
| VTOLAngle | `SyncUpdateRate=.25`、`VtolUpKey=PageUp`、`VtolDownKey=PageDown` |
| ThreeD | 只引用 `SAV_ThreeDThrust`（`DefaultEnabled` 决定图标初值） |

---

## 收到的事件（SFEXT_*）

| 事件 | 实现者（文件 L） | 作用 / 注意 |
|---|---|---|
| `SFEXT_L_EntityStart` | 全部 11（Catapult L62、AltHold L67、Brake L59、Canopy L55、Cruise L53、Flaps L57、Gear L46、Hook L38、Limits L44、VTOL L39、ThreeD L24） | 唯一初始化广播；此刻 `EntityControl.IsOwner` 可用；**倍率→加性增量的换算都写在这里** |
| `SFEXT_L_OnEnable` | Canopy L64、Flaps L75、Gear L56、Hook L47 | 把当前状态推回 Animator bool。⚠️ 由 `SaccEntity.OnEnable` 发（grep：SaccEntity L700），**不是** Unity 的 OnEnable → DFUNC 自己 SetActive 循环不会触发 |
| `SFEXT_L_WakeUp` / `SFEXT_L_FallAsleep` | Brake L167-168、Flaps L110-117 | 休眠省开销；Brake 休眠时整个 Update 空转 |
| `SFEXT_O_PilotEnter` | AltHold L87、Brake L81、Canopy L77、Catapult L100、Cruise L73、Flaps L79、Gear L69、Hook L62、Limits L69、VTOL L53 | 驾驶者（拥有者）进座。⚠️ **`AltHold/Cruise/Limits` 的 `Piloting` 标志只在这里置真** |
| `SFEXT_G_PilotEnter` | VTOL L61 | 所有人；只用来 SetActive |
| `SFEXT_O_PilotExit` | AltHold L95、Brake L96、Canopy L88、Catapult L112、Cruise L87、Flaps L86、Gear L74、Hook L68、Limits L77 | ⚠️ 多数文件**不负责关闭自己的功能**（AltHold/Cruise 留着状态）→ 见坑 6/9 |
| `SFEXT_G_PilotExit` | Catapult L107、VTOL L65 | 所有人 |
| `SFEXT_L_PassengerEnter` | ⚠️ AltHold L101、Catapult L122、Flaps L90、Gear L78、Hook L88、Limits L117 | ⚠️ **全仓库没有任何地方发它**（grep）→ 死代码，见坑 5 |
| `SFEXT_P_PassengerEnter` | Brake L110、Canopy L97、Cruise L81 | 本地玩家以**乘客**身份进座；由 `SaccEntity.PassengerEnterVehicleLocal()` 广播（L885）。**这才是真事件名** |
| `SFEXT_P_PassengerExit` | Brake L114 | 同上（L895） |
| `SFEXT_G_EngineOn` / `EngineOff` | AltHold L106/110、Cruise L92/96 | Cruise 的 `EngineOn` 还是 `LateUpdate` 的总开关 |
| `SFEXT_G_TouchDown` | AltHold L118、Brake L163、Cruise L111、Limits L172 | AltHold 触地强制关自己（网络广播）；Cruise 触地关（除非 `AllowCruiseGrounded`） |
| `SFEXT_G_TouchDownWater` | Brake L159、Limits L174 | 水刹 / 复位 Limits |
| `SFEXT_G_TakeOff` | Limits L170 | `Grounded=false` |
| `SFEXT_G_Explode` | 全部 11 | ⚠️ 清理力度不一（Cruise 会 `SetCruiseOff`，AltHold 只 `SetActive(false)`）→ 坑 6 |
| `SFEXT_G_RespawnButton` | Canopy L115、Catapult L146、Flaps L102、Gear L95、Hook L84、Limits L122、VTOL L210、ThreeD L47 | 重生按钮 |
| `SFEXT_G_ReSupply` / `SFEXT_G_RePair` | Canopy L121 / L131 | 满血才修舱盖；`RePair` 就是转发给 `ReSupply` |
| `SFEXT_O_EnterVTOL` | AltHold L123、Cruise L116、Limits L83 | 进 VTOL：AltHold 直接关、Cruise 关、Limits 强制关限制 |
| `SFEXT_O_ExitVTOL` | Cruise L122 | |
| `SFEXT_O_StartReversing` / `StopReversing` | Cruise L124 / L130 | 反推时关巡航 |
| `SFEXT_O_TakeOwnership` | AltHold L396、Brake L128、Catapult L127、Gear L83、VTOL L215 | 拿到所有权（AltHold 会在"状态为开"时重新打开 GameObject） |
| `SFEXT_O_LoseOwnership` | AltHold L402、Brake L133、Catapult L132、Cruise L300、Flaps L253、Gear L87、VTOL L220 | 多数只 `SetActive(false)` |
| `SFEXT_O_OnPlayerJoined` | AltHold L128、Canopy L107、Flaps L266、Gear L191、Hook L97、Limits L127 | 迟到玩家对齐：拥有者补发网络事件。⚠️ 本组只有 6 个文件实现（由 `SaccEntity.OnPlayerJoined` L911-916 发） |
| `SFEXT_O_JoystickGrabbed` / `Dropped` | AltHold L135 / L145 | 抓/放操纵杆 → 决定自动驾驶要不要占操纵杆 |
| `SFEXT_O_ThrottleGrabbed` / `Dropped` | AltHold L367/359、Cruise L292/284 | 抓/放油门（桌面还额外用 Shift/Ctrl 等价处理） |

---

## 发出的事件

| 事件 | 发出者（行号） | 语义 |
|---|---|---|
| `SFEXT_G_AltHoldOn` / `SFEXT_G_AltHoldOff` | AltHold L167 / L187 | 自动驾驶开关 |
| `SFEXT_O_CruiseEnabled` / `SFEXT_O_CruiseDisabled` | AltHold L343/357、Cruise L261/282 | 巡航开关（**两个脚本都发同一个名字**，订阅方要兼容） |
| `SFEXT_O_LaunchFromCatapult` | Catapult L406 | 拥有者侧"我发射了" |
| `SFEXT_G_LaunchFromCatapult` | Catapult L417 | 所有人（动画/特效） |
| `SFEXT_G_CatapultLockIn` / `LockOff` | Catapult L431 / L437 | 挂上/离开弹射器 |
| `SFEXT_O_CanopyOpen` / `CanopyClosed` / `CanopyBreak` / `CanopyRepair` | Canopy L259 / L255 / L263 / L267 | 都**延迟 1 帧**转发（L252-268 注释解释原因） |
| `SFEXT_O_FlapsOn` / `SFEXT_O_FlapsOff` | Flaps L250 / L209 | 襟翼开关 |
| `SFEXT_G_GearUp` / `SFEXT_G_GearDown` | Gear L151 / L173 | 起落架（**G 不是 O**，所有人） |
| `SFEXT_O_HookDown` / `SFEXT_O_HookUp` | Hook L205 / L217 | 尾钩（只在拥有者侧发） |
| `SFEXT_O_LimitsOn` / `SFEXT_O_LimitsOff` | Limits L104 / L115 | 限制器开关 |
| （间接）`SFEXT_O_ThrottleOverridden_Activated/Deactivated`、`SFEXT_O_JoystickOverridden_Activated/Deactivated` | 由 SAV 在计数器跨 0 时发（SaccAirVehicle L565-589） | 想做"谁在接管"的 UI 就听这个 |

---

## 与其他子系统的接口

| 对象 | 用法 | 出现处 |
|---|---|---|
| `SAVControl`（`SaccAirVehicle`/`SaccSeaVehicle`/`SaccGroundVehicle`） | 唯一跨脚本通道：`Get/SetProgramVariable`（见上面两张表） | 全部 11 个文件 |
| `SaccEntity` | `IsOwner`、`InVR`、`transform`、`CenterOfMass`、`VehicleSeats[]`、`_dead`、`invincible`、`ShouldTeleport`、`Occupied`（仅编辑器分支）、`SetInvincibleFor(float)`、`SendEventToExtensions(string)`、`GetComponent<Rigidbody>/<Animator>()` | Catapult L186/L248/L364/L391/L430、AltHold L69/L90、Brake L70、Canopy L163/L178/L202、Flaps L104、Limits L186 |
| `Dial_Functions_L/R` + 拨盘控制脚本 | 调 `DFUNC_Selected` / `DFUNC_Deselected` / `KeyboardInput`；给 `LeftDial`/`DialPosition` 赋值 | 全部 11 个 |
| `DFUNC_Gear`（作为 `GearFunc`） | `DisableGearToggle` ±1（需 `FieldChangeCallback` 才反映到 `_DisableGearToggle`） | Catapult L232-236/L372-376 |
| `DFUNC_Brake`（作为 `BrakeFunction`） | `DisableGroundBrake` ±1 | Hook L221-236 |
| `SAV_ThreeDThrust` | `_ThreeDThrustActive`（读写）、`DefaultEnabled`（图标初值） | ThreeD L20-26 |
| `SaccVehicleSeat` | `numOpenDoors` ±1（舱盖 = 车门，用于座椅音效） | Canopy L200-213/L235-248 |
| `SoundControl` | `SendCustomEventDelayedSeconds("UpdateDoorsOpen", t)` | Canopy L214/L249 |
| Animator 约定（字符串） | `"gearup"`、`"instantgeardown"`、`"flaps"`、`"canopyopen"`、`"canopybroken"`、`"hookdown"`、`"hooked"`、`"catapultlaunch"`、`"oncatapult"`、`"launch"`(弹射器)、`BRAKE_STRING="brake"` | 各文件 |
| 输入 | `Input.GetAxisRaw("Oculus_CrossPlatform_PrimaryIndexTrigger"|"…SecondaryIndexTrigger")`（由 `LeftDial` 选）、`Input.GetKey` | 全部（除 ThreeD 的 null 检查缺失） |
| 网络 | `SendCustomNetworkEvent(All, nameof(...))`：状态传播全靠它 | 见各文件 |
| 玩家钩子 | `VRCPlayerApi.GetTrackingData(Left/RightHand)`（VR 手部位置） | Cruise L151、VTOL L110-112 |

---

## 坑与陷阱

> ✅ = 已逐行核实；⚠️ = 核实过机制，但最终影响取决于本组以外（`SAV_*`）的消费方式，已在"存疑"里标注。

**1. ✅ `DFUNC_AltHold` 的控制律在 `FixedUpdate`，而 `ActivateAltHold()` 不会打开 GameObject**
`void FixedUpdate()` L215，门控 `if (AltHold && IsOwner)` L217。`ToggleAltHold()` L379 **有** `gameObject.SetActive(true)`（L389），但 public 的 `ActivateAltHold()` L155-170 **没有**。
→ 直接 `SendCustomEvent("ActivateAltHold")`（或收到 `SFEXT_O_OnPlayerJoined` 的网络广播 L132）时，脚本可能仍是 inactive：状态变成"开"、拨盘亮、发 `SFEXT_G_AltHoldOn`，但**控制律完全不跑**。
→ 外部调用必须 `gameObject.SetActive(true)` + `ActivateAltHold`。`DeactivateAltHold` 会自己关掉（L174，VR 且选中拨盘时除外）。

**2. ✅ 非直升机模式下 `AltHold` 完全不碰油门**
油门那一整段在 `if (HelicopterMode)` 里（L290 起，`ThrottleOverride` 写在 L326）。非直升机时只写 `JoystickOverride`（L289）——**默认假定"推力由玩家自己控制"**。做定速巡航请用 `DFUNC_Cruise` 或自己实现。

**3. ✅ `DFUNC_Cruise.SetCruiseOn()` 的 `Piloting` 门 → 无人载具油门被锁**
`if (Piloting) { func_active = true; … }` L246-251；`func_active` 是 `FixedUpdate` 的唯一门（L216）；而 `Piloting` **只**由 `SFEXT_O_PilotEnter` 置真（L77）。但 `ThrottleOverridden` +1 在**门之外**无条件执行（L252-256）。
→ 无人/NPC 驱动的载具上：PID 一次都不跑 → `ThrottleOverride` 永不更新（SAV 读到的还是旧值，通常是 0）→ 但计数器说"油门被接管"，**谁都推不上油门**。
→ 回收口是 `SetCruiseOff()`（它的 -1 不受 `Piloting` 限制，L272-276）。`SetCruiseOff` 里 `func_active = false` 同样被 `Piloting` 挡着（L266），所以从外部开过 `SetCruiseOn` 之后**一定要配对调一次 `SetCruiseOff`**。

**4. ✅ 外部设 `SetSpeed` 必须放在 `SetCruiseOn()` 之后；而且随时可能被覆盖**
`SetCruiseOn()` L257 把 `SetSpeed` 覆盖成 `SAVControl.AirSpeed`。
另外两个持续写入源：桌面 `=`/`-` 键（L203-207，HOLD 状态，Shift 是 3 倍速）、VR 扣扳机时按手部位置逐帧重算（L171-172）。
⚠️ 附带一条：**桌面按住 Shift 既可以"交还油门"（L181-189）又可以"3 倍速调目标速度"（L205）**，同一颗键两个语义。

**5. ✅ `SFEXT_L_PassengerEnter` 是死事件（6 个文件写错）**
AltHold L101、Catapult L122、Flaps L90、Gear L78、Hook L88、Limits L117 实现的是 `SFEXT_L_PassengerEnter`；全仓库 grep 显示**只有这 6 个实现、没有任何地方发**它。真正发的是 `SFEXT_P_PassengerEnter`（`SaccEntity.PassengerEnterVehicleLocal()` L885），只有 `Brake` L110 / `Canopy` L97 / `Cruise` L81 用对了。
→ 后果：乘客坐下时，**AltHold / Gear / Hook / Flaps / Limits / Catapult 的 MFD 图标不会被同步**（乘客看到的是自己客户端上的陈旧状态，通常全灭），而"这只用来看"所以一直没人发现。
→ 给自己写新 DFUNC 时用 `SFEXT_P_PassengerEnter`。

**6. ✅ `AltHold` 在爆炸后变"僵尸状态"**
`SFEXT_G_Explode` L392-395 **只** `gameObject.SetActive(false)`，**不调 `DeactivateAltHold()`**。于是：`AltHold` 仍为 true、`JoystickOverridden` 仍 +1、`Dial_Funcon` 仍亮，而 `FixedUpdate` 已经停了 → **没人写 `JoystickOverride` 但计数器 >0 ⇒ 操纵杆输入被忽略，飞机完全不听操纵**。
→ 恢复路径：拨盘再按一次（`ToggleAltHold` 走 `AltHold==true` 分支 → 广播 `DeactivateAltHold`）、落地触发 `SFEXT_G_TouchDown`（L118-122 会广播 Deactivate）、或者抓一下操纵杆（`SFEXT_O_JoystickGrabbed` 会 -1，L139-143）。
→ 对比：`Cruise` 的 `SFEXT_G_Explode` L106-110 正确调了 `SetCruiseOff()`。

**7. ✅ `AltHold` 的直升机"巡航"目标速度恒为 0（死赋值）**
L317 `SetSpeed = 0;` 在 L319 使用前一帧内**无条件**执行，所以 `SetCruiseOn()` 里 `SetSpeed = AirSpeed`（L339）毫无意义。
→ 现在这台的"巡航"= 竖直速度 0 的**悬停保持**（配合 `AutoHover*` 的姿态前馈）。想做成"保持当前速度"，得改 L317（或改成外部注入）。

**8. ✅ `AltHold` 的滚转回路用世界欧拉角 Z**
`errorRoll = VehicleRigidbody.rotation.eulerAngles.z`（L247）。**欧拉角的 Z 只有在偏航 ≈ 0/180° 时才等于滚转角**；偏航 ±90°（朝东/朝西）时滚转表现在 `eulerAngles.x` 上 → 改平行为会退化甚至变成错误的俯仰动作。配合 `Rp=.01` 的极小比例（L26）与 `PitchDown`/倒飞的特殊分支（L256-266），这个自动驾驶的"改平"是三者里最弱的一环。

**9. ✅ `AltHold` 离机不清理：状态与计数器都留在驾驶状态**
`SFEXT_O_PilotExit`（L95-100）只清 `Piloting/Selected/StickHeld`，**不关 AltHold、不减 `JoystickOverridden`、`FixedUpdate` 也不检查 `Piloting`**（L217）→ 人下机后自动驾驶继续接管飞机（对巡航可能是有意设计，但配合坑 6 就成事故）。
另外 `ActivateAltHold` 的 `if (!JoyStickOverridden && !StickHeld)`（L159）：**如果此刻 `StickHeld` 为真（玩家正握着操纵杆，L138 置位），计数器不会 +1** → 拨盘显示"已开启"、状态为真、但自动驾驶对飞机毫无影响（"开了没反应"）。此时唯一触点是把操纵杆放下（`SFEXT_O_JoystickDropped` L145-154）。

**10. ✅ `DFUNC_Brake` 在"脚下的刚体"分支里算了限幅却没用**
L210-215：算出 `speed`（单位向量）、组装 `BrakeForce`、并按 `if (speed.sqrMagnitude < BrakeForce.sqrMagnitude) BrakeForce = speed;` 限幅（防止过冲），**但 L215 施加的是 `-speed * …` 而不是 `-BrakeForce`** → 限幅是死代码。静止地面那条分支（L227）用的才是 `-BrakeForce`。
→ 后果：在**移动的地面刚体**上（船、移动平台，`GDHitRigidbody` 非空）刹车会过冲——相对速度会被打成反向，表现为停不住/来回抖。

**11. ✅ `DFUNC_Brake` 的 `ExtraDrag` 记账可能在离机时留下一份阻力**
只在 `SAVControl.Piloting` 为真时跑（L179 包住 L236-241）。若在气动刹车生效期间离机（`Piloting` → false），最后一帧加上的 `AirbrakeStrength*BrakeInput` 不会被减掉（`LastDrag` 卡在旧值）。
⚠️ 是否真的残留取决于 SAV 有没有在别处清 `ExtraDrag`（未读）。

**12. ✅ `DFUNC_Gear`：默认参数让"净空检查"失效**
`AllowToggleGrounded=true`（默认，L19），而 L186 的射线条件写的是 `AllowToggleGrounded || !Physics.Raycast(...)` → **默认配置下 `GearCheckDistance`（默认 2）完全是死代码**，可以在地面上把起落架插进地里（想用它就得把 `AllowToggleGrounded` 关掉）。
另外两条：
- `Update()`（L110-129）**没有 `Selected` 判断**（其余 DFUNC 都有）→ 只要这个 GameObject 是 active（`DFUNC_Selected` 打开、`DFUNC_Deselected` 关），握着 VR 扳机就切起落架。
- `ToggleGear()`（public，L176）**不检查 `_DisableGearToggle`** → 弹射器加的那把锁（Catapult L234）能被任何直接调用 `ToggleGear` 的脚本绕过（只有 `KeyboardInput`/`Update` 两条玩家路径检查了）。

**13. ✅ `DFUNC_Flaps` 用"启动快照 + 相对加减"维护共享变量 → 容易被别的脚本踩掉**
`StraightenStartValue_*` 只在 `SFEXT_L_EntityStart` 抓一次（L67-68），`SetFlapsOff` 把它们写回去（L196-197）→ 如果别的脚本在那之后改过 `VelStraightenStr*`，收襟翼会把它**踩回启动值**。
同理 `MaxLift` 用 `± FlapsExtraMaxLift`（L243/L202/L160/L147）、`ExtraDrag/ExtraLift/ExtraVelLift` 也都是相对增减——**多个 DFUNC 同时 ± 同一个累加器时，顺序/漏配对都会造成漂移**（`Brake`/`Gear`/`Canopy` 也都在动 `ExtraDrag`）。默认状态还偏偏是"襟翼放下"（L73）。

**14. ✅ `DFUNC_ThreeDThrustToggle` 是"最糙的一个"**
`SFEXT_L_EntityStart` 里 `Dial_Funcon.SetActive(...)` **没有空判断**（L26）→ 忘了拖引用直接报错（其余 10 个文件都写了 `if (Dial_Funcon)`）。
`ToggleThreeD()` 只改**按下者本机**的 `_ThreeDThrustActive`（L18-23），**没有网络事件、没有 `OnPlayerJoined` 补偿** → 各客户端与迟到玩家对"3D 推力开没开"的认知可以不一致（⚠️ 除非 `SAV_ThreeDThrust` 自己同步这个值，未读）。
`Update()` 同样没有 `Selected` 判断（L54-71）。

**15. ✅ `DFUNC_Limits`：默认参数形同虚设 + `Limits` 可能残留**
`GLimiter_Begin_Pos=35`（L19）意味着 **35 G 以下 G 限制毫无作用**（正常飞行绝对到不了），默认真正起作用的是 AoA 限制（10→14）。负 G 默认值 -1 会在启动时被镜像成正 G 的对称值（L50-54）。
`Limits` 只在 `FlightLimitsEnabled && Piloting && !Grounded` 时刷新（L154），而 `SFEXT_O_PilotExit` 会 `SetActive(false)`（L79）→ **在限制正在生效（`Limits`<1）时离机，这个 0..1 的操纵权限系数会冻结在那里**，直到下一次落地（L173 复位成 1）或重新起飞后 Update 刷新。
`GLimiter_Pos == GLimiter_Begin_Pos`（或 AoA 同理）会除零（L162/164）。重新打开限制还要求 `VTOLAngle == VTOLDefaultValue`（L184）。

**16. ✅ `DFUNC_Catapult`：几个边角**
- **挂钩要求 `Piloting==true`**（L187）→ 名为"`AutoLaunch` / 可以不当 DFUNC 用"的模式**仍然需要有人坐在驾驶座**才能挂上（无人挂钩的路径没找到）。
- `AutoLaunch_FullThrottle` 用 `(float)GetProgramVariable("ThrottleInput") == 1f` 做**浮点相等**判断（L279）。
- 发射靠 `!CatapultTransform.gameObject.activeInHierarchy`（L330）——弹射器必须"动画结束时关掉自己"；如果动画/激活被改（或弹射器 GameObject 因别的原因失活），会提前发射或永远不发射。
- **中途离机时 `Piloting` 会卡在 true**：`SFEXT_O_PilotExit` 只在 `!Launching` 时才清（L114-118），而发射完成也不清 → 空载载具仍满足"挂钩需要 Piloting"，可能再次被弹射器抓住。
- 非拥有者只有 3 秒窗口去缓存弹射器 `Animator`（L152-170），错过就没有发射动画、也不解析 `speed=`（L342-355）。

**17. ✅ `DFUNC_VTOLAngle`：除零/漏同步/别名**
`VTOLAngleDivider = VTOLAngleTurnRate / (VTOLMaxAngle - VTOLMinAngle)`（L49-50）**无除零保护**：`Max == Min`（固定角度的载具）时会得到 Infinity/NaN 并污染 `VTOLAngleInput`。
`SFEXT_G_Explode` / `SFEXT_G_RespawnButton`（L205-214）改了**同步字段** `VTOLAngle` 却没有 `RequestSerialization()` → 严格说其它客户端收不到复位（表面看正常，因为同一事件在每台机器上本地执行、且此时非拥有者的插值已停）。
`SFEXT_O_TakeOwnership`（L215-219）用未同步的插值目标 `NewVTOLAngle` 覆盖 `VTOLAngle`（未用同步值）。

**18. ✅ `DFUNC_Canopy`：几个"看着怪但不算错"的点**
- **开舱是默认状态**：`SFEXT_L_EntityStart` 延迟 **10 秒**自动开舱（L62），`eventRunOnce` 只做一次。
- `CanopyCloseTime` 一个值被用在三处（关舱动画时长 L228、音效延迟 L249、防连点窗口 L297），改一个影响另外两个；`CanopyOpenTime` 同理（默认 0，所以开舱几乎立即通知音效）。
- 自动关舱/破舱判定在 `Update` 里**不分拥有者**（L163-173）→ 每个客户端都可能广播同一个网络事件，靠 `CanopyOpen/Broken` 的早退去重。
- 座位 `numOpenDoors` 由舱盖代管（L200-213/L235-248），`CanopyBreakOff` 会走 `ToggleCanopy_(true)` → `CanopyOpening`（L278）——修舱盖/破舱反复切换时留意计数。

**19. ⚠️ 跨文件通用陷阱**
- **状态不联网，靠事件重放**：本组几乎没有 `UdonSynced` 状态（只有 `BrakeInput`、`VTOLAngle`），其余全靠 `SendCustomNetworkEvent(All, nameof(...))` + "早退保护"让自己幂等。**任何漏发的网络事件都会造成永久不一致**，而补偿机制只有 `SFEXT_O_OnPlayerJoined`（本组只有 6 个文件实现：AltHold/Canopy/Flaps/Gear/Hook/Limits；**Cruise/Brake/Catapult/VTOL/ThreeD 没有**）。
- **`gameObject.SetActive()` = 功能总开关**：既挡 `Update/FixedUpdate`（Unity 行为），又被当作"功能开着"的标记。自定义事件**照收**（否则 `DFUNC_Selected → SetActive(true)`、`TakeOwnership → SetActive(true)` 这套恢复机制根本不成立）。⚠️ 这一条是本组代码的隐含前提，没在运行时实测过。
- **两个同名的 `Piloting`**：`DFUNC_AltHold/Cruise` 有**私有** `Piloting`（只被 `O_PilotEnter` 置真），`SAVControl` 也有自己的 `Piloting`（被 Brake/Hook/Cruise/AltHold 通过 `GetProgramVariable` 读）。同名不同物，改代码时别串了。
- **字符串变量名没有编译期检查**：`SetProgramVariable("XXX", …)` 写错名字不会编译报错（运行时报错或静默）。本组依赖的名字清单见"与其他子系统的接口"。
- **同一个累加器被多个 DFUNC 相对增减**：`ExtraDrag` 被 4 个文件写、`MaxLift` 被 Flaps 写、`VelStraightenStr*` 被 Flaps 写。新增功能请**成对**且只在同一客户端状态机内 ±。

---

## 存疑 / 没看懂的地方

1. **`SFEXT_L_PassengerEnter` 的意图**：6 个文件实现了一个没人发的事件。是"打算改名为 `P` 但只改了一半"，还是曾经有过 `L_` 版本？无法从这 11 个文件判断（只能确定它现在不触发）。
2. **inactive 的 `UdonBehaviour` 收到 `SendCustomEvent`/`SendCustomNetworkEvent` 是否一定执行**：本组大量依赖（`Brake` L66-69 → `TakeOwnership` L130；`Gear` L67 → `DFUNC_Selected` L63；`AltHold` 的 `OnPlayerJoined` 广播）。Unity 自己的 `Update/FixedUpdate` 会停是确定的。**没有做运行时验证**。
3. **`SAVControl` 到底怎么消费 `Limits`**（0..1 乘在操纵权限上？影不影响升力/舵面？）以及**有没有别处复位 `ExtraDrag/ExtraLift/MaxLift/VelStraightenStr*`** —— 这两点决定了坑 11、13、15 的最终后果。
4. **`_JoystickOverridden` 与 `_ThrottleOverridden` 的读取条件**：已知 `>0` 才生效（SaccAirVehicle L1208/1234/1333/1374/1378），但**无人驾驶时 SAV 是否还会去读 `ThrottleOverride`** 没读——这决定坑 3 是"油门卡死"还是"仅计数器脏"。
5. **`SFEXT_O_JoystickGrabbed/Dropped` 在键鼠（桌面）玩家身上会不会发**：grep 到发出点（SaccAirVehicle L1029/L1078、L666/L690；SaccSeaVehicle L690/L726 等）但没读分支条件。若桌面玩家不发这组事件，则 `AltHold` 的"`StickHeld` 为真就不加计数器"（坑 9）在桌面上不会发生 —— 这直接影响"自动驾驶能不能接管桌面玩家"。
6. **地面载具用的是另一套事件名**：`SaccGroundVehicle` 发 `SFEXT_O_ThrottleGrabbed_L/_R`、`ThrottleDropped_L/_R`（L302-307/L540-575 等），而 `DFUNC_AltHold`/`DFUNC_Cruise` **都不处理**这些 → 地面载具上油门接管可能解不开。未读那段代码确认。
7. **`DFUNC_Catapult` 的无人挂钩路径**：`AutoLaunch` 的 Tooltip 说"可以不当 DFUNC 用"，但 `OnTriggerEnter` 里的挂钩仍要求 `Piloting`（L187）。NPC 驾驶员是否会发 `SFEXT_O_PilotEnter`（或别的事件）没在本组文件里体现。
8. **`DFUNC_Cruise` 处在"非拥有者/无人"时的完整后果**：`Cruise`/`SetSpeed`/`func_active`/计数器全是**每客户端本地状态**，且没有 `OnPlayerJoined` 补偿；乘客侧的 MFD 图标与 HUD 目标速度永远看不到（`HUDText_knotstarget` 只在本机 `Cruise==true` 时写，L208-211）。
9. **`SAV_ThreeDThrust` 是否自己同步 `_ThreeDThrustActive`**（决定坑 14 是否真是"各客户端不一致"）。
10. **`DFUNC_VTOLAngle` 里 `VTOLAngle` 的量纲**：代码按 0..1 归一化处理（`VTOL360` 的取整/绕圈逻辑、`VTOLAngleDivider = TurnRate/(Max-Min)`），但 `Limits` L184 又拿它和 `VTOLDefaultValue` 直接比较。没读 `SAV_*` 里的定义。
11. **`DFUNC_AltHold.Vector3.up` 相关的 `upsidedown`**（L224）在侧飞/滚转 90° 时的行为没有细究；`-localAngularVelocity.x * upsidedown * 2.5f` 这个硬编码系数为什么是 2.5 也没有注释。
12. **`DFUNC_Canopy` 的 `numOpenDoors` 语义**：不知道座椅侧拿它做什么（推测是"门开着 → 切车外音"），只知道舱盖在 ±1。
