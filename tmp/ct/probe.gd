extends SceneTree
func _init():
  var s = ResourceLoader.load("res://scenes/Airlock.tscn").instantiate()
  var names := []
  for c in s.get_children(): names.append(String(c.name))
  print("AIRLOCK kids=", s.get_child_count(), " ", names, " hatch=", s.get_node_or_null("HatchPoint"))
  s.free()
  quit()
