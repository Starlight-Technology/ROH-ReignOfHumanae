using System.Collections.Generic;
using UnityEngine;

namespace ROH.WorldBuilder
{
    [DisallowMultipleComponent]
    public sealed class GeneratedWorldMarker : MonoBehaviour
    {
        public WorldRegion region;
        public string generationId;
        public bool overlayRoot;
        public bool generatedChunkRoot;
        public TerrainData originalTerrainData;
        public List<Terrain> overlayTerrains = new();
    }
}
