const {test, expect} = require('./functional-test');
const {mockFlaskApi} = require('./solar-fixtures');
const {pickOption} = require('./theme-controls');

for (const [tab, prefix, chart] of [['Power','graph','_powerChart'],['kWh','energy','_energyChart']]) {
  test(tab + ' day zoom changes the rendered window locally and stays within midnight', async ({page}) => {
    await mockFlaskApi(page);
    const requests=[];
    page.on('request', request => {if (/\/api\/(power_data|energy_)/.test(request.url())) requests.push(request.url());});
    await page.goto('/SolarControlar/', {waitUntil:'domcontentloaded'});
    await page.getByRole('tab',{name:tab,exact:true}).click();
    await expect.poll(()=>page.evaluate(key=>!!window[key],chart)).toBe(true);
    await page.evaluate(()=>{Chart.defaults.animation=false;});
    const original=await page.evaluate(key=>window[key].data.datasets.map(ds=>ds.data),chart);
    const count=requests.length;
    const start=page.locator('#'+prefix+'-start');
    await expect(start).toBeDisabled();
    for (const hours of [12,6,3,1]) {
      await pickOption(page,'#'+prefix+'-zoom',String(hours));
      await expect(start).toBeEnabled();
      await start.evaluate(el=>{el.value='375';el.dispatchEvent(new Event('input',{bubbles:true}));});
      await expect.poll(()=>page.evaluate(key=>[window[key].scales.x.min,window[key].scales.x.max],chart)).toEqual([375,375+hours*60]);
      const rendered=await page.evaluate(key=>{
        const c=window[key],x=c.scales.x;
        return {left:x.getPixelForValue(x.min),right:x.getPixelForValue(x.max),area:c.chartArea,
          labels:x.ticks.map(t=>t.label),data:c.data.datasets.map(ds=>ds.data)};
      },chart);
      expect(rendered.left).toBeCloseTo(rendered.area.left,1);
      expect(rendered.right).toBeCloseTo(rendered.area.right,1);
      expect(rendered.labels.filter(Boolean).length).toBeGreaterThan(1);
      expect(rendered.data).toEqual(original);
      await start.focus();
      await start.press('End');
      await expect(start).toHaveValue(String((24-hours)*60));
      await expect.poll(()=>page.evaluate(key=>[window[key].scales.x.min,window[key].scales.x.max],chart)).toEqual([(24-hours)*60,1440]);
    }
    await pickOption(page,'#'+prefix+'-zoom','24');
    await expect(start).toBeDisabled();
    await expect.poll(()=>page.evaluate(key=>[window[key].scales.x.min,window[key].scales.x.max],chart)).toEqual([0,1440]);
    expect(requests).toHaveLength(count);
  });
}

test('day zoom settings remain independent across dates, tabs and energy periods',async({page})=>{
  await mockFlaskApi(page);
  const errors=[];page.on('pageerror',error=>errors.push(error.message));
  await page.goto('/SolarControlar/',{waitUntil:'domcontentloaded'});
  await page.getByRole('tab',{name:'Power',exact:true}).click();
  await expect.poll(()=>page.evaluate(()=>!!window._powerChart)).toBe(true);
  await pickOption(page,'#graph-zoom','1');
  await page.locator('#graph-start').focus();
  await page.locator('#graph-start').press('End');
  await expect(page.locator('#graph-window')).toHaveText('23:00 - 24:00');
  await pickOption(page,'#graph-zoom','12');
  await expect(page.locator('#graph-start')).toHaveValue('720');
  await expect.poll(()=>page.evaluate(()=>[_powerChart.scales.x.min,_powerChart.scales.x.max])).toEqual([720,1440]);
  await page.locator('#graph-start').press('Home');
  await page.locator('#graph-start').press('ArrowRight');
  await expect(page.locator('#graph-window')).toHaveText('00:05 - 12:05');
  const nextDate=await page.locator('#graph-date').evaluate(el=>el.options[1].value);
  await pickOption(page,'#graph-date',nextDate);
  await expect.poll(()=>page.evaluate(()=>_powerChart.data.datasets[0].data.length)).toBe(2);
  await expect.poll(()=>page.evaluate(()=>[_powerChart.scales.x.min,_powerChart.scales.x.max])).toEqual([5,725]);
  await page.getByRole('tab',{name:'kWh',exact:true}).click();
  await expect.poll(()=>page.evaluate(()=>window._energyChart?.scales.x.max)).toBe(1440);
  await expect(page.locator('#energy-zoom')).toHaveAttribute('value','24');
  await pickOption(page,'#energy-zoom','3');
  await page.locator('#energy-start').focus();
  await page.locator('#energy-start').press('End');
  for(const period of ['month','year']) {
    await pickOption(page,'#energy-period',period);
    await expect(page.locator('#energy-zoom-controls')).toBeHidden();
    await expect.poll(()=>page.evaluate(()=>window._energyChart?.scales.x.type)).toBe('category');
  }
  await pickOption(page,'#energy-period','day');
  await expect(page.locator('#energy-zoom-controls')).toBeVisible();
  await expect.poll(()=>page.evaluate(()=>[window._energyChart?.scales.x.min,window._energyChart?.scales.x.max])).toEqual([1260,1440]);
  await page.getByRole('tab',{name:'Power',exact:true}).click();
  await expect(page.locator('#graph-window')).toHaveText('00:05 - 12:05');
  await page.setViewportSize({width:390,height:844});
  await expect.poll(()=>page.evaluate(()=>Math.abs(_powerChart.width-_powerChart.canvas.getBoundingClientRect().width)<2)).toBe(true);
  const slider=page.locator('#graph-start');
  const box=await slider.boundingBox();
  await page.mouse.move(box.x+box.width*0.2,box.y+box.height/2);
  await page.mouse.down();
  await page.mouse.move(box.x+box.width*0.8,box.y+box.height/2,{steps:5});
  await page.mouse.up();
  const start=await slider.inputValue();
  expect(Number(start)).toBeGreaterThan(360);
  await expect.poll(()=>page.evaluate(()=>_powerChart.scales.x.min)).toBe(Number(start));
  expect(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBe(true);
  expect(errors).toEqual([]);
});
