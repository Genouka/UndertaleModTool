if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
var __guard = 0;
while (external_call(global.__qm_dll_qmd_pending_count) > 0 && __guard < 4096) {
    __guard += 1;
    if (external_call(global.__qm_dll_qmd_pending_take) == 0) break;
    var __is_tag = external_call(global.__qm_dll_qmd_pending_is_tag);
    var __inst = external_call(global.__qm_dll_qmd_pending_instance);
    var __field = external_call(global.__qm_dll_qmd_pending_field);
    var __type = external_call(global.__qm_dll_qmd_pending_value_type);
    var __num = external_call(global.__qm_dll_qmd_pending_number);
    var __str = external_call(global.__qm_dll_qmd_pending_string);
    var __token = external_call(global.__qm_dll_qmd_pending_token);
    var __applied = 0;
    if (instance_exists(__inst)) {
        if (__is_tag) {
            variable_instance_set(__inst, __field, __num);
            __applied = 1;
        } else {
            var __tag_ok = false;
            if (variable_instance_exists(__inst, "__qm_bind_instance_uid")) {
                var __tag = variable_instance_get(__inst, "__qm_bind_instance_uid");
                __tag_ok = (__tag == __token);
            }
            if (__tag_ok) {
                if (__type == 0) {
                    variable_instance_set(__inst, __field, undefined);
                    __applied = 1;
                } else if (__type == 3) {
                    if (__field == "x" || __field == "y" || __field == "xprevious" || __field == "yprevious" || __field == "xstart" || __field == "ystart" || __field == "image_angle" || __field == "image_xscale" || __field == "image_yscale" || __field == "image_alpha" || __field == "image_blend" || __field == "image_speed" || __field == "image_index" || __field == "sprite_index" || __field == "mask_index" || __field == "depth" || __field == "visible" || __field == "layer") {
                        __applied = 0;
                    } else {
                        variable_instance_set(__inst, __field, __str);
                        __applied = 1;
                    }
                } else if (__type == 2 || __type == 1) {
                    if (__field == "x" || __field == "y" || __field == "xprevious" || __field == "yprevious" || __field == "xstart" || __field == "ystart" || __field == "image_angle" || __field == "image_xscale" || __field == "image_yscale" || __field == "image_alpha" || __field == "image_blend" || __field == "image_speed" || __field == "image_index" || __field == "sprite_index" || __field == "mask_index" || __field == "depth" || __field == "visible" || __field == "layer") {
                        with (__inst) {
                            switch (__field) {
                            case "x": x = __num; break;
                            case "y": y = __num; break;
                            case "xprevious": xprevious = __num; break;
                            case "yprevious": yprevious = __num; break;
                            case "xstart": xstart = __num; break;
                            case "ystart": ystart = __num; break;
                            case "image_angle": image_angle = __num; break;
                            case "image_xscale": image_xscale = __num; break;
                            case "image_yscale": image_yscale = __num; break;
                            case "image_alpha": image_alpha = __num; break;
                            case "image_blend": image_blend = __num; break;
                            case "image_speed": image_speed = __num; break;
                            case "image_index": image_index = __num; break;
                            case "sprite_index": sprite_index = __num; break;
                            case "mask_index": mask_index = __num; break;
                            case "depth": depth = __num; break;
                            case "visible": visible = __num; break;
                            case "layer": layer = __num; break;
                                default: __applied = 0; break;
                            }
                        }
                        __applied = 1;
                    } else {
                        variable_instance_set(__inst, __field, __num);
                        __applied = 1;
                    }
                }
            }
        }
    }
    external_call(global.__qm_dll_qmd_pending_ack, __applied);
}
return 1;
