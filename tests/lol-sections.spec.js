const {test, expect} = require('./functional-test');

const {openSections} = require('./lol-sections-helpers');

async function drag(page, source, target, fraction = .5) {
  const s = await source.boundingBox(), t = await target.boundingBox();
  await page.mouse.move(s.x+s.width/2,s.y+s.height/2);
  await page.mouse.down();
  await page.mouse.move(t.x+t.width/2,t.y+t.height*fraction,{steps:20});
  await page.waitForTimeout(200);
  await page.mouse.up();
}

test('sections add at both ends, edit, collapse, and derive completion in view mode', async ({page}) => {
  await openSections(page);
  await page.locator('#listAddSectionBtn').click();
  await page.locator('.section-title-input').first().fill('Top');
  await page.locator('#listAddSectionBottomBtn').click();
  await page.locator('.section-title-input').last().fill('Bottom');
  expect(await page.evaluate(() => [listsBuffer.items[0].title,listsBuffer.items.at(-1).title])).toEqual(['Top','Bottom']);
  await page.locator('#listEditOkBtn').click();
  await page.evaluate(() => viewListReadOnly(0,0));
  const first = page.locator('.lol-section[data-section-id="a"]');
  await expect(first.locator('.section-done-cb')).not.toBeChecked();
  await expect(first.locator('.section-done-cb input')).toBeDisabled();
  await first.locator('.item-done-cb').last().check();
  await expect(first.locator('.section-done-cb')).toBeChecked();
  await first.locator('.item-done-cb').first().uncheck();
  await expect(first.locator('.section-done-cb')).not.toBeChecked();
  await first.locator('.section-toggle').click();
  await expect(first.locator('.lol-section-items')).toBeHidden();
  await page.locator('#listEditOkBtn').click();
  await page.evaluate(() => viewListReadOnly(0,0));
  await expect(page.locator('[data-section-id="a"] .lol-section-items')).toBeHidden();
});

test('section deletion can cancel, orphan, or delete its children', async ({page}) => {
  await openSections(page);
  await page.locator('[data-section-id="a"] .section-delete').click();
  await expect(page.locator('smd-modal .smd-dialog')).toBeVisible();
  await page.getByRole('button',{name:'Cancel',exact:true}).last().click();
  await expect(page.locator('.section-row')).toHaveCount(2);
  await page.locator('[data-section-id="a"] .section-delete').click();
  await page.getByRole('button',{name:'Orphan items',exact:true}).click();
  await expect(page.locator('.section-row')).toHaveCount(1);
  expect(await page.evaluate(() => listsBuffer.items.filter(x=>x.sectionId==='a'))).toEqual([]);
  await expect(page.locator('.item-desc-input')).toHaveCount(4);
  await page.locator('.section-delete').click();
  await page.getByRole('button',{name:'Delete items',exact:true}).click();
  await expect(page.locator('.section-row')).toHaveCount(0);
  await expect(page.locator('.item-desc-input')).toHaveCount(3);
});

test('dragging a section carries children and notes without nesting', async ({page}) => {
  await openSections(page);
  await drag(page,page.locator('[data-section-id="b"] > .section-row .drag-handle'),page.locator('[data-section-id="a"] > .section-row'),.1);
  expect(await page.evaluate(() => listsBuffer.items.map(x=>x.title||x.description))).toEqual(['Loose','Second','Three','First','One','Two']);
  await expect(page.locator('.lol-section .lol-section')).toHaveCount(0);
  await expect(page.locator('[data-section-id="a"] textarea').first()).toHaveValue('One note');
  await page.locator('#listEditOkBtn').click();
  await page.reload({waitUntil:'domcontentloaded'});
  await page.evaluate(() => viewListReadOnly(0,0));
  expect(await page.locator('.section-title-input').evaluateAll(inputs=>inputs.map(input=>input.value))).toEqual(['Second','First']);
  expect(await page.locator('[data-section-id="a"] .item-desc-input').evaluateAll(inputs=>inputs.map(input=>input.value))).toEqual(['One','Two']);
});

