class_name PlayerBrain
extends Node3D

signal player_assigned(new_player: Character)

enum CAMERA_PIVOT {OVER_SHOULDER, SPRING_ARM}
enum CAMERA_MODE {FIRST_PERSON, THIRD_PERSON, THIRD_PERSON_AIM}

@export var player: Character = null:
    set = set_player
    
@export var invert_mouse_y := true
@export_range(0.0, 1.0) var first_person_mouse_sensitivity := 0.15
@export_range(0.0, 1.0) var third_person_mouse_sensitivity := 0.25
@export_range(0.0, 8.0) var joystick_sensitivity := 2.0
@export var tilt_upper_limit := deg_to_rad(90.0)
@export var tilt_lower_limit := deg_to_rad(-90.0)
@export var zoom_sensitivity := 1.0
@export var min_zoom := 0.0
@export var max_zoom := 10.0

@onready var _ui_aim_recticle = $AimRecticle
@onready var _spring_arm: Node3D = $CameraSpringArm
@onready var _over_shoulder_pivot: Node3D = $CameraOverShoulderPivot
@onready var _spring_arm_pivot: Node3D = $CameraThirdPersonInterpolatedPivot
@onready var _camera: Camera3D = $PlayerCamera
@onready var _camera_raycast: RayCast3D = $PlayerCamera/CameraRayCast

var _camera_mode: CAMERA_MODE:
    set(camera_mode):
        if camera_mode != _camera_mode:
            _camera_mode = camera_mode
            match _camera_mode:
                CAMERA_MODE.FIRST_PERSON:
                    _camera_pivot = CAMERA_PIVOT.SPRING_ARM
                    player.set_constant_look.rpc(true)
                    _ui_aim_recticle.visible = true
                    player.set_visible(false) # TODO: Kind of hacky, should make a custom function call later
                    _zoom = 0
                
                CAMERA_MODE.THIRD_PERSON:
                    _camera_pivot = CAMERA_PIVOT.SPRING_ARM
                    player.set_constant_look.rpc(false)
                    _ui_aim_recticle.visible = false
                    player.set_visible(true) # TODO: Kind of hacky, should make a custom function call later

                CAMERA_MODE.THIRD_PERSON_AIM:
                    _camera_pivot = CAMERA_PIVOT.OVER_SHOULDER
                    player.set_constant_look.rpc(true)
                    _ui_aim_recticle.visible = true
                    player.set_visible(true) # TODO: Kind of hacky, should make a custom function call later

var _camera_pivot: CAMERA_PIVOT:
    set(camera_pivot):
        if camera_pivot != _camera_pivot:
            _camera_pivot = camera_pivot
            match _camera_pivot:
                CAMERA_PIVOT.SPRING_ARM:
                    _camera.set_pivot(_spring_arm_pivot)
                    if _zoom == 0:
                        _camera_mode = CAMERA_MODE.FIRST_PERSON
                    else:
                        _camera_mode = CAMERA_MODE.THIRD_PERSON
                
                CAMERA_PIVOT.OVER_SHOULDER:
                    _camera.set_pivot(_over_shoulder_pivot)
                    _camera_mode = CAMERA_MODE.THIRD_PERSON_AIM


var _aim_target: Vector3
var _aim_collider: Node
var _rotation_input: float
var _tilt_input: float
var _mouse_input: bool = false
var _euler_rotation: Vector3

var _zoom: float:
    get:
        return _spring_arm.spring_length
    set(zoom):
        # Don't perform zoom unless we're controlling the spring arm
        if _camera_pivot == CAMERA_PIVOT.SPRING_ARM:
            _spring_arm.spring_length = clamp(zoom, min_zoom, max_zoom)
            
            # Automatically transition between modes when performing zoom
            if player != null:
                if _zoom == min_zoom:
                    _camera_mode = CAMERA_MODE.FIRST_PERSON
                else:
                    _camera_mode = CAMERA_MODE.THIRD_PERSON
      
