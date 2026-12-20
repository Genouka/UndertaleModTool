// Returns the surface height, or 0 for a missing surface.
var _surface = argument0;
if (!surface_exists(_surface)) return 0;
return surface_get_height(_surface);
