#!/usr/bin/env python3
"""
Reusable headless Blender 4.0.2 PBR texture atlas & LOD exporter for AltspaceVR (Unity 6 URP).

Features:
- 10 procedural Cycles / Principled-BSDF material presets (limestone, dark_granite,
  brick, terracotta, weathered_steel, brushed_metal, white_oak_bark, foliage,
  curtain_wall_glass, basalt_obsidian).
- Bakes 1024x1024 <name>_BaseColorAO.png (Base Color multiplied by Cycles AO cavity relief
  for Unity URP _BaseMap) and 1024x1024 <name>_MetallicRoughness.png (Unity URP
  _MetallicGlossMap packed as R=metallic, G=metallic, B=metallic, A=smoothness=1-roughness)
  onto clean non-overlapping UV islands (smart_project with island_margin).
- Exports <name>.fbx, <name>_LOD1.fbx (50% decimation preserving UVs/materials), and
  <name>_LOD2.fbx (22% decimation) with 1 BU = 1 m scale, applied transforms, and Unity
  -90 deg X compatibility (axis_forward='-Z', axis_up='Y', apply_scale_options='FBX_SCALE_ALL').
- Strictly zero normal-map textures, bump nodes, or normal-map keywords.
- Headless CPU Cycles only (no GUI operations).

CLI examples:
  blender --background --factory-startup --python blender/scripts/bake_pbr_atlas.py -- \\
    --smoke-test --out-dir /tmp/pbr_atlas_smoke --resolution 1024 --samples 16

  blender --background --factory-startup --python blender/scripts/bake_pbr_atlas.py -- \\
    --preset limestone --name plaza_pier --out-dir /tmp/plaza_out --resolution 1024 --samples 16
"""

import argparse
import json
import math
import os
import sys

try:
    import numpy as np
except ImportError:
    np = None

import bpy
import bmesh
from mathutils import Matrix


DEFAULT_RESOLUTION = 1024
DEFAULT_SAMPLES = 16
DEFAULT_ISLAND_MARGIN = 0.02
DEFAULT_AO_STRENGTH = 0.65
LOD1_RATIO = 0.50
LOD2_RATIO = 0.22


def _clamp01(v):
    return max(0.0, min(1.0, float(v)))


def configure_cpu_cycles(scene, samples=DEFAULT_SAMPLES):
    """Configure headless CPU Cycles rendering and baking for Blender 4.0.2."""
    scene.unit_settings.system = "METRIC"
    scene.unit_settings.scale_length = 1.0
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = max(4, int(samples))
    scene.cycles.use_adaptive_sampling = False
    scene.cycles.use_denoising = False
    scene.render.bake.margin = 4
    scene.render.bake.use_clear = True
    scene.render.bake.use_selected_to_active = False
    scene.render.image_settings.file_format = "PNG"
    scene.render.image_settings.color_mode = "RGBA"
    scene.render.image_settings.color_depth = "8"
    return scene


def _new_material_tree(name):
    existing = bpy.data.materials.get(name)
    if existing is not None:
        mat = existing
    else:
        mat = bpy.data.materials.new(name=name)
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    out.location = (600, 0)
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.location = (280, 0)
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    return mat, nt, bsdf, out


def _add_object_coords(nt, scale=(1.0, 1.0, 1.0), seed=0.0):
    texcoord = nt.nodes.new("ShaderNodeTexCoord")
    texcoord.location = (-900, 0)
    mapping = nt.nodes.new("ShaderNodeMapping")
    mapping.location = (-700, 0)
    mapping.inputs["Location"].default_value = (seed * 13.7, seed * 7.3, seed * 3.1)
    mapping.inputs["Scale"].default_value = scale
    nt.links.new(texcoord.outputs["Object"], mapping.inputs["Vector"])
    return mapping.outputs["Vector"]


def _add_noise_ramp(nt, vec_socket, scale, detail, roughness, color_a, color_b, loc=(-300, 0)):
    noise = nt.nodes.new("ShaderNodeTexNoise")
    noise.location = (loc[0] - 200, loc[1])
    noise.inputs["Scale"].default_value = scale
    noise.inputs["Detail"].default_value = detail
    noise.inputs["Roughness"].default_value = roughness
    nt.links.new(vec_socket, noise.inputs["Vector"])

    ramp = nt.nodes.new("ShaderNodeValToRGB")
    ramp.location = loc
    ramp.color_ramp.elements[0].position = 0.25
    ramp.color_ramp.elements[0].color = (color_a[0], color_a[1], color_a[2], 1.0)
    ramp.color_ramp.elements[1].position = 0.78
    ramp.color_ramp.elements[1].color = (color_b[0], color_b[1], color_b[2], 1.0)
    nt.links.new(noise.outputs["Fac"], ramp.inputs["Fac"])
    return noise, ramp


