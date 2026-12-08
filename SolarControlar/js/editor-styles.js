var MAIN_TAB_STYLES = `
  #mainTabs .smd-tab-panel { background-color: var(--bs-body-bg); color: var(--solar-ink, var(--bs-body-color)); --bs-body-color: var(--solar-ink); --bs-body-color-rgb: var(--solar-ink-rgb); }
  /* Keep translucent cards over the same page surface as shared cards. */
  #mainTabs #power-panel { background-color: transparent; }
  #tab-power { background-color: var(--bs-body-bg); }
  #mainTabs .solar-now-layout { display: grid; grid-template-columns: minmax(0, 1fr); gap: 1rem; align-items: start; }
  #mainTabs .solar-now-layout > * { min-width: 0; }
  @media (orientation: landscape) {
    #mainTabs .solar-now-layout { grid-template-columns: minmax(0, 1fr) minmax(0, 3fr); align-items: center; }
    #mainTabs .solar-now-layout > solar-tiles { --solar-tiles-columns: 1; }
  }
  #mainTabs .access-badge { background-image: none; opacity: 1; }

  .smd-tab-panel .log-output,
  .smd-tab-panel .forecast-output {
    font-family: monospace;
    white-space: pre-wrap;
    overflow-y: auto;
    line-height: 1.5;
  }
  .smd-tab-panel .log-output { height: 60vh; }
  .smd-tab-panel .forecast-output { height: 50vh; }
  .smd-tab-panel .graph-wrap { height: 60vh; }
  .solar-chart-controls { display: grid; gap: .5rem; margin-bottom: .5rem; }
  .solar-chart-controls[hidden], .solar-chart-slider[hidden] { display: none; }
  .solar-chart-fields { display: flex; align-items: center; gap: .4rem; }
  .solar-chart-fields > smd-select { width: auto; min-width: 0; }
  .solar-chart-checkboxes { display: flex; flex-wrap: wrap; align-items: center; gap: .5rem; }
  .solar-chart-checkboxes smd-checkbox { white-space: nowrap; }
  .solar-chart-slider-row { display: flex; align-items: center; gap: .5rem; margin-bottom: .5rem; }
  .solar-chart-slider { display: flex; align-items: center; gap: .5rem; flex: 1; min-width: 0; }
  .solar-chart-slider .form-range { flex: 1; min-width: 0; width: 0; margin: 0; }
  .solar-chart-slider output { flex-shrink: 0; white-space: nowrap; }
  .solar-chart-toggle > button { display: flex; align-items: center; justify-content: center; border-radius: 50%; width: 2rem; height: 2rem; padding: 0; }
  .solar-chart-toggle .smd-button-label { display: none; }
  @media (max-width: 480px) {
    .smd-tab-panel .log-select { width: 100%; }
    .solar-chart-fields { gap: .25rem; }
    .solar-chart-fields > smd-select > button { font-size: var(--smd-type-p); padding-left: .4rem; padding-right: 1.5rem; background-position: right .35rem center; }
    .solar-chart-checkboxes { flex-wrap: nowrap; justify-content: space-between; gap: .15rem; }
    .solar-chart-checkboxes smd-checkbox { font-size: var(--smd-type-badge); }
    #graph-controls .solar-chart-checkboxes smd-checkbox { font-size: calc(var(--smd-type-badge) * .75); }
    .solar-chart-checkboxes label, .solar-chart-checkboxes input { font-size: inherit; }
    .solar-chart-checkboxes smd-checkbox input { margin-right: .15em; }
    .solar-chart-slider output { font-size: var(--smd-type-p); }
  }
`;
