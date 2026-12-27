import {useEffect,useRef,useState} from 'react'
import {CloseIcon,DatabaseIcon,DownloadIcon,GearIcon,GlobeIcon,PlugIcon,UserIcon,TrashIcon} from './Icons'

const tabs=[
 ['Приложение','general','Общие',GearIcon],
 ['Приложение','personal','Персонализация',UserIcon],
 ['Приложение','memory','Память',DatabaseIcon],
 ['Подключения','models','Модели',PlugIcon],
 ['Подключения','search','Веб-поиск',GlobeIcon],
 ['Приложение','updates','Обновления',DownloadIcon]
] as const
const labels={dark:'Тёмная',light:'Светлая',system:'Системная'}
export function useAppearance(){
 const [theme,setTheme]=useState(()=>{try{const t=localStorage.getItem('cs.theme');return t&&Object.hasOwn(labels,t)?t:'dark'}catch{return 'dark'}})
 useEffect(()=>{
  const media=window.matchMedia('(prefers-color-scheme: dark)')
  const apply=()=>document.documentElement.dataset.theme=theme==='system'?(media.matches?'dark':'light'):theme
  apply();try{localStorage.setItem('cs.theme',theme)}catch{}
  media.addEventListener('change',apply);return()=>media.removeEventListener('change',apply)
 },[theme])
 return [theme,setTheme] as const
}
function Row({title,children,note,...props}){
 return <div className="pref-row" {...props}><div><strong>{title}</strong>{note&&<small>{note}</small>}</div>{children}</div>
}
function Toggle({title,note,on,change}){
 return <Row title={title} note={note}><button role="switch" aria-label={title} aria-checked={!!on} className="pref-toggle" onClick={()=>change(!on)}><i/></button></Row>
}
export function SearchSettings({search:s={},call}){
 const [key,secret]=useState(''),[choose,set]=useState(''),[pending,arm]=useState('')
 const source=choose||(s.nativeAvailable?'native':'brave'), native=source==='native'
 const unsupported=s.canVerify===false
 const probe=s.probe||'IANA example domains'
 useEffect(()=>{arm('');secret('');set(s.nativeAvailable&&s.provider===s.nativeLabel?'native':s.provider==='Brave Search'?'brave':'')},[s])
 if(unsupported)return <p className="pref-intro">В режиме подписки поиском управляет официальный CLI. Для поиска из Canterlot выберите модель по API или локальную.</p>
 return <><p className="pref-intro">Включайте поиск для отдельных сообщений. Ключ модели и ключ отдельного поиска не смешиваются.</p>
  <div className="pref-card"><Row title={s.verified?'Поиск готов':'Поиск выключен'} note={s.verified?s.provider:'Сначала проверьте реальный ответ сервиса.'}/>
   <label className="pref-field">Сервис поиска<select value={source} onChange={e=>{set(e.target.value);secret('');arm('')}}>
    {s.nativeAvailable&&<option value="native">{s.nativeLabel||'Провайдер модели'} · ключ модели</option>}<option value="brave">Brave Search · отдельный ключ</option></select></label>
   {!native&&<label className="pref-field">Ключ Brave Search<input aria-label="Ключ Brave Search" type="password" autoComplete="new-password" value={key} placeholder={s.separateSaved?'Ключ сохранён в Windows':'Введите ключ сервиса'} onChange={e=>{secret(e.target.value);arm('')}}/></label>}
   <small>{native?'Используется сохранённый ключ модели. Провайдер получает только поисковую фразу, может уточнить её и списать плату.':'Ваш запрос поиска отправляется в Brave, ответы продолжает писать выбранная модель.'}</small>
   <small>Проверочный запрос: «{probe}». До его отправки потребуется подтверждение. Возможен расход лимита API.</small>
   <button className="pref-action" disabled={native?!s.canVerify:!key.trim()&&!s.separateSaved} onClick={()=>{call('searchVerify',{provider:source,...(!native&&key?{key}:{})});secret('')}}>Проверить подключение</button>
   {((native&&s.verified&&s.provider===s.nativeLabel)||(!native&&s.separateSaved))&&<button className="pref-action" onClick={()=>{if(pending==='forget'){call('searchForget',{provider:source});arm('')}else arm('forget')}}>{pending==='forget'?'Подтвердить отключение':native?'Отключить проверенный поиск':'Удалить ключ поиска'}</button>}</div></>
}
export function StudioPreferences({section,navigate,onClose,theme,setTheme,memory,search,call,openModels,profile,update,error}){
 const [personal,edit]=useState(memory?.personalization||''),[note,setNote]=useState(''),[target,remove]=useState(''), [editId,setEditId]=useState('')
 useEffect(()=>{edit(memory?.personalization||'')},[memory?.personalization])
 const modal=useRef(null)
 useEffect(()=>{const el=modal.current, prior=document.activeElement;el.showModal();return()=>{el.close();if(prior instanceof HTMLElement)prior.focus()}},[])
 const save=patch=>call('memorySave',{enabled:!!memory?.enabled,recall:!!memory?.recall,personalization:memory?.personalization||'',...patch})
 const title=tabs.find(t=>t[1]===section)?.[2]||'Общие'
 return <dialog className="studio-preferences" ref={modal} aria-labelledby="prefs-title" onCancel={e=>{e.preventDefault();onClose()}} onClick={e=>{if(e.target===e.currentTarget){const r=e.currentTarget.getBoundingClientRect();if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom)onClose()}}}>
  <header><h2 id="prefs-title">Настройки</h2><button className="icon-btn" onClick={onClose} aria-label="Закрыть настройки"><CloseIcon size={18}/></button></header>
  <div className="pref-layout"><nav aria-label="Разделы настроек">{['Приложение','Подключения'].map(group=><div key={group}><small>{group}</small>{tabs.filter(t=>t[0]===group).map(([,id,label,Icon])=><button key={id} aria-current={section===id?'page':undefined} onClick={()=>navigate(id)}><Icon size={17}/>{label}</button>)}</div>)}</nav>
  <section className="pref-content" key={section}><h3>{title}</h3>
  {section==='general'&&<><p className="pref-intro">Ваше рабочее пространство на этом компьютере.</p><div className="pref-card"><strong>Тема оформления</strong><div className="pref-segments">{['light','dark','system'].map(t=><button key={t} aria-pressed={theme===t} onClick={()=>setTheme(t)}>{labels[t]}</button>)}</div><small>Системная тема следует настройкам Windows.</small></div><div className="pref-card"><Row title="Чат без проекта" note="Для разговора не нужно открывать папку с кодом."><button className="pref-action" onClick={()=>{onClose();call('chatHome')}}>Перейти в чат</button></Row></div></>}
  {section==='personal'&&<><p className="pref-intro">Задайте стиль работы помощника, не меняя выбранную модель.</p><div className="pref-card"><label className="pref-field">Ваши предпочтения<textarea value={personal} maxLength={600} rows={4} placeholder="Например: отвечай по-русски и показывай только изменённый код" onChange={e=>edit(e.target.value)}/></label><small>Предпочтения могут передаваться модели. Не вводите ключи и пароли.</small><button className="pref-primary" disabled={personal===(memory?.personalization||'')} onClick={()=>save({personalization:personal})}>Сохранить предпочтения</button></div></>}
  {section==='memory'&&<><p className="pref-intro">История текущего диалога сохраняется и без памяти между чатами.</p><div className="pref-card"><Toggle title="Память помощника" note="Использовать ваши заметки для этой папки, модели и помощника." on={memory?.enabled} change={enabled=>save({enabled})}/><Toggle title="Контекст из других чатов" note="По запросу: вы увидите точные отрывки до отправки модели." on={memory?.enabled&&memory?.recall} change={recall=>save({recall,...(recall?{enabled:true}:{})})}/></div>
  <div className="pref-card"><strong>Мои заметки</strong>{(memory?.entries||[]).map(e=><div className="pref-note" key={e.id}><button title="Редактировать заметку" onClick={()=>{setNote(e.text);setEditId(e.id)}}>{e.text}</button><button className="pref-action" aria-label={target===e.id?'Подтвердить удаление':'Удалить заметку'} onClick={()=>{if(target!==e.id){remove(e.id);return}call('memoryDelete',{id:e.id});remove('')}}>{target===e.id?'Удалить?':<TrashIcon size={15}/>}</button></div>)}<label className="pref-field">{editId?'Изменить заметку':'Добавить заметку'}<input value={note} maxLength={300} onChange={e=>setNote(e.target.value)} placeholder="Что стоит запомнить?"/></label><div className="pref-inline"><button className="pref-primary" disabled={!note.trim()} onClick={()=>{call('memoryPut',{...(editId?{id:editId}:{}),text:note.trim()});setNote('');setEditId('')}}>Сохранить заметку</button>{editId&&<button onClick={()=>{setEditId('');setNote('')}}>Отмена</button>}</div></div></>}
  {section==='models'&&<><p className="pref-intro">Подключение для помощника {profile.name}. Меню модели также доступно рядом с полем сообщения.</p><div className="pref-card"><Row title="Сейчас выбрана" note={profile.model||'Модель не выбрана'}/>{[['Локально','Локальные модели','Найти модели в запущенных сервисах на ПК.'],['API','Модели по API','Использовать ключ своего провайдера.'],['Подписки','Подписки','Подключить официальный CLI.']].map(([group,label,note])=><button key={group} className="pref-link" onClick={()=>openModels(group)}><span><strong>{label}</strong><small>{note}</small></span><span aria-hidden="true">›</span></button>)}</div></>}
  {section==='search'&&<SearchSettings search={search} call={call}/>}
  {section==='updates'&&<><p className="pref-intro">Обновления стабильной версии с GitHub.</p><div className="pref-card"><Row title={update?.current?'Установлена '+update.current:'Canterlot Studio'} note={update?.message||(update?.status==='current'?'Установлена последняя стабильная версия.':update?.status==='available'?'Доступна версия '+update.version:'Проверить доступность новой версии можно вручную.')}/><div className="pref-inline"><button className="pref-action" disabled={['checking','installing'].includes(update?.status)} onClick={()=>call('update_check')}>{update?.status==='checking'?'Проверяю…':'Проверить обновления'}</button>{update?.status==='available'&&<button className="pref-primary" onClick={()=>call('update_install')}>Установить {update.version}</button>}</div></div></>}
  {error&&<p role="alert" className="problem">{error}</p>}
  </section></div></dialog>
}
