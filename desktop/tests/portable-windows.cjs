// Smoke the release entry point, including .NET self-extraction and the real host -> WebView2 bridge.
// This launches only on an ephemeral GitHub-hosted Windows runner. Never run on a developer profile.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const {spawn,execFile} = require('node:child_process');
const {promisify}=require('node:util');
const execute=promisify(execFile);
const launched=new Set();
function launch(product,env){
  const child=spawn(product,[],{cwd:path.dirname(product),stdio:'ignore',env});
  launched.add(child);child.once('exit',()=>launched.delete(child));
  // Avoid a hidden modal keeping the test process alive after a bounded step fails.
  child.unref();
  const exit=new Promise((ok,fail)=>{child.once('exit',ok);child.once('error',fail)});
  return {child,exit};
}
async function bounded(promise,description,ms=20000){
  let t;
  try {return await Promise.race([promise,new Promise((_,fail)=>{t=setTimeout(()=>fail(Error('Timed out: '+description)),ms)})]);}
  finally {clearTimeout(t);}
}
async function diagnose(){
  try {
    const r=await execute('powershell.exe',['-NoProfile','-ExecutionPolicy','Bypass','-File',path.join(__dirname,'portable-launch-consent.ps1'),'-Product',path.resolve(process.argv[2]),'-Choice','diagnose'],{timeout:10000});
    console.log(r.stdout);
  }catch(e){console.error('UI diagnosis unavailable:',String(e));}
}
async function cleanup(){await diagnose();for(const child of launched){try{child.kill();}catch{} }}

