"""Original Pro 3 illustration. Run with Blender in background mode.

blender -b -t 4 --python tools/render-pro3.py -- output_directory [--sample]
"""
import math
from pathlib import Path
import sys

import bpy
from mathutils import Matrix, Vector

args = sys.argv[sys.argv.index("--") + 1:]
out = Path(args[0]).resolve()
family = next((arg.split("=", 1)[1] for arg in args if arg.startswith("--family=")), "pro3")
if family not in {"pro3", "pro2", "pro1", "classic", "airpods3", "airpods4", "max"}:
    raise ValueError(f"Unknown AirPods family: {family}")
out.mkdir(parents=True, exist_ok=True)
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene


def material(name, color, roughness, metallic=0, coat=0):
    mat = bpy.data.materials.new(name)
    mat.diffuse_color = (*color, 1)
    mat.use_nodes = True
    shader = mat.node_tree.nodes.get("Principled BSDF")
    shader.inputs["Base Color"].default_value = (*color, 1)
    shader.inputs["Roughness"].default_value = roughness
    shader.inputs["Metallic"].default_value = metallic
    shader.inputs["Coat Weight"].default_value = coat
    return mat


white = material("Polished white shell", (.87, .88, .91), .19, coat=.40)
trim = material("Molded inner tray", (.61, .64, .69), .32, coat=.14)
tip = material("Soft silicone", (.91, .91, .91), .49)
black = material("Microphone mesh", (.012, .014, .017), .63)
inset = material("Socket interior", (.081, .086, .095), .39)
steel = material("Brushed stainless steel", (.46, .5, .54), .27, .78)
if family == "pro3":
    def mesh_finish(mat, scale, strength, specular):
        nodes = mat.node_tree.nodes
        links = mat.node_tree.links
        texture = nodes.new("ShaderNodeTexNoise")
        texture.inputs["Scale"].default_value = scale
        texture.inputs["Detail"].default_value = 1
        bump = nodes.new("ShaderNodeBump")
        bump.inputs["Strength"].default_value = strength
        bump.inputs["Distance"].default_value = .015
        links.new(texture.outputs["Fac"], bump.inputs["Height"])
        principled = nodes.get("Principled BSDF")
        links.new(bump.outputs["Normal"], principled.inputs["Normal"])
        principled.inputs["Specular IOR Level"].default_value = specular

    mesh_finish(black, 165, .55, .13)
    mesh_finish(inset, 135, .45, .23)
    mesh_finish(tip, 100, .14, .39)
    contact_trim = material("Stem contact trim", (.61, .66, .72), .31, .48)
    stem_ink = material("Ear marking", (.41, .43, .46), .61)
led = material("Status LED", (.19, .72, .32), .34)
shader = led.node_tree.nodes.get("Principled BSDF")
shader.inputs["Emission Color"].default_value = (.22, .76, .38, 1)
shader.inputs["Emission Strength"].default_value = .78 if family == "pro3" else .42


def mesh_object(name, vertices, faces, mat):
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata(vertices, [], faces)
    mesh.update()
    obj = bpy.data.objects.new(name, mesh)
    scene.collection.objects.link(obj)
    if mat:
        obj.data.materials.append(mat)
    return obj


def shell(name, sections, mat):
    """Loft a rounded rectangle along vertically changing sections."""
    vertices = []
    quarter_steps = 20
    count = quarter_steps * 4
    for z, w, d, r in sections:
        for corner, (sx, sy) in enumerate(((1, 1), (-1, 1), (-1, -1), (1, -1))):
            for j in range(quarter_steps):
                a = math.pi * (corner / 2 + j / (2 * (quarter_steps - 1)))
                vertices.append((sx * (w / 2 - r) + r * math.cos(a),
                                 sy * (d / 2 - r) + r * math.sin(a), z))
    faces = [tuple(reversed(range(count)))]
    for i in range(len(sections) - 1):
        for j in range(count):
            k = (j + 1) % count
            faces.append((i * count + j, i * count + k,
                          (i + 1) * count + k, (i + 1) * count + j))
    faces.append(tuple(range(len(vertices) - count, len(vertices))))
    obj = mesh_object(name, vertices, faces, mat)
    for face in obj.data.polygons[1:-1]:
        face.use_smooth = True
    return obj


