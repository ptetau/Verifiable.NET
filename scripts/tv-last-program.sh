#!/usr/bin/env bash
# Prints what a translation-validation run was doing when it stopped: the last program it started (and whether it finished), and any
# disagreement. Reads the progress file the harness writes when VERIFIABLE_TV_PROGRESS is set (tests/.../TvProgress.cs). Never fails.
file="${1:-TestResults/tv-progress.log}"
if [ ! -s "$file" ]; then
  echo "No progress file at $file (no program was started)."
  exit 0
fi
echo "Last lines of $file (time, test, start|done|DISAGREEMENT):"
tail -n 2 "$file" | cut -c1-2000
if grep -q ' DISAGREEMENT ' "$file"; then
  echo "First disagreement:"
  grep -m1 ' DISAGREEMENT ' "$file" | cut -c1-3000
fi
last=$(tail -n 1 "$file")
case "$last" in
  *" start "*) echo "The run stopped inside the program on the last line above (no 'done' after it)." ;;
esac
exit 0
