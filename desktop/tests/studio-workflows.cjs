// The shipped React bundle is exercised in Chromium. Host events are fixtures,
// not evidence of live API access, a Windows microphone or a completed update.
const assert=require('node:assert/strict'),fs=require('node:fs/promises'),path=require('node:path')
const {chromium}=require('playwright-core')
function fixture(){
 let reviewing='';const subs=new Set(), calls=[], services=[{name:'Ollama',endpoint:'http://127.0.0.1:11434/v1',status:'ready',models:[{id:'qwen3:8b',loaded:true},{id:'gemma3:4b',loaded:false}]}]
 const state={type:'state',root:'',chatOnly:true,modelConfigured:false,index:0,session:'default',sessions:[],messages:[],saved:false,
  memory:{enabled:false,recall:false,personalization:'',entries:[]},search:{verified:false,canVerify:true,nativeAvailable:false,nativeLabel:'',nativeProvider:'',probe:'IANA example domains'},
  profiles:[{name:'Радуга Дэш',id:'rd',role:'Кодинг',endpoint:services[0].endpoint,model:'qwen3:8b'}],
  providers:[{name:'Ollama',address:services[0].endpoint,group:'Локально'},{name:'DeepSeek',address:'https://api.deepseek.com/v1',key:true,group:'API'},{name:'GitHub Copilot',address:'https://copilot.cli.invalid',cli:'copilot',group:'Подписки'}]}
 const emit=data=>queueMicrotask(()=>subs.forEach(f=>f({data:structuredClone(data)})))
 window.calls=calls;window.emit=emit;window.chrome??={}
 window.chrome.webview={addEventListener:(_,f)=>subs.add(f),removeEventListener:(_,f)=>subs.delete(f),postMessage:m=>{
  calls.push(m);switch(m.action){
   case 'init':return emit(state)
   case 'open':state.root='C:/approved-fixture/demo';state.chatOnly=false;return emit(state)
   case 'chatHome':state.root='C:/local-fixture/scratch';state.chatOnly=true;return emit(state)
   case 'discoverLocalModels':return emit({type:'localModels',services})
   case 'save':state.modelConfigured=true;state.saved=!!m.key;state.profiles[0].model=m.model;state.profiles[0].endpoint=m.endpoint;Object.assign(state.search,{verified:false,nativeAvailable:m.endpoint==='https://api.deepseek.com/v1',nativeLabel:m.endpoint==='https://api.deepseek.com/v1'?'DeepSeek':'',nativeProvider:m.endpoint==='https://api.deepseek.com/v1'?'deepseek':''});return emit(state)
   case 'openSearchSource':return
   case 'send':state.messages.push({role:'user',text:m.text},{role:'assistant',text:'Здравствуй!'});return emit(state)
   case 'memorySave':Object.assign(state.memory,{enabled:m.enabled,recall:m.recall,personalization:m.personalization});return emit({type:'memoryState',memory:state.memory})
   case 'memoryPut':state.memory.entries=[{id:'entry1',text:m.text}];return emit({type:'memoryState',memory:state.memory})
   case 'memoryDelete':state.memory.entries=[];return emit({type:'memoryState',memory:state.memory})
   case 'pickAttachment':return emit({type:'attachments',items:[{id:'1',name:'scene.ts',kind:m.kind,bytes:19}]})
   case 'removeAttachment':return emit({type:'attachments',items:[]})
   case 'micStart':return emit({type:'dictation',state:'recording'})
   case 'micStop':return emit({type:'dictation',state:'ready',text:'это черновик'})
   case 'micCancel':return emit({type:'dictation',state:'idle'})
   case 'searchVerify':reviewing=m.provider;return emit({type:'review',title:'Проверить поисковый сервис?',details:'Отправить IANA example domains в Brave Search'})
   case 'confirm':if(m.yes){state.search.verified=true;state.search.separateSaved=true;state.search.provider=reviewing==='native'?state.search.nativeLabel:'Brave Search'}return emit(state)
   case 'update_check':return emit({type:'update',status:'available',current:'0.4.2',version:'0.4.3',message:''})
   case 'update_install':return emit({type:'update',status:'installing',current:'0.4.2',version:'0.4.3',message:'Загружаю и проверяю обновление…'})
   default:throw Error('Unexpected '+m.action)
  }
 }}
}
async function run(){
 const browser=await chromium.launch(process.env.CANTERLOT_BROWSER?{executablePath:process.env.CANTERLOT_BROWSER}:process.platform==='win32'?{channel:'msedge'}:{channel:'chrome'})
 let bad=[];try{
 const page=await browser.newPage({viewport:{width:1250,height:800},deviceScaleFactor:1,reducedMotion:'reduce'});page.on('pageerror',e=>bad.push(e.message))
 await page.route('**/*',async r=>{const u=new URL(r.request().url()),n=u.pathname.slice(1);if(u.origin!=='https://canterlot.invalid'||!['index.html','ui.js','ui.css','Wing.svg','harmony.png'].includes(n)){bad.push(u.origin);return r.abort()}return r.fulfill({path:path.resolve(__dirname,'../assets',n)})})
 await page.addInitScript(fixture);await page.goto('https://canterlot.invalid/index.html')
 const btn=(name)=>page.getByRole('button',{name,exact:true}),click=n=>btn(n).click()
 const field=page.locator('.inputbar__textarea'),prefs=page.getByRole('dialog',{name:'Настройки',exact:true})
 const screenshot=async n=>{const dir=process.env.CANTERLOT_PICKER_SCREENSHOTS;if(dir){await fs.mkdir(dir,{recursive:true});await page.screenshot({path:path.join(dir,n+'.png'),caret:'hide'})}}
 await field.fill('Привет');await click('Отправить')
 const catalog=page.getByRole('dialog',{name:'Подключение модели'});await catalog.waitFor()
 assert.equal(await page.getByLabel('Адрес API').count(),0)
 await catalog.getByRole('button',{name:/gemma3/}).click();await screenshot('03-local-discovery');await click('Сохранить')
 await catalog.waitFor({state:'hidden'});assert.equal(await field.inputValue(),'Привет')
 await click('Отправить');await page.getByText('Здравствуй!').waitFor()
 assert.equal(await page.evaluate(()=>window.calls.some(c=>c.action==='open')),false)
 assert.equal(await page.locator('.workspace-label').innerText(),'Обычный чат')
 await page.getByRole('button',{name:/Выбрать проект/,exact:true}).click();await btn('Обычный чат').waitFor();await page.locator('.project').getByText('demo',{exact:true}).waitFor();await click('Обычный чат');await page.locator('.workspace-label').waitFor()
 assert.equal(await page.evaluate(()=>window.calls.filter(c=>c.action==='chatHome').length),1)
 await click('Настройки');await prefs.waitFor();await screenshot('04-settings');await click('Светлая')
 assert.equal(await page.locator('html').getAttribute('data-theme'),'light')
 await click('Персонализация');await page.getByLabel('Ваши предпочтения').fill('Отвечай кратко');await click('Сохранить предпочтения')
 await click('Память');await page.getByRole('switch',{name:'Контекст из других чатов'}).click();await page.getByLabel('Добавить заметку').fill('Редактор на C#');await click('Сохранить заметку');await btn('Редактор на C#').waitFor()
 assert.equal(await page.getByRole('switch',{name:'Память помощника'}).getAttribute('aria-checked'),'true')
 await screenshot('05-memory-light');await click('Удалить заметку');await click('Подтвердить удаление')
 await click('Общие');await click('Тёмная');await click('Закрыть настройки')
 await click('Добавить файлы');await page.getByRole('dialog',{name:'Добавить файлы'}).waitFor();await screenshot('06-plus-menu');await click('Импортировать код');await btn('Убрать scene.ts').waitFor();await click('Убрать scene.ts')
 await field.fill('Скажи:');await click('Записать голос');assert.equal(await page.evaluate(()=>window.calls.some(c=>c.action==='micStart')),false)
 assert.equal(await btn('Записать для DeepSeek').count(),0);await click('Начать запись');await btn('Закончить запись').waitFor();await screenshot('07-dictation');await click('Закончить запись')
 await page.waitForFunction(()=>document.querySelector('.inputbar__textarea').value==='Скажи: это черновик')
 assert.equal(await page.evaluate(()=>window.calls.filter(c=>c.action==='send').length),1)
 await click('Веб-поиск');await prefs.waitFor();await page.getByLabel('Ключ Brave Search').fill('fixture-not-a-real-key')
 await click('Проверить подключение');await page.getByRole('dialog',{name:'Проверить поисковый сервис?'}).waitFor();await click('Разрешить')
 await prefs.waitFor();await page.getByText('Поиск готов').waitFor()
 await click('Закрыть настройки');await click('Веб-поиск');assert.equal(await btn('Веб-поиск').getAttribute('aria-pressed'),'true')
 await page.evaluate(()=>window.emit({type:'searchState',search:{verified:false,canVerify:true,nativeAvailable:false,probe:'IANA example domains'}}));await page.waitForFunction(()=>document.querySelector('[aria-label="Веб-поиск"]').getAttribute('aria-pressed')==='false')
 assert.equal(await field.inputValue(),'Скажи: это черновик')
 await page.evaluate(()=>{window.emit({type:'state',root:'',chatOnly:true,modelConfigured:true,index:0,session:'default',sessions:[],saved:false,memory:{enabled:false,recall:false,personalization:'',entries:[]},search:{verified:false,canVerify:true},profiles:[{name:'Радуга Дэш',id:'rd',role:'Кодинг',endpoint:'http://127.0.0.1:11434/v1',model:'gemma3:4b'}],providers:[{name:'Ollama',address:'http://127.0.0.1:11434/v1',group:'Локально'},{name:'DeepSeek',address:'https://api.deepseek.com/v1',key:true,group:'API'}], messages:[{role:'user',text:'Источник?'},{role:'assistant',text:'[Источник из поиска](https://example.com/) [Поддельный адрес](https://unknown.example/)'}]})});await page.getByText('Источник?',{exact:true}).waitFor()
 await page.evaluate(()=>window.emit({type:'searchSources',provider:'Brave Search',results:[{title:'Публичный источник',url:'https://example.com/',excerpt:'Фикстура поиска'},{title:'Unsafe',url:'javascript:alert(1)'}]}))
 await page.getByRole('region',{name:'Источники последнего запроса'}).waitFor()
 assert.equal(await page.getByRole('link',{name:'Поддельный адрес'}).count(),0);await page.getByRole('link',{name:'Источник из поиска'}).click();assert.deepEqual(await page.evaluate(()=>window.calls.at(-1)),{action:'openSearchSource',url:'https://example.com/'})
 const item=page.getByRole('button',{name:/Публичный источник/});await item.click();assert.deepEqual(await page.evaluate(()=>window.calls.at(-1)),{action:'openSearchSource',url:'https://example.com/'})
 assert.equal(await page.getByText('Unsafe').count(),0)
 await page.evaluate(()=>window.emit({type:'searchSources',clear:true,results:[]}));await page.getByRole('region',{name:'Источники последнего запроса'}).waitFor({state:'hidden'})
 await click('Настройки')
 await click('Закрыть настройки');await page.locator('.modelpicker__trigger').click();await catalog.getByRole('button',{name:'API',exact:true}).click()
 await catalog.getByLabel('API-ключ').fill('fixture-model-key');await catalog.getByPlaceholder('Введите ID или загрузите список').fill('deepseek-chat')
 await catalog.getByRole('button',{name:'Сохранить',exact:true}).click();await btn('Проверить поиск').waitFor()
 const probes=()=>page.evaluate(()=>window.calls.filter(x=>x.action==='searchVerify'));assert.equal((await probes()).length,1)
 await click('Проверить поиск');await page.getByRole('dialog',{name:'Проверить поисковый сервис?'}).waitFor()
 assert.deepEqual((await probes())[1],{action:'searchVerify',provider:'native'});await click('Разрешить')
 await click('Записать голос');await click('Записать для DeepSeek');await btn('Закончить запись').waitFor()
 assert.deepEqual(await page.evaluate(()=>window.calls.filter(x=>x.action==='micStart').at(-1)),{action:'micStart',mode:'deepseek'})
 await click('Отменить запись')
 await click('Настройки');await click('Обновления');await click('Проверить обновления');await btn('Установить 0.4.3').waitFor();await click('Закрыть настройки')
 await click('Обновить и перезапустить');await page.getByText('Загружаю и проверяю обновление…').waitFor()
 assert.deepEqual(bad,[]);console.log('PASS settings, theme, memory CRUD, drafts, local discovery/save, attachments, opt-in microphone, verified search, update availability and install intent. Bridge fixture only.')
 }finally{await browser.close()}
}
run().catch(e=>{console.error(e);process.exitCode=1})
