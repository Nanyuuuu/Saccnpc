# 04 · DFUNC 杂项类

> 本系列文档是对 `SaccFlightAndVehicles 1.8.1`（VRChat 载具框架，UdonSharp）的完整通读成果。
> 本篇覆盖 `Scripts/DFUNC/` 下 9 个「杂项功能件」，共 2,988 行。行号一律写 `Lnn`，指该文件自己的行号。
>
> 涉及外部文件时标注文件名（如 `SaccEntity.cs L916`）。

---

## 一句话职责

**DFUNC = 挂在 `SaccEntity.Dial_Functions_L/R` 上、由摇杆拨盘「选中后接管某个输入」的独立功能件。**

本组 9 个都不参与飞行力学，各自只做一件事：抓钩物理、通用布尔开关、驾驶权交换、滑轨动画同步、拉烟、牵引光束、引擎启停、电台 PTT、乘客弹出。

### 全组共用的骨架契约（做二次开发必须先背下来）

| 契约 | 说明 | 证据 |
|---|---|---|
| `SaccEntity EntityControl` | **由 `SaccEntity` 用 `SetProgramVariable("EntityControl", this)` 注入**，不是 Inspector 赋值 | `SaccEntity.cs L389-396` |
| `bool LeftDial` / `int DialPosition` | 同样被注入：在 `Dial_Functions_L[]` 里 → `LeftDial=true`；在 `Dial_Functions_R[]` 里 → `false`。默认 `false`＝读**右**扳机 | `SaccEntity.cs L1170-1185`；乘客线在 `SAV_PassengerFunctionsController.cs L272-286` |
| `SFEXT_L_EntityStart()` | **唯一初始化钩子**（此时 `EntityControl.IsOwner` 已算好：`IsOwner = localPlayer.isMaster`，`SaccEntity.cs L264`，广播在 L418） | 9 个文件里 7 个实现它 |
| `DFUNC_Selected()` / `DFUNC_Deselected()` | 拨盘选中/取消。**绝大多数 DFUNC 靠它 `SetActive(true)` 才有 `Update()`** | `SaccEntity.cs L608-619` |
| `KeyboardInput()` | 键盘选择模式下的确认键。⚠ **本组两种语义并存**，见「坑」#10 | — |
| VR 扳机 | 硬编码 `Input.GetAxisRaw("Oculus_CrossPlatform_PrimaryIndexTrigger")`（LeftDial）或 `SecondaryIndexTrigger`；边沿检测统一用 `TriggerLastFrame` | 9 个文件全部如此 |

> ⚠️ **Udon 的 `SendCustomEvent` 不受 GameObject 激活状态限制，但 `Update/FixedUpdate/LateUpdate` 受限制。**
> 这就是本组大量 `gameObject.SetActive(...)` 自我开关的根因：DFUNC 想省性能就关掉自己，事件照样收得到，但每帧逻辑停了。

---

## 每个文件逐个讲

### DFUNC_Grapple.cs（1034 行）— 抓钩 / 缆绳物理 ⭐本组最大

`[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]`（L10）。**只有 2 个同步变量**：`[UdonSynced] bool _HookLaunched`（L345）、`[UdonSynced] Vector3 _HookAttachPoint`（L123）。

**核心设计：只同步「钩子挂在世界哪个点」，挂在哪根 collider、偏多少，由每个客户端本地反查。**

| 阶段 | 谁做 | 位置 |
|---|---|---|
| 触发 | owner 端：VR 扳机 >0.75 / 桌面 `Space` / 手持物 `OnPickupUseDown` | `Update` L956-1008，`SFEXT_O_OnPickupUseDown` L850 |
| 发射 | `HookLaunched=true` → `LaunchHook()`：把 Hook 移出父级到 `EntityControl.transform.parent`，`LaunchVec = 载体速度(或玩家速度) + HookLaunchPoint.forward * HookSpeed` | L396-422 |
| 飞行 | `HookFlyLoop()`：每帧（LateUpdate 时序）自调度，`Physics.Raycast(Hook.position, LaunchVec, LaunchSpeed*dt, HookLayers)`；命中且距离 < `HookRange` → `HookAttachPoint = hit.point` + `RequestSerialization()` | L423-498 |
| 挂上（全端） | `HookAttachPoint` **setter 就是全部挂接逻辑**：在同步点附近做逐步扩大的 `SphereCastAll` 找最近 collider | **L124-301** |
| 力 | owner：`FixedUpdate` L556-675；非 owner 且 `NonLocalAttached`：L676-709 | — |
| 视觉 | `SetHookPos()` 自调度：owner 写 `LineRenderer` 两端点；非 owner 把 Hook 摆到 `HookedTransform.TransformPoint(offset)` | L309-334 |

**挂接算法（L135-201，二次开发最该读的一段）**

1. 先按精确坐标做一次短 raycast（L136-138，筛 `QueryTriggerInteraction.Ignore`）。
2. 然后 `Physics.SphereCastAll(value, spheresize, Vector3.up, 0, HookLayers, Ignore)`——**半径从 `SphereCastAccuracy`(0.125) 起每轮 ×2，直到 `spheresize >= 17`**（L150-153）。也就是"找不到就抓得越来越松"，最多约 8 轮球体重叠查询。
3. 排除自己：命中物 `attachedRigidbody` 上的 `SaccEntity == EntityControl` 就 `continue`（L183）。
4. 非凸 `MeshCollider` 不参与 `ClosestPoint`（L174-176）→ 距离按 0 算 → **更容易被选中**。
5. 全都找不到 → `HookWorldPos()`（L302-308）：挂到 `transform.root`、`HookedRB = null`（= 只有绳子视觉，没有力）。
6. 成功 → 记 `HookedTransform / HookedTransformOffset`(局部空间偏移) / `HookedCollider / HookedRB / HookedEntity`，并且：
   - `EntityControl.KeepAwake_++`（L293）、被钩实体 `KeepAwake_++` + `SFEXT_L_GrappleAttach`（L212-213）
   - 触发 `GrappleEventCallbacks[]` 的 `DFUNC_Grapple_Attached`（L296）

**力学模型（owner 端 L556-675）**

| 量 | 含义 | 位置 |
|---|---|---|
| `dist` | 当前钩点到支点的距离 | L572-620 |
| `SwingForce = (dist - HookLength) / _skippedFrames` | 绳被拉长的量 → 弹性回拉；`< 0` 时转成 `PullReduction`（绳松弛） | L623-634 |
| `HookLength = Mathf.Min(dist, HookRange)` | 绳长只"不收短" | L635 |
| `WeightRatio` | 质量加权（`HookedRB.mass /(HookedRB.mass + 自身质量)`）；手持非 RB 模式用 `PlayerMass` | L637-649 |
| `PullStrOverDist.Evaluate(dist)` | 远近拉力曲线（Inspector 配） | L652/667 |
| 施力 | 对 `HookedRB.AddForceAtPosition(... * (1-WeightRatio), 命中点, ForceMode.VelocityChange)`；对自己 `VehicleRB.AddForceAtPosition(... * WeightRatio, ForceApplyPoint.position)` | L652 / L665-672 |

- 手持非 RB 模式改的是**玩家速度**：`localPlayer.SetVelocity(...)`，且编辑器下自己补重力（L656-660）。
- 支点：`UseForceApplyPoint` → `ForceApplyPoint.position`；否则 `VehicleRB.AddForce`（质心）。未配时 `ForceApplyPoint = HookLaunchPoint`（L368）。

**两向力 / 所有权策略（L221-277，注释最容易带偏的地方）**

| 配置 | 行为 |
|---|---|
| `TwoWayForces = false` | 不拉被钩物，只做绳子视觉 |
| `TwoWayForces_LocalForceMode = true`（默认） | 目标"没人用"（`!HookedEntity.Occupied && !CustomPickup_Synced_isHeld && !EntityPickup.IsHeld`）→ 抓钩方 `SetOwner` 夺走并自己模拟；目标有人驾驶 → **不夺权**，由目标拥有者在自己客户端走 `NonLocalAttached` 分支拉自己（L239-258） |
| `= false` | 抓钩方**无条件** `SetOwner(HookedRB)`（L261-264），自己模拟被钩物 |

另外：被钩的是载具时，抓钩方给它的 `DisallowOwnerShipTransfer` **+1**（L272），脱离时 -1（L503）——阻止被钩载具的飞行员在入座时把所有权抢回去（`SaccEntity.cs L821` 检查该计数）。**这是本地整数计数，不联网同步**，靠 attach/detach 在每个客户端对称执行来保持一致。