def ellipsoid(name, loc, scale, mat=None, rot=(0, 0, 0)):
    bpy.ops.mesh.primitive_uv_sphere_add(segments=48, ring_count=24, location=loc)
    obj = bpy.context.object
    obj.name = name
    obj.scale = scale
    obj.rotation_euler = rot
    if mat:
        obj.data.materials.append(mat)
    for face in obj.data.polygons:
        face.use_smooth = True
    return obj


def carve(obj, tool):
    bpy.context.view_layer.objects.active = obj
    modifier = obj.modifiers.new("Formed recess", "BOOLEAN")
    modifier.operation = "DIFFERENCE"
    modifier.object = tool
    bpy.ops.object.modifier_apply(modifier=modifier.name)
    bpy.data.objects.remove(tool, do_unlink=True)


def pivot(name, loc=(0, 0, 0)):
    obj = bpy.data.objects.new(name, None)
    scene.collection.objects.link(obj)
    obj.location = loc
    return obj


def attach(obj, parent):
    bpy.context.view_layer.update()
    matrix = obj.matrix_world.copy()
    obj.parent = parent
    obj.matrix_world = matrix


body_sections = [
    (0, 4.45, 1.37, .51), (.04, 4.83, 1.54, .57), (.12, 5.18, 1.74, .64),
    (.23, 5.53, 1.91, .70), (.39, 5.82, 2.05, .75), (.60, 6.04, 2.15, .78),
    (.84, 6.17, 2.20, .83), (1.15, 6.22, 2.21, .85), (2.67, 6.22, 2.21, .85),
    (2.89, 6.21, 2.20, .83), (3.01, 6.17, 2.17, .80),
    (3.08, 6.11, 2.10, .77), (3.105, 6.01, 2.01, .73),
]
if family == "pro3":
    body_sections[:7] = [
        (0, 3.84, 1.25, .51), (.035, 4.34, 1.45, .57), (.102, 4.86, 1.67, .63),
        (.22, 5.33, 1.86, .70), (.39, 5.73, 2.02, .75), (.60, 6.01, 2.13, .78),
        (.84, 6.16, 2.19, .83),
    ]
body = shell("Case lower shell", body_sections, white)

tray = shell("Case insert", [
    (2.91, 5.95, 1.91, .70), (3.088, 5.98, 1.98, .71),
    (3.129, 5.91, 1.91, .69), (3.138, 5.78, 1.81, .66),
], trim)

lid = pivot("Lid hinge", (0, .92, 3.12))
lid_sections = [
    (3.16, 5.96, 2.00, .73), (3.18, 6.12, 2.12, .77),
    (3.24, 6.19, 2.18, .81), (3.36, 6.22, 2.21, .83), (3.83, 6.20, 2.19, .81),
    (4.10, 6.10, 2.13, .77), (4.31, 5.89, 2.02, .72), (4.49, 5.60, 1.84, .64),
    (4.62, 5.21, 1.62, .57), (4.68, 4.85, 1.44, .49), (4.70, 4.59, 1.34, .46),
]
if family == "pro3":
    lid_sections[0] = (3.145, 6.06, 2.08, .76)
    lid_sections[-5:] = [
        (4.31, 5.82, 2, .72), (4.49, 5.39, 1.78, .62), (4.61, 4.91, 1.56, .55),
        (4.68, 4.39, 1.38, .48), (4.70, 3.95, 1.28, .44),
    ]
lid_shell = shell("Lid outer shell", lid_sections, white)
lid_insert = shell("Lid insert", [
    (3.13, 5.63, 1.73, .62), (3.139, 5.86, 1.89, .69), (3.17, 5.98, 1.99, .73),
    (3.25, 6.01, 2.02, .74),
], trim)

for side in (-1, 1):
    x = side * 1.49
    carve(body, ellipsoid("Tray tool", (x, -.01, 3.20), (1.23, .73, .90)))
    carve(tray, ellipsoid("Tray tool", (x, -.01, 3.20), (1.25, .756, .90)))
    carve(lid_shell, ellipsoid("Lid tool", (x, -.02, 3.04), (1.25, .76, .78)))
    carve(lid_insert, ellipsoid("Lid tool", (x, -.02, 3.04), (1.26, .77, .79)))
    ellipsoid("Recess contact", (x, -.14, 2.32), (.21, .10, .035), steel)

