const {test,expect}=require('./functional-test');
const {mockFlaskApi}=require('./solar-fixtures');
const {pickOption}=require('./theme-controls');

test.use({viewport:{width:390,height:797},deviceScaleFactor:3,isMobile:true,hasTouch:true});
for(const [tab,prefix,key] of [['Power','graph','_powerChart'],['kWh','energy','_energyChart']]) {
  test(tab+' graph controls fit 390x797 at 3x and collapse to the graph and slider',async({page})=>{
    await mockFlaskApi(page);
    const calls=[];page.on('request',req=>{if(req.url().includes('/solar/api/'))calls.push(req.url());});
    await page.goto('/SolarControlar/',{waitUntil:'domcontentloaded'});
    await page.getByRole('tab',{name:tab,exact:true}).click();
    await expect.poll(()=>page.evaluate(key=>!!window[key],key)).toBe(true);
    await page.evaluate(()=>{Chart.defaults.animation=false;});
    const panel=page.locator(tab==='Power'?'#tab-graph':'#tab-kwh');
    const selectors=tab==='Power'?['graph-date','graph-zoom']:['energy-period','energy-value','energy-zoom'];
    const layout=await panel.evaluate((el,ids)=>{
      const rect=el=>{const r=el.getBoundingClientRect();return {top:r.top,bottom:r.bottom,left:r.left,right:r.right};};
      return {fields:ids.map(id=>rect(document.getElementById(id))),
        boxes:[...el.querySelectorAll('smd-checkbox')].map(box=>({...rect(box),font:getComputedStyle(box.querySelector('label')).fontSize,text:box.textContent})),
        labels:[...el.querySelectorAll('label')].filter(el=>!el.querySelector('input')).filter(el=>el.getBoundingClientRect().height>2).map(el=>el.textContent),
        chart:rect(el.querySelector('canvas')),overflow:document.documentElement.scrollWidth>innerWidth,dpr:devicePixelRatio};
    },selectors);
    expect(layout.dpr).toBe(3);
    expect(Math.max(...layout.fields.map(r=>r.top))-Math.min(...layout.fields.map(r=>r.top))).toBeLessThan(2);
    expect(Math.max(...layout.boxes.map(r=>r.top))-Math.min(...layout.boxes.map(r=>r.top))).toBeLessThan(2);
    expect(Math.min(...layout.boxes.map(r=>r.top))).toBeGreaterThanOrEqual(Math.max(...layout.fields.map(r=>r.bottom)));
    expect(layout.boxes.every(r=>r.left>=0 && r.right<=390),JSON.stringify(layout)).toBe(true);
    expect(layout.labels).toEqual([]);
    expect(layout.chart.bottom).toBeLessThanOrEqual(797);
    expect(layout.overflow).toBe(false);
    if(tab==='kWh')await expect(panel.locator('smd-checkbox')).toHaveText(['Import','Export','AC Charge','Solar','Home']);
    await pickOption(page,'#'+prefix+'-zoom','3');
    const count=calls.length;
    const toggle=page.locator('#'+prefix+'-view-toggle button');
    const before=await page.evaluate(key=>window[key].data.datasets,key);
    const shape=await toggle.evaluate(el=>{const r=el.getBoundingClientRect();return {width:r.width,height:r.height,radius:parseFloat(getComputedStyle(el).borderRadius)};});
    expect(shape.width).toBeCloseTo(shape.height,1);
    expect(shape.radius).toBeGreaterThanOrEqual(shape.width/2);
    await expect(page.locator('#'+prefix+'-view-toggle')).toHaveAttribute('icon','fa-solid fa-plus');
    await expect(page.locator('#mainTabs > .smd-tab-list')).toBeVisible();
    await toggle.click();
    await expect(page.locator('#'+prefix+'-controls')).toBeHidden();
    await expect(page.locator('#mainTabs > .smd-tab-list')).toBeHidden();
    for(const line of await page.locator('#mainTabs > .smd-tab-line').all())await expect(line).toBeHidden();
    await expect(page.locator('#'+prefix+'-view-toggle')).toHaveAttribute('icon','fa-solid fa-minus');
    await expect(toggle).toHaveAccessibleName('Zoom out graph');
    await expect(toggle).toHaveAttribute('aria-pressed','true');
    await expect(page.locator('#'+prefix+'-start')).toBeVisible();
    await expect(panel.locator('canvas')).toBeVisible();
    await page.locator('#'+prefix+'-start').evaluate(el=>{el.value='360';el.dispatchEvent(new Event('input',{bubbles:true}));});
    await expect.poll(()=>page.evaluate(key=>[window[key].scales.x.min,window[key].scales.x.max],key)).toEqual([360,540]);
    await expect.poll(()=>page.evaluate(key=>window[key].data.datasets,key)).toEqual(before);
    await toggle.click();
    await expect(page.locator('#'+prefix+'-controls')).toBeVisible();
    await expect(toggle).toHaveAccessibleName('Zoom in graph');
    await expect(page.locator('#mainTabs > .smd-tab-list')).toBeVisible();
    for(const line of await page.locator('#mainTabs > .smd-tab-line').all())await expect(line).toBeVisible();
    await expect(page.locator('#'+prefix+'-zoom')).toHaveAttribute('value','3');
    expect(calls).toHaveLength(count);
    if(tab==='kWh') {
      await pickOption(page,'#energy-period','month');
      await expect(page.locator('#energy-zoom')).toBeHidden();
      await expect(page.locator('#energy-start')).toBeHidden();
      await toggle.click();
      await expect(toggle).toBeVisible();
      await expect(page.locator('#mainTabs > .smd-tab-list')).toBeHidden();
      await toggle.click();
      await expect(page.locator('#mainTabs > .smd-tab-list')).toBeVisible();
      await expect(page.locator('#energy-period')).toBeVisible();
      await pickOption(page,'#energy-period','day');
      await expect(page.locator('#energy-start')).toBeVisible();
    }
  });
}
