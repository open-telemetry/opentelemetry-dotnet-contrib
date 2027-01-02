#!/bin/bash
set -euo pipefail
unset CDPATH

cd "$(dirname "${BASH_SOURCE[0]}")"
fixture=$(mktemp -d "${TMPDIR:-/tmp}/otel-semconv-test.XXXXXX")
trap 'rm -rf "$fixture"' EXIT
export TMPDIR="$fixture/path with spaces"
mkdir -p "$TMPDIR" "$fixture/bin" "$fixture/scripts" "$fixture/Attributes/nested"
cp verify.sh generate.sh generate.ps1 "$fixture/scripts/"
cp -R templates "$fixture/scripts/"
printf 'original\n' > "$fixture/Attributes/nested/Example.cs"
touch "$fixture/Attributes/nested/Kept.cs"

# Exercise the real Bash argument handling with local stand-ins for Git and Docker.
export PATH="$fixture/bin:$PATH"
cat > "$fixture/bin/git" <<'EOF'
#!/bin/bash
[[ ../../.. -ef "$TMPDIR" && "$PWD" == */otel-semconv.*/scripts/semantic-conventions ]] || {
  echo "Expected Git checkout under $TMPDIR, got $PWD" >&2
  exit 1
}
if [[ $scenario == git-failure && $1 == fetch ]]; then
  echo "Mock Git fetch failed" >&2
  exit 42
fi
EOF
cat > "$fixture/bin/docker" <<'EOF'
#!/bin/bash
set -eu
[[ ../.. -ef "$TMPDIR" && "$PWD" == */otel-semconv.*/scripts ]] || {
  echo "Expected generator under $TMPDIR, got $PWD" >&2
  exit 1
}
fail() {
  echo "$*" >&2
  exit 3
}
[[ "${1-}" == run ]] || fail "Expected docker run, got: $*"
shift
user= mounts=()
while (($#)); do
  case "$1" in
    --rm) shift ;;
    --user) [[ -z "$user" && $# -ge 2 ]] || fail "Invalid --user"; user=$2; shift 2 ;;
    -v) [[ $# -ge 2 ]] || fail "Missing -v value"; mounts+=("$2"); shift 2 ;;
    -*) fail "Unexpected Docker flag $1" ;;
    *) break ;;
  esac
done
[[ "${1-}" == otel/weaver:* ]] || fail "Expected Weaver image, got '${1-}'"
[[ "$user" == "$expected_user" ]] || fail "Expected Docker user '$expected_user', got '$user'"
((${#mounts[@]} == 3)) || fail "Expected 3 mounts, got ${#mounts[@]}"
model= templates= output=
for mount in "${mounts[@]}"; do
  case "$mount" in
    *:/source) model=${mount%:/source} ;;
    *:/templates) templates=${mount%:/templates} ;;
    *:/output) output=${mount%:/output} ;;
    *) fail "Unexpected mount $mount" ;;
  esac
done
[[ "$model" == "$PWD/semantic-conventions/model" ]] || fail "Unexpected /source mount '$model'"
[[ "$templates" == "$PWD/templates" ]] || fail "Unexpected /templates mount '$templates'"
[[ -n "$output" && "$output" -ef ../Attributes ]] || fail "Unexpected /output mount '$output'"
[[ -d ../Attributes && -z "$(ls -A ../Attributes)" ]]
case "$scenario" in
  empty) exit 0 ;;
  non-csharp) touch ../Attributes/Extra.txt; exit 0 ;;
esac
mkdir ../Attributes/nested
cd ../Attributes/nested
touch Kept.cs
case "$scenario" in
  matching*) printf 'original\n' > Example.cs ;;
  docker-failure)
    echo "Mock Docker run failed" >&2
    exit 43
    ;;
  modified) printf 'changed\n' > Example.cs ;;
  missing) ;;
  extra)
    printf 'original\n' > Example.cs
    touch Extra.txt
    ;;
  *) exit 2 ;;
esac
EOF
cat > "$fixture/bin/uname" <<'EOF'
#!/bin/bash
[[ "$*" == -s ]] || { echo "Unexpected uname $*" >&2; exit 3; }
echo "$mock_os"
EOF
cat > "$fixture/bin/id" <<'EOF'
#!/bin/bash
case "$*" in
  -u) echo "$mock_uid" ;;
  -g) echo "$mock_gid" ;;
  *) echo "Unexpected id $*" >&2; exit 3 ;;
