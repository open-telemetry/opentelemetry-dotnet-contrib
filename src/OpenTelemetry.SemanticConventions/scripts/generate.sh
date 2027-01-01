#!/bin/bash
set -e
unset CDPATH

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="${SCRIPT_DIR}/../"

# freeze the spec version to make SemanticAttributes generation reproducible
SEMCONV_VERSION="1.45.0"
GENERATOR_VERSION="v0.29.0"

cd "${SCRIPT_DIR}"

rm -rf semantic-conventions || true
mkdir semantic-conventions
cd semantic-conventions

git init
git remote add origin https://github.com/open-telemetry/semantic-conventions.git
git fetch origin "v$SEMCONV_VERSION"
git reset --hard FETCH_HEAD
cd "${SCRIPT_DIR}"

docker_args=(--rm)
# Linux bind mounts keep host ownership, so map non-root users into the container
# to let Weaver write to /output without ever running it as root.
if [[ "$(uname -s)" == Linux ]]; then
  host_uid=$(id -u)
  host_gid=$(id -g)
  if [[ "$host_uid" != 0 ]]; then
    docker_args+=(--user "${host_uid}:${host_gid}")
  fi
fi

docker run "${docker_args[@]}" \
  -v "${SCRIPT_DIR}/semantic-conventions/model:/source" \
  -v "${SCRIPT_DIR}/templates:/templates" \
  -v "${ROOT_DIR}/Attributes/:/output" \
  otel/weaver:$GENERATOR_VERSION \
  registry \
  generate \
  --registry=/source \
  --templates=/templates \
  "./" \
  "/output/./"\
