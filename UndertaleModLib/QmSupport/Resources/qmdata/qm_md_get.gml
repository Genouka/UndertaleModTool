if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __h = argument0;
    var __idx = argument1;
    var __t = external_call(global.__qm_dll_qmd_md_get_type, __h, __idx);
    if (__t == 3) return external_call(global.__qm_dll_qmd_md_get_string, __h, __idx, "");
    if (__t == 2) return external_call(global.__qm_dll_qmd_md_get_number, __h, __idx, 0);
    if (__t == 1) return external_call(global.__qm_dll_qmd_md_get_bool, __h, __idx, 0);
    return undefined;
