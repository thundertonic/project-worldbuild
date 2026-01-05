class_name Character
extends CharacterBody3D

signal weapon_switched(weapon_name: String)
signal collided_with_object(object: Node) # TODO: doesn't seem to fire anywhere yet

enum WEAPON_TYPE { DEFAULT, GRENADE }

@export var mass := 40
@export var push_force := 500
## Character maximum run speed on the ground.
@export var move_speed := 4.32
## Speed of shot bullets.
@export var bullet_speed := 10.0
## Forward impulse after a melee attack.
@export var attack_impulse := 10.0
## Movement acceleration (how fast character achieve maximum speed)
@export var acceleration := 4.0

## Player model rotaion speed
@export var rotation_speed := 12.0
## Minimum horizontal speed on the ground. This controls when the character's animation tree changes 
## between the idle and running states.
@export var stopping_speed := 1.0
## Max throwback force after player takes a hit
@export var max_throwback_force := 15.0

@onready var _rotation_root: Node3D = $CharacterRotationRoot
@onready var _attack_animation_player: AnimationPlayer = $CharacterRotationRoot/MeleeAnchor/AnimationPlayer
@onready var _character_skin: CharacterSkin = $CharacterRotationRoot/CharacterSkin
@onready var _step_sound: AudioStreamPlayer3D = $StepSound
@onready var _landing_sound: AudioStreamPlayer3D = $LandingSound
@onready var _jump: Jump = $Jump

@onready var _world_edit = $WorldEdit

@onready var _move_direction := Vector3.ZERO
@onready var _last_strong_direction := Vector3.FORWARD
@onready var _gravity: float = ProjectSettings.get("physics/3d/default_gravity")

# multiplayer-oriented code
@onready var _peer_id := 1

@onready var is_just_attacking := false

# these must be controlled by external sources
@onready var _aim_target := Vector3.ZERO
@onready var _look_basis := Basis.IDENTITY

# if false, player's skin will ignore look direction
# if true, player's skin will always follow look direction
@onready var _constant_look := false


@rpc("authority", "call_local", "reliable", 0)
func set_peer_id(id):
    print("setting id... %s: %s -> %s" % [multiplayer.multiplayer_peer.get_unique_id(), self._peer_id, id])
    self._peer_id = id
    
    if id == multiplayer.multiplayer_peer.get_unique_id():
        get_tree().get_nodes_in_group("player_controller")[0].set_player(self)


func get_peer_id():
    return self._peer_id


func set_aim_target(val):
    self._aim_target = val


@rpc("any_peer", "call_local")
func set_look_basis(val):
    self._look_basis = val


@rpc("any_peer", "call_local")
func set_constant_look(val):
    self._constant_look = val


func _ready() -> void:
    emit_signal("weapon_switched", WEAPON_TYPE.keys()[0])


func _physics_process(delta: float) -> void:
    is_just_attacking = false
    
    # TODO: maybe doesn't have good performance if checked every physics frame
    if multiplayer.multiplayer_peer.get_unique_id() == self._peer_id:
        # Get input and movement state
        if Input.is_action_just_pressed("attack"):
            attack.rpc()
        
        if Input.is_action_just_pressed("jump"):
            _jump.attempt_jump.rpc()
            
        start_moving.rpc(_get_camera_oriented_input())
    
    # To not orient quickly to the last input, we save a last strong direction,
    # this also ensures a good normalized value for the rotation basis.
    if _move_direction.length() > 0.2:
        _last_strong_direction = _move_direction.normalized()
    if _constant_look:
        _last_strong_direction = _look_basis * Vector3.BACK
    
    _orient_to_direction(_last_strong_direction, delta)
    
    # We separate out the y velocity to not interpolate on the gravity
    var y_velocity := velocity.y
    velocity.y = 0.0
    velocity = velocity.lerp(_move_direction * move_speed, acceleration * delta)
    if _move_direction.length() == 0 and velocity.length() < stopping_speed:
        velocity = Vector3.ZERO
    velocity.y = y_velocity
    
    velocity.y -= _gravity * delta
    
    # Set character animation
    if not is_on_floor() and velocity.y < 0:
        _character_skin.fall()
        
    # is_just_jumping condition prevents the jump animation from being prematurely interrupted
    elif is_on_floor() and not _jump.is_just_jumping:
        var xz_velocity := Vector3(velocity.x, 0, velocity.z)
        if xz_velocity.length() > stopping_speed:
            _character_skin.set_moving(true)
            _character_skin.set_moving_speed(inverse_lerp(0.0, move_speed, xz_velocity.length()))
        else:
            _character_skin.set_moving(false)
    
    if _jump.is_just_on_floor:
        _landing_sound.play()
        
    var position_before := global_position
    move_and_slide()
    var position_after := global_position
    
    # If velocity is not 0 but the difference of positions after move_and_slide is,
    # character might be stuck somewhere!
    var delta_position := position_after - position_before
    var epsilon := 0.001
    if delta_position.length() < epsilon and velocity.length() > epsilon:
        global_position += get_wall_normal() * 0.1
        
    # mechanism for pushing rigid bodies
    for i in get_slide_collision_count():
        var collision = get_slide_collision(i)
        var num = collision.get_collision_count()
        
        var collided = {}

        $DebugLabel.set_text("Not applying force")
        
        for j in num:
            var collider = collision.get_collider(j)
            if collider not in collided:
                collided[collider] = null
                #dbg += "%s " % collider
                if collider is RigidBody3D:
                    #dbg += "(applied force %s)" % (collision.get_remainder().normalized() * push_force)
                    collider.apply_central_force(-collision.get_normal(j) * push_force)


