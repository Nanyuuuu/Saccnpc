#!/usr/bin/env bash
# 在 mintty 里运行 install-gh-cli.sh，跑完停住好让你看结果。
#
# 为什么需要这个启动器而不是直接跑 install-gh-cli.sh：
#   DSH 自带的 Git for Windows **缺了整个 terminfo 数据库**
#   （/usr/share/terminfo 不存在），于是 tput 对任何 TERM 值都报
#   `tput: unknown terminal "xterm"`。而 wizard 库的 _clear() 会调
#   `tput clear` —— 在 set -e 下失败即中断脚本。
#   没有 tty 时 _clear 会提前 return，所以这个问题只在真终端里才发作。
#
#   这里用 tic 编译一份最小 terminfo（别名覆盖 xterm / xterm-256color /
#   mintty / screen / vt100），再用 TERMINFO 指过去。不动系统、不动库。

cd /d/DSH/unity/.scratch/wizard || exit 1

TI_DIR=/d/DSH/unity/.scratch/wizard/terminfo

# 首次运行（或目录被清掉）时自动编译
if [ ! -e "$TI_DIR/x/xterm" ] && [ ! -e "$TI_DIR/78/xterm" ]; then
  echo "首次运行：编译最小 terminfo…"
  ./build-terminfo.sh >/dev/null 2>&1 || true
fi

if [ -e "$TI_DIR/78/xterm" ] || [ -e "$TI_DIR/x/xterm" ]; then
  export TERMINFO="$TI_DIR"
else
  echo "⚠ terminfo 没编译成功，wizard 可能在第一个 stage 就中断。"
  echo "  手动跑一下：./build-terminfo.sh"
fi

./install-gh-cli.sh

echo
printf '按 Enter 关闭窗口… '
read -r _ || true
