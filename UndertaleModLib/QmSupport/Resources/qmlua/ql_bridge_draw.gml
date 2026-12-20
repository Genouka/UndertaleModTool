// QmBridgeLayer Draw event. Replays native draw commands for one band.
if (__ql_bridge_role == 1) exit;
if (__ql_band_index < 0) exit;
var _data = ql_band_draw(__ql_band_index);
if (_data == "") exit;
var _buf = buffer_base64_decode(_data);
var _count = buffer_read(_buf, buffer_u32);
var _old_color = draw_get_color();
var _old_alpha = draw_get_alpha();
var _old_shader = shader_current();
var _cur_color = _old_color;
var _cur_alpha = _old_alpha;
var _surface_depth = 0;
for (var _i = 0; _i < _count; _i++) {
    var _kind = buffer_read(_buf, buffer_u8);
    if (_kind == 1) {
        var _sprite = buffer_read(_buf, buffer_s32);
        var _subimg = buffer_read(_buf, buffer_f64);
        var _x = buffer_read(_buf, buffer_f64);
        var _y = buffer_read(_buf, buffer_f64);
        var _xs = buffer_read(_buf, buffer_f64);
        var _ys = buffer_read(_buf, buffer_f64);
        var _rot = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        draw_sprite_ext(_sprite, _subimg, _x, _y, _xs, _ys, _rot, _color, _alpha);
    } else if (_kind == 2) {
        var _x1 = buffer_read(_buf, buffer_f64);
        var _y1 = buffer_read(_buf, buffer_f64);
        var _x2 = buffer_read(_buf, buffer_f64);
        var _y2 = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        var _outline = buffer_read(_buf, buffer_u8);
        if (_cur_color != _color || _cur_alpha != _alpha) {
            draw_set_color(_color);
            draw_set_alpha(_alpha);
            _cur_color = _color;
            _cur_alpha = _alpha;
        }
        draw_rectangle(_x1, _y1, _x2, _y2, _outline);
    } else if (_kind == 3) {
        var _x = buffer_read(_buf, buffer_f64);
        var _y = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        var _text = buffer_read(_buf, buffer_string);
        if (_cur_color != _color || _cur_alpha != _alpha) {
            draw_set_color(_color);
            draw_set_alpha(_alpha);
            _cur_color = _color;
            _cur_alpha = _alpha;
        }
        draw_text(_x, _y, _text);
    } else if (_kind == 4) {
        var _x = buffer_read(_buf, buffer_f64);
        var _y = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        if (_cur_color != _color || _cur_alpha != _alpha) {
            draw_set_color(_color);
            draw_set_alpha(_alpha);
            _cur_color = _color;
            _cur_alpha = _alpha;
        }
        draw_point(_x, _y);
    } else if (_kind == 5) {
        var _x1 = buffer_read(_buf, buffer_f64);
        var _y1 = buffer_read(_buf, buffer_f64);
        var _x2 = buffer_read(_buf, buffer_f64);
        var _y2 = buffer_read(_buf, buffer_f64);
        var _width = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        if (_cur_color != _color || _cur_alpha != _alpha) {
            draw_set_color(_color);
            draw_set_alpha(_alpha);
            _cur_color = _color;
            _cur_alpha = _alpha;
        }
        draw_line_width(_x1, _y1, _x2, _y2, _width);
    } else if (_kind == 6) {
        var _x = buffer_read(_buf, buffer_f64);
        var _y = buffer_read(_buf, buffer_f64);
        var _radius = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        var _outline = buffer_read(_buf, buffer_u8);
        if (_cur_color != _color || _cur_alpha != _alpha) {
            draw_set_color(_color);
            draw_set_alpha(_alpha);
            _cur_color = _color;
            _cur_alpha = _alpha;
        }
        draw_circle(_x, _y, _radius, _outline);
    } else if (_kind == 7) {
        var _x1 = buffer_read(_buf, buffer_f64);
        var _y1 = buffer_read(_buf, buffer_f64);
        var _x2 = buffer_read(_buf, buffer_f64);
        var _y2 = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        var _outline = buffer_read(_buf, buffer_u8);
        if (_cur_color != _color || _cur_alpha != _alpha) {
            draw_set_color(_color);
            draw_set_alpha(_alpha);
            _cur_color = _color;
            _cur_alpha = _alpha;
        }
        draw_ellipse(_x1, _y1, _x2, _y2, _outline);
    } else if (_kind == 8) {
        var _x1 = buffer_read(_buf, buffer_f64);
        var _y1 = buffer_read(_buf, buffer_f64);
        var _x2 = buffer_read(_buf, buffer_f64);
        var _y2 = buffer_read(_buf, buffer_f64);
        var _x3 = buffer_read(_buf, buffer_f64);
        var _y3 = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        var _outline = buffer_read(_buf, buffer_u8);
        if (_cur_color != _color || _cur_alpha != _alpha) {
            draw_set_color(_color);
            draw_set_alpha(_alpha);
            _cur_color = _color;
            _cur_alpha = _alpha;
        }
        draw_triangle(_x1, _y1, _x2, _y2, _x3, _y3, _outline);
    } else if (_kind == 9) {
        var _x1 = buffer_read(_buf, buffer_f64);
        var _y1 = buffer_read(_buf, buffer_f64);
        var _x2 = buffer_read(_buf, buffer_f64);
        var _y2 = buffer_read(_buf, buffer_f64);
        var _xrad = buffer_read(_buf, buffer_f64);
        var _yrad = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        var _outline = buffer_read(_buf, buffer_u8);
        if (_cur_color != _color || _cur_alpha != _alpha) {
            draw_set_color(_color);
            draw_set_alpha(_alpha);
            _cur_color = _color;
            _cur_alpha = _alpha;
        }
        draw_roundrect_ext(_x1, _y1, _x2, _y2, _xrad, _yrad, _outline);
    } else if (_kind == 10) {
        var _x1 = buffer_read(_buf, buffer_f64);
        var _y1 = buffer_read(_buf, buffer_f64);
        var _x2 = buffer_read(_buf, buffer_f64);
        var _y2 = buffer_read(_buf, buffer_f64);
        var _size = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        if (_cur_color != _color || _cur_alpha != _alpha) {
            draw_set_color(_color);
            draw_set_alpha(_alpha);
            _cur_color = _color;
            _cur_alpha = _alpha;
        }
        draw_arrow(_x1, _y1, _x2, _y2, _size);
    } else if (_kind == 11) {
        var _sprite = buffer_read(_buf, buffer_s32);
        var _subimg = buffer_read(_buf, buffer_f64);
        var _left = buffer_read(_buf, buffer_f64);
        var _top = buffer_read(_buf, buffer_f64);
        var _width = buffer_read(_buf, buffer_f64);
        var _height = buffer_read(_buf, buffer_f64);
        var _x = buffer_read(_buf, buffer_f64);
        var _y = buffer_read(_buf, buffer_f64);
        var _xs = buffer_read(_buf, buffer_f64);
        var _ys = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        draw_sprite_part_ext(_sprite, _subimg, _left, _top, _width, _height, _x, _y, _xs, _ys, _color, _alpha);
    } else if (_kind == 12) {
        var _surface = buffer_read(_buf, buffer_s32);
        var _x = buffer_read(_buf, buffer_f64);
        var _y = buffer_read(_buf, buffer_f64);
        var _xs = buffer_read(_buf, buffer_f64);
        var _ys = buffer_read(_buf, buffer_f64);
        var _angle = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        draw_surface_ext(_surface, _x, _y, _xs, _ys, _angle, _color, _alpha);
    } else if (_kind == 13) {
        var _surface = buffer_read(_buf, buffer_s32);
        var _left = buffer_read(_buf, buffer_f64);
        var _top = buffer_read(_buf, buffer_f64);
        var _width = buffer_read(_buf, buffer_f64);
        var _height = buffer_read(_buf, buffer_f64);
        var _x = buffer_read(_buf, buffer_f64);
        var _y = buffer_read(_buf, buffer_f64);
        var _xs = buffer_read(_buf, buffer_f64);
        var _ys = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        draw_surface_part_ext(_surface, _left, _top, _width, _height, _x, _y, _xs, _ys, _color, _alpha);
    } else if (_kind == 14) {
        var _x = buffer_read(_buf, buffer_f64);
        var _y = buffer_read(_buf, buffer_f64);
        var _xs = buffer_read(_buf, buffer_f64);
        var _ys = buffer_read(_buf, buffer_f64);
        var _angle = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        var _text = buffer_read(_buf, buffer_string);
        if (_cur_color != _color || _cur_alpha != _alpha) {
            draw_set_color(_color);
            draw_set_alpha(_alpha);
            _cur_color = _color;
            _cur_alpha = _alpha;
        }
        draw_text_transformed(_x, _y, _text, _xs, _ys, _angle);
    } else if (_kind == 15) {
        var _x = buffer_read(_buf, buffer_f64);
        var _y = buffer_read(_buf, buffer_f64);
        var _sep = buffer_read(_buf, buffer_f64);
        var _width = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        var _text = buffer_read(_buf, buffer_string);
        if (_cur_color != _color || _cur_alpha != _alpha) {
            draw_set_color(_color);
            draw_set_alpha(_alpha);
            _cur_color = _color;
            _cur_alpha = _alpha;
        }
        draw_text_ext(_x, _y, _text, _sep, _width);
    } else if (_kind == 16) {
        var _x = buffer_read(_buf, buffer_f64);
        var _y = buffer_read(_buf, buffer_f64);
        var _sep = buffer_read(_buf, buffer_f64);
        var _width = buffer_read(_buf, buffer_f64);
        var _xs = buffer_read(_buf, buffer_f64);
        var _ys = buffer_read(_buf, buffer_f64);
        var _angle = buffer_read(_buf, buffer_f64);
        var _color = buffer_read(_buf, buffer_f64);
        var _alpha = buffer_read(_buf, buffer_f64);
        var _text = buffer_read(_buf, buffer_string);
        if (_cur_color != _color || _cur_alpha != _alpha) {
            draw_set_color(_color);
            draw_set_alpha(_alpha);
            _cur_color = _color;
            _cur_alpha = _alpha;
        }
        draw_text_ext_transformed(_x, _y, _text, _sep, _width, _xs, _ys, _angle);
    } else if (_kind == 64) {
        var _shader = buffer_read(_buf, buffer_s32);
        shader_set(_shader);
    } else if (_kind == 65) {
        shader_reset();
    } else if (_kind == 66 || _kind == 67 || _kind == 68) {
        var _shader = buffer_read(_buf, buffer_s32);
        var _n = buffer_read(_buf, buffer_u32);
        var _name = buffer_read(_buf, buffer_string);
        var _values = 0;
        if (_n > 0) {
            _values = array_create(_n, 0);
            for (var _j = 0; _j < _n; _j++) {
                _values[_j] = buffer_read(_buf, buffer_f64);
            }
        }
        var _uniform = shader_get_uniform(_shader, _name);
        if (_uniform != -1 && _n > 0) {
            if (_kind == 66) {
                shader_set_uniform_f_array(_uniform, _values);
            } else if (_kind == 67) {
                shader_set_uniform_i_array(_uniform, _values);
            } else {
                shader_set_uniform_matrix_array(_uniform, _values);
            }
        }
    } else if (_kind == 70) {
        var _surface = buffer_read(_buf, buffer_s32);
        surface_set_target(_surface);
        _surface_depth += 1;
    } else if (_kind == 71) {
        surface_reset_target();
        if (_surface_depth > 0) _surface_depth -= 1;
    }
}
if (_cur_color != _old_color || _cur_alpha != _old_alpha) {
    draw_set_color(_old_color);
    draw_set_alpha(_old_alpha);
}
for (var _r = 0; _r < _surface_depth; _r++) {
    surface_reset_target();
}
if (shader_current() != _old_shader) {
    if (_old_shader == -1) {
        shader_reset();
    } else {
        shader_set(_old_shader);
    }
}
buffer_delete(_buf);
