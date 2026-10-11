#!/usr/bin/env bash
# 诊断：gh 装没装上 / 认证状态 / clipboard 为什么不通
GH="/c/Program Files/GitHub CLI/gh.exe"

echo "=== 1. gh 安装状态 ==="
if [ -x "$GH" ]; then
  echo "  已安装: $GH"
  "$GH" --version 2>&1 | head -2
  echo "  PATH 上能找到吗: $(command -v gh 2>/dev/null || echo '否（当前 shell 的 PATH 是旧快照，正常）')"
else
  echo "  ❌ 未安装到 $GH"
fi

echo
echo "=== 2. 认证状态 ==="
if [ -x "$GH" ]; then
  "$GH" auth status 2>&1 | head -8
  echo "  (退出码 $?)"
fi

echo
echo "=== 3. 剪贴板工具通不通 ==="
for c in clip.exe powershell.exe; do
  printf '  %-18s %s\n' "$c" "$(command -v "$c" 2>/dev/null || echo '<PATH 上没有>')"
done
echo "  /c/Windows/System32/clip.exe 存在: $( [ -x /c/Windows/System32/clip.exe ] && echo 是 || echo 否 )"

echo
echo "=== 4. 实测 clip.exe 能不能写进剪贴板 ==="
if printf 'WIZARD-CLIPBOARD-TEST' | /c/Windows/System32/clip.exe 2>/dev/null; then
  echo "  clip.exe 写入返回成功"
else
  echo "  clip.exe 写入失败（码 $?）"
fi
echo "  回读验证（用 powershell 取剪贴板）:"
if command -v powershell.exe >/dev/null 2>&1; then
  powershell.exe -NoProfile -Command "Get-Clipboard" 2>/dev/null | tr -d '\r' | head -3 | sed 's/^/    /'
else
  echo "    powershell.exe 不可用，跳过"
fi

echo
echo "=== 5. gh 自己报的剪贴板后端 ==="
if [ -x "$GH" ]; then
  # gh 在 Windows 上靠 clip.exe；确认它找得到
  "$GH" help environment 2>&1 | grep -i -E 'clipboard|clip' | head -5 || echo "  （gh help 里没提剪贴板）"
fi
