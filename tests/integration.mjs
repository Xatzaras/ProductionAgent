import { spawn } from 'node:child_process';
import { randomBytes, randomUUID } from 'node:crypto';
import { mkdtempSync, readFileSync } from 'node:fs';
import vm from 'node:vm';
import os from 'node:os';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import assert from 'node:assert/strict';

const root=path.resolve(path.dirname(fileURLToPath(import.meta.url)),'..');
const port=Number(process.env.TEST_PORT || 5197), base=`http://127.0.0.1:${port}`;
const userKey=randomBytes(32).toString('hex'), connectorKey=randomBytes(32).toString('hex');
const env={...process.env,ASPNETCORE_URLS:base,AllowLocalHttp:'true',AllowedStoreIds:'1,4,6,7,8',Security__UserKey:userKey,Security__ConnectorKey:connectorKey,AI__ApiKey:'',AI__Model:'',Connector__ServerUrl:base,Connector__Key:connectorKey,Connector__Mode:'Demo',Connector__AllowLocalHttp:'true',Connector__StoreIds:'1,4,6,7,8'};
const processes=[];let logs='';
const libraryDirectory=mkdtempSync(path.join(os.tmpdir(),'production-library-test-'));
env.Knowledge__Directory=libraryDirectory;
function launch(name,cwd){const p=spawn('dotnet',[path.join(root,`src/${name}/bin/${process.env.BUILD_CONFIGURATION || 'Debug'}/net10.0/${name}.dll`)],{cwd,env,windowsHide:true,stdio:['ignore','pipe','pipe']});processes.push(p);p.stdout.on('data',x=>logs+=x);p.stderr.on('data',x=>logs+=x);return p;}
const delay=ms=>new Promise(r=>setTimeout(r,ms));
async function request(url,key=userKey,body){return fetch(base+url,{headers:{Authorization:'Bearer '+key,...(body?{'Content-Type':'application/json'}:{})},method:body?'POST':'GET',body:body?JSON.stringify(body):undefined});}
let checks=0;
async function check(label,fn){await fn();checks++;console.log('PASS '+label);}
try{
 launch('Server',path.join(root,'src/Server'));
 let ready=false;
 for(let i=0;i<80;i++){try{const r=await request('/api/status');if(r.ok){ready=true;break;}}catch{}await delay(200);}
 assert(ready,'Server did not start');
 await check('Static UI served with CSP',async()=>{const r=await fetch(base);assert.equal(r.status,200);assert(r.headers.get('content-security-policy').includes("script-src 'self'"));assert((await r.text()).includes('Βοηθός παραγωγής'));});
 await check('Invalid user key denied',async()=>assert.equal((await request('/api/status','bad')).status,401));
 await check('User cannot claim connector jobs',async()=>assert.equal((await request('/api/connector/jobs/next')).status,401));
 await check('Connector cannot access user API',async()=>assert.equal((await request('/api/status',connectorKey)).status,401));
 await check('Knowledge includes company facts and executed query definitions',async()=>{const r=await request('/api/knowledge');assert.equal(r.status,200);const d=await r.json();assert.equal(d.documents.length,6);assert.equal(d.documents.find(x=>x.code==='9495').storeId,6);assert(d.markdown.includes('Δεν έχει επιβεβαιωθεί'));assert(d.source.includes('knowledge/company-knowledge.md'));assert(d.markdown.includes('WITH RequestedItems AS'));assert(d.markdown.includes('SELECT TOP (101)'));assert.equal(d.revision.length,12);});
 await check('Query catalog has both SQL definitions and explanations',async()=>{const r=await request('/api/queries');assert.equal(r.status,200);const d=await r.json();assert.equal(d.queries.length,3);const stock=d.queries.find(x=>x.id==='stock');assert(stock.sql.includes('@CompanyId'));assert(stock.documentation.includes('CoverageReady=false'));assert(stock.summary.length>20);const inspect=d.queries.find(x=>x.id==='inspect-scopes');assert(inspect.sql.includes('COUNT_BIG(*)'));assert(inspect.documentation.includes('καμία παράμετρος SQL'));});
 await check('Query catalog requires user authentication',async()=>assert.equal((await request('/api/queries','bad')).status,401));
 await check('Knowledge is not publicly accessible',async()=>assert.equal((await request('/api/knowledge','bad')).status,401));
 await check('Invalid warehouse rejected',async()=>assert.equal((await request('/api/ask',userKey,{question:'',operation:'stock',date:'2026-12-08',storeId:210})).status,400));
 await check('Arbitrary operation rejected',async()=>assert.equal((await request('/api/ask',userKey,{question:'',operation:'execute_sql',date:'2026-12-08',storeId:4})).status,400));
 await check('Free text never silently pretends AI is enabled',async()=>assert.equal((await request('/api/ask',userKey,{question:'test',operation:null,date:'2026-12-08',storeId:4})).status,503));
 const initialQueryLibrary=await(await request('/api/library')).json();
 const executable={id:randomUUID(),kind:'query',title:'Live protocol test',content:'Protocol test only',sql:'SELECT [BZCODE] AS Code FROM [OdyKasidis24_db].[dbo].[COMITEMS] WHERE [BZCODE]=@ItemId;',expectedRevision:initialQueryLibrary.revision};
 const savedQueryResponse=await request('/api/library',userKey,executable);assert.equal(savedQueryResponse.status,200);
 await check('New saved query executes through broker without restart',async()=>{
   const pending=request('/api/ask',userKey,{question:'',operation:'user-'+executable.id.replaceAll('-',''),date:'2026-12-08',storeId:4,parameters:{'@ItemId':'ABC'}});
   let job;for(let i=0;i<30;i++){const r=await request('/api/connector/jobs/next',connectorKey);if(r.status===200){job=await r.json();break;}await delay(100);}
   assert.equal(job.query.sql,executable.sql);assert.equal(job.query.parameters['@ItemId'],'ABC');
   assert.equal((await request('/api/connector/jobs/'+job.id+'/result',connectorKey,{lease:job.lease,data:null,error:null,table:{scope:job.scope,queryId:job.query.id,revision:job.query.revision,retrievedAt:new Date().toISOString(),columns:['Code'],types:['nvarchar'],rows:[['ABC']]}})).status,200);
   const result=await pending;assert.equal(result.status,200);const data=await result.json();assert.equal(data.kind,'query');assert.equal(data.table.rows[0][0],'ABC');
 });
 await check('Connector schema upload is private, durable and exported',async()=>{
  const schema={database:'OdyKasidis24_db',capturedAt:new Date().toISOString(),fullVisibility:true,objects:[{schema:'dbo',name:'vPackingItems',kind:'VIEW',description:'Test view',columns:[{name:'BZCODE',dataType:'nvarchar(30)',nullable:false,primaryKeyOrdinal:0,description:'Code'}],definition:'CREATE VIEW dbo.vPackingItems AS SELECT BZCODE FROM dbo.COMITEMS'}],relations:[],warnings:[]};
  assert.equal((await request('/api/connector/schema',userKey,schema)).status,401);
  assert.equal((await request('/api/connector/schema',connectorKey,schema)).status,200);
  assert.equal((await(await request('/api/schema')).json()).views,1);
  assert((await(await request('/api/schema/markdown')).text()).includes('CREATE VIEW'));
  assert.equal((await request('/api/connector/schema',connectorKey,{...schema,fullVisibility:false})).status,400);
  assert.equal((await(await request('/api/schema')).json()).views,1);
  const before=await(await request('/api/connector/schema-request',connectorKey)).json();
  assert.equal((await request('/api/schema/refresh',userKey,{})).status,200);
  assert.notEqual((await(await request('/api/connector/schema-request',connectorKey)).json()).token,before.token);
 });
 launch('Connector',root);
 for(let i=0;i<60;i++){const s=await(await request('/api/status')).json();if(s.connected)break;await delay(250);}
 await check('Connector heartbeat visible',async()=>assert.equal((await(await request('/api/status')).json()).connected,true));
 await check('End-to-end coverage has two shortages and one stock per item',async()=>{const r=await request('/api/ask',userKey,{question:'',operation:'coverage',date:'2026-12-08',storeId:4});assert.equal(r.status,200);const d=await r.json();assert.equal(d.source,'Demo');assert.equal(d.rows.length,5);assert.equal(d.rows.filter(x=>x.status==='shortage').length,2);const a=d.rows.find(x=>x.itemId==='1');assert.equal(a.stock,180);assert.equal(a.demand,240);assert.equal(a.shortage,60);});
 await check('All five warehouses accepted with isolated request scopes',async()=>{const status=await(await request('/api/status')).json();assert.deepEqual(status.stores,[{id:1,name:'ΕΔΡΑ'},{id:4,name:'ΘΕΣΣΑΛΟΝΙΚΗ'},{id:6,name:'ΑΘΗΝΑ'},{id:7,name:'ΛΑΓΚΑΔΑΣ'},{id:8,name:'ΜΥΤΙΛΗΝΗ'}]);const responses=await Promise.all(status.stores.map(s=>request('/api/ask',userKey,{question:'',operation:'shortages',date:'2026-12-09',storeId:s.id})));for(let i=0;i<responses.length;i++){assert.equal(responses[i].status,200);const d=await responses[i].json();assert.equal(d.scope.storeId,status.stores[i].id);assert.equal(d.scope.date,'2026-12-09');assert.equal(d.rows.length,2);}});
 await check('Unknown result rejected',async()=>{const r=await request('/api/connector/jobs/00000000-0000-0000-0000-000000000001/result',connectorKey,{lease:'00000000-0000-0000-0000-000000000002',data:null,error:'test'});assert.equal(r.status,409);});
 if(process.env.UI_CHECK_MODULE){const {checkUI}=await import(process.env.UI_CHECK_MODULE);await checkUI({base,userKey,root});}
 const initial=await(await request('/api/library')).json();
 const draft={id:randomUUID(),kind:'query',title:'Test query',content:'Test only: stock by item.',sql:'SELECT @ItemId AS ItemId;',parameters:'@ItemId: item ID',results:'One item ID',limitations:'Unverified test',source:'Integration test',expectedRevision:initial.revision};
 await check('Library rejects unauthenticated writes',async()=>assert.equal((await request('/api/library','bad',draft)).status,401));
 await check('Preview formats without saving',async()=>{const r=await request('/api/library/preview',userKey,draft);assert.equal(r.status,200);assert((await r.json()).markdown.includes(draft.sql));assert.equal((await(await request('/api/library')).json()).revision,initial.revision);});
 await check('Suggest knowledge infers query summary and requires auth',async()=>{const body={question:'Μονάδες μέτρησης ειδών',summary:'Επιστράφηκαν 2 είδη',sql:'SELECT i.BZCODE, u.BZDESCR FROM dbo.COMITEMS i INNER JOIN dbo.COMUNITS u ON u.BZID = i.BZMUNITID WHERE i.BZCOMPID = @CompanyId AND i.BZDESC LIKE @SearchTerm',parameters:{'@SearchTerm':'%σουβλάκι%'},columns:['BZCODE','BZDESCR'],types:['nvarchar','nvarchar'],rowCount:2};assert.equal((await request('/api/library/suggest','bad',body)).status,401);const r=await request('/api/library/suggest',userKey,body);assert.equal(r.status,200);const s=await r.json();assert.equal(s.kind,'query');assert(s.content.includes('COMITEMS') && s.content.includes('COMUNITS') && s.content.includes('COMUNITS.BZID = COMITEMS.BZMUNITID'));const uiJs=await(await fetch(base+'/app.js')).text();assert(uiJs.includes('/api/library/suggest') && uiJs.includes('Αποθήκευση στη γνώση') && uiJs.includes('Μετατροπή σε OLAP'));});
 await check('OLAP pivot engine aggregates rows and cross-tab totals with neural assets served',async()=>{const olapCode=await(await fetch(base+'/olap.js')).text();const neuralCode=await(await fetch(base+'/neural.js')).text();const html=await(await fetch(base)).text();assert(neuralCode.includes('NeuralFX') && html.includes('ΚΑΣΙΔΗΣ Α.Ε.') && html.includes('neural-gauge-canvas') && html.includes('neural-sidebar-canvas') && !html.includes('neural-assistant-canvas') && html.includes('usage-tokens'));const st=await(await request('/api/status')).json();assert(st.aiUsage && st.aiUsage.totalTokens===0 && st.aiUsage.requests===0);const sandbox={window:{}};vm.runInNewContext(olapCode,sandbox);const sampleTable={columns:['Item','Warehouse','Qty'],types:['nvarchar','nvarchar','decimal'],rows:[['Σουβλάκι','ΕΔΡΑ','12.5'],['Σουβλάκι','ΑΘΗΝΑ','10'],['Σουβλάκι','ΕΔΡΑ','7.5'],['Μπιφτέκι','ΕΔΡΑ','5']]};const pivot=sandbox.window.OlapView.computePivot(sampleTable,{rows:[0],cols:[1],values:[{col:2,agg:'SUM'}],filterCol:-1,filterText:'',sortCol:0,sortDir:'asc'});assert.equal(pivot.rows.length,2);assert.equal(pivot.totalRow.raw[1],'10');assert.equal(pivot.totalRow.raw[2],'25');assert.equal(pivot.totalRow.raw[3],'35');const unitTable={columns:['BZTRADEID','BZINVO','ItemCode','BZLINENUM','BZCNTUNITSHORT','BZQUANTITY'],types:['int','nvarchar','nvarchar','int','nvarchar','decimal'],rows:[[718095,'ΕΦΟΡΤ-024181','8142.500',1,'ΚΙΛ','10'],[718095,'ΕΦΟΡΤ-024181','8142.500',2,'ΤΕΜ','2']]};const preset=sandbox.window.OlapView.detectUnitSplitPreset(unitTable);assert(preset && !preset.rows.includes(3));const unitPivot=sandbox.window.OlapView.computePivot(unitTable,preset);assert.equal(unitPivot.rows.length,1);assert.equal(unitPivot.headers.length,5);assert.equal(unitPivot.rows[0].raw[3],'10');assert.equal(unitPivot.rows[0].raw[4],'2');});
 await check('SQL retouch endpoint builds SSMS DECLARE script and UI exposes SSMS copy controls',async()=>{const body={sql:'SELECT v.BZTRADEID FROM dbo.CustSumItemOrdersRepView v WHERE v.BZCOMPID=@CompanyId AND v.BZSTOREID=@AthensStoreId AND v.BZDATE>=@From AND v.BZDATE<@To AND v.BZDESC LIKE @Gyro',parameters:{'@AthensStoreId':'6','@Gyro':'%ΓΥΡΟ%'},scope:'2026-12-10',storeId:6};assert.equal((await request('/api/sql/retouch','bad',body)).status,401);const r=await request('/api/sql/retouch',userKey,body);assert.equal(r.status,200);const d=await r.json();assert(d.sql.includes('DECLARE @CompanyId') && d.sql.includes("N'%ΓΥΡΟ%'") && d.sql.includes("'2026-12-10'") && d.sql.includes("'2026-12-11'"));const uiJs=await(await fetch(base+'/app.js')).text();assert(uiJs.includes('Copy για SSMS') && uiJs.includes('AI Retouch & Copy') && uiJs.includes('/api/sql/retouch') && uiJs.includes('Μονάδες σε στήλες'));});
 let saved;
 await check('Save persists Markdown and immediately updates AI context',async()=>{const r=await request('/api/library',userKey,draft);assert.equal(r.status,200);saved=await r.json();const revision=JSON.parse(readFileSync(path.join(libraryDirectory,'current.json'),'utf8'));assert.equal(readFileSync(path.join(libraryDirectory,'versions',revision,'user-knowledge.md'),'utf8'),saved.markdown);assert((await(await request('/api/knowledge')).json()).markdown.includes(draft.sql));assert((await(await request('/api/library/markdown')).text()).includes(draft.sql));});
 await check('Unsafe SQL is rejected before persistence',async()=>{const r=await request('/api/library',userKey,{...draft,id:randomUUID(),sql:'SELECT 1; DELETE FROM COMITEMS',expectedRevision:saved.revision});assert.equal(r.status,400);assert.equal((await(await request('/api/library')).json()).revision,saved.revision);});
 await check('Safe retry does not duplicate entries',async()=>{const r=await request('/api/library',userKey,draft);assert.equal(r.status,200);assert.equal((await r.json()).revision,saved.revision);});
 await check('Stale changes and malformed entries are rejected',async()=>{assert.equal((await request('/api/library',userKey,{...draft,id:randomUUID()})).status,409);assert.equal((await request('/api/library',userKey,{...draft,id:randomUUID(),title:''})).status,400);assert.equal((await(await request('/api/library')).json()).revision,saved.revision);});
 await check('Saved SQL is immediately active',async()=>{const d=await(await request('/api/queries')).json();assert.equal(d.queries.find(x=>x.title==='Test query').execution,'saved');});
 await check('Excel export requires auth and returns valid xlsx archive',async()=>{assert.equal((await request('/api/export/excel','bad',{title:'T',columns:['A'],types:['varchar'],rows:[['1']]})).status,401);const r=await request('/api/export/excel',userKey,{title:'Συνταγές',columns:['Code','Desc'],types:['varchar','varchar'],rows:[['8051.010','ΣΕΤ']]});assert.equal(r.status,200);assert(r.headers.get('content-type').includes('spreadsheetml.sheet'));const bytes=new Uint8Array(await r.arrayBuffer());assert.equal(bytes[0],0x50);assert.equal(bytes[1],0x4b);});
 await check('Knowledge survives server restart',async()=>{const server=processes[0];await new Promise(resolve=>{server.once('exit',resolve);server.kill();});launch('Server',path.join(root,'src/Server'));let snapshot;for(let i=0;i<80;i++){try{const r=await request('/api/library');if(r.ok){snapshot=await r.json();break;}}catch{}await delay(200);}assert.equal(snapshot?.revision,saved.revision);assert.equal((await(await request('/api/schema')).json()).views,1);});
 console.log(`${checks} integration checks passed.`);
}catch(e){console.error(e);console.error(logs.slice(-6000));process.exitCode=1;}
finally{for(const p of processes.reverse())p.kill();}