def _add_scalar_range(nt, fac_socket, out_min, out_max, loc=(-60, -240)):
    mr = nt.nodes.new("ShaderNodeMapRange")
    mr.location = loc
    mr.clamp = True
    mr.inputs["From Min"].default_value = 0.25
    mr.inputs["From Max"].default_value = 0.78
    mr.inputs["To Min"].default_value = out_min
    mr.inputs["To Max"].default_value = out_max
    nt.links.new(fac_socket, mr.inputs["Value"])
    return mr.outputs["Result"]


def make_limestone_material(name="Mat_Limestone", seed=0.0):
    mat, nt, bsdf, _ = _new_material_tree(name)
    vec = _add_object_coords(nt, scale=(1.5, 1.5, 3.0), seed=seed)
    noise, ramp = _add_noise_ramp(
        nt, vec, scale=4.2, detail=6.0, roughness=0.62,
        color_a=(0.56, 0.52, 0.44), color_b=(0.76, 0.72, 0.62), loc=(-220, 120)
    )
    bsdf.inputs["Metallic"].default_value = 0.0
    nt.links.new(ramp.outputs["Color"], bsdf.inputs["Base Color"])
    nt.links.new(_add_scalar_range(nt, noise.outputs["Fac"], 0.68, 0.88), bsdf.inputs["Roughness"])
    return mat


def make_dark_granite_material(name="Mat_DarkGranite", seed=0.0):
    mat, nt, bsdf, _ = _new_material_tree(name)
    vec = _add_object_coords(nt, scale=(2.5, 2.5, 2.5), seed=seed)
    vor = nt.nodes.new("ShaderNodeTexVoronoi")
    vor.location = (-480, 160)
    vor.inputs["Scale"].default_value = 18.0
    nt.links.new(vec, vor.inputs["Vector"])

    vor_ramp = nt.nodes.new("ShaderNodeValToRGB")
    vor_ramp.location = (-220, 320)
    vor_ramp.color_ramp.elements[0].position = 0.15
    vor_ramp.color_ramp.elements[0].color = (0.05, 0.055, 0.06, 1.0)
    vor_ramp.color_ramp.elements[1].position = 0.85
    vor_ramp.color_ramp.elements[1].color = (0.26, 0.27, 0.29, 1.0)
    nt.links.new(vor.outputs["Distance"], vor_ramp.inputs["Fac"])

    noise, ramp = _add_noise_ramp(
        nt, vec, scale=7.5, detail=8.0, roughness=0.70,
        color_a=(0.08, 0.09, 0.10), color_b=(0.24, 0.25, 0.27), loc=(-220, 120)
    )
    mix = nt.nodes.new("ShaderNodeMix")
    mix.data_type = "RGBA"
    mix.location = (40, 120)
    mix.inputs["Factor"].default_value = 0.35
    nt.links.new(ramp.outputs["Color"], mix.inputs["A"])
    nt.links.new(vor_ramp.outputs["Color"], mix.inputs["B"])
    nt.links.new(mix.outputs["Result"], bsdf.inputs["Base Color"])
    bsdf.inputs["Metallic"].default_value = 0.04
    nt.links.new(_add_scalar_range(nt, noise.outputs["Fac"], 0.42, 0.68), bsdf.inputs["Roughness"])
    return mat


def make_brick_material(name="Mat_Brick", seed=0.0):
    mat, nt, bsdf, _ = _new_material_tree(name)
    vec = _add_object_coords(nt, scale=(1.2, 1.2, 1.2), seed=seed)
    brick = nt.nodes.new("ShaderNodeTexBrick")
    brick.location = (-280, 140)
    brick.offset = 0.5
    brick.inputs["Color1"].default_value = (0.42, 0.16, 0.11, 1.0)
    brick.inputs["Color2"].default_value = (0.28, 0.11, 0.08, 1.0)
    brick.inputs["Mortar"].default_value = (0.58, 0.55, 0.49, 1.0)
    brick.inputs["Scale"].default_value = 3.5
    brick.inputs["Mortar Size"].default_value = 0.025
    brick.inputs["Brick Width"].default_value = 0.50
    brick.inputs["Row Height"].default_value = 0.22
    nt.links.new(vec, brick.inputs["Vector"])

    noise, _ = _add_noise_ramp(
        nt, vec, scale=6.0, detail=5.0, roughness=0.65,
        color_a=(0.3, 0.3, 0.3), color_b=(0.7, 0.7, 0.7), loc=(-260, -180)
    )
    nt.links.new(brick.outputs["Color"], bsdf.inputs["Base Color"])
    bsdf.inputs["Metallic"].default_value = 0.0
    nt.links.new(_add_scalar_range(nt, noise.outputs["Fac"], 0.72, 0.92), bsdf.inputs["Roughness"])
    return mat


