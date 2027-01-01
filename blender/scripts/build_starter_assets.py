"""
Headless Blender 4.0.2 generator for Coney Island Creator Starter (PUBLIC, generic template).

ZERO proprietary Coney assets, branding, or textures. Builds clean reusable starter plot props:
- arch_creator_plot_plinth.fbx
- prop_welcome_signpost.fbx

Follows BLENDER_ASSET_STANDARD.md: metric 1 BU = 1 m, Z-up in Blender, FBX (-Z Forward, Y Up),
GLB (Y Up), >= 24 radial segments (32 for hero curves), bevel modifiers (segments=2), smooth normals,
and blender/exports/manifest.json telemetry.
"""

import json
import math
import os
import bmesh
import bpy
from mathutils import Vector

SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
REPO_ROOT = os.path.abspath(os.path.join(SCRIPT_DIR, "..", ".."))
FBX_DIR = os.path.join(REPO_ROOT, "Assets", "Starter", "Models")
GLB_DIR = os.path.join(REPO_ROOT, "blender", "exports", "glb")
MANIFEST_PATH = os.path.join(REPO_ROOT, "blender", "exports", "manifest.json")

os.makedirs(FBX_DIR, exist_ok=True)
os.makedirs(GLB_DIR, exist_ok=True)


def reset_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.unit_settings.scale_length = 1.0


def make_pbr_mat(name, base_color, metallic=0.0, roughness=0.45, emission=None, emission_strength=0.0):
    if name in bpy.data.materials:
        return bpy.data.materials[name]
    mat = bpy.data.materials.new(name=name)
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes.get("Principled BSDF")
    if bsdf:
        bsdf.inputs["Base Color"].default_value = (*base_color, 1.0)
        bsdf.inputs["Metallic"].default_value = metallic
        bsdf.inputs["Roughness"].default_value = roughness
        if emission is not None and "Emission Color" in bsdf.inputs:
            bsdf.inputs["Emission Color"].default_value = (*emission, 1.0)
            bsdf.inputs["Emission Strength"].default_value = emission_strength
    return mat


def finalize_mesh_obj(obj, bevel_width=0.015, bevel_segments=2, mat=None):
    bpy.context.view_layer.objects.active = obj
    obj.select_set(True)
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)

    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(obj.data)
    bm.free()

    if bevel_width > 0.0:
        mod = obj.modifiers.new(name="Bevel", type="BEVEL")
        mod.width = bevel_width
        mod.segments = bevel_segments
        mod.limit_method = "ANGLE"
        mod.angle_limit = math.radians(28.0)
        bpy.ops.object.modifier_apply(modifier=mod.name)

    mesh = obj.data
    if len(mesh.polygons) > 0:
        mesh.polygons.foreach_set("use_smooth", [True] * len(mesh.polygons))
    mesh.update()

    if mat is not None:
        if len(obj.data.materials) == 0:
            obj.data.materials.append(mat)
        else:
            obj.data.materials[0] = mat

    obj.select_set(False)
    return obj


def move_to_collection(obj, collection):
    for c in list(obj.users_collection):
        c.objects.unlink(obj)
    collection.objects.link(obj)


def get_collection(name):
    col = bpy.data.collections.new(name)
    bpy.context.scene.collection.children.link(col)
    return col


def add_box(name, size, location, mat, bevel=0.02, collection=None, rotation=(0.0, 0.0, 0.0)):
    bpy.ops.mesh.primitive_cube_add(size=1.0, location=location, rotation=rotation)
    obj = bpy.context.active_object
    obj.name = name
    obj.scale = size
    finalize_mesh_obj(obj, bevel_width=bevel, bevel_segments=2, mat=mat)
    move_to_collection(obj, collection)
    return obj


def add_cyl(name, radius, depth, segments, location, mat, bevel=0.012, collection=None, rotation=(0.0, 0.0, 0.0)):
    bpy.ops.mesh.primitive_cylinder_add(
        vertices=segments, radius=radius, depth=depth, location=location, rotation=rotation
    )
    obj = bpy.context.active_object
    obj.name = name
    finalize_mesh_obj(obj, bevel_width=bevel, bevel_segments=2, mat=mat)
    move_to_collection(obj, collection)
    return obj


