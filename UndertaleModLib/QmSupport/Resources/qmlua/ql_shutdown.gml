if (!variable_global_exists("__ql_dll_ready") || global.__ql_dll_ready != 1) return 1;
var __r = external_call(global.__ql_dll_qml_shutdown);
global.__ql_dll_ready = 0;
return __r;
