#!/bin/bash
# Builds the Mono host from these GPL-3 sources, for .NET Framework plugins.
# Skips quietly when mcs is not installed (Windows and macOS builds without Mono).
set -euo pipefail
out="${1:-$(dirname "$0")/mono}"
src="$(cd "$(dirname "$0")" && pwd)"
if ! command -v mcs >/dev/null 2>&1; then
  exit 0
fi
mkdir -p "$out"
newest_source="$(find "$src/PluginApi" "$src/LoupedeckHost" "$src/shims" -name '*.cs' -printf '%T@\n' | sort -n | tail -1)"
ensure_shared() {
  local json="" candidate
  for candidate in \
    "$HOME/.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll" \
    "$HOME/.nuget/packages/newtonsoft.json/13.0.4/lib/net45/Newtonsoft.Json.dll"
  do
    if [[ -f "$candidate" ]]; then json="$candidate"; break; fi
  done
  if [[ -n "$json" ]]; then
    cp -f "$json" "$out/Newtonsoft.Json.dll"
  fi
  # OBS's client is built against websocket-sharp (public key token 5660b08a1845a91e).
  # The package does not ship the DLL; Loupedeck's software provides it. This is
  # sta's MIT build, assembly version 1.0.2.28356, from the 1.0.0 nupkg.
  if [[ ! -f "$out/websocket-sharp.dll" ]]; then
    local nupkg sha
    nupkg="$(mktemp)"
    curl -fsSL -o "$nupkg" https://api.nuget.org/v3-flatcontainer/websocket-sharp/1.0.0/websocket-sharp.1.0.0.nupkg
    sha="$(sha256sum "$nupkg" | awk '{print $1}')"
    if [[ "$sha" != "588b0ea71f29c25ec9dcb2628167338c77c1d4a895acee666e61f9d45063a906" ]]; then
      echo "websocket-sharp nupkg hash mismatch" >&2
      rm -f "$nupkg"
      exit 1
    fi
    unzip -p "$nupkg" lib/websocket-sharp.dll > "$out/websocket-sharp.dll"
    rm -f "$nupkg"
  fi
}
ensure_shared
if [[ -f "$out/LoupedeckHost.exe" ]]; then
  built="$(stat -c %Y "$out/LoupedeckHost.exe")"
  source_time="${newest_source%%.*}"
  if [[ "$built" -ge "$source_time" && -f "$out/PluginApi.dll" && -f "$out/WindowsInput.dll" ]]; then
    exit 0
  fi
fi
mcs -nologo -optimize+ -target:library -out:"$out/PluginApi.dll" \
  -r:System.Drawing -r:System.Web.Extensions -r:System.Net.Http "$src"/PluginApi/*.cs
mcs -nologo -optimize+ -target:exe -out:"$out/LoupedeckHost.exe" \
  -r:"$out/PluginApi.dll" "$src"/LoupedeckHost/*.cs
mcs -nologo -optimize+ -target:library -out:"$out/LoupedeckShared.dll" "$src"/shims/LoupedeckShared/*.cs
mcs -nologo -optimize+ -target:library -out:"$out/WindowsInput.dll" \
  -r:"$out/PluginApi.dll" "$src"/shims/WindowsInput/*.cs
mcs -nologo -optimize+ -target:library -out:"$out/AudioSwitcher.AudioApi.dll" \
  "$src"/shims/AudioSwitcher.AudioApi/*.cs
mcs -nologo -optimize+ -target:library -out:"$out/AudioSwitcher.AudioApi.CoreAudio.dll" \
  -r:"$out/PluginApi.dll" -r:"$out/AudioSwitcher.AudioApi.dll" \
  "$src"/shims/AudioSwitcher.AudioApi.CoreAudio/*.cs
ensure_shared
