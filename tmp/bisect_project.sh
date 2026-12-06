#!/usr/bin/env bash
# Бисекция project.godot: какой раздел вешает headless-старт.
set -u
GODOT=/f/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64_console.exe
SRC=project.godot
variant() { # $1=name, python filter in $2
  rm -rf "tmp/bisect_$1"; mkdir -p "tmp/bisect_$1"
  python - "$SRC" "tmp/bisect_$1/project.godot" "$2" <<'PY'
import sys, re
src, dst, mode = sys.argv[1], sys.argv[2], sys.argv[3]
s = open(src, encoding='utf-8').read()
def drop(sec):
    global s
    s = re.sub(r'\[' + sec + r'\]\n(.*?)(?=\n\[|\Z)', '', s, flags=re.S)
if mode == 'no_main':
    s = s.replace('run/main_scene="res://scenes/Main.tscn"\n', '')
elif mode == 'no_autoload':
    drop('autoload')
elif mode == 'no_dotnet':
    drop('dotnet')
elif mode == 'no_input':
    drop('input')
elif mode == 'min':
    s = 'config_version=5\n\n[application]\n\nconfig/name="Bisect%s"\n' % mode
open(dst, 'w', encoding='utf-8').write(s)
PY
  timeout -k 5 30 "$GODOT" --path "tmp/bisect_$1" --headless --quit-after 5 > "tmp/bisect_$1.log" 2>&1
  echo "$1 exit=$? lines=$(grep -c '' tmp/bisect_$1.log) engine_line=$(grep -c 'Godot Engine' tmp/bisect_$1.log)"
}
variant no_main no_main
variant no_autoload no_autoload
variant no_dotnet no_dotnet
variant no_input no_input
variant min min
