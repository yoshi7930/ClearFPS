import bpy
import math
import os

OUTPUT_DIR = r"c:\Users\net-r\OneDrive\ドキュメント\ClearFPS\Assets"
BLEND_DIR = os.path.join(OUTPUT_DIR, "Blender")
os.makedirs(BLEND_DIR, exist_ok=True)


def clear_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def set_render_engine(scene):
    for engine in ("BLENDER_EEVEE", "BLENDER_EEVEE_NEXT", "CYCLES"):
        try:
            scene.render.engine = engine
            print(f"Using render engine: {engine}")
            return
        except TypeError:
            continue


def make_material(name, base_color, metallic=0.8, roughness=0.25, emission_color=None, emission_strength=0.0):
    mat = bpy.data.materials.new(name=name)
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


def create_arc_mesh(name, inner_r, outer_r, thickness, start_deg, end_deg, segments=64):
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
        faces.append((b + 0, b + 1, n + 1, n + 0))
        faces.append((b + 3, n + 3, n + 2, b + 2))
        faces.append((b + 1, b + 2, n + 2, n + 1))
        faces.append((b + 0, n + 0, n + 3, b + 3))

    faces.append((0, 3, 2, 1))
    last = segments * 4
    faces.append((last + 0, last + 1, last + 2, last + 3))

    mesh.from_pydata(verts, [], faces)
    mesh.update()
    return obj


