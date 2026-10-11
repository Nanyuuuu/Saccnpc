#!/usr/bin/env node
/**
 * repair-unity-mcp.mjs
 *
 * 重新给 DSH 的 dsh-unity-mcp 内置服务端打上「版本无关认证」补丁。
 *
 * 背景：
 *   - Unity 包 com.gamelovers.mcp-unity 从 1.5.0 起强制 HTTP Basic 认证。
 *   - DSH 插件 dsh-unity-mcp 内置的服务端是 1.4.0，完全没有认证实现，
 *     于是遇到 1.5.0+ 的 Unity 包时握手被 401 拒绝，表现为工具调用超时。
 *   - 本补丁让客户端「有令牌就带、没有就裸连」，因此同一份客户端可同时
 *     兼容 v1.4.0（无认证）与 v1.5.0+（强制认证）的 Unity 包。
 *
 * 补丁位于 node_modules 内，插件更新/重装后会被覆盖，届时重跑本脚本即可。
 *
 * 用法：
 *   node repair-unity-mcp.mjs            # 自动发现并打补丁
 *   node repair-unity-mcp.mjs --check     # 只检查当前状态，不修改
 *   node repair-unity-mcp.mjs --dir <build目录>
 */

import { readFileSync, writeFileSync, existsSync, readdirSync, cpSync, mkdirSync } from "node:fs";
import path from "node:path";
import os from "node:os";
import { pathToFileURL } from "node:url";

const MARKER = "resolveOptionalAuthToken";

/* ------------------------------------------------------------------ *
 * 补丁定义：find 必须唯一命中，否则视为上游结构变化并中止
 * ------------------------------------------------------------------ */
