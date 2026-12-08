const { test, expect } = require("./functional-test");
const { createScreenshotAllThemes, seedOneDriveSettings, stubOneDriveBrowser } = require("./screenshot-helpers");

const sampleImagesData = require("../shared/sampleImages.json");

test('ListOfLists sections expanded collapsed and deletion screenshots', async ({page}, testInfo) => {
  const {openSections} = require('./lol-sections-helpers');
  const {applyThemeAndWait} = require('./theme-controls');
  await openSections(page);
  for (const mode of ['light','dark']) {
    await applyThemeAndWait(page,process.env.SCREENSHOT_THEME || 'superhero',mode);
    await page.setViewportSize({width:620,height:1000});
    await expect(page.locator('smd-button#listAddItemBtn, smd-button#listAddItemBottomBtn, smd-button#listAddSectionBtn, smd-button#listAddSectionBottomBtn')).toHaveCount(4);
    await expect(page.locator('smd-button.section-toggle > button > i.fa-caret-down')).toHaveCount(2);
    await expect(page.locator('smd-button.section-toggle > button.btn-info')).toHaveCount(2);
    const iconSizes = await page.locator('#listItemsList smd-button > button > i').evaluateAll(icons=>icons.map(icon=>getComputedStyle(icon).fontSize));
    expect(new Set(iconSizes).size).toBe(1);
    await expect(page.locator('smd-button.item-note-btn > button')).toHaveCount(4);
    await expect(page.locator('smd-button.item-delete > button')).toHaveCount(4);
    await expect(page.locator('.item-note-btn > button > i.fa-pencil')).toHaveCount(4);
    await expect(page.locator('.item-delete > button > i.fa-trash-can, .section-delete > button > i.fa-trash-can')).toHaveCount(6);
    const geometry = await page.evaluate(() => {
      const field = document.querySelector('.item-desc-input').getBoundingClientRect();
      return Array.from(document.querySelectorAll('#listItemsList smd-button > button')).map(button=> {
        const r = button.getBoundingClientRect();
        return Math.max(Math.abs(r.width-r.height),Math.abs(r.height-(field.height-2)));
      });
    });
    expect(Math.max(...geometry)).toBeLessThan(.2);
    await page.screenshot({path:testInfo.outputPath(`lol-sections-${mode}-expanded.png`)});
    await page.locator('[data-section-id="a"] .section-toggle').click();
    await expect(page.locator('[data-section-id="a"] .lol-section-items')).toBeHidden();
    await page.screenshot({path:testInfo.outputPath(`lol-sections-${mode}-collapsed.png`)});
    await page.locator('[data-section-id="a"] .section-delete').click();
    await expect(page.locator('smd-modal .smd-dialog')).toBeVisible();
    await page.screenshot({path:testInfo.outputPath(`lol-sections-${mode}-delete.png`)});
    await page.getByRole('button',{name:'Cancel',exact:true}).last().click();
    await page.locator('[data-section-id="a"] .section-toggle').click();
  }
});

