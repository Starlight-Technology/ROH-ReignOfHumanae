# ROH World Builder

Reusable Unity Package Manager package for authoring deterministic, expandable world regions. It lives outside the game project so it can be installed by other Unity projects.

## Install in another project

Add a local package dependency to that project's `Packages/manifest.json`:

```json
{
  "dependencies": {
    "com.starlight.roh-world-builder": "file:../ROH-ReignOfHumanae/src/Unity/ROH.WorldBuilder"
  }
}
```

For a Git installation, use the repository URL and package path:

```json
"com.starlight.roh-world-builder": "https://github.com/Starlight-Technology/ROH-ReignOfHumanae.git?path=src/Unity/ROH.WorldBuilder"
```

The package depends on Unity AI Navigation for NavMesh building and path queries.

## First workflow

1. Install the package and its dependency through Package Manager. The game project in this repository already uses the local package path.
2. Create a `ROH/World Builder/Profile` asset. Choose a preset such as **MountainDesert**, **RiverForest**, **TropicalRainforest**, **Wetlands**, **Alpine**, **Tundra**, **Savanna**, **Volcanic**, **Canyon**, **Islands**, or **Archipelago**, then assign Terrain Layers and optional vegetation prefabs to each biome. Preset application reuses matching biome assignments and otherwise carries forward an existing Terrain Layer so the profile remains usable.
3. Create a `ROH/World Builder/Region` asset and assign the profile.
4. Set the world origin, first chunk coordinate, and chunk counts. Increase the coordinate range to extend the generated area; the seed and world coordinates keep shared borders repeatable.
5. Open **Tools > ROH World Builder > Open Window**. Choose Box, Sphere, or Cylinder under **Scene region shape**, then use **Draw shape in Scene View** and drag across the terrain. Move or resize the shape with its Scene View handles. The Scene View shows the pointer's global XYZ position. **Draw polygon** remains available for custom outlines. Add selected Terrain objects using **Add selected Terrain objects**; only those targets are completed. Region and terrain selection are independent, so a shape can select a subarea of a larger Terrain.
6. Optionally set river centerlines, cave tunnel centerlines, and path test start/goal positions. Island presets use the profile's island center and radius; **Set island center from region** places the center at the region bounds' midpoint. Set a project-specific water material to show generated rivers, lakes, and ponds.
7. Use **Generate region chunks** to create new tiles, or **Complete selected existing terrain** to work on the selected map. Completion clones and assigns TerrainData assets, preserving the source asset and blending changes inside the configured mask.
8. Use either path validation button to report complete, partial, or unreachable routes on the generated or existing NavMesh.

## Current generation behavior

- Chunk heights are sampled from seeded, world-coordinate noise, so neighboring chunks share border samples.
- Biome Terrain Layers are selected from temperature, moisture, elevation, and slope suitability.
- Biome texture output is a Terrain alphamap painted from assigned Terrain Layers; it does not synthesize new albedo/normal source images.
- Tree prefabs are placed as deterministic Terrain tree instances and filtered by biome and slope.
- River polylines can be authored directly; the water amount also seeds downhill river paths and basin lakes per four-by-four chunk area. Channels and basins are carved before water surfaces are added.
- Island and archipelago landforms use a noise-modulated shoreline and generate an ocean surface; atolls form a raised ring around a low center. Archipelago island centers are deterministic from the world seed and coordinates. A drawn polygon clips the ocean surface to the selected area.
- Cave polylines can be authored directly; cave amount and biome cave weights seed connected three-entrance cave systems per two-by-two chunk area. Terrain holes, tunnel meshes, colliders, and walkable floor meshes are generated for entrances and NavMesh collection. For authored tunnels, place each surface entrance centerline about `0.82 × radius` above the terrain so the generated floor meets ground level.
- Cave and water materials are optional profile fields so projects can provide shaders for their render pipeline.
- Chunk coordinates can be extended as needed, and can be aligned beside existing Terrain tiles by matching origin and chunk size. A single generation call currently creates the configured rectangle synchronously; very large worlds should be generated in smaller regions until incremental background chunk generation is added. Unity scene transforms use single-precision coordinates, so very distant worlds will eventually need floating-origin or chunk-local coordinate support.
- For newly created chunks, a polygon or primitive shape selects which whole chunks to generate; edge chunks are not clipped to the shape. Completing selected existing terrains uses a per-sample shape mask and boundary blend.

## Compatibility

The package declares Unity 6000.6 as its minimum editor version and targets the public Terrain and AI Navigation APIs. Test package and third-party asset compatibility in the target project's Editor version before adopting a new Unity release.
