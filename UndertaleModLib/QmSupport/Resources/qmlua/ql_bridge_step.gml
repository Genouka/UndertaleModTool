// QmBridgeLayer Step event. Only the controller ticks Lua and syncs bands.
if (__ql_bridge_role != 1) exit;
if (global.__ql_bridge_controller != id) exit;
if (!ql_init()) exit;
if (global.__ql_bridge_room != room) {
    global.__ql_bridge_room = room;
    global.__ql_bridge_dirty = true;
}
global.__ql_bridge_frame += 1;
var _interval = global.__ql_bridge_sync_frames;
var _need = global.__ql_bridge_dirty || (ql_band_dirty() != 0);
if (_interval > 0 && ((global.__ql_bridge_frame mod _interval) == 0)) _need = true;
if (_need) ql_bridge_sync();
if (global.__ql_bridge_auto_step) ql_step(delta_time / 1000000.0);
