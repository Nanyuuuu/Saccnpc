# 00 · SaccFlightAndVehicles 总览与 SaccEntity 中枢

> 本系列文档是对 `SaccFlightAndVehicles 1.8.1`（VRChat 载具框架，UdonSharp）的完整通读成果。
> `00` 由主会话读源码 + `Instructions.txt` 写出；`01`~`08` 由分头通读各子系统的成员写出。
>
> **读源码时间**：2026-10-11 ｜ **代码规模**：88 个 `.cs` / 36,667 行

---

## 1. 这是什么

一套给 **VRChat 世界**用的载具框架。作者 Sacchan。包含飞机、直升机、船、车、坦克、手持武器、防空炮、靶子、竞速、击杀榜等完整玩法件。

- **语言**：UdonSharp（C# 的严格子集，编译成 VRChat 的 Udon 程序）
- **安装**：把 `SaccFlightAndVehicles` 文件夹整个放进 `Assets/`
- **升级**：用文件夹浏览器**删掉旧的整个文件夹**再放新的 —— **不要在 Unity 里操作**

> ⚠️ **升级会删掉整个文件夹** → **自己写的扩展脚本绝对不能放进包里**。本项目把
> `AI_AltitudeHold.cs` 等放在 `Assets/SaccFlightAI/` 就是这个原因。

---

## 2. 分层架构

```
SaccEntity                        ← 中枢：事件总线 + 拥有者 + 血量 + 座位
  ├── Rigidbody                   ← 物理本体挂在 SaccEntity 上
  ├── 载具控制脚本（三选一）
  │     SaccAirVehicle / SaccSeaVehicle / SaccGroundVehicle
  ├── ExtensionUdonBehaviours[]   ← 扩展：音效、特效、同步、电台、AI…
  ├── Dial_Functions_L[]          ← 左拨盘功能（DFUNC_*）
  ├── Dial_Functions_R[]          ← 右拨盘功能（DFUNC_*）
  ├── PassengerFunctionControllers[]  ← 由带 PassengerFunctions 的座位自动收集
  └── VehicleStations[] → VehicleSeats[]  ← 座位（VRCStation + SaccVehicleSeat）
```

**三种载具是平行的三套**：空中 / 水面 / 地面各有一个「主控制脚本」，它们都挂在
`SaccEntity` 下，共用同一套事件系统、座位系统、伤害系统、所有权系统。

> 详细的地面载具实现见 `06`；空中的见 `01`。

---

## 3. 事件系统（整套框架的核心抽象）

### 3.1 派发路径

`SaccEntity.SendEventToExtensions(string eventname)`：

```csharp
// L1212-1226
foreach (EXT in ExtensionUdonBehaviours) EXT.SendCustomEvent(eventname);
foreach (EXT in Dial_Functions_L)       EXT.SendCustomEvent(eventname);
foreach (EXT in Dial_Functions_R)       EXT.SendCustomEvent(eventname);
// L1227-1264：PassengerFunctionControllers，带事件名改写（见下）
```

**关键点（会误导人的地方）**：

> `SaccEntity` L14 的 Inspector 提示写着
> "Put all scripts used by this vehicle that use the event system into this list
> (**excluding DFUNCs** and PassengerFunctionsControllers)"
>
> 但 DFUNC **照样收得到全部事件** —— 因为它们住在 `Dial_Functions_L/R` 里，
> 而上面那个循环也遍历那对数组。别被那句提示骗了。

### 3.2 事件前缀的语义

| 前缀 | 含义 | 例子 |
|---|---|---|
| `SFEXT_L_*` | **Local** —— 只在本客户端有意义 | `SFEXT_L_EntityStart`、`SFEXT_L_BulletHit` |
| `SFEXT_O_*` | **Owner** —— 拥有者客户端触发 | `SFEXT_O_PilotEnter`、`SFEXT_O_TakeOwnership` |
| `SFEXT_G_*` | **Global** —— 所有客户端都要知道的 | `SFEXT_G_Explode`、`SFEXT_G_PilotEnter` |
| `SFEXT_P_*` | **Passenger** —— 本地乘客视角 | `SFEXT_P_PassengerEnter` |

### 3.3 乘客控制器的事件改写

发给 `PassengerFunctionControllers` 时，事件名会被**字符串替换**（L1255-1259）：

