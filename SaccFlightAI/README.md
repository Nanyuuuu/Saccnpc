# SaccFlightAI

给 **SaccFlightAndVehicles 1.8.1**（VRChat 载具框架）用的自动驾驶扩展。

**当前版本：`0.4.0`**（2026-12-02）

本版全面重构 `DFUNC_WaypointNav`：引入全三维 L1 向量制导、倾侧转弯（BTT）法向过载/角速率串级控制、通用固定翼气动自适应、Fly-By 提前切弯与 Fly-Over 死区重进近、循环航线（`LoopRoute`）、陡降空气阻力控速，以及玩家座舱 AP / 无人 NPC 弹射自主巡航双模式。详细用法见 [WAYPOINT_NAV.md](WAYPOINT_NAV.md)。下面保留原高度保持模块的历史说明。

> 本目录是 Unity 项目里 `Assets/SaccFlightAI/` 的**镜像**。
> 改完这里的文件，把它整个复制回项目的 `Assets/` 下即可。

> **📦 目录迁移说明**
> `AI_AltitudeHold.cs` 原先放在仓库根目录（版本 `0.0.9`）。
> 从 `0.1.0` 起本插件**全部文件收进 `SaccFlightAI/`**，与 Unity 项目里的目录结构一一对应；
> 根目录下的同名文件已移除。

### `0.0.9 → 0.1.0` 的变化

| | 0.0.9 | 0.1.0 |
|---|---|---|
| 高度保持 | ✅ | ✅ |
| 俯仰符号修正 | ✅ | ✅ |
| **目标速度保持** | ❌ | ✅ **新增** |
| 文件数 | 1（仅根目录一个 .cs） | 30（完整插件） |

新增的是**目标速度保持**：填 `TargetSpeed`，油门通道整个交给 Sacc 自带的 `DFUNC_Cruise`。
实飞验证：249→300 与 249→200 双向收敛，超调 1 m/s。

---

## 它做什么

给一架 SaccFlight 飞行器**填两个数**，它就会自己起飞并稳定飞行：

```csharp
public float TargetAltitude = 400f;   // 目标高度（米）
public float TargetSpeed    = 300f;   // 目标速度（米/秒）
```

- **高度保持** —— 外环把「高度误差」变成「期望爬升率」，内环 PD 把「爬升率误差」变成俯仰输入
- **速度保持** —— 油门通道**整个交给 Sacc 自带的 `DFUNC_Cruise`**（一个现成的 PID），本插件不自己写速度环
- **起飞** —— 解冻 Rigidbody、角速度归零、沿机头给初速、**给一段无敌时间**
- **包线保护** —— 迎角/过载限制（只在抬头方向限权）+ 低速时收放俯仰权限

---

## 安装

1. 把 `SaccFlightAI/` 整个复制到你的 Unity 项目的 `Assets/` 下
2. 等 Unity 编译完（0 error）
3. 选中载具的 `SaccEntity`（或其任意子物体）
4. 菜单 **`SaccFlightAI → Setup Altitude Hold On Selected Vehicle`**
5. 在 Inspector 里填 `TargetAltitude` 和 `TargetSpeed`
6. 进 Play

> ⚠️ **不要放进 `SaccFlightAndVehicles/` 文件夹里。**
> 作者要求升级时整个删掉包文件夹再放新的 —— 放里面会被一起删掉。
> 这也正是本插件独立成目录的原因。

---

## 文件清单

| 文件 | 作用 |
|---|---|
| `AI_AltitudeHold.cs` | **主交付物**。高度保持 + 速度保持驾驶仪 |
| `Editor/AI_PilotSetup.cs` | **配套编辑器工具**（菜单项）。没有它无法接线 —— MCP / 运行时都改不了组件引用和数组 |
| `Udon/AI_AltitudeHold.asset` | UdonSharp 程序资产。手写的 `.cs` 不会自动生成它，**缺了 UdonSharp 挂不上**。装配菜单会在缺失时自动创建 |
| `AI_Pilot.cs` | 早期「全姿态控制器」原型，飞了 9 轮不收敛。**已停用，保留作参考** |
| `AI_AutoCruise.cs` | 中间产物「纯发射器」。**已从场景移除，文件保留** |
| `Editor/AI_DiagProbe.cs` | 只读诊断探针（逐帧记录物理量）。由另一个会话创建，**保留** —— 它曾证伪一个错误结论 |
| `Udon/AI_Pilot.asset` / `Udon/AI_AutoCruise.asset` | 上面两个的 Udon 程序资产 |
| `Materials/Dbg_*.mat` | `AI_Pilot` 调试可视化构件的材质 |

---

## 依赖

- **SaccFlightAndVehicles 1.8.1** —— 提供 `SaccEntity` 与 **`DFUNC_Cruise`**
- 载具上**必须有 `DFUNC_Cruise`**（SF-1 等自带）。没有的话速度保持会退回固定油门 `CruiseThrottle`，`TargetSpeed` 不生效

---

## 已验证（实飞，SF-1 / 编辑器 Play）

| 项 | 结果 |
|---|---|
| 高度 | 目标 500 时误差 **-89 → -4 单调收敛**，无超调；两轮里 `dAlt` 均稳在 **0~2 m** |
| 速度（加速） | 249 → 300，油门 100 → 81，稳态 `spd=300/300` 持续 70 秒以上 |
| 速度（减速） | 249 → 200，油门 0 → 55，穿过两个饱和边界未发散，超调仅 **1 m/s** |
| 存活 | 两轮全程 `hp=54` / `wreck=0` |

**未验证**：VRChat 实际构建后的行为。目前所有结论都只在编辑器 Play 模式下取得。

---

## 给二次开发者的三条铁律

1. **一个控制通道只允许一个主人。** `JoystickOverridden` / `ThrottleOverridden` 是**共享的 int 引用计数**，加减不配对会让手动控制永久失效。本插件里用 `_useCruise` 标志确保油门只由一方写。
2. **包内所有 `DFUNC_*` 都假设有个活人坐在驾驶舱里。** 无人载具要自己补前提，例如 `DFUNC_Cruise` 的 PID 被 `if (Piloting)` 门住 —— 必须替它补发一次 `SFEXT_O_PilotEnter`。
3. **事件名写错是静默失效。** 怀疑 handler 没跑就全包 grep 事件名，比对广播方与接收方。

---

## 相关文档

对本框架的完整通读整理在仓库的 **`docs/sacc/`**（10 篇）：

- `09-框架全景与改造指南.md` —— **建议从这里开始**，含开火全链路、缺陷汇总、"想做什么 → 改哪里"
- `00-总览与SaccEntity.md` —— 事件系统 / 伤害 / 所有权
- `03-DFUNC-飞行系统.md` —— AltHold 与 Cruise 的详细解剖
