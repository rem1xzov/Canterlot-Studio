// Exercise the shipped WebView entry point; only the C# message bridge is replaced.
// No credentials, native integrations, network calls or installed models are used.
const assert = require('node:assert/strict')
const fs = require('node:fs/promises')
const path = require('node:path')
const { chromium } = require('playwright-core')
const assets = path.resolve(__dirname, '../assets')
const screens = process.env.CANTERLOT_PICKER_SCREENSHOTS
const names = ['Радуга Дэш','Твайлайт Спаркл','Рарити','Флаттершай','Пинки Пай','Эпплджек','Сансет Шиммер','Старлайт Глиммер','Принцесса Селестия','Принцесса Луна','Принцесса Кейденс']
const roles = ['Кодинг','Архитектура','Интерфейс','QA','Идеи','Рефакторинг','Отладка','Интеграции','Координация','Безопасность','Документация']
function bridgeFixture({names,roles}) {
  const providers = [{name:'LM Studio',address:'http://localhost:1234/v1',group:'Локально'},{name:'OpenAI',address:'https://api.openai.com/v1',group:'API',key:true}]
  const state = {type:'state',root:'',session:'default',sessions:[],messages:[],index:0,providers,
    profiles:names.map((name,i)=>({name,id:'test-'+i,role:roles[i],endpoint:providers[0].address,model:'fixture/local-a'}))}
  const listeners = new Set()
  const emit = data => queueMicrotask(()=>listeners.forEach(f=>f({data:structuredClone(data)})))
  window.chrome ??= {}
  window.chrome.webview = {
    addEventListener:(_,f)=>listeners.add(f), removeEventListener:(_,f)=>listeners.delete(f),
    postMessage(m) {
      switch (m.action) {
        case 'init': break
        case 'discoverLocalModels': return emit({type:'localModels',services:[{name:'LM Studio',endpoint:providers[0].address,status:'ready',models:[{id:'fixture/local-a',loaded:true},{id:'fixture/local-b',loaded:false}]}]})
        case 'profile': state.index=m.index; break
        case 'save': state.profiles[state.index].model=m.model; break
        default: throw new Error('Unexpected host operation: '+m.action)
      }
      emit(state)
    }
  }
}
async function inspect(page,title) {
  const panel=page.getByRole('dialog').filter({has:page.getByText(title,{exact:true})})
  await panel.waitFor()
  await panel.evaluate(async el=>{
    await Promise.all(el.getAnimations().map(a=>a.finished.catch(()=>{})))
    await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)))
  })
  // Ancestor zoom, 3D transforms, filters or a persistent compositing hint can
  // soften the glyphs even when the element's own background is opaque.
  const snapshot=await panel.evaluate(el=>{
    const css=getComputedStyle(el), cover=getComputedStyle(el.previousElementSibling)
    const chain=[]
    for(let n=el;n;n=n.parentElement) {
      const s=getComputedStyle(n)
      chain.push([s.opacity,s.filter,s.backdropFilter,s.transform,s.translate,s.willChange])
    }
    const rgb=c=>c.match(/[\d.]+/g).map(Number)
    const lum=c=>rgb(c).slice(0,3).map(v=>{v/=255;return v<=.04045?v/12.92:((v+.055)/1.055)**2.4}).reduce((a,v,i)=>a+v*[.2126,.7152,.0722][i],0)
    const bg=lum(css.backgroundColor)
    const contrast=n=>{const fg=lum(getComputedStyle(n).color);return (Math.max(bg,fg)+.05)/(Math.min(bg,fg)+.05)}
    return {bg:css.backgroundColor,image:css.backgroundImage,chain,cover:[cover.backgroundColor,cover.backdropFilter],contrast:Math.min(...[...el.querySelectorAll('.bottom-sheet-title,small')].map(contrast))}
  })
  assert.match(snapshot.bg,/^rgb\(/,title+': opaque RGB surface')
  assert.equal(snapshot.image,'none')
  assert.deepEqual(snapshot.cover,['rgba(0, 0, 0, 0)','none'])
  for(const entry of snapshot.chain) assert.deepEqual(entry,['1','none','none','none','none','auto'],title+': no persistent compositing, opacity or filter in ancestor chain')
  assert.ok(snapshot.contrast>=4.5,'Labels below AA contrast: '+snapshot.contrast)
  return panel
}
async function run(browser,scale,light,reduced) {
  const ctx=await browser.newContext({viewport:{width:1024,height:768},deviceScaleFactor:scale,reducedMotion:reduced?'reduce':'no-preference'})
  try {
    const page=await ctx.newPage(), errors=[], external=[]
    page.on('pageerror',e=>errors.push(e.message))
    await page.route('**/*',async r=>{
      const u=new URL(r.request().url()), name=u.pathname.slice(1)
      if(u.origin!=='https://canterlot.invalid'||!['index.html','ui.js','ui.css','Wing.svg','harmony.png'].includes(name)){external.push(u.origin);return r.abort()}
      return r.fulfill({path:path.join(assets,name)})
    })
    await page.addInitScript(bridgeFixture,{names,roles})
    await page.goto('https://canterlot.invalid/index.html')
    if(light) await page.evaluate(()=>document.documentElement.dataset.theme='light')
    async function shot(key){if(screens&&scale===1.25&&!light){await fs.mkdir(screens,{recursive:true});await page.screenshot({path:path.join(screens,key+'.png'),caret:'hide'})}}
    await page.locator('.person').click()
    let panel=await inspect(page,'Помощник')
    assert.equal(await panel.locator('.roster button').count(),11)
    assert.ok(await panel.locator('.portrait').first().evaluate(async e=>{const src=getComputedStyle(e).backgroundImage.match(/url\("(.*)"\)/)[1], im=new Image();im.src=src;await im.decode();return im.naturalWidth>0}))
    await shot('01-pony-picker')
    const bar=await panel.locator('.bottom-sheet-handle').boundingBox()
    const x=bar.x+bar.width/2,y=bar.y+bar.height/2
    await page.mouse.move(x,y);await page.mouse.down()
    await page.mouse.move(x,y+5)
    // Let this short movement settle as a reposition, not a velocity-driven dismiss.
    await page.waitForTimeout(30)
    await page.mouse.up()
    await page.waitForFunction(()=>getComputedStyle(document.querySelector('[role=dialog]')).transform==='none')
    await inspect(page,'Помощник')
    await panel.getByRole('button',{name:/Твайлайт/}).click()
    await panel.waitFor({state:'hidden'})
    assert.match(await page.locator('.person').innerText(),/Твайлайт/)
    await page.locator('.modelpicker__trigger').click()
    panel=await inspect(page,'Подключение модели')
    await panel.getByRole('button',{name:/fixture\/local-b/}).click()
    await shot('02-model-picker')
    await panel.getByRole('button',{name:'Сохранить'}).click()
    await panel.waitFor({state:'hidden'})
    assert.equal(await page.locator('.modelpicker__trigger').innerText(),'fixture/local-b')
    await page.getByRole('button',{name:'Настройки',exact:true}).click()
    const prefs=page.getByRole('dialog',{name:'Настройки',exact:true})
    await prefs.waitFor()
    await page.keyboard.press('Escape')
    await prefs.waitFor({state:'hidden'})
    assert.deepEqual(errors,[]);assert.deepEqual(external,[])
    console.log('PASS both pickers, selection/save/Escape; scale='+scale+', '+(light?'light':'dark')+', reducedMotion='+reduced)
  } finally {await ctx.close()}
}
;(async()=>{
  const browser=await chromium.launch(process.env.CANTERLOT_BROWSER ? {executablePath:process.env.CANTERLOT_BROWSER} : process.platform==='win32' ? {channel:'msedge'} : {channel:'chrome'})
  try {
    for(const args of [[1,false,false],[1.25,false,false],[1.5,false,true],[1.25,true,false]]) await run(browser,...args)
  } finally {await browser.close()}
})().catch(err=>{console.error(err);process.exitCode=1})