test('items enter sections on the header and between children, and can leave again', async ({page}) => {
  await openSections(page);
  await drag(page,page.locator('.lol-item').filter({has:page.locator('[value="Loose"]')}).locator('.drag-handle'),page.locator('[data-section-id="a"] > .section-row'));
  await expect(page.locator('[data-section-id="a"] .item-desc-input')).toHaveCount(3);
  expect(await page.evaluate(() => listsBuffer.items.find(x=>x.description==='Loose').sectionId)).toBe('a');
  await expect(page.locator('[data-section-id="a"] .lol-item').filter({has:page.locator('input[value="Loose"]')}).locator('textarea')).toHaveValue('Loose note');
  await drag(page,page.locator('[data-section-id="b"] .lol-item .drag-handle'),page.locator('[data-section-id="a"] .lol-item').nth(1),.9);
  await expect(page.locator('[data-section-id="a"] .item-desc-input')).toHaveCount(4);
  await drag(page,page.locator('[data-section-id="a"] .lol-item .drag-handle').first(),page.locator('[data-section-id="a"] > .section-row'),.02);
  // Above the header is the root boundary, so an item can be orphaned by drag.
  await expect(page.locator('#listItemsList > .lol-item')).toHaveCount(1);
});

test('empty sections are unchecked, delete immediately, and never acquire item dates', async ({page}) => {
  await openSections(page);
  await page.locator('#listAddSectionBottomBtn').click();
  await expect(page.locator('.section-done-cb').last()).not.toBeChecked();
  await page.locator('#listDatedCb').check();
  expect(await page.evaluate(() => listsBuffer.items.filter(x=>x.type==='section').some(x=>x.date))).toBe(false);
  await page.locator('.section-delete').last().click();
  await expect(page.locator('.section-row')).toHaveCount(2);
  await expect(page.locator('smd-modal .smd-dialog')).toHaveCount(0);
});

test('collapsed sections accept header drops and remain draggable after reopening', async ({page}) => {
  await openSections(page);
  await page.locator('[data-section-id="a"] .section-toggle').click();
  await drag(page,page.locator('#listItemsList > .lol-item .drag-handle'),page.locator('[data-section-id="a"] > .section-row'));
  expect(await page.evaluate(() => listsBuffer.items.find(x=>x.description==='Loose').sectionId)).toBe('a');
  await page.locator('[data-section-id="a"] .section-toggle').click();
  await expect(page.locator('[data-section-id="a"] .item-desc-input')).toHaveCount(3);
  await drag(page,page.locator('[data-section-id="b"] .lol-item .drag-handle'),page.locator('[data-section-id="a"] .lol-item').first(),.1);
  await expect(page.locator('[data-section-id="a"] .item-desc-input')).toHaveCount(4);
});

test('group lines use primary colour without indentation and stop before the next section', async ({page}) => {
  await openSections(page);
  const geometry = await page.locator('[data-section-id="a"]').evaluate(section => {
    const style = getComputedStyle(section,'::before');
    const heading = section.querySelector('.section-row').getBoundingClientRect();
    const item = section.querySelector('.item-row').getBoundingClientRect();
    const probe = document.createElement('span');
    probe.style.color = 'var(--bs-primary)';
    section.appendChild(probe);
    const primary = getComputedStyle(probe).color;
    probe.remove();
    return {width:style.width,left:style.left,bottom:style.bottom,colour:style.backgroundColor,primary,headingLeft:heading.left,itemLeft:item.left};
  });
  expect(geometry.width).toBe('3px');
  expect(geometry.left).toBe('0px');
  expect(geometry.bottom).toBe('4px');
  expect(geometry.itemLeft).toBe(geometry.headingLeft);
  expect(geometry.colour).toBe(geometry.primary);
});

test('section controls fit a narrow screen and cancel discards structural edits', async ({page}) => {
  await openSections(page);
  await page.setViewportSize({width:390,height:844});
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  await page.locator('.section-title-input').first().fill('Changed');
  await page.locator('#listAddSectionBtn').click();
  await page.locator('#listEditCancelBtn').click();
  await page.evaluate(() => viewListReadOnly(0,0));
  expect(await page.locator('.section-title-input').evaluateAll(inputs=>inputs.map(input=>input.value))).toEqual(['First','Second']);
  await expect(page.locator('#listItemsList .drag-handle, .section-delete')).toHaveCount(0);
});

