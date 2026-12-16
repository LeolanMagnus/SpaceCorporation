extends Node
# Регрессия «зависание после изменения громкости эмбиента»:
# 1) SettingsMenu.tscn грузится (дубль script у корня ломал его — «can't attach script twice»);
# 2) движение слайдера Ambient не роняет и не подвешивает процесс.

func _ready() -> void:
	var scene: PackedScene = load("res://scenes/ui/SettingsMenu.tscn")
	assert(scene != null, "SettingsMenu.tscn грузится")
	var menu = scene.instantiate()
	add_child(menu)
	var sld: HSlider = menu.get_node("Panel/VBox/Grid/RowAmbient/SldAmbient")
	sld.value = -30.0  # value_changed → OnAmbientChanged → ApplyAndSave → запись конфига
	await get_tree().process_frame
	await get_tree().process_frame
	print("PROBE ambient slider ok, value=", sld.value)
	get_tree().quit()