**预测 / 自动瞄准（仅在拨盘选中时跑，LateUpdate L881-955）**

- `DoHitPrediction = PredictedHitPoint || GrappleAnimator`（L394）；`AprHookFlyTime = HookRange / HookSpeed`（L393）。
- 用"载体速度 + `HookLaunchPoint.forward * HookSpeed`"推一条射线 → `LastPredictedHitPoint`。
- 命中丢失后 **0.2 秒（`AutoTargetTime`）内、夹角 < 25°（`AutoTargetAngle`）** 保留旧目标 → 开火时把 `LaunchVec` 替换成朝旧预测点（L405-415），手感更宽容。
- `OnlyFireIfTargetPredicted` = 必须先有预测才允许开火（L970）；`TargetingLaser` 指向预测点或当前朝向。

**手持 / 拾取物模式**

- `HandHeldGunMode`：`HoldHeight = 头部位置 - 玩家位置`（L799）；发射/收回走 `SFEXT_O_OnPickupUseDown/Up`；`DisablePulling` 把力施加到玩家身上而不是枪上（防"拉自己"竞速作弊，L57）。
- `MoveGunToSelfOnAirDrop`：空中丢枪时逐帧把枪传送到自己面前，直到落地（L824-828、L831-841）。
- `CustomPickupMode`/`CustomPickup_Synced_isHeld` 与 SaccEntity 的自定义拾取系统对接。

**外部挂钩**

| 机制 | 行为 |
|---|---|
| `RunEventOnTargets` | 对命中物的 `UdonSharpBehaviour`（优先取 `attachedRigidbody` 上的）`SendCustomEvent(HitEventName)`，默认 `_interact`（L452-461） |
| `RunEventOnTargets_Triggers` | 额外一次 `QueryTriggerInteraction.Collide` 的短射线，把触发器也算（L432-442） |
| `GrappleEventCallbacks[]` | 收到 `DFUNC_Grapple_Attached` / `DFUNC_Grapple_Detached`（L296 / L516，**只在 IsOwner 时发**，L1027） |

> ⚠️ 命中事件只在 **owner 分支** 里发（`HookFlyLoop` 的 `if (IsOwner)` 内），非 owner 客户端不会发。

---

### DFUNC_ToggleBool.cs（440 行）— 通用布尔开关（本组最值得复用）

`NoVariableSync`（L9）。**没有同步变量**：状态靠 `SendCustomNetworkEvent(All, nameof(SetBoolOn/SetBoolOff))` 广播，每个客户端自己 `SetActive`。

**三段式接口（这就是它的「泛用」本质）**

```
public bool AnimOn          // L64  公开状态
public void SetBoolOn()     // L267 幂等：已经开就直接 return
public void SetBoolOff()    // L301 幂等：已经关就直接 return
```

这**不是 ToggleBool 私有 API，而是全框架的"布尔通道"协议**。证据：

- `DFUNC_Laser.cs L320-327`：`ToggleBoolDisabler[i].GetProgramVariable("AnimOn")` 非空就读，然后 `SendCustomEvent("SetBoolOff")` —— 它给一个 `UdonSharpBehaviour[]` 槽位，**塞任何实现这三件套的脚本都行**。
- `DFUNC_Gun / Bomb / AAM / AGM / Laser / Canopy` 各自实现了同名的 `SetBoolOn/SetBoolOff`。

→ 想「让 X 功能联动关掉拉烟/舱盖/激光」，填引用 + `SendCustomEvent("SetBoolOff")` 即可，不需要类型依赖。

**主从模式（多座位共用一个开关）**

- `MasterToggle` 非空 = **从**（`IsSecondary`，L84-88）：启动时只从主开关抄 `ToggleMinDelay`，`Toggle()` 改成调主开关的 `SetBoolOn/SetBoolOff`（L242-254）。
- `MasterToggle` 为空 = **主**：自己 `SendCustomNetworkEvent(All, ...)`。

**输出通道**

| 字段 | 开=ON 时 | 开=OFF 时 |
|---|---|---|
| `ToggleObjects[]` | `SetActive(true)` | `SetActive(false)` |
| `ToggleObjects_Off[]` | `SetActive(false)` | `SetActive(true)` |
| `ToggleEmission[]`（`ParticleSystem.EmissionModule` 预先缓存，L78-80） | `emission.enabled = true` | `false` |
| `BoolAnimator` + `AnimBoolName` | `SetBool(name, true)` | `false` |
| `Dial_Funcon[]`（MFD 指示灯） | 按 `InvertFuncon` 取反 | — |
| `OpensDoor` | `numOpenDoors` **+1** + 延迟 `DoorOpenTime` 发 `UpdateDoorsOpen` | -1，延迟 `DoorCloseTime` |

`OpensDoor` 找音效件：先 `SAV_SoundController`，找不到再 `SGV_EffectsController`（L76-83）——**空中/地面两套音效件通用**。这与 `DFUNC_Canopy.cs L204-249` 是同一套机制（Canopy 是它的特化前身）。

**门控（条件式禁止切换）**

`CheckToggleAllowed()` L365-377 组合 6 个 `Allow*` 与 `InAir / OnWater / ABOn / EngineOn`，状态由这些事件喂：`SFEXT_G_TakeOff` / `TouchDown` / `TouchDownWater` / `AfterburnerOn|Off` / `EngineOn|Off`（L347-406）。

> ⚠️ **6 个 `Allow*` 默认全是 `true`**（L43-52），且判定写成 `(AllowToggleGrounded || InAir)` 这种形式 → 默认情况下所有"限制"都恒真、全都不生效。
> 不允许且当前是开着的 → `ToggleWhenPossible()`（L378）延迟到允许时**自动关掉**（仅主开关）。

**其他自动策略**：`OnDefault` / `PilotEnterTurnOn|Off` / `PilotExitTurnOn|Off`（默认 `PilotExitTurnOff=true`）；`SFEXT_G_Explode`/`RespawnButton` 回到 `OnDefault`（L189-198、L335-344）；`SFEXT_O_TakeOwnership`（L420-437）在"新 owner 既不在驾驶也不在手持"时按 PilotExit 配置纠正 —— 处理**原 owner 拔线/掉线**留下的错误状态。`numUsers`（L138/L170）防止多座位重复触发。

**输入**：`KeyboardInput()`→`Toggle()`（L199）；`ToggleWhileHeld`（按住开、松开关，需配 `ToggleWhileHeldKey` 或 VR 扳机）；`use_OnPickupUseDown`（拾取物用 VRChat 的 UseDown）；统一在一个 `Update()` L204-239 做边沿检测。

---

### DFUNC_TakeControl.cs（298 行）— 驾驶权交换 → 详见专节

`NoVariableSync`。**一个同步变量都没有**：`Swap_Event` 用 `SendCustomNetworkEvent(All)`（L107/109）让每个客户端**各跑一遍座位手术**。

### DFUNC_SlideAnimation.cs（274 行）— 滑轨/阀门动画（同步 float）

**本组唯一没写 `[UdonBehaviourSyncMode]` 的脚本**（L10），头注释明确要求 "Use Manual or None for Synchronization Method"（L12）——同步模式靠 Inspector/prefab 设置。

- 同步量：`[System.NonSerialized, UdonSynced] public float AnimValue`（L18）。**注意它同时是 `NonSerialized`** → Inspector 看不到也设不了初值，初值只能走 `AnimDefaultValue`。
- 同步纪律：拖动中每 `SyncUpdateRate`(0.25s) `RequestSerialization()` 一次，松手/取消选中时补发最后一帧（L87-93、L170-189）。
- 平滑：owner 用 `MoveTowards(AnimValueLocal → AnimValueInput, AnimMoveSpeed*dt)`；非 owner 在 `OnDeserialization` 记 `NewAnimValue`，再用 `AnimMover` 追（L225-250）。`LoopingAnimation` 走 0..1 环绕 + 取最短方向（L138-160、L193-216）——**这是它比 DFUNC_VTOLAngle 高级的地方**（L8 注释说明它改编自 VTOLAngle）。
- 输入：桌面 `AnimUpKey/AnimDownKey`（默认 PageUp/PageDown）；VR 用扳机 + 手柄相对 `ControlsRoot` 的 z 位移 × `ThrottleSensitivity`（L110-135）。`ControlsRoot`、`ThrottleSensitivity` 从 `SAVControl`（Inspector 指定，一般填 SaccAirVehicle）用 `GetProgramVariable` 取（L45-47），不填就沿用它的。
- 归属交接：`SFEXT_O_TakeOwnership/LoseOwnership` 同步 `AnimMover/AnimLastValue`（L263-272），避免换 owner 时动画跳变。

