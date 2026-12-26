import bpy
import math
import os

OUTPUT_DIR = r"c:\Users\net-r\OneDrive\ドキュメント\ClearFPS\Assets"
BLEND_DIR = os.path.join(OUTPUT_DIR, "Blender")
os.makedirs(BLEND_DIR, exist_ok=True)


def clear_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def set_render_engine(scene):
    # Blender 4.x / 5.x の EEVEE エンジン名を自動検出
    for engine in ("BLENDER_EEVEE", "BLENDER_EEVEE_NEXT", "CYCLES"):
        try:
            scene.render.engine = engine
            print(f"Using render engine: {engine}")
            return
        except TypeError:
            continue


def make_principled_material(name, base_color, metallic=0.8, roughness=0.25, emission_color=None, emission_strength=0.0):
    mat = bpy.data.materials.new(name=name)
    mat.use_nodes = True
    bsdf = next(n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    bsdf.inputs["Base Color"].default_value = (*base_color, 1.0)
    bsdf.inputs["Metallic"].default_value = metallic
    bsdf.inputs["Roughness"].default_value = roughness
    if emission_color is not None and emission_strength > 0:
        if "Emission Color" in bsdf.inputs:
            bsdf.inputs["Emission Color"].default_value = (*emission_color, 1.0)
        elif "Emission" in bsdf.inputs:
            bsdf.inputs["Emission"].default_value = (*emission_color, 1.0)
        if "Emission Strength" in bsdf.inputs:
            bsdf.inputs["Emission Strength"].default_value = emission_strength
    return mat


def create_arc_mesh(name, inner_r, outer_r, thickness, start_deg, end_deg, segments=48):
    mesh = bpy.data.meshes.new(name)
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)

    verts = []
    faces = []
    half_t = thickness / 2.0

    for i in range(segments + 1):
        t = i / segments
        ang = math.radians(start_deg + (end_deg - start_deg) * t)
        ca, sa = math.cos(ang), math.sin(ang)
        verts.append((inner_r * ca, inner_r * sa, -half_t))
        verts.append((outer_r * ca, outer_r * sa, -half_t))
        verts.append((outer_r * ca, outer_r * sa, half_t))
        verts.append((inner_r * ca, inner_r * sa, half_t))

    for i in range(segments):
        b = i * 4
        n = (i + 1) * 4
        faces.append((b + 0, b + 1, n + 1, n + 0))  # bottom
        faces.append((b + 3, n + 3, n + 2, b + 2))  # top
        faces.append((b + 1, b + 2, n + 2, n + 1))  # outer
        faces.append((b + 0, n + 0, n + 3, b + 3))  # inner

    # 両端のキャップ
    faces.append((0, 3, 2, 1))
    last = segments * 4
    faces.append((last + 0, last + 1, last + 2, last + 3))

    mesh.from_pydata(verts, [], faces)
    mesh.update()
    return obj


