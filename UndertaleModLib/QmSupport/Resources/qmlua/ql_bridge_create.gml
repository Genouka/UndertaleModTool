// QmBridgeLayer Create event.
if (!variable_global_exists("__ql_bridge_controller")) global.__ql_bridge_controller = noone;
if (!instance_exists(global.__ql_bridge_controller)) {
    global.__ql_bridge_controller = id;
    global.__ql_bridge_ids = ds_list_create();
    global.__ql_bridge_dirty = true;
    global.__ql_bridge_frame = 0;
    global.__ql_bridge_room = room;
    if (!variable_global_exists("__ql_bridge_auto_step")) global.__ql_bridge_auto_step = true;
    if (!variable_global_exists("__ql_bridge_sync_frames")) global.__ql_bridge_sync_frames = 1;
    __ql_bridge_role = 1;
    __ql_band_index = -1;
    persistent = true;
} else {
    __ql_bridge_role = 0;
    __ql_band_index = -1;
    persistent = false;
}