### DFUNC_Smoke.cs（269 行）— 拉烟 + 改色

`NoVariableSync`。**用 `[NetworkCallable]` 传参**（L206 `NetworkUpdateSmoke(bool smokeon, Vector3 newcolor)`，`using VRC.SDK3.UdonNetworkCalling`）——1.8.1 里少数用 NetworkCallable 的脚本。

- `SmokeOn` 是 `[FieldChangeCallback]` 属性（L23-32）→ **`SetProgramVariable("SmokeOn", true)` 即可从外部驱动它**（会连带跑 `SetSmoking()` 的视觉/事件）。
- `SetSmoking()` L237-252：HUD 指示、粒子 `emission.enabled`、`Dial_Funcon`，**且仅当 `EntityControl.IsOwner` 时才广播 `SFEXT_G_SmokeOn/SmokeOff`**。
- 输入（`Update` L130-205，只在 `Pilot && Selected` 时）：按下扳机第一帧**切换开关**（L147-157）；**按住超过 0.4 秒**后挥手改色（L159-166，`ControlsRoot` 空间位移 × `ThrottleSensitivity` → RGB）；桌面用 `Space` 当扳机（L142），RGB 用 `Keypad7/4`(R)、`8/5`(G)、`9/6`(B)（L175-183，仅在 `localSmoking` 时）。
- 同步：状态与颜色都走 `SendCustomNetworkEvent(Others, NetworkUpdateSmoke, ...)`（L153/198/266）；颜色变更节流 0.5 秒（L196-201）；**迟入玩家由 `SFEXT_O_OnPlayerJoined` 延迟 5 秒补发**（L253-262）。

### DFUNC_Tractor.cs（252 行）— UFO 牵引光束

`Manual`（L9）+ `[UdonSynced] _TractorOn`（`FieldChangeCallback` → `TractorOn` 属性，L40-65）。

- `TractorOn` setter 里做全部副作用：`Dial_Funcon`、桌面 `AtGCam`/`AtGScreen`、`TractorFX`、Animator bool；**关闭瞬间若自己正被吸着，就按 `LaunchDirection.forward * LaunchStrength` 把自己发射出去**（L54-57）——这是主要玩法。
- 吸入判定（`Update` L126-173，`TractorOn` 时每个客户端都跑，**无 ownership 检查**）：以 `TractorCenter` 为原点，`tractorHeight` 内、再把相对坐标转到 `TractorCenter` 局部后 |x|、|z| 都 < `tractorRadius` → `InTractor = true`（L161-170）。
- 吸力 `SuckPlayer()` L185-196：`Networking.LocalPlayer.TeleportTo(...)` 向 `SuckPoint` 插值（远档 `0.5^(4dt)`、近档 `0.5^(0.4dt)`）+ `SetVelocity(zero)`。`SuckPoint` = `TractorTop → TractorCenter` 的射线命中点（L154-157），否则用 `TractorCenter`。
- **只作用于本地玩家**（全程 `Networking.LocalPlayer`），没有"把别人搬来"的远程路径。
- 逃脱：跳跃 `InputJump`（L174-184，`JumpToEscape`）、重生 `OnPlayerRespawn`（L228-237，`RespawnToEscape`）；另有 5 秒冷却 `TractorDisableTime`（L159）。

### DFUNC_ToggleEngine.cs（214 行）— 引擎启停（带启动倒计时）

`NoVariableSync`。真实状态在 `SAVControl._EngineOn`（`SaccAirVehicle.cs L292-347` 的 `FieldChangeCallback`），本脚本只是操作它。

- 状态机：`EngineStartCount` / `EngineStartCancelCount` + `StartUpTime`。
  - 开机：`EngineStartup()`（L103）→ 延迟 `StartUpTime` → `EngineStartupFinish()`；**只有 `EntityControl.IsOwner` 端才真正点火**（L117-132），条件是 `!_PreventEngineToggle`、计数归零、未 dead → 广播 `JustEngineOn`（L171，`SetProgramVariable("_EngineOn", true)`，**会触发 EngineOn 回调 → 广播 `SFEXT_G_EngineOn`**）。
  - 启动中再按 = `EngineStartupCancel()`（L136）。
  - **关机要「0.4 秒内双击」**（L58-61），开机单击。
- `ToggleMinDelay` 默认 **6 秒**（L13）防连点；`EngineOff()` 里故意写 `ToggleTime = Time.time - StartUpTime`（L179），让"刚点完火"能立刻关机绕过延迟。
- `Dial_Funcon` 亮 = 启动中或已启动；`DoEngineStartupAnimBool` 驱动 Animator bool（默认名 `EngineStarting`）。
- 状态输入：`SFEXT_G_Wrecked/NotWrecked`、`SFEXT_G_NoFuel/NotNoFuel`（`NoFuel` 只能由外部发事件置位，本文件内没有任何地方主动置 true）。`SFEXT_G_ReAppear` → 关机 + `ResetStartup`；`SFEXT_G_RespawnButton` → `ResetStartup`（取消进行中的启动计数）。
- **外部声明作用**：`SaccFlightVehicleMenu.cs L78/L89` 用 `GetExtention(GetUdonTypeName<DFUNC_ToggleEngine>())` 判断"这辆车有引擎"，没有就不给引擎菜单项。

### DFUNC_RadioPTT.cs（139 行）— 电台按住说话

`BehaviourSyncMode.None`（L9）。`SFEXT_L_EntityStart` 里 `Radio.PTT_MODE = true`（L31）→ 告诉 `SAV_Radio` 用「频道 +200」的 PTT 方案（`SAV_Radio.cs L174/L226/L236`）。

- 输入门槛：`if (!Piloting || !Selected && InVR) return;`（L36）→ **桌面模式不要求选中，VR 必须选中**。触发源：`PTT_Key` KeyCode 或扳机；`ToggleMode` 改点按切换；`use_OnPickupUseDown` 支持手持电台。
- **定向转发技巧**（L92-105）：本地玩家就是 Radio 的 owner → `SendCustomNetworkEvent(Self, "Call_PTT_ON")`；否则 → `SendCustomNetworkEvent(All, ...)`，让**拥有者那台客户端**去执行（`SAV_Radio.Call_PTT_ON` 内部有 `if (localPlayer.IsOwner(gameObject))` 过滤，`SAV_Radio.cs L244`）。这是"把事件交给未知拥有者"的省事做法。
- `SFEXT_O_PilotEnter` 里 `ToggleMode && Toggle_DefaultOn` → **延迟 15 帧**再开麦（L111-112），注释说明是为了等 `SAV_Radio` 的 `SFEXT_O_PilotEnter` 先执行完；退出驾驶立刻 `SET_PTT_OFF`（L119）。
- 头注释（L12-13）：PTT 只能被 `SAV_Radio` 的拥有者用；要让多人都能 PTT，得给每个人的 `PassengerFunctions` 里各放一个 `SAV_Radio`。

### DFUNC_KickPassengers.cs（68 行）— 把乘客弹出 → 详见专节

最短的一个，但语义最容易误读。`Update()` **没有 `Selected` 检查、也没有 ownership 检查**（L17-34），靠"选不中就没激活"来限制。

---

## 所有权与乘客管理（TakeControl / KickPassengers）

### 先明确「所有权」在这套框架里指什么

- VRChat 的 `Networking.SetOwner(player, obj)`：**`SaccEntity` 本体** + **每个 extension/DFUNC 的 GameObject** 各自有 owner。
- `SaccEntity` 只在两处夺权：**入座成为驾驶**（`PilotEnterVehicleLocal`，`SaccEntity.cs L821-825`）与**拿起载具**（`OnPickup`，L1029）；两者都被 `_DisallowOwnerShipTransfer` 挡着（抓钩会把它 +1，见上）。
- `TakeOwnerShipOfExtensions()`（L1188-1199）**会遍历 `Dial_Functions_L/R`** → DFUNC 也在被夺权的名单里。

### DFUNC_TakeControl：换驾驶 = 让所有客户端各做一次「座位手术」

