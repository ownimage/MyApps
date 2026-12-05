// SolarControlar — Graph tab: Chart.js time-series graph of power data.
// Mirrors the Flask app's "Graph" tab with date selector and series checkboxes.

var _graphInitialized = false;
var _powerChart = null;

// Series palette: the THEME variables (resolved at draw time by
// resolveSeriesColor - Chart.js needs a concrete colour, not a var()).
var SOLAR_SERIES = {
  solar:         { label: "Solar",         color: "--solar-series-solar", axis: "power" },
  grid:          { label: "Grid",          color: "--solar-series-grid",    axis: "power" },
  home:          { label: "Home",          color: "--solar-series-home", axis: "power" },
  battery:       { label: "Battery",       color: "--solar-series-battery",  axis: "power" },
  battery_level: { label: "Battery Level", color: "--solar-series-battery-level",  axis: "soc" }
};

function resolveSeriesColor(name) {
  if (typeof name !== "string" || name.charAt(0) !== "-") return name;
  var v = getComputedStyle(document.getElementById("tab-graph") || document.body).getPropertyValue(name).trim();
  return v || name;
}

// Both daily charts use wall-clock minutes so every day spans 00:00 to 24:00,
// including partial days and daylight-saving transitions in local history.
function solarTimeLabel(minutes) {
  return String(Math.floor(minutes / 60)).padStart(2, '0') + ':' + String(Math.floor(minutes % 60)).padStart(2, '0');
}
function solarDayGridColor(context) {
  var color = resolveSeriesColor('--bs-border-color');
  return context.tick && !context.tick.label
    ? Chart.helpers.color(color).alpha(0.35).rgbString() : color;
}
// Each chart owns its controls; zoom changes only the viewport, never the data.
function solarZoomSelector(prefix) {
  return '<label class="visually-hidden" for="'+prefix+'-zoom">Zoom</label>' +
    '<smd-select id="'+prefix+'-zoom" onchange="updateSolarDayWindow(\''+prefix+'\')"></smd-select>';
}
function solarZoomControls(prefix) {
  return '<div class="solar-chart-slider-row">' +
    '<div id="'+prefix+'-zoom-controls" class="solar-chart-slider">' +
    '<label class="visually-hidden" for="'+prefix+'-start">Start time</label>' +
    '<input id="'+prefix+'-start" type="range" class="form-range" min="0" max="0" step="5" value="0" disabled ' +
    'aria-describedby="'+prefix+'-window" oninput="updateSolarDayWindow(\''+prefix+'\')">' +
    '<output id="'+prefix+'-window" for="'+prefix+'-start '+prefix+'-zoom">00:00 - 24:00</output>' +
    '</div>' +
    '<smd-button id="'+prefix+'-view-toggle" class="solar-chart-toggle" variant="secondary" size="small" ' +
    'icon="fa-solid fa-plus" aria-label="Zoom in graph" aria-pressed="false" ' +
    'onclick="toggleSolarGraphControls(\''+prefix+'\')"></smd-button></div>';
}
function toggleSolarGraphControls(prefix) {
  var controls = $id(prefix+'-controls');
  controls.hidden = !controls.hidden;
  var button = $id(prefix+'-view-toggle');
  button.setAttribute('icon', controls.hidden ? 'fa-solid fa-minus' : 'fa-solid fa-plus');
  button.setAttribute('aria-label', controls.hidden ? 'Zoom out graph' : 'Zoom in graph');
  button.setAttribute('aria-pressed', String(controls.hidden));
  $id('mainTabs').querySelectorAll(':scope > .smd-tab-list, :scope > .smd-tab-line').forEach(function(element) {
    element.hidden = controls.hidden;
  });
}
function initSolarZoom(prefix) {
  var select = $id(prefix+'-zoom');
  select.options = [24,12,6,3,1].map(function(hours) {
    return {value:String(hours),label:hours===24 ? 'Full day' : hours+' hour'+(hours===1?'':'s')};
  });
  select.value = '24';
  // Custom select hosts are not labelable native elements. Name the actual
  // button with both its hidden field label and its current selected value.
  $id(prefix+'-controls').querySelectorAll('smd-select').forEach(function(field) {
    var label = document.querySelector('label[for="'+field.id+'"]');
    var value = field.querySelector('.smd-select-label');
    label.id = field.id+'-label';
    value.id = field.id+'-selected';
    field.querySelector('button').setAttribute('aria-labelledby',label.id+' '+value.id);
  });
}
function solarDayWindow(prefix) {
  var zoom = $id(prefix+'-zoom'), slider = $id(prefix+'-start');
  var hours = zoom ? Number(zoom.value) : 24;
  if ([24,12,6,3,1].indexOf(hours) === -1) hours = 24;
  var duration = hours*60;
  var start = Math.max(0, Math.min(1440-duration, slider ? Number(slider.value)||0 : 0));
  return {start:start,end:start+duration,hours:hours};
}
function updateSolarDayWindow(prefix) {
  var window = solarDayWindow(prefix), slider = $id(prefix+'-start');
  slider.max = String(1440-window.hours*60);
  slider.value = String(window.start);
  slider.disabled = window.hours === 24;
  slider.setAttribute('aria-valuetext',solarTimeLabel(window.start));
  $id(prefix+'-window').textContent = solarTimeLabel(window.start)+' - '+solarTimeLabel(window.end);
  var chart = prefix==='graph' ? _powerChart : _energyChart;
  if (!chart || (prefix==='energy' && $id('energy-period').value!=='day')) return;
  var axis = solarDayAxis(prefix);
  chart.options.scales.x.min = axis.min;
  chart.options.scales.x.max = axis.max;
  chart.options.scales.x.ticks.stepSize = axis.ticks.stepSize;
  chart.options.scales.x.ticks.callback = axis.ticks.callback;
  chart.update('none');
}
function solarDayAxis(prefix) {
  var window = solarDayWindow(prefix);
  var tickStep = window.hours >= 12 ? 30 : window.hours >= 3 ? 15 : 5;
  var labelStep = window.hours >= 12 ? 60 : window.hours >= 6 ? 30 : window.hours >= 3 ? 15 : 10;
  return {
    type: 'linear', min: window.start, max: window.end,
    ticks: {
      stepSize: tickStep, autoSkip: false, maxRotation: 90,
      color: resolveSeriesColor('--bs-body-color'),
      callback: function (value) { return value === window.end || (value-window.start) % labelStep === 0 ? solarTimeLabel(value) : ''; }
    },
    grid: { color: solarDayGridColor },
    title: { display: true, text: 'Time', color: resolveSeriesColor('--bs-body-color') }
  };
}

