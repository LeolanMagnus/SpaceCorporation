extends SceneTree

func _shape_aabb(body: Node, ship: Node3D) -> void:
	for c in body.get_children():
		if c is CollisionShape3D:
			var cs: CollisionShape3D = c
			var sh: Shape3D = cs.shape
			var a: AABB = sh.call("get_resource_local_aabb") if sh.has_method("get_resource_local_aabb") else sh.get_local_aabb()
			var gt: Transform3D = cs.call("get_global_transform")
			var w: AABB = gt * a
			print("   ", body.name, "/", cs.name, " size=", sh.size if sh is BoxShape3D else "?",
				" world min=", w.position, " max=", w.position + w.size,
				" local min=", ship.call("to_local", w.position),
				" max=", ship.call("to_local", w.position + w.size))

func _initialize() -> void:
	var s: Node = load("res://scenes/Ship.tscn").instantiate()
	root.add_child(s)
	var ship: Node3D = s
	for p in ["Decks/DeckHull", "Decks/DeckInterior", "Decks/CabinWalls/Ceiling", "Decks/CabinWalls/WallFore",
			"Decks/Airlock/Floor", "Decks/Airlock/Ceiling", "Decks/Airlock/WallPort",
			"Decks/Airlock/WallStarboard", "Decks/Airlock/DoorExternal", "Decks/Airlock/DoorInternal",
			"Decks/AirlockR/Floor", "ShipHull"]:
		var n = ship.get_node_or_null(p)
		if n == null:
			print("MISSING ", p)
			continue
		print(p, " gp=", n.call("get_global_position"), " local=", ship.call("to_local", n.call("get_global_position")))
		if n is StaticBody3D:
			_shape_aabb(n, ship)
	var lock = ship.get_node("Decks/Airlock") as Node3D
	var center: Vector3 = lock.call("get_global_position") + Vector3.UP * 1.0
	print("lock center local=", ship.call("to_local", center))
	for cand in [Vector3(0, 1.42, 3.85), Vector3(0, 1.2, 3.6), Vector3(0, 1.05, 3.7), Vector3(0, 1.25, 3.9), Vector3(0, 1.7, 3.85)]:
		var w: Vector3 = ship.call("to_global", cand)
		print("cand ", cand, " dist_to_center=", w.distance_to(center))
	print("METRICPROBE-DONE")
	quit(0)
