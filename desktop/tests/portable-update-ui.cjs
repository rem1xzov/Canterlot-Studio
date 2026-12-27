// End-to-end native Windows regression. All launched source executables are private
// copies in one temporary folder; only the HTTP feed is deterministic.
const assert=require('node:assert/strict')
const fs=require('node:fs/promises'),path=require('node:path')
const {spawn,execFile}=require('node:child_process'),{promisify}=require('node:util')
const execute=promisify(execFile)
const {createHash}=require('node:crypto'),{createReadStream}=require('node:fs')
const {createServer}=require('node:net'),{setTimeout:delay}=require('node:timers/promises')
const {chromium}=require('playwright-core')
const oldVersion='0.4.3',anchor='https://canterlot.invalid/index.html'
const [baseline,fixed,candidate,latest,digest,scratch]=process.argv.slice(2)
const cache=path.join(process.env.LOCALAPPDATA||'','Canterlot Studio','Portable')
const oldError='Для установки запустите скачанный Canterlot-Studio.exe.'
const button='Обновить и перезапустить'
const browsers=[]
let port,downloadLog,env
async function hash(p){const h=createHash('sha256');for await(const x of createReadStream(p))h.update(x);return h.digest('hex').toUpperCase()}
async function poll(fn,label,ms=45000){const end=Date.now()+ms;let err;while(Date.now()<end){try{const r=await fn();if(r)return r}catch(e){err=e}await delay(400)}throw Error('Timed out: '+label+(err?' — '+err.message:''))}
async function cacheDirs(){return (await fs.readdir(cache,{withFileTypes:true})).filter(d=>d.isDirectory()&&/^[a-f0-9]{32}$/i.test(d.name)).map(d=>d.name)}
function launch(exe,vars){const c=spawn(exe,[],{cwd:path.dirname(exe),env:vars,stdio:'ignore'});const exit=new Promise((ok,reject)=>{c.once('error',reject);c.once('exit',ok)});c.unref();exit.catch(()=>{});return {c,exit}}
async function fromPort(){
 const r=await fetch('http://127.0.0.1:'+port+'/json/list',{signal:AbortSignal.timeout(1500)});return (await r.json()).filter(x=>x.type==='page'&&x.url===anchor)
}
async function browserPage(){
 await poll(async()=> (await fromPort()).length,'native WebView2 debug page',90000)
 const b=await chromium.connectOverCDP('http://127.0.0.1:'+port,{timeout:15000})
 browsers.push(b)
 const p=await poll(()=>b.contexts().flatMap(c=>c.pages()).find(x=>x.url()===anchor),'native Canterlot page')
 await p.locator('button.person').waitFor({timeout:30000});return p
}
async function killEditors(){
 const q=cache.replaceAll("'","''")
 // Get-Process -Name returns a nonterminating "no match" error (and exit 1 in
 // Windows PowerShell -Command). Enumerate instead; then verify the exact cache
 // has no remaining editor processes. Do not mask actual Stop-Process errors.
 const stop = "$ErrorActionPreference='Stop'; function Editors { @(Get-Process | Where-Object {$_.ProcessName -eq 'Canterlot.Studio' -and $_.Path -and $_.Path.StartsWith('"+q+"\\',[StringComparison]::OrdinalIgnoreCase)}) }; $p=@(Editors); foreach($one in $p){if(!$one.HasExited){try{Stop-Process -InputObject $one -Force -ErrorAction Stop}catch{if(!$one.HasExited){throw}}}}; $deadline=[DateTime]::UtcNow.AddSeconds(12); while(@(Editors).Count -gt 0){if([DateTime]::UtcNow -gt $deadline){throw 'Private cache still has an editor process'};Start-Sleep -Milliseconds 250}; exit 0"
 await execute('powershell.exe',['-NoProfile','-Command',stop],{timeout:25000})
 for(const b of browsers.splice(0)){try{await b.close()}catch{}}
 await poll(async()=>{try{return (await fromPort()).length===0}catch{return true}},'old WebView closed',25000)
}
async function newPort(){
 const server=createServer();await new Promise((ok,fail)=>{server.once('error',fail);server.listen(0,'127.0.0.1',ok)})
 const p=server.address().port;await new Promise(ok=>server.close(ok));return p
}
function noLauncher(root){const e={...env,DOTNET_ROOT:path.join(root,'runtime'),DOTNET_ROOT_X64:path.join(root,'runtime')};delete e.CANTERLOT_LAUNCHER;delete e.CANTERLOT_PORTABLE_READY;delete e.CANTERLOT_PORTABLE_FAILED;return e}
async function initialize(outer){
 await killEditors()
 const before=new Set(await cacheDirs())
 port=await newPort()
 env={...process.env,CANTERLOT_CI_CANDIDATE:candidate,CANTERLOT_CI_VERSION:latest,CANTERLOT_CI_CANDIDATE_SHA:digest,CANTERLOT_CI_FEED_LOG:downloadLog,WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS:'--remote-debugging-address=127.0.0.1 --remote-debugging-port='+port}
 for(const v of ['CANTERLOT_LAUNCHER','CANTERLOT_PORTABLE_READY','CANTERLOT_PORTABLE_FAILED'])delete env[v]
 const first=launch(outer,env)
 await browserPage();assert.equal(await bounded(first.exit,'Outer launcher did not hand off to editor',30000),0)
 const fresh=(await cacheDirs()).filter(n=>!before.has(n));assert.equal(fresh.length,1,'expected exactly one cache for this unique fixture build')
 const root=path.join(cache,fresh[0])
 await killEditors()
 port=await newPort();env.WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS='--remote-debugging-address=127.0.0.1 --remote-debugging-port='+port
 const child=launch(path.join(root,'Canterlot.Studio.exe'),noLauncher(root))
 const page=await browserPage()
 const offer=page.getByRole('status').filter({hasText:'Доступна версия '+latest})
 await offer.getByRole('button',{name:button,exact:true}).waitFor({timeout:30000})
 return {root,child,page,offer,click:()=>offer.getByRole('button',{name:button,exact:true}).click()}
}
async function noDownload(){assert.equal(await fs.readFile(downloadLog,'utf8').catch(e=>{if(e.code==='ENOENT')return '';throw e}),'','Unexpected payload download')}
async function clickNative(s,outer,choice){
 // Click the actual browser button. Native confirmation ownership and visible path checked separately.
 await s.click()
 try {
   // pwsh consumes UTF-8 scripts including the Russian caption on all runner locales.
   const output=await execute('pwsh.exe',['-NoProfile','-ExecutionPolicy','Bypass','-File',path.join(__dirname,'portable-update-dialog.ps1'),'-OwnerPid',String(s.child.c.pid),'-ExpectedPath',outer,'-Choice',choice],{timeout:50000})
   console.log(output.stdout.trim())
 } catch(e) {
   console.error('Native dialog diagnostics:',e.stdout||'',e.stderr||'')
   try {console.error('Live update status:',await s.page.locator('.upgrade-banner,.upgrade-status,.problem').allTextContents())}catch{}
   throw e
 }
}
async function bounded(p,label,ms){let t;try{return await Promise.race([p,new Promise((_,fail)=>{t=setTimeout(()=>fail(Error(label)),ms)})])}finally{clearTimeout(t)}}
async function verifyNewUi(s,outer){
 await poll(async()=>await hash(outer)===digest,'outer EXE byte-identical to tested release',180000)
 await bounded(s.child.exit,'Previous application did not close after update',180000)
 const p=await browserPage()
 await p.getByRole('button',{name:'Настройки',exact:true}).click()
 const prefs=p.getByRole('dialog',{name:'Настройки'})
 await prefs.getByRole('button',{name:'Обновления',exact:true}).click()
 await prefs.getByText('Установлена '+latest,{exact:true}).waitFor({timeout:30000})
}
async function main(){
 assert.equal(process.platform,'win32');assert.equal(process.env.GITHUB_ACTIONS,'true');assert.equal(process.env.CANTERLOT_DISPOSABLE_USER,'1')
 assert.equal(await hash(candidate),digest)
 const bPath=path.join(scratch,'baseline','Моя студия (1).exe'),fPath=path.join(scratch,'fixed','Моя студия (2).exe')
 for(const [src,dest] of [[baseline,bPath],[fixed,fPath]]){await fs.mkdir(path.dirname(dest));await fs.copyFile(src,dest)}
 const baselineHash=await hash(bPath),fixedHash=await hash(fPath)
 downloadLog=path.join(scratch,'download.log')
 const old=await initialize(bPath)
 await old.click();await old.offer.getByText(oldError,{exact:true}).waitFor({timeout:15000})
 assert.equal(await hash(bPath),baselineHash);await noDownload()
 console.log('REPRODUCED original 0.4.3 core/UI: direct cached launch without CANTERLOT_LAUNCHER, click update => original Russian refusal; no payload downloaded.')
 const next=await initialize(fPath)
 const record=(await fs.readFile(path.join(next.root,'launcher.path'),'utf8')).split('\n')
 assert.deepEqual(record.slice(0,4),['canterlot-launcher-v1',oldVersion,path.basename(next.root).toLowerCase(),fixedHash])
 assert.equal(record.length,5)
 assert.equal((await fs.realpath(record[4])).toLowerCase(),(await fs.realpath(fPath)).toLowerCase())
 await clickNative(next,record[4],'cancel')
 await next.offer.getByText('Обновление отменено. Исходный EXE не изменён.',{exact:true}).waitFor({timeout:20000})
 assert.equal(await hash(fPath),fixedHash);await noDownload()
 await clickNative(next,record[4],'accept')
 await verifyNewUi(next,fPath)
 assert.equal(await fs.readFile(downloadLog,'utf8'),'download\n')
 assert.deepEqual(await fs.readdir(path.dirname(fPath)),[path.basename(fPath)],'temporary update artifacts not cleaned')
 console.log('PASS fixed app: actual update click, validated launcher confirmation, cancel unchanged, confirm downloaded exact candidate once, replaced renamed original EXE, previous UI closed, production new version visible.')
}
main().catch(e=>{console.error(e);process.exitCode=1}).finally(async()=>{try{if(port)await killEditors()}catch(e){console.error(e);process.exitCode=1}})
