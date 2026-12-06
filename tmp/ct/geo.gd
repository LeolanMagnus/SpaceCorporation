extends SceneTree

func _init() -> void:
	pass

func _info(tag: String, n: Node, ship: Node3D) -> void:
	if n is StaticBody3D:
		for c in n.get_children():
			if c is CollisionShape3D and c.shape != null:
				var local := AABB(-c.shape.size * 0.5, c.shape.size)
				var gt: Transform3D = c.get_global_transform()
				var w: AABB = gt * local
				var o: Vector3 = ship.to_local(w.position)
				var e: Vector3 = ship.to_local(w.position + w.size)
				var lo := Vector3(minf(o.x, e.x), minf(o.y, e.y), minf(o.z, e.z))
				var hi := Vector3(maxf(o.x, e.x), maxf(o.y, e.y), maxf(o.z, e.z))
				print("%s | shiplocal min=%s max=%s" % [tag, lo, hi])
	else:
		print(tag, " (no staticbody)")

func _walk(n: Node, ship: Node3D, path: String) -> void:
	for c in n.get_children():
		var p := path + "/" + str(c.name)
		if c is StaticBody3D:
			_info(p, c, ship)
		else:
			_info(p, c, ship)
		_walk(c, ship, p)

func _initialize() -> void:
	var s: Node = load("res://scenes/Ship.tscn").instantiate()
	root.add_child(s)
	await process_frame
	await process_frame
	print("ship global=", s.get_global_position())
	_walk(s, s as Node3D, "Ship")
	print("GEO-DONE")
	quit(0)