esac
EOF
chmod +x "$fixture/bin/git" "$fixture/bin/docker" "$fixture/bin/uname" "$fixture/bin/id"

# Default to a non-root Linux host whose UID differs from Weaver's default UID 1000.
use_host() {
  export mock_os=$1 mock_uid=$2 mock_gid=$3 expected_user=$4
}
use_host Linux 501 20 501:20

check_verify() {
  local name=$1 expected=$2 status=0 message
  shift 2
  (cd "$fixture" && scenario="$name" bash scripts/verify.sh) > "$fixture/log" 2>&1 || status=$?
  if [[ -n "$(ls -A "$TMPDIR")" ]]; then
    echo "Temporary files left behind after $name" >&2
    exit 1
  fi
  if [[ $status != "$expected" ]]; then
    cat "$fixture/log" >&2
    echo "Expected $name to exit with $expected, got $status" >&2
    exit 1
  fi
  for message in "$@"; do
    if ! grep -Fq "$message" "$fixture/log"; then
      cat "$fixture/log" >&2
      echo "Expected '$message' for $name" >&2
      exit 1
    fi
  done
  echo "Passed: $name"
}

check_verify matching 0

# Map only non-root Linux users; never request root or change other platforms.
use_host Linux 1000 1000 1000:1000
check_verify "matching on Linux as UID 1000" 0
use_host Linux 0 0 ""
check_verify "matching on Linux as root" 0
use_host Darwin 501 20 ""
check_verify "matching on macOS" 0
use_host Linux 501 20 501:20

check_verify git-failure 42 "Mock Git fetch failed"
check_verify docker-failure 43 "Mock Docker run failed"
regenerate="bash src/OpenTelemetry.SemanticConventions/scripts/generate.sh"
for scenario in empty non-csharp; do
  check_verify "$scenario" 1 "Weaver generated no C# files"
  if grep -Fq "out of date" "$fixture/log"; then
    echo "Unexpected drift diagnostic for $scenario" >&2
    exit 1
  fi
done
check_verify modified 1 Example.cs "$regenerate"
check_verify missing 1 Example.cs "$regenerate"
check_verify extra 1 Extra.txt "$regenerate"

# Match the verifier's whitespace and casing rules even if the source pins are reformatted.
ps_fixture() {
  awk -v pin="$1" -v mode="$2" '
    toupper($0) ~ "^[[:blank:]]*[$]" pin "[[:blank:]]*=" {
      if (mode == "missing") next
      if (mode == "duplicate") print "$" pin substr($0, index($0, "="))
      if (mode == "mismatch") $0 = "$" pin "=\"different\""
      sub(/^[^=]*=/, "  $" tolower(pin) " = ")
    }
    { print }
  ' generate.ps1 > "$fixture/scripts/generate.ps1"
}

for pin in SEMCONV_VERSION GENERATOR_VERSION; do
  ps_fixture "$pin" matching
  check_verify "matching PowerShell $pin with lowercase name and spaces" 0
  ps_fixture "$pin" mismatch
  check_verify "mismatched $pin" 1 "$pin mismatch"
  for mode in missing duplicate; do
    ps_fixture "$pin" "$mode"
    check_verify "$mode PowerShell $pin" 1 "Expected one quoted $pin pin in generate.ps1"
  done
  cp generate.ps1 "$fixture/scripts/"

  assignment="^[[:blank:]]*${pin}[[:blank:]]*="
  sed "/$assignment/d" generate.sh > "$fixture/scripts/generate.sh"
  check_verify "missing Bash $pin" 1 "Expected one quoted $pin pin in generate.sh"
  sed "/$assignment/p" generate.sh > "$fixture/scripts/generate.sh"
  check_verify "duplicate Bash $pin" 1 "Expected one quoted $pin pin in generate.sh"
  cp generate.sh "$fixture/scripts/"
done

# Exercise both entry points independently with competing CDPATH directories.
export CDPATH="$fixture/competing"
mkdir -p "$CDPATH/scripts" "$CDPATH/semantic-conventions"
check_verify "matching with CDPATH" 0

direct="$TMPDIR/otel-semconv.direct"
mkdir -p "$direct/Attributes"
cp -R "$fixture/scripts" "$direct/"
scenario=matching bash "$direct/scripts/generate.sh"
echo "Passed: standalone generator with CDPATH"
