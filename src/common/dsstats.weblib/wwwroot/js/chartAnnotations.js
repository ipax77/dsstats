import "./chartjs-plugin-annotation.min.js";

// The UMD bundle registers itself globally. Chart.js calls start/stop for each
// chart when a plugin becomes active/inactive, including charts already drawing.
const annotation = Chart.registry.getPlugin("annotation");
annotation.start ??= annotation.beforeInit;
annotation.stop ??= annotation.afterDestroy;
delete annotation.beforeInit;
delete annotation.afterDestroy;
