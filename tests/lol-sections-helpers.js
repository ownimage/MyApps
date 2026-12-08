const {expect} = require('./functional-test');
const fs = require('fs');
const path = require('path');

async function openSections(page, edit = true) {
  await page.setViewportSize({width:1280,height:1100});
  await page.route(/\/ListOfLists\/js\/.*\.js(?:\?|$)/, route => route.fulfill({contentType:'text/javascript', body:fs.readFileSync(path.join(__dirname,'..',new URL(route.request().url()).pathname),'utf8')}));
  await page.goto('/ListOfLists/', {waitUntil:'domcontentloaded'});
  await page.evaluate(() => {
    localStorage.setItem('lol_slideDuration','0');
    saveCategories([{title:'Lists',lists:[{id:'sections',title:'Sections',active:true,items:[
      {description:'Loose',done:false,note:'Loose note'},
      {type:'section',id:'a',title:'First',collapsed:false},
      {description:'One',done:true,note:'One note',sectionId:'a'},
      {description:'Two',done:false,note:'',sectionId:'a'},
      {type:'section',id:'b',title:'Second',collapsed:false},
      {description:'Three',done:true,note:'',sectionId:'b'}
    ]}]}]);
    viewListReadOnly(0,0);
  });
  if (edit) await page.locator('#btnViewListEdit').click();
  await expect(page.locator('.section-row')).toHaveCount(2);
}

module.exports = {openSections};
