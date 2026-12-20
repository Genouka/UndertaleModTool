if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __vt = 2;
    var __vn = argument2;
    var __vs = "";
    if (is_string(argument2)) { __vt = 3; __vn = 0; __vs = argument2; }
    else if (is_bool(argument2)) { __vt = 1; __vn = (argument2 ? 1 : 0); }
    else if (is_undefined(argument2)) { __vt = 0; __vn = 0; }
    var __n = argument_count - 3;
    if (__n < 0 || __n > 8) return 0;
    var __a0 = 0;
    var __a1 = 0;
    var __a2 = 0;
    var __a3 = 0;
    var __a4 = 0;
    var __a5 = 0;
    var __a6 = 0;
    var __a7 = 0;
    if (__n > 0) __a0 = argument3;
    if (__n > 1) __a1 = argument4;
    if (__n > 2) __a2 = argument5;
    if (__n > 3) __a3 = argument6;
    if (__n > 4) __a4 = argument7;
    if (__n > 5) __a5 = argument8;
    if (__n > 6) __a6 = argument9;
    if (__n > 7) __a7 = argument10;
    var __h = argument0;
    var __p = argument1;
    var __r = 0;
    if (__n == 0) {
    external_call(global.__qm_dll_qmd_win_str, 0, __p);
    external_call(global.__qm_dll_qmd_win_str, 1, __vs);
        __r = external_call(global.__qm_dll_qmd_win_set, __h, 0, __vt, __vn, 1, 0);
    } else {
    external_call(global.__qm_dll_qmd_win_str, 0, __p);
    external_call(global.__qm_dll_qmd_win_str, 2, __vs);
        __r = external_call(global.__qm_dll_qmd_win_write_args, __h, 0, __vt, __vn, 2, 0, __n, __a0, __a1, __a2, __a3, __a4, __a5, __a6, __a7);
    }
    qm_pump();
    return __r;
