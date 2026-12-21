#!/usr/bin/env bash
set -euo pipefail

version="$1"
pkgrel="$2"
output_dir="$3"

if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo "Invalid version: $version" >&2
    exit 1
fi
if [[ ! "$pkgrel" =~ ^[1-9][0-9]*$ ]]; then
    echo "Invalid pkgrel: $pkgrel" >&2
    exit 1
fi

template_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
mkdir -p "$output_dir"
sed -e "s/@PKGVER@/$version/" -e "s/@PKGREL@/$pkgrel/" "$template_dir/PKGBUILD" > "$output_dir/PKGBUILD"

cd "$output_dir"
updpkgsums
makepkg --printsrcinfo > .SRCINFO
