if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __r = external_call(global.__qm_dll_qmd_unbind_field, argument0, argument1);
    qm_pump();
    return __r;
