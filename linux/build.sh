#!/usr/bin/env bash
# Build the self-contained Linux x64 tarball.
# Output: dist/CuktechTray-<version>-linux-x64.tar.gz
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
proj="$root/src/CuktechTrayLinux/CuktechTrayLinux.csproj"
version="$(sed -n 's/.*<Version>\([^<]*\)<\/Version>.*/\1/p' "$proj" | head -1)"
name="CuktechTray-${version}-linux-x64"
stage="$(mktemp -d)"
out="$root/dist/linux-x64"

cleanup() { rm -rf "$stage"; }
trap cleanup EXIT

dotnet publish "$proj" -c Release -r linux-x64 --self-contained true -o "$out"
mkdir -p "$stage/$name"
# settings.json / logs stay on the machine that ran a test, they are not part of the package.
tar -C "$out" \
  --exclude settings.json \
  --exclude session.json \
  --exclude logs \
  -cf - . | tar -C "$stage/$name" -xf -
cp "$root/linux/README.md" "$stage/$name/README.md"
chmod +x "$stage/$name/CuktechTray"
mkdir -p "$root/dist"
tar -C "$stage" -czf "$root/dist/${name}.tar.gz" "$name"
echo "wrote $root/dist/${name}.tar.gz"
ls -lh "$root/dist/${name}.tar.gz"
