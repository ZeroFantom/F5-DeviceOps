import {ChevronDown,type LucideIcon} from 'lucide-react';
import {useLayoutEffect,useRef,type ReactNode} from 'react';
import './browser-settings.css';

export interface BrowserSections {policy:string;openPolicy:(key:string)=>void}

// Keep forms mounted when checking another section. A link can still open a specific section.
export function BrowserSection({name,title,icon:Icon,summary,policy,openPolicy,children}:BrowserSections&{
 name:string;title:string;icon:LucideIcon;summary:string;children:ReactNode;
}){
 const expanded=name===policy,ref=useRef<HTMLButtonElement>(null);
 useLayoutEffect(()=>{
  if(!expanded||!ref.current)return;
  const button=ref.current,rect=button.getBoundingClientRect();
  if(rect.top<0||rect.bottom>window.innerHeight-64)button.scrollIntoView({block:'start'});
 },[expanded]);
 return <section className="browser-section" data-open={expanded}>
  <h2><button className="browser-heading" ref={ref} type="button" aria-label={title} aria-expanded={expanded}
   aria-controls={'browser-'+name} onClick={()=>openPolicy(expanded?'overview':name)}>
   <Icon size={20} aria-hidden/><strong>{title}</strong><span>{summary}</span><ChevronDown size={16} aria-hidden/>
  </button></h2>
  <div className="browser-body" id={'browser-'+name} hidden={!expanded}>{children}</div>
 </section>;
}