// Re-read the theme palette for the drawn chart (the base theme sheet loads
// asynchronously, so this is also bound to its `load`).
function refreshGraphColors() {
  if (!_powerChart) return;
  var keys = Object.keys(SOLAR_SERIES);
  _powerChart.data.datasets.forEach(function (ds, i) {
    var c = resolveSeriesColor(SOLAR_SERIES[keys[i]].color);
    ds.borderColor = c;
    ds.backgroundColor = c;
  });
  var ink = resolveSeriesColor("--bs-body-color");
  _powerChart.options.color = ink;
  _powerChart.options.plugins.legend.labels.color = ink;
  Object.keys(_powerChart.options.scales).forEach(function (key) {
    var scale = _powerChart.options.scales[key];
    scale.ticks.color = ink;
    if (scale.title) scale.title.color = ink;
    scale.grid.color = key === "x" ? solarDayGridColor : resolveSeriesColor("--bs-border-color");
  });
  _powerChart.update("none");
}

function initGraphTab() {
  if (_graphInitialized) return;
  _graphInitialized = true;
  renderGraphTab();
  ["bootstrap-theme-css", "theme-override-mode", "theme-override-specific"].forEach(function (id) {
    var sheet = document.getElementById(id);
    if (sheet) sheet.addEventListener("load", refreshGraphColors);
  });
  // Mode attributes change before the asynchronous override sheets load.
  new MutationObserver(refreshGraphColors).observe(document.documentElement, { attributes: true, attributeFilter: ["data-bs-theme", "data-theme"] });
  document.addEventListener("smd-theme-change", refreshGraphColors);
}

function renderGraphTab() {
  var container = $id("tab-graph");
  if (!container) return;

  container.innerHTML =
    '<div id="graph-controls" class="solar-chart-controls">' +
      '<div class="solar-chart-fields">' +
      '<label class="visually-hidden" for="graph-date">Day</label>' +
      '<smd-select id="graph-date" onchange="loadGraphData()">' +
        '<option value="">Select a day</option>' +
      '</smd-select>' + solarZoomSelector('graph') + '</div>' +
      '<div class="graph-checkboxes solar-chart-checkboxes">' +
        '<smd-checkbox class="graph-series" value="solar" checked onchange="if (!event.detail) loadGraphData()">Solar</smd-checkbox>' +
        '<smd-checkbox class="graph-series" value="grid" checked onchange="if (!event.detail) loadGraphData()">Grid</smd-checkbox>' +
        '<smd-checkbox class="graph-series" value="home" checked onchange="if (!event.detail) loadGraphData()">Home</smd-checkbox>' +
        '<smd-checkbox class="graph-series" value="battery" checked onchange="if (!event.detail) loadGraphData()">Battery</smd-checkbox>' +
        '<smd-checkbox class="graph-series" value="battery_level" checked onchange="if (!event.detail) loadGraphData()">Battery Level</smd-checkbox>' +
      '<smd-checkbox id="graph-points" onchange="if (!event.detail) loadGraphData()">Data Points</smd-checkbox>' +
    '</div></div>' + solarZoomControls('graph') +
    '<div class="graph-wrap bg-body border rounded p-3 position-relative">' +
      '<canvas id="powerChart" class="w-100"></canvas>' +
      '<p id="graph-empty" class="loading text-body fst-italic d-none mb-0">No power data available for this day.</p>' +
    '</div>';

  initSolarZoom('graph');
  loadGraphDates();
}