def make_terracotta_material(name="Mat_Terracotta", seed=0.0):
    mat, nt, bsdf, _ = _new_material_tree(name)
    vec = _add_object_coords(nt, scale=(1.8, 1.8, 1.8), seed=seed)
    noise, ramp = _add_noise_ramp(
        nt, vec, scale=4.8, detail=6.0, roughness=0.64,
        color_a=(0.48, 0.21, 0.12), color_b=(0.68, 0.34, 0.20), loc=(-220, 120)
    )
    nt.links.new(ramp.outputs["Color"], bsdf.inputs["Base Color"])
    bsdf.inputs["Metallic"].default_value = 0.0
    nt.links.new(_add_scalar_range(nt, noise.outputs["Fac"], 0.62, 0.84), bsdf.inputs["Roughness"])
    return mat


def make_weathered_steel_material(name="Mat_WeatheredSteel", seed=0.0):
    mat, nt, bsdf, _ = _new_material_tree(name)
    vec = _add_object_coords(nt, scale=(1.6, 1.6, 1.6), seed=seed)
    noise, _ = _add_noise_ramp(
        nt, vec, scale=5.5, detail=8.0, roughness=0.72,
        color_a=(0.20, 0.22, 0.24), color_b=(0.40, 0.20, 0.11), loc=(-240, 120)
    )
    patina_ramp = nt.nodes.new("ShaderNodeValToRGB")
    patina_ramp.location = (-220, 120)
    patina_ramp.color_ramp.elements[0].position = 0.56
    patina_ramp.color_ramp.elements[0].color = (0.20, 0.22, 0.25, 1.0)
    patina_ramp.color_ramp.elements[1].position = 0.78
    patina_ramp.color_ramp.elements[1].color = (0.39, 0.19, 0.10, 1.0)
    nt.links.new(noise.outputs["Fac"], patina_ramp.inputs["Fac"])

    nt.links.new(patina_ramp.outputs["Color"], bsdf.inputs["Base Color"])
    nt.links.new(_add_scalar_range(nt, noise.outputs["Fac"], 0.88, 0.18, loc=(-60, -100)), bsdf.inputs["Metallic"])
    nt.links.new(_add_scalar_range(nt, noise.outputs["Fac"], 0.36, 0.78, loc=(-60, -280)), bsdf.inputs["Roughness"])
    return mat


def make_brushed_metal_material(name="Mat_BrushedMetal", seed=0.0):
    mat, nt, bsdf, _ = _new_material_tree(name)
    vec = _add_object_coords(nt, scale=(1.5, 18.0, 1.5), seed=seed)
    noise, ramp = _add_noise_ramp(
        nt, vec, scale=6.0, detail=7.0, roughness=0.58,
        color_a=(0.56, 0.58, 0.62), color_b=(0.74, 0.76, 0.80), loc=(-220, 120)
    )
    nt.links.new(ramp.outputs["Color"], bsdf.inputs["Base Color"])
    bsdf.inputs["Metallic"].default_value = 0.94
    nt.links.new(_add_scalar_range(nt, noise.outputs["Fac"], 0.20, 0.38), bsdf.inputs["Roughness"])
    return mat


def make_white_oak_bark_material(name="Mat_WhiteOakBark", seed=0.0):
    mat, nt, bsdf, _ = _new_material_tree(name)
    vec = _add_object_coords(nt, scale=(4.5, 4.5, 0.85), seed=seed)
    wave = nt.nodes.new("ShaderNodeTexWave")
    wave.location = (-480, 160)
    wave.wave_type = "BANDS"
    wave.bands_direction = "X"
    wave.inputs["Scale"].default_value = 3.2
    wave.inputs["Distortion"].default_value = 6.5
    wave.inputs["Detail"].default_value = 5.0
    nt.links.new(vec, wave.inputs["Vector"])

    ramp = nt.nodes.new("ShaderNodeValToRGB")
    ramp.location = (-220, 120)
    ramp.color_ramp.elements[0].position = 0.20
    ramp.color_ramp.elements[0].color = (0.16, 0.14, 0.11, 1.0)
    ramp.color_ramp.elements[1].position = 0.80
    ramp.color_ramp.elements[1].color = (0.37, 0.33, 0.28, 1.0)
    nt.links.new(wave.outputs["Fac"], ramp.inputs["Fac"])

    nt.links.new(ramp.outputs["Color"], bsdf.inputs["Base Color"])
    bsdf.inputs["Metallic"].default_value = 0.0
    nt.links.new(_add_scalar_range(nt, wave.outputs["Fac"], 0.78, 0.95), bsdf.inputs["Roughness"])
    return mat


