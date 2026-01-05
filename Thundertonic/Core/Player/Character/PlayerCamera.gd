extends Camera3D


@export var enable_aim_raycast := true:
    get:
        return _camera_raycast.is_enabled()
    set(enabled):
        _camera_raycast.set_enabled(enabled)


var _pivot: Node = null

var _aim_target: Vector3
var _aim_normal: Vector3
var _aim_collider: Object

# temporary
@onready var rotation_target = $"../CameraSpringArm"
@onready var radius_target = $"../CameraSpringArm/CameraThirdPersonPivot"

@onready var _camera_raycast = $"CameraRayCast"


func _physics_process(_delta): 
    if enable_aim_raycast:
        _update_aim_target()


func set_pivot(pivot: Node3D):
    self._pivot = pivot
    self.reparent(pivot, false)


func get_aim_target():
    return self._aim_target


func get_aim_normal():
    return self._aim_normal


func get_aim_collider():
    return self._aim_collider
    
    
func _update_aim_target():
    if _camera_raycast.is_colliding():
        _aim_target = _camera_raycast.get_collision_point()
        _aim_normal = _camera_raycast.get_collision_normal()
        _aim_collider = _camera_raycast.get_collider()
    else:
        _aim_target = _camera_raycast.global_transform * _camera_raycast.target_position
        _aim_normal = Vector3.ZERO
        _aim_collider = null
    
    $"RaycastIndicator".position = _aim_target

#	global_transform = global_transform.interpolate_with(target_xform, lerp_speed * delta)

#	look_at(target.global_transform.origin, target.transform.basis.y)


func _on_player_brain_player_assigned(new_player: Character) -> void:
    _camera_raycast.add_exception(new_player)
