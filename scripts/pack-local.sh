#!/bin/zsh
# Packs every Lumora Core project into the local NuGet folder feed (no publishing anywhere) and
# drops the cached copies of this version, so products restore the fresh build.
# Usage: scripts/pack-local.sh [feed-folder]   (default: ../../packages/nuget next to the workspace)
set -euo pipefail
script_dir="${0:A:h}"
cd "$script_dir/.."
feed="${1:-$script_dir/../../../packages/nuget}"
mkdir -p "$feed"
feed="${feed:A}"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -1)
dotnet pack Lumora.Core.Platform.sln -c Release -o "$feed" --nologo -v quiet
for package in lumora.core.domain lumora.core.application lumora.core.infrastructure lumora.core.api lumora.core.functions; do
  rm -rf "$HOME/.nuget/packages/$package/$version"
done
echo "Lumora Core $version packed to $feed"