attach(lid_shell, lid)
attach(lid_insert, lid)
ellipsoid("Hinge", (0, .955, 3.13), (1.05, .17, .125), steel)
ellipsoid("Front indicator", (0, -1.105, 2.49), (.065, .023, .065), led)
for z in (1.98, 2.31):
    ellipsoid("Lanyard loop rim", (3.103, .2, z), (.035, .135, .147), steel)
    ellipsoid("Lanyard loop opening", (3.129, .2, z), (.021, .084, .094), inset)


def vent_surface(earpiece, side, parent):
    """Lay an angled acoustic mesh over the curvature of the shell."""
    vertices = []
    angle = side * (.36 if family == "pro3" else .68)
    horizontal, vertical = (.094, .148) if family == "pro3" else (.106, .25)
    offset_x, offset_z = (.264, .288) if family == "pro3" else (.145, .23)
    rotation = earpiece.rotation_euler.to_matrix()
    for i in range(37):
        a = math.tau * max(0, i - 1) / 36
        u, v = (0, 0) if i == 0 else (horizontal * math.cos(a), vertical * math.sin(a))
        x = side * offset_x + u * math.cos(angle) - v * math.sin(angle)
        z = offset_z + u * math.sin(angle) + v * math.cos(angle)
        sx, sy, sz = earpiece.scale
        y = -sy * math.sqrt(max(0, 1 - (x / sx)**2 - (z / sz)**2)) - .013
        vertices.append(earpiece.location + rotation @ Vector((x, y, z)))
    faces = [(0, 1 + (i + 1) % 36, i + 1) for i in range(36)]
    attach(mesh_object("Acoustic vent", vertices, faces, black), parent)


def pro3_tip(name, side, root):
    """Mold the sleeve around an open bore with a recessed acoustic grille."""
    axis = Vector((-side * .865, -.479, -.143)).normalized()
    horizontal = axis.cross(Vector((0, 0, 1))).normalized()
    vertical = axis.cross(horizontal)
    center = Vector((0, -.10, .105))
    profile = [
        (.38, .263, .271), (.49, .287, .299), (.59, .335, .348), (.70, .352, .365),
        (.81, .341, .354), (.92, .306, .320), (1.003, .252, .271),
        (1.038, .217, .236), (1.041, .174, .194), (1.033, .155, .177),
        (1.005, .145, .165), (.962, .142, .161), (.889, .138, .157),
    ]
    count = 48
    vertices = [
        center + axis * depth + horizontal * (width * math.cos(angle)) + vertical * (height * math.sin(angle))
        for depth, width, height in profile
        for angle in (math.tau * j / count for j in range(count))
    ]
    faces = [
        (i * count + j, i * count + (j + 1) % count, (i + 1) * count + (j + 1) % count, (i + 1) * count + j)
        for i in range(len(profile) - 1) for j in range(count)
    ]
    silicone = mesh_object(name + " silicone sleeve", vertices, faces, tip)
    for face in silicone.data.polygons:
        face.use_smooth = True
    attach(silicone, root)
    grille = ellipsoid(name + " recessed speaker mesh", center + axis * .887, (.140, .161, .021), inset)
    grille.rotation_euler = axis.to_track_quat("Z", "Y").to_euler()
    attach(grille, root)


