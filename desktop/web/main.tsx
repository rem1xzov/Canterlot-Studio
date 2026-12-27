import {useEffect,useRef,useState} from 'react'
import {createRoot} from 'react-dom/client'
import {marked} from 'marked'
import DOMPurify from 'dompurify'
import {ChatLayout} from './components/ChatLayout'
import {BottomSheet} from './components/BottomSheet'
import {StudioPreferences,useAppearance} from './components/StudioPreferences'
import {AttachmentSheet,LocalCatalog} from './components/ComposerTools'
import {MicIcon,CloseIcon,DownloadIcon} from './components/Icons'
import {TeamPicker,TeamTrigger,TeamTimeline,addTeamEvent,finishTeamRun,leaderOf} from './components/Subagents'
import {WebSearch} from './components/WebSearch'
import {MenuLinesIcon,SearchIcon,PlusIcon,FolderIcon,GearIcon,ChevronDownIcon,CheckIcon,StopIcon,SendIcon,GlobeIcon,CopyIcon} from './components/Icons'
import {installMotionVars} from './motion/motionConfig'
installMotionVars()
const bridge=window.chrome.webview
const call=(action,data={})=>bridge.postMessage({action,...data})
function Face({i,size=34}){
 return <span className="portrait" style={{width:size,height:size,backgroundSize:(984*size/240)+'px auto',backgroundPosition:-(11+i%4*240)*size/240+'px '+(-(4+Math.floor(i/4)*278)*size/240)+'px'}}/>
}
function Answer({text,sources=[]}){
 const html=DOMPurify.sanitize(marked.parse(text,{async:false}),{ALLOWED_TAGS:['h1','h2','h3','h4','p','em','strong','del','ol','ul','li','pre','code','table','thead','tbody','th','tr','td','br','blockquote','hr','a'],ALLOWED_ATTR:['href'],ALLOW_DATA_ATTR:false,ALLOW_ARIA_ATTR:false,RETURN_DOM_FRAGMENT:true})
 const allowed=new Set(sources.map(src=>src.url));for(const a of html.querySelectorAll('a'))if(!allowed.has(a.getAttribute('href')))a.replaceWith(...a.childNodes)
 const container=document.createElement('div');container.append(html)
 return <div className="answer" onClick={e=>{const a=e.target.closest?.('a');if(a){e.preventDefault();const url=a.getAttribute('href');if(allowed.has(url))call('openSearchSource',{url})}}} onAuxClick={e=>{if(e.target.closest?.('a'))e.preventDefault()}} dangerouslySetInnerHTML={{__html:container.innerHTML}}/>
}
const groups=['Локально','API','Подписки']
const hints={
 'LM Studio':'Загрузите модель в LM Studio и запустите Local Server.',
 Ollama:'Запустите Ollama с установленной моделью.',
 'llama.cpp':'Запустите llama-server с нужной моделью. При необходимости измените порт.',
 OpenAI:'Ключ OpenAI API нужен даже для списка моделей. Вход по Plus и Pro находится в разделе «Подписки».',
 OpenRouter:'Каталог общедоступен. Для отправки сообщений нужен ключ OpenRouter.',
 Anthropic:'Для Claude нужен ключ Anthropic API. Используется совместимый интерфейс Chat Completions.',
 'Google AI':'Используйте ключ Gemini API из Google AI Studio.',
 OpenCode:'Используйте ключ OpenCode Console. Нужна модель с поддержкой инструментов.',
 'OpenCode Go':'Используйте ключ тарифа OpenCode Go.'
}
function Studio(){
 const [s,set]=useState(null), [panel,show]=useState(''), [wide,toggle]=useState(true),[filter,search]=useState('')
 const [text,write]=useState(''), [web,setWeb]=useState(false),[busy,run]=useState(false),[stream,chunk]=useState(''),[question,ask]=useState('')
 const [status,notify]=useState(''),[error,fail]=useState(''),[review,request]=useState(null)
 const [endpoint,url]=useState(''),[model,choose]=useState(''),[key,secret]=useState(''),[ids,found]=useState([]),[checking,check]=useState(false),[forget,remove]=useState(false)
 const [group,tab]=useState('API'),[query,filterModels]=useState(''),[notice,info]=useState('')
 const [section,navigate]=useState('general'),[theme,setTheme]=useAppearance(),[update,setUpdate]=useState(null)
 const [searchSources,setSources]=useState([]),[searchOffer,offerSearch]=useState(false),[services,local]=useState(null),[scanning,scan]=useState(false),[advanced,more]=useState(false)
 const [attachments,attach]=useState([]),[mic,listen]=useState({state:'idle'}), [askMic,requestMic]=useState(false)
 const [teamRun,setTeamRun]=useState(null), teamRunRef=useRef(null)
 function track(t){teamRunRef.current=t;setTeamRun(t)}
 const syncIntent=useRef(''),current=useRef(null),reviewReturn=useRef(false)
 const input=useRef(null), feed=useRef(null), draft=useRef(''), [copied,copy]=useState(-1)
 function close(){show('');secret('');remove(false);fail('');input.current?.focus()}
 useEffect(()=>{
  function receive({data:m}){
   if(m.type==='teamProgress'){
    const next=addTeamEvent(teamRunRef.current,m);if(next!==teamRunRef.current){track(next);notify('')}
   }else if(m.type==='teamFinished'){
    const t=teamRunRef.current
    if(t&&t.id===m.runId&&!t.end&&typeof m.complete==='boolean')track({...t,end:m.complete?'done':'partial'})
   }else if(m.type==='event'){
    if(m.kind==='delta')chunk(v=>v+m.value)
    else notify(m.value)
   }else if(m.type==='state'){
    const was=current.current, intent=syncIntent.current;syncIntent.current='';current.current=m
    const changed=!was||was.root!==m.root||was.index!==m.index||was.session!==m.session||was.profiles[was.index].endpoint!==m.profiles[m.index].endpoint||was.profiles[was.index].model!==m.profiles[m.index].model
    const teamChanged=JSON.stringify(was?.teamIds||[])!==JSON.stringify(m.teamIds||[])
    if(changed||teamChanged){setSources([]);track(null)}else if(teamRunRef.current&&!teamRunRef.current.end)track(finishTeamRun(teamRunRef.current))
    if(teamChanged)setWeb(false)
    if(changed||!m.search?.verified)setWeb(false)
    if(intent==='modelSave')offerSearch(!!m.search?.nativeAvailable&&!m.search?.verified)
    else if(!m.search?.nativeAvailable||m.search?.verified||m.index!==was?.index)offerSearch(false)
    set(m);if(intent!=='preferences')close();else{fail('');info('')}run(false);check(false);notify('');search('');ask('');chunk('');draft.current=''
   }else if(m.type==='searchState'){
    if(current.current)current.current={...current.current,search:m.search}
    set(old=>({...old,search:m.search}))
    if(!m.search?.verified)setWeb(false)
   }else if(m.type==='searchSources'){
    setSources(old=>{if(m.clear||!m.results?.length)return [];const all=new Map(old.map(src=>[src.url,src]));for(const src of m.results)if(typeof src.url==='string'&&src.url.startsWith('https://'))all.set(src.url,{title:src.title||src.url,url:src.url,excerpt:src.excerpt||'',provider:m.provider});return Array.from(all.values()).slice(0,25)})
   }else if(m.type==='memoryState'){
    set(old=>({...old,memory:m.memory}));fail('')
   }else if(m.type==='localModels'){
    scan(false);local(m.services||[])
   }else if(m.type==='update'){
    setUpdate(m)
   }else if(m.type==='attachments'){
    attach(m.items||[])
   }else if(m.type==='dictation'){
    listen(m);if(m.state==='ready'&&m.text){write(v=>(v+(v&&!/\s$/.test(v)?' ':'')+m.text).slice(0,24000));input.current?.focus()}
    if(m.state==='error')fail(m.message||'Не удалось начать запись.')
   }else if(m.type==='needsModel'){
    run(false);ask('');notify('');if(draft.current){write(draft.current);draft.current=''}
    const st=current.current;if(st){const pp=st.profiles[st.index];tab(st.providers.find(v=>v.address===pp.endpoint)?.group||'API');url(pp.endpoint);choose(pp.model);found([]);secret('');remove(false);more(false);info('Выберите модель. Ваше сообщение осталось в поле ввода.');show('models')}
   }else if(m.type==='cancel'){
    check(false);scan(false)
   }else if(m.type==='long'){
    set(old=>({...old,messages:[...old.messages,{role:'user',text:draft.current},{role:'assistant',text:m.result}]}))
    run(false);ask('');chunk('');draft.current='';notify('Ответ превысил лимит локальной истории. Скопируйте его до смены чата.')
   }else if(m.type==='login'){
    info('Завершите вход в окне CLI, затем сохраните подключение.')
   }else if(m.type==='models'){
    check(false);found(m.ids);if(m.ids.length)choose(v=>m.ids.includes(v)?v:m.ids[0])
    else fail('Сервер доступен, но список пуст. Загрузите модель или введите ID вручную.')
   }else if(m.type==='review'){if(syncIntent.current==='preferences'){reviewReturn.current=true;show('')}request(m)}
   else if(m.type==='error'){
    if(teamRunRef.current&&!teamRunRef.current.end)track({...teamRunRef.current,end:'failed'})
    check(false);scan(false);syncIntent.current='';run(false);request(null);fail(m.message);notify('');chunk('');ask('')
    if(draft.current){write(draft.current);draft.current=''}
   }
  }
  bridge.addEventListener('message',receive);call('init')
  return ()=>bridge.removeEventListener('message',receive)
 },[])
 useEffect(()=>{const t=input.current;if(t){t.style.height='auto';t.style.height=Math.min(180,t.scrollHeight)+'px'}},[text,!!s])
 useEffect(()=>{if(feed.current)feed.current.scrollTop=feed.current.scrollHeight},[s,stream,question])
 useEffect(()=>{function keyboard(e){if(!panel&&!review&&!busy&&update?.status!=='installing'&&mic.state!=='recording'&&mic.state!=='processing'&&e.ctrlKey&&e.key==='o'){e.preventDefault();call('open')}}window.addEventListener('keydown',keyboard);return()=>window.removeEventListener('keydown',keyboard)},[panel,review,busy,mic.state,update?.status])
 useEffect(()=>{
  if(panel==='models'&&group==='Локально'){scan(true);local(null);call('discoverLocalModels')}
 },[panel,group])
 useEffect(()=>{
  if(!services||panel!=='models'||group!=='Локально'||advanced)return
  const all=services.flatMap(service=>service.models.map(m=>({url:service.endpoint,id:m.id})))
  if(all.some(m=>m.id===model&&m.url===endpoint))return
  if(all.length===1){url(all[0].url);choose(all[0].id)}
 },[services,panel,group,advanced])
 const dictating=mic.state==='recording'||mic.state==='processing'
 const blocked=busy||dictating||update?.status==='installing'
 if(!s)return <div className="loading">{error?<div className="problem">{error}</div>:<img src="Wing.svg" width="38"/>}</div>
 const p=s.profiles[s.index], folder=s.root.split(/[\\/]/).pop()||s.root
 const team=s.teamIds||[], leadIndex=s.profiles.findIndex(v=>v.id===leaderOf(team))
 const empty=!s.messages.length&&!busy&&!teamRun
 const providerFor=v=>s.providers.find(a=>a.address===v.trim().replace(/\/+$/,''))
 const selected=providerFor(endpoint), active=providerFor(p.endpoint)
 const saved=selected?.saved||s.saved&&endpoint===p.endpoint
 const cloudDictation=!!s.saved&&['https://api.deepseek.com','https://api.deepseek.com/v1'].includes(p.endpoint.replace(/\/+$/,''))
 const cli=selected?.cli
 const missing=selected?.key&&!key.trim()&&!saved
 const publicList=['OpenRouter','OpenCode','OpenCode Go'].includes(selected?.name)
 function settings(g=active?.group||'API'){const a=active?.group===g?p.endpoint:(s.providers.find(x=>x.group===g)?.address||p.endpoint);tab(g);changeUrl(a);more(false);show('models')}
 function prefs(id='general'){fail('');navigate(id);show('preferences')}
 function prefCall(action,details={}){if(action.startsWith('search'))syncIntent.current='preferences';call(action,details)}
 function toggleWeb(){if(s.search?.verified)setWeb(!web);else prefs('search')}
 function changeUrl(v){url(v);found([]);choose(v===p.endpoint?p.model:'');secret('');fail('');filterModels('');remove(false);info('')}
 function switchGroup(g){
  if(g===group)return
  more(false);tab(g);changeUrl(active?.group===g?p.endpoint:s.providers.find(a=>a.group===g)?.address||'')
 }
 function send(){
  if(!text.trim()||blocked)return
  if(s.modelConfigured===false){settings();info('Выберите модель. Ваше сообщение осталось в поле ввода.');return}
  if(team.length&&attachments.length){fail('Уберите вложения перед отправкой задачи команде.');return}
  track(team.length?{id:null,ids:[...team],events:{},end:null}:null)
  setSources([]);draft.current=text;ask(text);run(true);notify('Подключение к модели…');fail('');call('send',{text,web:!team.length&&!!s.search?.verified&&web,...(team.length?{teamIds:team}:{})});write('')
 }
 function respond(yes){call('confirm',{yes});request(null);if(reviewReturn.current){reviewReturn.current=false;show('preferences')}}
 const hr=new Date().getHours()
 const greeting=hr<5?'Доброй ночи':hr<12?'Доброе утро':hr<18?'Добрый день':'Добрый вечер'
 const messageList=[...s.messages,...(busy?[{role:'user',text:question},...(team.length&&!stream?[]:[{role:'assistant',text:stream}])]:[])]
 const menu=<button className="icon-btn" onClick={()=>toggle(!wide)} aria-label="Боковая панель"><MenuLinesIcon size={20}/></button>
 const profile=<button disabled={blocked} className="person" onClick={()=>show('profiles')}><Face i={s.index} size={28}/>{p.name}<ChevronDownIcon size={14}/></button>
 return <div className="app">
  <aside className={'sidebar '+(wide?'':'sidebar--collapsed')}>
   <div className="sidebar__top">{menu}</div>
   {wide?<><div className="search-pill"><SearchIcon size={16} className="search-pill__icon"/><input type="search" autoComplete="off" placeholder="Поиск чатов" value={filter} onChange={e=>search(e.target.value)}/></div>
    <button className="new-chat" disabled={blocked} onClick={()=>call('new')}><PlusIcon size={16}/>Новый чат</button>
    <div className="chats"><div className="chats__label">{s.chatOnly?'Личные чаты':'Чаты проекта'}</div>
     <ul className="chats__list">{s.sessions.filter(c=>c.title.toLowerCase().includes(filter.toLowerCase())).map(c=><li className="chats__row" key={c.id}>
      <button disabled={blocked} className={'chats__item '+(s.session===c.id?'chats__item--active':'')} onClick={()=>call('select',{session:c.id})}><span className="chats__title">{c.title}</span></button>
     </li>)}</ul>
    </div></>:<button className="icon-btn" disabled={blocked} onClick={()=>call('new')} aria-label="Новый чат"><PlusIcon size={18}/></button>}
   <button className="account-local" disabled={blocked} onClick={()=>prefs()} aria-label="Настройки">
    {wide&&<><img src="Wing.svg" width="30"/><span>Canterlot Studio<small>{active?.cli?active.name:/https?:\/\/(localhost|127\.|\[::1\])/.test(p.endpoint)?'Локальная модель':'Свой API'}</small></span></>}<GearIcon size={17}/>
   </button>
  </aside>
  <main className="main"><div className="main__body"><div className="ide-chat--single chat-drop-target">
   <div className="chat-header chat-header--chat">
    <div className="workspace-nav">{s.chatOnly?<span className="workspace-label">Обычный чат</span>:<button className="chat-home-button" disabled={blocked} onClick={()=>call('chatHome')} title="Перейти в отдельный чат без проекта">Обычный чат</button>}
     <button className="project" disabled={blocked} onClick={()=>call('open')} title={s.chatOnly?'Выбрать папку с проектом · Ctrl+O':s.root||'Ctrl+O'}><FolderIcon size={16}/><span>{s.chatOnly?'Выбрать проект':folder||'Выбрать проект'}</span><ChevronDownIcon size={13}/></button></div>
    <div className="chat-header__actions"><TeamTrigger ids={team} disabled={blocked} open={()=>show('team')}/>{profile}</div>
   </div>
   {update?.status==='available'&&<div className="upgrade-banner" role="status"><DownloadIcon size={17}/><span>Доступна версия <strong>{update.version}</strong>{update.message&&<small>{update.message}</small>}</span><button disabled={blocked} className="pref-action" onClick={()=>call('update_install')}>Обновить и перезапустить</button></div>}
   {['installing','error'].includes(update?.status)&&<div className="upgrade-status" role="status">{update.message}</div>}
   <ChatLayout empty={empty} hero={<div className="chat-hero-row"><img src="Wing.svg" width="36"/><span className="chat-hero-greeting">{greeting}</span></div>}
    feed={<div className="feed" ref={feed}>{messageList.map((m,i)=>m.role==='user'?
     <div key={i} className="w-full max-w-3xl mx-auto my-4 flex flex-col items-end px-2 msg-enter"><div className="user-bubble chat-surface rounded-2xl px-4 py-2.5 w-fit max-w-[85%] whitespace-pre-wrap">{m.text}</div></div>:
     <div key={i} className="w-full max-w-3xl mx-auto my-6 px-2 msg-enter"><div className="by"><Face i={leadIndex<0?s.index:leadIndex} size={24}/>{leadIndex<0?p.name:s.profiles[leadIndex].name}{team.length>0&&<small>Команда · {team.length}</small>}</div>
      <Answer text={m.text} sources={i===messageList.length-1?searchSources:[]}/>{m.text&&<button className="icon-btn" aria-label="Копировать" onClick={async()=>{await navigator.clipboard.writeText(m.text);copy(i);setTimeout(()=>copy(-1),1400)}}>{copied===i?<CheckIcon size={15}/>:<CopyIcon size={15}/>}</button>}
     </div>)}{teamRun&&<TeamTimeline key={teamRun.id||'pending'} profiles={s.profiles} run={teamRun} Face={Face}/>} {searchSources.length>0&&<section aria-label="Источники последнего запроса" className="search-sources"><strong><GlobeIcon size={16}/>Источники последнего запроса</strong><small>Ссылки, возвращённые поисковым сервисом; внешняя страница открывается только по нажатию.</small><ol>{searchSources.map((src,i)=><li key={src.url}><button className="search-source-button" onClick={()=>call('openSearchSource',{url:src.url})}><span>{i+1}.</span> <b>{src.title}</b><small>{src.url}</small></button>{src.excerpt&&<p>{src.excerpt}</p>}<small>{src.provider}</small></li>)}</ol></section>}</div>}
    options={!team.length&&!active?.cli&&!blocked&&<div className="chat-options"><WebSearch search={web} onSearch={toggleWeb}/></div>}
    composer={<div className="inputbar-wrap">
     {(status||(!panel&&error))&&<div className={error?'problem':'activity'} role="status">{error||status}</div>}
     {searchOffer&&!team.length&&<div className="search-offer"><GlobeIcon size={16}/><span>Ключ {s.search?.nativeLabel||'модели'} уже есть. Подключить веб-поиск этим же ключом?</span><button className="pref-action" disabled={blocked} onClick={()=>{offerSearch(false);fail('');call('searchVerify',{provider:'native'})}}>Проверить поиск</button><button className="icon-btn" aria-label="Скрыть предложение поиска" onClick={()=>offerSearch(false)}><CloseIcon size={14}/></button></div>}
     {attachments.length>0&&<div className="staged-files">{attachments.map(a=><div key={a.id}>{typeof a.preview==='string'&&a.preview.startsWith('data:image/jpeg;base64,')&&<img src={a.preview} alt={a.name}/>}<span>{a.name}</span><button disabled={blocked} onClick={()=>call('removeAttachment',{id:a.id})} aria-label={'Убрать '+a.name}><CloseIcon size={13}/></button></div>)}</div>}
     {dictating&&<div className="recording-status" role="status"><i/>{mic.state==='recording'?(mic.message||'Идёт запись · микрофон включён'):'Распознаю речь…'} <button onClick={()=>call('micCancel')}>Отменить запись</button></div>}
     <div className={'inputbar '+(text.includes('\n')||text.length>70?'inputbar--expanded':'')}><div className="inputbar__row">
      <button className="icon-btn attach-btn" aria-label="Добавить файлы" title={team.length?'Вложения доступны в одиночном режиме':'Добавить файлы'} disabled={blocked||team.length>0} onClick={()=>show('attachments')}><PlusIcon size={20}/></button>
      <textarea className="inputbar__textarea" autoFocus ref={input} rows={1} placeholder={team.length?'Задача для команды...':'Сообщение...'} spellCheck={false} maxLength={24000} value={text} onChange={e=>write(e.target.value)}
       onKeyDown={e=>{if(e.key==='Enter'&&!e.shiftKey&&!e.nativeEvent.isComposing){e.preventDefault();send()}}}/>
      <div className="modelpicker"><button disabled={blocked} className="modelpicker__trigger" onClick={()=>settings()}><span className="modelpicker__label-short">{s.modelConfigured===false?'Выбрать модель':p.model}</span><span className="chevron"><ChevronDownIcon size={14}/></span></button></div>
      {!empty&&!team.length&&!active?.cli&&<button className="icon-btn" style={{color:web?'var(--accent)':'var(--muted)'}} disabled={blocked} aria-pressed={web} aria-label="Веб-поиск" onClick={toggleWeb}><GlobeIcon size={17}/></button>}
      <button className={'icon-btn studio-mic '+(dictating?'on':'')} disabled={busy||mic.state==='processing'||update?.status==='installing'} aria-label={dictating?'Закончить запись':'Записать голос'} aria-pressed={dictating} title={dictating?'Закончить запись':'Записать голос'} onClick={()=>mic.state==='recording'?call('micStop'):requestMic(true)}>{dictating?<StopIcon size={18}/>:<MicIcon size={18}/>}</button>
      {busy?<button className="send-btn send-btn--stop" onClick={()=>call('stop')} aria-label="Остановить"><StopIcon size={18}/></button>:<button className="send-btn" title="Отправить" onClick={send} disabled={!text.trim()||blocked} aria-label="Отправить"><span className="send-btn__icon send-btn__icon--on"><SendIcon size={16}/></span></button>}
     </div></div>
    </div>}/>
  </div></div></main>
  {panel==='team'&&<TeamPicker profiles={s.profiles} active={team} model={s.modelConfigured===false?'':p.model} chatOnly={s.chatOnly} cli={active?.cli} hasFiles={attachments.length>0} close={close} chooseProject={()=>{close();call('open')}} chooseModel={()=>{close();settings()}} apply={ids=>{close();call('setTeam',{teamIds:ids})}} Face={Face}/>}
  {panel==='preferences'&&<StudioPreferences section={section} navigate={navigate} onClose={close} theme={theme} setTheme={setTheme} memory={s.memory} search={s.search} call={prefCall} openModels={settings} profile={p} update={update} error={error}/>}
  <AttachmentSheet open={panel==='attachments'} close={close} pick={kind=>call('pickAttachment',{kind})}/>
  <BottomSheet appearance="picker" open={askMic} title="Записать голос?" onClose={()=>requestMic(false)}>
   <div className="connection"><p>После записи текст появится в черновике. Его можно изменить или удалить, не отправляя сообщение.</p>
    <div className="pref-card"><strong>Диктовка Windows</strong><small>Без интернета. Требуется установленный в Windows пакет распознавания речи.</small>
     <button className="pref-primary" onClick={()=>{requestMic(false);fail('');call('micStart')}}>Начать запись</button></div>
    {cloudDictation&&<div className="pref-card"><strong>Диктовка DeepSeek</strong><small>Русский и другие языки. Распознавание отдельно оплачивается по тарифу API. После записи приложение спросит, отправлять ли звук в DeepSeek.</small>
     <button className="pref-action" onClick={()=>{requestMic(false);fail('');call('micStart',{mode:'deepseek'})}}>Записать для DeepSeek</button></div>}
    <div className="actions"><button onClick={()=>requestMic(false)}>Отмена</button></div></div>
  </BottomSheet>
  <BottomSheet appearance="picker" open={panel==='profiles'} title="Помощник" onClose={close}>
   <div className="roster">{s.profiles.map((a,i)=><button key={a.id} className="modelpicker__item" onClick={()=>call('profile',{index:i})}>
    <Face i={i} size={46}/><span><strong>{a.name}</strong><small>{a.role}</small></span>{i===s.index&&<CheckIcon size={16}/>}
   </button>)}</div>
  </BottomSheet>
  <BottomSheet appearance="picker" open={panel==='models'} title="Подключение модели" onClose={()=>{if(!checking)close()}}>
   <div className="connection">
    <div className="by"><Face i={s.index} size={36}/><div>{p.name}<small>{p.role}</small></div></div>
    <div className="provider-tabs">{groups.map(g=><button key={g} aria-pressed={group===g} disabled={checking} onClick={()=>switchGroup(g)}>{g}</button>)}</div>
    {notice&&<p className="pref-intro" role="status">{notice}</p>}
    {group==='Локально'&&<><LocalCatalog services={services} loading={scanning} refresh={()=>{scan(true);call('discoverLocalModels')}} endpoint={endpoint} model={model} select={(ep,id)=>{changeUrl(ep);choose(id)}}/><button className="local-advanced" aria-expanded={advanced} onClick={()=>more(!advanced)}>{advanced?'Скрыть ручное подключение':'Указать другой адрес вручную'}</button></>}
    {(group!=='Локально'||advanced)&&<><div className="sources">{s.providers.filter(a=>a.group===group).map(a=><button key={a.name} disabled={checking} className={'chat-chip '+(selected===a?'chat-chip--on':'')} onClick={()=>{if(selected!==a)changeUrl(a.address)}}>{a.name}</button>)}</div>
    {cli?<div className="cli-help">
     <strong>{cli==='codex'?'Codex CLI':cli==='grok'?'Grok Build':'GitHub Copilot CLI'} · {selected.installed?'найден':'не найден'}</strong>
     <p>{selected.installed?'Войдите через официальный CLI или используйте уже активный вход.':'Установите официальный CLI для Windows, добавьте '+cli+'.exe в PATH и перезапустите Canterlot.'}</p>
     <p>Команда для входа в терминале — <code>{cli} login</code>. Доступ зависит от тарифа и региона.</p>
     <p>Ответы даёт внешний CLI. Для анализа он может читать проект. Запись через инструменты Canterlot и веб-поиск в этом режиме недоступны.</p>
     {selected.installed&&<button className="chat-chip" onClick={()=>call('login',{endpoint})}>Войти через {cli}</button>}

    </div>:<>
     <label>Адрес API<input disabled={checking} type="url" autoComplete="off" value={endpoint} onChange={e=>changeUrl(e.target.value)} placeholder="https://…/v1"/></label>
     <label>API-ключ<input disabled={checking} type="password" autoComplete="new-password" value={key} onChange={e=>{secret(e.target.value);fail('');found([])}} placeholder={saved?'Сохранён в Windows':selected?.key?'Введите ключ '+selected.name:'Для локального сервера можно оставить пустым'}/></label>
     {saved&&<button disabled={checking} className="forget" onClick={()=>forget?call('forget',{endpoint}):remove(true)}>{forget?'Подтвердить удаление ключа':'Удалить сохранённый ключ'}</button>}
     <small>{hints[selected?.name]||'Укажите адрес OpenAI-совместимого API и ключ выбранного провайдера.'}</small>
     <label>ID модели<div className="modelrow"><input disabled={checking} value={model} placeholder="Введите ID или загрузите список" onChange={e=>choose(e.target.value)}/><button className="chat-chip" disabled={checking||!endpoint||missing&&!publicList} onClick={()=>{fail('');check(true);filterModels('');call('models',{endpoint,key})}}>{checking?'Проверяю…':'Получить модели'}</button></div></label>
     {!!ids.length&&<><small>Доступно моделей — {ids.length}</small>{ids.length>8&&<input placeholder="Поиск по моделям" value={query} onChange={e=>filterModels(e.target.value)}/>}<div className="model-list">{ids.filter(id=>id.toLowerCase().includes(query.toLowerCase())).map(id=><button key={id} onClick={()=>choose(id)} className="modelpicker__item">{id}{model===id&&<CheckIcon size={15}/>}</button>)}</div></>}
    </>}</>}
    {error&&<div className="problem">{error}</div>}
    <div className="actions"><button disabled={checking} onClick={close}>Отмена</button><button className="commit" disabled={checking||(group==='Локально'&&!advanced&&!services?.some(s=>s.endpoint===endpoint&&s.models.some(m=>m.id===model)))||(cli?!selected.installed:!model.trim()||!endpoint.trim()||missing)} onClick={()=>{syncIntent.current='modelSave';call('save',{endpoint,model,key})}}>Сохранить</button></div>
   </div>
  </BottomSheet>
  <BottomSheet open={!!review} title={review?.title} onClose={()=>respond(false)}><div className="connection"><pre>{review?.details}</pre><div className="actions"><button onClick={()=>respond(false)}>Отклонить</button><button className="commit" onClick={()=>respond(true)}>Разрешить</button></div></div></BottomSheet>
 </div>
}
createRoot(document.getElementById('root')).render(<Studio/>)
