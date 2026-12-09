'use strict';
const $ = id => document.getElementById(id);
let token = '', busy = false, aiEnabled = false, pollTimer;
let libraryBusy=false, libraryReady=false, libraryRevision='empty', draftId=crypto.randomUUID();
let stores = [];
let chatHistory = [];
let activeView = 'production';
const views = {
  production: {
    header: 'ΛΕΙΤΟΥΡΓΙΚΗ ΕΙΚΟΝΑ / ΠΑΡΑΓΩΓΗ',
    eyebrow: 'PRODUCTION INTELLIGENCE',
    title: 'Η εικόνα πριν την απόφαση.',
    subtitle: 'Ελέγξτε το απόθεμα. Εντοπίστε τις ελλείψεις. Δείτε τι χρειάζεται προσοχή.'
  },
  training: {
    header: 'ΕΚΠΑΙΔΕΥΣΗ LLM / ΓΝΩΣΗ & ΣΧΗΜΑ',
    eyebrow: 'LLM KNOWLEDGE & SCHEMA',
    title: 'Εκπαίδευση LLM.',
    subtitle: 'Διαχειριστείτε την εταιρική γνώση, τα αποθηκευμένα queries και το συγχρονισμένο σχήμα της βάσης.'
  }
};
function setView(name) {
  if (!views[name]) return;
  activeView = name;
  document.querySelectorAll('[data-view]').forEach(btn => {
    const isCurrent = btn.dataset.view === name;
    btn.classList.toggle('active', isCurrent);
    if (isCurrent) btn.setAttribute('aria-current', 'page');
    else btn.removeAttribute('aria-current');
  });
  $('view-production').hidden = name !== 'production';
  $('view-training').hidden = name !== 'training';
  const meta = views[name];
  $('header-label').textContent = meta.header;
  $('page-eyebrow').textContent = meta.eyebrow;
  $('page-title').textContent = meta.title;
  $('page-subtitle').textContent = meta.subtitle;
}
document.querySelectorAll('[data-view]').forEach(btn => btn.addEventListener('click', () => setView(btn.dataset.view)));
const storeLabel = id => { const store = stores.find(s => s.id === id); return store ? `${store.id} · ${store.name}` : String(id); };
const number = v => v == null ? '—' : new Intl.NumberFormat('el-GR', {maximumFractionDigits:6}).format(v);
const timestamp = v => v ? new Intl.DateTimeFormat('el-GR', {dateStyle:'short',timeStyle:'medium',timeZone:'Europe/Athens'}).format(new Date(v)) : 'Άγνωστη';
function notice(text, kind = 'error') {
  const inWorkspace = !$('workspace').hidden;
  const target = inWorkspace ? $('notice') : $('login-notice');
  const other = inWorkspace ? $('login-notice') : $('notice');
  if (other) { other.textContent = ''; other.hidden = true; }
  if (!target) return;
  target.textContent = text;
  target.className = 'notice-banner ' + (kind === 'loading' ? 'notice-loading' : 'notice-error');
  target.hidden = !text;
}
async function api(path, body) {
  const response = await fetch(path, {method:body ? 'POST' : 'GET',headers:{Authorization:'Bearer '+token,...(body ? {'Content-Type':'application/json'} : {})},signal:AbortSignal.timeout(path==='/api/ask'?190000:20000),body:body ? JSON.stringify(body) : undefined});
  let data; try { data = await response.json(); } catch { data = {}; }
  if (!response.ok) { const err = new Error((response.status===404 && path.startsWith('/api/library') ? 'Η έκδοση του server δεν υποστηρίζει αποθήκευση γνώσης. Σταματήστε την εφαρμογή, εκτελέστε ξανά START.cmd και ανανεώστε με Ctrl+F5.' : data.error) || (response.status === 429 ? 'Πολλά αιτήματα. Περιμένετε ένα λεπτό.' : 'Αποτυχία επικοινωνίας ('+response.status+').')); Object.assign(err,{sql:data.sql,parameters:data.parameters,generated:data.generated,scope:data.scope,storeId:data.storeId}); throw err; }
  return data;
}
function setBusy(value) { busy = value; document.querySelectorAll('[data-operation]').forEach(x=>x.disabled=value); $('ask').disabled=value || !aiEnabled; $('date').disabled=value; $('store').disabled=value; $('logout').disabled=value || libraryBusy; }
function setLibraryBusy(value) {
  libraryBusy=value;
  document.querySelectorAll('[data-library-action]').forEach(x=>x.disabled=value);
  $('retry-library').disabled=value;$('reset-entry').disabled=value;$('logout').disabled=busy || value;
}
async function status(initial = false) {
  const data = await api('/api/status'); aiEnabled = data.aiEnabled;
  $('connection').textContent = data.connected ? 'Connector συνδεδεμένος' : 'Αναμονή connector';
  $('connection').className = 'badge'+(data.connected ? ' online' : '');
  $('ai-status').textContent = aiEnabled ? 'AI ενεργό · Αριθμητικοί έλεγχοι από C#' : 'AI μη ρυθμισμένο · Χρησιμοποιήστε τους έτοιμους ελέγχους';
  $('ask').disabled = busy || !aiEnabled;
  $('question').disabled = !aiEnabled;
  stores = data.stores;
  await loadSchema().catch(e=>{ $('schema-status').textContent=e.message; });
  if(initial) { $('date').value = data.today; $('store').replaceChildren(...stores.map(s=>new Option(storeLabel(s.id),s.id))); $('store').value=String(data.storeId); }
}
$('login-form').addEventListener('submit',async e=>{
  e.preventDefault(); token = $('key').value.trim(); notice('');
  try { await status(true); $('key').value=''; $('login').hidden=true; $('workspace').hidden=false; setView(activeView); setBusy(false); setLibraryBusy(false);
    loadKnowledge().catch(e=>{ $('knowledge-status').textContent=e.message; });
    loadQueryCatalog().catch(e=>{ $('queries-status').textContent=e.message; });
    loadLibrary().catch(showLibraryError);
    clearInterval(pollTimer); pollTimer=setInterval(()=>status().catch(()=>{ $('connection').textContent='Σύνδεση μη διαθέσιμη'; $('connection').className='badge'; }),8000);
  } catch(e) { token=''; notice(e.message); }
});
$('logout').addEventListener('click',()=>{ token=''; clearInterval(pollTimer); setView('production'); $('workspace').hidden=true; $('login').hidden=false; $('results').hidden=true; $('empty').hidden=false; $('rows').replaceChildren(); $('summary').textContent=''; $('warnings').replaceChildren(); $('metrics').replaceChildren(); $('provenance').textContent=''; $('question').value=''; $('knowledge-rows').replaceChildren(); $('knowledge-text').textContent=''; $('connection').textContent='Χωρίς σύνδεση'; $('connection').className='badge'; clearChatHistory(); notice(''); });
$('ask-form').addEventListener('submit',e=>{ e.preventDefault(); run(null); });
$('question').addEventListener('keydown',e=>{ if(e.key==='Enter' && !e.shiftKey && !e.isComposing){ e.preventDefault(); if(!busy && aiEnabled && $('question').value.trim()) run(null); } });
$('clear-chat').addEventListener('click',()=>{ clearChatHistory(); $('results').hidden=true; $('empty').hidden=false; notice(''); });
document.querySelectorAll('[data-operation]').forEach(button=>button.addEventListener('click',()=>run(button.dataset.operation)));
['date','store'].forEach(id=>$(id).addEventListener('change',()=>{ $('results').hidden=true; $('empty').hidden=false; notice(''); }));
const quickLabels={coverage:'Επάρκεια αποθέματος',shortages:'Είδη με έλλειψη',stock:'Υπόλοιπα ειδών'};
function clearChatHistory() {
  chatHistory=[]; $('chat-log').replaceChildren(); $('chat-log').hidden=true; $('clear-chat').hidden=true;
}
function scrollChat() {
  const log=$('chat-log'); log.hidden=false; $('clear-chat').hidden=false; log.scrollTop=log.scrollHeight;
}
function appendUserMessage(text, date, storeId) {
  const msg=document.createElement('div'); msg.className='chat-msg chat-user';
  const body=document.createElement('div'); body.textContent=text;
  const meta=document.createElement('div'); meta.className='chat-meta';
  meta.textContent=`${timestamp(new Date().toISOString())} · ${storeLabel(storeId)} · ${date}`;
  msg.append(body,meta); $('chat-log').append(msg); scrollChat();
}
function buildTableElement(columns, types, rows) {
  const wrap=document.createElement('div'); wrap.className='chat-table-wrap';
  const table=document.createElement('table'),head=document.createElement('thead'),header=document.createElement('tr'),body=document.createElement('tbody');
  columns.forEach((c,i)=>{const th=document.createElement('th');th.textContent=c||'Στήλη '+(i+1);if(types&&types[i])th.title=types[i];header.append(th);});
  head.append(header);
  rows.forEach(row=>{const tr=document.createElement('tr');row.forEach(value=>{const td=document.createElement('td');td.textContent=value===null?'NULL':value;tr.append(td);});body.append(tr);});
  table.append(head,body); wrap.append(table); return wrap;
}
function appendChatDetails(container, title, contentBuilder) {
  const details=document.createElement('details'); details.className='chat-details';
  const summary=document.createElement('summary'); summary.textContent=title;
  details.append(summary); contentBuilder(details); container.append(details);
}
async function downloadExcel(table, title) {
  const response=await fetch('/api/export/excel',{method:'POST',headers:{Authorization:'Bearer '+token,'Content-Type':'application/json'},body:JSON.stringify({title:title||'Αποτελέσματα',columns:table.columns,types:table.types||null,rows:table.rows}),signal:AbortSignal.timeout(60000)});
  if(!response.ok){ let err={}; try{err=await response.json();}catch{} throw new Error(err.error||'Αποτυχία εξαγωγής Excel.'); }
  const url=URL.createObjectURL(await response.blob()),link=document.createElement('a');
  link.href=url;link.download='production-results.xlsx';link.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
}
function createInteractiveTable(table, title, initialLimit, tableWrapClass) {
  const container=document.createElement('div');
  const toolbar=document.createElement('div');toolbar.className='chat-table-bar';
  const info=document.createElement('span');info.className='muted';
  const total=table.rows.length;
  info.textContent=total>initialLimit?`Εμφανίζονται οι πρώτες ${initialLimit} από ${total} γραμμές`:`${total} εγγραφές`;
  const actions=document.createElement('div');actions.className='query-actions';
  let showAllBtn=null;
  if(total>initialLimit){
    showAllBtn=document.createElement('button');showAllBtn.type='button';showAllBtn.className='quiet';showAllBtn.textContent=`Εμφάνιση όλων (${total})`;
    actions.append(showAllBtn);
  }
  if(total>0){
    const xlsxBtn=document.createElement('button');xlsxBtn.type='button';xlsxBtn.className='quiet';xlsxBtn.textContent='Εξαγωγή Excel (.xlsx)';
    xlsxBtn.addEventListener('click',async()=>{
      xlsxBtn.disabled=true;
      try{ await downloadExcel(table,title); }
      catch(e){ notice(e.message,'error'); }
      finally{ xlsxBtn.disabled=false; }
    });
    const csvBtn=document.createElement('button');csvBtn.type='button';csvBtn.className='quiet';csvBtn.textContent='CSV';
    csvBtn.addEventListener('click',()=>downloadCsv(table));
    actions.append(xlsxBtn,csvBtn);
  }
  toolbar.append(info,actions);
  let tableEl=buildTableElement(table.columns,table.types,total>initialLimit?table.rows.slice(0,initialLimit):table.rows);
  tableEl.className=tableWrapClass;
  if(showAllBtn){
    showAllBtn.addEventListener('click',()=>{
      const full=buildTableElement(table.columns,table.types,table.rows);
      full.className=tableWrapClass;
      tableEl.replaceWith(full);tableEl=full;
      info.textContent=`Εμφανίζονται όλες οι ${total} γραμμές`;
      showAllBtn.remove();
    });
  }
  container.append(toolbar,tableEl);
  return container;
}
function appendAssistantMessage(data) {
  const msg=document.createElement('div'); msg.className='chat-msg chat-assistant';
  const head=document.createElement('div'); head.className='chat-head';
  const badge=document.createElement('span');
  const meta=document.createElement('span'); meta.className='muted';
  if(data.kind==='clarification'){ badge.className='badge'; badge.textContent='Διευκρίνιση'; }
  else if(data.kind==='knowledge'){ badge.className='badge online'; badge.textContent='Γνώση εταιρείας'; }
  else if(data.kind==='conversation'){ badge.className='badge online'; badge.textContent='Συνομιλία'; }
  else if(data.kind==='query'){ badge.className='badge online'; badge.textContent='ERP · Πραγματικό query'; meta.textContent=`${data.queryTitle} · ${data.table.rows.length} εγγραφές`; }
  else { badge.className='badge '+(data.source==='Demo'?'demo':'online'); badge.textContent=data.source==='Demo'?'Demo':'ERP'; meta.textContent=`${data.rows.length} εγγραφές`; }
  head.append(badge); if(meta.textContent) head.append(meta);
  const text=document.createElement('p'); text.className='chat-text'; text.textContent=data.summary;
  msg.append(head,text);
  if(data.kind==='query' && data.table.rows.length){
    msg.append(createInteractiveTable(data.table,data.queryTitle,50,'chat-table-wrap'));
  }
  if(data.kind==='knowledge' && data.evidence?.length){
    appendChatDetails(msg,'Αποσπάσματα πηγής',d=>{ const ul=document.createElement('ul'); data.evidence.forEach(x=>{const li=document.createElement('li');li.textContent=x;ul.append(li);}); d.append(ul); });
  }
  if(data.warnings?.length){
    appendChatDetails(msg,'Περιορισμοί / προειδοποιήσεις',d=>{ const ul=document.createElement('ul'); data.warnings.forEach(x=>{const li=document.createElement('li');li.textContent=x;ul.append(li);}); d.append(ul); });
  }
  if(data.sql){
    appendChatDetails(msg,data.generated?'SQL που δημιούργησε το AI':'SQL που εκτελέστηκε',d=>{ const pre=document.createElement('pre'); pre.textContent=data.sql+'\n\nΠαράμετροι: '+JSON.stringify(data.parameters||{},null,2); d.append(pre); });
  }
  $('chat-log').append(msg); scrollChat();
}
function appendErrorMessage(err) {
  const msg=document.createElement('div'); msg.className='chat-msg chat-assistant chat-error';
  const head=document.createElement('div'); head.className='chat-head';
  const badge=document.createElement('span'); badge.className='badge'; badge.textContent='Σφάλμα';
  head.append(badge);
  const text=document.createElement('p'); text.className='chat-text'; text.textContent=err.message;
  msg.append(head,text);
  if(err.sql){
    appendChatDetails(msg,'SQL που δημιούργησε το AI',d=>{ const pre=document.createElement('pre'); pre.textContent=err.sql+'\n\nΠαράμετροι: '+JSON.stringify(err.parameters||{},null,2); d.append(pre); });
  }
  $('chat-log').append(msg); scrollChat();
}
async function run(operation) {
  if(busy) return;
  if(!$('date').value) {notice('Επιλέξτε ημερομηνία.');return;}
  const questionText=$('question').value.trim();
  if(!operation && !questionText) {notice('Γράψτε ένα ερώτημα.');return;}
  const promptText=operation ? (quickLabels[operation] || operation) : questionText;
  const date=$('date').value, storeId=Number($('store').value);
  const historyToSend=chatHistory.slice(-10);
  appendUserMessage(promptText,date,storeId);
  chatHistory.push({role:'user',text:promptText});
  if(!operation) $('question').value='';
  setBusy(true); $('results').hidden=true; $('empty').hidden=true;
  notice(operation ? 'Γίνεται ανάκτηση από τον connector και έλεγχος δεδομένων…' : 'Το AI σκέφτεται και εξετάζει το ερώτημα…', 'loading');
  try {
    const data=await api('/api/ask',{question:operation ? '' : questionText,date,storeId,operation,history:historyToSend});
    chatHistory.push({
      role:'assistant',text:data.summary||'',sql:data.sql||null,kind:data.kind||data.operation||null,
      rowCount:data.table?.rows?.length ?? data.rows?.length ?? null,
      columns:data.table?.columns ?? null,
      sampleRows:data.table?.rows?.slice(0,8).map(r=>r.join(' | ')) ?? null
    });
    appendAssistantMessage(data);
    render(data); notice('');
  } catch(e) {
    chatHistory.push({role:'assistant',text:e.message,sql:e.sql||null,kind:'error'});
    notice(e.message, 'error');
    appendErrorMessage(e);
    if(e.sql){ $('results').hidden=false; $('result-title').textContent='Αποτυχία εκτέλεσης SQL'; $('metrics').hidden=true; $('stock-table').hidden=true; $('source').textContent='ERP · Αποτυχία'; $('source').className='badge'; $('summary').textContent=e.message; $('provenance').textContent='Επιλεγμένη ημερομηνία: '+(e.scope||date)+' · Χώρος: '+(e.storeId||storeId); $('warnings').replaceChildren(); const oldSql=$('executed-query'); if(oldSql)oldSql.remove(); appendSqlDetails(e); }
    else $('empty').hidden=false;
  }
  finally {setBusy(false);}
}
function appendSqlDetails(data) {
  const details=document.createElement('details'),label=document.createElement('summary'),sql=document.createElement('pre'),params=document.createElement('pre');
  details.id='executed-query';details.className='card evidence';label.textContent=data.generated?'SQL που δημιούργησε το AI':'SQL που εκτελέστηκε';sql.textContent=data.sql;
  params.textContent='Παράμετροι ερωτήματος: '+JSON.stringify(data.parameters||{},null,2)+'\nΗμερομηνία επιλογής: '+(data.scope||$('date').value)+' · Χώρος: '+(data.storeId||$('store').value)+'\n@CompanyId / @FiscalYearId: από τις τοπικές ρυθμίσεις του connector. Τα φίλτρα ισχύουν μόνο όπου χρησιμοποιούνται στο SQL.';
  details.append(label,sql,params);$('results').append(details);
}
function downloadCsv(table) {
  const esc=v=>{const s=v===null||v===undefined?'':String(v);return /[",\r\n;]/.test(s)?'"'+s.replaceAll('"','""')+'"':s;};
  const lines=[table.columns.map(esc).join(';'),...table.rows.map(r=>r.map(esc).join(';'))];
  const blob=new Blob(['\uFEFF'+lines.join('\r\n')],{type:'text/csv;charset=utf-8'});
  const url=URL.createObjectURL(blob),link=document.createElement('a');
  link.href=url;link.download='query-results.csv';link.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
}
function render(data) {
  $('results').hidden=false; $('summary').textContent=data.summary;
  let queryTable=$('query-results');
  if(queryTable) queryTable.remove();
  const oldSql=$('executed-query');if(oldSql)oldSql.remove();
  if(data.kind==='clarification') {
    $('result-title').textContent='Χρειάζεται διευκρίνιση';$('metrics').hidden=true;$('stock-table').hidden=true;
    $('source').textContent='Χωρίς εκτέλεση SQL';$('warnings').replaceChildren();$('provenance').textContent='Δώστε την πληροφορία στην επόμενη ερώτηση μαζί με το αρχικό αίτημα.';return;
  }
  if(data.kind==='query') {
    $('result-title').textContent=data.queryTitle; $('metrics').hidden=true;$('stock-table').hidden=true;
    $('source').textContent='ERP · Πραγματικό query';$('source').className='badge online';$('warnings').replaceChildren();(data.warnings||[]).forEach(w=>{const li=document.createElement('li');li.textContent=w;$('warnings').append(li);});
    $('provenance').textContent='Ανάκτηση: '+timestamp(data.table.retrievedAt)+' · Έκδοση query: '+data.table.revision+' · '+(data.aiSummary?'Σύνοψη AI με αποτελέσματα SQL':'Αποτελέσματα SQL');
    const wrap=createInteractiveTable(data.table,data.queryTitle,500,'table-scroll');wrap.id='query-results';wrap.className='card table-card';
    $('results').append(wrap);
    if(data.sql) appendSqlDetails(data);
    return;
  }
  if(data.kind==='conversation') {
    $('result-title').textContent='Απάντηση βάσει συνομιλίας'; $('metrics').hidden=true; $('stock-table').hidden=true;
    $('source').textContent='ΣΥΝΟΜΙΛΙΑ'; $('source').className='badge online';
    $('provenance').textContent=`Πηγή: ${data.source} · Έκδοση γνώσης: ${data.revision} · Απάντηση με βάση το ιστορικό διαλόγου, χωρίς νέο query βάσης.`;
    $('warnings').replaceChildren();
    return;
  }
  const isKnowledge = data.kind === 'knowledge';
  $('result-title').textContent = isKnowledge ? 'Απάντηση από την εταιρική γνώση' : 'Αποτέλεσμα ελέγχου';
  $('metrics').hidden=isKnowledge; $('stock-table').hidden=isKnowledge;
  if(isKnowledge) {
    $('source').textContent='ΓΝΩΣΗ ΕΤΑΙΡΕΙΑΣ'; $('source').className='badge online';
    $('provenance').textContent=`Πηγή: ${data.source} · Έκδοση: ${data.revision} · AI απάντηση από καταγεγραμμένα στοιχεία, χωρίς ανάκτηση αποθέματος.`;
    $('warnings').replaceChildren(); data.evidence.forEach(text=>{const li=document.createElement('li');li.textContent='Απόσπασμα πηγής: '+text;$('warnings').append(li);});
    return;
  }
  $('source').textContent=data.source === 'Demo' ? 'DEMO · Συνθετικά δεδομένα' : 'ERP · Πραγματική πηγή';
  $('source').className='badge '+(data.source === 'Demo' ? 'demo' : 'online');
  $('metrics').replaceChildren();
  const metricValues = data.coverageReady && data.operation !== 'stock' ? [
    ['Εγγραφές στον πίνακα',data.rows.length],['Με έλλειψη',data.rows.filter(x=>x.status==='shortage').length],['Χωρίς αξιολόγηση',data.rows.filter(x=>x.status==='unknown').length]
  ] : [['Εγγραφές αποθέματος',data.rows.length],['Έλεγχος επάρκειας',data.coverageReady?'Διαθέσιμος':'Εκκρεμεί'],['Αποθηκευτικός χώρος',storeLabel(data.scope.storeId)]];
  metricValues.forEach(([label,value],i)=>{const box=document.createElement('div');box.className='metric'+(i===1?' alert':'');const caption=document.createElement('span');caption.textContent=label;const n=document.createElement('strong');n.textContent=value;box.append(caption,n);$('metrics').append(box);});
  $('rows').replaceChildren();
  data.rows.forEach(row=>{
    const tr=document.createElement('tr');
    const item=document.createElement('td');item.textContent=row.description;const code=document.createElement('small');code.textContent=row.code;item.append(code);tr.append(item);
    [row.unit,number(row.stock),number(row.demand),number(row.shortage)].forEach(value=>{const td=document.createElement('td');td.textContent=value;tr.append(td);});
    const state=document.createElement('td'),pill=document.createElement('span');pill.className='pill '+row.status;pill.textContent={covered:'Καλύπτεται',shortage:'Έλλειψη',unknown:'Μη αξιολογήσιμο'}[row.status]||'Άγνωστο';state.append(pill);tr.append(state);
    const orders=document.createElement('td');orders.textContent=row.orders.join(', ')||'—';tr.append(orders);$('rows').append(tr);
  });
  if(!data.rows.length){const tr=document.createElement('tr'),td=document.createElement('td');td.colSpan=7;td.textContent='Δεν υπάρχουν εγγραφές για εμφάνιση σε αυτόν τον έλεγχο.';tr.append(td);$('rows').append(tr);}
  $('count').textContent=data.rows.length+' εγγραφές';
  $('provenance').textContent=`Ημερομηνία ελέγχου: ${data.scope.date} · Χώρος: ${storeLabel(data.scope.storeId)} · Ανάκτηση: ${timestamp(data.retrievedAt)} · Ανανέωση πηγής: ${timestamp(data.sourceUpdatedAt)} · ${data.router} · Αίτημα: ${data.requestId}`;
  $('warnings').replaceChildren();data.warnings.forEach(w=>{const li=document.createElement('li');li.textContent=w;$('warnings').append(li);});
}

async function loadKnowledge() {
  const activeToken=token;
  $('knowledge-status').textContent='Φόρτωση καταγεγραμμένων στοιχείων…';
  const data=await api('/api/knowledge');
  if(token !== activeToken || !token) return;
  $('knowledge-rows').replaceChildren();
  data.documents.forEach(row=>{
    const tr=document.createElement('tr');
    [row.code,row.abbreviation,row.description,`${row.storeId} · ${row.storeName}`].forEach(value=>{const td=document.createElement('td');td.textContent=value;tr.append(td);});
    $('knowledge-rows').append(tr);
  });
  $('knowledge-text').textContent=data.markdown;
  $('knowledge-status').textContent=`${data.documents.length} κωδικοί · Πηγή: ${data.source} · Έκδοση: ${data.revision}`;
}
$('refresh-knowledge').addEventListener('click',async()=>{
  $('refresh-knowledge').disabled=true;
  try{await loadKnowledge();}catch(e){$('knowledge-status').textContent=e.message;$('knowledge-rows').replaceChildren();$('knowledge-text').textContent='';}
  finally{$('refresh-knowledge').disabled=false;}
});

async function loadQueryCatalog() {
  const activeToken=token;
  const data=await api('/api/queries');
  if(token !== activeToken || !token) return;
  $('queries-status').textContent=data.note;
  $('query-list').replaceChildren();
  data.queries.forEach(query=>{
    const article=document.createElement('article');article.className='query-entry';article.dataset.queryId=query.id;
    const info=document.createElement('div');info.className='query-description';
    const title=document.createElement('h3');title.textContent=query.title;
    const summary=document.createElement('p');summary.textContent=query.summary;
    const source=document.createElement('p');source.className='muted';source.textContent=`${query.execution === 'saved' ? 'Ενεργό query · διαθέσιμο στο AI' : query.execution === 'reference' ? 'Παλαιό query αναφοράς · αποθηκεύστε ξανά για ενεργοποίηση' : 'Ενσωματωμένο στον connector'} · ${query.id} · ${query.source} · Έκδοση ${query.revision}`;
    const details=document.createElement('details');const label=document.createElement('summary');label.textContent='Παράμετροι, αποτελέσματα και περιορισμοί';
    const documentation=document.createElement('pre');documentation.className='query-documentation';documentation.textContent=query.documentation;
    details.append(label,documentation);info.append(title,summary,source,details);
    const code=document.createElement('pre');code.className='query-sql';code.setAttribute('aria-label','SQL: '+query.title);code.textContent=query.sql;
    article.append(info,code);$('query-list').append(article);
  });
}
$('logout').addEventListener('click',()=>{ $('query-list').replaceChildren(); $('queries-status').textContent=''; });

function updateEntryKind() {
  const isQuery=$('entry-kind').value==='query';
  $('entry-sql-field').hidden=!isQuery; $('entry-sql').required=isQuery;
  $('entry-content-label').textContent=isQuery ? 'Τι απαντά το query / τι σημαίνουν τα δεδομένα *' : 'Περιγραφή / επιχειρησιακή σημασία *';
}
$('entry-kind').addEventListener('change',updateEntryKind);
$('library-form').addEventListener('reset',()=>{
  draftId=crypto.randomUUID(); $('entry-preview-panel').hidden=true; $('entry-preview').textContent='';
  setTimeout(updateEntryKind,0);
});
function getDraft() {
  return {id:draftId,kind:$('entry-kind').value,title:$('entry-title').value,content:$('entry-content').value,
    sql:$('entry-sql').value,parameters:$('entry-parameters').value,results:$('entry-results').value,
    limitations:$('entry-limitations').value,source:$('entry-source').value,expectedRevision:libraryRevision};
}
function renderLibrary(snapshot) {
  libraryRevision=snapshot.revision; libraryReady=true; $('retry-library').hidden=true;
  $('library-count').textContent=`(${snapshot.entries.length})`; $('library-list').replaceChildren();
  if(!snapshot.entries.length) {const p=document.createElement('p');p.className='muted';p.textContent='Δεν έχουν προστεθεί ακόμη καταχωρίσεις από τη web εφαρμογή.';$('library-list').append(p);}
  [...snapshot.entries].reverse().forEach(entry=>{
    const item=document.createElement('article');item.className='saved-entry';item.dataset.entryId=entry.id;
    const title=document.createElement('h3');title.textContent=entry.title;
    const meta=document.createElement('p');meta.className='muted';meta.textContent=`${entry.kind==='query'?(entry.executable?'Ενεργό query · διαθέσιμο στο AI':'Παλαιό query αναφοράς'):'Γνώση από χρήστη'} · ${timestamp(entry.createdAt)} · ${entry.source}`;
    const content=document.createElement('p');content.textContent=entry.content;item.append(title,meta,content);
    if(entry.sql){const details=document.createElement('details'),label=document.createElement('summary'),sql=document.createElement('pre');label.textContent='Προβολή SQL';sql.textContent=entry.sql;details.append(label,sql);item.append(details);}
    $('library-list').append(item);
  });
  document.querySelectorAll('[data-library-action]').forEach(x=>x.disabled=libraryBusy);
}
async function loadLibrary() {
  const activeToken=token, data=await api('/api/library');
  if(activeToken!==token || !token)return;
  renderLibrary(data);
}
function showLibraryError(error) {
  $('library-notice').textContent=error.name==='TimeoutError'?'Η φόρτωση της γνώσης καθυστέρησε. Πατήστε επανάληψη ή αποθήκευση για νέα προσπάθεια.':error.message;
  $('retry-library').hidden=false;
}
$('retry-library').addEventListener('click',()=>refreshLibrary());
$('refresh-library').addEventListener('click',()=>refreshLibrary());
async function refreshLibrary(){
  if(libraryBusy)return;setLibraryBusy(true);
  try {await loadLibrary();$('library-notice').textContent='Η λίστα ενημερώθηκε. Το κείμενο της φόρμας διατηρήθηκε.';}
  catch(e){showLibraryError(e);}
  finally{setLibraryBusy(false);}
}
$('preview-entry').addEventListener('click',async()=>{
  if(libraryBusy || !$('library-form').reportValidity())return;
  setLibraryBusy(true);
  try {const data=await api('/api/library/preview',getDraft());$('entry-preview').textContent=data.markdown;$('entry-preview-panel').hidden=false;$('entry-preview-panel').open=true;}
  catch(e){$('library-notice').textContent=e.message;}
  finally{setLibraryBusy(false);}
});
$('library-form').addEventListener('submit',async e=>{
  e.preventDefault(); if(libraryBusy || !$('library-form').reportValidity())return;
  setLibraryBusy(true);
  const controls=[...$('library-form').querySelectorAll('input,textarea,select,button')];controls.forEach(x=>x.disabled=true);
  $('library-notice').textContent='Οργάνωση και αποθήκευση της καταχώρισης…';
  try {
    if(!libraryReady) await loadLibrary();
    const draft=getDraft();
    const snapshot=await api('/api/library',draft);renderLibrary(snapshot);$('library-form').reset();
    $('library-notice').textContent='Αποθηκεύτηκε σε Markdown. Η νέα γνώση είναι διαθέσιμη στην επόμενη ερώτηση του AI.';
    const refresh=await Promise.allSettled([loadKnowledge(),loadQueryCatalog()]);
    if(refresh.some(x=>x.status==='rejected')) $('library-notice').textContent+=' Δεν ανανεώθηκαν όλες οι προβολές· ανανεώστε τη σελίδα.';
  } catch(error) {
    showLibraryError(error);
    try {await loadLibrary();}catch { /* Keep the same request ID for a safe retry. */ }
  } finally {controls.forEach(x=>x.disabled=false);setLibraryBusy(false);}
});
$('download-knowledge').addEventListener('click',async()=>{
  if(libraryBusy)return;setLibraryBusy(true);
  try {
    const response=await fetch('/api/library/markdown',{headers:{Authorization:'Bearer '+token}});
    if(!response.ok)throw new Error('Δεν ήταν δυνατή η λήψη της γνώσης.');
    const url=URL.createObjectURL(await response.blob()),link=document.createElement('a');link.href=url;link.download='ai-knowledge.md';link.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
  } catch(e){$('library-notice').textContent=e.message;}
  finally{setLibraryBusy(false);}
});
$('logout').addEventListener('click',()=>{
  libraryReady=false;libraryRevision='empty';$('library-list').replaceChildren();$('library-count').textContent='';$('library-notice').textContent='';$('library-form').reset();
  document.querySelectorAll('[data-library-action]').forEach(x=>x.disabled=true);
});


async function loadSchema(){
 const activeToken=token,data=await api('/api/schema');if(!token || token!==activeToken)return;
 $('schema-status').textContent=data.available ? data.database+' · '+data.tables+' πίνακες · '+data.views+' views · '+data.columns+' στήλες · '+data.relations+' πεδία σχέσεων · Ανάκτηση: '+timestamp(data.capturedAt) : 'Δεν υπάρχει ακόμη απογραφή. Χρειάζεται ο ενημερωμένος SQL connector.';
 $('download-schema').disabled=!data.available;
 if(data.error)$('schema-notice').textContent=data.error;
 else if(data.available)$('schema-notice').textContent=(data.warnings||[]).join(' ');
}
$('refresh-schema').addEventListener('click',async()=>{
 $('refresh-schema').disabled=true;
 try {const response=await api('/api/schema/refresh',{});$('schema-notice').textContent=response.message;}
 catch(e){$('schema-notice').textContent=e.message;}finally{$('refresh-schema').disabled=false;}
});
$('download-schema').addEventListener('click',async()=>{
 try {const response=await fetch('/api/schema/markdown',{headers:{Authorization:'Bearer '+token},signal:AbortSignal.timeout(60000)});
 if(!response.ok)throw new Error('Δεν ήταν δυνατή η λήψη του σχήματος.');
 const url=URL.createObjectURL(await response.blob()),link=document.createElement('a');link.href=url;link.download='database-schema.md';link.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
 }catch(e){$('schema-notice').textContent=e.message;}
});