def earbud(side):
    name = "Left" if side == -1 else "Right"
    root = pivot(name + " earbud")
    angle = (0, side * -.26, 0)
    earpiece = ellipsoid(name + " earpiece", (side*.10, 0, .13),
                         (.713, .565, .646) if family == "pro3" else (.68, .52, .61), white, angle)
    vent_surface(earpiece, side, root)
    attach(earpiece, root)
    stem_sections = [
        (-1.67, .25, .23, .102), (-1.63, .32, .29, .135), (-1.56, .36, .32, .145),
        (-1.28, .37, .34, .153), (-.54, .44, .39, .177), (-.27, .49, .42, .187),
        (-.04, .45, .41, .183),
    ]
    if family == "classic":
        stem_sections = [(z * 1.62, w * .93, d * .93, r * .93) for z, w, d, r in stem_sections]
    elif family == "pro3":
        stem_sections = [
            (-1.57, .205, .196, .090), (-1.557, .278, .26, .12),
            (-1.53, .322, .302, .14), (-1.46, .349, .324, .154),
            (-.96, .362, .335, .158), (-.49, .404, .372, .17),
            (-.24, .458, .410, .183), (-.04, .457, .408, .182),
        ]
    stem = shell(name + " stem", stem_sections, white)
    stem.location = (side * (.19 if family == "pro3" else .28), .12, 0)
    stem.rotation_euler = (.095, -side * .086, 0) if family == "pro3" else (.14, -side * .22, 0)
    attach(stem, root)
    if family == "pro3":
        stem.data.materials.append(contact_trim)
        for face in stem.data.polygons:
            if face.center.z <= -1.53:
                face.material_index = 1
        marking = bpy.data.curves.new(name + " marking", "FONT")
        marking.body = "L" if side == -1 else "R"
        marking.align_x = "CENTER"
        marking.align_y = "CENTER"
        marking.size = .137
        marking.materials.append(stem_ink)
        text = bpy.data.objects.new(name + " marking", marking)
        scene.collection.objects.link(text)
        text.parent = stem
        text.location = (0, -.168, -.925)
        text.rotation_euler.x = math.pi / 2
        bpy.context.view_layer.objects.active = text
        bpy.ops.object.select_all(action="DESELECT")
        text.select_set(True)
        bpy.ops.object.convert(target="MESH")
        bpy.context.view_layer.update()
        cap = ellipsoid(name + " stem contact", stem.matrix_world @ Vector((0, 0, -1.553)), (.119, .105, .022), steel)
        cap.rotation_euler = stem.rotation_euler
        attach(cap, root)
    else:
        stem_end = -2.63 if family == "classic" else -1.56
        attach(ellipsoid(name + " stem grille", (side * (.84 if family == "classic" else .615), .34, stem_end),
                         (.117, .106, .045), steel), root)
        attach(ellipsoid(name + " upper vent", (side*.42, .26, .59), (.13, .05, .13), black, (.38, 0, 0)), root)
    # Molded silicone tip around a recessed sound outlet.
    if family == "pro3":
        pro3_tip(name, side, root)
    elif family.startswith("pro"):
        tip_center = (-side*.59, -.12, -.045)
        attach(ellipsoid(name + " silicone", tip_center, (.40, .375, .377), tip, (0, side * .21, 0)), root)
        attach(ellipsoid(name + " sound outlet", (-side*.91, -.167, -.055), (.087, .215, .21), inset, (0, side * .2, 0)), root)
    else:
        attach(ellipsoid(name + " molded speaker", (-side*.33, -.074, -.04), (.44, .475, .42), white,
                         (0, side * .25, 0)), root)
        attach(ellipsoid(name + " flush grille", (-side*.655, -.272, -.04), (.087, .19, .237), black,
                         (0, side * .18, -side * .54)), root)
    return root


buds = [earbud(-1), earbud(1)]


def place_bud(bud, side, seated):
    if seated:
        bud.location = (side * 1.51, .015, 3.235)
        bud.rotation_euler = (-.23, side * .09, side * .11)
    else:
        bud.location = (side * 4.12, -.75, 3.13)
        bud.rotation_euler = (-.08, -side * .12, -side * .21)


def point_at(obj, point):
    obj.rotation_euler = (Vector(point) - obj.location).to_track_quat("-Z", "Y").to_euler()


def area(name, location, power, color, size, size_y, aim=(0, 0, 2.4)):
    light = bpy.data.lights.new(name, "AREA")
    light.energy = power
    light.color = color
    light.shape = "RECTANGLE"
    light.size = size
    light.size_y = size_y
    obj = bpy.data.objects.new(name, light)
    scene.collection.objects.link(obj)
    obj.location = location
    point_at(obj, aim)