**入口**（L102-111）：

```csharp
public void TakeControl() {
    if (gameObject.activeInHierarchy || !SAVControl.Occupied) {
        if (!Swapped) SendCustomNetworkEvent(All, nameof(Swap_Event));
        else          SendCustomNetworkEvent(All, nameof(UnSwap_Event));
    }
}
```

**Swap_Event 的精确顺序**（L112-162，每一步都重要）：

| # | 动作 | 为什么 |
|---|---|---|
| 1 | 临时关掉 `SAVControl.EngineOnOnEnter/EngineOffOnExit`（L117-124） | 座位进出会触发自动开关引擎，换位不该点火/熄火 |
| 2 | 先缓存 `SeatAPI = ThisSVSeat.SeatedPlayer` / `PilotSeatAPI`（L125-126） | 因为 `OnStationExited` 会把 `SeatedPlayer` 置 null（`SaccVehicleSeat.cs L214`） |
| 3 | 两边 `Fake = true`（L127-128） | `Fake` 用来跳过座位位置/朝向校准（`SaccVehicleSeat.cs L133/L164/L183`），否则会看到座椅乱跳 |
| 4 | **手动调用** `ThisSVSeat.OnStationExited(...)`、`PilotSVSeat.OnStationExited(...)`（L129-130） | 此时 `IsPilotSeat` **还没换**：所以乘客席按"乘客"退、驾驶席按"驾驶"退，语义正确 |
| 5 | 互换 `EnableInSeat`（数组引用）、`PassengerFunctions`、`IsPilotSeat`（L132-137） | 让乘客席变成驾驶席；顺带把驾驶席的乘客功能件换给乘客席 |
| 6 | 需要时互换两个 `SAV_Radio.RadioSeats[i]` 槽位（L139-142） | 电台按座位索引认人，不换会对不上 |
| 7 | **手动调用** `ThisSVSeat.OnStationEntered(SeatAPI)`、`PilotSVSeat.OnStationEntered(PilotSeatAPI)`（L144-145） | ⭐**所有权真正转移发生在这里** |
| 8 | `Fake = false`、恢复自动引擎开关、把 `MoveTransforms[]` 移到 `MoveTransforms_CoPosition[]`（L146-160） | 移动操纵杆/座椅模型到副驾位置 |

**⭐ 所有权转移的确切路径**（第 7 步展开）：

```
ThisSVSeat.OnStationEntered(SeatAPI)
  → IsPilotSeat 已是 true
  → SaccVehicleSeat.cs L120-121  EntityControl.PilotEnterVehicleLocal()
  → SaccEntity.cs L821-825       Networking.SetOwner(localPlayer, gameObject);
                                 TakeOwnerShipOfExtensions();     ← DFUNC/扩展所有权一起走
  → SaccEntity.cs L826           SendEventToExtensions("SFEXT_O_PilotEnter")
```

所以 `TakeControl` 的本质是：**绕过 VRCStation，手动重放座位进出回调，骗过座位逻辑把乘客席当作驾驶席，从而让坐在乘客席的人拿到整车的网络所有权。**

**未同步的部分（这是最大的隐患）**：

| 量 | 同步？ | 后果 |
|---|---|---|
| `Swap_Event` 这个"动作" | 是（`All` 网络事件） | 每个客户端本地重放，依赖各自本地状态一致 |
| `IsPilotSeat` / `EnableInSeat` / `PassengerFunctions` 的互换 | **否**（全是本地字段，无 `[UdonSynced]`） | 迟到玩家看到的是**原始**座位配置 |
| `Swapped` | **否** | 迟到玩家不知道现在处于交换态 |
| `SaccEntity.PilotSeat` 索引 | 只在座位 `InitializeSeat()` 时写一次（`SaccVehicleSeat.cs L285`） | 交换后**不更新**，读它的第三方脚本会拿到旧索引 |

本应用 `SFEXT_O_PlayerJoined`（L281）在迟到玩家加入时补做 `LateJoinerSwap`，但——**这个事件名全包没人发**（见「坑」#1）。

**输入与防误触**：`Update` L249-273 读扳机或 `TakeControlKey`（默认 `Space`）；`HoldToTake` 要求按住 >1 秒（阈值写死，L267）；`SFEXT_O_PilotEnter` 里 `TriggerPressTime = Time.time + 1000f`（L232）配合 `DFUNC_Selected` 把 `TriggerLastFrame` 置真（L241），实现"拿着扳机上车/选中时不触发"。`SFEXT_G_ReAppear` / `SFEXT_G_RespawnButton` → `ResetSwap()`（L221-228）。

包内使用：`Prefabs/SH-1Main.prefab`、`Prefabs/SX-TR3Main.prefab` 各 1 处（全包 grep）。

### DFUNC_KickPassengers：不是"踢别人"，是「让每个乘客踢自己」

```csharp
void Update() { ... if (Trigger > 0.75) SendCustomNetworkEvent(All, nameof(KickPassengers)); ... }  // L17-34
public void KickPassengers() { if (Passenger) EntityControl.ExitStation(); }                        // L35-41
```

关键在于 `EntityControl.ExitStation()` 本身：

```csharp
// SaccEntity.cs L1266-1270
if (MySeat > -1 && MySeat < VehicleStations.Length)
{ VehicleStations[MySeat].ExitStation(localPlayer); return true; }
```

→ **只弹出"本地玩家自己"**。VRChat 里没人能替别人 `ExitStation`，所以这套设计只能这样做：广播 `All` → **每个客户端检查自己的 `Passenger` 标志 → 是就弹自己**。

**`Passenger` 标志的真实语义**（来自 `SFEXT_P_PassengerEnter/Exit`，L42-49）：

| 来源 | 触发条件 |
|---|---|
| `SaccEntity.PassengerEnterVehicleLocal()`（`L872-886`） | **本地玩家**以乘客身份入座 → 广播 `SFEXT_P_PassengerEnter` 给该客户端**所有** extension 与 Dial_Functions |
| `SendEventToExtensions` 的乘客改写（`L1255-1261`） | 某个 `PassengerFunctions` 控制器收到 `SFEXT_O_PilotEnter` 时，被**改写**成 `SFEXT_P_PassengerEnter` 转给它的子 DFUNC |

→ `Passenger == true` 意思是「**本地玩家是乘客**（或以"本控制器的座位占用者"身份被当作乘客处理）」，**不是"车上有乘客"这个全局事实**。

由此推出两种放置方式的真实行为：

| 放置位置 | 按下时发生什么 |
|---|---|
| 驾驶席拨盘（驾驶席**没有** PassengerFunctions） | 驾驶员客户端 `Passenger=false` → 自己不动；各乘客客户端 `Passenger=true` → **乘客自己弹出** ⇒ 名字成立 |
| 驾驶席拨盘（驾驶席**有** PassengerFunctions） | 驾驶员的控制器收到改写的 `P_PassengerEnter` → 驾驶员 `Passenger=true` → **驾驶员连自己一起弹出去** ⚠ |
| 乘客的 PassengerFunctions 里 | 该乘客自己弹出（安全、语义最干净） |

另外：`SFEXT_O_PilotExit` → `SetActive(false)`（L59-62），`DFUNC_Selected/Deselected` 开关自己（L50-57）。**包内没有任何 prefab/scene 用它**（全包 grep 只在 `Scripts/`），属于"给用户自己加"的功能件。

---

## 通用开关模式（ToggleBool）

DFUNC_ToggleBool 的价值不在它自己，而在于它把「**一个布尔状态**」抽象成了一个**可跨脚本寻址的通道**。想在自己的载具上做"舱门 / 拉烟 / 灯光 / 雷达 / 起落架盖"这类只有两个状态的东西，直接用它，别再写脚本。

### 三种用法

**① 单功能件（最常规）**：填 `ToggleObjects[]`（开时亮）/ `ToggleObjects_Off[]`（开时灭）/ `ToggleEmission[]`（粒子发射）/ `BoolAnimator + AnimBoolName`，光照、碰撞体、粒子、动画一次配齐。

**② 主从（多座位/多处控制同一个开关）**：多个 ToggleBool 各挂在不同座位，`MasterToggle` 互相指（只有一个是主）。从端自己不持有状态，`Toggle()` 时直接调主端的 `SetBoolOn/Off`（L242-254）→ 天然解决"两个人同时按"的问题。

**③ 当别人的"受控端口"**（最泛用）：任何脚本都可以

