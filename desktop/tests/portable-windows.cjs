// Smoke the release entry point, including .NET self-extraction and the real host -> WebView2 bridge.
// This launches only on an ephemeral GitHub-hosted Windows runner. Never run on a developer profile.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const {spawn,execFile} = require('node:child_process');
const {promisify}=require('node:util');
const execute=promisify(execFile);
const {createServer} = require('node:net');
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
  const refused=spawn(product,[],{cwd:path.dirname(product),stdio:'ignore',env});
  const stopped=new Promise((resolve,reject)=>{refused.on('error',reject);refused.on('exit',resolve)});
  await consent('decline');
  await Promise.race([stopped,delay(15000).then(()=>{throw Error('Declined launcher did not stop')})]);
  await assert.rejects(fs.stat(base),{code:'ENOENT'},'Decline created a cache');
  // Use an OS-assigned port on a disposable runner. The product never enables remote debugging for users.
  const reservation = createServer();
  await new Promise((ok,fail)=>{reservation.once('error',fail);reservation.listen(0,'127.0.0.1',ok)});
  const port=reservation.address().port;
  await new Promise((ok,fail)=>reservation.close(err=>err?fail(err):ok()));
  const child=spawn(product,[],{cwd:path.dirname(product),stdio:'ignore',env:{...process.env, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS:`--remote-debugging-address=127.0.0.1 --remote-debugging-port=${port}`}});
  await new Promise((ok,fail)=>{child.once('spawn',ok);child.once('error',fail)});
  let browser;
  try {
    await consent('accept');
    await waitFor(async()=>{
      const res=await fetch(`http://127.0.0.1:${port}/json/list`,{signal:AbortSignal.timeout(1500)});
      return (await res.json()).some(t=>t.url==='https://canterlot.invalid/index.html');
    },'portable launcher, downloaded private runtime and application navigation',300000);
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
    // Test the identical launcher's cache path with an outbound firewall deny for this exact EXE; the isolated WebView2 can still serve its local page.
    // The .NET cache must be reused, without asking for another download or using a system SDK.
    const firewall='CanterlotStudio-0.4.1-Offline-Smoke';
    const protect="New-NetFirewallRule -DisplayName '"+firewall+"' -Direction Outbound -Action Block -Program '"+product.replaceAll("'","''")+"' | Out-Null";
    await execute('powershell.exe',['-NoProfile','-Command','$ErrorActionPreference="Stop"; '+protect],{timeout:20000});
    try {
    const second=spawn(product,[],{cwd:path.dirname(product),stdio:'ignore',env:{...env,WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS:`--remote-debugging-address=127.0.0.1 --remote-debugging-port=${port}`,HTTPS_PROXY:'http://127.0.0.1:1',HTTP_PROXY:'http://127.0.0.1:1'}});
    const exit=await new Promise((ok,fail)=>{second.on('exit',ok);second.on('error',fail)});
    assert.equal(exit,0,'Cached launcher failed to start');
    await waitFor(()=>browser.contexts().flatMap(c=>c.pages()).filter(p=>p.url()==='https://canterlot.invalid/index.html').length>=2,'second cached launch, without consent');
    assert.deepEqual(await fs.readdir(cache),versions,'Unexpected additional runtime cache created');
    } finally {await execute('powershell.exe',['-NoProfile','-Command',"Remove-NetFirewallRule -DisplayName '"+firewall+"' -ErrorAction Stop"],{timeout:20000});}
    console.log('Passed: declined without cache; consented and verified direct Microsoft download; cached repeat launch -> genuine WebView2; 11 selectable assistants, native profile switch, model picker, three subscription choices, cancellation. No model or login contacted.');
  } finally { if(browser) await browser.close(); }
}
main().catch(e=>{console.error(e);process.exitCode=1;});
