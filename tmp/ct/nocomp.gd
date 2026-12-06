extends SceneTree
func _init_a(p: String) -> void:
	var s: Node = load(p).instantiate()
	root.add_child(s)
	var ap = s.get_node_or_null("ShipHull/AttachPoints")
	var dk = s.get_node_or_null("Decks")
	print("### ", p)
	print("  AttachPoints children=", ap.get_child_count() if ap else "NO AP")
	print("  Decks children=", dk.get_child_count() if dk else "NO DK")
	if dk != null:
		for c in dk.get_children(): print("   -", c.name)
	s.free()
func _initialize() -> void:
	_init_a("res://scenes/Ship.tscn")
	_init_a("res://tmp/ct/ShipNocomment.tscn")
	print("NOCOMP-DONE")
	quit(0)
