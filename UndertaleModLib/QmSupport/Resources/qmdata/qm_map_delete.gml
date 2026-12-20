if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __h = argument0;
    var __kt = 2;
    var __kn = argument1;
    var __ks = "";
    if (is_string(argument1)) { __kt = 3; __kn = 0; __ks = argument1; }
    else if (is_bool(argument1)) { __kt = 1; __kn = (argument1 ? 1 : 0); }
    else if (is_undefined(argument1)) { __kt = 0; __kn = 0; }
    var __r = external_call(global.__qm_dll_qmd_map_delete, __h, __kt, __kn, __ks);
    qm_pump();
    return __r;
