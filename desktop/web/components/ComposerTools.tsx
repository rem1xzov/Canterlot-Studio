import {BottomSheet} from './BottomSheet'
import {PhotoIcon,UploadIcon,CodeIcon,LightbulbIcon,RefreshIcon,CheckIcon} from './Icons'

export function AttachmentSheet({open,close,pick}){
 return <BottomSheet appearance="picker" className="attach-panel" title="Добавить файлы" open={open} onClose={close}>
  <div className="attach-choices">{[['photo','Фото',PhotoIcon],['file','Загрузить файлы',UploadIcon],['code','Импортировать код',CodeIcon],['skill','Скиллы',LightbulbIcon]].map(([kind,label,Icon])=><button key={kind} onClick={()=>{close();pick(kind)}}><Icon size={20}/>{label}</button>)}</div>
 </BottomSheet>
}
const offline={empty:'Список моделей пуст',offline:'Сервис не запущен',auth:'Нужен ключ для доступа',unsupported:'Каталог не поддерживается'}
export function LocalCatalog({services,loading,refresh,endpoint,model,select}){
 const count=(services||[]).flatMap(x=>x.models||[]).length
 return <div className="local-catalog"><div className="pref-row"><div><strong>Модели на этом ПК</strong><small>Ollama, LM Studio и llama.cpp · без адреса API</small></div><button className="pref-action" disabled={loading} onClick={refresh} aria-label="Обновить список моделей"><RefreshIcon size={16}/>Обновить</button></div>
  {loading?<p role="status">Ищу запущенные сервисы…</p>:services&&<>{count===0&&<p>Моделей пока не видно. Запустите локальный сервис с моделью и нажмите «Обновить».</p>}
  {services.map(service=><div key={service.endpoint} className="local-service"><small>{service.name}{!service.models?.length&&' · '+(offline[service.status]||'Нет доступных моделей')}</small>{service.models?.map(m=><button key={m.id} className="local-model" aria-pressed={model===m.id&&endpoint===service.endpoint} onClick={()=>select(service.endpoint,m.id)}><span><strong>{m.id}</strong><small>{m.loaded===true?'В памяти':m.loaded===false?'Установлена · загрузится при первом сообщении':'Доступна в каталоге'}</small></span>{model===m.id&&endpoint===service.endpoint&&<CheckIcon size={16}/>}</button>)}</div>)}</>}
 </div>
}
