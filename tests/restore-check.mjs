import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {readFile} from 'node:fs/promises';
const local=process.env.CRM_TEST_URL??'http://127.0.0.1:5089';
const restored=process.env.CRM_RESTORE_URL??'http://127.0.0.1:5090';
const fixture=JSON.parse(await readFile(process.env.CRM_RESTORE_FIXTURE??'info/api-test-result.json','utf8')).fixture;
const data={};
for(const base of [local,restored]){
 const login=await fetch(base+'/api/login',{method:'POST',headers:{'X-CRM-Request':'1','Content-Type':'application/json'},body:JSON.stringify({login:'admin',password:process.env.CRM_DEMO_PASSWORD})});
 assert.equal(login.status,200);
 const headers={cookie:login.headers.get('set-cookie').split(';')[0]};
 async function get(path,raw=false){
  const res=await fetch(base+'/api'+path,{headers});
  assert.equal(res.status,200,path);
  return raw?createHash('sha256').update(Buffer.from(await res.arrayBuffer())).digest('hex'):res.json();
 }
 const detail=await get('/orders/'+fixture.orders.repair);
 const file=detail.files.find(f=>f.kind==='signed');
 const document=detail.documents.find(d=>d.id===fixture.workDocument);
 const pdf=await get('/orders/'+detail.order.id+'/documents/'+document.id+'/pdf',true);
 const photo=await get('/orders/'+detail.order.id+'/files/'+file.id,true);
 data[base]={order:detail.order.id,state:detail.order.state,act:document.id,total:document.total,photo,pdf,payments:detail.payments.length,history:detail.audit.length};
}
assert.deepEqual(data[local],data[restored]);
console.log(JSON.stringify({scenario:27,date:new Date().toISOString(),data},null,2));
