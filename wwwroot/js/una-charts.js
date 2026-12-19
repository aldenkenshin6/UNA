// UNA Chart.js interop module (ES module, imported by ChartService via IJSRuntime).
// Chart.js itself is loaded as a global from lib/chartjs/chart.umd.min.js (see index.html).

const instances = new Map();   // canvasId -> { chart, observer }

const PALETTE = ['#0B2A5B', '#C8102E', '#2E6DB4', '#E0A526', '#2F8F5B', '#7A4FA3', '#5B6B80', '#D9622B'];

function ensureLibrary() {
    if (typeof window.Chart === 'undefined') {
        throw new Error('Chart.js is not loaded. Expected window.Chart from lib/chartjs/chart.umd.min.js.');
    }
}

function buildConfig(spec) {
    const type = spec.type || 'bar';
    const isCircular = type === 'doughnut' || type === 'pie';
    const isLine = type === 'line';

    const datasets = (spec.datasets || []).map((d, i) => {
        const color = d.color || PALETTE[i % PALETTE.length];
        const ds = { label: d.label, data: d.data };
        if (isCircular) {
            ds.backgroundColor = (spec.labels || []).map((_, idx) => PALETTE[idx % PALETTE.length]);
            ds.borderColor = '#FFFFFF';
            ds.borderWidth = 2;
        } else if (isLine) {
            ds.borderColor = color;
            ds.backgroundColor = color + '33';
            ds.pointBackgroundColor = color;
            ds.tension = 0.25;
            ds.fill = d.fillArea === false ? false : true;
            ds.spanGaps = false;
            if (d.dashed) {
                ds.borderDash = [6, 4];
            }
        } else {
            ds.backgroundColor = color;
            ds.borderRadius = 4;
        }
        return ds;
    });

    const options = {
        responsive: true,
        maintainAspectRatio: false,
        animation: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? false : { duration: 400 },
        plugins: {
            legend: {
                display: isCircular || datasets.length > 1,
                position: isCircular ? 'right' : 'top',
                labels: { color: '#0B2A5B', font: { family: 'inherit' } }
            },
            title: { display: false },
            tooltip: { enabled: true }
        }
    };

    if (!isCircular) {
        options.indexAxis = spec.horizontal ? 'y' : 'x';
        options.scales = {
            x: { ticks: { color: '#334155' }, grid: { display: !!spec.horizontal } },
            y: { beginAtZero: true, ticks: { color: '#334155', precision: 0 }, grid: { color: '#E2E8F0' } }
        };
        if (spec.stacked) {
            options.scales.x.stacked = true;
            options.scales.y.stacked = true;
        }
    }

    return { type, data: { labels: spec.labels || [], datasets }, options };
}

export function destroyChart(canvasId) {
    const entry = instances.get(canvasId);
    if (!entry) return false;
    if (entry.observer) entry.observer.disconnect();
    entry.chart.destroy();
    instances.delete(canvasId);
    return true;
}

// Creates (or replaces) a chart. Any existing instance for the canvas is destroyed first,
// otherwise Chart.js throws "Canvas is already in use".
export function renderChart(canvasId, spec) {
    ensureLibrary();
    destroyChart(canvasId);

    const canvas = document.getElementById(canvasId);
    if (!canvas) return false;

    // Also clear any chart Chart.js still has registered for this canvas.
    const stale = window.Chart.getChart(canvas);
    if (stale) stale.destroy();

    const chart = new window.Chart(canvas.getContext('2d'), buildConfig(spec));

    // Resize reliably inside MAUI WebView: observe the container, not just the window.
    let observer = null;
    const host = canvas.parentElement;
    if (host && typeof ResizeObserver !== 'undefined') {
        observer = new ResizeObserver(() => {
            const entry = instances.get(canvasId);
            if (entry) entry.chart.resize();
        });
        observer.observe(host);
    }

    instances.set(canvasId, { chart, observer });
    return true;
}

export function resizeChart(canvasId) {
    const entry = instances.get(canvasId);
    if (entry) entry.chart.resize();
}

export function hasChart(canvasId) {
    return instances.has(canvasId);
}

export function activeChartCount() {
    return instances.size;
}

export function destroyAll() {
    for (const id of Array.from(instances.keys())) destroyChart(id);
}