```csharp
if ((bool)sw.GetProgramVariable("AnimOn")) { sw.SendCustomEvent("SetBoolOff"); }
```

`DFUNC_Laser.cs L320-327` 就是这么做的（字段 `ToggleBoolDisabler[]`，槽位类型是 `UdonSharpBehaviour`，**不依赖 DFUNC_ToggleBool 类型**）。同理，`DFUNC_Gun/Bomb/AAM/AGM/Laser/Canopy` 各自也实现了 `AnimOn + SetBoolOn + SetBoolOff` 三件套，**所以你可以把激光、机炮、炸弹控制器都塞进同一个槽位而不用改代码**。做二次开发时，跟随这个协议比自己发明广播更省事。

### 状态如何传播

| 时机 | 手段 |
|---|---|
| 本地切换 | `SendCustomNetworkEvent(All, SetBoolOn/SetBoolOff)`，每个客户端幂等执行（L261-263）。**幂等是刻意的**：重复收到不会重复触发副作用 |
| 迟入玩家 | `SFEXT_O_OnPlayerJoined`（L104-113，仅 owner 端会被 SaccEntity 发，`SaccEntity.cs L911-919`）→ 把状态推成 `OnDefault` 一致 |
| 爆炸/重生 | `SFEXT_G_Explode` / `SFEXT_G_RespawnButton` → 回到 `OnDefault` |
| owner 更换 | `SFEXT_O_TakeOwnership`（L420-437）在"既不在驾驶也不在手持"时按 PilotExit 配置纠正（处理掉线） |
| 进出驾驶 | `PilotEnterTurnOn|Off`（`SFEXT_G_PilotEnter`，带 `numUsers` 计数）/ `PilotExitTurnOn|Off` / `ToggleWhileHeld`（退出时自动关） |

### 门控（按飞行状态禁止切换）

6 个 `Allow*` 字段 + `CheckToggleAllowed()`（L365-377），状态由 `SFEXT_G_TakeOff / TouchDown / TouchDownWater / AfterburnerOn|Off / EngineOn|Off` 喂。当前不允许且是开着的 → `ToggleWhenPossible()`（L378）自动补一次关闭。

---

## 关键字段速查

### DFUNC_Grapple（L11-113）

| 字段 | 默认 | 作用 |
|---|---|---|
| `HookSpeed` | 300 | 钩子初速（配上 `HookLaunchPoint.forward`） |
| `HookRange` | 340 | 最大绳长；`AprHookFlyTime = HookRange/HookSpeed` |
| `HookStrength` | 10 | 主拉力系数 |
| `SwingStrength` | 20 | 绳被拉长时的弹性系数 |
| `PullReductionStrength` | 5 | 绳松弛时的抑制系数 |
| `MaxExtraStrByDist` | 10 | ⚠️ **全文件无引用**（疑似遗留字段） |
| `PullStrOverDist` | 曲线 | 拉力随距离的曲线（必须配，否则拉力全 0） |
| `SphereCastAccuracy` | 0.125 | 挂接反查的起始球半径（每轮 ×2，上限 17） |
| `TwoWayForces` / `TwoWayForces_LocalForceMode` | true / **true** | 见上文两向力表 |
| `TwoWayForces_DisableIfOccupied` | false | 目标有人时不做两向力 |
| `HoldTargetUpright` | false | 把连接点吸到质心上方（射线重定偏移，L226-238） |
| `UseForceApplyPoint` / `ForceApplyPoint` | true / 空 | 力施加点（默认回退 `HookLaunchPoint`） |
| `HandHeldGunMode` / `DisablePulling` / `PlayerMass` | false / false / 150 | 手持枪模式；力施加在人而非枪；玩家等效质量 |
| `MoveGunToSelfOnAirDrop` | true | 空中丢枪自动追到面前 |
| `CustomPickupMode` | false | 对接 SaccEntity 自定义拾取 |
| `KeyboardSelectMode` | false | true 时 `KeyboardInput()` 变成"选中该功能"而不是开火 |
| `OnlyFireIfTargetPredicted` | false | 必须有预测命中才允许开火 |
| `AutoTargetTime` / `AutoTargetAngle` | 0.2 / 25° | 预测记忆时长/夹角（private，只能改代码） |
| `RunEventOnTargets` / `HitEventName` | false / `_interact` | 打中物发事件 |
| `ResetHookOnExitVehicle` | false | 下车是否自动收钩 |
| `AlignHookOnFire` | false | 开火时把 Hook 朝向对齐发射点（钩子不是发射点的子物体时用） |

### DFUNC_ToggleBool（L12-63）

`MasterToggle`｜`BoolAnimator`+`AnimBoolName`｜`Dial_Funcon[]`+`InvertFuncon`｜`ToggleObjects[]`/`ToggleObjects_Off[]`/`ToggleEmission[]`｜`OnDefault`｜`PilotExitTurnOff`(默认 true)/`PilotExitTurnOn`/`PilotEnterTurnOff`/`PilotEnterTurnOn`｜`ToggleMinDelay`｜`ToggleWhileHeld`+`ToggleWhileHeldKey`｜`use_OnPickupUseDown`｜`OpensDoor`+`DoorOpenTime`+`DoorCloseTime`+`EffectedSeats[]`｜6×`Allow*`（全默认 true）

### 其他 6 个的高频字段

| 文件 | 关键字段 |
|---|---|
| `TakeControl` | `ThisSVSeat`(必填)、`MoveTransforms[]`+`MoveTransforms_CoPosition[]`、`HoldToTake`、`TakeControlKey`=Space、`PilotRadio`/`ThisSeatRadio` |
| `SlideAnimation` | `SAVControl`(必填)、`SyncUpdateRate`=0.25、`AnimUpKey/AnimDownKey`=PageUp/PageDown、`AnimDefaultValue`、`AnimMoveSpeed`=1、`LoopingAnimation`、`ResetOnEnter`、`AnimFloatName` |
| `Smoke` | `SAVControl`(必填)、`DisplaySmoke[]`、`SmokeColorIndicatorMaterial`、`HUD_SmokeOnIndicator`、`AllowChangeColor`=true |
| `Tractor` | `TractorTop`/`TractorCenter`（朝向敏感）、`LaunchDirection`（蓝箭头=抛出方向）、`tractorHeight`=100、`tractorRadius`=15、`PullRadius`=3/`PullRadius_Min`=1、`LaunchStrength`、`JumpToEscape`/`RespawnToEscape`=true |
| `ToggleEngine` | `SAVControl`(必填)、`ToggleMinDelay`=6、`StartUpTime`=5、`DoEngineStartupAnimBool`+`EngineAnimator`+`AnimEngineStartupAnimBool`="EngineStarting" |
| `RadioPTT` | `Radio`(必填)、`PTT_Key`、`ToggleMode`、`Toggle_DefaultOn`=true、`use_OnPickupUseDown` |

---

## 收到的事件（SFEXT_*）

事件名后缀含义：`O_` = 本地（本客户端）、`G_` = 全局（所有人都会收到，含"别人上了车"）、`L_` = 本地/即时、`P_` = 乘客语义（本地玩家是乘客，或被乘客控制器改写而来）。详见 00 号文档。

