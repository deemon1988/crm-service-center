import {useEffect,useState} from 'react';
import {createRoot} from 'react-dom/client';
import QRCode from 'qrcode';
import {api,Badge,date,Empty,ErrorBox,Form,Icon,kinds,label,s,stateLabels,Table,useLoad,write,type Row,type User} from './ui';
import {CreateOrder,OrderCard} from './order';
import {Directory} from './directory';
import './style.css';

const nav=[
 ['Обзор','/','grid'],['Приём техники','/intake','box'],['Заявки мастеру','/orders','list'],['Заявки на запчасти','/needs','wrench'],
 ['Контакты','/contacts','users'],['Товары и склад','/products','box'],['Поставщики','/suppliers','box'],['Стоимость услуг','/services','list'],
 ['Акты','/documents','file'],['Календарь','/calendar','cal'],['Мои отчёты','/reports','chart'],['KPI сотрудников','/kpi','chart'],
 ['Сотрудники','/staff','users'],['Настройки','/settings','settings'],
];
function Login({onLogin}:{onLogin:(user:User)=>void}){
 const [pending,setPending]=useState<{login:string,password:string}|null>(null);
 return <main className="login">
  <div className="login-mark"><span className="brand-icon"><Icon name="wrench" size={23}/></span><strong>Контур сервиса</strong></div>
  <div className="login-card"><h1>Вход в CRM</h1><p className="muted">{pending?'Введите 6-значный код из приложения-аутентификатора.':'Введите данные вашей учётной записи.'}</p>
  {!pending?<Form fields={[{name:'login',label:'Логин',required:true},{name:'password',label:'Пароль',type:'password',required:true}]}
    button="Войти" submit={async value=>{
      const res=await api<User&{requiresTwoFactor?:boolean}>('/login','POST',value);
      if(res.requiresTwoFactor){setPending({login:String(value.login||''),password:String(value.password||'')});return;}
      onLogin(res);
    }}/>:
   <>
    <Form fields={[{name:'code',label:'Код 2FA (6 цифр)',required:true}]}
      button="Подтвердить" submit={async value=>onLogin(await api<User>('/login','POST',{...pending,code:value.code}))}/>
    <button type="button" className="subtle" style={{marginTop:8,width:'100%'}} onClick={()=>setPending(null)}>Назад</button>
   </>}
  </div>
 </main>;
}
function TwoFactorModal({user,onChange,onClose}:{user:User&{totpEnabled?:boolean,totp_enabled?:boolean},onChange:(enabled:boolean)=>void,onClose:()=>void}){
 const [setup,setSetup]=useState<{secret:string,qr:string}|null>(null);
 const [showManual,setShowManual]=useState(false);
 const [err,setErr]=useState('');
 const enabled=Boolean(user.totpEnabled??user.totp_enabled);
 return <div style={{position:'fixed',inset:0,background:'rgba(15,23,42,.45)',display:'grid',placeItems:'center',zIndex:50,padding:16}} onClick={onClose}>
  <div className="login-card" style={{maxWidth:420,width:'100%',margin:0}} onClick={e=>e.stopPropagation()}>
   <div style={{display:'flex',justifyContent:'space-between',alignItems:'center',marginBottom:12}}>
    <h2 style={{margin:0}}>Двухфакторная защита (2FA)</h2>
    <button type="button" className="subtle" onClick={onClose}>✕</button>
   </div>
   {err&&<ErrorBox text={err}/>}
   {enabled?<>
    <p className="muted">2FA включена для аккаунта <b>{user.login}</b>. Вы можете полностью удалить привязку 2FA.</p>
    <Form fields={[{name:'password',label:'Текущий пароль',type:'password',required:true},{name:'code',label:'Код 2FA (6 цифр)',required:true}]}
      button="Удалить 2FA" submit={async value=>{await api('/2fa/disable','POST',value);onChange(false);onClose();}}/>
   </>:<>
    {!setup?<>
     <p className="muted">Добавьте дополнительную защиту входа с помощью одноразовых кодов (Google Authenticator, Яндекс Ключ и др.).</p>
     <button type="button" className="primary" style={{width:'100%'}} onClick={async()=>{try{setErr('');const res=await api<{secret:string,otpauthUrl:string}>('/2fa/setup','POST');const qr=await QRCode.toDataURL(res.otpauthUrl,{width:200,margin:1});setSetup({secret:res.secret,qr});}catch(e:any){setErr(e?.message||'Ошибка настройки 2FA');}}}>Настроить 2FA</button>
    </>:<>
     <p className="muted">Отсканируйте QR-код в приложении-аутентификаторе:</p>
     <div style={{display:'flex',justifyContent:'center',margin:'12px 0'}}><img src={setup.qr} alt="QR-код для 2FA" width={200} height={200} style={{borderRadius:8,border:'1px solid #e2e8f0'}}/></div>
     <div style={{marginBottom:12,textAlign:'center'}}>
      <button type="button" className="subtle" style={{fontSize:12}} onClick={()=>setShowManual(!showManual)}>{showManual?'Скрыть ключ':'Не получается отсканировать? Ввести ключ вручную'}</button>
      {showManual&&<div style={{marginTop:8,padding:'8px 10px',background:'#f1f5f9',borderRadius:8,fontFamily:'monospace',fontSize:13,wordBreak:'break-all'}}>{setup.secret}</div>}
     </div>
     <Form fields={[{name:'code',label:'Код подтверждения (6 цифр)',required:true}]}
       button="Включить 2FA" submit={async value=>{await api('/2fa/enable','POST',value);onChange(true);onClose();}}/>
    </>}
   </>}
  </div>
 </div>;
}

