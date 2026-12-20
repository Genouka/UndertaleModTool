// Resizes an existing surface. Safe on stale ids.
var _surface = argument0;
if (!surface_exists(_surface)) return 0;
surface_resize(_surface, argument1, argument2);
return 1;