area("Key softbox", (-5, -7, 9), 1300, (.95, .97, 1), 6.4, 4.6)
area("Fill softbox", (5, -3, 6), 395 if family == "pro3" else 530, (1, .98, .94), 5, 5)
area("Rear strip", (1, 5, 7.5), 1100, (.86, .92, 1), 6.2, 2)
area("Low white bounce", (-1, -6, 1.4), 65, (.89, .94, 1), 6, 3)
area("Tall strip reflection", (-4.7, -5, 4.1), 210, (1, .98, .96), 1.1, 6)

world = bpy.data.worlds.new("Neutral studio")
scene.world = world
world.use_nodes = True
world.node_tree.nodes["Background"].inputs[0].default_value = (.4, .43, .49, 1)
world.node_tree.nodes["Background"].inputs[1].default_value = .22 if family == "pro3" else .33

camera = bpy.data.objects.new("Product camera", bpy.data.cameras.new("Product camera"))
scene.collection.objects.link(camera)
camera.location = (3.0, -16.0, 8.85)
point_at(camera, (0, 0, 2.62))
camera.data.type = "ORTHO"
camera.data.ortho_scale = 11.65
scene.camera = camera

scene.render.engine = "CYCLES"
scene.cycles.samples = 32
scene.cycles.use_denoising = True
cycles = bpy.context.preferences.addons["cycles"].preferences
try:
    cycles.compute_device_type = "OPTIX"
    cycles.get_devices()
    for device in cycles.devices:
        device.use = device.type == "OPTIX"
    if any(device.use for device in cycles.devices):
        scene.cycles.device = "GPU"
except (RuntimeError, TypeError, ValueError):
    pass
scene.render.film_transparent = True
scene.render.resolution_x = 384
scene.render.resolution_y = 212
scene.render.resolution_percentage = 100
scene.view_settings.view_transform = "AgX"
scene.view_settings.look = "AgX - Medium High Contrast"
scene.view_settings.exposure = .35
scene.render.image_settings.file_format = "PNG"
scene.render.image_settings.color_mode = "RGBA"

def headphones():
    aluminum = material("Satin aluminum", (.77, .79, .83), .31, .58)
    cloth = material("Woven cushion", (.52, .54, .57), .88)
    band = material("Warm white headband", (.82, .83, .83), .46)
    parts = set()
    sections, circumference = 64, 20
    verts = []
    for i in range(sections + 1):
        arc = math.pi * i / sections
        for j in range(circumference):
            angle = math.tau * j / circumference
            radius = .11 + .10 * math.sin(arc)
            verts.append(((2.62 + radius * math.cos(angle)) * math.cos(arc),
                          .62 * math.sin(angle),
                          3.04 + (3.65 + radius * math.cos(angle)) * math.sin(arc)))
    faces = [(i * circumference + j, i * circumference + (j + 1) % circumference,
              (i + 1) * circumference + (j + 1) % circumference, (i + 1) * circumference + j)
             for i in range(sections) for j in range(circumference)]
    arch = mesh_object("Cushioned mesh headband", verts, faces, band)
    for face in arch.data.polygons:
        face.use_smooth = True
    parts.add(arch)
    for side in (-1, 1):
        parts.add(ellipsoid("Telescoping arm", (side * 2.66, .02, 3.12), (.18, .17, .93), steel,
                            (0, side * .13, 0)))
        cup = shell("Aluminum cup", [
            (-.51, 1.95, 2.66, .70), (-.46, 2.16, 2.91, .80), (-.33, 2.29, 3.01, .89),
            (.13, 2.32, 3.03, .93), (.28, 2.20, 2.94, .88), (.33, 2.07, 2.79, .83),
        ], aluminum)
        pad = shell("Fabric ear cushion", [
            (-.04, 2.10, 2.84, .88), (.12, 2.19, 2.96, .94),
            (.37, 2.15, 2.90, .92), (.49, 1.98, 2.77, .87),
        ], cloth)
        pad.location.z = .34
        carve(pad, ellipsoid("Ear cushion recess", (0, 0, .89), (.72, 1.09, .56)))
        hinge = pivot("Cup hinge")
        attach(cup, hinge)
        attach(pad, hinge)
        hinge.rotation_euler = (math.radians(82), 0, side * -math.radians(27))
        hinge.location = (side * 2.26, -.03, 1.93)
        parts.update((cup, pad))
    return parts


