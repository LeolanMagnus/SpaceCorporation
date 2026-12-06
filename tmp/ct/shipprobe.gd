extends SceneTree
func _walk(n: Node, depth: int) -> void:
	var info := "  ".repeat(depth) + str(n.name) + " <" + n.get_class() + ">"
	if n is CollisionShape3D:
		var shp: CollisionShape3D = n
		var tr := shp.global_transform
		info += " shape=%s pos=%s rot=%s scale=%s" % [shp.shape.get_class(), tr.origin, tr.basis, shp.scale]
	print(info)
	for c in n.get_children():
		_walk(c, depth + 1)

func _initialize() -> void:
	var packed = load("res://scenes/Ship.tscn")
	var s: Node = packed.instantiate()
	root.add_child(s)
	print("=== TREE ===")
	_walk(s, 0)
	print("SHIPPROBE-DONE")
	quit(0)