```
G_PilotEnter → G_PassengerEnter
G_PilotExit  → G_PassengerExit
O_PilotEnter → P_PassengerEnter
O_PilotExit  → P_PassengerExit
```

外加递归保护：`passengerFuncIgnorePassengerFlag` 与 `PFIPF_local` 快照（L1204-1209）。
`SFEXT_L_EntityStart` / `O_LoseOwnership` / `O_TakeOwnership` 三个事件**不做改写**直接转发。

### 3.4 生命周期顺序

```
SaccEntity.Start()
  ├─ Initialized = true
  ├─ [编辑器无 clientsim 时] 伪造飞行员：Holding/Piloting/IsOwner/Using/InVehicle/Occupied 全置真
  ├─ 收集 VRCStation[] → SaccVehicleSeat[] → PassengerFunctionControllers[]
  ├─ 算拨盘角度：LStickFuncDegrees = 360 / 功能数
  ├─ 给四类收件人赋 EntityControl（L385-400）
  ├─ TellDFUNCsLR() —— 给每个 DFUNC 标 LeftDial / DialPosition
  └─ SendEventToExtensions("SFEXT_L_EntityStart")     ← L418，唯一的初始化广播
     └─ [编辑器] PilotEnterVehicleLocal() + PilotEnterVehicleGlobal(null)
```

收件人实现 `public void SFEXT_L_EntityStart()` 即可被调用。

---

## 4. SaccEntity 详解

### 4.1 关键字段

| 字段 | 说明 |
|---|---|
| `ExtensionUdonBehaviours[]` | 扩展列表（自己写的脚本加这里） |
| `Dial_Functions_L[]` / `_R[]` | 拨盘功能数组，**顺序 = 顺时针顺序** |
| `PassengerFunctionControllers[]` | 运行时从座位自动收集 |
| `ArmorStrength` | 装甲强度，伤害除以它 |
| `NoDamageBelow` | 低于此值的单次伤害完全免疫（坦克设 100）|
| `OutsideVehicleLayer` | 载具碰撞体所在层（默认 17 Walkthrough）|
| `OnboardVehicleLayer` | 进入载具后切到的层（默认 31）—— 防自己打自己 |
| `AAMTargetsLayer` | AAM 锁定层（默认 25）|
| `InEditor` | 编辑器/clientsim 标志，**很多逻辑依赖它** |
| `_wrecked` / `_dead` / `_invincible` | 三个状态，通过属性 `wrecked` / `dead` / `invincible` 访问，**setter 会广播事件** |
| `QueuedDamage` / `LastHitDamage` / `LastAttacker` | 伤害累积与击杀归属 |

### 4.2 伤害系统

**唯一的伤害入口是 `SaccEntity.WeaponDamageVehicle()`**（L475）。全包有 **9 处**调用它，
且分成**两条完全不同的送达路径** —— 这是最容易看漏的地方：

```
路径 A · 粒子碰撞（机炮 / 光束类）
  DFUNC_Gun 只给「射手本人」开启隐形伤害粒子 GunDamageParticle
    → 粒子打到目标 → SaccEntity.OnParticleCollision (L427)
    → 从粒子子物体的名字解析 d: / t: → damage = d值 / ArmorStrength
    → WeaponDamageVehicle()

路径 B · 直接调用（导弹 / 炸弹 / 激光 / 溅射）
  SAV_*Controller 自己做射线或重叠检测，先读目标装甲
    （碰撞体下的 a:<值> 子物体，没有就退回 ArmorStrength）
    → dmg = BeamDamage / Armor
    → 直接 WeaponDamageVehicle()
```

9 处调用点：`SAV_AAMController:637,702`、`SAV_AGMController:249,378`、
`SAV_BombController:280,456`、`SAV_HitScanShot:113,311`、外加粒子路径的 `SaccEntity:473`。

> `SaccTarget.cs:48` 有它**自己的一份** `OnParticleCollision` —— 靶子不是 `SaccEntity` 的子类，
> 所以那条路不经过 `WeaponDamageVehicle`。

#### 粒子路径的参数编码

粒子系统的**子物体名字编码参数**（改伤害不用碰代码，改名字即可）：

