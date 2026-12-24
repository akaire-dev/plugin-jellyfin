#!/bin/sh
# Builds what a GitHub release holds, from build.yaml: the plugin as Jellyfin installs it (a zip
# with the dll, its banner and meta.json) and manifest.json, the plugin repository people add to
# Jellyfin.
# The manifest names the zip in the release of its version: 0.1.0.0 is tagged v0.1.0.
set -eu
cd "$(dirname "$0")"
field() { sed -n "s/^$1: \"\(.*\)\"/\1/p" build.yaml; }
version=$(field version)
repo=https://github.com/akaire-dev/plugin-jellyfin
zip="akaire_$version.zip"
stage=$(mktemp -d)
trap 'rm -rf "$stage"' EXIT

dotnet publish Jellyfin.Plugin.Akaire -c Release -o "$stage/bin" -p:Version="$version" --nologo -v quiet

jq -n \
	--arg name "$(field name)" --arg guid "$(field guid)" --arg owner "$(field owner)" \
	--arg category "$(field category)" --arg overview "$(field overview)" \
	--arg description "$(field description)" \
	'{$guid, $name, $description, $overview, $owner, $category}' > "$stage/about.json"

mkdir "$stage/zip"
cp "$stage/bin/Jellyfin.Plugin.Akaire.dll" banner.png "$stage/zip/"
jq --arg version "$version" --arg targetAbi "$(field targetAbi)" \
	'. + {$version, $targetAbi, status: "Active", autoUpdate: true, imagePath: "banner.png"}' "$stage/about.json" > "$stage/zip/meta.json"

rm -rf dist
mkdir dist
(cd "$stage/zip" && zip -q - Jellyfin.Plugin.Akaire.dll banner.png meta.json) > "dist/$zip"

# Jellyfin checks the zip against its MD5.
jq --arg version "$version" --arg targetAbi "$(field targetAbi)" \
	--arg changelog "$(sed -n '/^changelog:/,$ s/^  //p' build.yaml)" \
	--arg imageUrl "https://raw.githubusercontent.com/akaire-dev/plugin-jellyfin/HEAD/banner.png" \
	--arg sourceUrl "$repo/releases/download/v${version%.0}/$zip" \
	--arg checksum "$(md5sum "dist/$zip" | cut -d ' ' -f 1)" \
	--arg timestamp "$(date -u +%Y-%m-%dT%H:%M:%SZ)" \
	'[. + {$imageUrl, versions: [{$version, $changelog, $targetAbi, $sourceUrl, $checksum, $timestamp}]}]' \
	"$stage/about.json" > dist/manifest.json

echo "dist/$zip"
echo dist/manifest.json
