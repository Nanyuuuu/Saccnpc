#!/usr/bin/env node
/**
 * verify-unity-mcp.mjs
 *
 * 端到端体检：拉起 DSH 的 Unity MCP 服务端，真实调用 Unity 工具并校验返回值。
 * 用于确认「Unity 编辑器 ↔ 网桥 ↔ DSH 服务端」整条链路是否健康。
 *
 * 用法：
 *   node verify-unity-mcp.mjs             # 自动发现服务端
 *   node verify-unity-mcp.mjs --dir <build目录>
 *
 * 前置条件：Unity 编辑器已打开并加载工程，网桥在 8090 监听。
 * 退出码 0 = 链路健康。
 */

import { spawn } from "node:child_process";
import { existsSync, readdirSync } from "node:fs";
import path from "node:path";
import os from "node:os";

/* ---------- 定位服务端 ---------- */
function discoverEntry() {
  const argv = process.argv.slice(2);
  const dirIndex = argv.indexOf("--dir");
  if (dirIndex >= 0 && argv[dirIndex + 1]) {
    return path.join(path.resolve(argv[dirIndex + 1]), "index.js");
  }
  const profilesDir = path.join(os.homedir(), ".dsh", "profiles");
  if (!existsSync(profilesDir)) return null;
  for (const entry of readdirSync(profilesDir, { withFileTypes: true })) {
    if (!entry.isDirectory()) continue;
    const candidate = path.join(
      profilesDir, entry.name, "node_modules", "dsh-unity-mcp",
      "vendor", "mcp-unity-server", "build", "index.js"
    );
    if (existsSync(candidate)) return candidate;
  }
  return null;
}

const ENTRY = discoverEntry();
if (!ENTRY) {
  console.error("未找到 dsh-unity-mcp 服务端。请确认插件已安装，或用 --dir 指定 build 目录。");
  process.exit(1);
}

console.log("Unity MCP 链路体检");
console.log("=".repeat(58));
console.log(`服务端: ${ENTRY}\n`);

/* ---------- 拉起服务端并做 MCP 握手 ---------- */
const child = spawn(process.execPath, [ENTRY], { stdio: ["pipe", "pipe", "pipe"] });
let buffer = "";
const pending = new Map();
const serverLog = [];
let nextId = 1;

child.stdout.on("data", (chunk) => {
  buffer += chunk.toString();
  let idx;
  while ((idx = buffer.indexOf("\n")) >= 0) {
    const line = buffer.slice(0, idx).trim();
    buffer = buffer.slice(idx + 1);
    if (!line) continue;
    let msg;
    try { msg = JSON.parse(line); } catch { continue; }
    const settle = pending.get(msg.id);
    if (settle) { pending.delete(msg.id); settle(msg); }
  }
});
child.stderr.on("data", (d) => serverLog.push(d.toString()));
child.on("error", (e) => { console.error(`无法启动服务端: ${e.message}`); process.exit(1); });

const send = (method, params = {}) =>
  new Promise((settle) => {
    const id = nextId++;
    pending.set(id, settle);
    child.stdin.write(JSON.stringify({ jsonrpc: "2.0", id, method, params }) + "\n");
  });
const timeout = (ms) => new Promise((_, rej) => setTimeout(() => rej(new Error(`超时 ${ms}ms`)), ms));

const readText = (result) =>
  (result?.content ?? []).map((c) => c.text).filter(Boolean).join("\n").trim();

let failures = 0;
const check = (name, ok, detail) => {
  console.log(`  [${ok ? "PASS" : "FAIL"}] ${name}${detail ? "  " + detail : ""}`);
  if (!ok) failures++;
};

try {
  const init = await Promise.race([
    send("initialize", {
      protocolVersion: "2024-11-05",
      capabilities: {},
      clientInfo: { name: "verify-unity-mcp", version: "1.0.0" },
    }),
    timeout(20000),
  ]);
  if (!init.result) throw new Error("initialize 失败: " + JSON.stringify(init.error));
  await send("notifications/initialized");

  // 服务端在模块加载时异步连接 Unity，给握留出时间
  await new Promise((r) => setTimeout(r, 3000));

  const listed = await Promise.race([send("tools/list"), timeout(15000)]);
  const names = (listed.result?.tools ?? []).map((t) => t.name);
  check("MCP 握手 + 工具注册", names.length > 0, `${names.length} 个工具`);

  const scene = await Promise.race([
    send("tools/call", { name: "get_scene_info", arguments: {} }),
    timeout(30000),
  ]);
  const sceneText = readText(scene.result);
  check("读取场景信息", Boolean(sceneText) && !/Not started/i.test(sceneText),
    sceneText ? sceneText.split("\n")[0].trim() : "无返回");

  const play = await Promise.race([
    send("tools/call", { name: "get_play_mode_status", arguments: {} }),
    timeout(30000),
  ]);
  const playText = readText(play.result);
  check("读取播放模式状态", Boolean(playText) && !/Not started/i.test(playText),
    playText || "无返回");

  if (sceneText) {
    console.log("\n  场景详情:");
    for (const line of sceneText.split("\n")) console.log("    " + line.trim());
  }
} catch (err) {
  check("整体流程", false, err.message);
} finally {
  child.kill();
}

const suspects = serverLog.join("").split("\n").filter((l) => /401|auth|ECONNREFUSED|timeout|error/i.test(l));
if (suspects.length) {
  console.log("\n--- 服务端相关日志 ---");
  for (const line of suspects.slice(0, 8)) console.log("  " + line.trim());
}

console.log("\n" + "=".repeat(58));
if (failures === 0) {
  console.log("链路健康 ✅");
} else {
  console.log(`存在 ${failures} 项异常 ❌`);
  console.log("排查提示：");
  console.log("  - 确认 Unity 编辑器已打开且工程已加载");
  console.log("  - 确认网桥在监听（注意可能是 IPv6 ::1）:");
  console.log("      Get-NetTCPConnection -LocalPort 8090 -State Listen");
  console.log("  - 若日志出现 HTTP 401，见 README-unity-mcp.md 第四节");
}
process.exit(failures === 0 ? 0 : 1);
