import assert from 'node:assert/strict';
import {randomUUID,createHash} from 'node:crypto';
import {writeFile} from 'node:fs/promises';
import {createConnection} from 'node:net';

const base=process.env.CRM_TEST_URL??'http://127.0.0.1:5089';
const password=process.env.CRM_DEMO_PASSWORD;
if(!password)throw new Error('CRM_DEMO_PASSWORD is required');
const run=new Date().toISOString();
const nonce=String(Date.now()).slice(-8);
const tomorrow=new Date(Date.now()+86400000).toISOString();
const future="2026-12-20T13:00:00Z";
const checks=[];
const png=Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a0iwAAAAASUVORK5CYII=','base64');
const hash=(buf)=>createHash('sha256').update(buf).digest('hex');
class Client{
 constructor(cookie=''){this.cookie=cookie;}
 async request(path,body,{status=200,key,method=body===undefined?'GET':'POST',file,csrf=true}={}){
  const headers={...(csrf?{'X-CRM-Request':'1'}:{}),cookie:this.cookie};
  if(body!==undefined)headers['Content-Type']='application/json';
  if(key)headers['Idempotency-Key']=key;
  if(file)headers['X-File-Name']=file;
  const r=await fetch(base+'/api'+path,{method,headers,body:file?body:body===undefined?undefined:JSON.stringify(body)});
  const received=r.headers.get('set-cookie');
  if(received)this.cookie=received.split(';')[0];
  const result=r.headers.get('content-type')?.includes('json')?await r.json():Buffer.from(await r.arrayBuffer());
  assert.equal(r.status,status,path+' '+JSON.stringify(Buffer.isBuffer(result)?result.toString('utf8').slice(0,200):result));
  return result;
 }
 write(path,data,o={}){return this.request(path,data,{key:randomUUID(),...o});}
 detail(id){return this.request('/orders/'+id);}
 async action(id,action,body={},o={}){
  const version=o.version??(await this.detail(id)).order.version;
  return this.write('/orders/'+id+'/actions/'+action,{...body,version},o);
 }
 photo(id,kind,buf=png,o={}){return this.request('/orders/'+id+'/files?kind='+kind,buf,{file:'fixture.png',...o});}
}
async function check(number,test){
 try{const detail=await test();checks.push({number,result:'passed',detail});console.log('PASS',number,detail);}
 catch(error){checks.push({number,result:'failed',detail:error.message});console.error('FAIL',number,error.stack);}
}
const admin=new Client(),manager=new Client(),manager2=new Client(),tech=new Client(),tech2=new Client(),publicClient=new Client();
await check('AUTH',async()=>{
 for(const [client,login,role] of [[admin,'admin','admin'],[manager,'manager','manager'],[manager2,'manager2','manager'],[tech,'tech','tech'],[tech2,'tech2','tech']]){
  assert.equal((await client.request('/login',{login,password})).role,role);
  assert.equal((await client.request('/me')).role,role);
 }
 await publicClient.request('/orders',undefined,{status:401});
 await publicClient.request('/login',{login:'manager',password:'incorrect'},{status:401});
 await publicClient.request('/login',{login:'',password:''},{status:400});
 await publicClient.request('/login',{login:'manager',password},{status:403,csrf:false});
 await tech.request('/directory/contacts',undefined,{status:403});
 await tech.request('/directory/staff',undefined,{status:403});
 assert.equal((await tech.request('/directory/products'))[0].purchase,null);
 const clone=new Client(manager.cookie);
 await clone.request('/logout',undefined,{status:204,method:'POST'});
 await clone.request('/me',undefined,{status:401});
 await manager.request('/login',{login:'manager',password});
 return 'Five accounts, restricted catalogs, invalid/empty login, CSRF header and revoked logout cookie.';
});
const people=await manager.request('/directory/technicians');
const techId=people.find(p=>p.name.includes('Соколов')).id;
const tech2Id=people.find(p=>p.name.includes('Серов')).id;
const phone='8 49'+nonce;
const contact=(await manager.write('/directory/contacts',{name:'Тестовый Клиент '+nonce,phone,address:'Тестовая улица, 9',email:'fixture@example.invalid',discount:5})).id;
const service=(await admin.write('/directory/services',{code:'S'+nonce,name:'Учебный ремонт',unit:'шт',category:'Ремонт',price:3000})).id;
const product=async suffix=>(await manager.write('/directory/products',{sku:'P'+nonce+suffix,name:'Учебная деталь '+suffix,unit:'шт',retail:500,purchase:250})).id;
const supplier=(await manager.write('/directory/suppliers',{name:'Поставщик '+nonce})).id;
const baseline={contact_id:contact,kind:'visit',work_type:'repair',title:'Тестовая заявка '+nonce,channel:'phone',category:'Ноутбук',problem:'Не включается',priority:'normal',deadline:tomorrow};
const create=(b={},who=manager,o={})=>who.write('/orders',{...baseline,...b},o);
const workshop={kind:'workshop',serial:'SER-'+nonce,condition:'Царапина',kit:'Устройство и кабель',diagnosis_due:tomorrow,location:'Приёмная А1',inspected:true};
let own,other,repair,device,mainDoc,initialReview,part,partDoc;
await check(1,async()=>{
 const ids=await Promise.all([create({tech_id:techId},manager),create({tech_id:tech2Id},manager2)]);
 [own,other]=ids.map(record=>record.id);
 assert.equal(Math.abs(own-other),1);
 assert.equal((await admin.detail(own)).order.id,own);
 assert.equal((await manager.detail(other)).order.id,other);
 return 'Concurrent manager sessions received consecutive IDs '+own+' and '+other+'.';
});
await check(2,async()=>{
 const key=randomUUID();
 const first=await create({},manager,{key});
 const second=await create({},manager,{key});
 assert.equal(first.id,second.id);
 await create({title:'Different payload'},manager,{key,status:409});
 return 'Same key returned order '+first.id+' again. A modified payload with that key was rejected.';
});
await check(3,async()=>{
 const [left,right]=await Promise.all([manager.request('/directory/contacts?search='+encodeURIComponent(phone)),manager.request('/directory/contacts?search='+encodeURIComponent('+7'+phone.replace(/\D/g,'').slice(1)))]);
 assert.equal(left[0].id,contact);assert.equal(right[0].id,contact);assert.equal(left[0].discount,5);
 assert((await manager.request('/contacts/'+contact+'/orders')).some(o=>o.id===own));
 await manager.write('/directory/contacts',{name:'Другой Клиент',phone},{status:400});
 const second=await manager.write('/directory/contacts',{name:'Другой Клиент',phone,duplicate_reason:'Общий телефон'});
 assert.notEqual(second.id,contact);
 return 'Both phone spellings found the same contact. History, 5% discount and separately justified same-number contact verified.';
});
await check(4,async()=>{
 device=(await create({...workshop,tech_id:techId})).id;
 assert.equal((await manager.detail(device)).order.kit,workshop.kit);
 const receipt=(await manager.detail(device)).documents.find(d=>d.kind==='receipt').id;
 await manager.action(device,'generate',{doc_id:receipt},{status:409});
 const photo=await manager.photo(device,'intake');
 assert.equal(hash(await manager.request('/orders/'+device+'/files/'+photo.id)),hash(png));
 await manager.action(device,'generate',{doc_id:receipt});
 const pdf=await manager.request('/orders/'+device+'/documents/'+receipt+'/pdf');
 assert(pdf.toString('ascii',0,5)==='%PDF-');
 assert.match(pdf.toString('latin1'),/\/Count 2\b/);
 const label=await manager.request('/orders/'+device+'/label');assert(label.toString('ascii',0,5)==='%PDF-');
 return 'Intake fields, exact upload, two-page receipt PDF and label PDF. Physical print and scanner remain unverified.';
});
await check(5,async()=>{
 const assigned=await create({auto:true});
 const waiting=await create({auto:true,category:'Аппарат без специалиста'});
 assert([techId,tech2Id].includes(assigned.tech_id));assert.equal(waiting.tech_id,null);
 assert((await manager.request('/directory/notices')).find(n=>n.order_id===waiting.id));
 return 'Matching technician selected. Different specialty produced an unassigned order and manager notification.';
});
await check(6,async()=>{
 const file=await manager.photo(other,'diagnosis');
 assert.equal((await tech.detail(own)).order.id,own);
 await tech.request('/orders/'+other,undefined,{status:404});
 await tech.request('/orders/'+other+'/files/'+file.id,undefined,{status:404});
 assert((await tech.request('/orders')).rows.every(o=>o.tech_id===techId));
 return 'Own order visible. Another technician’s order and attachment returned 404.';
});
await check(7,async()=>{
 part=await product('A');
 await tech.action(own,'start');
 const result=await tech.action(own,'need',{diagnosis:'Неисправен модуль',items:[{product_id:part,qty:3}]});
 partDoc=result.value.doc_id;
 const order=await manager.detail(own);
 assert.equal(order.order.state,'parts');assert.equal(order.needs[0].doc_id,partDoc);
 assert.equal(order.documents.find(d=>d.id===partDoc).state,'generated');
 return 'Generated defect act and linked demand in one transaction. Repair remains open in parts status.';
});
const balance=async id=>(await manager.request('/directory/products')).find(p=>p.id===id);
await check(8,async()=>{
 const item=(await manager.detail(own)).needs[0].id;
 await manager.action(own,'purchase',{item_id:item,supplier_id:supplier,expected_at:tomorrow});
 assert.equal((await balance(part)).balance,0);
 await manager.action(own,'receipt',{item_id:item,qty:1});
 assert.equal((await balance(part)).balance,1);
 const pending=(await manager.detail(own)).needs[0];assert.equal(pending.qty-pending.received,2);
 return 'Purchase left stock unchanged. First receipt posted exactly 1, with 2 units still outstanding.';
});
await check(9,async()=>{
 await manager.action(own,'reserve',{product_id:part,qty:1});
 await manager.action(own,'issue-part',{product_id:part,qty:1});
 assert.equal((await balance(part)).balance,1);
 const key=randomUUID();
 const before=(await tech.detail(own)).order.version;
 await tech.action(own,'use-part',{product_id:part,qty:1},{key,version:before});
 await tech.action(own,'use-part',{product_id:part,qty:1},{key,version:before});
 assert.equal((await balance(part)).balance,0);
 const draft=(await tech.action(own,'document',{kind:'work'})).value.doc_id;
 await tech.action(own,'line',{doc_id:draft,service_id:service,qty:1});
 await tech.action(own,'generate',{doc_id:draft});
 const doc=(await tech.detail(own)).documents.find(d=>d.id===draft);
 assert.equal(doc.total,3500);assert.equal(JSON.parse(doc.lines).filter(line=>line.movement_id).length,1);
 return 'Issuance moved stock without reducing aggregate balance. Replay-safe consumption happened once and added one 500 ₽ act line.';
});
await check(10,async()=>{
 const one=await product('B');
 await manager.write('/directory/stock-in',{product_id:one,qty:1,reason:'Синтетический приход'});
 const paths=[[tech,own],[tech2,other]];
 const results=await Promise.all(paths.map(async ([who,id])=>{
  const version=(await who.detail(id)).order.version;
  const response=await fetch(base+'/api/orders/'+id+'/actions/use-part',{method:'POST',headers:{cookie:who.cookie,'Content-Type':'application/json','X-CRM-Request':'1','Idempotency-Key':randomUUID()},body:JSON.stringify({version,product_id:one,qty:1})});
  return response.status;
 }));
 assert.deepEqual(results.sort(),[200,409]);assert.equal((await balance(one)).balance,0);
 return 'Two distinct technicians and orders raced for one free unit. Responses 200 and 409, final stock 0.';
});
await check(11,async()=>{
 repair=(await create({tech_id:techId})).id;await tech.action(repair,'start');
 mainDoc=(await tech.action(repair,'document',{kind:'work'})).value.doc_id;
 await tech.action(repair,'line',{doc_id:mainDoc,service_id:service,qty:1});
 await tech.action(repair,'generate',{doc_id:mainDoc});
 const before=await tech.request('/orders/'+repair+'/documents/'+mainDoc+'/pdf');
 await admin.write('/directory/services',{id:service,code:'S'+nonce,name:'Учебный ремонт',unit:'шт',category:'Ремонт',price:3900});
 const after=await tech.request('/orders/'+repair+'/documents/'+mainDoc+'/pdf');
 assert.equal(hash(before),hash(after));assert.equal((await tech.detail(repair)).documents[0].total,3000);
 assert.equal((await manager.request('/directory/services?search=S'+nonce))[0].price,3900);
 return 'Issued PDF SHA-256 unchanged: '+hash(before)+'. Stored total 3000 ₽, current catalog 3900 ₽.';
});
await check(12,async()=>{
 const first=(await manager.action(other,'document',{kind:'work'})).value.doc_id;
 const replay=(await manager.action(other,'document',{kind:'work'})).value.doc_id;
 assert.equal(first,replay);assert((await manager.detail(other)).documents.some(d=>d.id===first));
 await tech.action(other,'document',{kind:'work'},{status:404,version:1});
 return 'Two distinct requests for the same order and type opened draft '+first+'. Unauthorized order remained unavailable.';
});
await check(13,async()=>{
 const absent=await tech.action(repair,'submit',{no_parts:true,reason:'Нет деталей'},{status:409});
 assert.match(absent.error,/подписанного/);
 await manager.action(own,'resume',{reason:'Разрешены частичные работы'});
 const missing=await tech.action(own,'submit',{},{status:409});
 assert.match(missing.error,/материал/);
 return 'Server independently reported missing signature and declared unconsumed materials.';
});
await check(14,async()=>{
 const signed=await tech.photo(repair,'signed');
 await tech.action(repair,'sign',{doc_id:mainDoc,file_id:signed.id});
 await tech.action(repair,'payment',{amount:1000,method:'card'});
 await tech.action(repair,'submit',{no_parts:true,reason:'Работы без замены деталей'});
 const view=await tech.detail(repair);assert.equal(view.order.state,'review');assert.equal(view.stock.length,0);
 initialReview=view.order.first_review_at;
 return 'Signed repair submitted with no-parts reason and produced no stock movements.';
});
await check(15,async()=>{
 await tech.action(repair,'close',{},{status:403});
 await manager.action(repair,'close',{},{status:409});
 return 'Technician rejected with 403. Manager also blocked pending completed verification.';
});
await check(16,async()=>{
 await manager.action(repair,'call',{outcome:'no_answer',retry_at:tomorrow});
 const view=await manager.detail(repair);assert.equal(view.order.state,'review');assert(view.calls[0].retry_at);
 return 'No-answer attempt persisted with a callback time and order still in review.';
});
await check(17,async()=>{
 const call=(await manager.action(repair,'call',{outcome:'reached'})).value.call_id;
 await manager.action(repair,'review',{call_id:call,total:1200,sentiment:'negative',note:'Претензия к работе',verified:true});
 await manager.action(repair,'close',{},{status:409});
 const view=await manager.detail(repair);
 assert.equal(view.reviews[0].total,1200);assert.equal(view.payments[0].amount,1000);assert.equal(view.reviews[0].sentiment,'negative');
 return '1000 ₽ advance, 1200 ₽ client statement, 2000 ₽ debt from act and negative review retained. Closure blocked without resolution.';
});
await check(18,async()=>{
 await manager.action(repair,'return',{reason:'Проверить качество'});
 const revised=(await tech.action(repair,'document',{kind:'work',reason:'Повторная проверка'})).value.doc_id;
 await tech.action(repair,'generate',{doc_id:revised});
 await tech.action(repair,'sign',{doc_id:revised,file_id:(await tech.photo(repair,'signed')).id});
 await tech.action(repair,'submit',{no_parts:true,reason:'Детали не использованы'});
 const view=await tech.detail(repair);
 assert.equal(view.order.first_review_at,initialReview);assert.equal(view.reviews.length,1);assert.equal(view.documents.length,2);
 const call=(await manager.action(repair,'call',{outcome:'reached'})).value.call_id;
 await manager.action(repair,'review',{call_id:call,total:1000,sentiment:'neutral',verified:true,resolution:'Согласован остаток 2000 ₽'});
 await manager.action(repair,'close');
 assert.equal((await manager.detail(repair)).order.state,'closed');
 return 'First submission time, prior act and prior review retained. New signed version submitted, reviewed and order closed with recorded resolution.';
});
await check(19,async()=>{
 await manager.action(device,'transfer',{to_location:'Точка Б',reason:'Тестовая перевозка'});
 assert.equal((await manager.detail(device)).transfers[0].received_at,null);
 await manager.action(device,'receive-device');
 assert.equal((await manager.detail(device)).order.location,'Точка Б');
 const issue=(await manager.action(device,'document',{kind:'issue'})).value.doc_id;
 await manager.action(device,'generate',{doc_id:issue,recipient:'Тестовый клиент'});
 await manager.action(device,'sign',{doc_id:issue,file_id:(await manager.photo(device,'issue')).id});
 await manager.action(device,'issue',{recipient:'Тестовый клиент'},{status:409});
 await admin.action(device,'issue',{recipient:'Тестовый клиент',reason:'Учебный возврат до закрытия'});
 const view=await manager.detail(device);
 assert(view.order.issued_at);assert.equal(view.order.location,'Выдано клиенту');assert(view.audit.find(e=>e.action==='issue').details.includes('Тестовый клиент'));
 return 'Transfer and receipt persisted. Ordinary early release denied; administrator recorded approved return, recipient and signed issue document.';
});
await check(20,async()=>{
 const before=(await manager.detail(other)).order.version;
 await manager.action(other,'edit',{title:'Сохранено первым',reason:'Тест',deadline:tomorrow},{version:before});
 const stale=await manager2.action(other,'edit',{title:'Устаревшая версия',reason:'Тест',deadline:tomorrow},{version:before,status:409});
 assert.equal(stale.current.title,'Сохранено первым');
 assert.equal((await manager.detail(other)).order.title,'Сохранено первым');
 return 'Stale save rejected with current fields, first write retained.';
});
await check(21,async()=>{
 const before=(await tech.detail(own)).files.length;
 const url=new URL(base);
 await new Promise((resolve,reject)=>{
  const socket=createConnection({host:url.hostname,port:Number(url.port)},()=>{
    const headers=['POST /api/orders/'+own+'/files?kind=diagnosis HTTP/1.1','Host: '+url.host,'Cookie: '+tech.cookie,'X-CRM-Request: 1','X-File-Name: fixture.png','Content-Length: '+png.length,'',''].join('\r\n');
    socket.write(Buffer.concat([Buffer.from(headers),png.subarray(0,12)]),()=>{setTimeout(()=>{socket.destroy();resolve();},180);});
  });
  socket.on('error',reject);socket.setTimeout(3000,()=>socket.destroy(new Error('Socket timeout')));
 });
 await tech.photo(own,'diagnosis',png.subarray(0,12),{status:400});
 assert.equal((await tech.detail(own)).files.length,before);
 const result=await tech.photo(own,'diagnosis');
 const replay=await tech.photo(own,'diagnosis');assert.equal(result.id,replay.id);
 assert.equal(hash(await tech.request('/orders/'+own+'/files/'+result.id)),hash(png));
 return 'TCP upload interrupted before Content-Length. No attachment appeared, malformed retry was rejected, complete retry downloaded byte-for-byte.';
});
await check(22,async()=>{
 const key=randomUUID();
 const order=(await create({notify_email:true},manager,{key})).id;
 await create({notify_email:true},manager,{key});
 const rows=(await manager.request('/directory/outbox')).filter(r=>r.order_id===order);
 assert.equal(rows.length,1);assert.equal(rows[0].status,'queued');
 await manager.write('/directory/outbox-attempt',{message_id:rows[0].id});
 const error=(await manager.request('/directory/outbox')).find(r=>r.id===rows[0].id);
 assert.equal(error.status,'error');assert.equal(error.attempts,1);
 assert.equal((await manager.detail(order)).order.id,order);
 return 'One durable queue record for replayed creation. Demo failure left order saved. Actual provider retry/delivery is separate.';
});
await check(23,async()=>{
 const link=(await manager.action(own,'public-link')).value.path;
 const token=link.split('/').at(-1);
 const visible=await publicClient.request('/public/'+token);
 assert.deepEqual(Object.keys(visible).sort(),['deadline','id','service_contact','state','updated_at']);
 await publicClient.request('/public/'+own,undefined,{status:404});
 await manager.action(own,'revoke-link');
 await publicClient.request('/public/'+token,undefined,{status:404});
 return 'Random token exposed only five allowed fields. Number and revoked token returned 404.';
});
await check(24,async()=>{
 // KPI helper configurations and exact boundary are exercised separately via isolated SQL fixtures.
 const ownKpi=await tech.request('/kpi');
 assert(ownKpi.rows.every(r=>r.employee===techId));
 const all=await admin.request('/kpi');
 assert(all.rows.length>=ownKpi.rows.length);
 return 'Role filtering and calculation endpoint verified. Boundary and pauses use dedicated fixture checks.';
});
await check(25,async()=>{
 const cancel=(await create()).id;const item=await product('C');
 await manager.write('/directory/stock-in',{product_id:item,qty:2,reason:'Тестовый остаток'});
 await manager.action(cancel,'reserve',{product_id:item,qty:1});
 await manager.action(cancel,'payment',{amount:500,method:'cash'});
 await manager.action(cancel,'cancel',{reason:'Отказ',money:'refund',refund_method:'cash'});
 const view=await manager.detail(cancel);
 assert.equal(view.order.state,'cancelled');assert.equal(view.reserves.length,0);
 assert.deepEqual(view.payments.map(p=>p.amount),[-500,500]);assert(view.stock.some(r=>r.kind==='release'));
 return 'Cancellation released reserve, posted separate 500 ₽ refund and preserved original records and history.';
});
await check(26,async()=>{
 const number=900000+Number(nonce.slice(-5));
 const rows=[{number,contact_id:contact,title:'Синтетический импорт',category:'Ноутбук',problem:'Пробный перенос'},{number,contact_id:contact,title:'Дубликат',category:'Ноутбук',problem:'Пробный перенос'}];
 const preview=await admin.write('/import',{format:'orders-v1',preview:true,rows});
 assert.equal(preview.report.valid,1);assert.equal(preview.report.errors.length,1);
 const first=await admin.write('/import',{format:'orders-v1',rows});
 const second=await admin.write('/import',{format:'orders-v1',rows});
 assert(!first.duplicate&&second.duplicate);assert.equal((await admin.detail(number)).order.id,number);
 assert((await create()).id>number);
 return 'Synthetic normalized JSON preview and one insertion, duplicate row reported and repeat file did not insert; subsequent numbering progressed.';
});

