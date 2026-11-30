"""Seamstress -> Unreal Engine import helper (EXPERIMENTAL).

Run this file from the Unreal Editor with Tools > Execute Python Script. It
imports the FBX and textures beside this script into /Game/Seamstress/<bundle>,
creates Double Sided materials and assigns them to the static mesh slots.

This helper is experimental and has not been tested against an Unreal Editor.
Enable the Python Editor Script Plugin before running it.
"""
import json
import os
import traceback

import unreal

BUNDLE = __BUNDLE__
BUNDLE_DIR = None
DESTINATION_ROOT = "/Game/Seamstress"
MESH_DEST = f"{DESTINATION_ROOT}/{BUNDLE}"
TEXTURE_DEST = f"{MESH_DEST}/Textures"
MATERIAL_DEST = f"{MESH_DEST}/Materials"


def log(message):
    unreal.log(f"[Seamstress] {message}")


def warn(message):
    unreal.log_warning(f"[Seamstress] {message}")


def bundle_directory():
    if BUNDLE_DIR:
        return BUNDLE_DIR
    try:
        return os.path.dirname(os.path.abspath(__file__))
    except NameError:
        return os.getcwd()


def load_asset(path):
    return unreal.EditorAssetLibrary.load_asset(path) if unreal.EditorAssetLibrary.does_asset_exist(path) else None


def linear(value):
    value = max(0.0, min(1.0, float(value)))
    return value / 12.92 if value <= 0.04045 else ((value + 0.055) / 1.055) ** 2.4


def import_textures(bundle_dir):
    folder = os.path.join(bundle_dir, "Textures")
    if not os.path.isdir(folder):
        return {}

    unreal.EditorAssetLibrary.make_directory(TEXTURE_DEST)
    tasks = []
    stems = []
    for file_name in sorted(os.listdir(folder)):
        extension = os.path.splitext(file_name)[1].lower()
        if extension not in (".png", ".jpg", ".jpeg", ".tga", ".bmp", ".tif", ".tiff", ".exr", ".hdr"):
            continue
        stem = os.path.splitext(file_name)[0]
        task = unreal.AssetImportTask()
        task.filename = os.path.join(folder, file_name)
        task.destination_path = TEXTURE_DEST
        task.destination_name = stem
        task.automated = True
        task.replace_existing = True
        task.save = True
        tasks.append(task)
        stems.append(stem)

    if tasks:
        unreal.AssetToolsHelpers.get_asset_tools().import_asset_tasks(tasks)

    textures = {}
    for stem in stems:
        texture = load_asset(f"{TEXTURE_DEST}/{stem}")
        if texture:
            textures[stem] = texture
        else:
            warn(f"Texture '{stem}' did not import; the material will use its plain colour.")
    return textures


def add_constant(material, value, x, y):
    expression = unreal.MaterialEditingLibrary.create_material_expression(
        material, unreal.MaterialExpressionConstant, x, y)
    expression.r = max(0.0, min(1.0, float(value)))
    return expression


def build_material(entry, textures):
    tools = unreal.AssetToolsHelpers.get_asset_tools()
    name = entry.get("name", "Material")
    full_path = f"{MATERIAL_DEST}/{name}"
    if unreal.EditorAssetLibrary.does_asset_exist(full_path):
        unreal.EditorAssetLibrary.delete_asset(full_path)

    material = tools.create_asset(name, MATERIAL_DEST, unreal.Material, unreal.MaterialFactoryNew())
    if not material:
        warn(f"Could not create material '{name}'.")
        return None

    library = unreal.MaterialEditingLibrary
    texture_path = entry.get("texture") or ""
    texture = None
    if texture_path:
        texture = textures.get(os.path.splitext(os.path.basename(texture_path))[0])
        if texture is None:
            warn(f"Texture '{texture_path}' is missing; '{name}' uses its plain colour.")

    if texture:
        sample = library.create_material_expression(
            material, unreal.MaterialExpressionTextureSample, -600, 0)
        sample.texture = texture
        try:
            sample.sampler_type = unreal.MaterialSamplerType.SAMPLERTYPE_COLOR
        except Exception:
            pass
        repeat = float(entry.get("repeat", 1))
        if abs(repeat - 1.0) > 1e-4:
            uvs = library.create_material_expression(
                material, unreal.MaterialExpressionTextureCoordinate, -800, 0)
            uvs.u_tiling = repeat
            uvs.v_tiling = repeat
            library.connect_material_expressions(uvs, "", sample, "UVs")
        library.connect_material_property(
            sample, "RGB", unreal.MaterialProperty.MP_BASE_COLOR)
    else:
        colour = library.create_material_expression(
            material, unreal.MaterialExpressionConstant3Vector, -600, 0)
        colour.constant = unreal.LinearColor(
            linear(entry.get("r", 0.5)),
            linear(entry.get("g", 0.5)),
            linear(entry.get("b", 0.5)),
            1.0)
        library.connect_material_property(
            colour, "", unreal.MaterialProperty.MP_BASE_COLOR)

    metallic = add_constant(material, entry.get("metallic", 0), -600, 160)
    library.connect_material_property(
        metallic, "", unreal.MaterialProperty.MP_METALLIC)
    roughness = add_constant(material, entry.get("roughness", 0.5), -600, 240)
    library.connect_material_property(
        roughness, "", unreal.MaterialProperty.MP_ROUGHNESS)

    opacity = max(0.0, min(1.0, float(entry.get("opacity", 1))))
    if opacity < 0.999:
        try:
            material.set_editor_property("blend_mode", unreal.BlendMode.BLEND_TRANSLUCENT)
        except Exception:
            warn(f"Could not set '{name}' to translucent.")
        alpha = add_constant(material, opacity, -600, 320)
        library.connect_material_property(
            alpha, "", unreal.MaterialProperty.MP_OPACITY)

    try:
        material.set_editor_property("two_sided", True)
    except Exception:
        warn(f"Could not make '{name}' double sided; enable Two Sided manually.")

    try:
        library.recompile_material(material)
    except Exception:
        pass
    unreal.EditorAssetLibrary.save_loaded_asset(material)
    log(f"Created material '{name}'.")
    return material


