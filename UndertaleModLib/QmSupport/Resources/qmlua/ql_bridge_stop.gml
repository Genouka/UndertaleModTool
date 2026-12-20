// Stops the bridge and releases all QmBridgeLayer instances.
if (variable_global_exists("__ql_bridge_controller") && instance_exists(global.__ql_bridge_controller)) {
    instance_destroy(global.__ql_bridge_controller);
}
return 1;
