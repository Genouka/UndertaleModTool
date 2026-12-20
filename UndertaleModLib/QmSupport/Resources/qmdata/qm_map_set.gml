if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __kt = 2;
    var __kn = argument1;
    var __ks = "";
    if (is_string(argument1)) { __kt = 3; __kn = 0; __ks = argument1; }
    else if (is_bool(argument1)) { __kt = 1; __kn = (argument1 ? 1 : 0); }
    else if (is_undefined(argument1)) { __kt = 0; __kn = 0; }
    var __vt = 2;
    var __vn = argument2;
    var __vs = "";
    if (is_string(argument2)) { __vt = 3; __vn = 0; __vs = argument2; }
    else if (is_bool(argument2)) { __vt = 1; __vn = (argument2 ? 1 : 0); }
    else if (is_undefined(argument2)) { __vt = 0; __vn = 0; }
    external_call(global.__qm_dll_qmd_win_str, 0, __ks);
    external_call(global.__qm_dll_qmd_win_str, 1, __vs);
    var __r = external_call(global.__qm_dll_qmd_win_map_set, argument0, __kt, __kn, 0, __vt, __vn, 1);
    qm_pump();
    return __r;
