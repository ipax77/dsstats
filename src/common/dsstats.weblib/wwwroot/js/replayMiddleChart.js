import "./chartjs-plugin-annotation.min.js";

export function plotTime(chartId, clientX, clientY) {
    const chart = Chart.getChart(chartId);
    if (!chart) return null;
    const rect = chart.canvas.getBoundingClientRect();
    const x = (clientX - rect.left) * chart.width / rect.width;
    const y = (clientY - rect.top) * chart.height / rect.height;
    const { left, right, top, bottom } = chart.chartArea;
    return x >= left && x <= right && y >= top && y <= bottom
        ? chart.scales.x.getValueForPixel(x) : null;
}