def make_foliage_material(name="Mat_Foliage", seed=0.0):
    mat, nt, bsdf, _ = _new_material_tree(name)
    vec = _add_object_coords(nt, scale=(3.2, 3.2, 3.2), seed=seed)
    noise, ramp = _add_noise_ramp(
        nt, vec, scale=6.5, detail=6.0, roughness=0.65,
        color_a=(0.11, 0.25, 0.08), color_b=(0.24, 0.42, 0.14), loc=(-220, 120)
    )
    nt.links.new(ramp.outputs["Color"], bsdf.inputs["Base Color"])
    bsdf.inputs["Metallic"].default_value = 0.0
    nt.links.new(_add_scalar_range(nt, noise.outputs["Fac"], 0.55, 0.76), bsdf.inputs["Roughness"])
    return mat


def make_curtain_wall_glass_material(name="Mat_CurtainWallGlass", seed=0.0):
    mat, nt, bsdf, _ = _new_material_tree(name)
    vec = _add_object_coords(nt, scale=(0.6, 0.6, 0.6), seed=seed)
    noise, ramp = _add_noise_ramp(
        nt, vec, scale=2.2, detail=3.0, roughness=0.45,
        color_a=(0.12, 0.22, 0.31), color_b=(0.20, 0.34, 0.44), loc=(-220, 120)
    )
    nt.links.new(ramp.outputs["Color"], bsdf.inputs["Base Color"])
    bsdf.inputs["Metallic"].default_value = 0.12
    nt.links.new(_add_scalar_range(nt, noise.outputs["Fac"], 0.06, 0.14), bsdf.inputs["Roughness"])
    return mat


def make_basalt_obsidian_material(name="Mat_BasaltObsidian", seed=0.0):
    mat, nt, bsdf, _ = _new_material_tree(name)
    vec = _add_object_coords(nt, scale=(2.2, 2.2, 2.2), seed=seed)
    noise, ramp = _add_noise_ramp(
        nt, vec, scale=6.2, detail=7.0, roughness=0.66,
        color_a=(0.03, 0.035, 0.045), color_b=(0.11, 0.12, 0.14), loc=(-220, 120)
    )
    nt.links.new(ramp.outputs["Color"], bsdf.inputs["Base Color"])
    bsdf.inputs["Metallic"].default_value = 0.06
    nt.links.new(_add_scalar_range(nt, noise.outputs["Fac"], 0.18, 0.52), bsdf.inputs["Roughness"])
    return mat


MATERIAL_PRESETS = {
    "limestone": make_limestone_material,
    "dark_granite": make_dark_granite_material,
    "brick": make_brick_material,
    "terracotta": make_terracotta_material,
    "weathered_steel": make_weathered_steel_material,
    "brushed_metal": make_brushed_metal_material,
    "white_oak_bark": make_white_oak_bark_material,
    "foliage": make_foliage_material,
    "curtain_wall_glass": make_curtain_wall_glass_material,
    "basalt_obsidian": make_basalt_obsidian_material,
}


def create_procedural_material(preset, name=None, seed=0.0):
    key = preset.strip().lower().replace("-", "_").replace(" ", "_")
    if key not in MATERIAL_PRESETS:
        raise ValueError(f"Unknown material preset '{preset}'. Valid: {sorted(MATERIAL_PRESETS.keys())}")
    mat_name = name if name else f"Mat_{key}"
    return MATERIAL_PRESETS[key](name=mat_name, seed=seed)


def prepare_non_overlapping_uvs(mesh_objs, island_margin=DEFAULT_ISLAND_MARGIN):
    """Apply rotation/scale and unwrap clean non-overlapping UV islands across mesh_objs."""
    meshes = [o for o in mesh_objs if o.type == "MESH" and o.data is not None]
    if not meshes:
        raise ValueError("prepare_non_overlapping_uvs requires at least one mesh object.")

    bpy.ops.object.select_all(action="DESELECT")
    for obj in meshes:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = meshes[0]
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)

    for obj in meshes:
        if len(obj.data.uv_layers) == 0:
            obj.data.uv_layers.new(name="UVMap")
        obj.data.uv_layers.active_index = 0

    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(
        angle_limit=math.radians(66.0),
        island_margin=island_margin,
        area_weight=0.0,
        correct_aspect=True,
        scale_to_bounds=False,
    )
    bpy.ops.uv.pack_islands(margin=island_margin)
    bpy.ops.object.mode_set(mode="OBJECT")
    bpy.ops.object.select_all(action="DESELECT")


