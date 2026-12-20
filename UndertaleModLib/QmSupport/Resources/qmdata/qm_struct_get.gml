if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __kt = 2;
    var __kn = argument1;
    var __ks = "";
    if (is_string(argument1)) { __kt = 3; __kn = 0; __ks = argument1; }
    else if (is_bool(argument1)) { __kt = 1; __kn = (argument1 ? 1 : 0); }
    else if (is_undefined(argument1)) { __kt = 0; __kn = 0; }
    var __h = argument0;
    external_call(global.__qm_dll_qmd_win_str, 0, __ks);
    var __t = external_call(global.__qm_dll_qmd_map_get_type, __h, __kt, __kn, __ks);
    if (__t == 3) return external_call(global.__qm_dll_qmd_win_map_get_string, __h, __kt, __kn, 0);
    if (__t == 2) return external_call(global.__qm_dll_qmd_win_map_get_number, __h, __kt, __kn, 0);
    if (__t == 1) return external_call(global.__qm_dll_qmd_win_map_get_bool, __h, __kt, __kn, 0);
    return undefined;
