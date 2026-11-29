#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")/.."
case "$(uname -s)/$(uname -m)" in
  Linux/x86_64) rid=linux-x64 ;;
  Linux/aarch64) rid=linux-arm64 ;;
  *) echo "Build this package on Linux x86-64 or ARM64." >&2; exit 2 ;;
esac

mkdir -p dist
staging=$(mktemp -d "$PWD/dist/.linux-package.XXXXXX")
trap 'rm -rf "$staging"' EXIT
mkdir -p "$staging/desktop" "$staging/helper"

cc -std=c11 -Wall -Wextra -Werror -O2 $(pkg-config --cflags libpcap) \
  src/CubeRadar.Capture.Linux/capture.c -o "$staging/helper/cuberadar-capture" $(pkg-config --libs libpcap)
dotnet publish src/CubeRadar.Cli/CubeRadar.Cli.csproj -c Release -f net10.0 -r "$rid" \
  --self-contained true --output "$staging/desktop"

cp LICENSE docs/LINUX.md "$staging"
tar -C "$staging" -czf "$staging/CubeRadar-$rid.tar.gz" LICENSE LINUX.md desktop helper
chmod 0644 "$staging/CubeRadar-$rid.tar.gz"
mv "$staging/CubeRadar-$rid.tar.gz" dist/
echo "dist/CubeRadar-$rid.tar.gz"
