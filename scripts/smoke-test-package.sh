#!/usr/bin/env bash
set -euo pipefail

package_dir="$(realpath "${1:?Pass the directory containing the packed SDK}")"
repo="$(git -C "$(dirname "$0")" rev-parse --show-toplevel)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

version="$(python3 - "$package_dir" "$(git -C "$repo" rev-parse HEAD)" <<'PY'
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from zipfile import ZipFile

directory = Path(sys.argv[1])
packages = list(directory.glob("*.nupkg"))
if len(packages) != 1:
    raise SystemExit("Expected exactly one SDK package")

with ZipFile(packages[0]) as package:
    metadata = ET.fromstring(package.read("PayBridge.SDK.nuspec")).find("{*}metadata")
    version = metadata.findtext("{*}version")
    licence = metadata.find("{*}license")
    repository = metadata.find("{*}repository")
    if metadata.findtext("{*}id") != "PayBridge.SDK" or not version:
        raise SystemExit("Unexpected package identity")
    if licence is None or licence.get("type") != "expression" or licence.text != "MIT":
        raise SystemExit("Missing MIT licence metadata")
    if repository is None or repository.get("commit") != sys.argv[2]:
        raise SystemExit("Package repository commit does not match checkout")
    readme = metadata.findtext("{*}readme")
    required = {readme, "lib/net10.0/PayBridge.SDK.dll", "lib/net10.0/PayBridge.SDK.xml"}
    if not required.issubset(package.namelist()):
        raise SystemExit("Package is missing its README, assembly or XML documentation")

with ZipFile(directory / f"PayBridge.SDK.{version}.snupkg") as symbols:
    if "lib/net10.0/PayBridge.SDK.pdb" not in symbols.namelist():
        raise SystemExit("Symbol package is missing its portable PDB")
print(version)
PY
)"

mkdir -p "$work/app" "$work/feed"
cp "$repo"/examples/NuGetQuickstart/{NuGetQuickstart.csproj,Program.cs} "$work/app/"
cp "$package_dir"/*.nupkg "$work/feed/"
cd "$work"
cat > online.config <<'CONFIG'
<configuration>
  <packageSources>
    <clear />
    <add key="packed" value="./feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="packed"><package pattern="PayBridge.SDK" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
CONFIG

cat > offline.config <<'CONFIG'
<configuration>
  <packageSources>
    <clear />
    <add key="packed" value="./feed" />
  </packageSources>
</configuration>
CONFIG

app=app/NuGetQuickstart.csproj
dotnet restore "$app" --configfile online.config --packages "$work/downloads" \
  -p:PayBridgePackageVersion="$version"

# Confirm a clean restore from the local feed, with the SDK pinned to the supplied archive.
find downloads -name '*.nupkg' ! -ipath 'downloads/paybridge.sdk/*' \
  -exec cp -t "$work/feed" {} +
dotnet restore "$app" --configfile offline.config --packages "$work/offline-packages" \
  --force --no-http-cache -p:NuGetAudit=false -p:PayBridgePackageVersion="$version"
dotnet build "$app" --configuration Release --no-restore -p:PayBridgePackageVersion="$version"
dotnet run --project "$app" --configuration Release --no-build -p:PayBridgePackageVersion="$version" -- --smoke