def import_meshes(bundle_dir):
    fbx_path = os.path.join(bundle_dir, BUNDLE + ".fbx")
    if not os.path.isfile(fbx_path):
        raise FileNotFoundError(fbx_path)

    unreal.EditorAssetLibrary.make_directory(MESH_DEST)
    tools = unreal.AssetToolsHelpers.get_asset_tools()
    task = unreal.AssetImportTask()
    task.filename = fbx_path
    task.destination_path = MESH_DEST
    task.destination_name = BUNDLE
    task.automated = True
    task.replace_existing = True
    task.save = True

    options = unreal.FbxImportUI()
    options.import_mesh = True
    options.import_textures = False
    options.import_materials = True
    options.import_as_skeletal = False
    try:
        options.static_mesh_import_data.combine_meshes = False
        options.static_mesh_import_data.auto_generate_collision = False
    except Exception:
        pass
    task.options = options
    tools.import_asset_tasks([task])

    paths = list(task.imported_object_paths) if task.imported_object_paths else []
    if not paths:
        paths = list(unreal.EditorAssetLibrary.list_assets(MESH_DEST, recursive=False))
    meshes = []
    for path in paths:
        asset = load_asset(path)
        if isinstance(asset, unreal.StaticMesh):
            meshes.append(asset)
    return meshes


def assign_materials(meshes, materials):
    if not materials:
        return
    ordered = list(materials.items())
    for mesh in meshes:
        try:
            section_count = mesh.get_num_sections(0)
        except Exception:
            section_count = 0
        for index in range(section_count):
            current = None
            try:
                current = mesh.get_material(index)
            except Exception:
                pass
            current_name = current.get_name().lower() if current else ""
            chosen = None
            for key, material in ordered:
                if key == current_name:
                    chosen = material
                    break
            if chosen is None and current_name:
                for key, material in ordered:
                    if key in current_name or current_name in key:
                        chosen = material
                        break
            if chosen is None and len(ordered) == 1:
                chosen = ordered[0][1]
            if chosen is None:
                warn(f"No material matched slot {index} '{current_name}' on '{mesh.get_name()}'.")
                continue
            try:
                mesh.set_material(index, chosen)
            except Exception:
                warn(f"Could not assign a material to '{mesh.get_name()}' slot {index}.")
        try:
            unreal.EditorAssetLibrary.save_loaded_asset(mesh)
        except Exception:
            pass
        log(f"Processed mesh '{mesh.get_name()}'.")


def main():
    global BUNDLE_DIR
    BUNDLE_DIR = bundle_directory()
    unreal.log_warning(
        "[Seamstress] Unreal export is experimental; the import helper has not been tested in Unreal Editor.")

    manifest_path = os.path.join(BUNDLE_DIR, "seamstress-garment.json")
    with open(manifest_path, "r", encoding="utf-8") as handle:
        manifest = json.load(handle)

    meshes = import_meshes(BUNDLE_DIR)
    textures = import_textures(BUNDLE_DIR)
    unreal.EditorAssetLibrary.make_directory(MATERIAL_DEST)
    materials = {}
    for entry in manifest.get("materials", []):
        material = build_material(entry, textures)
        if material:
            materials[entry.get("name", "Material").lower()] = material
    assign_materials(meshes, materials)

    if not meshes:
        warn("No static meshes were imported. Check the FBX in the Unreal Content Browser.")
    else:
        log(f"Imported {len(meshes)} static mesh(es) into {MESH_DEST}.")
    log("Drag the imported static meshes into a level and verify the material slots.")


try:
    main()
except Exception:
    unreal.log_error("[Seamstress] Unreal import failed:\n" + traceback.format_exc())
    raise