# Projects b onto a plane defined by normal
func _project_onto_plane(b: Vector3, normal: Vector3) -> Vector3:
    return b - b.project(normal)

# TODO: limit to only the peer who has the same ID
@rpc("any_peer", "call_local")
func start_moving(move_direction) -> void:
    # length is limited to prevent cheating: control vector of move direction should never exceed 1
    _move_direction = move_direction.limit_length(1)

 
func apply_impulse(force: Vector3) -> void:
    velocity += force / mass
       

@rpc("any_peer", "call_local")
func attempt_air_boost() -> void:
    _jump.attempt_air_boost.rpc()


@rpc("any_peer", "call_local")
func attack() -> void:
    if not _attack_animation_player.is_playing():
        _attack_animation_player.play("Attack")
        _character_skin.punch()
        
        if is_on_floor():
            velocity = _project_onto_plane(_look_basis * Vector3.BACK, get_floor_normal()).normalized() * attack_impulse
        else:
            velocity = _rotation_root.transform.basis * Vector3.BACK * attack_impulse
        
        print(get_floor_normal(), velocity)


## Called by PlayerBrain when a "use" action is requested
## use_position: The world position where the action should be performed
## target: The node being targeted (can be null)
@rpc("any_peer", "call_local")
func perform_use(use_position: Vector3, target: Node) -> void:
    # For now, the "Use" action is hard-coded to perform world editing
    # In the future, this could check which action is currently active
    if (_world_edit != null):
        _world_edit.PerformUse(use_position, target)


func _get_camera_oriented_input() -> Vector3:
    if _attack_animation_player.is_playing():
        return Vector3.ZERO

    var raw_input := Input.get_vector("move_left", "move_right", "move_up", "move_down")

    var input := Vector3.ZERO
    # This is to ensure that diagonal input isn't stronger than axis aligned input
    input.x = -raw_input.x * sqrt(1.0 - raw_input.y * raw_input.y / 2.0)
    input.z = -raw_input.y * sqrt(1.0 - raw_input.x * raw_input.x / 2.0)

    input = input.rotated(Vector3.UP, _look_basis.get_euler().y)
    input.y = 0.0
    return input


func play_foot_step_sound() -> void:
    _step_sound.pitch_scale = randfn(1.2, 0.2)
    _step_sound.play()


@rpc("any_peer", "call_local")
func _orient_to_direction(direction: Vector3, delta: float) -> void:
    var left_axis := Vector3.UP.cross(direction)
    var rotation_basis := Basis(left_axis, Vector3.UP, direction).get_rotation_quaternion()
    var model_scale := _rotation_root.transform.basis.get_scale()
    _rotation_root.transform.basis = Basis(_rotation_root.transform.basis.get_rotation_quaternion().slerp(rotation_basis, delta * rotation_speed)).scaled(
        model_scale
    )
