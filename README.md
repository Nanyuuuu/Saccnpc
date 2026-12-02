# SaccFlightAI v0.4.0 发布包使用说明

本发布包面向 **SaccFlightAndVehicles 1.8.1**（Unity 2022.3.22f1 / VRChat Worlds SDK + UdonSharp），不修改任何 Sacc 原版脚本，全部插件代码与资源位于 `SaccFlightAI/`。

## 目录内容

- `SaccFlightAI/`：完整插件源码、Editor 工具、材质与已编译 Udon 资产（已剔除 `Tests/`）
- `SaccFlightAI-AP-v0.4.0.unitypackage`：可直接导入 Unity 工程的插件包
- `validation/`：本版真实编译与 ClientSim + Sacc 物理闭环验证报告
  - `waypoint-editor-checks.txt`（24 项几何/坡度/迁移检查 `PASS`）
  - `waypoint-flight-checks.txt`（全三维 Udon + Sacc 实飞闭环验证，`Errors=0`）
  - `runtime-compile-export.txt`（运行时 Udon 编译与打包检查 `PASS`）
- `RELEASE.json`：版本元数据与验证摘要

## 安装方法

任选一种：
1. 在 Unity 中执行 `Assets → Import Package → Custom Package...`，导入 `SaccFlightAI-AP-v0.4.0.unitypackage`。
2. 或直接将本目录下的 `SaccFlightAI/` 整个覆盖复制到目标工程的 `Assets/SaccFlightAI/`，等待 Unity / UdonSharp 编译完成。

## 两种使用模式

### 1. 玩家座舱自动巡航（默认，`UnmannedNPCMode = false`）
- 选中载具 `SaccEntity`，执行菜单：`SaccFlightAI → Setup Waypoint Nav On Selected Vehicle`。
- 为场景航路点物体挂载 `WaypointSettings`（菜单：`SaccFlightAI → Add Waypoint Settings To Selected Object`）并拖入 `DFUNC_WaypointNav` 的 `InitialWaypoint` / `Waypoints`。
- 若需要飞完后循环，勾选 `LoopRoute`。
- 飞行中可通过圆盘（或快捷键 `KeypadPlus`）开关；玩家抓杆、抓油门、离座或失去所有权时立即退出并释放控制权。

### 2. 无人 NPC 自动弹射巡航（`UnmannedNPCMode = true`）
- 选中载具 `SaccEntity`，执行菜单：`SaccFlightAI → Setup Unmanned NPC Waypoint Nav`（自动设为无人模式并默认开启 `LoopRoute`）。
- 场景启动并延迟 `AutoStartDelay` 秒后，自动解锁物理与唤醒载具、授予 `LaunchInvincibleTime` 秒无敌、以 `LaunchSpeed` 前向弹射升空、锁定玩家操纵并收起起落架。
- 忽略玩家抓杆与进出，被击毁重生（`SFEXT_G_ReAppear` / `SFEXT_G_RespawnButton`）后自动再次升空巡航。

## 验证与已知边界

- 所有离线几何/迁移校验（`24/24 PASS`）、175 姿态矩阵与 Udon + Sacc 物理闭环实飞测试（`Errors=0`）均已在本机 Unity 2022.3.22f1 + ClientSim 中实测通过，详见 `validation/` 与 `SaccFlightAI/WAYPOINT_NAV.md`。
- 本版未上传至 VRChat 在线房间进行真人多人同步实测；请根据目标载具气动性能设置合理的 `Speed`、`MaxG` 与 `AoA`。
