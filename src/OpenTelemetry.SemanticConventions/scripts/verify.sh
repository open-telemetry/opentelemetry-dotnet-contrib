#!/bin/bash
set -euo pipefail
unset CDPATH

cd "$(dirname "${BASH_SOURCE[0]}")"

# Read literal pins without executing either generator. Reject missing or duplicate pins.
read_pin() {
  local assignment pattern name=$1 flags=-E
  if [[ $2 == generate.ps1 ]]; then
    name="[$]$1"
    flags=-Ei
  fi
  assignment=$(grep "$flags" "^[[:blank:]]*${name}[[:blank:]]*=" "$2" || true)
  pattern='^[^=]+=[[:blank:]]*"([[:alnum:].+_-]+)"[[:space:]]*$'
  if [[ $assignment == *$'\n'* || ! $assignment =~ $pattern ]]; then
    echo "Expected one quoted $1 pin in $2" >&2
    exit 1
  fi
  echo "${BASH_REMATCH[1]}"
}

for pin in SEMCONV_VERSION GENERATOR_VERSION; do
  bash_version=$(read_pin "$pin" generate.sh)
  ps_version=$(read_pin "$pin" generate.ps1)
  if [[ "$bash_version" != "$ps_version" ]]; then
    echo "$pin mismatch: generate.sh=$bash_version, generate.ps1=$ps_version" >&2
    exit 1
  fi
done

# Keep both the generator's Git checkout and its initially empty output isolated.
# Use an explicit template so macOS honors a TMPDIR shared with Colima.
work=$(mktemp -d "${TMPDIR:-/tmp}/otel-semconv.XXXXXX")
trap 'rm -rf "$work"' EXIT
mkdir "$work/scripts" "$work/Attributes"
cp generate.sh "$work/scripts/"
cp -R templates "$work/scripts/"
bash "$work/scripts/generate.sh"

generated=$(find "$work/Attributes" -type f -name '*.cs' -print)
if [[ -z "$generated" ]]; then
  echo "Weaver generated no C# files. Check that Docker can mount the temporary directory '$work'." >&2
  exit 1
fi

diff -ru ../Attributes "$work/Attributes" || {
  status=$?
  if [[ $status == 1 ]]; then
    echo "Generated semantic convention attributes are out of date." >&2
    echo "From the repository root, run 'bash src/OpenTelemetry.SemanticConventions/scripts/generate.sh'." >&2
    echo "Remove any stale files and commit the updated Attributes directory." >&2
  fi
  exit "$status"
}
