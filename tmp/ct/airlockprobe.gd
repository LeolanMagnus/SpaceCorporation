extends SceneTree
func _initialize() -> void:
	var packed = load("res://tmp/ct/airlockprobe.tscn")
	var s: Node = packed.instantiate()
	root.add_child(s)
	var decks = s.get_node("Decks")
	print("Decks children=", decks.get_child_count())
	for c in decks.get_children():
		print("  ", c.name, " ", c.get_class())
	print("AIRLOCKPROBE-DONE")
	quit(0)
