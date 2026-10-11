#!/usr/bin/env bash
# 探测两条可能的修法：tic 编译 terminfo / TERMCAP 退路
echo "=== 相关工具 ==="
for c in tic infocmp toe captoinfo ncurses6-config ncursesw6-config reset; do
  printf '  %-18s %s\n' "$c" "$(command -v "$c" 2>/dev/null || echo '<无>')"
done
echo
echo "=== tput 二进制里暗示的 terminfo 搜索路径 ==="
TP=$(command -v tput)
grep -aoE '/(usr|etc|lib)[a-zA-Z0-9_/]*terminfo[a-zA-Z0-9_/]*' "$TP" 2>/dev/null | sort -u | head -10
grep -aoE 'TERMINFO[A-Z_]*' "$TP" 2>/dev/null | sort -u | head -10
echo
echo "=== TERMCAP 退路能不能救 tput ==="
TC='xterm|X11 terminal emulator:am:co#80:li#24:cl=\E[H\E[2J:'
if TERM=xterm TERMCAP="$TC" tput clear >/dev/null 2>&1; then
  echo "  TERMCAP 可用 ✅"
else
  echo "  TERMCAP 不可用 ❌"
fi
echo
echo "=== 直接调 terminfo 的库函数试试（看它报什么） ==="
TERM=xterm tput clear 2>&1 | head -2
echo
echo "=== tput 支持哪些子命令（不需要 terminfo 的） ==="
tput -V 2>&1 | head -2
