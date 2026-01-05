extends Node

class_name Jump

## Jump impulse
@export var jump_initial_impulse := 8.0
## Jump impulse when player keeps pressing jump
@export var jump_additional_force := 4.5
## Jump buffer window duration in seconds
@export var jump_buffer_time := 0.2

@onready var parent = get_parent()
@onready var _is_on_floor_buffer := false
@onready var _jump_buffer_timer := 0.0
@onready var _has_buffered_jump := false
@onready var is_just_jumping := false
@onready var is_air_boosting := false
@onready var is_just_on_floor := false

func _ready():
    if !is_instance_of(parent, CharacterBody3D):
        push_warning('The Jump node is not a child of a CharacterBody3D!')

func _physics_process(delta: float) -> void:
    is_just_jumping = false
    is_air_boosting = false
    is_just_on_floor = false
    
    # Update jump buffer timer
    if _has_buffered_jump:
        _jump_buffer_timer -= delta
        if _jump_buffer_timer <= 0.0:
            _has_buffered_jump = false
    
    is_just_on_floor = parent.is_on_floor() and not _is_on_floor_buffer
    
    # Execute buffered jump on landing
    if is_just_on_floor and _has_buffered_jump:
        execute_jump()
        _has_buffered_jump = false
    
    _is_on_floor_buffer = parent.is_on_floor()

@rpc("any_peer", "call_local")
func attempt_jump() -> void:
    if parent.is_on_floor():
        execute_jump()
    else:
        # Buffer the jump if not on floor
        _has_buffered_jump = true
        _jump_buffer_timer = jump_buffer_time

func execute_jump() -> void:
    is_just_jumping = true
    parent.velocity.y += jump_initial_impulse
    # Access character skin through parent to trigger jump animation
    parent._character_skin.jump()

@rpc("any_peer", "call_local")
func attempt_air_boost() -> void:
    if parent.is_on_floor():
        is_just_jumping = true
