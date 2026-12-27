#!/usr/bin/env bash
set -euo pipefail

# Assemble only verified artifacts downloaded from the successful build matrix.
# Publishing is deliberately left to the workflow so uploads finish before the
# draft release is made public.
tag="${1:?release tag required}"
repository="${2:?repository required}"
commit="${3:?commit required}"
run_id="${4:?workflow run id required}"
server_url="${5:?GitHub server URL required}"
downloads="${6:?downloaded artifact directory required}"
output="${7:?release asset output directory required}"

[[ "$tag" != -* && "$tag" != *$'\n'* && "$tag" != *$'\r'* ]]
[[ "$repository" == */* && "$repository" != *$'\n'* && "$repository" != *$'\r'* ]]
[[ "$commit" =~ ^[0-9a-fA-F]{40}$ ]]
[[ "$run_id" =~ ^[0-9]+$ ]]
[[ -d "$downloads" ]]
mkdir -p "$output"
[[ -z "$(ls -A "$output")" ]] || {
  echo "Release asset output directory must be empty: $output" >&2
  exit 1
}

rids=(win-x64 win-arm64 linux-x64 linux-arm64 osx-x64 osx-arm64)
packages=()
docker_images=()

for rid in "${rids[@]}"; do
  source_dir="$downloads/qqbot-release-$rid"
  [[ -d "$source_dir" ]] || {
    echo "Missing downloaded artifact for $rid" >&2
    exit 1
  }

  extension=tar.gz
  if [[ "$rid" == win-* ]]; then extension=zip; fi
  for kind in headless desktop; do
    name="qqbot-${kind}-${rid}.${extension}"
    [[ -f "$source_dir/$name" ]] || {
      echo "Missing package: $source_dir/$name" >&2
      exit 1
    }
    [[ -f "$source_dir/$name.sha256" ]] || {
      echo "Missing package checksum: $source_dir/$name.sha256" >&2
      exit 1
    }
    (cd "$source_dir" && sha256sum --check "$name.sha256")
    cp "$source_dir/$name" "$source_dir/$name.sha256" "$output/"
    packages+=("$name")
  done

  if [[ "$rid" == linux-* ]]; then
    name="qqbot-${rid}.docker.tar"
    [[ -f "$source_dir/$name" ]] || {
      echo "Missing Docker image archive: $source_dir/$name" >&2
      exit 1
    }
    cp "$source_dir/$name" "$output/"
    docker_images+=("$name")
  fi
done

cp config.example.json "$output/"
cp config.altare.example.json "$output/"
cp docs/DEPLOYMENT.md docs/LOGIN-NETWORK.md docs/ONEBOT-COMPATIBILITY.md "$output/"
cp CHANGELOG.md "$output/"

python3 - "$tag" "$repository" "$commit" "$run_id" "$server_url" \
  "$output/BUILD-INFO.json" "${packages[@]}" <<'PY'
import datetime
import json
import pathlib
import sys

tag, repository, commit, run_id, server_url, destination, *packages = sys.argv[1:]
server_url = server_url.rstrip("/")
info = {
    "product": "QQBot",
    "tag": tag,
    "commit": commit,
    "repository": repository,
    "sourceUrl": f"{server_url}/{repository}/tree/{tag}",
    "workflowRunId": int(run_id),
    "workflowRunUrl": f"{server_url}/{repository}/actions/runs/{run_id}",
    "builtAtUtc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
    "platforms": ["win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64"],
    "packages": sorted(packages),
    "dockerImageArchives": ["qqbot-linux-x64.docker.tar", "qqbot-linux-arm64.docker.tar"],
    "requiredWorkflowVerification": [
        "Native CMake Release build and CTest on each matching-architecture runner",
        "Full solution Release build and test with QQWP_REQUIRE_NATIVE=1",
        "Self-contained Headless and Desktop publish and packaging",
        "Packaged Headless version and doctor native self-check",
        "Linux Docker build, version and doctor run, and docker save",
        "Shipped user-space supervision test",
    ],
    "signing": {
        "signed": False,
        "statement": "No code-signing certificate or release-signature claim is provided.",
    },
}
pathlib.Path(destination).write_text(json.dumps(info, indent=2) + "\n", encoding="utf-8")
PY

# SHA256SUMS covers every final asset except itself, including documentation,
# BUILD-INFO.json, and the per-package checksum sidecars.
shopt -s globstar nullglob
(
  cd "$output"
  : > SHA256SUMS
  for file in **/*; do
    [[ -f "$file" && "$file" != SHA256SUMS ]] || continue
    sha256sum "$file" >> SHA256SUMS
  done
  sha256sum --check SHA256SUMS >/dev/null
)

asset_count=$(( $(wc -l < "$output/SHA256SUMS") + 1 ))
printf 'Prepared %s release assets in %s\n' "$asset_count" "$output"
