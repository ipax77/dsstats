# Replay middle-control chart disappears on Blazor Server

## Reproduction

1. On a build with the original chart startup code, open the [reported replay](https://dsstats.pax77.org/replays?Replay=DE013810C481D781F9289FDE8E11A13EB4867783F3F45CC02B25B730DD8C9904) in a fresh browser tab.
2. Expand **Middle control** and let the initial animation finish.
3. Both team lines should stay visible. On the affected server build, the chart appeared briefly and then went blank. The same symptom was not observed on MyDsstats.

The browser console reported `Cannot read properties of undefined (reading 'visibleElements')` in the annotation plugin’s `beforeDraw` hook. The chart still held 56 data points per team when the draw failed.

## Cause

The same minimal Chromium test failed on the repository’s Chart.js 4.6.2 and 4.6.3 bundles. In a fresh page for each version, create a line chart, import the unmodified annotation 3.0.1 bundle, then call `chart.draw()`. Both versions throw the reported `visibleElements` exception. This test needs neither Blazor nor replay data.

Importing the annotation bundle registers it globally. Chart.js starts using it on live charts at their next draw or update. Annotation 3.0.1 allocates its per-chart state in `beforeInit`, which those charts have already passed. The old replay component also imported the plugin after construction, but populated its datasets after reinitialization. The new component supplies both team lines to the first chart. Its animation can draw while the Blazor Server reinitialization request is still in flight.

## Fix

All three hosts load Chart.js directly. Middle control requests the annotation module when it first has a marker to display. The player build map requests the same module for its two direction arrows. Both components update their existing charts. [Middle control](src/common/dsstats.weblib/Replays/ReplayMiddleChart.razor.cs) · [Build map](src/common/dsstats.weblib/Replays/BuildChart.razor)

The shared module maps annotation 3.0.1’s state setup and cleanup to the Chart.js `start` and `stop` hooks. Chart.js invokes those hooks when the plugin becomes active or inactive for each chart, including a chart that was already animating at import time. The bundle stays registered for the rest of the page session. [Annotation module](src/common/dsstats.weblib/wwwroot/js/chartAnnotations.js) · [Chart.js plugin lifecycle](https://www.chartjs.org/docs/latest/api/interfaces/Plugin.html#start)

The published MyDsstats PWA also precaches JavaScript assets during installation for offline use. Its charts still import and execute the annotation module on demand. [Offline cache](src/mydsstats/dsstats.pwa/wwwroot/service-worker.published.js)

## Verification

- On the reported replay in local Blazor Server, both 56-point lines remained visible. Selecting the five-minute breakpoint moved the marker from 1,242 to 300 seconds. Enabling tier upgrades increased the visible marker count from 2 to 12 on the same chart instance. Collapse and reopen restored both lines.
- In fresh browser sessions, opening either Middle control or the build map first fetched the annotation bundle once. The build map showed seven datasets and both direction arrows. Opening the other view reused the download.
- The standalone browser regression starts two ordinary charts, imports annotations late, forces a draw on both, adds a marker, and checks cleanup and recreation. Serve the repository root over HTTP and open the test page. It displays `Passed` on success. [Browser regression](src/tests/js/chartAnnotations.html)
- All seven middle-chart tests passed. Blazor Server, MyDsstats, and Windows MAUI built successfully. Interactive host verification covered Blazor Server.
