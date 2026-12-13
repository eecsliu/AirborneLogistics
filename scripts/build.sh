#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if [[ -x "${repo_root}/.dotnet/dotnet" ]]; then
  dotnet_executable="${repo_root}/.dotnet/dotnet"
elif command -v dotnet >/dev/null 2>&1; then
  dotnet_executable=dotnet
else
  echo "dotnet SDK 8.0 or newer is required. Install it or run scripts/bootstrap-dotnet.sh." >&2
  exit 1
fi
"${repo_root}/scripts/bootstrap-bepinex.sh"
"${dotnet_executable}" build "${repo_root}/AirborneLogistics.csproj" --configuration Release \
  -p:BepInExDir="${repo_root}/.cache/BepInEx_5.4.23.5/BepInEx/core" \
  -p:GameDir="${NUCLEAR_OPTION_DIR:-/mnt/e/SteamLibrary/steamapps/common/Nuclear Option}"
