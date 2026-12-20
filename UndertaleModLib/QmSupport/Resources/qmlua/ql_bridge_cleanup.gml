// QmBridgeLayer Clean Up event.
if (__ql_bridge_role == 1 && global.__ql_bridge_controller == id) {
    if (variable_global_exists("__ql_bridge_ids")) {
        var _ids = global.__ql_bridge_ids;
        for (var _i = 0; _i < ds_list_size(_ids); _i++) {
            var _old = ds_list_find_value(_ids, _i);
            if (instance_exists(_old)) instance_destroy(_old);
        }
        ds_list_clear(_ids);
    }
    global.__ql_bridge_controller = noone;
}