| 事件 | 实现者 | 语义 |
|---|---|---|
| `SFEXT_L_EntityStart` | Grapple L365、ToggleBool L74、TakeControl L46、SlideAnimation L43、Smoke L53、Tractor L66、ToggleEngine L33、RadioPTT L28 | 唯一初始化钩子；`EntityControl` 已注入、`IsOwner` 已定 |
| `SFEXT_L_OnEnable` | ToggleBool L100、ToggleEngine L39 | 重新 OnEnable 时恢复 Animator bool 状态 |
| `SFEXT_O_PilotEnter` | Grapple L747、ToggleBool L157、TakeControl L229、SlideAnimation L52、Smoke L79、Tractor L67、RadioPTT L106 | 本地玩家成为驾驶 / 拿起物品 |
| `SFEXT_O_PilotExit` | Grapple L726、ToggleBool L165、TakeControl L234、SlideAnimation L61、Smoke L87、Tractor L68、ToggleEngine L101、RadioPTT L114 | 本地玩家离开驾驶；**多数在这里 `SetActive(false)`** |
| `SFEXT_G_PilotEnter` | Grapple L758、ToggleBool L138、SlideAnimation L66、Smoke L95、Tractor L101 | **只要有人**在驾驶（含别人）；`numUsers` 计数用 |
| `SFEXT_G_PilotExit` | Grapple L777、ToggleBool L170、SlideAnimation L73、Smoke L100、Tractor L108 | 车上没人了才归零 |
| `SFEXT_G_OnPickup` / `SFEXT_G_OnDrop` | Grapple L842/846、ToggleBool L409/410、Tractor L96/92 | 全局拾取/放下（手持物） |
| `SFEXT_O_OnPickup` / `SFEXT_O_OnDrop` | Grapple L796/808、ToggleBool L407/408、Tractor L69/70、RadioPTT L121/125 | 本地拾取/放下 |
| `SFEXT_O_OnPickupUseDown` / `Up` | Grapple L850/854、ToggleBool L412/416、Tractor L219/223、RadioPTT L130/134 | 拾取物的扳机按下/松开 |
| `SFEXT_O_TakeOwnership` / `LoseOwnership` | Grapple L736/742、ToggleBool L420、SlideAnimation L263/268 | 所有权变更；DFUNC 在这里更新自己缓存的 `IsOwner` |
| `SFEXT_O_OnPlayerJoined` | ToggleBool L104、Smoke L253 | ⚠️ 只有 owner 端会收到（`SaccEntity.cs L911-919`），用于给迟到玩家补状态 |
| `SFEXT_G_Explode` | Grapple L711、ToggleBool L189、SlideAnimation L251、Smoke L118、ToggleEngine(无，走 ReAppear) | 爆炸：收钩/恢复默认/停烟 |
| `SFEXT_G_RespawnButton` | Grapple L763、ToggleBool L335、TakeControl L225、SlideAnimation L255、Smoke L122、ToggleEngine L150 | 重生按钮（注意 `SendRespawn` 是 NetworkCallable，`SaccEntity.cs L1306-1307`） |
| `SFEXT_G_ReAppear` | TakeControl L221、ToggleEngine L145 | 载具重新出现：撤销驾驶权交换 / 强制熄火 |
| `SFEXT_G_TakeOff` / `TouchDown` / `TouchDownWater` | ToggleBool L347/353/359 | 空/地/水状态 → 门控 |
| `SFEXT_G_AfterburnerOn/Off`、`SFEXT_G_EngineOn/Off` | ToggleBool L391/386/397/402 | 门控状态；ToggleEngine L183/190 也收 EngineOn/Off 来点亮 Funcon |
| `SFEXT_G_EngineStartup` / `EngineStartupCancel` | ToggleEngine L112/L143 **发出**，音效件接收（`SAV_SoundController.cs L768/L779`） | 启动音 |
| `SFEXT_G_Wrecked` / `NotWrecked` / `NoFuel` / `NotNoFuel` | ToggleEngine L197/201/205/207 | 阻止启动 |
| `SFEXT_P_PassengerEnter` / `Exit` | Smoke L107/114、KickPassengers L42/46 | 见 KickPassengers 专节；**Smoke 用它来点亮乘客的 HUD 指示** |
| `OnPlayerRespawn`(VRC) / `InputJump`(VRC) | Grapple L1018、Tractor L228 / Tractor L174 | 手持物重生收钩；牵引逃脱 |
| `OnDeserialization`(VRC) | Grapple L114、SlideAnimation L225 | 同步量到达时的反查/插值 |

---

## 发出的事件

### 经 `SendEventToExtensions` 广播（9 个文件里只有 3 个会发）

| 事件 | 发出者 | 条件 |
|---|---|---|
| `SFEXT_L_GrappleAttach` / `SFEXT_L_GrappleDetach` | Grapple L213 / L538 | 发给**被钩实体**（不是自己），用于它的特效/音效（`SAV_EffectsController`、`SGV_EffectsController.cs L507`、`SaccAirVehicle.cs L2424/2436`、`SaccGroundVehicle` 手刹 `DFUNC_CarBrake.cs L351/357`） |
| `SFEXT_G_GrappleActive` / `GrappleInactive` | Grapple L295 / L515 | 发给**自己这辆车**，挂上/脱离时 |
| `SFEXT_G_SmokeOn` / `SmokeOff` | Smoke L248 / L250 | **仅 `EntityControl.IsOwner` 时** |
| `SFEXT_G_EngineStartup` / `EngineStartupCancel` | ToggleEngine L112 / L143 | 音效件用来播启动音（`SAV_SoundController.cs L768/779`） |

> TakeControl / SlideAnimation / Tractor / ToggleBool / RadioPTT / KickPassengers **一个 SFEXT_ 都不发**。它们要么只操作对象，要么只发网络事件。

### 网络事件（`SendCustomNetworkEvent`）

| 目标 | 事件 | 发出者 |
|---|---|---|
| `All` | `Swap_Event` / `UnSwap_Event` / `LateJoinerSwap` | TakeControl L107/109/284 |
| `All` | `SetBoolOn` / `SetBoolOff` | ToggleBool（多处；从端发给 MasterToggle） |
| `All` | `EngineOn` / `EngineOff` / `EngineStartup` / `EngineStartupCancel` / `JustEngineOn` | ToggleEngine L79-92/127 |
| `All` | `KickPassengers` | KickPassengers L29/65 |
| `Others` | `NetworkUpdateSmoke(bool, Vector3)`（`[NetworkCallable]`） | Smoke L153/198/266 |
| `Self` 或 `All` | `Call_PTT_ON` / `Call_PTT_OFF`（发给 `Radio`） | RadioPTT L95-104 |

### 同步变量（只有 3 个文件有）

| 文件 | 变量 | 模式 |
|---|---|---|
| Grapple | `_HookLaunched`(bool)、`_HookAttachPoint`(Vector3) | Manual |
| Tractor | `_TractorOn`(bool) | Manual |
| SlideAnimation | `AnimValue`(float) | **未声明**（靠 Inspector 设 Manual/None） |

### 直接的跨脚本调用

- `EntityControl.KeepAwake_++/--`（Grapple L293/L525）、被钩实体 `HookedEntity.KeepAwake_±`（L212/L532）→ `SaccEntity.cs L163-179` 广播 `SFEXT_L_KeepAwake/KeepAwakeFalse`。
- `HookedEntity.SetProgramVariable("DisallowOwnerShipTransfer", ±1)`（Grapple L272/L503）→ `SaccEntity.cs L151-160` 的 `FieldChangeCallback`。
- `SAVControl.SetProgramVariable("_EngineOn", bool)`（ToggleEngine L166/L173/L180）→ `SaccAirVehicle.cs L292-347` 的 `FieldChangeCallback`（**会广播 `SFEXT_G_EngineOn/Off`**）。
- `SoundControl.SendCustomEventDelayedSeconds("UpdateDoorsOpen", t)`（ToggleBool L283/291/317/325）；`EntityControl.VehicleSeats[i].SetProgramVariable("numOpenDoors", ±1)`。
- `SAVControl.SetProgramVariable("_EngineOn", ...)` / `GetProgramVariable("_PreventEngineToggle")`（ToggleEngine）。
- `GrappleEventCallbacks[i].SendCustomEvent("DFUNC_Grapple_Attached"/"Detached")`（Grapple L1025-1032）。
- 命中物 `SendCustomEvent(HitEventName)`（Grapple L439/L460）。

---

## 与其他子系统的接口

