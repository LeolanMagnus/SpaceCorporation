#!/bin/bash
# Запуск одного headless-теста; лог -> tmp/<test>.log, последняя строка - EXIT=
cd "$(dirname "$0")/.." || exit 2
EXE=/f/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64_console.exe
t=$1
mkdir -p tmp
log=tmp/$t.log
rm -f "$log"
if [ ! -f tests/$t.tscn ]; then echo "NO SCENE tests/$t.tscn" > "$log"; echo "EXIT=2" >> "$log"; exit 2; fi
timeout -k 5 150 "$EXE" --headless --path . res://tests/$t.tscn > "$log" 2>&1
echo "EXIT=$?" >> "$log"
grep -c '^PASS' "$log" | sed 's/^/PASS_COUNT=/' >> "$log"
grep -c '^FAIL' "$log" | sed 's/^/FAIL_COUNT=/' >> "$log"
grep -E 'RESULT|^FAIL' "$log" | head -20 >> "$log"
