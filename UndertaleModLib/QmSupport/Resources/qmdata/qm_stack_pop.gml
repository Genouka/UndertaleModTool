if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __h = argument0;
    var __sz = external_call(global.__qm_dll_qmd_stack_size, __h);
    if (__sz <= 0) { external_call(global.__qm_dll_qmd_stack_pop, __h); return undefined; }
    var __v = undefined;
    var __t = external_call(global.__qm_dll_qmd_stack_top_type, __h);
    if (__t == 3) __v = external_call(global.__qm_dll_qmd_stack_top_string, __h, "");
    else if (__t == 2) __v = external_call(global.__qm_dll_qmd_stack_top_number, __h, 0);
    else if (__t == 1) __v = external_call(global.__qm_dll_qmd_stack_top_bool, __h, 0);
    external_call(global.__qm_dll_qmd_stack_pop, __h);
    qm_pump();
    return __v;
