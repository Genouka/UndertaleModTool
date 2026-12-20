if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __h = argument0;
    var __i = argument1;
    var __t = external_call(global.__qm_dll_qmd_vector_get_type, __h, __i);
    if (__t == 3) return external_call(global.__qm_dll_qmd_vector_get_string, __h, __i, "");
    if (__t == 2) return external_call(global.__qm_dll_qmd_vector_get_number, __h, __i, 0);
    if (__t == 1) return external_call(global.__qm_dll_qmd_vector_get_bool, __h, __i, 0);
    return undefined;
