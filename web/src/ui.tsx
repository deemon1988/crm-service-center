import {useEffect,useRef,useState,type FormEvent,type ReactNode} from 'react';

export type Row=Record<string,string|number|boolean|null|undefined>;
export type User={id:number,name:string,role:'admin'|'manager'|'tech',login:string,stockAccess?:boolean,priceAccess?:boolean};
export type Field={name:string,label:string,type?:string,required?:boolean,options?:[string,string][],value?:string|number|boolean|null};
export type Values=Record<string,string|number|boolean|null>;
export const stateLabels:Record<string,string>={new:'Новая',work:'В работе',parts:'Ожидает запчасти',review:'На проверке',closed:'Завершена',cancelled:'Отменена'};
export const kinds:Record<string,string>={work:'Акт выполненных работ',defect:'Акт неисправности',receipt:'Квитанция приёма',issue:'Документ выдачи',draft:'Черновик',generated:'Сформирован',signed:'Подписан',visit:'Выезд',workshop:'Мастерская',deadline:'Срок ремонта',diagnosis:'Диагностика',arrival:'Приход',intake:'Осмотр',payment:'Оплата',issue_device:'Выдача',reached:'Связался',no_answer:'Не ответил',unavailable:'Номер недоступен',positive:'Положительный',negative:'Отрицательный',neutral:'Нейтральный',cash:'Наличные',card:'Карта',transfer:'Перевод',reserve:'Резерв',release:'Снятие резерва',use:'Списание',return:'Возврат',queued:'В очереди',error:'Ошибка',admin:'Руководитель',manager:'Менеджер',tech:'Мастер'};
export const label=(value:unknown)=>kinds[String(value)]??stateLabels[String(value)]??String(value??'—');
export const rub=(value:unknown)=>new Intl.NumberFormat('ru-RU',{style:'currency',currency:'RUB',maximumFractionDigits:2}).format(Number(value??0));
export const date=(value:unknown)=>value?new Intl.DateTimeFormat('ru-RU',{dateStyle:'short',timeStyle:'short'}).format(new Date(String(value))):'—';
export function local(value:unknown){
  if(!value)return '';
  const d=new Date(String(value));return new Date(d.getTime()-d.getTimezoneOffset()*60000).toISOString().slice(0,16);
}
export const s=(v:unknown)=>String(v??'');
export const showError=(error:unknown)=>error instanceof Error?error.message:String(error);
export class ApiError extends Error{constructor(message:string,public status:number,public current?:Row){super(message);}}
export async function api<T>(url:string,method='GET',body?:unknown,key?:string):Promise<T>{
  const response=await fetch('/api'+url,{method,headers:{'X-CRM-Request':'1',...(body===undefined?{}:{'Content-Type':'application/json'}),...(key?{'Idempotency-Key':key}:{})},body:body===undefined?undefined:JSON.stringify(body)});
  if(response.status===204)return undefined as T;
  const data=await response.json().catch(()=>({error:'Некорректный ответ сервера.'}));
  if(!response.ok)throw new ApiError(data.error??'Запрос не выполнен.',response.status,data.current);
  return data as T;
}
export const write=<T,>(url:string,body:unknown,key:string=crypto.randomUUID())=>api<T>(url,'POST',body,key);
export function useLoad<T>(fn:()=>Promise<T>,deps:unknown[]){
 const [data,setData]=useState<T>();
 const [error,setError]=useState('');
 const [rev,refresh]=useState(0);
 useEffect(()=>{let active=true;setError('');fn().then(value=>{if(active)setData(value);}).catch(e=>{if(active)setError(showError(e));});return()=>{active=false;};},[...deps,rev]);
 return {data,error,refresh:()=>refresh(n=>n+1)};
}
export function Icon({name,size=20}:{name:string,size?:number}){
 const paths:Record<string,string>={
 grid:'M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z',box:'M3 7l9-4 9 4v10l-9 4-9-4z M3 7l9 4 9-4 M12 11v10',list:'M8 6h13 M8 12h13 M8 18h13 M3 6h.01 M3 12h.01 M3 18h.01',users:'M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2 M9 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8 M22 21v-2a4 4 0 0 0-3-3.9 M16 3.2a4 4 0 0 1 0 7.6',file:'M5 3h10l4 4v14H5z M14 3v5h5 M8 12h8 M8 16h8',cal:'M3 5h18v16H3z M7 2v6 M17 2v6 M3 10h18',chart:'M3 3v18h18 M8 17v-6 M13 17V7 M18 17V4',settings:'M4 7h16 M4 17h16 M8 4v6 M16 14v6',plus:'M12 5v14 M5 12h14',arrow:'M9 5l7 7-7 7',back:'M19 12H5 M11 18l-6-6 6-6',search:'M11 18a7 7 0 1 0 0-14 7 7 0 0 0 0 14 M16 16l5 5',bell:'M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9 M10 21h4',clock:'M12 22a10 10 0 1 0 0-20 10 10 0 0 0 0 20 M12 6v6l4 2',wrench:'M14 7l3 3 4-4a6 6 0 0 1-7 8L7 21a2 2 0 0 1-3-3l7-7a6 6 0 0 1 7-8z',check:'M4 12l5 5L20 6',logout:'M9 4H4v16h5 M9 12h11 M16 8l4 4-4 4',menu:'M4 6h16 M4 12h16 M4 18h16',phone:'M5 3l4 1 1 5-3 2c1 3 3 5 6 6l2-3 5 1 1 4c-9 5-21-7-16-16z',refresh:'M20 7v5h-5 M4 17v-5h5 M5 10a7 7 0 0 1 12-4l3 4 M19 14a7 7 0 0 1-12 4l-3-4',close:'M5 5l14 14 M5 19L19 5'
 };
 return <svg width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d={paths[name]??paths.list}/></svg>;
}
export function ErrorBox({text}:{text?:string}){return text?<p className="error" role="alert">{text}</p>:null;}
export function Empty({children='Записей пока нет.'}:{children?:ReactNode}){return <div className="empty"><Icon name="box"/><p>{children}</p></div>;}
export function Badge({state}:{state:unknown}){return <span className={'badge '+String(state)}><i/>{label(state)}</span>;}
export const opts=(rows:Row[]|undefined,field='name'):[string,string][]=>rows?.map(row=>[s(row.id),s(row[field])])??[];
function guessErrorField(msg:string,fields:Field[]){
 const m=msg.toLowerCase();
 const map:[string,string[]][]=[
  ['address',['адрес']],['deadline',['крайний срок','срок']],['diagnosis_due',['диагностик']],
  ['title',['название']],['problem',['неисправност']],['category',['категор']],
  ['phone',['телефон']],['password',['парол']],['code',['код']],['tech_id',['мастер']]
 ];
 for(const [name,keys] of map){
  if(fields.some(f=>f.name===name)&&keys.some(k=>m.includes(k)))return name;
 }
 return '';
}
function AddressInput({name,value,required,hasError,onChange}:{name:string,value:string,required?:boolean,hasError?:boolean,onChange:(v:string)=>void}){
 const [items,setItems]=useState<string[]>([]);
 const [open,setOpen]=useState(false);
 const [active,setActive]=useState(-1);
 const inputRef=useRef<HTMLInputElement>(null);
 useEffect(()=>{
  const q=value.trim();
  if(q.length<3){setItems([]);setActive(-1);return;}
  const t=setTimeout(()=>{
   api<string[]>('/address-suggest?q='+encodeURIComponent(q))
    .then(rows=>{setItems(rows);setActive(-1);setOpen(true);})
    .catch(()=>{});
  },350);
  return()=>clearTimeout(t);
 },[value]);
 function pick(item:string){
  onChange(item);setOpen(false);setActive(-1);
  requestAnimationFrame(()=>inputRef.current?.focus());
 }
 function onKeyDown(e:React.KeyboardEvent<HTMLInputElement>){
  if(!open||items.length===0)return;
  if(e.key==='ArrowDown'){e.preventDefault();setActive(i=>(i+1)%items.length);}
  else if(e.key==='ArrowUp'){e.preventDefault();setActive(i=>i<=0?items.length-1:i-1);}
  else if(e.key==='Enter'&&active>=0){e.preventDefault();pick(items[active]);}
  else if(e.key==='Escape'){setOpen(false);setActive(-1);}
 }
 return <div style={{position:'relative'}}>
  <input ref={inputRef} name={name} required={required} type="text" value={value} autoComplete="off"
   style={hasError?{borderColor:'#dc2626',boxShadow:'0 0 0 2px rgba(220,38,38,.15)'}:undefined}
   onFocus={()=>{if(items.length)setOpen(true);}}
   onBlur={()=>setTimeout(()=>setOpen(false),150)}
   onKeyDown={onKeyDown}
   onChange={e=>onChange(e.target.value)}/>
  {open&&items.length>0&&<div style={{position:'absolute',left:0,right:0,top:'100%',zIndex:30,background:'#fff',border:'1px solid #cbd5e1',borderRadius:8,marginTop:4,boxShadow:'0 8px 20px rgba(15,23,42,.12)',maxHeight:200,overflowY:'auto'}}>
   {items.map((item,i)=><button key={i} type="button"
    onMouseEnter={()=>setActive(i)}
    onMouseDown={e=>{e.preventDefault();pick(item);}}
    style={{display:'block',width:'100%',textAlign:'left',padding:'8px 10px',border:'none',background:i===active?'#f1f5f9':'transparent',cursor:'pointer',fontSize:13,borderBottom:i<items.length-1?'1px solid #f1f5f9':'none'}}>{item}</button>)}
  </div>}
 </div>;
}
export function Form({fields,submit,button='Сохранить',draft,onConflict,initial,className=''}:{
 fields:Field[],submit:(values:Values,key:string)=>Promise<unknown>,button?:string,draft?:string,onConflict?:(row:Row)=>void,initial?:Values,className?:string,
}){
 const [values,set]=useState<Values>(initial??{});
 const [message,setMessage]=useState('');
 const [fieldError,setFieldError]=useState<{name:string,text:string}|null>(null);
 const [busy,setBusy]=useState(false);
 const [dirty,setDirty]=useState(false);
 const [visible,setVisible]=useState(true);
 const last=useRef<{key:string,hash:string}|undefined>(undefined);
 const editCount=useRef(0);
 const submitting=useRef(false);
 useEffect(()=>{if(!draft)return; let active=true;api<Values|undefined>('/drafts/'+draft).then(v=>{if(active&&v&&editCount.current===0){set(v);setVisible(true);}}).catch(()=>{});return()=>{active=false;};},[draft]);
 useEffect(()=>{
   if(!dirty)return;
   const before=(event:BeforeUnloadEvent)=>{event.preventDefault();};
   window.addEventListener('beforeunload',before);
   return()=>window.removeEventListener('beforeunload',before);
 },[dirty]);
 useEffect(()=>{
   if(!draft||!dirty)return;
   const timeout=setTimeout(()=>{if(!submitting.current)api('/drafts/'+draft,'PUT',values).then(()=>setVisible(true)).catch(()=>setVisible(false));},3000);
   return()=>clearTimeout(timeout);
 },[dirty,values,draft]);
 function change(name:string,value:string|boolean){editCount.current++;set(old=>({...old,[name]:value}));setDirty(true);if(fieldError?.name===name)setFieldError(null);}
 async function save(e:FormEvent){
   e.preventDefault();if(submitting.current)return;
   setMessage('');setFieldError(null);setBusy(true);submitting.current=true;
   const output:Values={};
   for(const f of fields){
     const value=values[f.name]??f.value??(f.type==='checkbox'?false:'');
     if(f.type==='number'||f.type==='id')output[f.name]=value===''?null:Number(value);
     else if(f.type==='datetime-local')output[f.name]=value?new Date(String(value)).toISOString():'';
     else output[f.name]=value;
   }
   const hash=JSON.stringify(output);
   if(last.current?.hash!==hash)last.current={hash,key:crypto.randomUUID()};
   try{
     await submit(output,last.current.key);setDirty(false);last.current=undefined;
     if(draft)await api('/drafts/'+draft,'DELETE').catch(()=>{});
     setMessage('Сохранено');
   }catch(e){
     if(e instanceof ApiError&&e.current)onConflict?.(e.current);
     const msg=showError(e);
     setMessage(msg);
     const target=guessErrorField(msg,fields);
     if(target){
       setFieldError({name:target,text:msg});
       requestAnimationFrame(()=>{
         const el=document.querySelector(`[name="${target}"]`) as HTMLElement|null;
         el?.scrollIntoView({behavior:'smooth',block:'center'});
         el?.focus();
       });
     }
   }
   finally{submitting.current=false;setBusy(false);}
 }
 return <form className={'form '+className} onSubmit={save}>
   <div className="form-grid">{fields.map(f=>{
      const value=values[f.name]??f.value??(f.type==='checkbox'?false:'');
      if(f.type==='checkbox')return <label className="check-field" key={f.name}><input name={f.name} type="checkbox" checked={Boolean(value)} onChange={e=>change(f.name,e.target.checked)}/>{f.label}</label>;
      const isErr=fieldError?.name===f.name;
      const errStyle=isErr?{borderColor:'#dc2626',boxShadow:'0 0 0 2px rgba(220,38,38,.15)'}:undefined;
      return <label key={f.name} className={f.type==='textarea'?'span':''}>{f.label}{f.required&&<span className="req"> *</span>}
        {f.options?<select name={f.name} required={f.required} style={errStyle} value={s(value)} onChange={e=>change(f.name,e.target.value)}><option value="">Выберите</option>{f.options.map(([id,n])=><option key={id} value={id}>{n}</option>)}</select>
        :f.type==='textarea'?<textarea name={f.name} required={f.required} style={errStyle} maxLength={f.name==='raw'?100000:3000} value={s(value)} onChange={e=>change(f.name,e.target.value)}/>
        :f.name==='address'?<AddressInput name={f.name} required={f.required} hasError={isErr} value={s(value)} onChange={v=>change(f.name,v)}/>
        :<input name={f.name} required={f.required} style={errStyle} type={f.type==='id'?'number':f.type??'text'} min={f.type==='id'?1:undefined}
           step={f.type==='number'?'any':undefined} value={s(value)} onChange={e=>change(f.name,e.target.value)}/>}
        {isErr&&<small style={{color:'#dc2626',marginTop:4,display:'block'}}>{fieldError.text}</small>}
      </label>;
   })}</div>
   <div className="form-footer"><button className="primary" type="submit" disabled={busy}>{busy?'Сохранение…':button}</button>
   <span role={message&&message!=='Сохранено'?'alert':'status'} className={message&&message!=='Сохранено'?'form-error':'muted'}>{message||(dirty?(visible?'Есть несохранённые изменения':'Связь прервана. Данные в открытой форме.'):'')}</span></div>
 </form>;
}
export function Table({head,children}:{head:string[],children:ReactNode}){
 return <div className="table-box"><table><thead><tr>{head.map((h,i)=><th key={i}>{h}</th>)}</tr></thead><tbody>{children}</tbody></table></div>;
}
