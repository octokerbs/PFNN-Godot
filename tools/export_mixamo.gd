## Exports Mixamo animations imported by Godot as JSON for training/build_dataset.py --mixamo.
##   godot --headless --path . -s tools/export_mixamo.gd -- res://mixamo training/data/mixamo
## Download them from mixamo.com as FBX with "In Place" unchecked. Name running clips "...run...".
extends SceneTree

const FPS := 60.0

func _init() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() != 2:
		printerr("usage: -- <res:// folder with FBX files> <output folder>")
		quit(1)
		return
	DirAccess.make_dir_recursive_absolute(args[1])
	for file in ResourceLoader.list_directory(args[0]):
		if file.get_extension().to_lower() in ["fbx", "glb", "tscn", "scn"]:
			export_scene(args[0].path_join(file), args[1])
	quit()

func export_scene(path: String, out: String) -> void:
	var scene: Node = load(path).instantiate()
	var player: AnimationPlayer = scene.find_children("*", "AnimationPlayer", true, false)[0]
	var skeleton: Skeleton3D = scene.find_children("*", "Skeleton3D", true, false)[0]
	if skeleton.find_children("*", "MeshInstance3D", true, false).is_empty():
		# "Without skin" files have no reliable T-pose: use the one of our character.
		skeleton = load("res://assets/character/model/Character.fbx").instantiate().find_children("*", "Skeleton3D", true, false)[0]
	for anim_name in player.get_animation_list():
		var anim := player.get_animation(anim_name)
		if anim.length < 0.4:
			continue
		var names := []
		var rest := []
		for b in skeleton.get_bone_count():
			names.append(skeleton.get_bone_name(b).trim_prefix("mixamorig_"))
			rest.append(flat(skeleton.get_bone_global_rest(b).origin))
		var pos := []
		var rot := []
		for f in int(anim.length * FPS):
			var globals := pose(skeleton, anim, f / FPS)
			var p := []
			var r := []
			for b in globals.size():
				p.append(flat(globals[b].origin))
				# Rotation relative to the T-pose, row by row.
				var m: Basis = globals[b].basis.orthonormalized() * skeleton.get_bone_global_rest(b).basis.orthonormalized().inverse()
				r.append([m.x.x, m.y.x, m.z.x, m.x.y, m.y.y, m.z.y, m.x.z, m.y.z, m.z.z])
			pos.append(p)
			rot.append(r)
		var target := out.path_join("%s_%s.json" % [path.get_file().get_basename(), anim_name.validate_filename()])
		var file := FileAccess.open(target, FileAccess.WRITE)
		file.store_string(JSON.stringify({"names": names, "rest": rest, "pos": pos, "rot": rot}))
		print("%s: %d frames" % [target, pos.size()])

func flat(v: Vector3) -> Array:
	return [v.x, v.y, v.z]

func pose(skeleton: Skeleton3D, anim: Animation, time: float) -> Array[Transform3D]:
	var local: Array[Transform3D] = []
	for b in skeleton.get_bone_count():
		local.append(skeleton.get_bone_rest(b))
	for t in anim.get_track_count():
		var b := skeleton.find_bone(anim.track_get_path(t).get_concatenated_subnames())
		if b < 0:
			continue
		match anim.track_get_type(t):
			Animation.TYPE_POSITION_3D: local[b].origin = anim.position_track_interpolate(t, time)
			Animation.TYPE_ROTATION_3D: local[b].basis = Basis(anim.rotation_track_interpolate(t, time))
	for b in local.size():
		var parent := skeleton.get_bone_parent(b)
		if parent >= 0:
			local[b] = local[parent] * local[b]
	return local
