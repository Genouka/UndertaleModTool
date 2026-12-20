if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    if (!instance_exists(argument2)) return 0;
    var __r = external_call(global.__qm_dll_qmd_bind, argument0, argument1, argument2, argument3);
    qm_pump();
    return __r;