| 名字 | 含义 |
|---|---|
| `d:20` | 每颗粒子 20 伤害（默认 10；**负数 = 治疗**）|
| `t:3` | 武器类型编号（读进 `LastHitWeaponType`）|
| `resupply` | 补给一切 |
| `refuel` / `rearm` / `repair` | 只补燃料 / 只补弹药 / 只修血 |
| `a:2` | **挂在碰撞体下**，覆盖该碰撞体的装甲值 |

```csharp
// L432-473 概要
float damage = 10f / ArmorStrength;
foreach (Transform child in other.transform) { /* 按名字前缀解析 d:/t:/resupply/… */ }
if ((damage > 0 && damage < NoDamageBelow) || CancelDamage) return;
WeaponDamageVehicle(damage, other, weaponType);
```

**攻击者归属**（L478-504）：先 `GetComponent<SaccEntity>()`，失败就**沿父级向上找**；
再失败就找任意 `UdonBehaviour` 并读它的 `EntityControl` 变量（用于实例化的导弹）。

**网络限流**（L511-544）：`DAMAGESENDINTERVAL = 0.2f`。伤害累积在 `QueuedDamage`，
每 0.2 秒批量发给 `Others`。本地则立刻走 `SendDamageEvent`。

`SendDamageEvent` 标了 **`[NetworkCallable]`**（VRChat 新 API），用
`NetworkCalling.CallingPlayer` + **玩家标签 `SF_VehicleName`** 反查攻击者载具。

### 4.3 所有权与上下载具

**四个入口，本地/全局成对**：

| 本地（`PilotEnterVehicleLocal`） | 全局（`PilotEnterVehicleGlobal(player)`） |
|---|---|
| 置 `Piloting`/`Using`/`InVehicle`/`Occupied` | `PlayersInside++` |
| 设玩家标签 `SF_LocalPiloting` / `SF_LocalInVehicle` | 设玩家标签 `SF_InVehicle` / `SF_IsPilot` / **`SF_VehicleName`** |
| **`Networking.SetOwner(localPlayer, gameObject)`** + `TakeOwnerShipOfExtensions()` | — |
| 广播 `SFEXT_O_PilotEnter` | 广播 `SFEXT_G_PilotEnter` |

- **玩家标签是跨玩家的数据通道**，`SF_VehicleName` 在伤害归属里被反查使用。
- `TakeOwnerShipOfExtensions()`（L1188）把 `ExtensionUdonBehaviours` / `Dial_Functions_L/R`
  的所有物体所有权一并抢过来。
- `_DisallowOwnerShipTransfer` 可禁止抢所有权。
- `OnPlayerJoined`（L911）：**后加入的玩家**由拥有者补发 `SFEXT_O_OnPlayerJoined`。

### 4.4 拨盘（Function Dial）机制

- 两个数组，**顺序就是顺时针顺序**；第一项在正上方，除非勾了 `Left/RightDialDivideStraightUp`
- 功能数决定每格角度：`LStickFuncDegrees = 360 / numFuncs`
- `LStickNULL[]` / `RStickNULL[]` 标记数组里的空槽
- **只有一个功能时自动选中**（L800-813）：直接给那个 DFUNC 发 `DFUNC_Selected`
- 编辑器菜单 `SaccFlight → Create Stick Displays (Selected)` 自动造拨盘视觉
- `MFD.fbx` 里有 StickDisplay2~12 的刻度盘网格

### 4.5 复活与补给

`EntityRespawn()`（L1275）、`SendRespawn()`、以及一组 `ReSupply/ReFuel/ReArm/RePair`
与它们的 `*_Event` 网络版本。
`SetInvincibleFor(float)`（L1410）用计数器 + 延迟事件实现，**可嵌套调用**：

```csharp
public void SetInvincibleFor(float invincetime) {
    invincible_SetTimes++;
    SendCustomEventDelayedSeconds(nameof(UnsetSetInvincible), invincetime);
    if (invincible_SetTimes != 1) return;
    invincible = true;
}
```

### 4.6 常用工具方法

| 方法 | 用途 |
|---|---|
| `GetExtention(string udonTypeName)` / `GetExtentions(...)` | **按类型名查扩展**（注意拼写是 Extention）|
| `SendEventToExtensions(string)` | 广播事件 |
| `SetNoGsFor(float)` / `SetInvincibleFor(float)` | 临时免疫 G / 无敌 |
| `SetWrecked()` / `SetWreckedFalse()` | 强制进入/退出损毁态 |
| `ExitStation()` | 让本地玩家离开座位 |

