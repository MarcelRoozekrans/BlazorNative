#!/usr/bin/env bash
# Fails the Android instrumented lane on an unexplained MainActivity relaunch (#582).
#
# usage: android-relaunch-check.sh <logcat-root> <allowlist>
#        android-relaunch-check.sh --self-test
#
# Finds logcat-<pkg.Class>-<method>.txt recursively under <logcat-root>, derives Class.method
# (simple class name) from each file name, and counts the distinct
# "MainActivity@<hex> in: PRE_ON_CREATE" instances in it. A test on more than one instance fails
# unless <allowlist> lists it; a listed test fails when its count exceeds its allowlisted max.
# Allowlist line: "Class.method <max-instances>  # reason" (see .github/android-recreating-tests.txt).
# A line with a missing or non-numeric max fails the script, and so does a missing allowlist.
#
# Exit 1 when logcats exist but none holds a MainActivity lifecycle record, for the same reason.
# Exit 1 when no logcat is found: a lane that stopped capturing logcats must not read as green.
# Limit: a test with no per-test logcat is unchecked (273 files for 280 tests on a green run,
# 2026-12-03).
set -u

check() {
  local root=$1 allow=$2 files=() f base cls name key hashes n failed=0 checked=0 seen=0
  [ -r "$allow" ] || { echo "::error::no allowlist at $allow (#582)" >&2; return 1; }
  while IFS= read -r f; do files+=("$f"); done < <(find "$root" -type f -name 'logcat-*.txt' 2>/dev/null | sort)
  local line key2 max rest bad=0 lineno=0
  while IFS= read -r line || [ -n "$line" ]; do
    lineno=$((lineno + 1))
    line=$(printf '%s' "$line" | tr -d '\r' | sed -e 's/[[:space:]]*#.*$//' -e 's/^[[:space:]]*//' -e 's/[[:space:]]*$//')
    [ -z "$line" ] && continue
    set -- $line
    if [ "$#" -ne 2 ] || ! printf '%s' "$2" | grep -Eq '^[0-9]+$'; then
      echo "::error::$allow line $lineno needs 'Class.method <max-instances>': $line (#582)" >&2
      bad=1
    fi
  done < "$allow"
  [ "$bad" -eq 0 ] || return 1
  if [ "${#files[@]}" -eq 0 ]; then
    echo "::error::no per-test logcat under $root (#582)" >&2
    return 1
  fi
  for f in "${files[@]}"; do
    base=${f##*/}; base=${base#logcat-}; base=${base%.txt}
    cls=${base%%-*}; name=${base#*-}; cls=${cls##*.}
    key="$cls.$name"
    hashes=$(grep -o 'MainActivity@[0-9a-fA-F]* in: PRE_ON_CREATE' "$f" | grep -o '@[0-9a-fA-F]*' | sort -u | tr '\n' ' ')
    n=$(printf '%s' "$hashes" | wc -w | tr -d ' ')
    checked=$((checked + 1))
    [ "$n" -ge 1 ] && seen=$((seen + 1))
    [ "$n" -le 1 ] && continue
    max=$(tr -d '\r' < "$allow" | sed -e 's/[[:space:]]*#.*$//' | awk -v k="$key" '$1 == k { print $2; exit }')
    if [ -n "$max" ]; then
      if [ "$n" -le "$max" ]; then continue; fi
      echo "::error::$key ran on $n MainActivity instances, more than its allowlisted $max: ${hashes% } (#582)" >&2
      failed=1
      continue
    fi
    echo "::error::$key ran on $n MainActivity instances: ${hashes% } (#582)" >&2
    failed=1
  done
  [ "$failed" -eq 0 ] || return 1
  # Logcats that exist but hold no lifecycle record at all mean the capture broke, not that
  # nothing relaunched. A zero-record file stays valid when another file has a record.
  if [ "$seen" -eq 0 ]; then
    echo "::error::$checked logcat(s) under $root hold no MainActivity lifecycle record (#582)" >&2
    return 1
  fi
  echo "relaunch check: $checked logcat(s) checked, no unexplained relaunch"
}

self_test() {
  local here fx allow rc=0 out
  here=$(cd "$(dirname "$0")" && pwd)
  fx=$here/android-relaunch-check-fixtures
  allow=$(mktemp)
  printf '%s\n' 'RecreationAndroidTest.a_recreated_activity_never_shows_the_old_pages_frame 2  # fixture' \
    'RecreationAndroidTest.a_recreated_activity_on_an_unrouted_page_keeps_that_page 2  # fixture' > "$allow"
  expect() { # name expected-rc root [required-output] [allowlist]
    local o r
    o=$(check "$3" "${5:-$allow}" 2>&1); r=$?
    printf '%s\n' "$o"
    if [ "$r" -ne "$2" ]; then echo "self-test FAILED: $1 exited $r, expected $2" >&2; rc=1; return; fi
    if [ -n "${4:-}" ] && ! printf '%s' "$o" | grep -Fq -- "$4"; then
      echo "self-test FAILED: $1 did not print: $4" >&2; rc=1
    fi
  }
  expect two-hashes 1 "$fx/two-hashes" '::error::BnDeepLinkVectorTest.everyVector_parsesToTheSharedExpectation ran on 2 MainActivity instances'
  expect listed 0 "$fx/listed"
  expect listed-three 1 "$fx/listed-three" 'more than its allowlisted 2'
  # A CRLF allowlist line with no comment: the max must read as 2, not 2 plus a carriage return.
  printf 'RecreationAndroidTest.a_recreated_activity_never_shows_the_old_pages_frame 2\r\n' > "$allow.crlf"
  expect listed-crlf 0 "$fx/listed" "relaunch check: 1 logcat(s) checked" "$allow.crlf"
  expect empty 1 "$fx/empty" 'no per-test logcat under'
  # Logcats with no lifecycle record at all are a broken capture, not a clean run.
  expect no-records 1 "$fx/no-records" 'hold no MainActivity lifecycle record'
  # A zero-record file beside one with a record is valid.
  expect some-records 0 "$fx/some-records" 'relaunch check: 2 logcat(s) checked'
  # A line with no max must fail the script, not read as an entry with no limit.
  printf 'X.y\n' > "$allow.malformed"
  expect malformed 1 "$fx/listed" "needs 'Class.method <max-instances>'" "$allow.malformed"
  # A missing allowlist must fail, not read as an empty one.
  expect missing-allowlist 1 "$fx/listed" 'no allowlist at' "$allow.missing"
  rm -f "$allow" "$allow.crlf" "$allow.malformed"
  [ "$rc" -eq 0 ] && echo "self-test passed"
  return "$rc"
}

if [ "${1:-}" = "--self-test" ]; then self_test; exit $?; fi
if [ "$#" -ne 2 ]; then echo "usage: $0 <logcat-root> <allowlist> | --self-test" >&2; exit 2; fi
check "$1" "$2"
