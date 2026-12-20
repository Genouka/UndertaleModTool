if (!variable_global_exists("__ql_dll_ready") || global.__ql_dll_ready != 1) {
    if (ql_init() != 1) return 0;
}
return external_call(global.__ql_dll_qml_obj_call2, argument0, argument1, argument2, argument3);