def _new_bake_image(name, resolution, is_data=False, float_buffer=True):
    img = bpy.data.images.get(name)
    if img is not None:
        bpy.data.images.remove(img)
    img = bpy.data.images.new(
        name=name,
        width=resolution,
        height=resolution,
        alpha=True,
        float_buffer=float_buffer,
    )
    img.colorspace_settings.name = "Non-Color" if is_data else "sRGB"
    img.alpha_mode = "STRAIGHT"
    return img


def _linear_to_srgb_scalar(x):
    x = _clamp01(x)
    if x <= 0.0031308:
        return x * 12.92
    return 1.055 * (x ** (1.0 / 2.4)) - 0.055


def _linear_to_srgb_np(x):
    xc = np.clip(x, 0.0, 1.0)
    return np.where(xc <= 0.0031308, xc * 12.92, 1.055 * np.power(np.maximum(xc, 1e-8), 1.0 / 2.4) - 0.055)


def _collect_unique_materials(mesh_objs):
    seen = []
    for obj in mesh_objs:
        if obj.type != "MESH" or obj.data is None:
            continue
        for slot in obj.material_slots:
            if slot.material is not None and slot.material not in seen:
                seen.append(slot.material)
    return seen


def _find_output_and_bsdf(mat):
    nt = mat.node_tree
    out = None
    bsdf = None
    for n in nt.nodes:
        if n.type == "OUTPUT_MATERIAL" and (out is None or n.is_active_output):
            out = n
        elif n.type == "BSDF_PRINCIPLED" and bsdf is None:
            bsdf = n
    if out is None:
        out = nt.nodes.new("ShaderNodeOutputMaterial")
    if bsdf is None:
        bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
        nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    return nt, bsdf, out


def _attach_active_bake_node(mat, img):
    nt = mat.node_tree
    tex_node = nt.nodes.new("ShaderNodeTexImage")
    tex_node.name = "__AltspaceTempBakeTarget"
    tex_node.image = img
    for n in nt.nodes:
        n.select = False
    tex_node.select = True
    nt.nodes.active = tex_node
    return tex_node


def _remove_node_safe(nt, node):
    if node is not None and node.name in nt.nodes:
        nt.nodes.remove(node)


def _select_meshes(mesh_objs):
    bpy.ops.object.select_all(action="DESELECT")
    for obj in mesh_objs:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = mesh_objs[0]


def _bake_socket_via_emit(mesh_objs, materials, socket_name, out_img, margin=4):
    """Bake any Principled BSDF input socket cleanly via Cycles EMIT (works on metals too)."""
    saved = []
    temp_nodes = []
    for mat in materials:
        nt, bsdf, out = _find_output_and_bsdf(mat)
        orig_surface = out.inputs["Surface"].links[0].from_socket if out.inputs["Surface"].is_linked else None
        emit = nt.nodes.new("ShaderNodeEmission")
        emit.name = "__AltspaceTempEmit"
        sock = bsdf.inputs[socket_name]
        if sock.is_linked:
            nt.links.new(sock.links[0].from_socket, emit.inputs["Color"])
        elif hasattr(sock.default_value, "__len__"):
            val = sock.default_value
            emit.inputs["Color"].default_value = (val[0], val[1], val[2], 1.0)
        else:
            scalar = _clamp01(sock.default_value)
            emit.inputs["Color"].default_value = (scalar, scalar, scalar, 1.0)
        nt.links.new(emit.outputs["Emission"], out.inputs["Surface"])
        tex_node = _attach_active_bake_node(mat, out_img)
        saved.append((nt, out, orig_surface))
        temp_nodes.append((nt, emit, tex_node))

    try:
        _select_meshes(mesh_objs)
        bpy.ops.object.bake(type="EMIT", margin=margin, use_clear=True)
    finally:
        for (nt, out, orig_surface), (_, emit, tex_node) in zip(saved, temp_nodes):
            if orig_surface is not None:
                nt.links.new(orig_surface, out.inputs["Surface"])
            _remove_node_safe(nt, emit)
            _remove_node_safe(nt, tex_node)


def _bake_ao_pass(mesh_objs, materials, out_img, margin=4):
    temp_nodes = []
    for mat in materials:
        nt = mat.node_tree
        tex_node = _attach_active_bake_node(mat, out_img)
        temp_nodes.append((nt, tex_node))
    try:
        _select_meshes(mesh_objs)
        bpy.ops.object.bake(type="AO", margin=margin, use_clear=True)
    finally:
        for nt, tex_node in temp_nodes:
            _remove_node_safe(nt, tex_node)


def _read_pixels_flat(img, total_len):
    if np is not None:
        arr = np.empty(total_len, dtype=np.float32)
        img.pixels.foreach_get(arr)
        return arr
    return list(img.pixels[:])


