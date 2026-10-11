# DSH ↔ Unity MCP 接入维护说明

本目录存放让 **DSH 稳定接入 Unity 编辑器**所需的补丁与运维脚本。

---

## 一、这解决的是什么问题

DSH 通过 `dsh-unity-mcp` 插件连接 Unity 编辑器内的 MCP 网桥（WebSocket `localhost:8090`）。
网桥由 Unity 包 `com.gamelovers.mcp-unity` 提供。**两侧版本一旦错配就连不上**：

| 版本 | 认证行为 |
|---|---|
| Unity 包 ≤ 1.4.0 | 无认证，裸连可用 |
| Unity 包 ≥ 1.5.0 | **强制 HTTP Basic 认证**，令牌在 `<工程>/Library/McpUnity/bridge-token` |
| DSH 插件内置服务端 | 固定 **1.4.0**，**完全没有认证实现** |

于是「插件内置的 1.4.0 客户端」遇到「按官方 README 装出来的 1.5.0 网桥」时：

```
客户端发起握手 → 服务端回 HTTP 401 → 客户端挂起重试 → 表现为工具调用超时（-32001）
```

**这个坑极难排查**：报错是「超时」而不是「认证失败」，且官方 README 让你直接装 git URL（永远拿到最新版）。

---

## 二、补丁做了什么

把内置服务端改造成 **「版本无关」客户端**：

1. **配置层** `unity/unityConnectionConfig.js`
   新增**可选**令牌解析（`resolveOptionalAuthToken`），依次尝试：
   - 环境变量 `MCP_UNITY_AUTH_TOKEN`
   - 环境变量 `MCP_UNITY_AUTH_TOKEN_PATH`
   - 环境变量 `MCP_UNITY_SETTINGS_PATH` 指向的工程 → 推导出 `Library/McpUnity/bridge-token`
   - 从模块路径与 cwd 逐级向上自动发现工程
   - **都找不到时不报错**，返回空令牌（这正是 ≤ 1.4.0 工程的正常状态）

2. **传递层** `unity/mcpUnity.js`
   把 `authToken` 从配置层传到连接层。

3. **连接层** `unity/unityConnection.js`
   - 有令牌 → 附加 `Authorization: Basic base64("mcp-unity:<token>")`
   - 收到 401 → 打印**可操作**的诊断（直接告诉你该设哪个环境变量）

**关键点**：已验证 Unity 1.4.0 的网桥会**忽略** `Authorization` 头，所以同一份客户端
同时兼容 1.4.0（匿名）与 1.5.0+（带凭据）。**版本耦合被彻底消除。**

---

## 三、日常维护

> ⚠️ 补丁位于 `node_modules` 内。**`dsh-unity-mcp` 插件一经更新/重装，`vendor/` 会被覆盖，补丁随之丢失。**

插件更新后，做一件事即可：

```powershell
node D:\DSH\unity\repair-unity-mcp.mjs
```

或双击 `repair-unity-mcp.cmd`。

先用 `--check` 只检查不改动。脚本特性：

- 自动发现所有 DSH profile 下的 vendor 目录
- **幂等**：已打过就跳过，可反复运行
- 打补丁前自动创建 `.orig-backup` 原始备份
- 锚点命中数 ≠ 1 时**安全中止**并提示上游结构可能已变（不会写坏文件）
- 打完自检 + 实际解析一次配置，确认可用

补丁生效需要 MCP 服务端进程重载一次。若刚更新过插件，重启 DSH 会话即可。

---

## 四、改用 Unity 包 1.5.0+ 时（可选）

补丁让客户端**有能力**认证，但还得让它**知道令牌在哪**。在
`%USERPROFILE%\.dsh\profiles\<profile>\cordis.patch.yml` 追加：

```yaml
- id: unity-mcp
  name: dsh-unity-mcp
  config:
    env:
      MCP_UNITY_AUTH_TOKEN_PATH: D:\your\unity\project\Library\McpUnity\bridge-token
```

> 注意：patch 条目会**整体替换**该行的 `config`，需要把其他键一并写全。
> 也可改用 `MCP_UNITY_SETTINGS_PATH` 指向工程的 `ProjectSettings/McpUnitySettings.json`。
> 路径按 cwd 解析，**建议写绝对路径**。

**当前工程不需要这一步**：它用的是内嵌 v1.4.0，零配置即可用。

---

## 五、当前这台机器的实际状态

| 项 | 值 |
|---|---|
| Unity | 2022.3.22f1 |
| 工程 | `D:\unity\project\map2`（VRChat / UdonSharp） |
| Unity 侧网桥 | 内嵌包 `Packages/com.gamelovers.mcp-unity` = **v1.4.0**（原始 manifest 未改动，SHA256 `97DF8478…`） |
| DSH 侧 | 插件 `dsh-unity-mcp` v1.0.0，内置服务端 v1.4.0 **+ 本补丁** |
| 备份 | `…\vendor\mcp-unity-server\build.orig-backup`（86 个文件） |
| 网络 | `github.com` 直连不通；走 `gh-proxy.com` 等镜像 |

---

## 六、回滚

| 想回滚什么 | 怎么做 |
|---|---|
| 本补丁 | 用 `build.orig-backup` 覆盖 `build` 目录 |
| Unity 侧网桥 | 删除 `D:\unity\project\map2\Packages\com.gamelovers.mcp-unity` |
| manifest.json | 从未被改动（哈希与原始一致），如需恢复用 `D:\unity\project\manifest.json.bak-*` |

---

## 七、故障速查

| 现象 | 原因 | 处理 |
|---|---|---|
| 工具调用超时 `-32001` | 网桥没起来 / 端口不通 / 认证被拒 | 依次排查下面三项 |
| Unity 里没监听 8090 | 网桥包没装或没编译 | 看 `Window → MCP Unity` 窗口状态 |
| 日志出现 `HTTP 401` | Unity 包 ≥ 1.5.0 但客户端没拿到令牌 | 按第四节配置环境变量 |
| `repair` 报锚点命中异常 | 插件升级了内置服务端版本 | 需重新适配补丁锚点 |

**排查小抄**——注意 Unity 绑的是 **IPv6 `::1`**，只探 `127.0.0.1` 会得到假阴性：

```powershell
Get-NetTCPConnection -LocalPort 8090 -State Listen      # 看 ::1 是否在监听
Test-NetConnection localhost -Port 8090                 # 别只用 127.0.0.1
```
