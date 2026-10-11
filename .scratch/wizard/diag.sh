#!/usr/bin/env bash
# 诊断 wizard 的终端环境。不修改任何东西。
echo "=== 基本环境 ==="
echo "TERM       = [${TERM:-<未设置>}]"
echo "SHELL      = [${SHELL:-<未设置>}]"
echo "BASH       = $BASH_VERSION"
echo "tput       = $(command -v tput 2>/dev/null || echo '<未找到>')"
echo "infocmp    = $(command -v infocmp 2>/dev/null || echo '<未找到>')"
echo "toe        = $(command -v toe 2>/dev/null || echo '<未找到>')"
echo "stdout tty = $( [ -t 1 ] && echo 是 || echo 否 )"
echo
echo "=== terminfo 目录 ==="
for d in /usr/share/terminfo /usr/local/share/terminfo /etc/terminfo /lib/terminfo "$HOME/.terminfo"; do
  if [ -d "$d" ]; then echo "  有: $d"; else echo "  无: $d"; fi
done
echo
echo "=== terminfo 内容 ==="
if [ -d /usr/share/terminfo ]; then
  echo "  顶层: $(ls /usr/share/terminfo 2>/dev/null | tr '\n' ' ')"
  echo "  x/  : $(ls /usr/share/terminfo/x 2>/dev/null | tr '\n' ' ')"
  echo "  xterm 条目是否存在: $( [ -e /usr/share/terminfo/x/xterm ] && echo 是 || echo 否 )"
else
  echo "  /usr/share/terminfo 不存在"
fi
echo
echo "=== 逐个 TERM 值测试 ==="
for t in xterm xterm-256color xterm-color screen screen-256color vt100 vt220 ansi cygwin mintty dumb linux rxvt; do
  if TERM="$t" tput colors >/dev/null 2>&1; then
    printf '  OK   %-18s (%s 色)\n' "$t" "$(TERM=$t tput colors 2>/dev/null)"
  else
    printf '  FAIL %-18s %s\n' "$t" "$(TERM=$t tput colors 2>&1 | head -1)"
  fi
done
echo
echo "=== _clear 那条路走不走得通 ==="
if command -v tput >/dev/null 2>&1; then
  echo "  tput 存在 → 库会用 'tput clear'"
  if TERM="${TERM:-xterm}" tput clear >/dev/null 2>&1; then
    echo "  tput clear 成功"
  else
    echo "  tput clear 失败（就是这里中断的）"
  fi
else
  echo "  tput 不存在 → 库会退回 printf 转义序列，安全"
fi
