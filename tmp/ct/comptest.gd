extends SceneTree
func _a(p: String) -> void:
	var s: Node = load(p).instantiate()
	root.add_child(s)
	var ap = s.get_node_or_null("ShipHull/AttachPoints")
	var dk = s.get_node_or_null("Decks")
	print("### ", p, " AP=", ap.get_child_count() if ap else -1, " DK=", dk.get_child_count() if dk else -1)
	s.free()
func _initialize() -> void:
	for f in DirAccess.get_files_at("res://tmp/ct/vars"):
		if f.get_extension() == "tscn":
			_a("res://tmp/ct/vars/" + f)
	print("COMPTEST-DONE")
	quit(0)