| 子系统 | 交互点 |
|---|---|
| `SaccEntity` | `EntityControl` 注入；事件总线；`IsOwner` / `MySeat` / `Occupied` / `Piloting` / `Holding` / `InVR` / `dead` / `wrecked` / `Using`；`DisallowOwnerShipTransfer`；`KeepAwake_`；`ExitStation()`；`ToggleStickSelection(dfunc)`；`GetExtention(typeName)`（**会遍历 `Dial_Functions_L/R`**，`SaccEntity.cs L1310-1327`） |
| `SaccVehicleSeat` | `IsPilotSeat` / `EnableInSeat[]` / `PassengerFunctions` / `SeatedPlayer` / `Fake` / `numOpenDoors`；`OnStationEntered/Exited` **被 TakeControl 直接调用** |
| `SAV_PassengerFunctionsController` | 自带 `Dial_Functions_L/R` + `SendEventToExtensions_Gunner`；把 `O_PilotEnter` 改写成 `P_PassengerEnter`（`SaccEntity.cs L1255-1261`） |
| `SaccAirVehicle` | `_EngineOn`/`EngineOn`、`_PreventEngineToggle`、`EngineOnOnEnter`/`EngineOffOnExit`、`ControlsRoot`、`ThrottleSensitivity`、`Occupied`（ToggleEngine / SlideAnimation / Smoke / TakeControl） |
| `SaccSeaVehicle` / `SaccGroundVehicle` | 同类角色，但 **TakeControl 写死 `SaccAirVehicle`**（见坑 #3） |
| `SAV_SoundController` / `SGV_EffectsController` | `UpdateDoorsOpen` + `numOpenDoors`（ToggleBool 的门） |
| `SAV_Radio` | `PTT_MODE` / `PTT_ACTIVE` / `Call_PTT_ON|OFF` / `RadioSeats[]`（RadioPTT、TakeControl 的电台槽位互换） |
| `SAV_EffectsController` 等 | 收 `SFEXT_L_GrappleAttach/Detach`、`SFEXT_G_SmokeOn/Off`、`SFEXT_G_EngineStartup*` |
| VRChat SDK | `VRC_Pickup`（`OnPickup` 系列经 SaccEntity 转发）、`VRCStation.ExitStation`、`Networking.SetOwner/IsOwner`、`VRCPlayerApi.SetVelocity/TeleportTo/GetTrackingData/IsPlayerGrounded/IsUserInVR`、`[NetworkCallable]`(UdonNetworkCalling) |
| 第三方/自定义 | 靠 `SetProgramVariable` + `SendCustomEvent` 的字符串契约（`AnimOn`/`SetBoolOn`/`SetBoolOff`、`UpdateDoorsOpen`、`DFUNC_Grapple_Attached`、`HitEventName`） |

---

## 坑与陷阱

### 所有权 / 乘客

1. **`DFUNC_TakeControl` 的迟到玩家同步是死代码。** L281 实现的是 `SFEXT_O_PlayerJoined()`，但 `SaccEntity` 广播的是 `SFEXT_O_OnPlayerJoined`（`SaccEntity.cs L916`）。全包 grep `SFEXT_O_PlayerJoined` **只有这 1 处**（就是定义本身）。后果：`IsPilotSeat`/`EnableInSeat`/`PassengerFunctions` 的互换本来就不联网，而补做的 `LateJoinerSwap()`（L274-280）永远不会被触发 → **迟到玩家看到的是交换前的座位配置**，他看到的"驾驶席"和实际能开车的人不一致。`SaccVehicleSeat.OnPlayerJoined`（`L445-455`）也只补发座椅位置，不修座位配置。想修就把它改名成 `SFEXT_O_OnPlayerJoined`。

2. **`TakeControl()` L104 直接解引用 `SAVControl`，无 null 检查。** 而 `SAVControl = EntityControl.GetExtention(GetUdonTypeName<SaccAirVehicle>())`（L54）在**只挂了 `SaccSeaVehicle`/`SaccGroundVehicle` 的载具上返回 null**（`SaccEntity.GetExtention` 是精确类型名匹配）。对比 `Swap_Event` L117 是有 `if (SAVControl && ...)` 保护的 → 说明作者知道可能为空，只是漏了 `TakeControl`。把「换驾驶」搬给船/车之前先补这个判断。

3. **换驾驶是"全客户端广播 + 本地座位手术"，没有任何状态同步变量。** 它依赖所有客户端对"谁在哪个座位"的本地认知一致；任何本地分叉（迟到、中途加入、player left 竞态）都会让不同客户端上的驾驶席认知不同。而 `SaccEntity.PilotSeat` 索引在交换后**不会更新**（只在 `SaccVehicleSeat.InitializeSeat()` L285 写一次），第三方脚本读它会拿到旧索引。

4. **`KickPassengers` 的 `Passenger` 标志是「本地玩家自己是乘客」，不是「车上有乘客」。** 它会广播到所有人，但在每个客户端只弹**自己**（`SaccEntity.ExitStation()` 用的 `localPlayer`+`MySeat`，L1266-1270）。所以：放在驾驶席拨盘上时，**如果驾驶席自己有 `PassengerFunctions`，驾驶员会被一起弹出去**。而且它没有任何 prefab 用它，属于"用户自己加的东西"，语义坑只能靠文档传下去。

5. **`DisallowOwnerShipTransfer` 是本地整数，只在严格配对的 attach/detach 里 ±1。** 如果抓钩"挂上"之后没能走到 `ResetHook()`（例如抓钩方中途退出、场景被卸载、脚本被禁用、或在 `TwoWayForces=false`/目标有人且 `LocalForceMode=true` 的路径下、而此前又因为另一路径 +1 过），被钩载具在**那个客户端**上的计数会永久 >0 → 它的飞行员入座时不再 `SetOwner`（`SaccEntity.cs L821`）、拿起载具时也不再夺扩展所有权（L1029）。全包只有 Grapple 增减这个计数，没有别的复位点。

### 抓钩物理

6. **`-Vector3.zero` 被当成"解除"哨兵值**（L128/L481/L567/L718/L770/L814/L860）。也就是说**真实命中点正好等于世界原点 `(0,0,0)` 会被误判为"解除"**。配合下面的雷达式反查，几乎不影响实际手感，但写工具/校验时要知道这个魔法值。

7. **挂接点是"每个客户端本地重算"的，用逐步扩大的球体重叠去猜。** 只同步一个 Vector3（L123），`HookAttachPoint` setter 里的 `SphereCastAll` 半径从 0.125 开始**每轮 ×2 直到 17**（L150-153）→ 极端延迟或目标已移走时可能**抓错东西**（抓到旁边另一辆车/地形），且每次挂接最多 8 次球体查询（性能上也不便宜）。另外**非凸 `MeshCollider` 不参与 `ClosestPoint`**（L174-176），距离按 0 算 → 会被优先选中。

8. **`HookedEntity` 可能与真正挂上的 collider 不是同一个物体。** 在 `while` 循环里，`nearestEntity` 与 `nearestCollider/nearestDist` 是一起更新的，但更新条件是"这一次命中的距离更近"；如果最终最近的那次命中**没有 `attachedRigidbody`**（例如一棵树、地形），`nearestEntity` 会**保留上一轮（更远那轮）找到的载具**。后果：`KeepAwake_++`、`SFEXT_L_GrappleAttach`、`DisallowOwnerShipTransfer+1` 全都作用到一个**没被钩住**的载具上。（`nearestEntity` 声明在循环外，L147，每轮不重置。）

9. **抓自己被降级成"抓世界"。** 命中里排除自己的 `SaccEntity`（L183）；若附近只有自己的 collider，`HookedTransform` 仍为 null → 走 `HookWorldPos()`（L192-195），挂到 `transform.root` 且 `HookedRB = null` → **看起来绳子挂住了，实际一点力都不施加**（`FixedUpdate` 里 `HookedRB` 判空跳过），但 `KeepAwake_++` 照旧。同时 `hitSelf`（L143/L169）是个**只写不读的死变量**。

10. **`SkippedFrames = SkippedFrames++`（L585）是空操作**（自增后把旧值写回）→ 帧数永远停在 1。这段是为了绕"`VRCPlayerApi` 物理值只在 `Update` 更新"的 bug（L577-579 有链接），原意是"位置连续 N 帧没变就把力累积到后面补偿"，但计数不增长 → 阈值 `Time.fixedDeltaTime * (SkippedFrames + 1) > 0.0501f`（L584）永远达不到 → **退化为"位置两帧相同就跳过施力"**，`_skippedFrames` 恒为 1（L606/L612 的预乘也是摆设）。注释自己写着 "It's not perfect but it works well enough"（L577）。

11. **owner 与非 owner 两条施力路径时间步不同**：owner 用 `Time.fixedDeltaTime`（L652/L667），`NonLocalAttached` 分支用 `Time.deltaTime`（L707）→ 帧率/物理步长不一致时两条路径的力不等价。

12. **`TwoWayForces_LocalForceMode` 的 Inspector 提示与代码行为**（L28）：提示说"力由被钩载具的客户端施加……**要求该字段为 false**"，但按代码，**正是 `true`** 时才走"被钩方自己拉自己"的 `NonLocalAttached` 路径（L239-258 + L676-709）；`false` 时是抓钩方无条件夺权自模拟（L261-264）。**以代码为准，别照抄注释。**

13. **`MaxExtraStrByDist`（L45）在文件里没有任何引用**——配了不生效，疑为遗留字段。

### 生命周期 / 事件

