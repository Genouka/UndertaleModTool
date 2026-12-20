// Starts the qmlua bridge. Idempotent while a controller exists.
if (!ql_init()) return noone;
if (variable_global_exists("__ql_bridge_controller") && instance_exists(global.__ql_bridge_controller)) {
    return global.__ql_bridge_controller;
}
if (!variable_global_exists("__ql_bridge_ids")) global.__ql_bridge_ids = ds_list_create();
if (!variable_global_exists("__ql_bridge_auto_step")) global.__ql_bridge_auto_step = true;
if (!variable_global_exists("__ql_bridge_sync_frames")) global.__ql_bridge_sync_frames = 1;
global.__ql_bridge_dirty = true;
global.__ql_bridge_frame = 0;
global.__ql_bridge_room = room;
global.__ql_bridge_controller = noone;
var _controller = instance_create_depth(0, 0, 0, QmBridgeLayer);
global.__ql_bridge_controller = _controller;
return _controller;