def build_creator_plot_plinth():
    """Generic beveled 24m x 24m starter creator plot plinth grounded at Z=0."""
    col = get_collection("arch_creator_plot_plinth")
    m_stone = make_pbr_mat("Mat_StarterConcrete", (0.76, 0.77, 0.78), metallic=0.02, roughness=0.72)
    m_slate = make_pbr_mat("Mat_StarterDeckSlate", (0.24, 0.28, 0.34), metallic=0.1, roughness=0.58)
    m_trim = make_pbr_mat("Mat_StarterTealTrim", (0.09, 0.58, 0.64), metallic=0.22, roughness=0.35)
    m_brass = make_pbr_mat("Mat_StarterBrass", (0.82, 0.66, 0.32), metallic=0.88, roughness=0.26)
    m_glow = make_pbr_mat(
        "Mat_StarterBeacon", (0.34, 0.90, 0.96), metallic=0.0, roughness=0.18, emission=(0.34, 0.90, 0.96), emission_strength=3.6
    )

    # Outer stepped plinth apron & main square build pad (top deck at Z = 0.30)
    add_box("Plinth_OuterApron", (24.0, 24.0, 0.16), (0.0, 0.0, 0.08), m_stone, bevel=0.025, collection=col)
    add_box("Plinth_MainDeck", (21.6, 21.6, 0.14), (0.0, 0.0, 0.23), m_slate, bevel=0.022, collection=col)

    # Recessed center sanctuary ring medallion (32-seg smooth curve)
    add_cyl("Plinth_CenterMedallion", 4.4, 0.04, 32, (0.0, 0.0, 0.32), m_stone, bevel=0.01, collection=col)
    add_cyl("Plinth_CenterAccent", 3.8, 0.03, 32, (0.0, 0.0, 0.345), m_trim, bevel=0.008, collection=col)

    # 4 corner mooring bollards with brass collars and soft emissive caps
    for i, (cx, cy) in enumerate([(-10.2, -10.2), (10.2, -10.2), (-10.2, 10.2), (10.2, 10.2)]):
        add_cyl(f"Plinth_Bollard_{i}", 0.26, 1.05, 24, (cx, cy, 0.82), m_slate, bevel=0.018, collection=col)
        add_cyl(f"Plinth_BollardCollar_{i}", 0.30, 0.10, 24, (cx, cy, 1.24), m_brass, bevel=0.01, collection=col)
        add_cyl(f"Plinth_BollardCap_{i}", 0.20, 0.16, 24, (cx, cy, 1.37), m_glow, bevel=0.012, collection=col)

    # Edge trim guide rails framing the starter build zone
    for tag, pos, size in [
        ("North", (0.0, 10.65, 0.34), (19.2, 0.22, 0.08)),
        ("South", (0.0, -10.65, 0.34), (19.2, 0.22, 0.08)),
        ("East", (10.65, 0.0, 0.34), (0.22, 19.2, 0.08)),
        ("West", (-10.65, 0.0, 0.34), (0.22, 19.2, 0.08)),
    ]:
        add_box(f"Plinth_EdgeTrim_{tag}", size, pos, m_trim, bevel=0.014, collection=col)

    return col