const PATCHES = [
  {
    file: "unity/unityConnectionConfig.js",
    id: "配置层常量",
    find: `const SETTINGS_RELATIVE_PATH = path.join('ProjectSettings', 'McpUnitySettings.json');`,
    replace: `const SETTINGS_RELATIVE_PATH = path.join('ProjectSettings', 'McpUnitySettings.json');
const TOKEN_RELATIVE_PATH = path.join('Library', 'McpUnity', 'bridge-token');
const TOKEN_PATTERN = /^[0-9a-fA-F]{64}$/;`,
  },
  {
    file: "unity/unityConnectionConfig.js",
    id: "配置层调用",
    find: `    const settingsSource = settingsFile ? \`McpUnitySettings.json (\${settingsFile.path})\` : 'default settings';
    const port = resolveIntegerSetting({`,
    replace: `    const settingsSource = settingsFile ? \`McpUnitySettings.json (\${settingsFile.path})\` : 'default settings';
    const authentication = await resolveOptionalAuthToken(logger, cwd, modulePath, environment, settingsFile?.path);
    const port = resolveIntegerSetting({`,
  },
  {
    file: "unity/unityConnectionConfig.js",
    id: "配置层返回值与令牌解析实现",
    find: `    logger.info(\`Using request timeout: \${timeoutSeconds.value} seconds (source: \${timeoutSeconds.source})\`);
    return {
        host: host.value,
        port: port.value,
        requestTimeout: timeoutSeconds.value * 1000,
        settingsPath: settingsFile?.path
    };
}`,
    replace: `    logger.info(\`Using request timeout: \${timeoutSeconds.value} seconds (source: \${timeoutSeconds.source})\`);
    logger.info(authentication.token
        ? \`Unity bridge authentication: enabled (source: \${authentication.source})\`
        : 'Unity bridge authentication: disabled (no token found; expected for Unity package <= 1.4.0)');
    return {
        host: host.value,
        port: port.value,
        requestTimeout: timeoutSeconds.value * 1000,
        authToken: authentication.token,
        settingsPath: settingsFile?.path
    };
}
/**
 * Resolves the per-project bridge token used by Unity package >= 1.5.0, without ever failing.
 *
 * Deliberately optional: Unity <= 1.4.0 exposes an unauthenticated bridge, so a missing token is
 * a normal state rather than an error. A caller that finds no token simply connects anonymously,
 * which keeps a single client build compatible with both the old and the new Unity package.
 */
async function resolveOptionalAuthToken(logger, cwd, modulePath, environment, settingsPath) {
    const explicitToken = normalizeString(environment.MCP_UNITY_AUTH_TOKEN);
    if (explicitToken !== undefined) {
        const invalid = describeInvalidToken(explicitToken);
        if (invalid) {
            logger.warn(\`MCP_UNITY_AUTH_TOKEN is unusable (\${invalid}); ignoring it.\`);
        }
        else {
            logger.info('Using MCP authentication token (source: MCP_UNITY_AUTH_TOKEN)');
            return { token: explicitToken, source: 'MCP_UNITY_AUTH_TOKEN' };
        }
    }
    const explicitTokenPath = normalizeString(environment.MCP_UNITY_AUTH_TOKEN_PATH);
    if (explicitTokenPath !== undefined) {
        const resolvedTokenPath = path.resolve(cwd, explicitTokenPath);
        const token = await tryReadAuthenticationToken(resolvedTokenPath, 'MCP_UNITY_AUTH_TOKEN_PATH', logger);
        if (token) {
            return { token, source: resolvedTokenPath };
        }
    }
    const candidates = [];
    if (settingsPath) {
        candidates.push(path.join(path.dirname(path.dirname(settingsPath)), TOKEN_RELATIVE_PATH));
    }
    for (const root of [path.dirname(modulePath), cwd]) {
        const discovered = await findTokenPathFromAncestor(root);
        if (discovered && !candidates.includes(discovered)) {
            candidates.push(discovered);
        }
    }
    for (const candidate of candidates) {
        const token = await tryReadAuthenticationToken(candidate, 'the Unity project', logger);
        if (token) {
            return { token, source: candidate };
        }
    }
    return { token: '', source: 'none' };
}
async function findTokenPathFromAncestor(startDirectory) {
    let directory = path.resolve(startDirectory);
    while (true) {
        const candidatePath = path.join(directory, TOKEN_RELATIVE_PATH);
        if (await pathExists(candidatePath)) {
            return candidatePath;
        }
        const parent = path.dirname(directory);
        if (parent === directory) {
            return undefined;
        }
        directory = parent;
    }
}
async function tryReadAuthenticationToken(tokenPath, source, logger) {
    let rawToken;
    try {
        rawToken = (await fs.readFile(tokenPath, 'utf8')).trim();
    }
    catch {
        // A missing token file is the normal case for Unity packages <= 1.4.0.
        return '';
    }
    const invalid = describeInvalidToken(rawToken);
    if (invalid) {
        logger.warn(\`Ignoring the MCP authentication token from \${source} at \${tokenPath}: \${invalid}.\`);
        return '';
    }
    logger.info(\`Using MCP authentication token file (source: \${source}, path: \${tokenPath})\`);
    return rawToken;
}
function describeInvalidToken(token) {
    return TOKEN_PATTERN.test(token) ? '' : 'it must contain exactly 64 hexadecimal characters';
}`,
  },
  {
    file: "unity/mcpUnity.js",
    id: "传递层字段声明",
    find: `        this.port = config.port;
        this.host = config.host;
        this.requestTimeout = config.requestTimeout;
    }`,
    replace: `        this.port = config.port;
        this.host = config.host;
        this.requestTimeout = config.requestTimeout;
        this.authToken = config.authToken || '';
    }`,
  },
  {
    file: "unity/mcpUnity.js",
    id: "传递层连接配置",
    find: `                clientName: this.clientName,
                // Use defaults for reconnection and heartbeat from UnityConnection`,
    replace: `                clientName: this.clientName,
                authToken: this.authToken,
                // Use defaults for reconnection and heartbeat from UnityConnection`,
  },
  {
    file: "unity/unityConnection.js",
    id: "连接层认证头",
    find: `            // Create connection options with headers for client identification
            const options = {
                headers: {
                    'X-Client-Name': this.config.clientName || ''
                }
            };`,
    replace: `            // Create connection options with headers for client identification
            const headers = {
                'X-Client-Name': this.config.clientName || ''
            };
            // Unity package >= 1.5.0 protects the bridge with HTTP Basic auth. Older bridges
            // ignore an Authorization header entirely, so attaching it whenever a token is known
            // keeps this one client build working against either version.
            if (this.config.authToken) {
                headers['Authorization'] =
                    \`Basic \${Buffer.from(\`mcp-unity:\${this.config.authToken}\`, 'utf8').toString('base64')}\`;
            }
            const options = {
                headers
            };`,
  },
  {
    file: "unity/unityConnection.js",
    id: "连接层 401 诊断",
    find: `            this.ws.onerror = (err) => {
                this.clearConnectionTimeout();
                const errorMessage = err.message || 'Unknown error';
                this.logger.error(\`WebSocket error: \${errorMessage}\`);
                const error = new McpUnityError(ErrorType.CONNECTION, \`Connection failed: \${errorMessage}\`);
                this.emit('error', error);
                // Don't reject here - let onclose handle cleanup and reconnection
            };`,
    replace: `            this.ws.onerror = (err) => {
                this.clearConnectionTimeout();
                const errorMessage = err.message || 'Unknown error';
                this.logger.error(\`WebSocket error: \${errorMessage}\`);
                const error = new McpUnityError(ErrorType.CONNECTION, \`Connection failed: \${errorMessage}\`);
                this.emit('error', error);
                // Don't reject here - let onclose handle cleanup and reconnection
            };
            // A rejected HTTP upgrade (rather than a closed socket) is what an authenticated
            // Unity >= 1.5.0 bridge answers with when this client has no usable token, so name
            // that condition explicitly instead of leaving a bare status code behind.
            this.ws.on('unexpected-response', (_request, response) => {
                const statusCode = response && response.statusCode;
                this.logger.error(statusCode === 401
                    ? 'Unity rejected the MCP bridge handshake (HTTP 401): this project runs Unity package >= 1.5.0, '
                        + 'which requires the per-project bridge token. Provide it to the MCP server via '
                        + 'MCP_UNITY_AUTH_TOKEN, MCP_UNITY_AUTH_TOKEN_PATH or MCP_UNITY_SETTINGS_PATH, or regenerate '
                        + 'the client configuration from Tools > MCP Unity > Server Window in Unity.'
                    : \`Unity refused the MCP bridge handshake (HTTP \${statusCode}).\`);
                if (response && typeof response.destroy === 'function') {
                    response.destroy();
                }
            });`,
  },
];

