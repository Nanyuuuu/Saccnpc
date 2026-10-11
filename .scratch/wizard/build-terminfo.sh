#!/usr/bin/env bash
# 编译最小 terminfo 并验证 wizard 库需要的那几个能力。
D=/d/DSH/unity/.scratch/wizard/terminfo
rm -rf "$D"; mkdir -p "$D"

echo "--- tic 编译 ---"
if tic -o "$D" /d/DSH/unity/.scratch/wizard/terminfo.src; then
  echo "  tic 成功"
else
  echo "  tic 失败（码 $?）"
fi

echo
echo "--- 生成的文件 ---"
find "$D" -type f 2>/dev/null | sed "s|$D|<terminfo>|"

echo
echo "--- 逐个 TERM 别名验证 ---"
export TERMINFO="$D"
for t in xterm xterm-256color mintty vt100; do
  if TERM="$t" tput colors >/dev/null 2>&1; then
    printf '  OK   TERM=%-16s colors=%s\n' "$t" "$(TERM=$t tput colors)"
  else
    printf '  FAIL TERM=%-16s %s\n' "$t" "$(TERM=$t tput 2>&1 | head -1)"
  fi
done

echo
echo "--- 库实际调用的那几条（TERM=xterm）---"
export TERM=xterm
printf '  tput colors  -> %s\n' "$(tput colors 2>&1)"
printf '  tput bold    -> %s\n' "$(tput bold 2>&1 | od -An -c | tr -s ' ')"
printf '  tput dim     -> %s\n' "$(tput dim 2>&1 | od -An -c | tr -s ' ')"
printf '  tput sgr0    -> %s\n' "$(tput sgr0 2>&1 | od -An -c | tr -s ' ')"
printf '  tput setaf 4 -> %s\n' "$(tput setaf 4 2>&1 | od -An -c | tr -s ' ')"
if tput clear >/dev/null 2>&1; then
  echo "  tput clear   -> 成功  <== 原先致命的那一条"
else
  echo "  tput clear   -> 仍然失败"
fi