function loadGraphDates() {
  var select = $id("graph-date");
  if (!select) return;

  solarApi.getPowerDates()
    .then(function (data) {
      var dates = data.dates || [];
      if (!dates.length) {
        select.options = [{ value: "", label: "No data available" }];
        return;
      }
      select.options = dates.map(function (d) { return { value: d, label: d }; });
      select.value = dates[0];
      loadGraphData();
    })
    .catch(function () {
      select.options = [{ value: "", label: "Error loading dates" }];
    });
}

function loadGraphData() {
  var date = $id("graph-date");
  var empty = $id("graph-empty");
  if (!date || !date.value) return;

  var dateVal = date.value;

  solarApi.getPowerData(dateVal)
    .then(function (data) {
      var times = data.times || [];
      var hasData = times.length > 0;
      if (empty) empty.classList.toggle("d-none", hasData);

      var minutes = times.map(function (t) {
        var parts = t.split(':');
        return Number(parts[0]) * 60 + Number(parts[1]) + Number(parts[2] || 0) / 60;
      });

      var seriesData = {};
      Object.keys(SOLAR_SERIES).forEach(function (key) {
        var values = data[key] || [];
        seriesData[key] = minutes.map(function (minute, i) {
          var v = values[i];
          return { x: minute, y: (v === null || v === undefined) ? null : v };
        });
      });

var visible = {};
  var graphTab = $id("tab-graph");
  if (graphTab) {
    graphTab.querySelectorAll(".graph-series").forEach(function (cb) {
      visible[cb.value] = cb.checked;
    });
  }

      renderGraph(seriesData, visible);
    })
    .catch(function () {
      if (empty) {
        empty.classList.remove("d-none");
        empty.textContent = "Error loading data";
      }
    });
}

function renderGraph(seriesData, visible) {
  if (typeof Chart === "undefined") {
    console.warn("Chart.js not loaded");
    return;
  }

  var ctx = $id("powerChart");
  if (!ctx) return;

  var showPoints = $id("graph-points");
  var showPts = showPoints ? showPoints.checked : false;

  var datasets = [];
  Object.keys(SOLAR_SERIES).forEach(function (key) {
    datasets.push({
      label: SOLAR_SERIES[key].label,
      data: seriesData[key],
      borderColor: resolveSeriesColor(SOLAR_SERIES[key].color),
      backgroundColor: resolveSeriesColor(SOLAR_SERIES[key].color),
      borderWidth: 2,
      pointRadius: showPts ? 2 : 0,
      pointHoverRadius: showPts ? 2 : 0,
      spanGaps: false,
      tension: 0,
      yAxisID: SOLAR_SERIES[key].axis === "soc" ? "ySoc" : "yPower",
      hidden: !visible[key]
    });
  });

  if (_powerChart) {
    _powerChart.destroy();
  }

  _powerChart = new Chart(ctx.getContext("2d"), {
    type: "line",
    data: { datasets: datasets },
    options: {
      color: resolveSeriesColor("--bs-body-color"),
      plugins: {
        legend: { labels: { color: resolveSeriesColor("--bs-body-color") } },
        tooltip: { callbacks: { title: function (items) { return items.length ? solarTimeLabel(items[0].parsed.x) : ''; } } }
      },
      responsive: true,
      maintainAspectRatio: false,
      interaction: { mode: "index", intersect: false },
      scales: {
        x: solarDayAxis('graph'),
        yPower: {
          type: "linear",
          position: "left",
          beginAtZero: true,
          ticks: {
            color: resolveSeriesColor("--bs-body-color"),
            stepSize: 1000,
            callback: function (value) { return value + " W"; }
          },
          title: { color: resolveSeriesColor("--bs-body-color"), display: true, text: "Power (W)" },
          grid: { color: resolveSeriesColor("--bs-border-color") }
        },
        ySoc: {
          type: "linear",
          position: "right",
          min: 0,
          max: 100,
          ticks: { color: resolveSeriesColor("--bs-body-color") },
          title: { color: resolveSeriesColor("--bs-body-color"), display: true, text: "Battery Level (%)" },
          grid: { drawOnChartArea: false }
        }
      }
    }
  });
}
