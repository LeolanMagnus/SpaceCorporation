import re, subprocess, sys
head=open('tmp/ct/head.tscn',encoding='utf-8',newline='').read()
new=open('scenes/Ship.tscn',encoding='utf-8',newline='').read()
sys.path.insert(0,'tools')
import importlib.util
# reuse the script's helpers by exec-ing only its top part? simpler: replicate steps by diff regions
def segs(s):
    keys=['[sub_resource type="BoxShape3D" id="BoxShape3D_hull"]','[node name="Ship" type="RigidBody3D"',
          '[node name="CollisionShape3D" type="CollisionShape3D" parent="."','[node name="AttachPoints"',
          '[node name="Seat" parent="ShipHull/AttachPoints"','[node name="Decks" type="Node3D" parent="."',
          '[node name="HatchPoint" parent="Decks/AirlockR" index="6"]','[node name="ControlPanel" parent="."',
          'SeatPath']
    return {k:s.index(k) if k in s else None for k in keys}
print('head idx', segs(head))
print('new  idx', segs(new))
