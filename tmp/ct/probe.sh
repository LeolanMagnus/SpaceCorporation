#!/bin/bash
EXE=/f/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64_console.exe
S="$1"
rm -f "/tmp/${S}.out"
"$EXE" --path "F:/petprojects/SpaceCorporation" --headless -s "res://tmp/ct/${S}.gd" > "/tmp/${S}.out" 2>&1 &
P=$!
for i in $(seq 1 40); do
  kill -0 $P 2>/dev/null || break
  if grep -q "\-DONE" "/tmp/${S}.out" 2>/dev/null; then break; fi
  sleep 1
done
if kill -0 $P 2>/dev/null; then kill $P; sleep 1; kill -9 $P 2>/dev/null; echo "$S TIMEOUT"; fi
wait $P 2>/dev/null
echo "$S exit=$?"