---

## 5. 自定义图层

本项目的 `ProjectSettings/TagManager.asset` **已经全部命名好了**（2026-10-08 就已设置）：

| 层 | 名字 | 用途 |
|---|---|---|
| 23 | `Hook` | 拦阻索 |
| 24 | `Catapult` | 弹射器 |
| 25 | `AAMTargets` | 空空导弹锁定 |
| 26 | `AGMTargets` | 空地导弹锁定 |
| 27 | `ReSupply` | 补给区 |
| 28 | `Racing` | 竞速 |
| 31 | `OnBoardVehicleLayer` | 在载具内时切换到的层 |

**所以不需要跑 `SaccFlight → RenameLayers`** —— 那是空操作。
（该菜单只写这 7 个层，29/30 不管；而且写入的名字与本项目现有的逐字一致。）

> 引用的层号是**按编号**存的，所以即使层没命名预制体也能工作 —— 只是编辑器里显示空白。
> 名字本身不影响功能，**起作用的是层号**。

**两个硬性约束**：
- 载具碰撞体必须在 **Walkthrough 层（17）** 才会被 AAM 锁定（`OutsideVehicleLayer`，全载具必须一致）
- **`AAMTarget` 必须是 `SaccAirVehicle` 的第一个子物体**，否则雷达锁定警告音会失败

---

## 6. 作者本人的调参指南（`Instructions.txt` 摘录）

### 飞机

| 症状 | 调什么 |
|---|---|
| 起飞困难 | 质心与俯仰力矩位置、地面效应设置 |
| 控制迟钝 | Pitch/Yaw/Roll 的 **Strength 与 Friction**（互相影响，大飞机要设很大）|
| 不同速度的飞机 | `Rot Multi Max Speed` = 达到最大操纵灵敏度的速度（m/s）|
| 机头偏移 | `Vel Straighten Str Pitch/Yaw` —— 把机头推向速度方向 |
| 转弯掉速不真实 | `Lift` / `Max Lift`。**Max Lift 太高会让飞机原地转圈**；调低会掉更多速（更真实），**建议试 3** |
| 机头持续下沉 | `Vel Lift` / `Vel Lift Max`。**Max 默认 10，理论上 9.81 恰好抵消重力**；`Vel Lift` 决定多快达到上限 —— **见下方专节** |

### ⚠️ `VelLift` 的真正机制（重要，容易误解）

`VelLift` / `VelLiftMax` **不是两个独立参与运算的字段** —— 它们是
`SaccAirVehicle.GroundEffect()` 的**返回值**与**内部上限**。

这个函数有**两个分支，量纲不同**：

| 分支 | 返回的东西 | 强度参数 |
|---|---|---|
| VTOL 分支 | 无单位的**推力倍率** | 不除质量 |
| 飞机分支 | 加速度 **m/s²** | 除质量 |

**默认参数下，空速约 256 m/s 时 `VelLift` 才顶到 `VelLiftMax = 10`（≈ g）。**

> **这条解释了我们项目里一个长期困惑的现象**：
> SF-1 起飞初速 250 m/s **恰好在 256 之下** → 抬机头的辅助力还没长起来 →
> 机头下沉、进入俯冲；而飞到 400+ m/s 时它已饱和 → 飞机自己就能平飞。
> 当时「纯发射器会俯冲、但活飞机却平稳爬升」的矛盾，根源就在这里。

`Vel Lift value` 决定**多快**达到上限；`Vel Lift Max` 决定**最终能抵消多少重力**。

> 另外：地效射线用的层掩码是**硬编码 `2065`**，与可配置的 `GroundDetectorLayers`
> 是**两套独立的东西** —— 改配置不会影响地效检测。

> **不要改 Rigidbody 的 angular drag 或 drag —— 脚本自己管。**

### 直升机 / VTOL
`VTOL Thrust Vec` 保持 1，调 Pitch/Yaw/Roll Strength；`Pitch Down Lift Multi` 强烈影响前进速度；恒定摩擦值是为直升机设计的；`Adverse Yaw` 设 0 可避免加油门时自旋。

### 汽车 / 坦克
见 `06` 组文档；地面载具的参数在 `SGV_Gearbox.GearRatios[]`（理论极速）、
`DriveSpeed`（引擎加速快慢）、每个驱动轮的 `EngineInfluence`（越小扭矩越大）。

