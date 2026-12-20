if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __h = argument0;
    var __t = external_call(global.__qm_dll_qmd_stack_top_type, __h);
    if (__t == 3) return external_call(global.__qm_dll_qmd_stack_top_string, __h, "");
    if (__t == 2) return external_call(global.__qm_dll_qmd_stack_top_number, __h, 0);
    if (__t == 1) return external_call(global.__qm_dll_qmd_stack_top_bool, __h, 0);
    return undefined;