var _mouse_sensitivity: float:
    get:
        return lerpf(
            first_person_mouse_sensitivity,
            third_person_mouse_sensitivity,
            inverse_lerp(min_zoom, max_zoom, _zoom)
        )

func _ready() -> void:
    if player != null:
        Input.mouse_mode = Input.MOUSE_MODE_CAPTURED
    

func _unhandled_input(event: InputEvent) -> void:
    _mouse_input = event is InputEventMouseMotion and Input.get_mouse_mode() == Input.MOUSE_MODE_CAPTURED
    if _mouse_input:
        _rotation_input = -event.relative.x * _mouse_sensitivity
        _tilt_input = -event.relative.y * _mouse_sensitivity
        
    if Input.is_action_just_pressed("toggle_aim"):
        if _camera_pivot == CAMERA_PIVOT.OVER_SHOULDER:
            _camera_pivot = CAMERA_PIVOT.SPRING_ARM
        else:
            _camera_pivot = CAMERA_PIVOT.OVER_SHOULDER
    
    if Input.is_action_just_pressed("action_minor"):
        # Right-click - perform use action at aim target
        if player != null:
            player.perform_use.rpc(get_aim_target(), get_aim_collider())

    if event is InputEventMouseButton and Input.get_mouse_mode() == Input.MOUSE_MODE_VISIBLE:
        Input.set_mouse_mode(Input.MOUSE_MODE_CAPTURED)
    
    if Input.is_action_just_pressed("mouse_escape"):
        Input.set_mouse_mode(Input.MOUSE_MODE_VISIBLE)
    
    if Input.is_action_just_pressed("zoom_out"):
         _zoom += zoom_sensitivity
    
    if Input.is_action_just_pressed("zoom_in"):
         _zoom -= zoom_sensitivity
    
    if player != null:
        _rotation_input += Input.get_action_raw_strength("camera_left") -Input.get_action_raw_strength("camera_right")
        _tilt_input += Input.get_action_raw_strength("camera_up") -Input.get_action_raw_strength("camera_down")
        
        if invert_mouse_y:
            _tilt_input *= -1
        
        # Rotates camera using euler rotation
        _euler_rotation.x += _tilt_input / 100
        _euler_rotation.x = clamp(_euler_rotation.x, tilt_lower_limit, tilt_upper_limit)
        _euler_rotation.y += _rotation_input / 100

        transform.basis = Basis.from_euler(_euler_rotation)

        _rotation_input = 0.0
        _tilt_input = 0.0


func _physics_process(_delta: float) -> void:
    if player != null:
        if _camera_raycast.is_colliding():
            _aim_target = _camera_raycast.get_collision_point()
            _aim_collider = _camera_raycast.get_collider()
        else:
            _aim_target = _camera_raycast.global_transform * _camera_raycast.target_position
            _aim_collider = null
        
        # apply updates to the player
        player.set_aim_target(self.get_aim_target())
        player.set_look_basis.rpc(self.global_transform.basis)


func set_player(new_player):
    player = new_player

    # Defer until onready members (_camera, pivots, etc.) are initialized
    if not is_inside_tree():
        await ready
    await get_tree().process_frame

    if get_parent() != null:
        get_parent().remove_child(self)
    
    player.add_child(self)
    camera_setup()
    
    player_assigned.emit(new_player)


func camera_setup() -> void:
    _camera_pivot = CAMERA_PIVOT.SPRING_ARM
    _camera_mode = CAMERA_MODE.THIRD_PERSON
    _zoom = lerpf(min_zoom, max_zoom, 0.75)


func get_aim_target() -> Vector3:
    return _aim_target


func get_aim_collider() -> Node:
    if is_instance_valid(_aim_collider):
        return _aim_collider
    else:
        return null
        

func get_euler_rotation() -> Vector3:
    return _euler_rotation


func get_camera_basis() -> Basis:
    return _camera.basis
