extends SceneTree

# géometrie-пробник: печатает позиция инстанса шлюза и world-габариты
# всех StaticBody3D внутри Decks (в осях корабля).

func _box(cs: CollisionShape3D, ship: Node3D) -> void:
	var gt: Transform3D = cs.global_transform
	var la := cs.shape.get_aabb()
	var w: AABB = gt * la
	var a: Vector3 = ship.to_local(w.position)
	var b: Vector3 = ship.to_local(w.position + w.size)
	var lo := Vector3(minf(a.x, b.x), minf(a.y, b.y), minf(a.z, b.z))
	var hi := Vector3(maxf(a.x, b.x), maxf(a.y, b.y), maxf(a.z, b.z))
	print("      ", cs.name, " size=", (cs.shape as BoxShape3D).size if cs.shape is BoxShape3D else "?",
		" shiplocal y=[%s .. %s] x=[%s .. %s] z=[%s .. %s]" % [lo.y, hi.y, lo.x, hi.x, lo.z, hi.z])

func _body(n: Node, ship: Node3D) -> void:
	if n is StaticBody3D:
		print("  ", n.name, " localpos=", ship.to_local((n as Node3D).global_position))
		for c in n.get_children():
			if c is CollisionShape3D and c.shape != null:
				_box(c, ship)

func _initialize() -> void:
	var s: Node = load("res://scenes/Ship.tscn").instantiate()
	root.add_child(s)
	await process_frame
	await process_frame
	var ship := s as Node3D
	print("SHIP gp=", ship.global_position)
	var decks := ship.get_node("Decks") as Node3D
	print("Decks children=", decks.get_child_count())
	for c in decks.get_children():
		print("  node ", c.name, " localpos=", ship.to_local((c as Node3D).global_position))
		_body(c, ship)
		if c is Node3D:
			for g in (c as Node3D).get_children():
				_body(g, ship)
	print("AIRLOCK local=", ship.to_local((ship.get_node("Decks/Airlock") as Node3D).global_position))
	print("GEOPROBE-DONE")
	quit(0)
