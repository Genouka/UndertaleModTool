if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __h = argument0;
    var __sz = external_call(global.__qm_dll_qmd_vector_size, __h);
    if (__sz <= 0) { external_call(global.__qm_dll_qmd_vector_pop, __h); return undefined; }
    var __i = __sz - 1;
    var __v = undefined;
    var __t = external_call(global.__qm_dll_qmd_vector_get_type, __h, __i);
    if (__t == 3) __v = external_call(global.__qm_dll_qmd_vector_get_string, __h, __i, "");
    else if (__t == 2) __v = external_call(global.__qm_dll_qmd_vector_get_number, __h, __i, 0);
    else if (__t == 1) __v = external_call(global.__qm_dll_qmd_vector_get_bool, __h, __i, 0);
    external_call(global.__qm_dll_qmd_vector_pop, __h);
    qm_pump();
    return __v;
