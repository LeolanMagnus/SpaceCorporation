#!/bin/bash
# Прогон всех headless-тестов; сводка в stdout. Форматы итогов:
#   "checks=N failures=M" (Stand.Check), "N OK, M FAIL" (itog), "ALL OK",
#   PASS_COUNT/FAIL_COUNT (заглушка run_one_test). Падение/таймаут — CRASH.
cd "$(dirname "$0")/.." || exit 2
mkdir -p tmp
for t in $(ls tests/*.tscn | sed 's#tests/##;s#\.tscn##'); do
  bash tools/run_one_test.sh "$t" >/dev/null 2>&1
  log=tmp/$t.log
  if grep -q 'NO SCENE' "$log"; then echo "$t: NO-SCENE"; continue; fi
  exit_line=$(grep -E '^EXIT=' "$log" | tail -1)
  code=${exit_line#EXIT=}
  # Итоговая строка в любом из форматов.
  line=$(grep -oE 'checks=[0-9]+ failures=[0-9]+|[0-9]+ OK, [0-9]+ FAIL|ALL OK' "$log" | tail -1)
  fails=$(grep -oE 'failures=[0-9]+|, [0-9]+ FAIL' "$log" | grep -oE '[0-9]+' | tail -1)
  if [ -z "$line" ]; then
    echo "$t: NO-RESULT (EXIT=$code) -- $(tail -1 "$log")"
  elif [ "${fails:-0}" != "0" ] || [ "$code" != "0" ]; then
    echo "$t: FAIL ($line, EXIT=$code)"
  else
    echo "$t: OK ($line)"
  fi
done
