import {useEffect,useRef,useState} from 'react'
import {CheckIcon,ChevronDownIcon,CloseIcon,ShareIcon} from './Icons'

const CELESTIA='princess-celestia'
const roleTitle={plan:'План',work:'Свой участок',recover:'Восстановление',recheck:'Повторная проверка',synthesis:'Итог'}
const statusTitle={queued:'В очереди',running:'Работает',done:'Готово',failed:'Ошибка',cancelled:'Остановлено',skipped:'Пропущено'}
export const leaderOf=(members:string[])=>members.includes(CELESTIA)?CELESTIA:members[0]
export function TeamTrigger({ids,disabled,open}){
 return <button type="button" className="team-trigger" aria-label="Субагенты" aria-haspopup="dialog" disabled={disabled} onClick={open} data-enabled={!!ids.length}>
  <ShareIcon size={15}/><span>Субагенты</span>{ids.length>0&&<b>{ids.length}</b>}<ChevronDownIcon size={12}/>
 </button>
}
export function TeamPicker({profiles,active,model,chatOnly,cli,hasFiles,close,chooseProject,chooseModel,apply,Face}){
 // A draft is intentionally confined to the open dialog. If cancelled, not even a mode switch is sent.
 const [ids,set]=useState<string[]>(active.includes(CELESTIA)?active:[CELESTIA,...active])
 const modal=useRef<HTMLDialogElement>(null), lead=leaderOf(ids), leadName=profiles.find(p=>p.id===lead)?.name
 const blocked=chatOnly||cli||hasFiles||!model, available=!blocked&&ids.length>0
 useEffect(()=>{const el=modal.current!,prev=document.activeElement;el.showModal();return()=>{el.close();if(prev instanceof HTMLElement)prev.focus()}},[])
 function toggle(id){if(id===CELESTIA)return;set(prev=>prev.includes(id)?prev.filter(x=>x!==id):[...prev,id].slice(0,11))}
 return <dialog className="team-picker" ref={modal} aria-labelledby="team-title" onCancel={e=>{e.preventDefault();close()}} onClick={e=>{if(e.currentTarget!==e.target)return;const b=e.currentTarget.getBoundingClientRect();if(e.clientX<b.left||e.clientX>b.right||e.clientY<b.top||e.clientY>b.bottom)close()}}>
  <header><div><span className="team-eyebrow"><ShareIcon size={14}/>Субагенты</span><h2 id="team-title">Команда проекта</h2></div><button className="icon-btn" aria-label="Закрыть выбор команды" onClick={close}><CloseIcon size={18}/></button></header>
  <div className="team-picker-body"><p className="team-intro">Выбери роли для задачи. У каждого помощника свой участок работы, а ведущая распределит задачи и соберёт итог.</p>
  <div className="team-selection-count"><span>{ids.length} из {profiles.length} выбрано</span><button onClick={()=>set(ids.length===profiles.length?[CELESTIA]:profiles.map(p=>p.id))}>{ids.length===profiles.length?'Оставить Селестию':'Выбрать всех'}</button></div>
  <div role="group" aria-label="Участники команды" className="team-grid">{profiles.map((p,i)=><label className="team-member" key={p.id} data-selected={ids.includes(p.id)}>
   <input type="checkbox" disabled={p.id===CELESTIA} aria-label={p.name} checked={ids.includes(p.id)} onChange={()=>toggle(p.id)}/><Face i={i} size={34}/><span className="team-person"><strong>{p.name}</strong><small>{p.id===CELESTIA?'Ведущая':p.role}</small></span><i aria-hidden="true">{ids.includes(p.id)&&<CheckIcon size={12}/>}</i>
  </label>)}</div></div>
  <footer><div aria-live="polite" className="team-consent-info"><strong>{leadName?'Ведущая: '+leadName:'Состав не выбран'}</strong>
   {blocked?<span>{chatOnly?'Команда работает в выбранной папке, а не в обычном чате.':cli?'Для команды нужна локальная модель или подключение по API.':hasFiles?'Уберите вложения перед включением команды.':'Сначала подключите модель, с которой будет работать команда.'} {(chatOnly||cli||!model)&&<button onClick={chatOnly?chooseProject:chooseModel}>{chatOnly?'Выбрать папку':'Выбрать модель'}</button>}</span>:<span>Одна модель: <b>{model}</b>. {ids.length>0?(ids.length>1?`Плановых этапов: ${ids.length+1}. При необходимости выбранный разработчик или Селестия подхватит запись, а QA перепроверит. Всего не больше 12 этапов. `:'Один этап. '):''}Каждый этап может обращаться к модели несколько раз. При использовании API это расходует баланс.</span>}</div>
   <div className="team-actions">{active.length>0&&<button className="team-disable" onClick={()=>apply([])}>Выключить команду</button>}<button className="pref-action" onClick={close}>Отмена</button><button className="pref-primary" disabled={!available} onClick={()=>apply(ids)}>{active.length?'Применить состав':'Включить команду'}</button></div>
  </footer>
 </dialog>
}
// Only the latest run in the current chat is held by the view. Text is plain React
// text, never privileged HTML/Markdown, and late/unknown run events are dropped.
export function addTeamEvent(run,m){
 if(!run||run.end||typeof m.runId!=='string'||!m.runId||run.id&&m.runId!==run.id||!run.ids.includes(m.personId)||!Object.hasOwn(roleTitle,m.phase)||!Object.hasOwn(statusTitle,m.status))return run
 const key=m.personId+':'+m.phase,prev=run.events[key]
 if(prev&&['done','failed','skipped','cancelled'].includes(prev.status))return run
 return {...run,id:m.runId,events:{...run.events,[key]:{id:m.personId,phase:m.phase,status:m.status,detail:typeof m.detail==='string'?m.detail.slice(0,900):''}}}
}
// A normal native state sync can also follow a partial run. A synced final message
// alone is not proof every specialist finished their assigned stage.
export function finishTeamRun(run){
 const lead=leaderOf(run.ids),complete=(id,phase)=>['done','skipped'].includes(run.events[id+':'+phase]?.status)
 const ok=run.ids.length===1?complete(lead,'work'):complete(lead,'plan')&&complete(lead,'synthesis')&&run.ids.filter(id=>id!==lead).every(id=>complete(id,'work'))
 return {...run,end:ok?'done':'partial'}
}
function memberState(run,id){
 const phases=id===leaderOf(run.ids)&&run.ids.length>1?['plan','synthesis']:['work']
 const steps=phases.map(phase=>run.events[id+':'+phase])
 const issue=steps.find(s=>s&&['failed','cancelled','skipped'].includes(s.status));if(issue)return statusTitle[issue.status]
 if(steps.every(s=>s?.status==='done'))return 'Готово'
 if(run.end)return 'Не завершено'
 if(steps.some(s=>s?.status==='running'))return 'Работает'
 return steps[0]?.status==='done'?'Ожидает итогов':'В очереди'
}
export function TeamTimeline({run,profiles,Face}){
 const [open,setOpen]=useState(true)
 const lead=leaderOf(run.ids), display=[lead,...run.ids.filter(id=>id!==lead)]
 const acts=Object.values(run.events) as {id:string,phase:string,status:string,detail:string}[]
 return <section className="team-track" aria-label="Ход работы команды"><button className="team-track-head" type="button" aria-expanded={open} onClick={()=>setOpen(!open)}><ShareIcon size={15}/><b>Ход работы команды</b><span>{run.end==='failed'?'Прервано':run.end==='partial'?'Частично':run.end==='done'?'Завершено':acts.length===0?'Ожидает подтверждения':'В работе'}</span><ChevronDownIcon size={14}/></button>
  {open&&<div className="team-track-body">{display.map(id=>{const i=profiles.findIndex(p=>p.id===id);if(i<0)return null;const p=profiles[i], stages=acts.filter(a=>a.id===id),latest=stages.at(-1),notes=stages.filter(s=>s.detail&&s.status!=='queued');return <div className="team-log" key={id}><Face i={i} size={25}/><div><div className="team-log-label"><strong>{p.name}</strong><span>{id===leaderOf(run.ids)?'Ведущая':p.role}</span><small data-status={latest?.status||'queued'}>{memberState(run,id)}</small></div>
   {notes.length>0&&<details><summary>Этапы и результат · {notes.length}</summary>{notes.map(n=><div key={n.phase} className="team-note"><b>{roleTitle[n.phase]}</b> {n.detail}</div>)}</details>}</div></div>})}</div>}
 </section>
}
