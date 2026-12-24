// v3.2

const cmdrIconsMap = new Map();

// Reset scroll on filter and sort changes without a JS interop call on each keystroke.
function setupUnitTableScroll(filters, viewport) {
    const reset = () => { viewport.scrollTop = 0; };
    filters.addEventListener("input", reset);
    filters.querySelector("button").addEventListener("click", reset);
    viewport.querySelector("thead").addEventListener("click", reset);
}

function scrollToElementId(id) {
    document.getElementById(id)?.scrollIntoView({ block: 'nearest' });
}

function openModalById(id) {
    const modalElement = document.getElementById(id);
    if (!modalElement) return;

    let modal = bootstrap.Modal.getInstance(modalElement);
    if (!modal) {
        modal = new bootstrap.Modal(modalElement);
    }
    modal.show();
}

function closeModalById(id) {
    const modalElement = document.getElementById(id);
    if (!modalElement) return;

    const modal = bootstrap.Modal.getInstance(modalElement);
    if (modal) {
        modal.hide();
    }
}

function closeModalByIdAndWait(id) {
    const modalElement = document.getElementById(id);
    if (!modalElement) {
        cleanupModalBackdrop();
        return Promise.resolve();
    }

    const modal = bootstrap.Modal.getInstance(modalElement);
    if (!modal || !modalElement.classList.contains('show')) {
        cleanupModalBackdrop();
        return Promise.resolve();
    }

    return new Promise(resolve => {
        let completed = false;
        const finish = () => {
            if (completed) return;
            completed = true;
            modalElement.removeEventListener('hidden.bs.modal', finish);
            cleanupModalBackdrop();
            resolve();
        };

        modalElement.addEventListener('hidden.bs.modal', finish, { once: true });
        modal.hide();
        // Fallback for interrupted WebView transitions.
        setTimeout(finish, 500);
    });
}

function cleanupModalBackdrop() {
    if (document.querySelector('.modal.show')) return;

    document.querySelectorAll('.modal-backdrop').forEach(backdrop => backdrop.remove());
    document.body.classList.remove('modal-open');
    document.body.style.removeProperty('overflow');
    document.body.style.removeProperty('padding-right');
}

function scrollModalToTop(modalId) {
    const modal = document.getElementById(modalId);
    if (modal) {
        const modalBody = modal.querySelector('.modal-body');
        if (modalBody) {
            modalBody.scrollTop = 0;
        }
    }
};

async function enableTooltips() {
    const tooltipTriggerList = document.querySelectorAll('[data-bs-toggle="tooltip"]')
    const tooltipList = [...tooltipTriggerList].map(tooltipTriggerEl => new bootstrap.Tooltip(tooltipTriggerEl))
}

function disableTooltips() {
    const tooltipTriggerList = document.querySelectorAll('[data-bs-toggle="tooltip"]')
    const tooltipList = tooltipTriggerList.map(function (tooltipTriggerEl) {
        var tooltip = bootstrap.Tooltip.getInstance(tooltipTriggerEl);
        tooltip.hide();
        tooltip.disable();
    })
}

function updateUrlSilently(url) {
    const target = new URL(url, location.href);
    if (target.origin === location.origin && target.pathname === location.pathname && target.href !== location.href) {
        history.replaceState(history.state, document.title, target.href);
    }
}

function registerImagePlugin(xWidth, yWidth) {
    preloadChartIcons(xWidth, yWidth).then(() => {
        const barIcons = barIconsPlugin();
        Chart.register(barIcons);
    });
}

function preloadChartIcons(xWidth, yWidth) {
    if (cmdrIconsMap.size > 0) {
        return Promise.resolve();
    }

    const cmdrs = [
        "terran", "protoss", "zerg", "abathur", "alarak", "artanis", "dehaka",
        "fenix", "horner", "karax", "kerrigan", "mengsk", "nova", "raynor",
        "stetmann", "stukov", "swann", "tychus", "vorazun", "zagara", "zeratul"
    ];

    const loadPromises = cmdrs.map(cmdr =>
        loadImageWithTimeout(cmdr, xWidth, yWidth)
    );

    return Promise.all(loadPromises);
}

function loadImageWithTimeout(cmdr, xWidth, yWidth, timeoutMs = 5000) {
    return new Promise((resolve, reject) => {
        const img = new Image();
        img.width = xWidth;
        img.height = yWidth;

        const timer = setTimeout(() => {
            resolve(); // continue even if broken
        }, timeoutMs);

        img.onload = () => {
            clearTimeout(timer);
            cmdrIconsMap.set(cmdr, img);
            resolve();
        };

        img.onerror = () => {
            clearTimeout(timer);
            resolve(); // continue despite error
        };

        img.src = `_content/dsstats.weblib/images/${cmdr}-min.png`;
    });
}


function increaseChartHeight(chartId, height) {
    const chart = Chart.getChart(chartId);

    const originalFit = chart.legend.fit;
    chart.legend.fit = function fit() {
        originalFit.bind(chart.legend)();
        this.height += height;
    }
}

function barIconsPlugin() {
    return {
        id: 'barIcons',
        // beforeDraw(chart, args, options) {
        afterDatasetDraw(chart, args, options) {
            // afterDraw(chart, args, options) {
            const { ctx, chartArea: { top, right, bottom, left, width, height }, scales: { x, y } } = chart;

            ctx.save();
            const meta = chart.getDatasetMeta(0);
            if (meta != undefined) {
                for (let i = 0; i < options.length; i++) {
                    var option = options[i];
                    const xWidth = option.xWidth;
                    const yWidth = option.xWidth;
                    const yOffset = option.yOffset;


                    const elem = meta.data[i];
                    if (elem != undefined) {
                        let raw = elem["$context"].raw;
                        let x0 = 0;
                        let y0 = 0;
                        if (x != undefined) {
                            x0 = x.getPixelForValue(i) - (xWidth / 2);
                            y0 = elem.y - yWidth + yOffset;
                        } else {
                            if (elem.startAngle == undefined) {
                                x0 = elem.x;
                                y0 = elem.y;
                            } else {
                                const piePos = getPieIconPos(elem);
                                x0 = piePos.x;
                                y0 = piePos.y + yOffset;
                            }
                        }

                        if (raw < 0) {
                            y0 = y.getPixelForValue(0) - yWidth;
                        }

                        const img = cmdrIconsMap.get(option.cmdr);

                        if (img == undefined) {

                            const img = new Image();
                            img.onload = () => {
                                ctx.drawImage(img, x0, y0, xWidth, yWidth);
                            };
                            img.src = option.imageSrc;
                        } else {
                            ctx.drawImage(img, x0, y0, img.width, img.height);
                        }
                    }
                }
            }
            ctx.restore();
        }
    };
}