test.describe('Solar graph views',()=>{
test.use({deviceScaleFactor:3});
test('Solar day zoom windows desktop and mobile',async({page})=>{
  const {mockFlaskApi}=require('./solar-fixtures');
  const {theme}=require('./solar-appearance-helpers');
  const {pickOption}=require('./theme-controls');
  await mockFlaskApi(page);
  await page.goto('/SolarControlar/',{waitUntil:'domcontentloaded'});
  await page.evaluate(()=>{Chart.defaults.animation=false;});
  for(const mode of ['light','dark']) {
    await theme(page,process.env.SCREENSHOT_THEME||'superhero',mode);
    for(const [tab,prefix,key] of [['Power','graph','_powerChart'],['kWh','energy','_energyChart']]) {
      await page.getByRole('tab',{name:tab,exact:true}).click();
      await expect.poll(()=>page.evaluate(key=>!!window[key],key)).toBe(true);
      await pickOption(page,'#'+prefix+'-zoom',tab==='Power'?'1':'6');
      await page.locator('#'+prefix+'-start').evaluate(el=>{el.value='360';el.dispatchEvent(new Event('input',{bubbles:true}));});
      await expect(page.locator('#'+prefix+'-window')).toHaveText(tab==='Power'?'06:00 - 07:00':'06:00 - 12:00');
      for(const width of [1280,390]) {
        await page.setViewportSize({width,height:width===390?797:900});
        await expect.poll(()=>page.evaluate(key=>{
          const c=window[key],r=c.canvas.getBoundingClientRect();
          return Math.abs(c.width-r.width)<2 && c.scales.x.min===360;
        },key)).toBe(true);
        expect(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBe(true);
        await page.screenshot({path:test.info().outputPath(`solar-zoom-${mode}-${prefix}-${width}.png`),fullPage:true});
        const toggle=page.locator('#'+prefix+'-view-toggle button');
        await toggle.click();
        await expect(page.locator('#'+prefix+'-controls')).toBeHidden();
        await expect(toggle).toHaveAccessibleName('Zoom out graph');
        await expect(page.locator('#mainTabs > .smd-tab-list')).toBeHidden();
        await expect(page.locator('#'+prefix+'-view-toggle')).toHaveAttribute('icon','fa-solid fa-minus');
        await expect(page.locator('#'+prefix+'-start')).toBeVisible();
        await page.screenshot({path:test.info().outputPath(`solar-zoom-${mode}-${prefix}-${width}-collapsed.png`),fullPage:true});
        await toggle.click();
        await expect(page.locator('#mainTabs > .smd-tab-list')).toBeVisible();
        await expect(page.locator('#'+prefix+'-view-toggle')).toHaveAttribute('icon','fa-solid fa-plus');
      }
    }
  }
});
});

const TEST_STREAMS = [
  {
    id: "stream_1",
    title: "Work",
    description: "Work tasks",
    tab: "progress",
    image: "Work 1",
    sequence: 1,
    jobs: [
      {
        id: "job_1",
        title: "Report",
        description: "Weekly report",
        active: true,
        frequency: "daily",
        sequence: 1,
        suffix: true,
        dayType: "dayOfYear",
        mod: "",
        image: "Computer",
        tasks: []
      },
      {
        id: "job_2",
        title: "Meeting",
        description: "Standup meeting",
        active: true,
        frequency: "weekdays",
        sequence: 2,
        suffix: false,
        dayType: "dayOfYear",
        mod: "",
        image: "Planning",
        tasks: []
      }
    ]
  },
  {
    id: "stream_2",
    title: "Chores",
    description: "Household chores",
    tab: "maintenance",
    image: "Home 1",
    sequence: 2,
    jobs: [
      {
        id: "job_4",
        title: "Dishes",
        description: "Wash dishes",
        active: true,
        frequency: "daily",
        sequence: 1,
        suffix: false,
        dayType: "dayOfYear",
        mod: "",
        image: "Home",
        tasks: []
      },
      {
        id: "job_5",
        title: "Laundry",
        description: "Do laundry",
        active: true,
        frequency: "weekly",
        sequence: 2,
        suffix: false,
        dayType: "dayOfYear",
        mod: "1",
        image: "Checklist",
        tasks: []
      }
    ]
  },
  {
    id: "stream_3",
    title: "Fitness",
    description: "Exercise routines",
    tab: "progress",
    image: "Fitness 1",
    sequence: 3,
    jobs: [
      {
        id: "job_3",
        title: "Run",
        description: "Morning run",
        active: true,
        frequency: "daily",
        sequence: 1,
        suffix: false,
        dayType: "dayOfYear",
        mod: "",
        image: "Running Shoe",
        tasks: [],
        sleepUntil: "",
        time: "07:00"
      },
      {
        id: "job_6",
        title: "Gym",
        description: "Weight training",
        active: false,
        frequency: "weekdays",
        sequence: 2,
        suffix: false,
        dayType: "dayOfYear",
        mod: "",
        image: "Fitness 2",
        tasks: []
      }
    ]
  }
];

const now = new Date();
const todayStr = now.getFullYear() + "-" + String(now.getMonth()+1).padStart(2,"0") + "-" + String(now.getDate()).padStart(2,"0");

function futureDateStr(daysFromNow) {
  const d = new Date();
  d.setDate(d.getDate() + daysFromNow);
  return d.getFullYear() + "-" + String(d.getMonth()+1).padStart(2,"0") + "-" + String(d.getDate()).padStart(2,"0");
}

function refreshPmdAfterTheme() {
  if (typeof renderMain === "function") renderMain();
  if (typeof renderImagesEditor === "function") {
    const imagesEditor = document.getElementById("imagesEditor");
    if (imagesEditor && !imagesEditor.classList.contains("d-none")) renderImagesEditor();
  }
  const streamsEditor = document.getElementById("streamsEditor");
  const streamEditPageOpen = !!document.getElementById("streamEditPage") && document.getElementById("streamEditPage").hasAttribute("open");
  if (streamsEditor && !streamsEditor.classList.contains("d-none") && !streamEditPageOpen && typeof renderStreamsEditor === "function") {
    renderStreamsEditor();
  }
  const jobEditPageEl = document.getElementById("jobEditPage");
  const jobPageOpen = !!jobEditPageEl && !jobEditPageEl.classList.contains("d-none");
  if (jobPageOpen) {
    if (typeof updateJobStreamPreview === "function") updateJobStreamPreview();
    if (typeof updateJobImagePreview === "function" && typeof jobsBuffer !== "undefined" && jobsBuffer) {
      updateJobImagePreview(jobsBuffer.image);
    }
  }
  if (streamEditPageOpen) {
    if (typeof updateStreamImagePreview === "function" && typeof editBuffer !== "undefined" && editBuffer) {
      updateStreamImagePreview(editBuffer.image);
    }
  }
  // The Gantt chart is a revo-grid that reads the theme tokens itself, so it has
  // to be re-projected on a theme/mode swap (its own MutationObserver only
  // watches `data-bs-theme`, which does not change on a same-mode theme swap).
  if (typeof refreshGanttIfOpen === "function") refreshGanttIfOpen();
}

const screenshotAllThemes = createScreenshotAllThemes("pmd", refreshPmdAfterTheme);

function seedMainView(page) {
  return page.evaluate(({ data, ds }) => {
    localStorage.setItem("planmydays_streams", JSON.stringify(data));
    localStorage.setItem("planmydays_today_order", JSON.stringify(["job_1", "job_2", "job_4", "job_3", "job_5", "job_6"]));
    localStorage.setItem("planmydays_last_gen", ds);
    localStorage.setItem("planmydays_completed", JSON.stringify([]));
  }, { data: TEST_STREAMS, ds: todayStr });
}

test.describe("PlanMyDay - Screenshots", () => {

  test.describe.configure({ timeout: 360000 });

  test.use({
    viewport: { width: 390, height: 797 },
    deviceScaleFactor: 3,
    userAgent: "Mozilla/5.0 (Linux; Android 13; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Mobile Safari/537.36",
    hasTouch: true,
    isMobile: true,
  });

  test.beforeEach(async ({ page }) => {
    await page.addInitScript(() => {
      Object.defineProperty(window, "devicePixelRatio", {
        get: () => 3,
        configurable: true,
      });
    });
    await page.goto("/PlanMyDay/");
    await page.evaluate((images) => {
      localStorage.clear();
      localStorage.setItem("planmydays_fontSize", "xsmall");
      localStorage.setItem("planmydays_iconSize", "small");
      localStorage.setItem("planmydays_density", "compact");
      localStorage.setItem("planmydays_touchSize", "normal");
      localStorage.setItem("shared-images", JSON.stringify(images));
    }, sampleImagesData.images);
    await page.reload();
    await page.waitForLoadState("domcontentloaded");
  });

  test("main view", async ({ page }) => {
    await seedMainView(page);
    await page.reload();
    await page.waitForSelector(".today-drag-card");
    await screenshotAllThemes(page, "main-view.png");
    await page.evaluate(() => changeTouchSize("large"));
    await screenshotAllThemes(page, "main-view-large.png");
  });

  test("main view - split list progress", async ({ page }) => {
    await seedMainView(page);
    await page.evaluate(() => localStorage.setItem("planmydays_splitList", "true"));
    await page.reload();
    await page.waitForSelector(".today-drag-card");
    await screenshotAllThemes(page, "main-view-split-progress.png");
  });

  test("main view - split list maintenance", async ({ page }) => {
    await seedMainView(page);
    await page.evaluate(() => localStorage.setItem("planmydays_splitList", "true"));
    await page.reload();
    await page.waitForSelector(".today-drag-card");
    await page.locator("#todayTabs .smd-tab-btn").filter({ hasText: "Maintenance" }).click();
    await page.waitForTimeout(300);
    await screenshotAllThemes(page, "main-view-split-maintenance.png");
  });

  test("main view - hide done", async ({ page }) => {
    await seedMainView(page);
    await page.evaluate(() => {
      localStorage.setItem("planmydays_completed", JSON.stringify(["job_1", "job_3"]));
      localStorage.setItem("planmydays_hideDone", "true");
    });
    await page.reload();
    await page.waitForSelector(".today-drag-card");
    await screenshotAllThemes(page, "main-view-hide-done.png");
  });

  test.describe("gantt", () => {
    // The Gantt is a desktop-shaped view: at the phone viewport the grid
    // virtualises the timeline columns off-screen and NO bars render (the scene
    // would be an empty grid), so this scene uses a wide viewport instead.
    test.use({ viewport: { width: 1280, height: 900 }, deviceScaleFactor: 1, hasTouch: false, isMobile: false });

    test("empty stream edit footer", async ({ page }) => {
      await seedMainView(page);
      await page.evaluate(() => {
        const streams = loadStreams();
        streams.push({ title: "Empty stream", sequence: streams.length + 1, jobs: [] });
        saveStreams(streams);
        openStreamsEditor();
        editStream(streams.length - 1);
      });
      await expect(page.locator("#streamEditPage .smd-page-footer smd-button#btnStreamEditDelete button")).toBeVisible();
      await expect(page.locator("#streamEditPage .smd-page-footer smd-button")).toHaveText(["Cancel", "Delete", "OK"]);
      await screenshotAllThemes(page, "empty-stream-edit.png");
    });

    test("gantt stream drop boundary", async ({ page }) => {
      await seedMainView(page);
      await page.evaluate(() => localStorage.setItem("planmydays_showGantt", "true"));
      await page.reload();
      await page.evaluate(() => openGantt());
      const showBoundary = async () => {
        await page.evaluate(() => document.dispatchEvent(new PointerEvent("pointercancel", { bubbles: true })));
        await page.mouse.up();
        const source = page.locator(".pmd-gantt-job-name").filter({ hasText: /^Report/ });
        await expect(source).toBeVisible();
        const header = page.locator(".pmd-gantt-stream-title").filter({ hasText: /^Chores$/ });
        const sr = await source.boundingBox();
        const hr = await header.locator("xpath=ancestor::*[contains(@class,'rgRow')]").boundingBox();
        await page.mouse.move(sr.x + sr.width / 2, sr.y + sr.height / 2);
        await page.mouse.down();
        await page.mouse.move(sr.x + sr.width / 2, hr.y + hr.height * .75, { steps: 6 });
        await expect(page.locator(".pmd-gantt-drop-target")).toHaveCount(1);
      };
      await screenshotAllThemes(page, "gantt-stream-drop.png", { beforeCapture: showBoundary });
      await page.mouse.up();
      await expect.poll(() => page.evaluate(() => loadStreams().find(s => s.title === "Chores").jobs[0].title)).toBe("Report");
    });

    test("gantt", async ({ page }) => {
      // The Gantt page only exists once the "Show Gantt" setting is on, and the
      // chart needs seeded streams to draw bars (see TEST_STREAMS).
      test.setTimeout(600000);
      await seedMainView(page);
      await page.evaluate(() => localStorage.setItem("planmydays_showGantt", "true"));
      await page.reload();
      await page.waitForLoadState("domcontentloaded");
      await page.evaluate(() => openGantt());
      await page.waitForFunction(() => document.querySelectorAll(".rg-gantt-bar").length > 0, null, { timeout: 30000 });
      await expect(page.locator("#ganttPage .smd-page-header smd-button")).toHaveCount(8);
      await screenshotAllThemes(page, "gantt.png");
    });
  });

  test("main menu dropdown", async ({ page }) => {
    await page.locator("#btnMainMenu").click();
    await page.waitForSelector(".dropdown-menu.show");
    await page.waitForTimeout(200);
    // Re-hover per theme/mode: each theme re-lays-out the menu (different
    // Bootstrap padding), so a single hover before the loop is lost for themes
    // whose item rect moves away from the fixed pointer.
    const hoverLaunch = async (p) => {
      await p.evaluate(() => { changeAutoHideMenu(true); hideNav(); });
      await expect(p.locator("#mainNav")).not.toHaveClass(/nav-hidden/);
      await p.locator("#mainNav .launch-submenu-toggle").hover();
      await expect(p.locator('#mainNav .launch-submenu-menu .dropdown-item').filter({ hasText: /^Clock$/ })).toBeVisible();
      await p.waitForTimeout(100);
    };
    await hoverLaunch(page);
    await screenshotAllThemes(page, "main-menu-dropdown.png", { beforeCapture: hoverLaunch });
  });

  test("add card modal", async ({ page }) => {
    await seedMainView(page);
    await page.reload();
    await page.getByText("+ Add Job").click();
    await page.locator("#jobEditPage").waitFor({ state: "visible" });
    await page.waitForTimeout(400);
    await screenshotAllThemes(page, "main-screen-add-job.png");
  });

  test("settings", async ({ page }) => {
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Settings" }).click();
    await page.waitForSelector("#settingsPage:not(.d-none)");
    await screenshotAllThemes(page, "settings.png");
  });

  test("settings - appearance", async ({ page }) => {
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Settings" }).click();
    await page.waitForSelector("#settingsPage:not(.d-none)");
    await page.locator("#appearance-tab").click();
    await page.waitForTimeout(300);
    await screenshotAllThemes(page, "settings-appearance.png");
  });

  test("settings - schedule", async ({ page }) => {
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Settings" }).click();
    await page.waitForSelector("#settingsPage:not(.d-none)");
    await page.locator("#schedule-tab").click();
    await page.waitForTimeout(300);
    await screenshotAllThemes(page, "settings-schedule.png");
  });

  test("settings - danger zone", async ({ page }) => {
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Settings" }).click();
    await page.waitForSelector("#settingsPage:not(.d-none)");
    await page.locator("#danger-tab").click();
    await page.locator("#showDanger").check();
    await page.waitForTimeout(300);
    await screenshotAllThemes(page, "settings-danger.png");
  });

  test("streams editor", async ({ page }) => {
    const streamsWithSleepWait = JSON.parse(JSON.stringify(TEST_STREAMS));
    streamsWithSleepWait[0].jobs[0].sleepUntil = futureDateStr(30);
    streamsWithSleepWait[0].jobs[1].waitFor = "the meeting to start";
    streamsWithSleepWait[0].jobs.push({
      id: "job_7", title: "Water Plants", description: "", active: true,
      frequency: "daily", sequence: 3, suffix: false, dayType: "dayOfYear", mod: "",
      image: "", tasks: []
    });
    streamsWithSleepWait[0].jobs.push({
      id: "job_8", title: "Pay Bills", description: "", active: true,
      frequency: "weekdays", sequence: 4, suffix: false, dayType: "dayOfYear", mod: "",
      image: "", tasks: [], schedule: { type: "weekdays" }
    });
    await page.evaluate((data) => {
      localStorage.setItem("planmydays_streams", JSON.stringify(data));
    }, streamsWithSleepWait);
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Streams" }).click();
    await page.waitForSelector("#streamEditorList .accordion-item");
    await page.locator("#streamEditorList .stream-header-main").first().click();
    await page.locator("#streamEditorList .accordion-collapse.show").waitFor({ state: "visible", timeout: 5000 });
    await page.waitForSelector("#streamEditorList smd-badge[variant=info]", { state: "attached" });
    await expect(page.locator("#streamEditorList .accordion-collapse.show smd-badge[variant=primary]").filter({ hasText: "Weekdays" })).toHaveCount(1);
    await screenshotAllThemes(page, "streams-edit.png");
    await page.evaluate(() => changeTouchSize("large"));
    await page.waitForFunction(() => window.SmdDragHandle && SmdDragHandle.defaultSize === "large");
    await screenshotAllThemes(page, "streams-edit-large.png");
  });

  test("stream add modal", async ({ page }) => {
    await page.evaluate((data) => {
      localStorage.setItem("planmydays_streams", JSON.stringify(data));
    }, TEST_STREAMS);
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Streams" }).click();
    await page.waitForSelector("#streamEditorList .accordion-item");
    await page.getByRole("button", { name: "Add Stream" }).click();
    await page.locator("#streamEditPage").waitFor({ state: "visible" });
    await page.waitForTimeout(400);
    await screenshotAllThemes(page, "stream-add.png");
  });

  test("jobs editor", async ({ page }) => {
    await page.evaluate((data) => {
      localStorage.setItem("planmydays_streams", JSON.stringify(data));
    }, TEST_STREAMS);
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Streams" }).click();
    await page.waitForSelector("#streamEditorList .accordion-item");
    await page.locator("#streamEditorList .stream-header-main").first().click();
    await page.locator("#streamEditorList .accordion-collapse.show").waitFor({ state: "visible", timeout: 5000 });
    await page.waitForSelector("#streamEditorList .accordion-body .job-drag-card");
    await screenshotAllThemes(page, "stream-job-list.png");
  });

  test("add job modal", async ({ page }) => {
    await page.evaluate((data) => {
      localStorage.setItem("planmydays_streams", JSON.stringify(data));
    }, TEST_STREAMS);
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Streams" }).click();
    await page.waitForSelector("#streamEditorList .accordion-item");
    await page.locator("#streamEditorList .stream-header-main").first().click();
    await page.locator("#streamEditorList .accordion-collapse.show").waitFor({ state: "visible", timeout: 5000 });
    await page.getByRole("button", { name: "Add Job" }).first().click();
    await page.locator("#jobEditPage").waitFor({ state: "visible" });
    await page.waitForTimeout(400);
    await screenshotAllThemes(page, "stream-add-job.png");
  });

  test("jobs search", async ({ page }) => {
    const streamsWithSleepWait = JSON.parse(JSON.stringify(TEST_STREAMS));
    streamsWithSleepWait[0].jobs[0].sleepUntil = futureDateStr(30);
    streamsWithSleepWait[0].jobs[0].time = "09:00";
    streamsWithSleepWait[0].jobs[1].waitFor = "the meeting to start";
    await page.evaluate((data) => {
      localStorage.setItem("planmydays_streams", JSON.stringify(data));
    }, streamsWithSleepWait);
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Search Jobs" }).click();
    await page.waitForSelector("#jobSearchEditor:not(.d-none)");
    await page.waitForSelector("#jobSearchList pmd-job-summary-card");
    await screenshotAllThemes(page, "jobs-search.png");
  });

  test("jobs search - filtered", async ({ page }) => {
    await page.evaluate((data) => {
      localStorage.setItem("planmydays_streams", JSON.stringify(data));
    }, TEST_STREAMS);
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Search Jobs" }).click();
    await page.waitForSelector("#jobSearchEditor:not(.d-none)");
    await page.waitForSelector("#jobSearchList pmd-job-summary-card");
    await page.locator("#jobSearchInput").fill("meet");
    await page.waitForTimeout(200);
    await screenshotAllThemes(page, "jobs-search-filtered.png");
  });

  async function openViewJobWithData(page) {
    await page.evaluate((data) => {
      var streams = JSON.parse(JSON.stringify(data));
      streams[0].jobs[0].tasks = [
        { description: "Check deployment logs", done: true },
        { description: "Update test fixtures", done: false },
        { description: "Review pull request", done: false }
      ];
      streams[0].jobs[0].time = "09:00";
      streams[0].jobs[0].sleepUntil = "";
      streams[0].jobs[0].description = "Complete weekly development report with metrics and analysis";
      streams[0].jobs[0].suffix = true;
      var now = new Date();
      var ds = now.getFullYear() + "-" + String(now.getMonth()+1).padStart(2,"0") + "-" + String(now.getDate()).padStart(2,"0");
      localStorage.setItem("planmydays_streams", JSON.stringify(streams));
      localStorage.setItem("planmydays_today_order", JSON.stringify(["job_1", "job_2", "job_3"]));
      localStorage.setItem("planmydays_last_gen", ds);
      localStorage.setItem("planmydays_completed", JSON.stringify([]));
    }, TEST_STREAMS);
    await page.reload();
    await page.waitForSelector(".today-drag-card");
    await page.locator(".job-view-btn").first().click();
    await page.locator("#jobEditPage").waitFor({ state: "visible" });
    await page.waitForTimeout(400);
  }

  test("job view modal - general tab", async ({ page }) => {
    await openViewJobWithData(page);
    await screenshotAllThemes(page, "job-view-general.png");
  });

  test("job view modal - schedule tab", async ({ page }) => {
    await openViewJobWithData(page);
    await page.locator("#jobSchedule-tab").click();
    await page.waitForTimeout(300);
    await screenshotAllThemes(page, "job-view-schedule.png");
  });

  test("job view modal - tasks tab", async ({ page }) => {
    await openViewJobWithData(page);
    await page.locator("#jobTasks-tab").click();
    await page.waitForTimeout(300);
    await screenshotAllThemes(page, "job-view-tasks.png");
  });

  test("job edit modal", async ({ page }) => {
    await page.evaluate((data) => {
      localStorage.setItem("planmydays_streams", JSON.stringify(data));
    }, TEST_STREAMS);
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Streams" }).click();
    await page.waitForSelector("#streamEditorList .accordion-item");
    await page.locator("#streamEditorList .stream-header-main").first().click();
    await page.locator("#streamEditorList .accordion-collapse.show").waitFor({ state: "visible", timeout: 5000 });
    await page.locator("#streamEditorList .accordion-body .job-drag-card").first().getByRole("button", { name: "Edit" }).click();
    await page.locator("#jobEditPage").waitFor({ state: "visible" });
    await page.waitForTimeout(400);
    await screenshotAllThemes(page, "job-edit.png");
  });

  async function openScheduleModalFromJobEdit(page) {
    await page.evaluate((data) => {
      localStorage.setItem("planmydays_streams", JSON.stringify(data));
    }, TEST_STREAMS);
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Streams" }).click();
    await page.waitForSelector("#streamEditorList .accordion-item");
    await page.locator("#streamEditorList .stream-header-main").first().click();
    await page.locator("#streamEditorList .accordion-collapse.show").waitFor({ state: "visible", timeout: 5000 });
    await page.locator("#streamEditorList .accordion-body .job-drag-card").first().getByRole("button", { name: "Edit" }).click();
    await page.locator("#jobEditPage").waitFor({ state: "visible" });
    await page.locator("#jobSchedule-tab").click();
    await page.locator("#btnScheduleChange").click();
    await page.locator("#smdConfirmModal").waitFor({ state: "visible" });
    await page.waitForTimeout(300);
  }

  test("schedule modal - every day", async ({ page }) => {
    await openScheduleModalFromJobEdit(page);
    await page.locator("#schedDaily").check();
    await page.waitForTimeout(300);
    await screenshotAllThemes(page, "schedule-every-day.png");
  });

  test("schedule modal - every n days", async ({ page }) => {
    await openScheduleModalFromJobEdit(page);
    await page.locator("#schedNDays").check();
    await page.waitForTimeout(300);
    await screenshotAllThemes(page, "schedule-every-n-days.png");
  });

  test("schedule modal - weekdays", async ({ page }) => {
    await openScheduleModalFromJobEdit(page);
    await page.locator("#schedWeekdays").check();
    await expect(page.locator("#schedWeekdays")).toBeChecked();
    await screenshotAllThemes(page, "schedule-weekdays.png");
  });

  test("schedule modal - weekends", async ({ page }) => {
    await openScheduleModalFromJobEdit(page);
    await page.locator("#schedWeekends").check();
    await page.waitForTimeout(300);
    await screenshotAllThemes(page, "schedule-weekends.png");
  });

  test("schedule modal - specific days", async ({ page }) => {
    await openScheduleModalFromJobEdit(page);
    await page.locator("#schedDays").check();
    await page.waitForTimeout(300);
    await screenshotAllThemes(page, "schedule-specific-days.png");
  });

  test("schedule modal - day of month", async ({ page }) => {
    await openScheduleModalFromJobEdit(page);
    await page.locator("#schedMonthly").check();
    await page.waitForTimeout(300);
    await screenshotAllThemes(page, "schedule-day-of-month.png");
  });

  test("images editor", async ({ page }) => {
    await page.reload();
    await page.evaluate(() => {
      if (typeof uploadStandardImages === "function") uploadStandardImages();
    });
    await page.locator("#smdConfirmModal").getByRole("button", { name: "Merge" }).click();
    await expect(page.locator("#smdConfirmModal")).toContainText("images uploaded", { timeout: 45000 });
    await page.getByRole("button", { name: "OK" }).click();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Images" }).click();
    await page.locator("#imagesList").waitFor({ state: "visible", timeout: 10000 });
    await page.waitForTimeout(400);
    await screenshotAllThemes(page, "images-edit.png");
  });

  test("sample images upload confirmation", async ({ page }) => {
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Settings" }).click();
    await page.locator("#danger-tab").click();
    await page.locator("#showDanger").check();
    await page.locator("#uploadStandardImagesRow").waitFor({ state: "visible" });
    await page.locator("#btnUploadImages").click();
    await page.locator("#smdConfirmModal").waitFor({ state: "visible", timeout: 15000 });
    await page.waitForTimeout(400);
    await screenshotAllThemes(page, "images-upload-confirm.png");
  });

  async function openJobEditWithTasks(page) {
    await page.evaluate(({ data, sleep }) => {
      var streams = JSON.parse(JSON.stringify(data));
      streams[0].jobs[0].tasks = [
        { description: "Check deployment logs", done: true },
        { description: "Update test fixtures", done: false },
        { description: "Review pull request", done: false }
      ];
      streams[0].jobs[0].time = "09:00";
      streams[0].jobs[0].sleepUntil = sleep;
      streams[0].jobs[0].description = "Complete weekly development report with metrics and analysis";
      localStorage.setItem("planmydays_streams", JSON.stringify(streams));
    }, { data: TEST_STREAMS, sleep: futureDateStr(30) });
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Streams" }).click();
    await page.waitForSelector("#streamEditorList .accordion-item");
    await page.locator("#streamEditorList .stream-header-main").first().click();
    await page.locator("#streamEditorList .accordion-collapse.show").waitFor({ state: "visible", timeout: 5000 });
    await page.locator("#streamEditorList .job-drag-card").filter({ hasText: "Report" }).getByRole("button", { name: "Edit" }).click();
    await page.locator("#jobEditPage").waitFor({ state: "visible" });
    await page.waitForTimeout(400);
  }

  test("job edit modal - general tab", async ({ page }) => {
    await openJobEditWithTasks(page);
    await screenshotAllThemes(page, "job-edit-general.png");
  });

  test("job edit modal - schedule tab", async ({ page }) => {
    await openJobEditWithTasks(page);
    await page.locator("#jobSchedule-tab").click();
    await page.waitForTimeout(300);
    await screenshotAllThemes(page, "job-edit-schedule.png");
  });

  test("job edit modal - tasks tab", async ({ page }) => {
    await openJobEditWithTasks(page);
    await page.locator("#jobTasks-tab").click();
    await page.locator("#jobTasksList .task-drag-card").first().waitFor({ state: "visible" });
    await screenshotAllThemes(page, "job-edit-tasks.png");
    await page.evaluate(() => changeTouchSize("large"));
    await page.waitForFunction(() => window.SmdDragHandle && SmdDragHandle.defaultSize === "large");
    await screenshotAllThemes(page, "job-edit-tasks-large.png");
  });

  test("settings - minio", async ({ page }) => {
    await page.evaluate(() => {
      localStorage.setItem("planmydays_minio_enabled", "true");
      localStorage.setItem("planmydays_minio_server", "http://minio.local:9000");
      localStorage.setItem("planmydays_minio_username", "minioadmin");
      localStorage.setItem("planmydays_minio_password", "••••••••");
      localStorage.setItem("planmydays_minio_bucket", "pmd");
    });
    await page.reload();
    await page.locator("#btnMainMenu").click();
    await page.locator("a.dropdown-item").filter({ hasText: "Settings" }).click();
    await page.waitForSelector("#settingsPage:not(.d-none)");
    await page.locator("#filesync-tab").click();
    await page.locator("#fileSyncTabs > .smd-tab-list .smd-tab-btn").filter({ hasText: "Minio" }).click();
    await page.waitForTimeout(300);
    await screenshotAllThemes(page, "settings-minio.png");
  });

  test("minio import", async ({ page }) => {
    await page.route(function(url) { return url.hostname === "minio.local" && url.port === "9000"; }, async function(route) {
      var body = ['<?xml version="1.0" encoding="UTF-8"?>',
        '<ListBucketResult xmlns="http://s3.amazonaws.com/doc/2006-03-01/">',
        '<Name>pmd</Name><KeyCount>3</KeyCount><MaxKeys>1000</MaxKeys><IsTruncated>false</IsTruncated>',
        '<Contents><Key>planmydays-20260801.json</Key><LastModified>2026-08-01T10:00:00.000Z</LastModified><ETag>"abc"</ETag><Size>1024</Size><StorageClass>STANDARD</StorageClass></Contents>',
        '<Contents><Key>planmydays-20260731.json</Key><LastModified>2026-07-31T18:00:00.000Z</LastModified><ETag>"def"</ETag><Size>2048</Size><StorageClass>STANDARD</StorageClass></Contents>',
        '<Contents><Key>planmydays-20260720.json</Key><LastModified>2026-07-20T08:00:00.000Z</LastModified><ETag>"ghi"</ETag><Size>1536</Size><StorageClass>STANDARD</StorageClass></Contents>',
        '</ListBucketResult>'].join("");
      await route.fulfill({ status: 200, body: body });
    });
    await page.evaluate(() => {
      localStorage.setItem("planmydays_minio_enabled", "true");
      localStorage.setItem("planmydays_minio_server", "http://minio.local:9000");
      localStorage.setItem("planmydays_minio_username", "minioadmin");
      localStorage.setItem("planmydays_minio_password", "••••••••");
      localStorage.setItem("planmydays_minio_bucket", "pmd");
    });
    await page.reload();
    await page.evaluate(() => importFromMinio());
    await page.waitForSelector("#minioImportPage");
    await page.waitForSelector("#minioImportBody .list-group-item");
    await page.waitForTimeout(400);
    await screenshotAllThemes(page, "minio-import.png");
  });

  test("settings - onedrive", async ({ page }) => {
    await seedOneDriveSettings(page, { prefix: "planmydays_", directory: "MyApps/PlanMyDay" });
    await page.evaluate(() => openSettings());
    await page.waitForSelector("#settingsPage:not(.d-none)");
    await page.locator("#filesync-tab").click();
    await page.locator("#fileSyncTabs > .smd-tab-list .smd-tab-btn").filter({ hasText: "OneDrive" }).click();
    await page.waitForTimeout(400);
    await screenshotAllThemes(page, "settings-onedrive.png");
  });

  test("main menu dropdown - filesync", async ({ page }) => {
    await seedOneDriveSettings(page, { prefix: "planmydays_", directory: "MyApps/PlanMyDay" });
    await page.evaluate(() => updateFileSyncMenu());
    await page.locator("#btnMainMenu").click();
    await page.locator(".dropdown-menu.show").first().waitFor({ state: "visible" });
    await page.waitForTimeout(250);
    await screenshotAllThemes(page, "main-menu-filesync.png");
  });

  test("open from onedrive", async ({ page }) => {
    await seedOneDriveSettings(page, { prefix: "planmydays_", directory: "MyApps/PlanMyDay" });
    await stubOneDriveBrowser(page, {
      directory: "MyApps/PlanMyDay",
      latestName: "planmydays-202610250930.json"
    });
    await page.evaluate(() => openOneDrivePage());
    await page.waitForSelector("#oneDriveBody .od-latest-current");
    await page.waitForTimeout(400);
    await screenshotAllThemes(page, "onedrive-open.png");
  });
});

// Solar regressions are mirrored here per the repository screenshot workflow.
test.describe('Solar dashboard appearance screenshots', () => {
  test.use({ serviceWorkers: 'block' });
  test('Solar dashboard seven tabs and installed layout - JSON', async ({ page }) => {
    test.setTimeout(120000);
    const { mockFlaskApi } = require('./solar-fixtures');
    const { theme, inspectContrast } = require('./solar-appearance-helpers');
    await page.addInitScript(() => Object.defineProperty(navigator,'windowControlsOverlay',{value:{visible:true,addEventListener(){}}}));
    await mockFlaskApi(page, {chargeToPercentage:73});
    await page.goto('/SolarControlar/', { waitUntil: 'domcontentloaded' });
    await expect(page.locator('#solarCompatibilityReminder')).toHaveCount(0);
    await expect(page.locator('#batteryPercent')).toHaveText('50%');
    await expect(page.locator('#topTiles .tile-label')).toHaveText(['Latest Date','Latest Time','Battery Charge']);
    await expect(page.locator('#topTiles .flap-card')).toHaveText(['0','8','0','0','0','0']);
    await page.evaluate(() => { Chart.defaults.animation = false; });
    await page.emulateMedia({reducedMotion:'reduce'});
    await page.addStyleTag({content:'*, *::before, *::after { transition: none !important; }'});
    for (const mode of ['light','dark']) {
      await theme(page, process.env.SCREENSHOT_THEME || 'superhero', mode);
      for (const tab of ['Now','Settings','Files','Config','Forecast','Power','kWh']) {
        await page.locator('#mainTabs .smd-tab-btn').filter({hasText:new RegExp('^'+tab+'$')}).click();
        if(tab==='Now') {
          await expect(page.locator('#topTiles')).toBeVisible();
          await expect(page.locator('solar-diagram [data-node]')).toHaveCount(5);
          await expect(page.locator('solar-diagram [data-node=inverter] .solar-diagram__status')).toHaveText('ok');
          await expect(page.locator('solar-diagram [data-node=inverter] .solar-diagram__value')).toHaveText('300 W');
          await expect(page.locator('solar-diagram [data-node=battery] .solar-diagram__label')).toHaveText('Battery');
          await expect(page.locator('solar-diagram [data-node=battery] svg rect')).toHaveCount(1);
          await expect(page.locator('solar-diagram [data-flow][data-direction=incoming]')).toHaveCount(3);
          await expect(page.locator('solar-diagram [data-flow=home]')).toHaveAttribute('data-direction','outgoing');
          const layout=await page.evaluate(()=>({
            landscape:matchMedia('(orientation: landscape)').matches,
            rows:new Set([...document.querySelectorAll('#topTiles .tile')].map(el=>Math.round(el.getBoundingClientRect().top))).size,
            tiles:document.querySelector('#topTiles').getBoundingClientRect().right,
            diagram:document.querySelector('solar-diagram').getBoundingClientRect().left,
            tilesCenter:(r=>r.y+r.height/2)(document.querySelector('#topTiles').getBoundingClientRect()),
            diagramCenter:(r=>r.y+r.height/2)(document.querySelector('solar-diagram').getBoundingClientRect())
          }));
          expect(layout.rows).toBe(layout.landscape?3:1);
          if(layout.landscape) {
            expect(layout.tiles).toBeLessThanOrEqual(layout.diagram);
            expect(Math.abs(layout.tilesCenter-layout.diagramCenter)).toBeLessThan(1);
          }
        }
        else await expect(page.locator('#topTiles')).toBeHidden();
        if(tab==='Settings') {
          await expect(page.locator('#solarSettingsForm tbody tr')).toHaveCount(3);
          await expect(page.locator('#slider-tolerance_percent')).toHaveValue('0.5');
        }
        if(tab==='Config') {
          await expect(page.locator('#configSlider')).toHaveValue('73');
          await expect(page.locator('#configOutput')).toHaveText('73%');
        }
        if(tab==='Power'||tab==='kWh') await expect.poll(()=>page.evaluate(tab=>{
          const chart=tab==='Power'?window._powerChart:window._energyChart;
          if(!chart)return false;
          const c=chart.canvas,r=c.getBoundingClientRect();
          return Math.abs(c.width-r.width*devicePixelRatio)<2 && Math.abs(c.height-r.height*devicePixelRatio)<2;
        },tab)).toBeTruthy();
        expect(await page.evaluate(inspectContrast)).toEqual([]);
        await page.screenshot({ path: test.info().outputPath('solar-'+mode+'-'+tab+'.png'), fullPage:true });
        if(tab==='kWh') {
          await expect(page.locator('.energy-series[value="usage"]')).toHaveText('Home');
          expect(await page.evaluate(()=>_energyChart.data.datasets[4].label)).toBe('Home');
          const {pickOption}=require('./theme-controls');
          for(const period of ['month','year']) {
            await pickOption(page,'#energy-period',period);
            await expect.poll(()=>page.evaluate(()=>window._energyChart?.scales.x.options.title.text)).toBe(period==='month'?'Sep 2026':'2026');
            const range=await page.evaluate(()=>({max:_energyChart.scales.y.max,
              peak:Math.max(..._energyChart.data.datasets.map(ds=>ds.data.filter(Number.isFinite).at(-1)).filter(Number.isFinite))}));
            expect(range.max).toBeGreaterThanOrEqual(range.peak);
            await page.screenshot({path:test.info().outputPath('solar-'+mode+'-KWh-'+period+'.png'),fullPage:true});
          }
          await page.locator('.energy-series[value="usage"]').uncheck();
          const hiddenRange=await page.evaluate(()=>({max:_energyChart.scales.y.max,
            peak:Math.max(..._energyChart.data.datasets.map(ds=>ds.data.filter(Number.isFinite).at(-1)).filter(Number.isFinite))}));
          expect(hiddenRange.max).toBeGreaterThanOrEqual(hiddenRange.peak);
          await page.screenshot({path:test.info().outputPath('solar-'+mode+'-KWh-hidden-largest.png'),fullPage:true});
          await page.locator('.energy-series[value="usage"]').check();
          await pickOption(page,'#energy-period','day');
          await expect.poll(()=>page.evaluate(()=>window._energyChart?.scales.x.options.title.text)).toBe('15 Sep 2026');
        }
      }
      await page.setViewportSize({width:390,height:900});
      await page.locator('#mainTabs .smd-tab-btn').filter({hasText:'Now'}).click();
      expect(await page.locator('#topTiles .tile').evaluateAll(nodes=>new Set(nodes.map(el=>Math.round(el.getBoundingClientRect().top))).size)).toBe(1);
      await page.screenshot({ path:test.info().outputPath('solar-'+mode+'-mobile.png'),fullPage:true });
      await page.setViewportSize({width:844,height:390});
      expect(await page.locator('#topTiles .tile').evaluateAll(nodes=>new Set(nodes.map(el=>Math.round(el.getBoundingClientRect().top))).size)).toBe(3);
      await page.screenshot({path:test.info().outputPath('solar-'+mode+'-mobile-landscape.png'),fullPage:true});
      await page.setViewportSize({width:1280,height:900});
      await page.evaluate(()=>openSettings());
      await page.locator('#settingsTabs').getByRole('tab',{name:'Display',exact:true}).click();
      await expect(page.locator('#screenResolution')).toHaveText('1280 × 900 (1x)');
      await page.screenshot({path:test.info().outputPath('solar-'+mode+'-display-settings.png'),fullPage:true});
      await page.evaluate(()=>closeSettings());
      await expect(page.locator('#settingsPage')).toBeHidden();
    }
  });
});

test.describe('SlideShow screenshots', () => {
  test.use({viewport:{width:390,height:844},hasTouch:true,isMobile:true,deviceScaleFactor:1});
  test('SlideShow viewer, folder picker and settings', async ({page}) => {
    test.setTimeout(180000);
    const {setup,choose} = require('./slideshow-fixtures');
    const capture = createScreenshotAllThemes('slideshow');
    const errors = [];
    page.on('pageerror',error=>errors.push(error.message));
    page.on('console',message=>{if(message.type()==='error') errors.push(message.text());});
    page.on('requestfailed',request=>errors.push(request.url()));
    await page.addInitScript(() => {delete Object.getPrototypeOf(navigator).serviceWorker;});
    await setup(page); await choose(page);
    await expect(page.locator('#slideImage')).toHaveAttribute('alt','photo2.PNG');
    await capture(page,'viewer.png');
    await page.evaluate(()=>openSettings());
    await page.locator('#playSlides button').click();
    await expect(page.locator('#useSlideFolder button')).toBeEnabled();
    await expect(page.locator('#useSlideFolder button')).toHaveText('Play');
    await capture(page,'folders.png');
    await page.evaluate(() => ssCloseFolders());
    await page.evaluate(() => openSettings());
    await capture(page,'settings-slideshow.png');
    await page.locator('#source-tab').click();
    await expect(page.locator('#oneDriveDirectory')).toHaveValue('Pictures');
    await expect(page.locator('#oneDriveClientId')).toBeVisible();
    await capture(page,'settings-onedrive.png');
    await page.locator('#source-url-tab').click();
    await page.locator('#oneDriveUrl').fill('https://1drv.ms/f/shared-photos');
    await page.locator('#oneDriveUrl').blur();
    await expect(page.locator('#oneDriveClientId')).toBeVisible();
    await expect(page.locator('#oneDriveTenant')).toBeVisible();
    await capture(page,'settings-onedrive-url.png');
    await page.evaluate(()=>{
      oneDriveGraphJson=async path=>path.startsWith('/shares/')
        ? {id:'shared-root',name:'Shared photos',folder:{},parentReference:{driveId:'shared-drive'}}
        : {value:[{id:'year-folder',name:'Year',folder:{},parentReference:{driveId:'shared-drive'}}]};
    });
    await page.locator('#slideshow-tab').click();
    await page.locator('#playSlides button').click();
    await expect(page.locator('#slideFolderPath')).toHaveText('Shared photos');
    await expect(page.locator('#useSlideFolder button')).toBeEnabled();
    await capture(page,'folders-onedrive-url.png');
    expect(errors).toEqual([]);
  });
});

test.describe('Quote screenshots',()=>{
  test.use({serviceWorkers:'block'});
  test('Quote fitted lines, change action and Display settings',async({page})=>{
    await page.addInitScript(()=>{delete Object.getPrototypeOf(navigator).serviceWorker;});
    await page.goto('/Quote/',{waitUntil:'domcontentloaded'});
    await expect(page.locator('#quoteDisplay .smd-big-text-line')).toHaveCount(2);
    const {applyThemeAndWait}=require('./theme-controls');
    const data=require('../Quote/quotes.json');
    for(const mode of ['light','dark']){
      await applyThemeAndWait(page,process.env.SCREENSHOT_THEME||'superhero',mode);
      for(const viewport of [{width:1280,height:800},{width:390,height:844}]){
        await page.setViewportSize(viewport);
        await page.evaluate(()=>document.getElementById('quoteDisplay').fit());
        await expect(page.locator('#quoteDisplay .smd-big-text-line').first()).toHaveText(data[mode==='light'?0:1].q.trim());
        await page.screenshot({path:test.info().outputPath('quote-'+mode+'-'+viewport.width+'.png')});
      }
      if(mode==='light'){
        await page.locator('#btnMainMenu').click();await page.getByRole('link',{name:'Change quote',exact:true}).click();
        await expect(page.locator('#quoteDisplay .smd-big-text-line').first()).toHaveText(data[1].q.trim());
      }
    }
    const goodreadsIndex=data.findIndex(item=>item.sources.includes('goodreads'));
    await page.evaluate(index=>{quoteState.counter=index;renderQuote();},goodreadsIndex);
    await expect(page.locator('#quoteCredit')).toHaveText('Quote from Goodreads');
    await page.evaluate(()=>document.fonts.ready);
    await page.evaluate(()=>document.getElementById('quoteDisplay').fit());
    await page.screenshot({path:test.info().outputPath('quote-goodreads-phone.png')});
    await page.evaluate(()=>openSettings());
    await expect(page.locator('#screenResolution')).toHaveText('390 × 844 (1x)');
    await expect(page.locator('#quoteFont')).toHaveAttribute('value','atkinson');
    await page.screenshot({path:test.info().outputPath('quote-display-settings.png')});
  });
});

test.describe('Shared quote card screenshots',()=>{
  test.use({serviceWorkers:'block'});
  test('PlanMyDay and CountMyDays shared daily quote cards',async({page})=>{
    await page.addInitScript(()=>{delete Object.getPrototypeOf(navigator).serviceWorker;});
    const {applyThemeAndWait}=require('./theme-controls');
    for(const app of ['PlanMyDay','CountMyDays']){
      await page.goto('/'+app+'/');await page.evaluate(()=>smdChangeShowQuote(true));
      await expect(page.locator('smd-quote .smd-quote-credit')).toContainText('Quote from ');
      for(const mode of ['light','dark']){
        await applyThemeAndWait(page,process.env.SCREENSHOT_THEME||'superhero',mode);
        for(const width of [1280,390]){
          await page.setViewportSize({width,height:900});
          await expect(page.locator('smd-quote')).toBeVisible();
          await page.screenshot({path:test.info().outputPath(app+'-quote-'+mode+'-'+width+'.png'),fullPage:true});
        }
      }
    }
  });
});

test('Solar Flask and MyApps menu and General screenshots', async ({page}) => {
  test.setTimeout(90000);
  const {startSolarWebServer} = require('./solar-web-fixture');
  const {mockFlaskApi} = require('./solar-fixtures');
  const {theme} = require('./solar-appearance-helpers');
  const server = await startSolarWebServer();
  try {
    await mockFlaskApi(page);
    for (const hosted of [false,true]) {
      if (hosted) await page.unrouteAll({behavior:'wait'});
      await page.goto(hosted ? server.url + '/solar/' : '/SolarControlar/', {waitUntil:'domcontentloaded'});
      await expect(page.locator('#batteryPercent')).toHaveText('50%');
      for (const mode of ['light','dark']) {
        await theme(page, 'superhero', mode);
        for (const width of [1280,390]) {
          await page.setViewportSize({width,height:900});
          await page.locator('#btnMainMenu').click();
          await expect(page.locator('#mainNav > .dropdown > .dropdown-menu')).toBeVisible();
          await expect(page.locator('.launch-submenu-toggle')).toHaveCount(hosted ? 0 : 1);
          await page.screenshot({path:test.info().outputPath(`solar-${hosted?'flask':'myapps'}-${mode}-${width}-menu.png`)});
          await page.locator('#mainNav > .dropdown > .dropdown-menu > li > a').filter({hasText:/^Settings$/}).click();
          await expect(page.locator('#autoRefresh')).toBeVisible();
          await expect(page.locator('#flaskUrlInput')).toHaveCount(hosted ? 0 : 1);
          await page.screenshot({path:test.info().outputPath(`solar-${hosted?'flask':'myapps'}-${mode}-${width}-general.png`)});
          await page.evaluate(() => closeSettings());
          await expect(page.locator('#settingsPage')).toBeHidden();
        }
      }
    }
  } finally { await server.stop(); }
});

test.describe('ListOfLists touch editor screenshots', () => {
  test.use({ hasTouch: true, isMobile: true, viewport: { width: 620, height: 850 } });
  for (const mode of ['light', 'dark']) {
    test(`touch Add List Item keeps normal colours - ${mode}`, async ({ page }, testInfo) => {
      const { applyThemeAndWait } = require('./theme-controls');
      const {routeEditorSources} = require('./editor-test-helpers');
      await routeEditorSources(page);
      await page.goto('/ListOfLists/');
      await applyThemeAndWait(page, process.env.SCREENSHOT_THEME || 'superhero', mode);
      await page.addStyleTag({ content: '* { transition: none !important; animation: none !important; }' });
      await page.evaluate(() => {
        localStorage.setItem('lol_categories', JSON.stringify([{ title: 'Chores', lists: [] }]));
        listsCategoryIndex = 0;
        addNewList();
      });
      await page.locator('#listTitleInput').fill('Shopping');
      await page.locator('#listAddItemBottomBtn').tap();
      await expect(page.locator('input.item-desc-input')).toBeFocused();
      const colours = await page.locator('#listAddItemBtn > button, #listAddItemBottomBtn > button').evaluateAll(buttons =>
        buttons.map(button => {
          const style = getComputedStyle(button);
          return [style.color, style.backgroundColor, style.borderColor, style.boxShadow, style.transform];
        }));
      expect(colours[1]).toEqual(colours[0]);
      await page.screenshot({ path: testInfo.outputPath(`lol-touch-add-item-${mode}.png`) });
    });
  }
});

test('Clock face timing and permanent digit screenshots', async ({page}, testInfo) => {
  const {gotoClock,pauseClockOnEvenSecond} = require('./clock-test');
  const {applyThemeAndWait} = require('./theme-controls');
  const now = new Date(); now.setSeconds(Math.floor(now.getSeconds()/2)*2, 0);
  await gotoClock(page, now);
  for (const mode of ['light','dark']) {
    await page.clock.resume();
    await applyThemeAndWait(page, process.env.SCREENSHOT_THEME || 'superhero', mode);
    await pauseClockOnEvenSecond(page);
    for (const face of ['flip','seven','arial','courier','mondaine','nixie']) {
      await page.evaluate(face => { changeClockFont(face); changeClockColonMode('flashing'); }, face);
      await page.evaluate(() => document.fonts.ready);
      await page.clock.runFor(200);
      if (face === 'mondaine') {
        await expect(page.locator('.mondaine-face')).toBeVisible();
      } else {
        await expect(page.locator('#clockDisplay .flip-digit')).toHaveCount(6);
        const colon = page.locator('#clockDisplay .seven-colon, #clockDisplay .flip-separator, #clockDisplay .nixie-colon-lights').first();
        const opacity = await page.evaluate(() => String(1-Math.floor(Date.now()/1000)%2));
        await expect(colon).toHaveCSS('opacity',opacity);
      }
      if (face === 'flip') {
        await expect(page.locator('#clockDisplay .split-flap-surface > .split-flap-half:not(.split-flap-falling)')).toHaveCount(12);
      }
      await page.screenshot({path:testInfo.outputPath(`clock-${face}-${mode}.png`)});
    }
  }
});

test('Shared navbar spacing endpoints screenshots', async ({page}, testInfo) => {
  const {settledSpacing} = require('./navbar-layout');
  const {applyThemeAndWait} = require('./theme-controls');
  await page.goto('/CountMyDays/', {waitUntil:'domcontentloaded'});
  await applyThemeAndWait(page, process.env.SCREENSHOT_THEME || 'simplex', 'dark');
  await page.evaluate(() => changeAutoHideMenu(false));
  const normal = await settledSpacing(page);
  expect(normal.paddingTop).toBe(0);
  expect(normal.marginBottom).toBeGreaterThan(0);
  await page.screenshot({path:testInfo.outputPath('navbar-normal.png')});
  await page.evaluate(() => document.body.classList.add('auto-hide-menu'));
  const visible = await settledSpacing(page);
  expect(visible.navPosition).toBe('fixed');
  expect(visible.paddingTop).toBeGreaterThan(normal.marginBottom);
  await page.screenshot({path:testInfo.outputPath('navbar-auto-hide-visible.png')});
  await page.evaluate(() => document.getElementById('mainNav').classList.add('nav-hidden'));
  const hidden = await settledSpacing(page);
  expect(hidden.navBottom).toBeLessThanOrEqual(1);
  expect(hidden.paddingTop).toBeLessThan(visible.paddingTop);
  expect(hidden.paddingTop).toBeLessThanOrEqual(normal.marginBottom);
  await page.screenshot({path:testInfo.outputPath('navbar-auto-hide-hidden.png')});
});

test.describe('PlanMyDay touch task editor screenshots', () => {
  test.use({hasTouch:true,isMobile:true,viewport:{width:620,height:850}});
  for (const mode of ['light','dark']) {
    test(`touch Add Task keeps native colours - ${mode}`, async ({page},testInfo) => {
      const {routeEditorSources,buttonPaint} = require('./editor-test-helpers');
      const {applyThemeAndWait} = require('./theme-controls');
      await routeEditorSources(page);
      await page.goto('/PlanMyDay/',{waitUntil:'domcontentloaded'});
      await applyThemeAndWait(page,process.env.SCREENSHOT_THEME || 'superhero',mode);
      await page.addStyleTag({content:'*{transition:none!important;animation:none!important}'});
      await page.locator('#btnAddCard').tap();
      await page.locator('#jobTitleInput').fill('Shopping');
      await page.locator('#jobTasks-tab').click();
      const idle = await buttonPaint(page.locator('#jobAddTaskBottomBtn'));
      await page.locator('#jobAddTaskBottomBtn').tap();
      await expect(page.locator('input.task-desc-input')).toBeFocused();
      expect(await buttonPaint(page.locator('#jobAddTaskBottomBtn'))).toEqual(idle);
      expect(await buttonPaint(page.locator('#jobAddTaskBtn'))).toEqual(idle);
      await page.screenshot({path:testInfo.outputPath(`pmd-touch-add-task-${mode}.png`)});
    });
  }
});

test('Startup update prompt remains visible until a user action screenshots', async ({page}, testInfo) => {
  const {stubPendingUpdate} = require('./sw-update-fixture');
  const {applyThemeAndWait} = require('./theme-controls');
  await stubPendingUpdate(page);
  await page.goto('/PlanMyDay/', {waitUntil: 'domcontentloaded'});
  const modal = page.locator('#smdConfirmModal');
  await expect(modal).toBeVisible();
  await expect.poll(() => page.evaluate(() => window.__swTest.checked)).toBe(true);
  for (const mode of ['light', 'dark']) {
    await applyThemeAndWait(page, process.env.SCREENSHOT_THEME || 'superhero', mode);
    await expect(modal).toContainText('Update available');
    expect(await page.evaluate(() => sessionStorage.getItem('swTestBoots'))).toBe('1');
    expect(await page.evaluate(() => window.__swTest.messages)).not.toContain('SKIP_WAITING');
    await page.screenshot({path: testInfo.outputPath('startup-update-' + mode + '.png')});
  }
  await modal.getByRole('button', {name:'Later', exact:true}).click();
  await expect(modal).toBeHidden();
  await expect(page.locator('#mainNav')).toBeVisible();
  await page.screenshot({path: testInfo.outputPath('startup-update-later.png')});
});

test.describe('Interrupted update recovery screenshots', {tag:'@cache'}, () => {
  test.use({offlineCache:true});
  test('cached app remains usable offline after failed update cleanup', async ({page, context}, testInfo) => {
    const {createInterruptedRelease, interruptUpdate} = require('./sw-install-fixture');
    const {applyThemeAndWait} = require('./theme-controls');
    const release = await createInterruptedRelease();
    try {
      await interruptUpdate(page, release, expect);
      expect(await page.evaluate(() => caches.keys())).not.toContain('myapps-' + release.nextBuild);
      await context.setOffline(true);
      await page.reload({waitUntil:'domcontentloaded'});
      for (const mode of ['light', 'dark']) {
        await applyThemeAndWait(page, process.env.SCREENSHOT_THEME || 'superhero', mode);
        await expect(page.getByRole('button', {name:'+ Add Job', exact:true})).toBeVisible();
        await expect(page.locator('#smdConfirmModal')).toBeHidden();
        expect(await page.evaluate(() => String(BUILD_NUMBER))).toBe(release.currentBuild);
        await page.screenshot({path:testInfo.outputPath('interrupted-update-offline-' + mode + '.png')});
      }
    } finally {await release.close();}
  });
});


test('Solar aligned tile labels and full battery screenshots', async ({page}) => {
  const {mockFlaskApi}=require('./solar-fixtures');
  const {theme}=require('./solar-appearance-helpers');
  await page.addInitScript(()=>{delete Object.getPrototypeOf(navigator).serviceWorker;});
  await mockFlaskApi(page);
  await page.goto('/SolarControlar/',{waitUntil:'domcontentloaded'});
  await expect(page.locator('#batteryPercent')).toHaveText('50%');
  await page.addStyleTag({content:'*, *::before, *::after { transition: none !important; }'});
  await page.locator('solar-battery-tile').evaluate(el=>{el.value=100;});
  for(const mode of ['light','dark']) {
    await theme(page,process.env.SCREENSHOT_THEME || 'superhero',mode);
    for(const [width,height] of [[800,1000],[390,844],[1280,800]]) {
      await page.setViewportSize({width,height});
      const positions=await page.locator('#topTiles .tile').evaluateAll(nodes=>nodes.map(el=>{
        const r=el.getBoundingClientRect(),label=el.querySelector('.tile-label').getBoundingClientRect();
        return {height:r.height,offset:label.top-r.top};
      }));
      expect(Math.max(...positions.map(p=>p.height))-Math.min(...positions.map(p=>p.height))).toBeLessThan(1);
      expect(Math.max(...positions.map(p=>p.offset))-Math.min(...positions.map(p=>p.offset))).toBeLessThan(1);
      const ratio=await page.locator('solar-battery-tile').evaluate(el=>{
        const icon=el.querySelector('.battery-icon'),s=getComputedStyle(icon);
        return el.querySelector('.battery-fill').getBoundingClientRect().width/(icon.getBoundingClientRect().width-parseFloat(s.borderLeftWidth)-parseFloat(s.borderRightWidth));
      });
      expect(ratio).toBeCloseTo(0.84,2);
      await page.screenshot({path:test.info().outputPath(`solar-aligned-${mode}-${width}.png`),fullPage:true});
    }
  }
});

test.describe('Solar forecast failure screenshots', () => {
  test.use({serviceWorkers:'block'});
  test('forecast validation details and retry button', async ({page}) => {
    const {mockFlaskApi} = require('./solar-fixtures');
    const {theme} = require('./solar-appearance-helpers');
    await mockFlaskApi(page);
    await page.route('**/solar/api/run_forecast', route => route.fulfill({status:500,
      contentType:'text/plain', body:'Invalid JSON in solar_actuals.json: Expecting value at line 2, column 12'}));
    await page.goto('/SolarControlar/', {waitUntil:'domcontentloaded'});
    await page.locator('#mainTabs .smd-tab-btn').filter({hasText:'Forecast'}).click();
    await page.locator('#btnRunForecast').click();
    await expect(page.locator('#forecastOutput')).toContainText('line 2, column 12');
    await expect(page.locator('#btnRunForecast button')).toBeEnabled();
    await expect(page.locator('#forecastLoading')).toBeHidden();
    for (const mode of ['light','dark']) {
      await theme(page, process.env.SCREENSHOT_THEME || 'superhero', mode);
      await page.screenshot({path:test.info().outputPath('solar-forecast-error-'+mode+'.png'),fullPage:true});
    }
  });
});