/* ------------------------------------------------------------------ *
 * 定位所有 DSH profile 下的 vendor build 目录
 * ------------------------------------------------------------------ */
function discoverTargets() {
  const profilesDir = path.join(os.homedir(), ".dsh", "profiles");
  if (!existsSync(profilesDir)) return [];
  const found = [];
  for (const entry of readdirSync(profilesDir, { withFileTypes: true })) {
    if (!entry.isDirectory()) continue;
    const buildDir = path.join(
      profilesDir, entry.name, "node_modules", "dsh-unity-mcp",
      "vendor", "mcp-unity-server", "build"
    );
    if (existsSync(buildDir) && existsSync(path.join(buildDir, "unity", "unityConnectionConfig.js"))) {
      found.push(buildDir);
    }
  }
  return found;
}

function isPatched(buildDir) {
  try {
    const src = readFileSync(path.join(buildDir, "unity", "unityConnectionConfig.js"), "utf8");
    return src.includes(MARKER);
  } catch {
    return false;
  }
}

/** 已打过补丁时，检查关键片段是否齐全（可能被上游部分覆盖） */
function audit(buildDir) {
  const problems = [];
  const read = (f) => readFileSync(path.join(buildDir, f), "utf8");
  const cfg = read("unity/unityConnectionConfig.js");
  const mcp = read("unity/mcpUnity.js");
  const conn = read("unity/unityConnection.js");
  if (!cfg.includes(MARKER)) problems.push("配置层缺少令牌解析函数");
  if (!cfg.includes("authToken: authentication.token")) problems.push("配置层未返回 authToken");
  if (!mcp.includes("this.authToken = config.authToken")) problems.push("传递层未记录 authToken");
  if (!mcp.includes("authToken: this.authToken")) problems.push("传递层未下发 authToken");
  if (!conn.includes("headers['Authorization']")) problems.push("连接层未附加认证头");
  if (!conn.includes("unexpected-response")) problems.push("连接层缺少 401 诊断");
  return problems;
}

