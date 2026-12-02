# WaypointNav v0.4.0 使用说明

本版针对 SaccFlightAndVehicles 1.8.1 / Unity 2022.3.22f1。只更新自动导航插件，不修改 Sacc 原版脚本。本版将制导与内环全面升级为**全三维 L1 向量制导 + 倾侧转弯（BTT）过载/角速率串级控制**，彻底解决急转、大俯仰攀爬/俯冲、高空越顶/Split-S、短航段连续切弯、近距死区绕圈等复杂三维机动问题。

## 更新安装

1. 备份地图，在已有 Sacc 和 VRChat Worlds SDK / UdonSharp 的工程中，将 `SaccFlightAI` 放到 `Assets/SaccFlightAI`，替换同名插件文件，或导入 `SaccFlightAI-AP-v0.4.0.unitypackage`。
2. 等待 Unity / UdonSharp 编译完成。
3. 新建或修复载具配置：
   - 玩家座舱 AP：选中载具 `SaccEntity`，执行 `SaccFlightAI → Setup Waypoint Nav On Selected Vehicle`。
   - 无人 NPC 自主巡航载具：选中载具 `SaccEntity`，执行 `SaccFlightAI → Setup Unmanned NPC Waypoint Nav`。
   - 修复当前场景重复注册与参数同步：执行 `SaccFlightAI → Repair & Sync Current Scene WaypointNav`。
4. 已有旧名字航线：选中带导航的载具，执行 `SaccFlightAI → Migrate Selected Nav To Per-Waypoint Settings` 完成迁移。

## 核心架构与新增能力（v0.4.0）

- **通用固定翼气动自适应（`AutoAdaptVehicleGains`）**：启动时自动读取 `SaccAirVehicle` 的 `PitchStrength`、`RollStrength`、`YawStrength`、`ThrottleStrength`、`PitchMoment`、`MaxAngleOfAttackPitch`、`MaxGs` 与 `SeaLevel` 对内环基准增益进行归一化，并用 `PitchResponseScale` / `RollResponseScale` / `YawResponseScale` 微调，适配多种 Sacc 固定翼飞机。
- **全三维向量制导与飞行风格（`FlightStyle`）**：
  - `0 = AgileFighter3D`（默认）：不硬性限制坡度，高空（高于 `MinSafeAltitude` 及下视防撞地高度）支持倒扣滚转、Split-S 下压改出与越顶转弯；靠近地面时自动施加防撞地保护抬升过载。
  - `1 = SmoothTransport`：约束最大正飞坡度不超过 `MaxBank` 并保持最小正向过载 `MinTransportG`，适合运输机/客机平稳正飞。
- **滚转阻尼符号修正与内环串联**：修正 `v0.3.0` 滚转速率反馈正负号（匹配 Sacc `z` 正左滚 / 负右滚约定），改为「三维加速向量 → 期望升力与坡度 → 法向过载 + 角速率前馈/阻尼」串级控制，消除俯仰/滚转互锁。
- **三维捕获体与 Fly-By / Fly-Over**：
  - 默认水平捕获半径 `ArriveRadius = 150f`、垂直高度容差 `ArriveAltTolerance = 50f`，随航段俯仰陡度自动向等半径三维球过渡；单点可用 `CustomArriveRadius` / `CustomAltTolerance` 覆盖。
  - `FlyOver = false` 时折角处自动计算转向提前量（`Fly-By` 提前切弯）；`FlyOver = true` 时强制穿过捕获区，若错过进入转弯死区则触发 `Anti-Orbit` 自动拉远重进近（最多 `MaxReattackAttempts` 次，0 = 无限）。
- **能量管理与俯冲减速**：油门采用比例积分 + 重力前馈（`g * sin(gamma)`）；未勾选 `SpecifyAoA` 时自动限制高攻角与低速抬头；陡降且油门归零后空速仍超出 `OverspeedAirbrakeBand` 时，通过 `ExtraDrag` 施加不超过 `BrakeControl.AirbrakeStrength` 的可归还空气阻力，退出时严格归还。
- **双模式运行与循环航线（`UnmannedNPCMode` + `LoopRoute`）**：
  - `UnmannedNPCMode = false`：玩家座舱 AP，支持圆盘与快捷键（默认 `KeypadPlus`），玩家抓杆/抓油门、离座、失去所有权、爆炸、重置或停用时立即退出并释放租约。
  - `UnmannedNPCMode = true`：无需玩家上座，自动弹射升空（赋予无敌保护 `LaunchInvincibleTime`、前向初速 `LaunchSpeed`、锁定玩家操纵/油门/引擎开关、收起 `GearControl` 起落架、解除地面刹车），忽略玩家进出与抓取，被击毁重生（`SFEXT_G_ReAppear` / `SFEXT_G_RespawnButton`）后自动再次弹射巡航。
  - `LoopRoute = true`：飞完最后一个航点后无缝切回首个有效航点持续循环。

## 每个航路点配置（`WaypointSettings`）

| 设置 | 含义 |
| --- | --- |
| `Speed` | 目标空速（m/s），相对空气速度控油门 |
| `SpecifyMaxG` / `MaxG` | 可选指定本段最大机动过载（至少 1G）；未勾选时使用全局 `DefaultMaxG` |
| `SpecifyAoA` / `AoA` | 可选覆盖俯仰跟踪有符号几何攻角（度，替代高度控制） |
| `FlyOver` | 勾选：严格过门并启用死区重进近；关闭：折角自动 Fly-By 提前切弯 |
| `CustomArriveRadius` / `CustomAltTolerance` | 大于 0 时覆盖全局捕获半径与高度容差 |
| `FunctionTargets` / `FunctionStates` | 到本航点段时自动开关其他扩展功能（禁止填写操纵或油门控制器） |

## 常用编辑器菜单（`SaccFlightAI/`）

- `Setup Waypoint Nav On Selected Vehicle`：为选中玩家载具安装/接线 `DFUNC_WaypointNav`
- `Setup Unmanned NPC Waypoint Nav`：为选中载具一键配置为无人 NPC 自主巡航模式
- `Repair & Sync Current Scene WaypointNav`：去重扩展列表、同步默认参数、清理遗留调试块
- `Create Complex 3D Test Route`：在当前场景生成 6 点复杂三维测试航线（`WP1..WP6`）
- `Validate Waypoint Geometry And Migration`：运行离线几何与迁移校验（输出 `waypoint-editor-checks.txt`）
- `Run Full v0.4.0 Complex 3D Flight Suite`：运行编译后 Udon + Sacc 实飞闭环验证套件（输出 `waypoint-flight-checks.txt`）
- `Export v0.4.0 Release Package`：导出不含 `Tests/` 的 `.unitypackage`
- `Run All (Repair Scene + 3D Flight Tests + Export v0.4.0)`：一键执行修复、实飞测试、恢复玩家座舱循环预设场景并导出发布包

## 验证边界

交付包中的验证报告记录最终实测状态，包括 `waypoint-editor-checks.txt`、`waypoint-flight-checks.txt` 与 `runtime-compile-export.txt`。未上传 VRChat 在线实机多人试飞；极端不可飞的 `AoA` / `MaxG` / 短航段组合仍需按目标飞机气动极限合理设置。
