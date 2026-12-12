import {useEffect,useState} from 'react';
import {api,Badge,date,Empty,ErrorBox,Form,Icon,label,local,opts,rub,s,Table,useLoad,write,type Field,type Row,type User,type Values} from './ui';
import type {Go} from './main';

export const contactFields:Field[]=[
 {name:'name',label:'Фамилия и имя',required:true},{name:'phone',label:'Телефон',type:'tel',required:true},
 {name:'extra_phone',label:'Дополнительный телефон',type:'tel'},{name:'email',label:'Электронная почта',type:'email'},
 {name:'address',label:'Адрес'},{name:'company',label:'Организация'},{name:'inn',label:'ИНН'},
 {name:'discount',label:'Скидка, %',type:'number',value:0},{name:'note',label:'Внутреннее примечание',type:'textarea'},
 {name:'duplicate_reason',label:'Причина отдельной карточки при общем номере'},
];
export function CreateOrder({kind,go}:{kind:string,go:Go}){
 const workshop=kind==='workshop';
 const [found,setFound]=useState<Row[]>();
 const [client,setClient]=useState<Row>();
 const [phone,setPhone]=useState('');
 const [error,setError]=useState('');
 const [newContact,setNewContact]=useState(false);
 const tech=useLoad(()=>api<Row[]>('/directory/technicians'),[]);
 const history=useLoad(()=>client?api<Row[]>('/contacts/'+client.id+'/orders'):Promise.resolve([]),[client?.id]);
 useEffect(()=>{api<Values|undefined>('/drafts/new-contact-'+kind).then(async v=>{
  if(!v?.phone)return;const data=await api<Row[]>('/directory/contacts?search='+encodeURIComponent(s(v.phone)));
  setPhone(s(v.phone));setFound(data);setClient(data.find(row=>row.id===v.id));
 }).catch(()=>{});},[kind]);
 function choose(row:Row){setClient(row);setNewContact(false);api('/drafts/new-contact-'+kind,'PUT',{id:row.id,phone:row.phone}).catch(()=>{});}
 async function lookup(){
  setError('');
  try{const rows=await api<Row[]>('/directory/contacts?search='+encodeURIComponent(phone));setFound(rows);setNewContact(rows.length===0);}
  catch(e){setError(e instanceof Error?e.message:String(e));}
 }
 const fields:Field[]=[
  {name:'title',label:'Название заказа',required:true},
  {name:'work_type',label:'Вид работ',required:true,value:'repair',options:[['repair','Ремонт'],['maintenance','ТО'],['installation','Монтаж'],['repeat','Повторная заявка'],['warranty','Гарантия']]},
  {name:'channel',label:'Канал обращения',value:workshop?'walkin':'phone',required:true,options:[['phone','Телефон'],['walkin','Личный визит'],['web','Сайт'],['messenger','Мессенджер'],['other','Другой']]},
  {name:'priority',label:'Приоритет',required:true,value:'normal',options:[['low','Низкий'],['normal','Обычный'],['high','Высокий'],['urgent','Срочный']]},
  {name:'address',label:'Адрес услуги',value:s(client?.address)},
  {name:'category',label:'Категория оборудования',required:true,value:'Ноутбук'},
  {name:'brand',label:'Бренд'},{name:'model',label:'Модель'},{name:'serial',label:'Серийный номер / IMEI'},
  ...(workshop?[{name:'serial_reason',label:'Причина отсутствия маркировки'},{name:'condition',label:'Внешнее состояние',required:true},
    {name:'kit',label:'Комплектация',required:true},{name:'location',label:'Точка и место хранения',required:true},
    {name:'diagnosis_due',label:'Срок диагностики',type:'datetime-local',required:true},{name:'inspected',label:'Осмотр и комплектация подтверждены',type:'checkbox'}]:[]),
  {name:'problem',label:'Неисправность со слов клиента',type:'textarea',required:true},
  {name:'deadline',label:'Крайний срок',type:'datetime-local'},{name:'visit_at',label:'Дата и время визита',type:'datetime-local'},
  {name:'received_at',label:'Получено обращение (по умолчанию сейчас)',type:'datetime-local'},{name:'received_reason',label:'Причина изменения времени обращения'},
  {name:'tech_id',label:'Назначить мастера',type:'id',options:opts(tech.data)},{name:'auto',label:'Автоназначение по специализации',type:'checkbox'},
  {name:'assign_reason',label:'Причина назначения вне специализации'},{name:'previous_id',label:'Номер предыдущего заказа',type:'id'},
  {name:'client_channel',label:'Согласованный канал уведомлений',value:'none',options:[['none','Без сообщений'],['email','Email'],['sms','SMS'],['messenger','Мессенджер']]},
 ];
 return <><button className="subtle back" onClick={()=>go(workshop?'/intake':'/orders')}><Icon name="back"/>К списку</button>
 <header className="page-title"><div><h1>{workshop?'Приём техники':'Новая выездная заявка'}</h1><p>Номер присваивается при сохранении заказа</p></div></header>
 <section className="panel form-panel"><h2>Клиент</h2>
  <form className="search contact-search" onSubmit={e=>{e.preventDefault();void lookup();}}><Icon name="search" size={18}/><input aria-label="Телефон клиента" type="tel" placeholder="+7 или 8" value={phone} onChange={e=>setPhone(e.target.value)} required/><button>Найти клиента</button></form>
  <ErrorBox text={error}/>
  {found?.map(row=><button type="button" className={'contact-option '+(row.id===client?.id?'chosen':'')} key={s(row.id)} onClick={()=>choose(row)}>
   <b>{row.name}</b><span>{row.phone} · Скидка {row.discount}% · Обращений {row.history_count}</span>{row.note&&<small>{row.note}</small>}</button>)}
  <button type="button" className="subtle" onClick={()=>setNewContact(v=>!v)}><Icon name="plus" size={17}/>Новый контакт</button>
  {newContact&&<Form fields={contactFields.map(f=>f.name==='phone'?{...f,value:phone}:f)} button="Создать контакт" submit={async (b,k)=>{
   const response=await write<{id:number}>('/directory/contacts',b,k);
   choose({id:response.id,...b});setPhone(s(b.phone));setFound([{id:response.id,history_count:0,...b}]);
  }}/>}
  {client&&history.data&&history.data.length>0&&<details><summary>Предыдущие заказы</summary>
   <ul>{history.data.map(row=><li key={s(row.id)}><button type="button" onClick={()=>go('/orders/'+row.id)}>№{row.id} · {row.title}</button></li>)}</ul></details>}
 </section>
 <section className="panel form-panel"><h2>{workshop?'Чек-лист приёма':'Параметры выезда'}</h2>
  {workshop&&<p className="muted">Фотографии осмотра добавляются в карточке сразу после сохранения.</p>}
  {client?<Form key={s(client.id)} fields={fields} draft={'new-order-'+kind} button="Создать заказ" submit={async (b,k)=>{
   const response=await write<{id:number}>('/orders',{...b,kind,contact_id:client.id},k);
   await api('/drafts/new-contact-'+kind,'DELETE').catch(()=>{});go('/orders/'+response.id);
  }}/>:<p className="muted">Выберите клиента, чтобы заполнить заказ.</p>}
 </section></>;
}
type Detail={order:Row,files:Row[],documents:Row[],needs:Row[],stock:Row[],reserves:Row[],payments:Row[],calls:Row[],reviews:Row[],transfers:Row[],audit:Row[]};
type Result={id:number,version:number,value?:{path?:string,doc_id?:number}};
type Operation={id:string,title:string,fields:Field[],map?:(b:Values)=>unknown};
const f=(name:string,label:string,type='text',required=false,value?:Field['value']):Field=>({name,label,type,required,value});
const select=(name:string,label:string,options:[string,string][],type='text',required=true,value?:string):Field=>({name,label,type,required,value,options});
const docTypes:[string,string][]=[['work','Акт выполненных работ'],['defect','Акт неисправности'],['receipt','Квитанция приёма'],['issue','Документ выдачи']];
const paymentTypes:[string,string][]=[['cash','Наличные'],['card','Карта'],['transfer','Перевод'],['none','Ноль с причиной']];
const tabViews=[['overview','Карточка'],['parts','Запчасти'],['documents','Документы'],['payment','Оплата и проверка'],['history','История']];
const actionNames:Record<string,string>={create:'Заказ создан',edit:'Изменены данные заказа',assign:'Назначение мастера',start:'Работа начата',diagnose:'Диагностика',need:'Потребность в запчастях',purchase:'Заказ поставщику',receipt:'Приход',reserve:'Резерв',release:'Снятие резерва','issue-part':'Выдача мастеру','use-part':'Списание','return-part':'Возврат детали',resume:'Возврат в работу',document:'Черновик документа',line:'Строка акта',generate:'Документ сформирован',sign:'Подпись приложена',payment:'Оплата',submit:'Передача на проверку',call:'Звонок',review:'Проверка',close:'Заказ закрыт',return:'Возвращён на доработку',cancel:'Заказ отменён',transfer:'Передано в перевозку','receive-device':'Устройство принято',issue:'Устройство выдано',upload:'Файл загружен','public-link':'Выпущена ссылка','revoke-link':'Ссылка отозвана',reopen:'Заказ переоткрыт',exclude:'Изменено участие в KPI'};

