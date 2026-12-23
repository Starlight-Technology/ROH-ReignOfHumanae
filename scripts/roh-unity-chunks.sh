#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
project=src/Unity/ReignOfHumanae.Unity
version=$(awk '/^m_EditorVersion:/{print $2}' "$project/ProjectSettings/ProjectVersion.txt")
editor=${UNITY:-"$HOME/Unity/Hub/Editor/$version/Editor/Unity"}
work=$(mktemp -d "${TMPDIR:-/tmp}/roh-chunk-playmode.XXXXXXXX")
echo "Unity chunk test project and logs: $work"

# Compile the actual runtime sources in a disposable project without any game scenes or third-party assets.
mkdir -p "$work/Assets/Runtime" "$work/Assets/Tests" "$work/Packages" "$work/ProjectSettings"
cp "$project/ProjectSettings/ProjectVersion.txt" "$work/ProjectSettings/"
cp "$project"/Assets/_ROH/World/{ChunkClientSession,ChunkInterest,ChunkPrefabLoader,ChunkStreamer,UnityChunkPrefabs}.cs "$work/Assets/Runtime/"
cp src/Unity/Tests/ChunkPrefabPlayModeTests.cs "$work/Assets/Tests/"
echo '{"name":"ROH.ChunkRuntime"}' > "$work/Assets/Runtime/ROH.ChunkRuntime.asmdef"
echo '{"name":"ROH.ChunkTests","references":["ROH.ChunkRuntime"],"optionalUnityReferences":["TestAssemblies"]}' > "$work/Assets/Tests/ROH.ChunkTests.asmdef"
python3 - "$project/Packages/packages-lock.json" "$work/Packages/manifest.json" <<'PY'
import json, sys
with open(sys.argv[1]) as source:
    packages = json.load(source)["dependencies"]
with open(sys.argv[2], "w") as target:
    json.dump({"dependencies": {name: packages[name]["version"] for name in
              ("com.unity.test-framework", "com.unity.modules.physics")}}, target)
PY
"$editor" -batchmode -nographics -projectPath "$work" -runTests -testPlatform PlayMode \
    -testFilter ChunkPrefabPlayModeTests -testResults "$work/results.xml" -logFile "$work/editor.log"
python3 - "$work/results.xml" <<'PY'
import sys, xml.etree.ElementTree as ET
tests = ET.parse(sys.argv[1]).findall(".//test-case")
if len(tests) < 2 or any(t.get("result") != "Passed" for t in tests):
    sys.exit("Missing or unsuccessful PlayMode tests")
print(f"PlayMode passed {len(tests)}/{len(tests)}")
PY
