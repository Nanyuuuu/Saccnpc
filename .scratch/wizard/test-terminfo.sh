#!/usr/bin/env bash
# 模拟 wizard 库的 _clear / 配色初始化，验证 TERMINFO 修好之后这两条路都通了。
# 这是对「tput: unknown terminal」那个中断的直接回归测试。
export TERMINFO=/d/DSH/unity/.scratch/wizard/terminfo
export TERM="${TERM:-xterm}"

fails=0

echo "TERM=$TERM  TERMINFO=$TERMINFO"
echo

# ── 复刻库里的配色初始化块（含 set -e 语义）──────────────────────────────
set -e
if [[ -t 1 ]] && command -v tput >/dev/null 2>&1 && [[ "$(tput colors 2>/dev/null || echo 0)" -ge 8 ]]; then
  BOLD=$(tput bold); DIM=$(tput dim); RESET=$(tput sgr0)
  BLUE=$(tput setaf 4); GREEN=$(tput setaf 2); YELLOW=$(tput setaf 3); RED=$(tput setaf 1)
  echo "配色初始化：成功（colors=$(tput colors)）"
else
  BOLD=""; DIM=""; RESET=""; BLUE=""; GREEN=""; YELLOW=""; RED=""
  echo "配色初始化：走了无色分支（也算通过）"
fi

# ── 复刻库里的 _clear()，逐字照抄 ─────────────────────────────────────────
_clear() {
  [[ -t 1 ]] || return 0
  if command -v tput >/dev/null 2>&1; then tput clear; else printf '\033[2J\033[3J\033[H'; fi
}
if _clear; then
  echo "_clear()：成功"
else
  echo "_clear()：失败  <== 这就是原先中断的地方"
  fails=$((fails+1))
fi
set +e

# ── 再逐个点名验证库用到的每条 ────────────────────────────────────────────
for c in "colors" "bold" "dim" "sgr0" "setaf 1" "setaf 2" "setaf 3" "setaf 4" "clear"; do
  # shellcheck disable=SC2086
  if tput $c >/dev/null 2>&1; then
    printf '  OK   tput %s\n' "$c"
  else
    printf '  FAIL tput %s\n' "$c"
    fails=$((fails+1))
  fi
done

echo
if [ "$fails" -eq 0 ]; then
  echo "结论：全部通过 —— wizard 不会再被 tput 打断。"
else
  echo "结论：仍有 $fails 项失败。"
fi
exit "$fails"