export function OrderCard({id,user,go}:{id:number,user:User,go:Go}){
 const detail=useLoad(()=>api<Detail>('/orders/'+id),[id]);
 const tech=useLoad(()=>user.role==='tech'?Promise.resolve([]):api<Row[]>('/directory/technicians'),[user.role]);
 const products=useLoad(()=>api<Row[]>('/directory/products'),[]);
 const suppliers=useLoad(()=>user.role==='tech'?Promise.resolve([]):api<Row[]>('/directory/suppliers'),[user.role]);
 const services=useLoad(()=>api<Row[]>('/directory/services'),[]);
 const [tab,setTab]=useState(location.hash==='#documents'?'documents':'overview');
 const [action,setAction]=useState<Operation>();
 const [conflict,setConflict]=useState<Row>();
 const [version,setVersion]=useState<number>();
 const [link,setLink]=useState('');
 const [msg,setMsg]=useState('');
 const [upload,setUpload]=useState('');
 const [percent,setPercent]=useState(0);
 useEffect(()=>{if(detail.data&&!action)setVersion(Number(detail.data.order.version));},[detail.data,action]);
 if(!detail.data)return <><ErrorBox text={detail.error}/>{!detail.error&&<p className="loading">Загрузка заказа…</p>}</>;
 const d=detail.data, o=d.order, st=s(o.state), managing=user.role!=='tech', owner=user.role==='tech'&&user.id===o.tech_id;
 const open=!['closed','cancelled'].includes(st), workshop=o.kind==='workshop';
 const pickProducts=opts(products.data), pickServices=opts(services.data?.filter(item=>item.active));
 const inTransit=d.transfers.find(item=>!item.received_at);
 const doc=d.documents.find(item=>item.kind==='work');
 const paid=d.payments.reduce((sum,row)=>sum+Number(row.amount),0);
 const total=Number(doc?.total??0);
 const actions:Operation[]=[];
 const add=(id:string,title:string,fields:Field[]=[],map?:Operation['map'])=>actions.push({id,title,fields,map});
 if(tab==='overview'){
   if(owner&&st==='new')add('start','Начать работу');
   if(owner&&st==='work')add('diagnose','Сохранить диагностику',[
    f('diagnosis','Заключение мастера','textarea',true,s(o.diagnosis)),f('agreed','Согласованная стоимость','number',false,o.agreed),f('agreement','Дата и способ согласования','text',false,s(o.agreement))]);
   if(managing&&open&&st!=='review'){
    add('edit','Редактировать заказ',[f('title','Название','text',true,o.title),f('address','Адрес услуги','text',o.kind==='visit',s(o.address)),f('problem','Неисправность со слов клиента','textarea',false,s(o.problem)),f('deadline','Срок ремонта','datetime-local',false,local(o.deadline)),
     f('diagnosis_due','Срок диагностики','datetime-local',false,local(o.diagnosis_due)),f('visit_at','Дата визита','datetime-local',false,local(o.visit_at)),f('reason','Причина изменения','text',true)]);
    add('assign','Назначить мастера',[select('tech_id','Мастер',opts(tech.data),'id',false),f('auto','Подобрать автоматически','checkbox'),f('reason','Причина переназначения')]);
   }
   if(managing&&workshop&&!o.issued_at){
    if(inTransit&&open)add('receive-device','Подтвердить приём устройства');
    if(!inTransit&&open)add('transfer','Переместить устройство',[f('to_location','Куда','text',true),f('reason','Основание','text',true)]);
    if(!inTransit)add('issue','Оформить выдачу',[f('recipient','Получатель','text',true),f('reason','Решение руководителя при долге или возврате')]);
   }
   if(managing&&open)add('cancel','Отменить заказ',[f('reason','Причина','textarea',true),select('money','Решение по деньгам',[['retain','Оставить'],['refund','Вернуть аванс']]),
    select('refund_method','Способ возврата',paymentTypes.slice(0,3),'text',false),f('parts_resolution','Решение по деталям и закупкам'),f('device_resolution','Решение по технике')]);
   if(user.role==='admin'&&st==='closed')add('reopen','Переоткрыть заказ',[f('reason','Причина','textarea',true)]);
   if(user.role==='admin')add('exclude','Участие в KPI',[f('excluded','Исключить из расчёта','checkbox',false,o.excluded),f('reason','Причина','text',true)]);
   if(managing){add('public-link','Создать ссылку клиенту');add('revoke-link','Отозвать ссылку');}
 }
 if(tab==='parts'){
   const items:[string,string][]=d.needs.map(n=>[s(n.id),s(n.name)+' · №'+n.id]);
   if(owner&&['work','parts'].includes(st))
    add('need','Запросить запчасти',[f('diagnosis','Заключение мастера','textarea',true,o.diagnosis),select('product_id','Товар',pickProducts,'id',false),
     f('name','Название, если товара нет'),f('qty','Количество','number',true,1),select('product_id_2','Второй товар',pickProducts,'id',false),
     f('name_2','Название второй позиции'),f('qty_2','Количество второй позиции','number',false,1)],b=>{
      const items=[{product_id:b.product_id,name:b.name,qty:b.qty}];
      if(b.product_id_2||b.name_2)items.push({product_id:b.product_id_2,name:b.name_2,qty:b.qty_2});
      return {diagnosis:b.diagnosis,items};
    });
   if(open&&st!=='review'){
     const qty=[select('product_id','Товар',pickProducts,'id'),f('qty','Количество','number',true,1)];
     if(managing&&(user.role==='admin'||user.stockAccess)){
      add('purchase','Заказать у поставщика',[select('item_id','Позиция потребности',items,'id'),select('supplier_id','Поставщик',opts(suppliers.data),'id'),select('product_id','Связать товар',pickProducts,'id',false),f('expected_at','Ожидаемая дата','datetime-local',true)]);
      add('receipt','Принять поставку',[select('item_id','Позиция потребности',items,'id'),f('qty','Поступило','number',true,1)]);
      add('reserve','Зарезервировать',qty);add('release','Снять резерв',[...qty,f('reason','Причина','text',true)]);
      add('issue-part','Выдать мастеру',qty);
      if(st==='parts')add('resume','Возобновить ремонт',[f('reason','Ограничение при частичном обеспечении')]);
     }
     if(owner||user.role==='admin'){add('use-part','Списать на ремонт',qty);add('return-part','Вернуть на склад',[...qty,f('reason','Причина','text',true)]);}
   }
 }
 if(tab==='documents'){
   const draftDocs=d.documents.filter(row=>row.state==='draft');
   const generated=d.documents.filter(row=>row.state==='generated');
   const draftWork=draftDocs.filter(row=>row.kind==='work');
   const docsOpts=(rows:Row[]):[string,string][]=>rows.map(row=>[s(row.id),label(row.kind)+' №'+row.id]);
   if(open&&st!=='review'||workshop&&managing)
    add('document','Открыть черновик',[select('kind','Тип документа',docTypes.filter(([kind])=>workshop&&managing||kind==='work'||kind==='defect'),'text',true,'work'),f('reason','Причина новой версии')]);
   if(draftWork.length&&open&&st!=='review')
    add('line','Добавить услугу',[select('doc_id','Черновик',docsOpts(draftWork),'id',true,s(draftWork[0].id)),select('service_id','Услуга',pickServices,'id'),
     f('qty','Количество','number',true,1),f('reason','Основание для бесплатной работы')]);
   if(draftWork.length&&open&&st!=='review'){
    const lines=JSON.parse(s(draftWork[0].lines)||'[]') as Row[];
    if(lines.length)add('line','Удалить строку услуги',[select('doc_id','Черновик',docsOpts(draftWork),'id',true,s(draftWork[0].id)),select('remove_line_id','Строка',opts(lines),'id')]);
   }
   if(draftDocs.length)add('generate','Сформировать PDF',[select('doc_id','Черновик',docsOpts(draftDocs),'id',true,s(draftDocs[0].id)),f('recipient','Получатель для документа выдачи'),f('note','Примечание')]);
   if(generated.length)add('sign','Приложить подпись',[select('doc_id','Документ',docsOpts(generated),'id'),select('file_id','Фото или скан',opts(d.files.filter(row=>row.kind==='signed'||row.kind==='issue')))]);
 }
 if(tab==='payment'){
   if(open||managing)add('payment','Записать оплату',[f('amount','Сумма, ₽ (возврат со знаком минус)','number',true),select('method','Способ',paymentTypes,'text',true,'cash'),f('reason','Основание / причина нуля')]);
   if(open)add('call','Записать звонок',[select('outcome','Результат',[['reached','Связался'],['no_answer','Не ответил'],['unavailable','Номер недоступен']]),
    f('retry_at','Дата повторного звонка','datetime-local'),f('note','Комментарий','textarea')]);
   if(owner&&st==='work')add('submit','Отправить на проверку',[f('no_parts','Материалы не использовались','checkbox'),f('reason','Причина работы без деталей')]);
   if(managing&&st==='review'){
    add('review','Заполнить проверку',[select('call_id','Состоявшийся звонок',d.calls.filter(row=>row.outcome==='reached').map(row=>[s(row.id),date(row.created_at)]),'id'),
     f('total','Сумма со слов клиента','number',true),select('sentiment','Отзыв',[['positive','Положительный'],['neutral','Нейтральный'],['negative','Отрицательный']]),
     f('note','Комментарий клиента','textarea'),f('verified','Акты и подпись проверены','checkbox'),f('resolution','Решение при расхождении, долге или претензии','textarea')]);
    add('return','Вернуть на доработку',[f('reason','Причина','textarea',true),f('wait_parts','Вернуть в ожидание деталей','checkbox')]);
    add('close','Завершить заказ');
   }
 }
 function toggle(next:string){setTab(next);setAction(undefined);setConflict(undefined);}
 function uploadFile(kind:string,file:File){
   setUpload('Загрузка…');setPercent(0);
   const request=new XMLHttpRequest();
   request.open('POST','/api/orders/'+id+'/files?kind='+kind);
   request.setRequestHeader('X-CRM-Request','1');request.setRequestHeader('X-File-Name',encodeURIComponent(file.name));
   request.upload.onprogress=e=>{if(e.lengthComputable)setPercent(Math.round(e.loaded/e.total*100));};
   request.onload=()=>{
    if(request.status>=200&&request.status<300){setUpload('Файл сохранён');setPercent(0);detail.refresh();}
    else {try{setUpload(JSON.parse(request.responseText).error);}catch{setUpload('Загрузка не завершена. Повторите выбор файла.');}}
   };
   request.onerror=()=>setUpload('Связь прервана. Повторите выбор файла.');
   request.send(file);
 }
 return <>
 <button className="subtle back" onClick={()=>go('/orders')}><Icon name="back" size={18}/>К заявкам</button>
 <header className="page-title card-title"><div><p className="eyebrow">Заказ №{o.id} · {label(o.kind)}</p><h1>{o.title}</h1>
   <p>{o.client} · {o.technician||'Ожидает распределения'} · Срок {date(o.deadline)}</p></div><Badge state={o.state}/></header>
 <div className="summary-bar">
  <span><b>Клиент</b><a href={'tel:'+s(o.phone)}><Icon name="phone" size={16}/> {o.phone}</a></span>
  <span><b>Адрес</b>{o.address||'—'}</span><span><b>Менеджер</b>{o.manager}</span><span><b>Местоположение</b>{inTransit?'В пути → '+inTransit.to_location:o.location||'—'}</span>
 </div>
 <div className="tabs" aria-label="Блоки заказа">{tabViews.map(([key,title])=><button key={key} type="button" className={tab===key?'current':''} aria-pressed={tab===key} onClick={()=>toggle(key)}>{title}</button>)}</div>
 <ErrorBox text={detail.error}/>
 {actions.length>0&&<section className="panel action-panel" aria-label="Действия по заказу">
   <div className="actions">{actions.map((item,index)=><button type="button" key={item.id+item.title} className={action?.title===item.title?'primary':index===0?'tinted':''} onClick={()=>{setAction(item);setConflict(undefined);setMsg('');setVersion(Number(o.version));}}>{item.title}</button>)}</div>
   {action&&<div className="action-form"><div className="action-head"><h2>{action.title}</h2><button className="subtle" aria-label="Закрыть действие" onClick={()=>setAction(undefined)}><Icon name="close" size={17}/></button></div>
    {conflict&&<div className="conflict"><p>Текущая версия {conflict.version} · {conflict.title} · срок {date(conflict.deadline)}. Введённые поля сохранены в форме.</p>
     <button onClick={()=>{setVersion(Number(conflict.version));setConflict(undefined);detail.refresh();}}>Применить к актуальной версии</button></div>}
    <Form key={action.title} fields={action.fields} onConflict={setConflict} button="Подтвердить" submit={async (values,key)=>{
     const payload=action.map?action.map(values):values;
     const response=await write<Result>('/orders/'+id+'/actions/'+action.id,{...(payload as object),version:version??o.version},key);
     setAction(undefined);setMsg('Действие сохранено');setVersion(response.version);detail.refresh();
     if(response.value?.path)setLink(location.origin+response.value.path);
     if(action.id==='revoke-link')setLink('');
    }}/>
   </div>}
   {msg&&<p className="success" role="status">{msg}</p>}
   {link&&<p className="tracking-link"><a href={link}>{link}</a></p>}
 </section>}
 {tab==='overview'&&<section className="panel form-panel"><h2>Техника и обращение</h2>
   <dl className="facts">{[['Категория',o.category],['Модель',[o.brand,o.model].filter(Boolean).join(' ')],['Серийный номер',o.serial],['Принят',date(o.created_at)],
   ['Комплектация',o.kit],['Состояние',o.condition],['Срок диагностики',date(o.diagnosis_due)],['Визит',date(o.visit_at)],
   ['Предыдущий заказ',o.previous_id],['Выдано',date(o.issued_at)]].map(([key,val])=><div key={s(key)}><dt>{key}</dt><dd>{val||'—'}</dd></div>)}</dl>
   <div className="prose"><h3>Со слов клиента</h3><p>{o.problem}</p><h3>Диагностика</h3><p>{o.diagnosis||'Заключение ещё не сохранено.'}</p></div>
   {workshop&&<a className="button" href={'/api/orders/'+id+'/label'}>Скачать этикетку Code 128</a>}
   <details><summary>Перемещения устройства</summary><Table head={['Откуда','Куда','Передано','Принято']}>
    {d.transfers.map(row=><tr key={s(row.id)}><td>{row.from_location}</td><td>{row.to_location}</td><td>{date(row.created_at)}</td><td>{date(row.received_at)}</td></tr>)}</Table></details>
 </section>}
 {tab==='parts'&&<section className="panel form-panel"><h2>Потребности и движения</h2>
  <Table head={['Позиция','Запрошено','Поступило','Ожидается','Срок']}>{d.needs.map(n=><tr key={s(n.id)}><td>{n.name}</td><td>{n.qty}</td><td>{n.received}</td><td>{Number(n.qty)-Number(n.received)}</td><td>{date(n.expected_at)}</td></tr>)}</Table>
  {d.needs.length===0&&<Empty>Потребности ещё не созданы.</Empty>}
  {!!d.reserves.length&&<p>Резерв: {d.reserves.map(row=>row.name+' × '+row.qty).join(', ')}</p>}
  <Table head={['Движение','Деталь','Количество','Место','Дата']}>{d.stock.map(row=><tr key={s(row.id)}><td>{label(row.kind)}</td><td>{row.name}</td><td>{row.qty}</td><td>{row.location==='main'?'Основной склад':row.location}</td><td>{date(row.created_at)}</td></tr>)}</Table>
 </section>}
 {tab==='documents'&&<section className="panel form-panel"><h2>Документы заказа</h2>
  {d.documents.length===0&&<Empty>Документов пока нет.</Empty>}
  {d.documents.map(row=><details key={s(row.id)} open={row.kind==='work'}><summary>{label(row.kind)} №{row.id} · версия {row.revision} · {label(row.state)}</summary>
   <p>{row.kind==='work'?'Итого '+rub(row.total):row.reason} {row.generated_at&&<a href={'/api/orders/'+id+'/documents/'+row.id+'/pdf'}>Скачать PDF</a>}</p>
   <Table head={['Позиция','Количество','Цена']}>{(JSON.parse(s(row.lines)||'[]') as Row[]).map(line=><tr key={s(line.id)}><td>{line.name}</td><td>{line.qty} {line.unit}</td><td>{rub(line.price)}</td></tr>)}</Table>
  </details>)}</section>}
 {(tab==='overview'||tab==='documents')&&<section className="panel form-panel"><h2>Фотографии и вложения</h2>
  <div className="upload-grid">{(tab==='overview'?[...(workshop?[['intake','Фото осмотра']]:[]),['diagnosis','Фото диагностики']]:[['signed','Подписанный акт'],['issue','Подписанный документ выдачи']]).map(([key,text])=>
    <label key={key} className="upload-field">{text}<input type="file" accept={key==='intake'||key==='diagnosis'?'image/jpeg,image/png':'image/jpeg,image/png,application/pdf'} onChange={e=>{const file=e.target.files?.[0];if(file)uploadFile(key,file);e.target.value='';}}/></label>)}</div>
  {upload&&<p role="status">{upload} {percent>0&&upload==='Загрузка…'?percent+'%':''}</p>}
  <ul className="plain-list">{d.files.map(file=><li key={s(file.id)}><a href={'/api/orders/'+id+'/files/'+file.id}>{file.name}</a> <span className="muted">· {label(file.kind)}</span></li>)}</ul>
 </section>}
 {tab==='payment'&&<><section className="panel form-panel"><h2>Расчёты и сверка</h2>
  <dl className="facts"><div><dt>Сумма акта</dt><dd>{rub(total)}</dd></div><div><dt>Получено</dt><dd>{rub(paid)}</dd></div>
   <div><dt>Долг</dt><dd>{rub(Math.max(0,total-paid))}</dd></div><div><dt>Со слов клиента</dt><dd>{d.reviews[0]?rub(d.reviews[0].total):'—'}</dd></div></dl>
  <Table head={['Сумма','Способ','Основание','Дата']}>{d.payments.map(row=><tr key={s(row.id)}><td>{rub(row.amount)}</td><td>{label(row.method)}</td><td>{row.reason}</td><td>{date(row.created_at)}</td></tr>)}</Table>
  {o.payment_note&&<p>{o.payment_note}</p>}</section>
  <section className="panel form-panel"><h2>Звонки и отзывы</h2>
  <Table head={['Результат','Комментарий','Время','Перезвонить']}>{d.calls.map(row=><tr key={s(row.id)}><td>{label(row.outcome)}</td><td>{row.note}</td><td>{date(row.created_at)}</td><td>{date(row.retry_at)}</td></tr>)}</Table>
  <Table head={['Отзыв','Со слов клиента','Комментарий','Решение']}>{d.reviews.map(row=><tr key={s(row.id)}><td>{label(row.sentiment)}</td><td>{rub(row.total)}</td><td>{row.note}</td><td>{row.resolution}</td></tr>)}</Table>
  </section></>}
 {tab==='history'&&<section className="panel form-panel"><h2>История действий</h2>
  <ol className="timeline">{d.audit.map(row=><li key={s(row.id)}><b>{actionNames[s(row.action)]??row.action}</b><small>{row.name} · {date(row.created_at)}</small>
   <details><summary>Детали</summary><pre>{JSON.stringify(JSON.parse(s(row.details)),null,2)}</pre></details></li>)}</ol>
 </section>}
 </>;
}
