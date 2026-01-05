extends Node

@onready var parent = get_parent()

func _ready():
    if !is_instance_of(parent, CharacterBody3D):
        push_warning('The Knockback node is not a child of a CharacterBody3D!')

func upward_knock(from: Node3D, magnitude: float):
    print(from.get_global_position())
    print(parent.get_global_position())
    var diff = parent.get_global_position() - from.get_global_position()
    diff.y = 0
    parent.velocity += diff.normalized() * magnitude
    parent.velocity += Vector3.UP * magnitude / 2
