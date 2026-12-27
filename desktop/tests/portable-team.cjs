// Real desktop acceptance: caller has already checked that this is a clean, disposable CI
// account. A preselected disposable project represents the normal "open last project" path.
const assert=require('node:assert/strict')
const fs=require('node:fs/promises'),os=require('node:os'),path=require('node:path')
const ids=['rainbow-dash','twilight-sparkle','rarity','fluttershy','pinkie-pie','applejack','sunset-shimmer','starlight-glimmer','princess-celestia','princess-luna','princess-cadance']
const lead='princess-celestia'
module.exports=function teamFixture(){
 const seen=new Set(),roles=[],textOf=(w,r)=>w.messages.filter(m=>m.role===r).map(m=>typeof m.content==='string'?m.content:JSON.stringify(m.content)).join('\n')
 let project,armed=false,lastError,providerCalls=0
 return {
  answer(w){
   if(!armed)return null
   providerCalls++
   const system=textOf(w,'system'),prompt=textOf(w,'user')
   const id=ids.find(i=>system.includes('Your team member ID: '+i))
   // The pinned core can make auxiliary requests that have no speaker; they cannot count as a persona.
   if(!id)return 'No auxiliary findings.'
   if(!system.includes('Team coordinator ID: '+lead)||ids.some(m=>!system.includes(m))||w.model!=='fixture-chat') lastError='Wrong coordinator, roster or shared model.'
   if(w.tools?.some(t=>['spawn_agents','team_message','agents_status'].includes(t.function.name)))lastError='Unexpected team-management capability.'
   if(!seen.has(id)) {seen.add(id);roles.push(id)}
   if(id===lead&&seen.size>1&&ids.some(m=>m!==lead&&!prompt.includes('Note-'+m+'-043')))lastError='Lead did not receive all specialist reports.'
   if(id===lead&&seen.size===1)return JSON.stringify({kind:'review',requirements:[{quote:'design concept',check:'Describe a coherent design.'}]})
   return id===lead&&seen.size===ids.length?'NATIVE_TEAM_FINAL_043':'Note-'+id+'-043'
  },
  async prepare(base){
   assert.equal(process.platform,'win32');assert.equal(process.env.GITHUB_ACTIONS,'true');assert.equal(process.env.CANTERLOT_DISPOSABLE_USER,'1')
   project=await fs.mkdtemp(path.join(os.tmpdir(),'cs-team-ui-'));const config=path.join(base,'studio-v1.json')
   // The other window is idle, with no pending turn or settings dialog.
   const before=JSON.parse(await fs.readFile(config,'utf8'));assert.equal(before.LastWorkspace,null);before.LastWorkspace=project
   const stage=config+'.team-test';await fs.writeFile(stage,JSON.stringify(before),{flag:'wx'});await fs.rename(stage,config)
  },
  async exercise(page,waitFor){
   await page.locator('.project').getByText(path.basename(project),{exact:true}).waitFor();armed=true
   await page.getByRole('button',{name:'Субагенты',exact:true}).click()
   const selector=page.getByRole('dialog',{name:'Команда проекта'});await selector.waitFor()
   await selector.getByRole('button',{name:'Выбрать всех'}).click()
   assert.equal(await selector.getByRole('checkbox',{checked:true}).count(),11)
   await selector.getByRole('button',{name:'Включить команду'}).click();await selector.waitFor({state:'hidden'})
   const send=page.getByRole('button',{name:'Отправить',exact:true}),input=page.locator('.inputbar__textarea')
   const prompt='Describe a design concept for the selected project.'
   await input.fill(prompt);await send.click()
   const approval=page.getByRole('dialog',{name:'Запустить выбранную команду?'});await approval.waitFor()
   assert.equal(providerCalls,0,'Provider was contacted before team consent')
   await approval.getByRole('button',{name:'Отклонить'}).click();await approval.waitFor({state:'hidden'})
   await waitFor(()=>send.isVisible(),'initial unapproved team turn finalized');assert.equal(providerCalls,0,'Declined team was dispatched')
   await input.fill(prompt);await send.click();await approval.waitFor()
   await approval.getByRole('button',{name:'Разрешить'}).click()
   await waitFor(async()=>{if(lastError)throw Error(lastError);return seen.size===ids.length&&await page.getByText('NATIVE_TEAM_FINAL_043',{exact:false}).count()&&await send.isVisible()},'native team run: all 11 members and final handoff',90000)
   assert.equal(lastError,undefined);assert.equal(roles[0],lead);assert.deepEqual([...seen].sort(),[...ids].sort())
   console.log('PASS native Windows: selected all 11, confirmed before first call, shared chosen local model, 11 distinct system identities on wire, specialist reports reached Celestia and final reply reached chat.')
  },
  async close(){if(project)await fs.rm(project,{recursive:true,force:true})}
 }
}