def build_icon():
    clear_scene()
    scene = bpy.context.scene
    set_render_engine(scene)

    scene.render.resolution_x = 512
    scene.render.resolution_y = 512
    scene.render.resolution_percentage = 100
    scene.render.film_transparent = True
    scene.render.image_settings.file_format = "PNG"
    scene.render.image_settings.color_mode = "RGBA"

    # ワールド照明（暗めの環境光）
    world = bpy.data.worlds.new("IconWorld")
    scene.world = world
    world.use_nodes = True
    bg = next(n for n in world.node_tree.nodes if n.type == "BACKGROUND")
    bg.inputs["Color"].default_value = (0.04, 0.06, 0.10, 1.0)
    bg.inputs["Strength"].default_value = 0.7

    # マテリアル定義
    mat_base = make_principled_material("BaseDark", (0.04, 0.06, 0.10), metallic=0.85, roughness=0.28)
    mat_rim = make_principled_material("RimMetal", (0.14, 0.20, 0.30), metallic=0.95, roughness=0.20)
    mat_neon_green = make_principled_material(
        "NeonGreen", (0.0, 0.95, 0.55), metallic=0.05, roughness=0.18,
        emission_color=(0.0, 1.0, 0.52), emission_strength=2.4
    )
    mat_neon_cyan = make_principled_material(
        "NeonCyan", (0.05, 0.72, 1.0), metallic=0.05, roughness=0.18,
        emission_color=(0.05, 0.75, 1.0), emission_strength=2.2
    )
    mat_white_glow = make_principled_material(
        "WhiteGlow", (0.95, 0.98, 1.0), metallic=0.25, roughness=0.15,
        emission_color=(0.88, 1.0, 0.95), emission_strength=1.4
    )

    # 1. 角丸スクエアベース（アイコン台座）
    bpy.ops.mesh.primitive_cube_add(size=2.0, location=(0, 0, -0.22))
    base = bpy.context.active_object
    base.name = "IconBase"
    base.scale = (1.0, 1.0, 0.20)
    bpy.ops.object.transform_apply(scale=True)
    bevel = base.modifiers.new("Bevel", "BEVEL")
    bevel.width = 0.28
    bevel.segments = 8
    base.data.materials.append(mat_base)

    # 2. 外周フレームリング（メタリック）
    bpy.ops.mesh.primitive_torus_add(
        major_radius=0.80, minor_radius=0.055,
        major_segments=64, minor_segments=24,
        location=(0, 0, 0.02)
    )
    outer_ring = bpy.context.active_object
    outer_ring.name = "OuterMetalRing"
    outer_ring.data.materials.append(mat_rim)

    # 3. FPSゲージアーク（ネオングリーン・240度スイープ）
    gauge_arc = create_arc_mesh("FpsGaugeArc", 0.62, 0.75, 0.10, -40, 210, segments=56)
    gauge_arc.location = (0, 0, 0.06)
    gauge_arc.data.materials.append(mat_neon_green)

    # 4. アクセントアーク（シアン・右下）
    cyan_arc = create_arc_mesh("CyanAccentArc", 0.64, 0.72, 0.08, -125, -55, segments=24)
    cyan_arc.location = (0, 0, 0.05)
    cyan_arc.data.materials.append(mat_neon_cyan)

    # 5. 内側目盛りティック
    for deg in range(-40, 215, 30):
        rad = math.radians(deg)
        r = 0.54
        bpy.ops.mesh.primitive_cube_add(size=1.0, location=(r * math.cos(rad), r * math.sin(rad), 0.06))
        tick = bpy.context.active_object
        tick.scale = (0.06, 0.018, 0.04)
        tick.rotation_euler = (0, 0, rad)
        tick.data.materials.append(mat_neon_cyan)

    # 6. 中央3Dテキスト「FPS」
    bpy.ops.object.text_add(location=(0, -0.02, 0.05))
    txt = bpy.context.active_object
    txt.name = "FpsText"
    txt.data.body = "FPS"
    txt.data.align_x = "CENTER"
    txt.data.align_y = "CENTER"
    txt.data.size = 0.56
    txt.data.extrude = 0.055
    txt.data.bevel_depth = 0.012
    txt.data.bevel_resolution = 3
    txt.data.space_character = 0.96
    txt.data.materials.append(mat_white_glow)

    # 7. ライティング（3点照明）
    bpy.ops.object.light_add(type="AREA", location=(2.2, 2.0, 3.2))
    key = bpy.context.active_object
    key.data.energy = 140
    key.data.size = 2.5
    key.data.color = (0.85, 1.0, 0.95)
    key.rotation_euler = (math.radians(-30), math.radians(30), 0)

    bpy.ops.object.light_add(type="AREA", location=(-2.4, -1.8, 2.2))
    fill = bpy.context.active_object
    fill.data.energy = 90
    fill.data.size = 2.5
    fill.data.color = (0.25, 0.72, 1.0)
    fill.rotation_euler = (math.radians(35), math.radians(-35), 0)

    # 8. カメラ（角丸ベース全体が綺麗に収まる距離）
    bpy.ops.object.camera_add(location=(0, -0.16, 3.85))
    cam = bpy.context.active_object
    cam.rotation_euler = (math.radians(2.5), 0, 0)
    cam.data.lens = 68
    scene.camera = cam

    # レンダリングと .blend 保存
    icon_png = os.path.join(OUTPUT_DIR, "icon_512.png")
    scene.render.filepath = icon_png
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(BLEND_DIR, "clearfps_icon.blend"))
    bpy.ops.render.render(write_still=True)
    print(f"Saved icon PNG: {icon_png}")


if __name__ == "__main__":
    build_icon()