function PublicStatus({token}:{token:string}){
 const result=useLoad(()=>api<Row>('/public/'+encodeURIComponent(token)),[token]);
 return <main className="login"><div className="login-mark"><span className="brand-icon"><Icon name="wrench"/></span>Контур сервиса</div>
  <div className="login-card"><h1>Статус ремонта</h1><ErrorBox text={result.error}/>
  {result.data&&<><h2>Заказ №{result.data.id}</h2><Badge state={result.data.state}/><p>Обновлено {date(result.data.updated_at)}</p><p>Срок {date(result.data.deadline)}</p><p>{result.data.service_contact}</p></>}</div></main>;
}
export type Go=(path:string)=>void;
function Link({path,go,children,className,current}:{path:string,go:Go,children:React.ReactNode,className?:string,current?:boolean}){
 return <a className={className} href={path} aria-current={current?'page':undefined} onClick={e=>{if(e.metaKey||e.ctrlKey||e.shiftKey||e.altKey||e.button!==0)return;e.preventDefault();go(path);}}>{children}</a>;
}
const stats=[
 {key:'active',label:'Активные заказы',icon:'list',view:'violet'},
 {key:'parts',label:'Ожидают запчасти',icon:'box',view:'amber'},
 {key:'review',label:'На проверке',icon:'check',view:'blue'},
 {key:'overdue',label:'Просроченные',icon:'clock',view:'rose'},
];
function Dashboard({go,user}:{go:Go,user:User}){
 const overview=useLoad(()=>api<Row>('/overview'),[]);
 const result=useLoad(()=>api<{rows:Row[]}>('/orders?filter=active'),[]);
 const greeting=user.name.split(' ')[0];
 return <>
  <div className="hero"><div><p className="eyebrow">{new Intl.DateTimeFormat('ru-RU',{weekday:'long',day:'numeric',month:'long'}).format(new Date())}</p>
   <h1>Рабочий обзор</h1><p>Здравствуйте, {greeting}. Здесь всё, что требует внимания в сервисе.</p></div>
   {user.role!=='tech'&&<Link go={go} path="/new?kind=visit" className="button primary"><Icon name="plus" size={18}/> Новая заявка</Link>}</div>
  <ErrorBox text={overview.error||result.error}/>
  <div className="stats">{stats.map(item=><Link className="stat" key={item.key} go={go} path={'/orders?filter='+item.key}>
    <div><span className={'stat-icon '+item.view}><Icon name={item.icon}/></span><Icon name="arrow" size={16}/></div>
    <strong>{overview.data?.[item.key]??'—'}</strong><span>{item.label}</span>
  </Link>)}</div>
  <div className="dashboard-grid"><section className="panel"><div className="panel-title"><div><h2>Последние заявки</h2><p>Активные ремонты и выезды</p></div>
   <Link go={go} path="/orders" className="button subtle">Все заявки <Icon name="arrow" size={15}/></Link></div>
   <OrderList rows={result.data?.rows.slice(0,6)} go={go} compact/></section>
   <aside className="panel queue"><div className="panel-title"><div><h2>Очереди</h2><p>Быстрые фильтры</p></div></div>
    {[['unassigned','Без мастера','users'],['diagnosis_overdue','Просрочена диагностика','clock'],['closed','Завершённые','check']].map(([key,title,icon])=>
    <Link go={go} path={'/orders?filter='+key} className="queue-row" key={key}><span className="stat-icon neutral"><Icon name={icon} size={17}/></span><span>{title}</span><b>{overview.data?.[key]??'—'}</b></Link>)}
    <Link go={go} path="/calendar" className="button subtle queue-calendar"><Icon name="cal" size={18}/> Календарь сроков</Link>
   </aside></div>
 </>;
}
function OrderList({rows,go,compact=false}:{rows?:Row[],go:Go,compact?:boolean}){
 if(!rows)return <p className="loading">Загрузка заказов…</p>;
 if(!rows.length)return <Empty>Заказы не найдены.</Empty>;
 return <div className="order-list">
  <div className="order-row order-head"><span>Заказ</span><span>Клиент</span><span>Статус</span><span>{compact?'Срок':'Мастер и срок'}</span><span/></div>
  {rows.map(o=><Link go={go} path={'/orders/'+o.id} key={s(o.id)} className="order-row">
   <span className="cell-order"><b>{o.title}</b><small>№{o.id} · {label(o.kind)}</small></span><span className="cell-client"><span className="mobile-label">Клиент</span>{o.client}<small>{o.model||o.category}</small></span>
   <span className="cell-status"><Badge state={o.state}/></span>
   <span className={'cell-deadline '+(o.deadline&&new Date(s(o.deadline))<new Date()&&o.state!=='closed'&&o.state!=='cancelled'?'overdue':'')}>
     <span className="mobile-label">Срок</span>{date(o.deadline)}{!compact&&<small>{o.technician||'Без мастера'}</small>}
   </span><span className="row-arrow"><Icon name="arrow" size={16}/></span>
  </Link>)}
 </div>;
}
function OrdersPage({route,go,user}:{route:string,go:Go,user:User}){
 const url=new URL(route,location.origin);
 const isIntake=url.pathname==='/intake';
 const search=url.searchParams.get('search')??'';
 const filter=url.searchParams.get('filter')??'';
 const page=Number(url.searchParams.get('page')??1);
 const [typed,setTyped]=useState(search);
 useEffect(()=>setTyped(search),[search]);
 const query=new URLSearchParams({filter:isIntake?'workshop':filter,search,page:String(page)});
 const result=useLoad(()=>api<{rows:Row[],count:number,page:number}>('/orders?'+query),[query.toString()]);
 function update(next:{search?:string,filter?:string,page?:number}){
  const params=new URLSearchParams({search:next.search??search,filter:next.filter??filter,page:String(next.page??1)});
  go(url.pathname+'?'+params);
 }
 return <><header className="page-title"><div><h1>{isIntake?'Приём техники':'Заявки мастеру'}</h1>
   <p>{isIntake?'Устройства в мастерской и документы приёма':'Ремонты, выезды и распределение между мастерами'}</p></div>
  {user.role!=='tech'&&<Link go={go} path={'/new?kind='+(isIntake?'workshop':'visit')} className="button primary"><Icon name="plus" size={18}/>{isIntake?'Создать заказ':'Новая заявка'}</Link>}</header>
  <section className="panel"><div className="toolbar">
   <form onSubmit={e=>{e.preventDefault();update({search:typed});}} className="search"><Icon name="search" size={18}/><input aria-label="Поиск по заказам" placeholder="Номер, клиент, модель, телефон" value={typed} onChange={e=>setTyped(e.target.value)}/><button type="submit">Найти</button></form>
   {!isIntake&&<select aria-label="Фильтр заказов" value={filter} onChange={e=>update({filter:e.target.value})}><option value="">Все заказы</option>
   {[...Object.entries(stateLabels),['active','Активные'],['overdue','Просроченные'],['unassigned','Без мастера'],['diagnosis_overdue','Просрочена диагностика']].map(([key,v])=><option key={key} value={key}>{v}</option>)}</select>}
   <button type="button" className="subtle" onClick={()=>result.refresh()} aria-label="Обновить список"><Icon name="refresh" size={20}/></button>
   <Link go={go} path="/calendar" className="button subtle"><Icon name="cal" size={18}/> Календарь</Link>
  </div>
  <ErrorBox text={result.error}/><OrderList rows={result.data?.rows} go={go}/>
  <div className="pager"><span>{result.data?.count??0} заказов</span>{(search||filter)&&<button onClick={()=>go(url.pathname)}>Сбросить фильтры</button>}
  <button onClick={()=>update({page:page-1})} disabled={page<=1}>Назад</button><span>Страница {page}</span>
  <button onClick={()=>update({page:page+1})} disabled={page*20>=(result.data?.count??0)}>Далее</button></div></section>
 </>;
}
function Notices({go}:{go:Go}){
 const view=useLoad(()=>api<Row[]>('/directory/notices'),[]);
 return <><div className="page-title"><div><h1>Уведомления</h1><p>Назначения, запчасти и проверка заказов</p></div>
  <button onClick={async()=>{await api('/notices/read','POST');view.refresh();}}>Отметить прочитанными</button></div>
  <section className="panel"><ErrorBox text={view.error}/><Table head={['Событие','Заказ','Время','Прочитано']}>
   {view.data?.map(n=><tr key={s(n.id)}><td>{n.message}</td><td><Link go={go} path={'/orders/'+n.order_id}>№{n.order_id}</Link></td><td>{date(n.created_at)}</td><td>{n.read_at?'Да':'Нет'}</td></tr>)}</Table>
   {view.data?.length===0&&<Empty/>}</section></>;
}
function App(){
 const [user,setUser]=useState<User>();
 const [route,setRoute]=useState(location.pathname+location.search+location.hash);
 const [ready,setReady]=useState(false);
 const [menu,setMenu]=useState(false);
 const [twoFactorOpen,setTwoFactorOpen]=useState(false);
 const publicToken=location.pathname.match(/^\/status\/([a-f0-9]+)$/)?.[1];
 useEffect(()=>{if(publicToken)return;api<User>('/me').then(setUser).catch(()=>{}).finally(()=>setReady(true));},[publicToken]);
 useEffect(()=>{const pop=()=>{setRoute(location.pathname+location.search+location.hash);setMenu(false);};window.addEventListener('popstate',pop);return()=>window.removeEventListener('popstate',pop);},[]);
 const go:Go=path=>{if(path!==route)history.pushState(null,'',path);setRoute(path);setMenu(false);window.scrollTo(0,0);};
 const notices=useLoad(()=>user?api<Row[]>('/directory/notices'):Promise.resolve([]),[user?.id,route]);
 const unread=notices.data?.filter(n=>!n.read_at).length??0;
 if(publicToken)return <PublicStatus token={publicToken}/>;
 if(!ready)return <main className="loading">Загрузка…</main>;
 if(!user)return <Login onLogin={setUser}/>;
 const path=route.split(/[?#]/)[0];
 const active=path.startsWith('/orders')?'Заявки мастеру':nav.find(([,p])=>p===path)?.[0]??'Заказ';
 const initials=user.name.split(' ').map(item=>item[0]).slice(0,2).join('');
 let page;
 if(path==='/')page=<Dashboard go={go} user={user}/>;
 else if(path==='/orders'||path==='/intake')page=<OrdersPage route={route} go={go} user={user}/>;
 else if(path==='/new'&&user.role!=='tech')page=<CreateOrder key={route} kind={route.includes('workshop')?'workshop':'visit'} go={go}/>;
 else if(/^\/orders\/\d+$/.test(path))page=<OrderCard key={route} id={Number(path.split('/')[2])} go={go} user={user}/>;
 else if(path==='/notices')page=<Notices go={go}/>;
 else if(path==='/password')page=<section className="panel form-panel"><h1>Смена пароля</h1><Form fields={[{name:'current',label:'Текущий пароль',type:'password',required:true},{name:'password',label:'Новый пароль',type:'password',required:true}]} submit={async value=>{await api('/password','POST',value);setUser(undefined);go('/');}}/></section>;
 else if(nav.some(([,p])=>p===path))page=<Directory key={path} section={path.slice(1)} title={active} go={go} user={user}/>;
 else page=<Empty>Раздел не найден.</Empty>;
 return <div className="shell">
  <aside className={'sidebar '+(menu?'visible':'')}>
   <Link path="/" go={go} className="brand"><span className="brand-icon"><Icon name="wrench" size={20}/></span><span><b>Контур сервиса</b><small>Сервисный центр</small></span></Link>
   <nav aria-label="Разделы CRM">
    {nav.filter(([,p])=>!(user.role==='tech'&&['/contacts','/suppliers','/reports','/staff','/settings'].includes(p))
     &&!(user.role==='manager'&&['/staff','/settings'].includes(p))).map(([name,p,icon])=><Link go={go} path={p} key={p}
      className="nav-link" current={p===path||p==='/orders'&&path.startsWith('/orders/')}><Icon name={icon} size={17}/>{name}</Link>)}
   </nav>
   <Link go={go} path="/password" className="sidebar-profile"><span className="avatar">{initials}</span><span><b>{user.name}</b><small>{kinds[user.role]}</small></span></Link>
  </aside>
  {menu&&<button className="backdrop" onClick={()=>setMenu(false)} aria-label="Закрыть меню"/>}
  <div className="workspace">
   <header className="top"><button type="button" className="mobile-menu subtle" aria-label="Меню" aria-expanded={menu} onClick={()=>setMenu(!menu)}><Icon name="menu"/></button>
    <span className="crumb">CRM <Icon name="arrow" size={13}/> <b>{active}</b></span>
    <div className="top-actions">
     <Link go={go} path="/notices" className="button subtle icon-button"><Icon name="bell"/><span className="sr-only">Уведомления</span>{unread>0&&<small className="unread">{unread}</small>}</Link>
     <button type="button" className="subtle" onClick={()=>setTwoFactorOpen(true)}>2FA</button>
     <button className="subtle icon-button" aria-label="Выйти" onClick={async()=>{await api('/logout','POST');setUser(undefined);go('/');}}><Icon name="logout"/></button>
    </div></header>
   <main className="content">{page}</main>
   {twoFactorOpen&&<TwoFactorModal user={user} onChange={totpEnabled=>setUser({...user,totpEnabled,totp_enabled:totpEnabled} as User)} onClose={()=>setTwoFactorOpen(false)}/>}
  </div>
 </div>;
}
createRoot(document.getElementById('root')!).render(<App/>);
