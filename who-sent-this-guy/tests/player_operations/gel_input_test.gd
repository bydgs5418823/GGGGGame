extends SceneTree

const LAB := preload("res://tests/player_operations/player_operations_test.tscn")

func _initialize() -> void:
    call_deferred("run")

func frames(count: int) -> void:
    for i in count:
        await physics_frame

func key(code: Key, pressed: bool) -> void:
    var event := InputEventKey.new()
    event.keycode = code
    event.pressed = pressed
    root.push_input(event, true)

func tap(code: Key) -> void:
    key(code, true)
    key(code, false)

func click() -> void:
    var event := InputEventMouseButton.new()
    event.button_index = MOUSE_BUTTON_LEFT
    event.position = root.get_visible_rect().get_center()
    event.pressed = true
    root.push_input(event, true)
    event.pressed = false
    root.push_input(event, true)

func run() -> void:
    var lab := LAB.instantiate()
    root.add_child(lab)
    await frames(20)
    if Input.mouse_mode == Input.MOUSE_MODE_VISIBLE:
        click()
    var cage: Node3D = lab.get_node("Cage")
    var player: Node3D = lab.get_node("Player")
    var inventory: Label = lab.find_child("Inventory", true, false)
    var result: Label = lab.find_child("Result", true, false)
    var origin := cage.global_position
    var player_origin := player.global_position
    tap(KEY_Q)
    click()
    await frames(5)
    if not inventory.text.contains("1/3") or not result.text.contains("已发射"):
        push_error("Expected a confirmed click-to-fire from the spawn crosshair: " + result.text)
        quit(1)
        return
    tap(KEY_E)
    tap(KEY_Q)
    tap(KEY_Q)
    tap(KEY_V)
    key(KEY_A, true)
    await frames(50)
    key(KEY_A, false)
    await frames(5)
    if (not inventory.text.contains("1/3") or not result.text.contains("连接 2")
            or cage.global_position.distance_to(origin) > 0.01
            or player.global_position.distance_to(player_origin) < 0.8):
        push_error("Movement, E, Q or V changed gel stock, attachment or cargo position")
        quit(1)
        return
    print("GEL INPUT PASS: confirmed 1/3, two links, player travel %.2f m, cage drift %.3f m" %
        [player.global_position.distance_to(player_origin), cage.global_position.distance_to(origin)])
    quit()
