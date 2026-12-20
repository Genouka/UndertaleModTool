if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
return external_call(global.__qm_dll_qmd_vector_get_type, argument0, argument1);
