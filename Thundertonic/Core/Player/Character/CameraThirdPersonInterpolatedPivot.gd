extends Marker3D


# Called when the node enters the scene tree for the first time.
func _ready():
    pass # Replace with function body.

@onready var rotation_target = $"../CameraSpringArm"
@onready var radius_target = $"../CameraSpringArm/CameraThirdPersonPivot"

@export var lerp_speed := 10.0

var radius: float = 0

# Called every frame. 'delta' is the elapsed time since the previous frame.
func _process(delta):
    
#    var target_xform = target.global_transform.translated_local(offset)
    var target_radius = (radius_target.global_position - rotation_target.global_position).length()
    
    global_transform = rotation_target.global_transform
    position += global_transform.basis.z * radius
    
    radius += (target_radius - radius) * lerp_speed * delta
