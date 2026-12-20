if (!variable_global_exists("__ql_dll_ready") || global.__ql_dll_ready != 1) {
    if (ql_init() != 1) return "";
}
return external_call(global.__ql_dll_qml_obj_get_string, argument0, argument1, argument2);
