import "./chartAnnotations.js";

export function drawChartBorder(chartId) {
    const chart = Chart.getChart(chartId);

    if (chart == undefined) {
        return;
    }

    Chart.register(chartAreaBorder);

    chart.config.options.plugins.chartAreaBorder = {
        borderColor: '#dee2e6',
        borderWidth: 2,
    };

    chart.update();
}

const chartAreaBorder = {
    id: 'chartAreaBorder',
    beforeDraw(chart, args, options) {
        const { ctx, chartArea: { left, top, width, height } } = chart;
        ctx.save();
        ctx.strokeStyle = options.borderColor;
        ctx.lineWidth = options.borderWidth;
        ctx.strokeRect(left, top, width, height);
        ctx.restore();
    }
};

function sleep(ms) {
    return new Promise(resolve => setTimeout(resolve, ms));
}
