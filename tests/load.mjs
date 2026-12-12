import assert from 'node:assert/strict';
import {createHash,randomBytes,randomUUID} from 'node:crypto';
import {execFileSync} from 'node:child_process';
const base=process.env.CRM_TEST_URL??'http://127.0.0.1:5090';
const port=process.env.CRM_LOAD_PGPORT;
const pg=process.env.CRM_PSQL??'psql';
if(!port||!process.env.CRM_LOAD_DB||!process.env.CRM_LOAD_USER)throw Error('Use an isolated fixture database, specify CRM_LOAD_PGPORT, CRM_LOAD_DB and CRM_LOAD_USER.');
const tokens=Array.from({length:20},()=>randomBytes(32).toString('hex'));
const sessions=tokens.map((token,i)=>{
 const hash=createHash('sha256').update(token).digest('hex').toUpperCase();
 return "INSERT INTO sessions(token,staff_id,expires) SELECT '"+hash+"',id,now()+interval '10 minutes' FROM staff WHERE login='load_fixture_"+(i+1)+"';";
}).join('\n');
execFileSync(pg,['-h','127.0.0.1','-p',port,'-U',process.env.CRM_LOAD_USER,'-d',process.env.CRM_LOAD_DB,'-v','ON_ERROR_STOP=1'],{input:sessions});
async function op(path,token,body){
 const start=performance.now();
 const response=await fetch(base+'/api'+path,{method:body?'POST':'GET',headers:{cookie:'crm_session='+token,
  'X-CRM-Request':'1',...(body?{'Content-Type':'application/json','Idempotency-Key':randomUUID()}: {})},body:body?JSON.stringify(body):undefined});
 const data=await response.json();const ms=performance.now()-start;
 assert.equal(response.status,200,JSON.stringify(data));
 return {ms,data};
}
const pre=await op('/orders',tokens[0]);
assert(pre.data.count>=50000);
const reads=[],writes=[];
await Promise.all(tokens.map(async (token,i)=>{
 let version=1;
 for(let j=0;j<10;j++){
  const list=await op('/orders?filter=active&page='+(j+1),token);
  reads.push(list.ms);
  const edit=await op('/orders/'+(2000001+i)+'/actions/edit',token,{version,title:'Нагрузочная проверка '+i+' / '+j,reason:'Синтетический прогон'});
  writes.push(edit.ms);version=edit.data.version;
 }
}));
const stats=(times)=>{times.sort((a,b)=>a-b);return {count:times.length,p95:Math.round(times[Math.ceil(times.length*.95)-1]),max:Math.round(times.at(-1))};};
const result={date:new Date().toISOString(),concurrentSessions:20,orders:pre.data.count,list:stats(reads),save:stats(writes),unit:'ms'};
console.log(JSON.stringify(result,null,2));
assert(result.list.p95<=2000&&result.save.p95<=2000);
