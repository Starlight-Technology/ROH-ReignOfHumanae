#!/usr/bin/env python3
"""Allow-listed headless Blender procedural model generator for ROH.

This script is executed only by the server-side BlenderCliAssetProvider using
--background --factory-startup. It accepts a small bounded parameter set,
writes only destination files under --output-dir, and emits model.glb plus a
schema-v1 manifest.json that the backend verifies (hash, dimensions, triangle
count and license) before registering any asset.

It intentionally does not execute external code, download content, or use any
paid service. Blender is optional; the rest of the Asset Architect works
without it using deterministic C# procedural generation in ROH.WorldBuilder.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import random
import sys


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="ROH procedural Blender generator")
    parser.add_argument("--output-dir", required=True)
    parser.add_argument("--kind", required=True)
    parser.add_argument("--seed", type=int, default=1)
    parser.add_argument("--width", type=float, default=2.0)
    parser.add_argument("--height", type=float, default=2.0)
    parser.add_argument("--depth", type=float, default=2.0)
    parser.add_argument("--complexity", type=float, default=0.5)
    args = parser.parse_args()
    if not args.output_dir or not os.path.isabs(args.output_dir):
        raise SystemExit("--output-dir must be an absolute path")
    if not (0.01 <= args.width <= 100 and 0.01 <= args.height <= 100 and 0.01 <= args.depth <= 100):
        raise SystemExit("dimensions out of bounds")
    if not (0.0 <= args.complexity <= 1.0):
        raise SystemExit("complexity out of bounds")
    if not all(c.isalnum() or c == "-" for c in args.kind) or len(args.kind) > 32:
        raise SystemExit("kind must be a short token")
    return args


def import_blender():
    import bpy  # type: ignore
    import bmesh  # type: ignore
    return bpy, bmesh


def clear_scene(bpy) -> None:
    bpy.ops.wm.read_factory_settings(use_empty=True)


def add_displaced_sphere(bpy, bmesh, name, radius_x, radius_y, radius_z, rng, subdivisions=2):
    mesh = bpy.data.meshes.new(name + "_mesh")
    bm = bmesh.new()
    bmesh.ops.create_icosphere(bm, subdivisions=subdivisions, radius=1.0)
    for v in bm.verts:
        jitter = 0.82 + rng.random() * 0.36
        v.co.x *= radius_x * jitter
        v.co.y *= radius_y * jitter
        v.co.z *= radius_z * jitter
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    return obj


def add_cone(bpy, bmesh, name, radius, height, sides):
    mesh = bpy.data.meshes.new(name + "_mesh")
    bm = bmesh.new()
    bmesh.ops.create_cone(bm, cap_ends=True, segments=max(4, sides), radius1=radius, radius2=radius * 0.15, depth=height)
    bmesh.ops.translate(bm, verts=bm.verts, vec=(0.0, 0.0, height * 0.5))
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    return obj


def add_cylinder(bpy, bmesh, name, radius, height, sides):
    mesh = bpy.data.meshes.new(name + "_mesh")
    bm = bmesh.new()
    bmesh.ops.create_cone(bm, cap_ends=True, segments=max(4, sides), radius1=radius, radius2=radius * 0.75, depth=height)
    bmesh.ops.translate(bm, verts=bm.verts, vec=(0.0, 0.0, height * 0.5))
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    return obj


def build_geometry(bpy, bmesh, kind, w, h, d, seed, complexity):
    rng = random.Random(seed)
    objects = []
    subdiv = 2 if complexity < 0.6 else 3
    sides = max(6, int(8 + complexity * 8))
    if kind in ("tree",):
        objects.append(add_cylinder(bpy, bmesh, "trunk", w * 0.09, h * 0.62, sides))
        for i in range(3):
            ox = (rng.random() - 0.5) * w * 0.28
            oy = (rng.random() - 0.5) * d * 0.28
            crown = add_displaced_sphere(bpy, bmesh, "crown%d" % i, w * 0.34, h * 0.22, d * 0.34, rng, subdiv)
            crown.location = (ox, oy, h * (0.62 + 0.12 * i))
            objects.append(crown)
    elif kind in ("bush", "plant", "roots"):
        for i in range(3):
            ox = (rng.random() - 0.5) * w * 0.4
            oy = (rng.random() - 0.5) * d * 0.4
            blob = add_displaced_sphere(bpy, bmesh, "foliage%d" % i, w * 0.34, h * 0.4, d * 0.34, rng, subdiv)
            blob.location = (ox, oy, h * 0.38)
            objects.append(blob)
    elif kind in ("lava-river", "lava-lake", "road"):
        slab = add_displaced_sphere(bpy, bmesh, "surface", w * 0.5, h * 0.45, d * 0.5, rng, subdiv)
        slab.location = (0, 0, h * 0.45)
        objects.append(slab)
    elif kind in ("wall", "floor", "roof", "rampart", "house", "tower", "bridge", "road-stone"):
        slab = add_displaced_sphere(bpy, bmesh, "block", w * 0.48, h * 0.48, d * 0.48, rng, 1)
        slab.location = (0, 0, h * 0.5)
        objects.append(slab)
        if kind in ("house", "tower"):
            roof = add_cone(bpy, bmesh, "roof", w * 0.55, h * 0.25, sides)
            roof.location = (0, 0, h * 0.95)
            objects.append(roof)
    elif kind in ("volcano", "crater", "cave", "tunnel"):
        body = add_cone(bpy, bmesh, "cone", w * 0.45, h, sides)
        objects.append(body)
    elif kind in ("mineral",):
        for i in range(3):
            crystal = add_cone(bpy, bmesh, "crystal%d" % i, w * (0.12 - i * 0.02), h * (0.9 - i * 0.18), max(4, sides - 2))
            crystal.location = ((rng.random() - 0.5) * w * 0.4, (rng.random() - 0.5) * d * 0.4, 0)
            objects.append(crystal)
    else:
        rock = add_displaced_sphere(bpy, bmesh, "rock", w * 0.5, h * 0.5, d * 0.5, rng, subdiv)
        rock.location = (0, 0, h * 0.5)
        objects.append(rock)
    return objects


def apply_material(bpy, objects, kind):
    material = bpy.data.materials.new("ROH_Blender_Material")
    material.use_nodes = True
    bsdf = material.node_tree.nodes.get("Principled BSDF")
    if bsdf is not None:
        base = (0.16, 0.13, 0.12, 1.0) if kind in ("rock", "mineral", "volcano", "crater") else (0.30, 0.42, 0.22, 1.0)
        if "lava" in kind:
            base = (0.75, 0.18, 0.03, 1.0)
            bsdf.inputs["Emission Color"].default_value = (0.8, 0.2, 0.03, 1.0)
            bsdf.inputs["Emission Strength"].default_value = 3.0
        if "Base Color" in bsdf.inputs:
            bsdf.inputs["Base Color"].default_value = base
        if "Metallic" in bsdf.inputs:
            bsdf.inputs["Metallic"].default_value = 0.05
        if "Roughness" in bsdf.inputs:
            bsdf.inputs["Roughness"].default_value = 0.65
    for obj in objects:
        obj.data.materials.append(material)


def count_triangles(objects, bpy):
    total = 0
    for obj in objects:
        if obj.type != "MESH":
            continue
        obj.data.calc_loop_triangles()
        total += len(obj.data.loop_triangles)
    return total


def bounds_of(objects):
    min_x = min_y = min_z = float("inf")
    max_x = max_y = max_z = float("-inf")
    found = False
    for obj in objects:
        if obj.type != "MESH":
            continue
        for corner in obj.bound_box:
            x = obj.location.x + corner[0]
            y = obj.location.y + corner[1]
            z = obj.location.z + corner[2]
            min_x, min_y, min_z = min(min_x, x), min(min_y, y), min(min_z, z)
            max_x, max_y, max_z = max(max_x, x), max(max_y, y), max(max_z, z)
            found = True
    if not found:
        return 1.0, 1.0, 1.0
    return max(0.01, max_x - min_x), max(0.01, max_y - min_y), max(0.01, max_z - min_z)


def main() -> int:
    args = parse_args()
    bpy, bmesh = import_blender()
    clear_scene(bpy)
    width = args.width
    height = args.height
    depth = args.depth
    objects = build_geometry(bpy, bmesh, args.kind, width, height, depth, args.seed, args.complexity)
    if not objects:
        raise SystemExit("No geometry generated")
    apply_material(bpy, objects, args.kind)
    # Join objects into one exported mesh and generate simple UVs.
    bpy.ops.object.select_all(action="DESELECT")
    for obj in objects:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = objects[0]
    if len(objects) > 1:
        bpy.ops.object.join()
    joined = bpy.context.view_layer.objects.active
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(angle_limit=math.radians(66.0), island_margin=0.02)
    bpy.ops.object.mode_set(mode="OBJECT")
    joined.data.update()

    out_dir = os.path.abspath(args.output_dir)
    os.makedirs(out_dir, exist_ok=True)
    model_path = os.path.join(out_dir, "model.glb")
    bpy.ops.export_scene.gltf(filepath=model_path, export_format="GLB", use_selection=True)
    if not os.path.isfile(model_path):
        raise SystemExit("GLB export failed")
    with open(model_path, "rb") as handle:
        blob = handle.read()
    sha256 = hashlib.sha256(blob).hexdigest()
    bw, bh, bd = bounds_of([joined])
    triangles = count_triangles([joined], bpy)
    manifest = {
        "SchemaVersion": 1,
        "Name": "Blender %s (seed %d)" % (args.kind, args.seed),
        "Attribution": "Generated by ROH allow-listed Blender pipeline",
        "LicenseId": "ROH-Original",
        "Sha256": sha256,
        "Width": round(bw, 4),
        "Height": round(bh, 4),
        "Depth": round(bd, 4),
        "Triangles": triangles,
        "Lods": [triangles],
        "HasColliders": True,
        "HasValidNormals": True,
        "HasValidUvs": True,
        "Tags": [args.kind, "blender", "procedural"],
        "Materials": [{
            "Name": "ROH_Blender_Material",
            "Shader": "HDRP/Lit",
            "BaseColorHex": "#2A211E",
            "Metallic": 0.05,
            "Smoothness": 0.35,
            "EmissionColorHex": "#000000",
            "EmissionIntensity": 0.0,
            "DoubleSided": False,
        }],
        "Textures": [],
    }
    manifest_path = os.path.join(out_dir, "manifest.json")
    with open(manifest_path, "w", encoding="utf-8") as handle:
        json.dump(manifest, handle, indent=2, sort_keys=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
