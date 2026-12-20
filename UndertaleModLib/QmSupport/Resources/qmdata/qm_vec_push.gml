if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __h = argument0;
    var __vt = 2;
    var __vn = argument1;
    var __vs = "";
    if (is_string(argument1)) { __vt = 3; __vn = 0; __vs = argument1; }
    else if (is_bool(argument1)) { __vt = 1; __vn = (argument1 ? 1 : 0); }
    else if (is_undefined(argument1)) { __vt = 0; __vn = 0; }
    var __r = external_call(global.__qm_dll_qmd_vector_push, __h, __vt, __vn, __vs);
qm_pump();
return __r;
