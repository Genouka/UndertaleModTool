// QmBridgeLayer End Step event. Feeds GM instance bboxes and resolves collisions.
if (__ql_bridge_role != 1) exit;
if (global.__ql_bridge_controller != id) exit;
if (!ql_init()) exit;
ql_collision_reset();
with (all) {
    if (object_index != QmBridgeLayer) {
        if (sprite_index != -1 || mask_index != -1) {
            ql_collision_add_gm(id, object_index, x, y, bbox_left, bbox_top, bbox_right, bbox_bottom);
        }
    }
}
ql_collision_step();