const {createServer} = require('node:net');
const {createServer:createHttpServer} = require('node:http');
const {setTimeout: delay} = require('node:timers/promises');
const {chromium} = require('playwright-core');
async function waitFor(fn, description, ms=60000) {
  const end = Date.now()+ms; let last;
  while (Date.now()<end) { try { const result=await fn(); if(result) return result; } catch(e) { last=e; } await delay(350); }
  throw new Error(`Timed out waiting for ${description}${last?`: ${last.message}`:''}`);
}
async function main() {
  assert.equal(process.platform,'win32');
  assert.equal(process.env.GITHUB_ACTIONS,'true');
  assert.equal(process.env.CANTERLOT_DISPOSABLE_USER,'1');
  const product=path.resolve(process.argv[2]);
  assert.equal(path.basename(product),'Canterlot-Studio.exe');
  await fs.access(product);
  const base=path.join(process.env.LOCALAPPDATA,'Canterlot Studio');
  await assert.rejects(fs.stat(base),{code:'ENOENT'},'Product profile already exists; refusing to read or change it');
  const env={...process.env};
  const consent=choice=>execute('powershell.exe',['-NoProfile','-ExecutionPolicy','Bypass','-File',path.join(__dirname,'portable-launch-consent.ps1'),'-Product',product,'-Choice',choice],{timeout:45000});
  const {exit:stopped}=launch(product,env);
  console.log('Checking runtime download refusal…');
  await consent('decline');
  assert.equal(await bounded(stopped,'declined launcher exit',15000),0);
  await assert.rejects(fs.stat(base),{code:'ENOENT'},'Decline created a cache');
  // Use an OS-assigned port on a disposable runner. The product never enables remote debugging for users.
  const reservation = createServer();
  await new Promise((ok,fail)=>{reservation.once('error',fail);reservation.listen(0,'127.0.0.1',ok)});
  const port=reservation.address().port;
  await new Promise((ok,fail)=>reservation.close(err=>err?fail(err):ok()));
  const {exit:firstExit}=launch(product,{...process.env, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS:`--remote-debugging-address=127.0.0.1 --remote-debugging-port=${port}`});
  console.log('Declined cleanly; checking direct Microsoft download…');
  let browser,provider; const team=require('./portable-team.cjs')();
  try {
    await consent('accept');
    console.log('Accepted consent; waiting for private runtime and application.');
    await waitFor(async()=>{
      const res=await fetch(`http://127.0.0.1:${port}/json/list`,{signal:AbortSignal.timeout(1500)});
      return (await res.json()).some(t=>t.url==='https://canterlot.invalid/index.html');
    },'portable launcher, downloaded private runtime and application navigation',300000);
    assert.equal(await bounded(firstExit,'first launcher exit'),0);
    console.log('Private runtime acquired and actual application started.');
    // Use this product's single debug target; no proxy or account is touched.
    browser=await chromium.connectOverCDP(`http://127.0.0.1:${port}`,{timeout:15000});
    const page=await waitFor(()=>browser.contexts().flatMap(c=>c.pages()).find(p=>p.url()==='https://canterlot.invalid/index.html'),'real editor page');
    const cache=path.join(base,'Portable');
    const versions=await fs.readdir(cache);
    assert.equal(versions.length,1,'Incomplete temporary bundle left in cache');
    const app=path.join(cache,versions[0]);
    for (const name of ['runtime/dotnet.exe','runtime/shared/Microsoft.WindowsDesktop.App/10.0.16/System.Windows.Forms.dll','runtime/shared/Microsoft.AspNetCore.App/10.0.16/Microsoft.AspNetCore.dll']) await fs.access(path.join(app,name));
    const profile=page.locator('button.person');
    await profile.click();
    const roster=page.getByRole('dialog').filter({has:page.locator('.roster')});
    assert.equal(await roster.locator('.roster button').count(),11);
    await roster.getByRole('button',{name:/Твайлайт/}).click();
    await waitFor(async()=>(await profile.innerText()).includes('Твайлайт'),'native host accepted assistant selection');
    await page.locator('button.modelpicker__trigger').click();
    const settings=page.getByRole('dialog').filter({has:page.locator('.connection')});
    await settings.getByRole('button',{name:'Подписки',exact:true}).click();
    for (const name of ['ChatGPT Plus / Pro','GitHub Copilot','SuperGrok']) assert.equal(await settings.getByRole('button',{name,exact:true}).count(),1);
    await settings.getByRole('button',{name:'Отмена',exact:true}).click();
    await waitFor(async()=>!(await settings.count()),'model picker closed');
    // Test the real new chat path without presenting a project chooser or requiring an API account.
    const received=[];const reply='Привет! Проверка памяти.';
    provider=createHttpServer(async (req,res)=>{
      if(req.method!=='POST'||req.url!=='/v1/chat/completions'){res.writeHead(404);res.end();return;}
      let body='';for await(const part of req)body+=part;
      try{const json=JSON.parse(body);received.push(json);res.writeHead(200,{'Content-Type':'text/event-stream'});res.end('data: '+JSON.stringify({choices:[{index:0,delta:{role:'assistant',content:team.answer(json)??reply},finish_reason:'stop'}],usage:{prompt_tokens:128,completion_tokens:16,total_tokens:144}})+'\n\ndata: [DONE]\n\n');}catch{res.writeHead(400);res.end();}
    });
    await new Promise((ok,fail)=>{provider.once('error',fail);provider.listen(0,'127.0.0.1',ok)});
    {
      const input=page.locator('.inputbar__textarea');
      await input.fill('Привет. Запомни: canterlot-042-wire');
      await page.getByRole('button',{name:'Отправить',exact:true}).click();
      await settings.waitFor();assert.equal(await input.inputValue(),'Привет. Запомни: canterlot-042-wire');
      await settings.getByRole('button',{name:'Локально',exact:true}).click();
      await settings.getByRole('button',{name:'Указать другой адрес вручную'}).click();
      await settings.getByLabel('Адрес API').fill('http://127.0.0.1:'+provider.address().port+'/v1');
      await settings.getByPlaceholder('Введите ID или загрузите список').fill('fixture-chat');
      // A catalog probe may still be completing; the bridge is not allowed to lose the draft.
      await waitFor(async()=>!(await settings.getByText('Ищу запущенные сервисы…').count()),'local discovery completed');
      await settings.getByRole('button',{name:'Сохранить',exact:true}).click();
      await settings.waitFor({state:'hidden'});
      await page.getByRole('button',{name:'Отправить',exact:true}).click();await page.getByText(reply,{exact:true}).first().waitFor({timeout:30000});
      await waitFor(async()=>await page.getByRole('button',{name:'Отправить',exact:true}).isVisible(),'chat turn finalized');
      await input.fill('Что я просил запомнить?');await page.getByRole('button',{name:'Отправить',exact:true}).click();
      await waitFor(()=>received.length>=2,'second provider message');
      const wire=received.at(-1),history=wire.messages.filter(x=>x.role!=='system');
      assert(history.some(x=>x.role==='user'&&JSON.stringify(x.content).includes('canterlot-042-wire')));
      assert(history.some(x=>x.role==='assistant'&&JSON.stringify(x.content).includes(reply)));
      assert(!(wire.tools||[]).some(t=>['file_read','file_write','bash','workspace_list_files'].includes(t.function?.name)));
      await waitFor(async()=>await page.getByRole('button',{name:'Отправить',exact:true}).isVisible(),'second turn finalized');
      await page.getByRole('button',{name:'Настройки',exact:true}).click();
      const prefs=page.getByRole('dialog',{name:'Настройки',exact:true});await prefs.waitFor();
      await prefs.getByRole('button',{name:'Память',exact:true}).click();await prefs.getByRole('switch',{name:'Память помощника'}).click();
      await prefs.getByLabel('Добавить заметку').fill('Тестовая память');await prefs.getByRole('button',{name:'Сохранить заметку'}).click();
      await prefs.getByRole('button',{name:'Тестовая память'}).waitFor();await prefs.getByRole('button',{name:'Закрыть настройки'}).click();
      console.log('Passed native desktop: initial greeting preserves draft, local mock model, second-turn history, no project tools, real settings memory save.');
    }
    // Test the identical launcher's cache path with an outbound firewall deny for this exact EXE; the isolated WebView2 can still serve its local page.
    // The .NET cache must be reused, without asking for another download or using a system SDK.
    console.log('Both menus passed. Checking offline cached relaunch…');
    const firewall='CanterlotStudio-0.4.2-Offline-Smoke';
    const protect="New-NetFirewallRule -DisplayName '"+firewall+"' -Direction Outbound -Action Block -Program '"+product.replaceAll("'","''")+"' | Out-Null";
    await execute('powershell.exe',['-NoProfile','-Command','$ErrorActionPreference="Stop"; '+protect],{timeout:20000});
    try {
    await team.prepare(base);
    const {exit:secondExit}=launch(product,{...env,WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS:`--remote-debugging-address=127.0.0.1 --remote-debugging-port=${port}`,HTTPS_PROXY:'http://127.0.0.1:1',HTTP_PROXY:'http://127.0.0.1:1'});
    const exit=await bounded(secondExit,'cached launcher exit');
    assert.equal(exit,0,'Cached launcher failed to start');
    await waitFor(async()=>{const r=await fetch(`http://127.0.0.1:${port}/json/list`,{signal:AbortSignal.timeout(1500)}); const targets=await r.json(); return targets.filter(p=>p.type==='page' && p.url==='https://canterlot.invalid/index.html').length>=2},'second cached native editor target, without consent');
    const secondPage=await waitFor(()=>browser.contexts().flatMap(c=>c.pages()).find(p=>p!==page && p.url()==='https://canterlot.invalid/index.html'),'cached second WebView target');
    await team.exercise(secondPage,waitFor);
    assert.deepEqual(await fs.readdir(cache),versions,'Unexpected additional runtime cache created');
    } finally {await execute('powershell.exe',['-NoProfile','-Command',"Remove-NetFirewallRule -DisplayName '"+firewall+"' -ErrorAction Stop"],{timeout:20000});}
    console.log('Passed: declined without cache; consented and verified direct Microsoft download; cached repeat launch -> genuine WebView2; 11 selectable assistants, native profile switch, model picker, three subscription choices, cancellation. No model or login contacted.');
  } finally { if(browser) await bounded(browser.close(),'CDP disconnect',10000); if(provider)await new Promise(ok=>provider.close(ok));await team.close(); }
}
main().catch(async e=>{console.error(e);await cleanup();process.exitCode=1;});