### 表面类型（SaccWheel）
`Surface Type_Grips[]` 共 10 项。车轮接触的物体**名字以数字结尾**时读作表面类型：
`0=Tarmac 1=Dirt/Grass 2=Ice`，3~9 自定义。无数字 = Tarmac。
菜单 `SaccFlight → Make All Static Colliders Tarmac...` 可批量重命名。

---

## 7. 设计演进（从 changelog 读出意图）

| 版本 | 关键变化 | 意图 |
|---|---|---|
| 1.5 | **Modularization Update**：拆 `EngineController`、DFUNC 各自独立、"Now using an event system to send events to modular scripts" | **`SFEXT_*` 事件系统的由来** |
| 1.5 | "All vehicles move their pivots to CoM on start, to improve rotation sync" | 解释了为什么质心会被脚本挪 |
| 1.39 | 加地面效应、修 `VelLift` 让它对慢速飞机也生效 | 平滑起飞 |
| 1.6 | 武器改用对象池 | 性能 |
| 1.7 | 飞机可以被打下来而不是直接爆炸 | 血条化 |
| 1.8.0 | 伤害网络改用 `NetworkEventWithParameters`；新增冲击波；新增 CenterOfThrust/Lift/Drag；座位旋转校准 | — |
| 1.8.1 | SyncScript 改用 NetworkEventsWithParameters + 传送功能 | — |

**一个反复出现的模式**：早期版本把很多东西塞进同步变量（Flaps/Gear/Canopy/AB/Hook/Smoke/弹药），
1.38 起**改成不同步** —— "For late joiners things will sync when toggled or the plane respawns"，
目的是**降低每架飞机的网络开销**（"This should allow for more planes"）。

---

## 8. 给二次开发者的要点

1. **自己写的脚本放包外面** —— 升级会删掉整个包文件夹。
2. **加扩展**：写到 `SaccEntity.ExtensionUdonBehaviours`；**加功能拨盘**：写到 `Dial_Functions_L/R`。
   两者都会自动收到全部 `SFEXT_*` 事件，并被赋 `EntityControl`。
3. **跨脚本调用**不是直接引用，是 `SetProgramVariable` / `GetProgramVariable` / `SendCustomEvent`。
4. **接管输入**要走 `JoystickOverride` / `ThrottleOverride` **计数器**，别直接写 `Rigidbody`。
5. **一个控制通道只允许一个主人** —— 两边都写同一个 override 就会每帧互相覆盖。
6. **包内所有 `DFUNC_*` 都假设有个活人坐在驾驶舱里**：
   - `DFUNC_AltHold` 的控制律在 `FixedUpdate`，**GameObject 未激活就不跑**
   - `DFUNC_Cruise` 的 PID 被 `if (Piloting)` 门住，**无人载具永远进不去**，但油门已被它抢走
   - 无人驾驶时必须自己补这些前提（见 `11` 节的坑 #12 / #16）
7. **发伤害**用粒子子物体命名（`d:` / `t:`），不用直接引用。
8. **玩家标签**（`SF_VehicleName` 等）是跨玩家传数据的正规通道。
9. **载具在 Update 里移动**（同步脚本），所以追踪类武器也要在 `Update` 里做，别用 `FixedUpdate`。
10. **图层必须先命名**（`SaccFlight → RenameLayers`），否则 AAM/AGM/拦阻索/弹射器/补给区都不工作。

---

## 9. 文档索引

| 编号 | 内容 |
|---|---|
| `00` | **总览与 SaccEntity 中枢**（本文） |
| `01` | 飞行器物理核心（SaccAirVehicle / SaccSeaVehicle） |
| `02` | DFUNC 武器类 |
| `03` | DFUNC 飞行系统类（含 AltHold / Cruise 自动驾驶） |
| `04` | DFUNC 杂项类 |
| `05` | 飞行器扩展（SAV_Extensions，含网络同步） |
| `06` | 地面载具（SaccGroundVehicle / SaccWheel） |
| `07` | 武器控制器 / 防空炮 / 炮塔 |
| `08` | 地图玩法件 / 编辑器工具 / 其他 |
| **`09`** | **框架全景 · 缺陷汇总 · 二次开发指南（跨子系统合成，建议从这里开始）** |