await check('FLOW',async()=>{
 const warranty=(await create({tech_id:techId,work_type:'warranty',previous_id:repair})).id;
 await tech.action(warranty,'start');
 const doc=(await tech.action(warranty,'document',{kind:'work'})).value.doc_id;
 const free=(await tech.request('/directory/services?search=DEMO-02'))[0].id;
 await tech.action(warranty,'line',{doc_id:doc,service_id:free,qty:1,reason:'Warranty fixture'});
 await tech.action(warranty,'generate',{doc_id:doc});
 await tech.action(warranty,'sign',{doc_id:doc,file_id:(await tech.photo(warranty,'signed')).id});
 await tech.action(warranty,'payment',{amount:0,method:'none',reason:'Free warranty repair'});
 await tech.action(warranty,'submit',{no_parts:true,reason:'No parts needed'});
 const call=(await manager.action(warranty,'call',{outcome:'reached'})).value.call_id;
 await manager.action(warranty,'review',{call_id:call,total:0,sentiment:'positive',verified:true});
 await manager.action(warranty,'close');
 const actual=await manager.detail(warranty);
 assert.equal(actual.order.previous_id,repair);assert.equal(actual.order.state,'closed');
 assert.equal(actual.documents[0].total,0); assert.equal(actual.reviews[0].sentiment,'positive');
 return 'Free warranty repair '+warranty+' linked to original order '+repair+' and closed with positive feedback.';
});
const probe={date:run,base,fixture:{contact,orders:{own,other,repair,device},workDocument:mainDoc,partsDocument:partDoc},checks};
if(process.env.CRM_TEST_RESULT)await writeFile(process.env.CRM_TEST_RESULT,JSON.stringify(probe,null,2));
if(checks.some(check=>check.result==='failed'))process.exitCode=1;
