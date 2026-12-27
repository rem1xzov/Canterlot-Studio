import {GlobeIcon} from "./Icons"
export function WebSearch({search,onSearch}){return (      <button
        type="button"
        role="switch"
        aria-checked={search}
        className={`chat-switch${search ? ' chat-switch--on' : ''}`}
        onClick={onSearch}
      >
        <GlobeIcon size={15} className="chat-switch__icon" />
        <span className="chat-switch__label">Веб-поиск</span>
        <span className="chat-switch__track" aria-hidden="true">
          <span className="chat-switch__thumb" />
        </span>
      </button>)}
