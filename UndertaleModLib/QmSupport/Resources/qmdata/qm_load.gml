if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
return external_call(global.__qm_dll_qmd_load_file, argument0, 0);
