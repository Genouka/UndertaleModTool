if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __h = external_call(global.__qm_dll_qmd_vector_create);
    if (__h != 0 && argument0 > 0) external_call(global.__qm_dll_qmd_vector_reserve, __h, argument0);
    return __h;
