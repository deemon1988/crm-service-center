import {useState} from 'react';
import {api,Badge,date,Empty,ErrorBox,Form,Icon,label,rub,s,Table,useLoad,write,type Field,type Row,type User,type Values} from './ui';
import {contactFields} from './order';
import type {Go} from './main';

const field=(name:string,label:string,type='text',required=false,value?:Field['value']):Field=>({name,label,type,required,value});
const unit:[string,string][]=['шт','м','л','г','кг','час'].map(u=>[u,u]);
const defs:Record<string,{button:string,fields:Field[]}>={
 contacts:{button:'Добавить контакт',fields:contactFields},
 products:{button:'Добавить товар',fields:[field('sku','Артикул','text',true),field('name','Наименование','text',true),{...field('unit','Единица','text',true,'шт'),options:unit},
    field('retail','Розничная цена, ₽','number',true),field('purchase','Закупочная цена, ₽','number',true)]},
 suppliers:{button:'Добавить поставщика',fields:[field('name','Компания','text',true),field('phone','Телефон','tel'),field('email','Email','email'),field('note','Условия, адрес, реквизиты','textarea')]},
 services:{button:'Добавить услугу',fields:[field('code','Код','text',true),field('name','Наименование','text',true),field('category','Категория','text',true),
  {...field('unit','Единица','text',true,'шт'),options:unit},field('price','Цена, ₽','number',true),field('active','Действующая услуга','checkbox',false,true)]},
 staff:{button:'Добавить сотрудника',fields:[field('login','Логин','text',true),field('name','Имя сотрудника','text',true),field('password','Временный пароль (от 14 символов)','password',true),
  {...field('role','Роль','text',true),options:[['admin','Руководитель'],['manager','Менеджер'],['tech','Мастер']]},field('specialty','Специализация'),field('active','Активный доступ','checkbox',false,true)]},
};
const columns:Record<string,[string,string][]>={
 contacts:[['name','Клиент'],['phone','Телефон'],['company','Организация'],['discount','Скидка, %'],['history_count','Обращений']],
 products:[['sku','Артикул'],['name','Наименование'],['balance','Остаток'],['reserved','Резерв'],['available','Свободно'],['retail','Цена'],['purchase','Закупка']],
 suppliers:[['name','Компания'],['phone','Телефон'],['email','Email'],['note','Условия']],
 services:[['code','Код'],['name','Услуга'],['category','Категория'],['unit','Ед.'],['price','Цена'],['active','Активна']],
 staff:[['name','Сотрудник'],['login','Логин'],['role','Роль'],['specialty','Специализация'],['active','Активен']],
 needs:[['id','Позиция'],['order_id','Заказ'],['name','Деталь'],['qty','Нужно'],['received','Получено'],['supplier','Поставщик'],['expected_at','Ожидается']],
 documents:[['id','Документ'],['order_id','Заказ'],['client','Клиент'],['kind','Тип'],['state','Статус'],['revision','Версия'],['created_at','Дата']],
 calendar:[['stamp','Дата'],['event','Событие'],['order_id','Заказ'],['title','Название']],
 reports:[['order_id','Заказ'],['client','Клиент'],['manager','Менеджер'],['client_total','Со слов клиента'],['paid','Получено'],['sentiment','Отзыв'],['resolution','Решение'],['called_at','Звонок']],
};
const metric:Record<string,string>={intake:'Обработка обращения',sourcing:'Поиск запчастей',checking:'Проверка ремонта',completeness:'Полнота оформления',contact:'Связь с клиентом',deadline:'Срок ремонта',payment:'Сверка оплаты',quality:'Качество'};
function format(key:string,value:unknown){
 if(key.endsWith('_at')||key==='stamp')return date(value);
 if(['price','retail','purchase','client_total','paid'].includes(key))return value===null?'—':rub(value);
 if(['active','verified'].includes(key))return value?'Да':'Нет';
 if(['role','kind','state','sentiment','event'].includes(key))return label(value);
 return value==null||value===''?'—':String(value);
}
export function Directory({section,title,user,go}:{section:string,title:string,user:User,go:Go}){
 const [search,setSearch]=useState('');
 const [applied,setApplied]=useState('');
 const [edit,setEdit]=useState<Row>();
 const [extra,setExtra]=useState('');
 const [history,setHistory]=useState<{name:string,rows:Row[]}>();
 const [report,setReport]=useState('');
 const [csvMsg,setCsvMsg]=useState('');
 const [filter,setFilter]=useState('');
 const isReports=section==='reports', isKpi=section==='kpi';
 const base=isReports?'/reports?'+filter:isKpi?'/kpi?'+filter:'/directory/'+section+'?search='+encodeURIComponent(applied);
 const list=useLoad(()=>isKpi?api<{rows:Row[],rule:string}>(base).then(result=>result.rows):api<Row[]>(base),[base]);
 const outbox=useLoad(()=>section==='settings'?api<Row[]>('/directory/outbox'):Promise.resolve([]),[section]);
 const def=defs[section];
 const canEdit=Boolean(def)&&user.role!=='tech'&&(section!=='services'||user.role==='admin'||user.priceAccess)&&(section!=='products'||user.role==='admin'||user.stockAccess);
 const selected=columns[section]?.filter(([key])=>!(key==='purchase'&&user.role==='tech'))??[];
 const fields=def?.fields.filter(f=>!(section==='staff'&&edit?.id&&f.name==='login')).map(f=>({
   ...f,required:section==='staff'&&edit?.id&&f.name==='password'?false:f.required,value:edit?.[f.name]??f.value
 }))??[];
 if(section==='settings')return <>
  <header className="page-title"><div><h1>{title}</h1><p>Печатные формы, импорт и сообщения</p></div></header>
  <ErrorBox text={list.error}/><section className="panel form-panel"><h2>Реквизиты сервиса</h2>
  {list.data?.map(row=><details key={s(row.key)}><summary>{{service_name:'Реквизиты',service_contact:'Публичный контакт',service_terms:'Утверждённые условия ремонта'}[s(row.key)]??row.key}</summary>
   <Form fields={[field('value','Значение','textarea',true,s(row.value))]} submit={(b,k)=>write('/directory/settings',{...b,key:row.key},k)}/></details>)}
  {list.data?.length===0&&<Form fields={[{name:'key',label:'Параметр',options:[['service_name','Реквизиты'],['service_contact','Публичный контакт'],['service_terms','Условия ремонта']],required:true},field('value','Значение','textarea',true)]}
   submit={async (b,k)=>{await write('/directory/settings',b,k);list.refresh();}}/>}
  {!!list.data?.length&&list.data.length<3&&<Form fields={[{name:'key',label:'Добавить параметр',options:[['service_name','Реквизиты'],['service_contact','Публичный контакт'],['service_terms','Условия ремонта']],required:true},field('value','Значение','textarea',true)]}
   submit={async (b,k)=>{await write('/directory/settings',b,k);list.refresh();}}/>}
  </section>
  <section className="panel form-panel"><h2>Импорт заказов и услуг</h2><p className="muted">JSON согласованного формата. Сначала запустите предварительную проверку.</p>
   <Form fields={[{name:'format',label:'Формат',options:[['orders-v1','Заказы'],['services-v1','Услуги']],required:true},field('raw','Массив записей JSON','textarea',true),field('preview','Только предварительная проверка','checkbox',false,true)]}
    button="Проверить или загрузить" submit={async (b,k)=>{const rows:unknown=JSON.parse(s(b.raw));const response=await write('/import',{format:b.format,preview:b.preview,rows},k);setReport(JSON.stringify(response,null,2));}}/>
   {report&&<pre>{report}</pre>}</section>
  <section className="panel form-panel"><h2>Очередь сообщений</h2><ErrorBox text={outbox.error}/>
   <Table head={['Заказ','Канал','Статус','Попытки','Следующая попытка']}>{outbox.data?.map(row=><tr key={s(row.id)}><td>№{row.order_id}</td><td>{row.channel}</td><td>{label(row.status)}</td><td>{row.attempts}</td><td>{date(row.next_attempt)}</td></tr>)}</Table>
   {outbox.data?.length===0&&<Empty/>}
  </section></>;
 if(isKpi)return <><header className="page-title"><div><h1>{title}</h1><p>Календарные нормативы из ТЗ · демонстрационный расчёт</p></div></header>
  <section className="panel form-panel"><h2>Период оценки</h2><PeriodForm submit={setFilter}/></section>
  <section className="panel form-panel"><ErrorBox text={list.error}/><Table head={['Сотрудник','Показатель','Оценено','Успешно','Ожидает','Без даты','Результат','Итог']}>
  {list.data?.map(row=><tr key={s(row.employee)+s(row.metric)}><td>{row.name}</td><td>{metric[s(row.metric)]}</td><td>{row.evaluated}</td><td>{row.success}</td><td>{row.waiting}</td><td>{row.missing}</td>
   <td>{row.score==null?'Нет данных':row.score+'%'}</td><td>{row.overall==null?'Нет данных':row.overall+'%'}</td></tr>)}</Table>
  {list.data?.length===0&&<Empty>За выбранный период нет данных.</Empty>}</section></>;
 return <>
  <header className="page-title"><div><h1>{title}</h1><p>{{contacts:'Карточки клиентов, скидки и история ремонтов',products:'Остатки, резервы и цены',needs:'Потребности, закупки и ожидаемые поступления',documents:'Квитанции, акты и версии',calendar:'Визиты, диагностика, ремонт и поставки',reports:'Звонки, отзывы и сверка оплат'}[section]??'Справочник сервиса'}</p></div>
   {canEdit&&<button className="primary" onClick={()=>{setEdit({});setExtra('');}}><Icon name="plus" size={18}/>{def.button}</button>}
   {isReports&&<a className="button" href={'/api/reports?csv=true&'+filter}>Скачать CSV</a>}</header>
  {isReports&&<section className="panel form-panel"><h2>Фильтры отчёта</h2><PeriodForm reports submit={setFilter}/></section>}
  {section==='documents'&&<section className="panel form-panel"><h2>Оформление по номеру заказа</h2>
   <Form fields={[field('id','Номер заказа','id',true),{name:'kind',label:'Тип документа',required:true,value:'work',options:[['work','Акт выполненных работ'],['defect','Акт неисправности'],['receipt','Квитанция'],['issue','Документ выдачи']]},field('reason','Причина создания новой версии')]}
    button="Открыть черновик" submit={async (b,k)=>{
      const current=await api<{order:Row}>('/orders/'+b.id);
      await write('/orders/'+b.id+'/actions/document',{version:current.order.version,kind:b.kind,reason:b.reason},k);
      go('/orders/'+b.id+'#documents');
    }}/></section>}
  {section==='products'&&(user.role==='admin'||user.stockAccess)&&<button className="button margin-y" onClick={()=>{setExtra('stock');setEdit(undefined);}}>Оприходовать товар</button>}
  {extra==='stock'&&<section className="panel form-panel"><h2>Приход на основной склад</h2><Form fields={[
    {...field('product_id','Товар','id',true),options:list.data?.map(row=>[s(row.id),s(row.name)])??[]},field('qty','Количество','number',true),field('reason','Основание','text',true)]}
    submit={async (b,k)=>{await write('/directory/stock-in',b,k);setExtra('');list.refresh();}}/></section>}
  {edit&&canEdit&&<section className="panel form-panel"><div className="action-head"><h2>{edit.id?'Изменить запись':def.button}</h2><button className="subtle" onClick={()=>setEdit(undefined)} aria-label="Закрыть форму"><Icon name="close"/></button></div>
   <Form key={s(edit.id)||'new'} fields={fields} submit={async (b,k)=>{await write('/directory/'+section,{...b,id:edit.id??null},k);setEdit(undefined);list.refresh();}}/></section>}
  {history&&<section className="panel form-panel"><div className="action-head"><h2>История · {history.name}</h2><button onClick={()=>setHistory(undefined)}>Закрыть</button></div>
   {history.rows.length===0?<Empty>Ремонтов пока нет.</Empty>:history.rows.map(row=><button type="button" className="subtle" key={s(row.id)} onClick={()=>go('/orders/'+row.id)}>№{row.id} · {row.title}</button>)}</section>}
  <section className="panel form-panel">
   {section==='services'&&canEdit&&<div style={{display:'flex',flexWrap:'wrap',gap:10,alignItems:'center',marginBottom:12,padding:'10px 12px',background:'#f8fafc',borderRadius:8,border:'1px solid #e2e8f0'}}>
    <strong style={{fontSize:13}}>Импорт прайса из CSV:</strong>
    <input type="file" accept=".csv,text/csv" aria-label="Загрузить CSV прайс" onChange={async e=>{
     const f=e.target.files?.[0];if(!f)return;
     setCsvMsg('Загрузка…');setReport('');
     try{
      const fd=new FormData();fd.append('file',f);
      const res=await fetch('/api/services/import-csv',{method:'POST',headers:{'X-CRM-Request':'1'},body:fd});
      const data=await res.json();
      if(!res.ok)throw new Error(data?.error||'Ошибка импорта CSV');
      setCsvMsg(`Импортировано: ${data.imported}, пропущено: ${data.skipped}`);
      list.refresh();
     }catch(err){setCsvMsg('');setReport(err instanceof Error?err.message:String(err));}
     e.target.value='';
    }}/>
    {csvMsg&&<span className="muted" style={{fontSize:13}}>{csvMsg}</span>}
   </div>}
   {['contacts','products','suppliers','services','documents'].includes(section)&&<form className="search margin-y" onSubmit={e=>{e.preventDefault();setApplied(search);}}>
    <Icon name="search" size={18}/><input aria-label="Поиск по разделу" placeholder="Поиск" value={search} onChange={e=>setSearch(e.target.value)}/><button>Найти</button></form>}
   <ErrorBox text={list.error}/><ErrorBox text={report}/>
   {!list.data&&!list.error&&<p className="loading">Загрузка…</p>}
   {selected.length>0&&<Table head={[...selected.map(([,text])=>text),...(canEdit?['Действия']:[])]}>
   {list.data?.map((row,i)=><tr key={s(row.id)||i}>{selected.map(([key])=><td key={key}>
    {key==='order_id'?<button className="text-button" onClick={()=>go('/orders/'+row.order_id)}>№{row.order_id}</button>:key==='state'?<Badge state={row.state}/>:format(key,row[key])}</td>)}
    {canEdit&&<td><div className="inline"><button className="subtle" onClick={()=>{setEdit(row);setExtra('');}}>Изменить</button>
    {section==='contacts'&&<button className="subtle" onClick={async()=>{try{setReport('');setHistory({name:s(row.name),rows:await api<Row[]>('/contacts/'+row.id+'/orders')});}catch(e){setReport(String(e));}}}>История</button>}</div></td>}</tr>)}
   </Table>}
   {list.data?.length===0&&<Empty/>}
  </section>
 </>;
}
function PeriodForm({submit,reports=false}:{submit:(v:string)=>void,reports?:boolean}){
 return <Form fields={[field('from','С даты','date'),field('to','По дату включительно','date'),
 ...(reports?[{...field('sentiment','Отзыв'),options:[['positive','Положительный'],['neutral','Нейтральный'],['negative','Отрицательный']] as [string,string][]},field('disputed','Показать расхождения и претензии','checkbox')]:[])]}
 button="Применить" submit={async(v:Values)=>{
  const query=new URLSearchParams();
  if(v.from)query.set('from',new Date(s(v.from)+'T00:00:00').toISOString());
  if(v.to){const end=new Date(s(v.to)+'T00:00:00');end.setDate(end.getDate()+1);query.set('to',end.toISOString());}
  if(v.sentiment)query.set('sentiment',s(v.sentiment));
  if(v.disputed)query.set('disputed','true');
  submit(query.toString());
 }}/>;
}
