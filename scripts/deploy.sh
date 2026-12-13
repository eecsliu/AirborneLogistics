#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
game_dir="${1:-${NUCLEAR_OPTION_DIR:-}}"
if [[ -z "${game_dir}" ]]; then
  echo "Usage: scripts/deploy.sh /path/to/Nuclear\ Option (or set NUCLEAR_OPTION_DIR)" >&2
  exit 2
fi
plugin="${repo_root}/bin/Release/netstandard2.1/AirborneLogistics.dll"
if [[ ! -f "${plugin}" ]]; then
  echo "Built plugin not found. Run scripts/build.sh first." >&2
  exit 1
fi
if [[ ! -f "${game_dir}/BepInEx/core/BepInEx.dll" ]]; then
  echo "BepInEx is not installed in the selected game directory: ${game_dir}" >&2
  echo "Install BepInEx separately, then rerun this deployment command." >&2
  exit 1
fi
plugin_dir="${game_dir}/BepInEx/plugins/AirborneLogistics"
if [[ -f "${game_dir}/BepInEx/plugins/AirborneLogistics.dll" ]]; then
  plugin_dir="${game_dir}/BepInEx/plugins"
fi
mkdir -p "${plugin_dir}/audio"
install -m 0644 "${plugin}" "${plugin_dir}/AirborneLogistics.dll"
install -m 0644 "${repo_root}/audio/texaco_one_airborne.mp3" \
  "${repo_root}/audio/texaco_one_on_station.mp3" "${plugin_dir}/audio/"
echo "Deployed AirborneLogistics.dll to ${plugin_dir}"
