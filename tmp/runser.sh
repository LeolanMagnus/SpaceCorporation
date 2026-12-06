#!/bin/bash
# Прогон серии тестов по одному; лог каждого — /tmp/<Test>.out, сводка —
# /tmp/series.sum. Нужен, когда правка габаритов палубы задевает сразу
# несколько стендов (Decks/DeckHull → ссылки в тестах).
cd /f/petprojects/SpaceCorporation
EXE=/f/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64_console.exe
rm -f /tmp/series.sum /tmp/series.done
dotnet build -v q --nologo >/tmp/build.sum 2>&1 || cp /tmp/build.sum /tmp/series.sum
for t in "$@"; do
  log=/tmp/$t.out
  timeout -k 5 240 $EXE --headless --path . res://tests/$t.tscn > $log 2>&1
  code=$?
  echo "### $t EXIT=$code PASS=$(grep -c 'PASS' $log) FAIL=$(grep -c 'FAIL' $log)" >> /tmp/series.sum
done
echo DONE > /tmp/series.done
