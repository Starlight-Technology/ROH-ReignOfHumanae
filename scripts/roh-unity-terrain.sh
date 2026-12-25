#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
project=src/Unity/ReignOfHumanae.Unity
version=$(awk '/^m_EditorVersion:/{print $2}' "$project/ProjectSettings/ProjectVersion.txt")
editor=${UNITY:-"$HOME/Unity/Hub/Editor/$version/Editor/Unity"}
work=$(mktemp -d "${TMPDIR:-/tmp}/roh-terrain-playmode.XXXXXXXX")
echo "Unity terrain test project and logs: $work"

mkdir -p "$work/Assets/Runtime" "$work/Assets/Tests" "$work/Packages" "$work/ProjectSettings"
cp "$project/ProjectSettings/ProjectVersion.txt" "$work/ProjectSettings/"
cp src/Unity/ROH.WorldBuilder/Runtime/UnityTerrainPatchApplier.cs "$work/Assets/Runtime/"
cp src/Unity/Tests/TerrainPatchPlayModeTests.cs "$work/Assets/Tests/"
echo '{"name":"ROH.WorldBuilder.TerrainTestRuntime"}' > "$work/Assets/Runtime/ROH.WorldBuilder.TerrainTestRuntime.asmdef"
echo '{"name":"ROH.TerrainTests","references":["ROH.WorldBuilder.TerrainTestRuntime"],"optionalUnityReferences":["TestAssemblies"]}' > "$work/Assets/Tests/ROH.TerrainTests.asmdef"
python3 - "$project/Packages/packages-lock.json" "$work/Packages/manifest.json" <<'PY'
import json, sys
with open(sys.argv[1]) as source:
    packages = json.load(source)["dependencies"]
with open(sys.argv[2], "w") as target:
    json.dump({"dependencies": {
        "com.unity.test-framework": packages["com.unity.test-framework"]["version"],
        "com.unity.modules.terrain": "1.0.0",
        "com.unity.modules.terrainphysics": "1.0.0",
        "com.unity.modules.physics": "1.0.0"
    }}, target)
PY
"$editor" -batchmode -nographics -projectPath "$work" -runTests -testPlatform PlayMode \
    -testFilter TerrainPatchPlayModeTests -testResults "$work/results.xml" -logFile "$work/editor.log"
python3 - "$work/results.xml" <<'PY'
import sys, xml.etree.ElementTree as ET
tests = ET.parse(sys.argv[1]).findall(".//test-case")
if len(tests) < 2 or any(t.get("result") != "Passed" for t in tests):
    sys.exit("Missing or unsuccessful PlayMode tests")
print(f"Terrain PlayMode passed {len(tests)}/{len(tests)}")
PY