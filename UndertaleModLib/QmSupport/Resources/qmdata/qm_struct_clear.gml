if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __h = argument0;
    var __r = external_call(global.__qm_dll_qmd_map_clear, __h);
    qm_pump();
    return __r;
