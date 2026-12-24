#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
project=src/Unity/ReignOfHumanae.Unity
version=$(awk '/^m_EditorVersion:/{print $2}' "$project/ProjectSettings/ProjectVersion.txt")
editor=${UNITY:-"$HOME/Unity/Hub/Editor/$version/Editor/Unity"}
work=$(mktemp -d "${TMPDIR:-/tmp}/roh-asset-architect-unity.XXXXXXXX")
echo "Unity Asset Architect compile/generation project: $work"

mkdir -p "$work/Assets/Runtime/Core" "$work/Assets/Editor" "$work/Packages" "$work/ProjectSettings"
cp "$project/ProjectSettings/ProjectVersion.txt" "$work/ProjectSettings/"
cp src/Unity/ROH.WorldBuilder/Runtime/Core/*.cs "$work/Assets/Runtime/Core/"
cp src/Unity/ROH.WorldBuilder/Runtime/AssetBundleDistributionClient.cs "$work/Assets/Runtime/"
cp src/Unity/ROH.WorldBuilder/Editor/AssetArchitectEditorBridge.cs "$work/Assets/Editor/"
echo '{"name":"ROH.WorldBuilder.Runtime","rootNamespace":"ROH.WorldBuilder","autoReferenced":true}' \
    > "$work/Assets/Runtime/ROH.WorldBuilder.Runtime.asmdef"
echo '{"name":"ROH.WorldBuilder.Editor","rootNamespace":"ROH.WorldBuilder.Editor","references":["ROH.WorldBuilder.Runtime"],"includePlatforms":["Editor"],"autoReferenced":true}' \
    > "$work/Assets/Editor/ROH.WorldBuilder.Editor.asmdef"
cat > "$work/Packages/manifest.json" <<'JSON'
{"dependencies":{"com.unity.modules.assetbundle":"1.0.0","com.unity.modules.unitywebrequest":"1.0.0"}}
JSON

run_unity() {
    "$editor" -batchmode -nographics -quit -projectPath "$work" \
        -executeMethod ROH.WorldBuilder.Editor.AssetArchitectEditorBridge.ExecuteFromCommandLine \
        "$@" -logFile "$work/editor.log" || { tail -160 "$work/editor.log"; exit 1; }
}

run_unity -rohAssetAction asset.generateProcedural -rohKind rock -rohSeed 7 \
    -rohBiome volcanic -rohRace demon -rohStyle obsidian-fortress \
    -rohWidth 2.4 -rohHeight 1.8 -rohDepth 2.2 -rohLods 2 -rohTextureResolution 32 \
    -rohOutput "$work/rock-summary.json"
run_unity -rohAssetAction asset.generateProcedural -rohKind ground-material -rohSeed 9 \
    -rohBiome volcanic -rohRace demon -rohStyle obsidian-fortress \
    -rohWidth 8 -rohHeight 0.05 -rohDepth 8 -rohLods 2 -rohTextureResolution 32 \
    -rohOutput "$work/ground-summary.json"

run_unity -rohAssetAction asset.buildBundles -rohPlatform Linux64 \
    -rohBundleFolder "AssetBundles/linux64" -rohOutput "$work/bundle-summary.json"

python3 - "$work" <<'PY'
import hashlib, json, os, shutil, sys
root = sys.argv[1]
bundle_summary = json.load(open(os.path.join(root, "bundle-summary.json")))
assert bundle_summary["action"] == "asset.buildBundles", bundle_summary
assert bundle_summary["bundles"] >= 2, bundle_summary
bundle_manifest = json.load(open(os.path.join(root, bundle_summary["manifestPath"])))
assert bundle_manifest["Platform"] == "linux64", bundle_manifest
assert len(bundle_manifest["Bundles"]) == bundle_summary["bundles"], bundle_manifest
for bundle in bundle_manifest["Bundles"]:
    assert bundle["BundleId"].startswith("bundle-linux64-"), bundle
    assert bundle["BundleHash"] and len(bundle["BundleHash"]) == 64, bundle
    bundle_path = os.path.join(root, "AssetBundles/linux64", bundle["BundleId"] + ".bundle")
    assert os.path.isfile(bundle_path), bundle_path
    assert os.path.getsize(bundle_path) == bundle["ByteSize"], bundle
    digest = hashlib.sha256(open(bundle_path, "rb").read()).hexdigest()
    assert digest == bundle["BundleHash"], (digest, bundle)
print("Built bundles:", [b["BundleId"] for b in bundle_manifest["Bundles"]])
for name, expect_textures in (("rock-summary.json", False), ("ground-summary.json", True)):
    summary = json.load(open(os.path.join(root, name)))
    assert summary["action"] == "asset.generateProcedural", summary
    assert summary["triangles"] > 0, summary
    assert summary["lodCount"] == 2, summary
    assert summary["colliderKind"] not in ("", "None"), summary
    assert summary["addressableAddress"].startswith("assets/procedural/"), summary
    prefab = os.path.join(root, summary["prefabPath"])
    material = os.path.join(root, summary["materialPath"])
    assert os.path.isfile(prefab), prefab
    assert os.path.isfile(material), material
    folder = os.path.join(root, summary["meshFolder"])
    files = os.listdir(folder)
    assert any(n.endswith(".asset") for n in files), files
    pngs = [n for n in files if n.endswith(".png")]
    assert bool(pngs) == expect_textures, (name, pngs)
    if expect_textures:
        assert summary["textureCount"] >= 1, summary
    print(json.dumps(summary))
rock = json.load(open(os.path.join(root, "rock-summary.json")))
source = os.path.join(root, rock["meshFolder"])
shutil.copytree(source, os.path.join(root, "Assets/ScanSource"),
                ignore=shutil.ignore_patterns("*.meta"))
PY

run_unity -rohAssetAction asset.scan -rohScanRoot Assets/ScanSource -rohScanKind prefab \
    -rohOutput "$work/manifest.json"

python3 - "$work/manifest.json" <<'PY'
import json, sys
manifest = json.load(open(sys.argv[1]))
assert manifest["SchemaVersion"] == 1, manifest
assert len(manifest["Entries"]) >= 1, manifest
entry = manifest["Entries"][0]
assert entry["LicenseId"] == "ThirdParty-Unverified", entry
assert entry["RedistributionAllowed"] is False, entry
assert entry["Attribution"], entry
assert entry["Sha256"] and len(entry["Sha256"]) == 64, entry
assert entry["Category"] == "rock", entry
print("Scanned entry:", entry["AssetId"], entry["Category"], entry["Triangles"], entry["LicenseId"])
print("Unity Asset Architect compile, procedural generation and scan passed")
PY
