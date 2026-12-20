if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __h = argument0;
    var __p = argument1;
    var __n = argument_count - 2;
    if (__n < 0 || __n > 8) return undefined;
    var __a0 = 0;
    var __a1 = 0;
    var __a2 = 0;
    var __a3 = 0;
    var __a4 = 0;
    var __a5 = 0;
    var __a6 = 0;
    var __a7 = 0;
    if (__n > 0) __a0 = argument2;
    if (__n > 1) __a1 = argument3;
    if (__n > 2) __a2 = argument4;
    if (__n > 3) __a3 = argument5;
    if (__n > 4) __a4 = argument6;
    if (__n > 5) __a5 = argument7;
    if (__n > 6) __a6 = argument8;
    if (__n > 7) __a7 = argument9;
    var __t = 0;
    if (__n == 0) __t = external_call(global.__qm_dll_qmd_get_type, __h, __p);
    else if (__n == 1) __t = external_call(global.__qm_dll_qmd_get_type_p1, __h, __p, __a0);
    else if (__n == 2) __t = external_call(global.__qm_dll_qmd_get_type_p2, __h, __p, __a0, __a1);
    else {
    external_call(global.__qm_dll_qmd_win_str, 0, __p);
        __t = external_call(global.__qm_dll_qmd_win_read_type, __h, 0, __n, __a0, __a1, __a2, __a3, __a4, __a5, __a6, __a7);
    }
    if (__t == 3) {
        if (__n == 0) return external_call(global.__qm_dll_qmd_get_string, __h, __p, "");
        if (__n == 1) return external_call(global.__qm_dll_qmd_get_string_p1, __h, __p, __a0, "");
        if (__n == 2) external_call(global.__qm_dll_qmd_win_str, 0, __p);
    external_call(global.__qm_dll_qmd_win_str, 1, "");
        return external_call(global.__qm_dll_qmd_win_read_string, __h, 0, 1, __n, __a0, __a1, __a2, __a3, __a4, __a5, __a6, __a7);
    }
    if (__t == 2) {
        if (__n == 0) return external_call(global.__qm_dll_qmd_get_number, __h, __p, 0);
        if (__n == 1) return external_call(global.__qm_dll_qmd_get_number_p1, __h, __p, __a0, 0);
        if (__n == 2) external_call(global.__qm_dll_qmd_win_str, 0, __p);
        return external_call(global.__qm_dll_qmd_win_read_number, __h, 0, __n, __a0, __a1, __a2, __a3, __a4, __a5, __a6, __a7, 0);
    }
    if (__t == 1) {
        if (__n == 0) return external_call(global.__qm_dll_qmd_get_bool, __h, __p, 0);
        if (__n == 1) return external_call(global.__qm_dll_qmd_get_bool_p1, __h, __p, __a0, 0);
        if (__n == 2) external_call(global.__qm_dll_qmd_win_str, 0, __p);
        return external_call(global.__qm_dll_qmd_win_read_bool, __h, 0, __n, __a0, __a1, __a2, __a3, __a4, __a5, __a6, __a7, 0);
    }
    return undefined;
