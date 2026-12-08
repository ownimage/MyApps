const {test, expect} = require('./functional-test');

const {openSections} = require('./lol-sections-helpers');

test('row action buttons are equal squares two pixels shorter than the description field', async ({page}) => {
  await openSections(page);
  const {applyThemeAndWait} = require('./theme-controls');
  for (const [theme,mode,font] of [['superhero','light','normal'],['brite','dark','xlarge']]) {
    await applyThemeAndWait(page,theme,mode);
    await page.evaluate(font => changeFontSize(font),font);
    await expect.poll(() => page.evaluate(() => {
      const field = document.querySelector('.item-desc-input').getBoundingClientRect();
      const buttons = Array.from(document.querySelectorAll('.section-toggle > button,.item-note-btn > button,.item-delete > button,.section-delete > button'));
      return Math.max(...buttons.flatMap(button => {
        const r = button.getBoundingClientRect();
        return [Math.abs(r.width-r.height),Math.abs(r.height-(field.height-2))];
      }));
    })).toBeLessThan(.2);
  }
});

test('note and delete row actions use shared buttons with working note state', async ({page}) => {
  await openSections(page);
  await expect(page.locator('smd-button.item-note-btn > button')).toHaveCount(4);
  await expect(page.locator('smd-button.item-delete > button')).toHaveCount(4);
  await expect(page.locator('smd-button.section-delete > button')).toHaveCount(2);
  await expect(page.locator('.item-note-btn > button > i.fa-solid.fa-pencil')).toHaveCount(4);
  await expect(page.locator('.item-delete > button > i.fa-solid.fa-trash-can, .section-delete > button > i.fa-solid.fa-trash-can')).toHaveCount(6);
  await expect(page.locator('#listItemsList smd-button svg')).toHaveCount(0);
  const note = page.locator('.item-note-btn > button').first();
  await expect(note).toHaveClass(/btn-outline-info/);
  await page.locator('#itemNoteRow0 textarea').fill('');
  await expect(note).toHaveClass(/\bbtn-info\b/);
  await note.focus();
  await page.keyboard.press('Enter');
  await expect(page.locator('#itemNoteRow0')).toBeHidden();
  await expect(page.locator('#listItemsList button button')).toHaveCount(0);
});

test('add controls use shared buttons and survive refresh and keyboard activation', async ({page}) => {
  await openSections(page);
  const ids = ['listAddItemBtn','listAddItemBottomBtn','listAddSectionBtn','listAddSectionBottomBtn'];
  for (const id of ids) {
    await expect(page.locator('smd-button#'+id+' > button')).toHaveCount(1);
  }
  for (const id of ids) {
    const button = page.locator('#'+id+' > button');
    await button.focus();
    await page.keyboard.press('Enter');
    const section = id.includes('Section');
    const inputs = page.locator(section ? '.section-title-input' : '.item-desc-input');
    await expect(id.endsWith('BottomBtn') ? inputs.last() : inputs.first()).toBeFocused();
  }
  await expect(page.locator('#listEditPage button button')).toHaveCount(0);
});

test('section twisties use matching cached Font Awesome icons and info colour with keyboard state', async ({page}) => {
  await openSections(page);
  const toggle = page.locator('[data-section-id="a"] smd-button.section-toggle');
  await expect(toggle.locator('button')).toHaveClass(/\bbtn-sm\b/);
  await expect(toggle.locator('button')).toHaveAttribute('aria-expanded','true');
  await expect(toggle.locator('i')).toHaveClass(/fa-caret-down/);
  const icon = await toggle.locator('i').evaluate(async el => {
    await document.fonts.load('900 32px "Font Awesome 6 Free"');
    const css = getComputedStyle(el), pseudo = getComputedStyle(el,'::before');
    return {font:css.fontFamily,size:parseFloat(css.fontSize),content:pseudo.content,loaded:document.fonts.check('900 32px "Font Awesome 6 Free"')};
  });
  expect(icon.font).toContain('Font Awesome 6 Free');
  const otherSizes = await page.locator('.item-note-btn > button > i, .item-delete > button > i').evaluateAll(icons=>icons.map(el=>parseFloat(getComputedStyle(el).fontSize)));
  expect(otherSizes.every(size=>size === icon.size)).toBe(true);
  await expect(toggle.locator('button')).toHaveClass(/\bbtn-info\b/);
  expect(icon.content).not.toBe('none');
  expect(icon.loaded).toBe(true);
  const fs = require('fs'), path = require('path');
  const worker = fs.readFileSync(path.join(__dirname,'../sw.js'),'utf8');
  for (const asset of ['shared/vendor/fontawesome/css/fontawesome.min.css','shared/vendor/fontawesome/css/solid.min.css','shared/vendor/fontawesome/webfonts/fa-solid-900.woff2']) expect(worker).toContain('"'+asset+'"');
  await toggle.locator('button').focus();
  await page.keyboard.press('Enter');
  await expect(toggle.locator('button')).toHaveAttribute('aria-expanded','false');
  await expect(toggle.locator('i')).toHaveClass(/fa-caret-right/);
  await expect(toggle.locator('button')).toHaveClass(/\bbtn-sm\b/);
  await expect(page.locator('[data-section-id="a"] .lol-section-items')).toBeHidden();
  await page.keyboard.press('Space');
  await expect(toggle.locator('button')).toHaveAttribute('aria-expanded','true');
  await expect(page.locator('[data-section-id="a"] .lol-section-items')).toBeVisible();
});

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