def _write_pixels_flat(img, data):
    if np is not None:
        img.pixels.foreach_set(data.astype(np.float32, copy=False))
    else:
        img.pixels[:] = data
    img.update()


def _save_png(img, filepath, is_data=False):
    del is_data  # colorspace_settings and alpha_mode must be set before writing pixels
    os.makedirs(os.path.dirname(os.path.abspath(filepath)), exist_ok=True)
    img.filepath_raw = os.path.abspath(filepath)
    img.file_format = "PNG"
    img.save()


def bake_pbr_atlas(
    mesh_objs,
    out_dir,
    asset_name,
    resolution=DEFAULT_RESOLUTION,
    samples=DEFAULT_SAMPLES,
    island_margin=DEFAULT_ISLAND_MARGIN,
    ao_strength=DEFAULT_AO_STRENGTH,
    rewire_base_map=True,
):
    """
    Unwrap UVs and bake:
      - <out_dir>/<asset_name>_BaseColorAO.png (1024x1024 sRGB, Base Color * AO relief)
      - <out_dir>/<asset_name>_MetallicRoughness.png (1024x1024 Non-Color, R=G=B=metallic, A=1-roughness)
    Returns a dict with output paths and summary statistics.
    """
    meshes = [o for o in mesh_objs if o.type == "MESH" and o.data is not None]
    if not meshes:
        raise ValueError("bake_pbr_atlas requires at least one mesh object.")

    scene = bpy.context.scene
    configure_cpu_cycles(scene, samples=samples)
    prepare_non_overlapping_uvs(meshes, island_margin=island_margin)

    materials = _collect_unique_materials(meshes)
    if not materials:
        fallback = make_limestone_material("Mat_DefaultAtlas")
        for obj in meshes:
            obj.data.materials.append(fallback)
        materials = [fallback]

    os.makedirs(out_dir, exist_ok=True)
    base_ao_path = os.path.join(out_dir, f"{asset_name}_BaseColorAO.png")
    met_rough_path = os.path.join(out_dir, f"{asset_name}_MetallicRoughness.png")

    total_len = resolution * resolution * 4
    margin = max(2, int(round(resolution * 0.004)))

    img_albedo = _new_bake_image(f"__bake_{asset_name}_albedo", resolution, is_data=False, float_buffer=True)
    img_ao = _new_bake_image(f"__bake_{asset_name}_ao", resolution, is_data=True, float_buffer=True)
    img_met = _new_bake_image(f"__bake_{asset_name}_met", resolution, is_data=True, float_buffer=True)
    img_rough = _new_bake_image(f"__bake_{asset_name}_rough", resolution, is_data=True, float_buffer=True)

    _bake_socket_via_emit(meshes, materials, "Base Color", img_albedo, margin=margin)
    _bake_ao_pass(meshes, materials, img_ao, margin=margin)
    _bake_socket_via_emit(meshes, materials, "Metallic", img_met, margin=margin)
    _bake_socket_via_emit(meshes, materials, "Roughness", img_rough, margin=margin)

    albedo_px = _read_pixels_flat(img_albedo, total_len)
    ao_px = _read_pixels_flat(img_ao, total_len)
    met_px = _read_pixels_flat(img_met, total_len)
    rough_px = _read_pixels_flat(img_rough, total_len)

    if np is not None:
        a_rgb = np.clip(albedo_px.reshape((-1, 4)), 0.0, 1.0)
        ao_r = np.clip(ao_px.reshape((-1, 4))[:, 0], 0.0, 1.0)
        ao_factor = (1.0 - ao_strength) + ao_strength * ao_r
        out_base = np.empty_like(a_rgb)
        linear_mul = np.clip(a_rgb[:, 0:3] * ao_factor[:, None], 0.0, 1.0)
        out_base[:, 0:3] = _linear_to_srgb_np(linear_mul)
        out_base[:, 3] = 1.0

        met_r = np.clip(met_px.reshape((-1, 4))[:, 0], 0.0, 1.0)
        rough_r = np.clip(rough_px.reshape((-1, 4))[:, 0], 0.0, 1.0)
        smooth_r = np.clip(1.0 - rough_r, 0.0, 1.0)
        out_mr = np.empty_like(a_rgb)
        out_mr[:, 0] = met_r
        out_mr[:, 1] = met_r
        out_mr[:, 2] = met_r
        out_mr[:, 3] = smooth_r

        mean_met = float(met_r.mean())
        mean_smooth = float(smooth_r.mean())
        mean_ao = float(ao_r.mean())
        out_base_flat = out_base.reshape(-1)
        out_mr_flat = out_mr.reshape(-1)
    else:
        out_base_flat = [1.0] * total_len
        out_mr_flat = [0.0] * total_len
        sum_met = 0.0
        sum_smooth = 0.0
        sum_ao = 0.0
        pixel_count = resolution * resolution
        for i in range(0, total_len, 4):
            ao_val = _clamp01(ao_px[i])
            factor = (1.0 - ao_strength) + ao_strength * ao_val
            out_base_flat[i] = _linear_to_srgb_scalar(albedo_px[i] * factor)
            out_base_flat[i + 1] = _linear_to_srgb_scalar(albedo_px[i + 1] * factor)
            out_base_flat[i + 2] = _linear_to_srgb_scalar(albedo_px[i + 2] * factor)
            out_base_flat[i + 3] = 1.0

            met_val = _clamp01(met_px[i])
            smooth_val = _clamp01(1.0 - _clamp01(rough_px[i]))
            out_mr_flat[i] = met_val
            out_mr_flat[i + 1] = met_val
            out_mr_flat[i + 2] = met_val
            out_mr_flat[i + 3] = smooth_val

            sum_met += met_val
            sum_smooth += smooth_val
            sum_ao += ao_val

        mean_met = sum_met / pixel_count
        mean_smooth = sum_smooth / pixel_count
        mean_ao = sum_ao / pixel_count

    # Use 8-bit straight-alpha byte buffers so Blender writes exact RGBA PNGs without alpha premultiply
    out_base_img = _new_bake_image(f"{asset_name}_BaseColorAO", resolution, is_data=False, float_buffer=False)
    _write_pixels_flat(out_base_img, out_base_flat)
    _save_png(out_base_img, base_ao_path, is_data=False)

    out_mr_img = _new_bake_image(f"{asset_name}_MetallicRoughness", resolution, is_data=True, float_buffer=False)
    _write_pixels_flat(out_mr_img, out_mr_flat)
    _save_png(out_mr_img, met_rough_path, is_data=True)

    # Clean up intermediate bake buffers
    for temp_img in (img_albedo, img_ao, img_met, img_rough, out_base_img, out_mr_img):
        bpy.data.images.remove(temp_img)

    if rewire_base_map:
        baked_base_img = bpy.data.images.load(os.path.abspath(base_ao_path), check_existing=True)
        baked_base_img.colorspace_settings.name = "sRGB"
        for mat in materials:
            nt, bsdf, out = _find_output_and_bsdf(mat)
            nt.nodes.clear()
            out = nt.nodes.new("ShaderNodeOutputMaterial")
            out.location = (520, 0)
            bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
            bsdf.location = (220, 0)
            tex = nt.nodes.new("ShaderNodeTexImage")
            tex.location = (-160, 120)
            tex.image = baked_base_img
            nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
            bsdf.inputs["Metallic"].default_value = _clamp01(mean_met)
            bsdf.inputs["Roughness"].default_value = _clamp01(1.0 - mean_smooth)
            nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])

    return {
        "asset": asset_name,
        "resolution": resolution,
        "samples": samples,
        "baseColorAoPng": base_ao_path,
        "metallicRoughnessPng": met_rough_path,
        "meanAo": round(mean_ao, 4),
        "meanMetallic": round(mean_met, 4),
        "meanSmoothness": round(mean_smooth, 4),
        "materials": [m.name for m in materials],
    }