14. **DFUNC 的 GameObject 生命周期由它自己管，不要当"常驻事件接收者"。** Grapple（L360/L725）、ToggleBool（L167/L119...）、Smoke（L92）、ToggleEngine（L102）、Tractor（L121-123）、KickPassengers（L61）、RadioPTT（L116）都会 `SetActive(false)` 自己。好消息是 **Udon 的 `SendCustomEvent` 不受激活状态影响**，坏消息是 **`Update/FixedUpdate/LateUpdate` 会停**。做扩展时：要每帧跑的逻辑不要挂在 DFUNC 自己的 GameObject 上。

15. **`KeyboardInput()` 在本组有两种完全不同的语义**：Grapple（L784-795）、ToggleBool（L199）、ToggleEngine（L209）、Tractor（L214）、KickPassengers（L63）＝"执行这个功能"；TakeControl（L286-296）、Smoke（L226-236）＝"把这个功能绑到摇杆/键盘选择"（调 `ToggleStickSelection`）。抄代码时看清是哪种。

16. **`LeftDial` 默认 `false` = 读右扳机。** DFUNC 必须真的在 `Dial_Functions_L[]`/`Dial_Functions_R[]`（实体或乘客控制器）里才会被注入（`SaccEntity.cs L1170-1185`、`SAV_PassengerFunctionsController.cs L272-286`）；只把脚本挂上去不进数组 → 永远不会被 `DFUNC_Selected`，而 `LeftDial` 保持默认值。

17. **`SFEXT_L_EntityStart` 的初始 `IsOwner` 是"实例 master"**（`SaccEntity.cs L264`），不是"当前真实 owner"。缓存它的 DFUNC（Grapple L375、SlideAnimation L49）必须靠 `SFEXT_O_TakeOwnership/LoseOwnership` 更新——这两个都实现了，但自定义 DFUNC 别忘了。

### 开关 / 门 / 载具

18. **ToggleBool 的 6 个 `Allow*` 默认全 `true`**（L43-52），判定又写成 `(AllowToggleGrounded || InAir)` 这种"或"的形式 → 默认配置下**所有限制恒不生效**。要做门控必须逐项改成 `false`。

19. **ToggleBool `ToggleMinDelay` 的括号优先级错误**（L91）：`if (OpensDoor && (a) || (b))` 实际是 `(OpensDoor && a) || b`。后果：**非门类开关只要你把 `DoorOpenTime` 留成非 0（默认 0 还好），`ToggleMinDelay` 就会被覆盖成 `max(DoorCloseTime, DoorOpenTime)`**，凭空多出切换延迟。

20. **ToggleBool 从开关依赖主开关先初始化**：从端在 `SFEXT_L_EntityStart` 里读主端的 `ToggleMinDelay`（L87），主从同帧内谁先由数组/prefab 顺序决定；主端在后就抄到默认值 0。同理从端的门控判定（`Toggle()` L242-254）以主端的 `ToggleTime` 为基准。

21. **ToggleEngine 关机要双击（0.4 秒内两次，L58-61），开机单击**；`ToggleMinDelay` 默认 6 秒会同时卡住"关→开"。`EngineOff()` 里 `ToggleTime = Time.time - StartUpTime`（L179）是绕过延迟的技巧——改 `StartUpTime` 会连带影响它。

22. **SlideAnimation 是唯一没写 `[UdonBehaviourSyncMode]` 的脚本**（L10），且头注释明确要求 Inspector 选 "Manual 或 None"（L12）。忘了设就可能按默认模式同步 `[UdonSynced] AnimValue`。而且 `AnimValue` 同时标了 `[System.NonSerialized]`（L18）→ Inspector 看不到、设不了初值（初值走 `AnimDefaultValue`），但**`NonSerialized` 并不会阻止 Udon 同步它**。

23. **Smoke 没有同步变量，全靠一次性网络事件**（`Others`，L153/198/266）→ 丢事件就是"别人看不到你的烟色/烟状态"，直到你下次改状态；迟到玩家靠 `SFEXT_O_OnPlayerJoined` 延迟 5 秒补发（L253-262）兜底。而且**改色不能脱离开关**：按下扳机第一帧就已经切换了 `SmokeOn`（L152），按住 0.4 秒才进入改色（L159）。

24. **Tractor 的吸入只作用于本地玩家**（L189/L195 全是 `Networking.LocalPlayer`），`Update` 里也没有 ownership 检查 → 每个客户端各自计算。`TractorOn` 是同步的（Manual），所以**别人能看到 FX 和指示灯，但"被吸"是各人自己客户端的事**。它用 `TeleportTo` 逐帧插值，高延迟下体验很差。

25. **RadioPTT 非 owner 时把 `Call_PTT_ON/OFF` 广播给 `All`**（L97/L104），靠 `SAV_Radio` 内部的 owner 判断过滤（`SAV_Radio.cs L244/L250`）——房间里每个人都会收到一次无参数网络事件然后丢弃。另外它的开麦顺序依赖"延迟 15 帧"（L112），是对 `SAV_Radio` 初始化顺序的硬编码假设。

---

## 存疑 / 没看懂的地方

1. **`SFEXT_O_PlayerJoined` 到底是笔误还是有人在别处发？** 我 grep 了整个包（`Scripts` + 全部 `.prefab`/`.unity` 文件）只找到 `DFUNC_TakeControl.cs L281` 这一处，所以判定为死代码；但如果世界里有**手写的 Udon 图**或第三方脚本发这个名字，结论就反转。建议在 Unity 里搜一次 `SendEventToExtensions("SFEXT_O_PlayerJoined")` 与 Udon Graph 资产。

2. **`TakeControl()` 的 `gameObject.activeInHierarchy || !SAVControl.Occupied`（L104）在实战中什么时候为假？** 我推不出"功能被选中却不在 activeInHierarchy"的情形（`DFUNC_Selected` L239-243 会 `SetActive(true)`），所以这个守卫可能恒真 = 形同虚设。没在场景里验证。

3. **`TwoWayForces_LocalForceMode` 到底推荐哪个值？** 代码逻辑我能确定（见坑 #12），但"注释写反了"还是"我读错了工具提示的对象"没法从源码证实——建议实测两种模式的手感与所有权抖动。相关：`TwoWayForces_DisableIfOccupied`、`TwoWayForces_LocalForceMode`、`DisablePulling` 三个字段的相互作用我只做了静态推导。

4. **`HoldTargetUpright` 的偏移重算（L226-238）我只读懂了意图**（把连接点从质心下方挪到向上射线命中点），没有验证"目标被拉住时会保持直立"的几何效果，也没看出 `Vector3.Distance(targCoMPos, HookLaunchPoint.position)` 直接当"上方距离"用是否合理（注释里有个被注释掉的 `/ 2f`，L230）。

5. **`KeepAwake_` 的实际消费者没查。** `SaccEntity.cs L163-179` 会广播 `SFEXT_L_KeepAwake/KeepAwakeFalse` 并维护 `KeepAwake` bool，但**谁消费它**（是 SaccAirVehicle 的睡眠控制？还是别的）我没读；抓钩"抓紧不睡"的真实效果因此无法确认。

6. **`DFUNC_KickPassengers` 在"驾驶席没有 PassengerFunctions"时的 `Passenger` 标志**在驾驶员客户端是否真的一直是 false —— 我按 `SaccEntity.cs L872-886`（`P_PassengerEnter` 只在 `PassengerEnterVehicleLocal` 发）与 L1255-1261 的改写规则推的，**没有逐个配置组合实测**（尤其"驾驶席 + 乘客席都有 PassengerFunctions"的载具）。

7. **`DFUNC_Smoke` 的 `Dial_Funcon` 在乘客入座时的初始值**：`SFEXT_P_PassengerEnter` 里用 `localSmoking`（L110/L111）——`localSmoking` 是本地状态，而 `SFEXT_G_PilotExit` 会把 `SmokeOn=false`（L105）→ 别人重新上车时指示灯的初值可能与他看到的实际烟雾不一致。这是推演，没实测。

8. **`DFUNC_ToggleBool` 的 `SFEXT_G_Explode`（L189-198）与 `SFEXT_G_RespawnButton`（L335-344）在 `OnDefault=true` 时是"确保开着"** —— 也就是**炸了以后烟/灯可能自动亮起**（只要 `OnDefault=true`）。这是刻意的（有些灯必须常亮）还是会让人意外，取决于用例。
