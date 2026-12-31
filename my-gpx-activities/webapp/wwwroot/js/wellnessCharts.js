let wellnessHeartChart;
let wellnessSleepChart;

window.destroyWellnessCharts = () => {
    wellnessHeartChart?.destroy();
    wellnessSleepChart?.destroy();
    wellnessHeartChart = null;
    wellnessSleepChart = null;
};

window.renderWellnessCharts = (labels, restingHr, hrv, sleepHours) => {
    window.destroyWellnessCharts();
    const heart = document.getElementById("wellness-heart-chart");
    if (heart) {
        wellnessHeartChart = new Chart(heart, {
            type: "line",
            data: {
                labels,
                datasets: [
                    { label: "Resting HR (bpm)", data: restingHr, borderColor: "#e53935", yAxisID: "hr", spanGaps: false },
                    { label: "HRV (ms)", data: hrv, borderColor: "#3949ab", yAxisID: "hrv", spanGaps: false }
                ]
            },
            options: {
                responsive: true, maintainAspectRatio: false,
                scales: { hr: { position: "left" }, hrv: { position: "right", grid: { drawOnChartArea: false } } }
            }
        });
    }
    const sleep = document.getElementById("wellness-sleep-chart");
    if (sleep) {
        wellnessSleepChart = new Chart(sleep, {
            type: "bar",
            data: { labels, datasets: [{ label: "Sleep (hours)", data: sleepHours, backgroundColor: "#7986cb" }] },
            options: { responsive: true, maintainAspectRatio: false, scales: { y: { beginAtZero: true, suggestedMax: 8 } } },
            plugins: [{
                id: "six-hour-reference",
                afterDraw(chart) {
                    const y = chart.scales.y.getPixelForValue(6);
                    const { left, right, top, bottom } = chart.chartArea;
                    if (y < top || y > bottom) return;
                    chart.ctx.save();
                    chart.ctx.strokeStyle = "#888";
                    chart.ctx.setLineDash([4, 4]);
                    chart.ctx.beginPath();
                    chart.ctx.moveTo(left, y);
                    chart.ctx.lineTo(right, y);
                    chart.ctx.stroke();
                    chart.ctx.restore();
                }
            }]
        });
    }
};

window.getUtcOffsetMinutes = () => -new Date().getTimezoneOffset();
