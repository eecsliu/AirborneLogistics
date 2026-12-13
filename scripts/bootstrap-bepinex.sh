#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
version="5.4.23.5"
archive="${repo_root}/.cache/BepInEx_win_x64_${version}.zip"
destination="${repo_root}/.cache/BepInEx_${version}"
sha256="82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4"
url="https://github.com/BepInEx/BepInEx/releases/download/v${version}/BepInEx_win_x64_${version}.zip"

mkdir -p "${repo_root}/.cache"
if [[ ! -f "${archive}" ]]; then
  curl --fail --location --retry 3 --output "${archive}.part" "${url}"
  mv "${archive}.part" "${archive}"
fi
printf '%s  %s\n' "${sha256}" "${archive}" | sha256sum --check --status || {
  rm -f "${archive}"
  echo "BepInEx archive SHA-256 mismatch; removed cached archive." >&2
  exit 1
}

if [[ ! -f "${destination}/BepInEx/core/BepInEx.dll" ]]; then
  tmp="${destination}.tmp"
  rm -rf "${tmp}"
  mkdir -p "${tmp}"
  unzip -q "${archive}" -d "${tmp}"
  rm -rf "${destination}"
  mv "${tmp}" "${destination}"
fi
echo "BepInEx ${version} reference pack ready: ${destination}/BepInEx/core"
