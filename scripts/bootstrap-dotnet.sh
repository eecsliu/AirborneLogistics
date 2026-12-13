#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
install_dir="${repo_root}/.dotnet"
version="8.0.408"
if [[ ! -x "${install_dir}/dotnet" ]]; then
  mkdir -p "${install_dir}"
  installer="$(mktemp)"
  trap 'rm -f "${installer}"' EXIT
  curl --fail --location --retry 3 https://dot.net/v1/dotnet-install.sh --output "${installer}"
  bash "${installer}" --version "${version}" --install-dir "${install_dir}" --no-path
fi
echo "Installed .NET SDK ${version} at ${install_dir}/dotnet"
echo "Build with: PATH=\"${install_dir}:\$PATH\" scripts/build.sh"