def _tri_count(objs):
    total = 0
    for o in objs:
        if o.type == "MESH" and o.data is not None:
            o.data.calc_loop_triangles()
            total += len(o.data.loop_triangles)
    return total


def _export_selected_fbx(objs, filepath):
    bpy.ops.object.select_all(action="DESELECT")
    for o in objs:
        o.select_set(True)
    bpy.ops.export_scene.fbx(
        filepath=os.path.abspath(filepath),
        use_selection=True,
        apply_scale_options="FBX_SCALE_ALL",
        axis_forward="-Z",
        axis_up="Y",
        bake_space_transform=False,
        object_types={"MESH", "EMPTY"},
        use_mesh_modifiers=True,
        mesh_smooth_type="FACE",
        add_leaf_bones=False,
        path_mode="AUTO",
        embed_textures=False,
    )


def export_fbx_lods(objs, out_dir, asset_name, lod1_ratio=LOD1_RATIO, lod2_ratio=LOD2_RATIO):
    """
    Export Unity-ready FBXs:
      <asset_name>.fbx (LOD0)
      <asset_name>_LOD1.fbx (50% decimation preserving UVs/materials)
      <asset_name>_LOD2.fbx (22% decimation preserving UVs/materials)
    """
    os.makedirs(out_dir, exist_ok=True)
    mesh_objs = [o for o in objs if o.type == "MESH" and o.data is not None]
    if not mesh_objs:
        raise ValueError("export_fbx_lods requires at least one mesh object.")

    _select_meshes(mesh_objs)
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)

    lod0_path = os.path.join(out_dir, f"{asset_name}.fbx")
    _export_selected_fbx(objs, lod0_path)
    stats = {
        "lod0_fbx": lod0_path,
        "lod0_tris": _tri_count(objs),
    }

    for key, suffix, ratio in (
        ("lod1", "_LOD1", lod1_ratio),
        ("lod2", "_LOD2", lod2_ratio),
    ):
        dups = []
        dup_map = {}
        for o in objs:
            dup = o.copy()
            if o.data is not None:
                dup.data = o.data.copy()
            bpy.context.collection.objects.link(dup)
            dup_map[o] = dup
            dups.append(dup)
        for o, dup in dup_map.items():
            if o.parent in dup_map:
                dup.parent = dup_map[o.parent]
                dup.matrix_parent_inverse = o.matrix_parent_inverse.copy()

        for dup in dups:
            if dup.type != "MESH" or dup.data is None:
                continue
            bpy.ops.object.select_all(action="DESELECT")
            dup.select_set(True)
            bpy.context.view_layer.objects.active = dup
            mod = dup.modifiers.new(name="DecimateLOD", type="DECIMATE")
            mod.decimate_type = "COLLAPSE"
            mod.ratio = ratio
            mod.use_collapse_triangulate = True
            try:
                mod.delimit = {"MATERIAL", "UV"}
            except Exception:
                pass
            bpy.ops.object.modifier_apply(modifier=mod.name)
            dup.select_set(False)

        out_path = os.path.join(out_dir, f"{asset_name}{suffix}.fbx")
        _export_selected_fbx(dups, out_path)
        stats[f"{key}_fbx"] = out_path
        stats[f"{key}_tris"] = _tri_count(dups)

        for dup in dups:
            data = dup.data
            bpy.data.objects.remove(dup, do_unlink=True)
            if data is not None and data.users == 0:
                if isinstance(data, bpy.types.Mesh):
                    bpy.data.meshes.remove(data)

    return stats