def build_splash():
    clear_scene()
    scene = bpy.context.scene
    set_render_engine(scene)

    # 768x432 (16:9・H.264対応の偶数解像度), 30fps, 60フレーム (2.0秒)
    scene.render.resolution_x = 768
    scene.render.resolution_y = 432
    scene.render.resolution_percentage = 100
    scene.render.fps = 30
    scene.frame_start = 1
    scene.frame_end = 60

    # EEVEE サンプル数を高速＆滑らかに最適化
    if hasattr(scene, "eevee"):
        if hasattr(scene.eevee, "taa_render_samples"):
            scene.eevee.taa_render_samples = 16

    # ワールド背景（深いサイバーダーク）
    world = bpy.data.worlds.new("SplashWorld")
    scene.world = world
    bg = next(n for n in world.node_tree.nodes if n.type == "BACKGROUND")
    bg.inputs["Color"].default_value = (0.015, 0.025, 0.048, 1.0)
    bg.inputs["Strength"].default_value = 1.0

    # マテリアル
    mat_floor = make_material("CyberFloor", (0.02, 0.035, 0.06), metallic=0.85, roughness=0.22)
    mat_metal = make_material("DarkMetal", (0.10, 0.15, 0.24), metallic=0.95, roughness=0.22)
    mat_green = make_material(
        "NeonGreen", (0.0, 0.95, 0.55), metallic=0.05, roughness=0.15,
        emission_color=(0.0, 1.0, 0.55), emission_strength=2.8
    )
    mat_cyan = make_material(
        "NeonCyan", (0.05, 0.72, 1.0), metallic=0.05, roughness=0.15,
        emission_color=(0.05, 0.76, 1.0), emission_strength=2.4
    )
    mat_logo_white = make_material(
        "LogoWhite", (0.94, 0.98, 1.0), metallic=0.35, roughness=0.15,
        emission_color=(0.82, 0.98, 0.94), emission_strength=1.1
    )
    mat_sub = make_material(
        "SubText", (0.55, 0.72, 0.85), metallic=0.1, roughness=0.3,
        emission_color=(0.35, 0.65, 0.85), emission_strength=0.9
    )

    # 1. バックパネル＆反射フロア
    bpy.ops.mesh.primitive_plane_add(size=18, location=(0, 2.5, -1.65))
    floor = bpy.context.active_object
    floor.data.materials.append(mat_floor)

    # 2. 背景のサイバーリング（XY平面に立てる: X軸90度回転）
    ring_pivot = bpy.data.objects.new("RingPivot", None)
    bpy.context.collection.objects.link(ring_pivot)
    ring_pivot.location = (0, 1.2, 0.15)
    ring_pivot.rotation_euler = (math.radians(90), 0, 0)

    outer_arc1 = create_arc_mesh("OuterArc1", 1.85, 2.02, 0.08, -20, 160, segments=64)
    outer_arc1.parent = ring_pivot
    outer_arc1.data.materials.append(mat_green)

    outer_arc2 = create_arc_mesh("OuterArc2", 1.85, 2.02, 0.08, 185, 320, segments=48)
    outer_arc2.parent = ring_pivot
    outer_arc2.data.materials.append(mat_cyan)

    inner_pivot = bpy.data.objects.new("InnerRingPivot", None)
    bpy.context.collection.objects.link(inner_pivot)
    inner_pivot.location = (0, 0.85, 0.15)
    inner_pivot.rotation_euler = (math.radians(90), 0, 0)

    inner_arc1 = create_arc_mesh("InnerArc1", 1.38, 1.48, 0.06, 20, 140, segments=48)
    inner_arc1.parent = inner_pivot
    inner_arc1.data.materials.append(mat_cyan)

    inner_arc2 = create_arc_mesh("InnerArc2", 1.38, 1.48, 0.06, 200, 330, segments=48)
    inner_arc2.parent = inner_pivot
    inner_arc2.data.materials.append(mat_metal)

    # リング回転アニメーション（逆回転でダイナミックに）
    ring_pivot.rotation_euler = (math.radians(90), 0, math.radians(-110))
    ring_pivot.keyframe_insert(data_path="rotation_euler", frame=1)
    ring_pivot.rotation_euler = (math.radians(90), 0, math.radians(25))
    ring_pivot.keyframe_insert(data_path="rotation_euler", frame=60)

    inner_pivot.rotation_euler = (math.radians(90), 0, math.radians(130))
    inner_pivot.keyframe_insert(data_path="rotation_euler", frame=1)
    inner_pivot.rotation_euler = (math.radians(90), 0, math.radians(-30))
    inner_pivot.keyframe_insert(data_path="rotation_euler", frame=60)

    # 3. 3D メインロゴ「Clear」+「FPS」（ネオングリーン強調）
    logo_pivot = bpy.data.objects.new("LogoPivot", None)
    bpy.context.collection.objects.link(logo_pivot)
    logo_pivot.location = (0, 0, 0.22)

    bpy.ops.object.text_add(location=(-0.92, 0, 0))
    t_clear = bpy.context.active_object
    t_clear.name = "TextClear"
    t_clear.data.body = "Clear"
    t_clear.data.align_x = "CENTER"
    t_clear.data.align_y = "CENTER"
    t_clear.data.size = 1.05
    t_clear.data.extrude = 0.09
    t_clear.data.bevel_depth = 0.018
    t_clear.data.bevel_resolution = 3
    t_clear.rotation_euler = (math.radians(90), 0, 0)
    t_clear.data.materials.append(mat_logo_white)
    t_clear.parent = logo_pivot

    bpy.ops.object.text_add(location=(1.22, 0, 0))
    t_fps = bpy.context.active_object
    t_fps.name = "TextFPS"
    t_fps.data.body = "FPS"
    t_fps.data.align_x = "CENTER"
    t_fps.data.align_y = "CENTER"
    t_fps.data.size = 1.05
    t_fps.data.extrude = 0.11
    t_fps.data.bevel_depth = 0.02
    t_fps.data.bevel_resolution = 3
    t_fps.rotation_euler = (math.radians(90), 0, 0)
    t_fps.data.materials.append(mat_green)
    t_fps.parent = logo_pivot

    # サブタイトル
    bpy.ops.object.text_add(location=(0, 0, -0.72))
    t_sub = bpy.context.active_object
    t_sub.name = "TextSub"
    t_sub.data.body = "REAL-TIME PERFORMANCE OVERLAY"
    t_sub.data.align_x = "CENTER"
    t_sub.data.align_y = "CENTER"
    t_sub.data.size = 0.21
    t_sub.data.extrude = 0.02
    t_sub.data.space_character = 1.18
    t_sub.rotation_euler = (math.radians(90), 0, 0)
    t_sub.data.materials.append(mat_sub)
    t_sub.parent = logo_pivot

    # ロゴのスケール＆奥行き登場アニメーション
    logo_pivot.scale = (0.65, 0.65, 0.65)
    logo_pivot.location = (0, -0.8, 0.22)
    logo_pivot.keyframe_insert(data_path="scale", frame=1)
    logo_pivot.keyframe_insert(data_path="location", frame=1)

    logo_pivot.scale = (1.02, 1.02, 1.02)
    logo_pivot.location = (0, 0.0, 0.22)
    logo_pivot.keyframe_insert(data_path="scale", frame=32)
    logo_pivot.keyframe_insert(data_path="location", frame=32)

    logo_pivot.scale = (1.0, 1.0, 1.0)
    logo_pivot.location = (0, 0.0, 0.22)
    logo_pivot.keyframe_insert(data_path="scale", frame=60)
    logo_pivot.keyframe_insert(data_path="location", frame=60)

    # 4. 下部プログレスバー（トラック＋スイープバー）
    bpy.ops.mesh.primitive_cube_add(size=1.0, location=(0, 0.05, -1.12))
    bar_bg = bpy.context.active_object
    bar_bg.scale = (3.8, 0.04, 0.055)
    bar_bg.data.materials.append(mat_metal)

    bpy.ops.mesh.primitive_cube_add(size=1.0, location=(-1.9, 0.0, -1.12))
    bar_fill = bpy.context.active_object
    bar_fill.name = "ProgressBarFill"
    bar_fill.data.materials.append(mat_green)

    # プログレスバーが左から右へ伸びるアニメーション
    bar_fill.scale = (0.05, 0.05, 0.065)
    bar_fill.location = (-1.875, 0.0, -1.12)
    bar_fill.keyframe_insert(data_path="scale", frame=1)
    bar_fill.keyframe_insert(data_path="location", frame=1)

    bar_fill.scale = (3.8, 0.05, 0.065)
    bar_fill.location = (0.0, 0.0, -1.12)
    bar_fill.keyframe_insert(data_path="scale", frame=54)
    bar_fill.keyframe_insert(data_path="location", frame=54)

    # 5. スイープライト演出（光の帯がロゴ上を横切る）
    bpy.ops.object.light_add(type="AREA", location=(-4.0, -2.6, 1.8))
    sweep_light = bpy.context.active_object
    sweep_light.data.energy = 260
    sweep_light.data.size = 2.0
    sweep_light.data.color = (0.15, 1.0, 0.72)
    sweep_light.rotation_euler = (math.radians(70), 0, math.radians(-25))
    sweep_light.keyframe_insert(data_path="location", frame=1)

    sweep_light.location = (4.2, -2.6, 1.4)
    sweep_light.keyframe_insert(data_path="location", frame=55)

    bpy.ops.object.light_add(type="AREA", location=(2.5, -3.5, -0.8))
    rim_light = bpy.context.active_object
    rim_light.data.energy = 150
    rim_light.data.size = 3.2
    rim_light.data.color = (0.18, 0.70, 1.0)
    rim_light.rotation_euler = (math.radians(105), 0, math.radians(20))

    # 6. カメラ（斜め下から正面へ滑らかにドリー＆チルト、リングとロゴ全体が美しく収まる距離）
    bpy.ops.object.camera_add(location=(-1.6, -9.2, -0.45))
    cam = bpy.context.active_object
    cam.data.lens = 50
    cam.rotation_euler = (math.radians(94), 0, math.radians(-10))
    cam.keyframe_insert(data_path="location", frame=1)
    cam.keyframe_insert(data_path="rotation_euler", frame=1)

    cam.location = (0.0, -7.8, 0.05)
    cam.rotation_euler = (math.radians(90), 0, 0)
    cam.keyframe_insert(data_path="location", frame=42)
    cam.keyframe_insert(data_path="rotation_euler", frame=42)

    cam.location = (0.0, -7.55, 0.05)
    cam.rotation_euler = (math.radians(90), 0, 0)
    cam.keyframe_insert(data_path="location", frame=60)
    cam.keyframe_insert(data_path="rotation_euler", frame=60)
    scene.camera = cam

    # .blend 保存
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(BLEND_DIR, "clearfps_splash.blend"))

    # ポスター静止画（フレーム54）を先にレンダリング
    scene.frame_set(54)
    scene.render.image_settings.file_format = "PNG"
    poster_path = os.path.join(OUTPUT_DIR, "splash_poster.png")
    scene.render.filepath = poster_path
    bpy.ops.render.render(write_still=True)
    print(f"Saved splash poster: {poster_path}")

    # MP4 (H.264) 動画としてレンダリング（Blender 5.x の media_type='VIDEO' 対応）
    if hasattr(scene.render.image_settings, "media_type"):
        scene.render.image_settings.media_type = "VIDEO"
    else:
        scene.render.image_settings.file_format = "FFMPEG"
    scene.render.ffmpeg.format = "MPEG4"
    scene.render.ffmpeg.codec = "H264"
    scene.render.ffmpeg.constant_rate_factor = "MEDIUM"
    scene.render.ffmpeg.ffmpeg_preset = "GOOD"
    video_path = os.path.join(OUTPUT_DIR, "splash.mp4")
    scene.render.filepath = video_path
    bpy.ops.render.render(animation=True)
    print(f"Saved splash animation: {video_path}")


if __name__ == "__main__":
    build_splash()
