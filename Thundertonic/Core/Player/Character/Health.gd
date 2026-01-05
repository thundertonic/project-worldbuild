extends Node

@export var max_health := 3
@onready var current_health := max_health
@onready var label = $Label

func _ready():
    update_health()

func damage(damage_amount: int):
    current_health = max(current_health - damage_amount, 0)
    update_health()

func heal(heal_amount: int):
    current_health = min(heal_amount + current_health, max_health)
    update_health()

func update_health():
    label.set_text("Health: {health}".format({"health": current_health}))
