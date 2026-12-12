import assert from 'node:assert/strict';
import {createServer} from 'node:http';
import {spawn} from 'node:child_process';
import {randomUUID} from 'node:crypto';
import {setTimeout as delay} from 'node:timers/promises';
const runtime=process.env.CRM_DOTNET??'dotnet';
const passwd=process.env.CRM_DEMO_PASSWORD;
const db=process.env.CRM_PROVIDER_TEST_DB;
if(!passwd||!db)throw Error('Set CRM_DEMO_PASSWORD and isolated CRM_PROVIDER_TEST_DB.');
const base='http://127.0.0.1:5091';
const key=randomUUID();
const requests=[];
const delivered=new Set();
const stub=createServer(async (req,res)=>{
 let body=''; for await(const part of req)body+=part;
 const payload=JSON.parse(body);
 const dedup=req.headers['idempotency-key'];
 if(req.headers.authorization!=='Bearer '+key||dedup!==payload.id||payload.recipient!=='provider@example.invalid'){
   res.writeHead(400).end();return;
 }
 requests.push(dedup);
 if(requests.length===1){res.writeHead(503).end();return;}
 delivered.add(dedup);
 res.writeHead(200,{'Content-Type':'application/json'}).end(JSON.stringify({status:'delivered',provider_id:'local-gateway-fixture'}));
});
await new Promise(resolve=>stub.listen(0,'127.0.0.1',resolve));
const child=spawn(runtime,['bin/Debug/net8.0/Crm.dll'],{cwd:'server',windowsHide:true,stdio:'inherit',
 env:{...process.env,ASPNETCORE_URLS:base,CRM_DB:db,CRM_DEMO:'1',CRM_EMAIL_GATEWAY:'http://127.0.0.1:'+stub.address().port,CRM_EMAIL_GATEWAY_TOKEN:key}});
let cookie='';
async function until(fn,seconds=25){
 const end=Date.now()+seconds*1000;
 while(Date.now()<end){const result=await fn();if(result)return result;await delay(400);}
 throw Error('Timed out waiting for the local test fixture.');
}
async function request(path,body,status=200){
 const response=await fetch(base+'/api'+path,{method:body?'POST':'GET',headers:{cookie,
 'X-CRM-Request':'1',...(body?{'Content-Type':'application/json','Idempotency-Key':randomUUID()}: {})},body:body?JSON.stringify(body):undefined});
 const cookies=response.headers.get('set-cookie');if(cookies)cookie=cookies.split(';')[0];
 assert.equal(response.status,status,path);
 return response.json();
}
try{
 await until(async()=>{try{return (await fetch(base+'/api/health')).ok;}catch{return false;}});
 await request('/login',{login:'manager',password:passwd});
 const contact=await request('/directory/contacts',{name:'Тестовый Получатель',phone:'+74950002010',address:'Тестовый адрес',email:'provider@example.invalid',duplicate_reason:'Повтор теста'});
 const order=await request('/orders',{contact_id:contact.id,kind:'visit',work_type:'repair',title:'Проверка канала',channel:'phone',
   category:'Прибор',problem:'Тест',priority:'normal',client_channel:'email'});
 async function record(){return (await request('/directory/outbox')).find(row=>row.order_id===order.id);}
 const failure=await until(async()=>{const r=await record();return r?.status==='error'?r:false;});
 assert.equal(failure.attempts,1);
 const success=await until(async()=>{const r=await record();return r?.status==='delivered'?r:false;});
 assert.equal(success.attempts,2);
 assert.equal(success.provider_id,'local-gateway-fixture');
 assert.equal(requests.length,2);
 assert.equal(delivered.size,1);
 assert.equal((await request('/orders/'+order.id)).order.id,order.id);
 const output={date:new Date().toISOString(),scenario:22,order:order.id,responses:[503,200],attempts:success.attempts,sameIdempotencyKey:requests[0]===requests[1],fixtureDeliveries:delivered.size,providerResult:success.provider_id};
 console.log(JSON.stringify(output,null,2));
 if(process.env.CRM_PROVIDER_RESULT) {
  const {writeFile}=await import('node:fs/promises');
  await writeFile(process.env.CRM_PROVIDER_RESULT,JSON.stringify(output,null,2));
 }
}
finally{child.kill();stub.close();}