function apply(buildDir) {
  const backupDir = buildDir + ".orig-backup";
  if (!existsSync(backupDir)) {
    cpSync(buildDir, backupDir, { recursive: true });
    console.log(`  已创建原始备份: ${backupDir}`);
  }

  let applied = 0;
  for (const patch of PATCHES) {
    const filePath = path.join(buildDir, patch.file);
    const source = readFileSync(filePath, "utf8");
    if (source.includes(patch.replace)) {
      console.log(`  [跳过] ${patch.id}（已存在）`);
      continue;
    }
    const hits = source.split(patch.find).length - 1;
    if (hits !== 1) {
      throw new Error(
        `补丁「${patch.id}」锚点命中 ${hits} 次（应为 1 次），上游结构可能已变化：\n` +
        `  文件: ${patch.file}\n  请检查 dsh-unity-mcp 是否升级了内置服务端版本。`
      );
    }
    writeFileSync(filePath, source.replace(patch.find, patch.replace), "utf8");
    console.log(`  [应用] ${patch.id}`);
    applied++;
  }
  return applied;
}

async function verify(buildDir) {
  const cfgUrl = pathToFileURL(path.join(buildDir, "unity", "unityConnectionConfig.js")).href;
  const mod = await import(cfgUrl);
  const logger = { info() {}, warn() {}, error() {}, debug() {} };
  const cfg = await mod.resolveUnityConnectionConfig(logger, {
    modulePath: path.join(buildDir, "unity", "mcpUnity.js"),
  });
  return cfg;
}

/* ------------------------------------------------------------------ *
 * 主流程
 * ------------------------------------------------------------------ */
const argv = process.argv.slice(2);
const checkOnly = argv.includes("--check");
const dirIndex = argv.indexOf("--dir");
const explicitDir = dirIndex >= 0 ? argv[dirIndex + 1] : null;

const targets = explicitDir ? [path.resolve(explicitDir)] : discoverTargets();

console.log("DSH Unity MCP 补丁工具");
console.log("=".repeat(58));

if (targets.length === 0) {
  console.error("未找到 dsh-unity-mcp 的 vendor 目录。");
  console.error("请确认已安装该插件，或用 --dir 指定 build 目录。");
  process.exit(1);
}

let exitCode = 0;
for (const buildDir of targets) {
  console.log(`\n目标: ${buildDir}`);
  console.log(`版本: ${(() => {
    try {
      const index = readFileSync(path.join(buildDir, "index.js"), "utf8");
      const match = index.match(/version:\s*"([^"]+)"/);
      return match ? match[1] : "(未标注)";
    } catch { return "(未标注)"; }
  })()}`);

  const patched = isPatched(buildDir);
  if (checkOnly) {
    const problems = patched ? audit(buildDir) : ["未打补丁"];
    if (problems.length === 0) {
      console.log("  状态: 已打补丁且完整 ✅");
    } else {
      console.log(`  状态: 需要修复 ❌ -> ${problems.join("; ")}`);
      exitCode = 1;
    }
    continue;
  }

  if (patched && audit(buildDir).length === 0) {
    console.log("  状态: 已打补丁且完整，无需操作 ✅");
    continue;
  }

  try {
    console.log("  正在打补丁...");
    const applied = apply(buildDir);
    const problems = audit(buildDir);
    if (problems.length) {
      console.error(`  补丁后自检失败: ${problems.join("; ")}`);
      exitCode = 1;
      continue;
    }
    const cfg = await verify(buildDir);
    console.log(`  自检通过 ✅ (host=${cfg.host}, port=${cfg.port}, ` +
      `authToken=${cfg.authToken ? "已加载" : "空/匿名"})`);
    if (applied === 0) {
      console.log("  （无新增改动）");
    }
  } catch (err) {
    console.error(`  失败: ${err.message}`);
    exitCode = 1;
  }
}

console.log("\n" + "=".repeat(58));
if (exitCode === 0) {
  console.log("完成。补丁生效需重启 DSH 会话（或让 MCP 服务端重连）。");
} else {
  console.log("存在需要处理的问题，见上方输出。");
  console.log(`如需回滚，可用 .orig-backup 目录覆盖回去。`);
}
process.exit(exitCode);