def _build_sample_mesh(preset_name, asset_name):
    """Build a beveled multi-face metric mesh suitable for smoke-testing baking & LOD decimation."""
    bpy.ops.wm.read_factory_settings(use_empty=True)
    mesh = bpy.data.meshes.new(f"{asset_name}_Mesh")
    obj = bpy.data.objects.new(asset_name, mesh)
    bpy.context.collection.objects.link(obj)
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0, matrix=Matrix.Diagonal((1.6, 1.6, 2.4, 1.0)))
    bmesh.ops.subdivide_edges(bm, edges=bm.edges[:], cuts=3, use_grid_fill=True)
    bm.to_mesh(mesh)
    bm.free()

    bevel = obj.modifiers.new(name="Bevel", type="BEVEL")
    bevel.width = 0.05
    bevel.segments = 2
    bpy.ops.object.select_all(action="DESELECT")
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.modifier_apply(modifier=bevel.name)

    mat = create_procedural_material(preset_name, name=f"Mat_{asset_name}")
    obj.data.materials.append(mat)
    return [obj]


def _parse_args(argv):
    if "--" in argv:
        argv = argv[argv.index("--") + 1:]
    else:
        argv = []
    parser = argparse.ArgumentParser(description="Bake 1024x1024 PBR atlases & export Unity LOD FBXs.")
    parser.add_argument("--preset", default="limestone", choices=sorted(MATERIAL_PRESETS.keys()))
    parser.add_argument("--name", default="atlas_sample")
    parser.add_argument("--out-dir", default="/tmp/pbr_atlas_out")
    parser.add_argument("--resolution", type=int, default=DEFAULT_RESOLUTION)
    parser.add_argument("--samples", type=int, default=DEFAULT_SAMPLES)
    parser.add_argument("--smoke-test", action="store_true")
    return parser.parse_args(argv)


def main():
    args = _parse_args(sys.argv)
    objs = _build_sample_mesh(args.preset, args.name)
    atlas_stats = bake_pbr_atlas(
        objs,
        out_dir=args.out_dir,
        asset_name=args.name,
        resolution=args.resolution,
        samples=args.samples,
    )
    lod_stats = export_fbx_lods(objs, out_dir=args.out_dir, asset_name=args.name)
    manifest = {
        "blenderVersion": bpy.app.version_string,
        "preset": args.preset,
        "atlas": atlas_stats,
        "lods": lod_stats,
    }
    manifest_path = os.path.join(args.out_dir, f"{args.name}_atlas_manifest.json")
    with open(manifest_path, "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=2)
        f.write("\n")
    print(f"[bake_pbr_atlas] OK: {json.dumps(manifest)}")


if __name__ == "__main__":
    main()
