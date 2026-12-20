// Frees a surface if it still exists. Safe on stale ids.
var _surface = argument0;
if (!surface_exists(_surface)) return 0;
surface_free(_surface);
return 1;