def render_hardware():
    """Render the isolated pieces used in Parity's desktop package."""
    case_objects = set(scene.objects) - set(buds)
    for bud in buds:
        case_objects.difference_update(bud.children_recursive)
    studio = {obj for obj in case_objects if obj.type in {"CAMERA", "LIGHT"}}
    case_objects.difference_update(studio)

    def shot(name, shown, resolution, position, target, framing):
        for obj in scene.objects:
            if obj.type == "MESH":
                obj.hide_render = obj not in shown
        scene.render.resolution_x, scene.render.resolution_y = resolution
        camera.location = position
        point_at(camera, target)
        camera.data.ortho_scale = framing
        scene.render.filepath = str(out / (name + ".png"))
        bpy.ops.render.render(write_still=True)

    if family == "max":
        shot("headphone", headphones(), (470, 470), (5.4, 15, 6.25), (0, 0, 3.68), 7.7)
        return
    lid.rotation_euler.x = 0
    if family != "pro3":
        dimensions = {
            "pro2": (1.00, 1.0, .96), "pro1": (1.00, 1.0, .96),
            "classic": (.73, .92, 1.15), "airpods3": (.91, .95, .97), "airpods4": (.84, .9, .91),
        }[family]
        warp = Matrix.Diagonal((*dimensions, 1))
        if family != "pro2":
            case_objects = {piece for piece in case_objects if not piece.name.startswith("Lanyard")}
        if family == "classic":
            case_objects = {piece for piece in case_objects if piece.name != "Front indicator"}
        bpy.context.view_layer.update()
        original = {piece: piece.matrix_world.copy() for piece in case_objects if piece.type == "MESH"}
        for piece, pose in original.items():
            piece.matrix_world = warp @ pose
    case_aim = (0, 0, 2.72) if family == "classic" else (0, 0, 2.35)
    shot("case", case_objects, (480, 360), (0.13, -17, 3.65 if family == "classic" else 3.35),
         case_aim, 7.8 if family == "classic" else 7.1)
    if family == "pro3":
        lid.rotation_euler.x = math.radians(-100)
        seated_buds = set()
        for side, bud in zip((-1, 1), buds):
            place_bud(bud, side, True)
            seated_buds.update(bud.children_recursive)
        shot("case-open", case_objects | seated_buds, (520, 440), (3.7, -16, 7.3), (0, 0, 3.03), 7.9)
        lid.rotation_euler.x = 0
    shader.inputs["Base Color"].default_value = (.91, .42, .043, 1)
    shader.inputs["Emission Color"].default_value = (.91, .38, .032, 1)
    if family != "classic":
        shot("case-charging", case_objects, (480, 360), (0.13, -17, 3.35), (0, 0, 2.35), 7.1)
    for name, side, bud in zip(("left", "right"), (-1, 1), buds):
        bud.location = (0, 0, 2.9)
        bud.rotation_euler = (0, side * .02, 0) if family == "pro3" else (0, -side * .11, side * .18)
        if family == "classic":
            shot(name, set(bud.children_recursive), (205, 360), (side * -2.1, -12, 3.9), (0, 0, 1.96), 3.75)
        elif family == "pro3":
            shot(name, set(bud.children_recursive), (280, 340), (-side * 5.1, -12, 4.55), (0, 0, 2.43), 2.84)
        else:
            shot(name, set(bud.children_recursive), (206, 310), (side * -2.1, -12, 4.2), (0, 0, 2.38), 2.95)


if "--hardware" in args:
    render_hardware()
    sys.exit()


FRAME_COUNT = 20
sample = "--sample" in args
for mask in ((3, 0) if sample else range(4)):
    for index, bud in enumerate(buds):
        place_bud(bud, -1 if index == 0 else 1, bool(mask & (1 << index)))
    for frame in ((0, FRAME_COUNT - 1) if sample else range(FRAME_COUNT)):
        lid.rotation_euler.x = math.radians(-108 * frame / (FRAME_COUNT - 1))
        scene.render.filepath = str(out / f"{mask}-{frame:02}.png")
        bpy.ops.render.render(write_still=True)
