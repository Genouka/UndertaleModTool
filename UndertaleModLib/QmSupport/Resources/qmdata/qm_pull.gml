if (!variable_global_exists("__qm_dll_ready") || global.__qm_dll_ready != 1) qm_init();
    var __inst = argument0;
    var __field = argument1;
    var __has = false;
    var __val = undefined;
    if (instance_exists(__inst)) {
        if (variable_instance_exists(__inst, __field)) {
            __val = variable_instance_get(__inst, __field);
            __has = true;
        } else {
            with (__inst) {
                switch (__field) {
            case "x": __val = x; __has = true; break;
            case "y": __val = y; __has = true; break;
            case "xprevious": __val = xprevious; __has = true; break;
            case "yprevious": __val = yprevious; __has = true; break;
            case "xstart": __val = xstart; __has = true; break;
            case "ystart": __val = ystart; __has = true; break;
            case "image_angle": __val = image_angle; __has = true; break;
            case "image_xscale": __val = image_xscale; __has = true; break;
            case "image_yscale": __val = image_yscale; __has = true; break;
            case "image_alpha": __val = image_alpha; __has = true; break;
            case "image_blend": __val = image_blend; __has = true; break;
            case "image_speed": __val = image_speed; __has = true; break;
            case "image_index": __val = image_index; __has = true; break;
            case "sprite_index": __val = sprite_index; __has = true; break;
            case "mask_index": __val = mask_index; __has = true; break;
            case "depth": __val = depth; __has = true; break;
            case "visible": __val = visible; __has = true; break;
            case "layer": __val = layer; __has = true; break;
                }
            }
        }
    }
    if (!__has) {
        external_call(global.__qm_dll_qmd_unbind_field, __inst, __field);
        qm_pump();
        return 0;
    }
    var __pt = 2;
    var __pn = __val;
    var __ps = "";
    if (is_string(__val)) { __pt = 3; __pn = 0; __ps = __val; }
    else if (is_bool(__val)) { __pt = 1; __pn = (__val ? 1 : 0); }
    else if (is_undefined(__val)) { __pt = 0; __pn = 0; }
    external_call(global.__qm_dll_qmd_win_str, 0, __field);
    external_call(global.__qm_dll_qmd_win_str, 1, __ps);
    var __r = external_call(global.__qm_dll_qmd_win_pull_value, __inst, 0, __pt, __pn, 1);
    qm_pump();
    return __r;
