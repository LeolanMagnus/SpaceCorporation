extends SceneTree
# Probe: load+instantiate every .tscn under res://scenes and res://tests and
# report which ones fail to parse or lose children (Godot prints "vanished"
# warnings for the '#' -comment corruption).
func walk(dir: String, out: Array):
	var da := DirAccess.open(dir)
	if da == null:
		return
	da.list_dir_begin()
	var f := da.get_next()
	while f != "":
		var p := dir.path_join(f)
		if DirAccess.dir_exists_absolute(p):
			walk(p, out)
		elif f.ends_with(".tscn"):
			out.append(p)
		f = da.get_next()

func _init():
	var files: Array = []
	walk("res://scenes", files)
	walk("res://tests", files)
	files.sort()
	var bad := 0
	for p in files:
		var r = ResourceLoader.load(p)
		if r == null:
			print("PARSE-FAIL ", p)
			bad += 1
			continue
		var s = r.instantiate()
		if s == null:
			print("INST-FAIL ", p)
			bad += 1
			continue
		s.free()
	print("checked ", files.size(), " scenes, hard failures: ", bad)
	quit()
