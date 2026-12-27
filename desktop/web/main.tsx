import {useEffect,useRef,useState} from 'react'
import {createRoot} from 'react-dom/client'
import {marked} from 'marked'
import DOMPurify from 'dompurify'
import {ChatLayout} from './components/ChatLayout'
import {BottomSheet} from './components/BottomSheet'
import {WebSearch} from './components/WebSearch'
import {MenuLinesIcon,SearchIcon,PlusIcon,FolderIcon,GearIcon,ChevronDownIcon,CheckIcon,StopIcon,SendIcon,GlobeIcon,CopyIcon} from './components/Icons'
import {installMotionVars} from './motion/motionConfig'
installMotionVars()
const bridge=window.chrome.webview
const call=(action,data={})=>bridge.postMessage({action,...data})
function Face({i,size=34}){
 return <span className="portrait" style={{width:size,height:size,backgroundSize:(984*size/240)+'px auto',backgroundPosition:-(11+i%4*240)*size/240+'px '+(-(4+Math.floor(i/4)*278)*size/240)+'px'}}/>
}
function Answer({text}){
 const html=DOMPurify.sanitize(marked.parse(text,{async:false}),{ALLOWED_TAGS:['h1','h2','h3','h4','p','em','strong','del','ol','ul','li','pre','code','table','thead','tbody','th','tr','td','br','blockquote','hr'],ALLOWED_ATTR:[]})
 return <div className="answer" dangerouslySetInnerHTML={{__html:html}}/>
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
 const input=useRef(null), feed=useRef(null), draft=useRef(''), [copied,copy]=useState(-1)
 function close(){show('');secret('');remove(false);fail('');input.current?.focus()}
 useEffect(()=>{
  function receive({data:m}){
   if(m.type==='event'){
    if(m.kind==='delta')chunk(v=>v+m.value)
    else notify(m.value)
   }else if(m.type==='state'){
    set(m);close();run(false);check(false);notify('');search('');ask('');chunk('');draft.current=''
   }else if(m.type==='long'){
    set(old=>({...old,messages:[...old.messages,{role:'user',text:draft.current},{role:'assistant',text:m.result}]}))
    run(false);ask('');chunk('');draft.current='';notify('Ответ превысил лимит локальной истории. Скопируйте его до смены чата.')
   }else if(m.type==='login'){
    info('Завершите вход в окне CLI, затем сохраните подключение.')
   }else if(m.type==='models'){
    check(false);found(m.ids);if(m.ids.length)choose(v=>m.ids.includes(v)?v:m.ids[0])
    else fail('Сервер доступен, но список пуст. Загрузите модель или введите ID вручную.')
   }else if(m.type==='review')request(m)
   else if(m.type==='error'){
    check(false);run(false);request(null);fail(m.message);notify('');chunk('');ask('')
    if(draft.current){write(draft.current);draft.current=''}
   }
  }
  bridge.addEventListener('message',receive);call('init')
  return ()=>bridge.removeEventListener('message',receive)
 },[])
 useEffect(()=>{const t=input.current;if(t){t.style.height='auto';t.style.height=Math.min(180,t.scrollHeight)+'px'}},[text,!!s])
 useEffect(()=>{if(feed.current)feed.current.scrollTop=feed.current.scrollHeight},[s,stream,question])
 useEffect(()=>{function keyboard(e){if(!panel&&!review&&!busy&&e.ctrlKey&&e.key==='o'){e.preventDefault();call('open')}}window.addEventListener('keydown',keyboard);return()=>window.removeEventListener('keydown',keyboard)},[panel,review,busy])
 if(!s)return <div className="loading">{error?<div className="problem">{error}</div>:<img src="Wing.svg" width="38"/>}</div>
 const p=s.profiles[s.index], folder=s.root.split(/[\\/]/).pop()||s.root
 const empty=!s.messages.length&&!busy
 const providerFor=v=>s.providers.find(a=>a.address===v.trim().replace(/\/+$/,''))
 const selected=providerFor(endpoint), active=providerFor(p.endpoint)
 const saved=selected?.saved||s.saved&&endpoint===p.endpoint
 const cli=selected?.cli
 const missing=selected?.key&&!key.trim()&&!saved
 const publicList=['OpenRouter','OpenCode','OpenCode Go'].includes(selected?.name)
 function settings(){tab(active?.group||'API');changeUrl(p.endpoint);show('settings')}
 function changeUrl(v){url(v);found([]);choose(v===p.endpoint?p.model:'');secret('');fail('');filterModels('');remove(false);info('')}
 function switchGroup(g){
  if(g===group)return
  tab(g);changeUrl(active?.group===g?p.endpoint:s.providers.find(a=>a.group===g).address)
 }
 function send(){
  if(!text.trim()||busy)return
  if(!s.root){call('open');return}
  draft.current=text;ask(text);run(true);notify('Подключение к модели…');fail('');call('send',{text,web});write('')
 }
 function respond(yes){call('confirm',{yes});request(null)}
 const hr=new Date().getHours()
 const greeting=hr<5?'Доброй ночи':hr<12?'Доброе утро':hr<18?'Добрый день':'Добрый вечер'
 const messageList=[...s.messages,...(busy?[{role:'user',text:question},{role:'assistant',text:stream}]:[])]
 const menu=<button className="icon-btn" onClick={()=>toggle(!wide)} aria-label="Боковая панель"><MenuLinesIcon size={20}/></button>
 const profile=<button disabled={busy} className="person" onClick={()=>show('profiles')}><Face i={s.index} size={28}/>{p.name}<ChevronDownIcon size={14}/></button>
 return <div className="app">
  <aside className={'sidebar '+(wide?'':'sidebar--collapsed')}>
   <div className="sidebar__top">{menu}</div>
   {wide?<><div className="search-pill"><SearchIcon size={16} className="search-pill__icon"/><input type="search" autoComplete="off" placeholder="Поиск чатов" value={filter} onChange={e=>search(e.target.value)}/></div>
    <button className="new-chat" disabled={busy} onClick={()=>call('new')}><PlusIcon size={16}/>Новый чат</button>
    <div className="chats"><div className="chats__label">Чаты проекта</div>
     <ul className="chats__list">{s.sessions.filter(c=>c.title.toLowerCase().includes(filter.toLowerCase())).map(c=><li className="chats__row" key={c.id}>
      <button disabled={busy} className={'chats__item '+(s.session===c.id?'chats__item--active':'')} onClick={()=>call('select',{session:c.id})}><span className="chats__title">{c.title}</span></button>
     </li>)}</ul>
    </div></>:<button className="icon-btn" disabled={busy} onClick={()=>call('new')} aria-label="Новый чат"><PlusIcon size={18}/></button>}
   <button className="account-local" disabled={busy} onClick={settings} aria-label="Настройки модели">
    {wide&&<><img src="Wing.svg" width="30"/><span>Canterlot Studio<small>{active?.cli?active.name:/https?:\/\/(localhost|127\.|\[::1\])/.test(p.endpoint)?'Локальная модель':'Свой API'}</small></span></>}<GearIcon size={17}/>
   </button>
  </aside>
  <main className="main"><div className="main__body"><div className="ide-chat--single chat-drop-target">
   <div className="chat-header chat-header--chat">
    <button className="project" disabled={busy} onClick={()=>call('open')} title={s.root||'Ctrl+O'}><FolderIcon size={16}/><span>{folder||'Открыть проект'}</span><ChevronDownIcon size={13}/></button>
    <div className="chat-header__actions">{profile}</div>
   </div>
   <ChatLayout empty={empty} hero={<div className="chat-hero-row"><img src="Wing.svg" width="36"/><span className="chat-hero-greeting">{greeting}</span></div>}
    feed={<div className="feed" ref={feed}>{messageList.map((m,i)=>m.role==='user'?
     <div key={i} className="w-full max-w-3xl mx-auto my-4 flex flex-col items-end px-2 msg-enter"><div className="user-bubble chat-surface rounded-2xl px-4 py-2.5 w-fit max-w-[85%] whitespace-pre-wrap">{m.text}</div></div>:
     <div key={i} className="w-full max-w-3xl mx-auto my-6 px-2 msg-enter"><div className="by"><Face i={s.index} size={24}/>{p.name}</div>
      <Answer text={m.text}/>{m.text&&<button className="icon-btn" aria-label="Копировать" onClick={async()=>{await navigator.clipboard.writeText(m.text);copy(i);setTimeout(()=>copy(-1),1400)}}>{copied===i?<CheckIcon size={15}/>:<CopyIcon size={15}/>}</button>}
     </div>)}</div>}
    options={!active?.cli&&<div className="chat-options"><WebSearch search={web} onSearch={()=>setWeb(!web)}/></div>}
    composer={<div className="inputbar-wrap">
     {(status||(!panel&&error))&&<div className={error?'problem':'activity'} role="status">{error||status}</div>}
     <div className={'inputbar '+(text.includes('\n')||text.length>70?'inputbar--expanded':'')}><div className="inputbar__row">
      <button className="icon-btn attach-btn" aria-label="Выбрать проект" title="Выбрать проект" disabled={busy} onClick={()=>call('open')}><PlusIcon size={20}/></button>
      <textarea className="inputbar__textarea" autoFocus ref={input} rows={1} placeholder="Сообщение..." spellCheck={false} maxLength={24000} value={text} onChange={e=>write(e.target.value)}
       onKeyDown={e=>{if(e.key==='Enter'&&!e.shiftKey&&!e.nativeEvent.isComposing){e.preventDefault();send()}}}/>
      <div className="modelpicker"><button disabled={busy} className="modelpicker__trigger" onClick={settings}><span className="modelpicker__label-short">{p.model}</span><span className="chevron"><ChevronDownIcon size={14}/></span></button></div>
      {!empty&&!active?.cli&&<button className="icon-btn" style={{color:web?'var(--accent)':'var(--muted)'}} disabled={busy} aria-pressed={web} aria-label="Веб-поиск" onClick={()=>setWeb(!web)}><GlobeIcon size={17}/></button>}
      {busy?<button className="send-btn send-btn--stop" onClick={()=>call('stop')} aria-label="Остановить"><StopIcon size={18}/></button>:<button className="send-btn" title={s.root?'Отправить':'Выберите папку перед отправкой'} onClick={send} disabled={!text.trim()} aria-label={s.root?'Отправить':'Выбрать проект'}><span className="send-btn__icon send-btn__icon--on"><SendIcon size={16}/></span></button>}
     </div></div>
    </div>}/>
  </div></div></main>
  <BottomSheet appearance="picker" open={panel==='profiles'} title="Помощник" onClose={close}>
   <div className="roster">{s.profiles.map((a,i)=><button key={a.id} className="modelpicker__item" onClick={()=>call('profile',{index:i})}>
    <Face i={i} size={46}/><span><strong>{a.name}</strong><small>{a.role}</small></span>{i===s.index&&<CheckIcon size={16}/>}
   </button>)}</div>
  </BottomSheet>
  <BottomSheet appearance="picker" open={panel==='settings'} title="Подключение модели" onClose={()=>{if(!checking)close()}}>
   <div className="connection">
    <div className="by"><Face i={s.index} size={36}/><div>{p.name}<small>{p.role}</small></div></div>
    <div className="provider-tabs">{groups.map(g=><button key={g} aria-pressed={group===g} disabled={checking} onClick={()=>switchGroup(g)}>{g}</button>)}</div>
    <div className="sources">{s.providers.filter(a=>a.group===group).map(a=><button key={a.name} disabled={checking} className={'chat-chip '+(selected===a?'chat-chip--on':'')} onClick={()=>{if(selected!==a)changeUrl(a.address)}}>{a.name}</button>)}</div>
    {cli?<div className="cli-help">
     <strong>{cli==='codex'?'Codex CLI':cli==='grok'?'Grok Build':'GitHub Copilot CLI'} · {selected.installed?'найден':'не найден'}</strong>
     <p>{selected.installed?'Войдите через официальный CLI или используйте уже активный вход.':'Установите официальный CLI для Windows, добавьте '+cli+'.exe в PATH и перезапустите Canterlot.'}</p>
     <p>Команда для входа в терминале — <code>{cli} login</code>. Доступ зависит от тарифа и региона.</p>
     <p>Ответы даёт внешний CLI. Для анализа он может читать проект. Запись через инструменты Canterlot и веб-поиск в этом режиме недоступны.</p>
     {selected.installed&&<button className="chat-chip" onClick={()=>call('login',{endpoint})}>Войти через {cli}</button>}
     {notice&&<small>{notice}</small>}
    </div>:<>
     <label>Адрес API<input disabled={checking} type="url" autoComplete="off" value={endpoint} onChange={e=>changeUrl(e.target.value)} placeholder="https://…/v1"/></label>
     <label>API-ключ<input disabled={checking} type="password" autoComplete="new-password" value={key} onChange={e=>{secret(e.target.value);fail('');found([])}} placeholder={saved?'Сохранён в Windows':selected?.key?'Введите ключ '+selected.name:'Для локального сервера можно оставить пустым'}/></label>
     {saved&&<button disabled={checking} className="forget" onClick={()=>forget?call('forget',{endpoint}):remove(true)}>{forget?'Подтвердить удаление ключа':'Удалить сохранённый ключ'}</button>}
     <small>{hints[selected?.name]||'Укажите адрес OpenAI-совместимого API и ключ выбранного провайдера.'}</small>
     <label>ID модели<div className="modelrow"><input disabled={checking} value={model} placeholder="Введите ID или загрузите список" onChange={e=>choose(e.target.value)}/><button className="chat-chip" disabled={checking||!endpoint||missing&&!publicList} onClick={()=>{fail('');check(true);filterModels('');call('models',{endpoint,key})}}>{checking?'Проверяю…':'Получить модели'}</button></div></label>
     {!!ids.length&&<><small>Доступно моделей — {ids.length}</small>{ids.length>8&&<input placeholder="Поиск по моделям" value={query} onChange={e=>filterModels(e.target.value)}/>}<div className="model-list">{ids.filter(id=>id.toLowerCase().includes(query.toLowerCase())).map(id=><button key={id} onClick={()=>choose(id)} className="modelpicker__item">{id}{model===id&&<CheckIcon size={15}/>}</button>)}</div></>}
    </>}
    {error&&<div className="problem">{error}</div>}
    <div className="actions"><button disabled={checking} onClick={close}>Отмена</button><button className="commit" disabled={checking||(cli?!selected.installed:!model.trim()||!endpoint.trim()||missing)} onClick={()=>call('save',{endpoint,model,key})}>Сохранить</button></div>
   </div>
  </BottomSheet>
  <BottomSheet open={!!review} title={review?.title} onClose={()=>respond(false)}><div className="connection"><pre>{review?.details}</pre><div className="actions"><button onClick={()=>respond(false)}>Отклонить</button><button className="commit" onClick={()=>respond(true)}>Разрешить</button></div></div></BottomSheet>
 </div>
}
createRoot(document.getElementById('root')).render(<Studio/>)