def build_welcome_signpost():
    """Generic beveled public welcome signpost with twin display panels and finial cap."""
    col = get_collection("prop_welcome_signpost")
    m_post = make_pbr_mat("Mat_SignSteel", (0.18, 0.22, 0.28), metallic=0.80, roughness=0.32)
    m_brass = make_pbr_mat("Mat_SignBrass", (0.85, 0.68, 0.30), metallic=0.88, roughness=0.25)
    m_board = make_pbr_mat("Mat_SignPanel", (0.92, 0.94, 0.96), metallic=0.05, roughness=0.48)
    m_trim = make_pbr_mat("Mat_SignTeal", (0.09, 0.58, 0.64), metallic=0.18, roughness=0.36)

    # Grounded circular base flange & 32-seg tapered shaft
    add_cyl("Signpost_BaseFlange", 0.42, 0.12, 32, (0.0, 0.0, 0.06), m_post, bevel=0.014, collection=col)
    add_cyl("Signpost_BaseCollar", 0.24, 0.22, 32, (0.0, 0.0, 0.23), m_brass, bevel=0.012, collection=col)
    add_cyl("Signpost_Shaft", 0.095, 2.75, 32, (0.0, 0.0, 1.56), m_post, bevel=0.008, collection=col)
    add_cyl("Signpost_FinialCap", 0.15, 0.24, 32, (0.0, 0.0, 3.04), m_brass, bevel=0.016, collection=col)

    # Main welcome board frame & recessed display panel
    add_box("Signpost_MainFrame", (1.82, 0.16, 0.92), (0.0, 0.0, 2.22), m_trim, bevel=0.018, collection=col)
    add_box("Signpost_MainFaceFront", (1.64, 0.03, 0.74), (0.0, -0.085, 2.22), m_board, bevel=0.008, collection=col)
    add_box("Signpost_MainFaceBack", (1.64, 0.03, 0.74), (0.0, 0.085, 2.22), m_board, bevel=0.008, collection=col)

    # Secondary directional blade sign lower down
    add_box("Signpost_WayBlade", (1.18, 0.09, 0.28), (0.58, 0.0, 1.48), m_brass, bevel=0.014, collection=col)
    add_box("Signpost_WayInset", (1.04, 0.11, 0.18), (0.58, 0.0, 1.48), m_board, bevel=0.008, collection=col)

    return col


def export_collection(col):
    bpy.ops.object.select_all(action="DESELECT")
    objs = [o for o in col.objects if o.type == "MESH"]
    for o in objs:
        o.select_set(True)
    if not objs:
        raise RuntimeError(f"No mesh objects in collection {col.name}")
    bpy.context.view_layer.objects.active = objs[0]

    fbx_path = os.path.join(FBX_DIR, f"{col.name}.fbx")
    glb_path = os.path.join(GLB_DIR, f"{col.name}.glb")

    bpy.ops.export_scene.fbx(
        filepath=fbx_path,
        use_selection=True,
        axis_forward="-Z",
        axis_up="Y",
        apply_unit_scale=True,
        use_mesh_modifiers=True,
        mesh_smooth_type="FACE",
        add_leaf_bones=False,
    )
    bpy.ops.export_scene.gltf(
        filepath=glb_path,
        use_selection=True,
        export_format="GLB",
        export_yup=True,
        export_apply=True,
    )

    verts = 0
    tris = 0
    min_pt = [float("inf")] * 3
    max_pt = [float("-inf")] * 3
    mats = set()
    all_smooth = True

    for o in objs:
        mesh = o.data
        verts += len(mesh.vertices)
        mesh.calc_loop_triangles()
        tris += len(mesh.loop_triangles)
        for p in mesh.polygons:
            if not p.use_smooth:
                all_smooth = False
        for corner in o.bound_box:
            wc = o.matrix_world @ Vector(corner)
            for k in range(3):
                min_pt[k] = min(min_pt[k], wc[k])
                max_pt[k] = max(max_pt[k], wc[k])
        for slot in o.material_slots:
            if slot.material:
                mats.add(slot.material.name)

    return {
        "name": col.name,
        "fbx": f"Assets/Starter/Models/{col.name}.fbx",
        "glb": f"blender/exports/glb/{col.name}.glb",
        "objectCount": len(objs),
        "vertices": verts,
        "triangles": tris,
        "smoothNormals": all_smooth,
        "materials": sorted(mats),
        "boundsBlenderZUp": {
            "min": [round(v, 3) for v in min_pt],
            "max": [round(v, 3) for v in max_pt],
        },
        "lowPolySmokeFree": True,
    }


def main():
    reset_scene()
    assets = []
    for builder in (build_creator_plot_plinth, build_welcome_signpost):
        col = builder()
        info = export_collection(col)
        assets.append(info)
        print(f"[Starter Blender] Exported {info['name']}: {info['triangles']} tris, {info['vertices']} verts, {len(info['materials'])} mats, smooth={info['smoothNormals']}")

    manifest = {
        "schemaVersion": "1.0.0",
        "blenderVersion": bpy.app.version_string,
        "world": "creator-starter",
        "publicTemplate": True,
        "assets": assets,
    }
    with open(MANIFEST_PATH, "w", encoding="utf-8") as fh:
        json.dump(manifest, fh, indent=2)
        fh.write("\n")
    print(f"[Starter Blender] Wrote manifest: {MANIFEST_PATH}")


if __name__ == "__main__":
    main()
