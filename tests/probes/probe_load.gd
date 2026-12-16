extends SceneTree
func _init() -> void:
	var tres = ResourceLoader.load("res://scenes/ships/ShipReplication.tres")
	print("tres=", tres)
	if tres != null:
		print("props=", (tres as SceneReplicationConfig).GetProperties().Length)
	var sc = ResourceLoader.load("res://scenes/ships/Ship.tscn")
	print("scene=", sc)
	quit()
