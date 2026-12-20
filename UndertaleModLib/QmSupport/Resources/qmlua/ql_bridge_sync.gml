// Rebuilds native depth bands from native objects and visible GM instances.
if (!variable_global_exists("__ql_bridge_controller") || !instance_exists(global.__ql_bridge_controller)) return -1;
if (!ql_init()) return -1;
ql_band_reset_gm();
with (all) {
    if (object_index != QmBridgeLayer && visible) {
        ql_band_add_gm(depth, 0);
    }
}
var _n = ql_band_build();
if (!variable_global_exists("__ql_bridge_ids")) global.__ql_bridge_ids = ds_list_create();
var _ids = global.__ql_bridge_ids;
var _same = (ds_list_size(_ids) == _n);
if (_same) {
    for (var _i = 0; _i < _n; _i++) {
        if (!instance_exists(ds_list_find_value(_ids, _i))) {
            _same = false;
            break;
        }
    }
}
if (!_same) {
    for (var _i = 0; _i < ds_list_size(_ids); _i++) {
        var _old = ds_list_find_value(_ids, _i);
        if (instance_exists(_old)) instance_destroy(_old);
    }
    ds_list_clear(_ids);
    for (var _i = 0; _i < _n; _i++) {
        var _d = ql_band_depth(_i);
        var _b = instance_create_depth(0, 0, _d, QmBridgeLayer);
        _b.__ql_band_index = _i;
        ds_list_add(_ids, _b);
    }
} else {
    for (var _i = 0; _i < _n; _i++) {
        var _b = ds_list_find_value(_ids, _i);
        var _d = ql_band_depth(_i);
        if (_b.depth != _d) _b.depth = _d;
        _b.__ql_band_index = _i;
    }
}
global.__ql_bridge_dirty = false;
return _n;
