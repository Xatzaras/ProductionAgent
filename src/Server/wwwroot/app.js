'use strict';
const $ = id => document.getElementById(id);
const HoverTip = (() => {
  let box = null, titleEl = null, bodyEl = null, metaEl = null, activeAnchor = null;
  function ensure() {
    if (box) return;
    box = document.createElement('div');
    box.id = 'hover-tip'; box.className = 'hover-tip'; box.hidden = true; box.setAttribute('role', 'tooltip');
    titleEl = document.createElement('div'); titleEl.className = 'hover-tip-title';
    bodyEl = document.createElement('div'); bodyEl.className = 'hover-tip-body';
    metaEl = document.createElement('div'); metaEl.className = 'hover-tip-meta';
    box.append(titleEl, bodyEl, metaEl);
    document.body.append(box);
    window.addEventListener('scroll', hide, true);
    window.addEventListener('keydown', e => { if (e.key === 'Escape') hide(); });
  }
  function position(anchor) {
    if (!box || box.hidden) return;
    const rect = anchor.getBoundingClientRect();
    const tipRect = box.getBoundingClientRect();
    const pad = 10;
    let left = Math.min(window.innerWidth - tipRect.width - pad, Math.max(pad, rect.left + Math.min(rect.width / 2, 40) - 24));
    let top = rect.bottom + 8;
    if (top + tipRect.height + pad > window.innerHeight && rect.top - tipRect.height - 8 > pad) {
      top = rect.top - tipRect.height - 8;
    }
    box.style.left = Math.round(left) + 'px';
    box.style.top = Math.round(Math.max(pad, top)) + 'px';
  }
  function show(anchor, data) {
    if (!data || (!data.title && !data.body)) return;
    ensure();
    activeAnchor = anchor;
    titleEl.textContent = data.title || ''; titleEl.hidden = !data.title;
    bodyEl.textContent = data.body || ''; bodyEl.hidden = !data.body;
    metaEl.textContent = data.meta || ''; metaEl.hidden = !data.meta;
    box.hidden = false;
    position(anchor);
  }
  function hide() {
    activeAnchor = null;
    if (box) box.hidden = true;
  }
  function bind(el, getter) {
    el.addEventListener('mouseenter', () => show(el, getter()));
    el.addEventListener('focusin', () => show(el, getter()));
    el.addEventListener('mouseleave', () => { if (activeAnchor === el) hide(); });
    el.addEventListener('focusout', () => { if (activeAnchor === el) hide(); });
  }
  return { bind, hide };
})();
window.HoverTip = HoverTip;
const staticStockColTips = [
  { title: 'Είδος', body: 'Ονομασία και εσωτερικός κωδικός του προϊόντος/υλικού που συμμετέχει στον έλεγχο.' },
  { title: 'Μονάδα Μέτρησης', body: 'Μονάδα μέτρησης (π.χ. ΚΙΛ, ΤΕΜ) — κάθε γραμμή συγκρίνει μόνο ποσότητες της ίδιας μονάδας.' },
  { title: 'Τρέχον Υπόλοιπο', body: 'Διαθέσιμο απόθεμα στον επιλεγμένο αποθηκευτικό χώρο κατά την εκτέλεση του ελέγχου.' },
  { title: 'Ημερήσια Ζήτηση', body: 'Αθροιστική ποσότητα από τις παραγγελίες πελατών για την επιλεγμένη ημερομηνία.' },
  { title: 'Έλλειψη', body: 'Ποσότητα που λείπει για να καλυφθεί η ζήτηση (μόνο όταν η ζήτηση υπερβαίνει το υπόλοιπο).' },
  { title: 'Κατάσταση Επάρκειας', body: 'Δείχνει αν το υπόλοιπο καλύπτει τη ζήτηση, αν υπάρχει έλλειψη ή αν λείπουν στοιχεία.' },
  { title: 'Σχετικές Παραγγελίες', body: 'Αριθμοί παραστατικών/παραγγελιών που δημιουργούν τη συγκεκριμένη ζήτηση.' }
];
document.querySelectorAll('#stock-table thead th').forEach((th, idx) => {
  const tip = staticStockColTips[idx];
  if (!tip) return;
  th.classList.add('th-has-tip');
  const dot = document.createElement('span'); dot.className = 'col-info-dot'; dot.textContent = '?'; dot.setAttribute('aria-hidden', 'true');
  const wrap = document.createElement('span'); wrap.className = 'th-tip-head';
  const txt = document.createElement('span'); txt.textContent = th.textContent;
  wrap.append(txt, dot); th.replaceChildren(wrap);
  HoverTip.bind(th, () => tip);
});
let token = '', busy = false, aiEnabled = false, pollTimer;
let libraryBusy=false, libraryReady=false, libraryRevision='empty', draftId=crypto.randomUUID();
let stores = [];
let activeView = 'production', activeSource = 'production', trainingSource = 'production';
let lastStatus = null;
const chatSessions = {
  production: { history: [], nodes: [] },
  entersoft: { history: [], nodes: [] }
};
let chatHistory = chatSessions.production.history;
const sourceSuffix = src => src === 'entersoft' ? '?source=entersoft' : '';
const views = {
  production: {
    header: 'ODYSSEUS / ΛΕΙΤΟΥΡΓΙΚΗ ΕΙΚΟΝΑ',
    eyebrow: 'ODYSSEUS INTELLIGENCE',
    title: 'Η εικόνα πριν την απόφαση.',
    subtitle: 'Ελέγξτε το απόθεμα. Εντοπίστε τις ελλείψεις. Δείτε τι χρειάζεται προσοχή.'
  },
  entersoft: {
    header: 'ENTERSOFT ERP / ΕΡΩΤΗΜΑΤΑ ΒΑΣΗΣ',
    eyebrow: 'ENTERSOFT ERP INTELLIGENCE',
    title: 'AI επόπτης · Entersoft.',
    subtitle: 'Ρωτήστε ελεύθερα για δεδομένα, πελάτες, παραστατικά, είδη και πίνακες της βάσης Entersoft.'
  },
  training: {
    header: 'ΕΚΠΑΙΔΕΥΣΗ LLM / ΓΝΩΣΗ & ΣΧΗΜΑ',
    eyebrow: 'LLM KNOWLEDGE & SCHEMA',
    title: 'Εκπαίδευση LLM.',
    subtitle: 'Διαχειριστείτε την εταιρική γνώση, τα αποθηκευμένα queries και το συγχρονισμένο σχήμα της βάσης.'
  }
};
function syncSourceBar() {
  const isEnt = activeSource === 'entersoft';
  $('store-field').hidden = isEnt;
  $('quick-actions').hidden = isEnt;
  if ($('entersoft-quick-actions')) $('entersoft-quick-actions').hidden = !isEnt;
  $('assistant-title').textContent = isEnt ? 'AI επόπτης · Entersoft' : 'AI επόπτης · Odysseus';
  $('question').placeholder = isEnt
    ? 'Ρωτήστε για το Entersoft ERP (πελάτες, παραστατικά, είδη, κινήσεις)… (Enter για αποστολή, Shift+Enter για νέα γραμμή)'
    : 'Ρωτήστε για την παραγωγή, τις συνταγές, τα είδη ή το απόθεμα… (Enter για αποστολή, Shift+Enter για νέα γραμμή)';
  if (!isEnt) {
    $('scope-note').textContent = 'Η ημερομηνία αφορά τη ζήτηση στο demo και τα παραστατικά στη λειτουργία SQL. Το απόθεμα SQL είναι το τρέχον υπόλοιπο της ρυθμισμένης χρήσης.';
  } else if (lastStatus?.entersoftConnected) {
    $('scope-note').textContent = lastStatus.entersoftDatabase
      ? `Ενεργός SQL connector για Entersoft · Βάση: ${lastStatus.entersoftDatabase} (${lastStatus.entersoftTables ?? 0} πίνακες · ${lastStatus.entersoftViews ?? 0} views)`
      : 'Ενεργός SQL connector για Entersoft · Αναμονή συγχρονισμού σχήματος και views.';
  } else {
    $('scope-note').textContent = lastStatus?.entersoftDatabase
      ? `Αποθηκευμένο σχήμα Entersoft: ${lastStatus.entersoftDatabase} (${lastStatus.entersoftTables ?? 0} πίνακες · ${lastStatus.entersoftViews ?? 0} views) — αναμονή ενεργού connector.`
      : 'Δεν έχει ρυθμιστεί ακόμη σύνδεση Entersoft DB. Συμπληρώστε τη από το «ProductionAgent Server» (Επιφάνεια Εργασίας) → «Entersoft DB ⚙».';
  }
}
function switchChatSource(nextSource) {
  if (nextSource === activeSource) return;
  const log = $('chat-log');
  chatSessions[activeSource].history = chatHistory;
  chatSessions[activeSource].nodes = [...log.childNodes];
  activeSource = nextSource;
  chatHistory = chatSessions[nextSource].history;
  log.replaceChildren(...chatSessions[nextSource].nodes);
  log.hidden = log.childNodes.length === 0;
  $('clear-chat').hidden = log.hidden;
  $('results').hidden = true;
  $('empty').hidden = !log.hidden;
  notice('');
}
function setView(name) {
  if (!views[name]) return;
  if (name === 'production' || name === 'entersoft') {
    if (busy && name !== activeSource) return;
    switchChatSource(name);
  }
  activeView = name;
  document.querySelectorAll('[data-view]').forEach(btn => {
    const isCurrent = btn.dataset.view === name;
    btn.classList.toggle('active', isCurrent);
    if (isCurrent) btn.setAttribute('aria-current', 'page');
    else btn.removeAttribute('aria-current');
  });
  $('view-production').hidden = name === 'training';
  $('view-training').hidden = name !== 'training';
  syncSourceBar();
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
const intFmt = v => new Intl.NumberFormat('el-GR', {maximumFractionDigits:0}).format(v || 0);
function renderAiUsage(usage) {
  if(!$('usage-tokens')) return;
  if(!usage){ $('usage-tokens').textContent='—'; $('usage-cost').textContent='—'; $('usage-detail').textContent='Μη διαθέσιμο'; return; }
  $('usage-tokens').textContent=intFmt(usage.totalTokens);
  if(!usage.pricingKnown && usage.totalTokens>0){
    $('usage-cost').textContent='Μη διαθ. τιμολόγιο';
  } else {
    const usd=Number(usage.estimatedCostUsd||0);
    const digits=usd>0 && usd<0.001 ? 5 : 4;
    $('usage-cost').textContent='$'+usd.toFixed(digits);
  }
  const parts=[`${intFmt(usage.requests)} κλήσεις`, `Είσ: ${intFmt(usage.inputTokens)}`, `Έξ: ${intFmt(usage.outputTokens)}`];
  if(usage.model) parts.push(usage.model);
  $('usage-detail').textContent=parts.join(' · ') + ' (εκτ. USD)';
}
function setBusy(value, animateNeural = value) { busy = value; document.querySelectorAll('[data-operation]').forEach(x=>x.disabled=value); $('ask').disabled=value || !aiEnabled; $('date').disabled=value; $('store').disabled=value; $('logout').disabled=value || libraryBusy; if(window.NeuralFX) window.NeuralFX.setThinking(animateNeural); }
function setLibraryBusy(value) {
  libraryBusy=value;
  document.querySelectorAll('[data-library-action]').forEach(x=>x.disabled=value);
  $('retry-library').disabled=value;$('reset-entry').disabled=value;$('logout').disabled=busy || value;
}
async function status(initial = false) {
  const data = await api('/api/status'); aiEnabled = data.aiEnabled; lastStatus = data;
  $('connection').textContent = data.connected ? 'Connector συνδεδεμένος' : 'Αναμονή connector';
  $('connection').className = 'badge'+(data.connected ? ' online' : '');
  $('ai-status').textContent = aiEnabled ? 'AI ενεργό · Αριθμητικοί έλεγχοι από C#' : 'AI μη ρυθμισμένο · Χρησιμοποιήστε τους έτοιμους ελέγχους';
  renderAiUsage(data.aiUsage);
  syncSourceBar();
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
$('logout').addEventListener('click',()=>{ token=''; clearInterval(pollTimer); chatSessions.production={history:[],nodes:[]}; chatSessions.entersoft={history:[],nodes:[]}; activeSource='production'; setView('production'); $('workspace').hidden=true; $('login').hidden=false; $('results').hidden=true; $('empty').hidden=false; $('rows').replaceChildren(); $('summary').textContent=''; $('warnings').replaceChildren(); $('metrics').replaceChildren(); $('provenance').textContent=''; $('question').value=''; $('knowledge-rows').replaceChildren(); $('knowledge-text').textContent=''; $('connection').textContent='Χωρίς σύνδεση'; $('connection').className='badge'; renderAiUsage(null); $('usage-detail').textContent='Σύνδεση για προβολή κατανάλωσης'; clearChatHistory(); notice(''); });
$('ask-form').addEventListener('submit',e=>{ e.preventDefault(); run(null); });
$('question').addEventListener('keydown',e=>{ if(e.key==='Enter' && !e.shiftKey && !e.isComposing){ e.preventDefault(); if(!busy && aiEnabled && $('question').value.trim()) run(null); } });
$('clear-chat').addEventListener('click',()=>{ clearChatHistory(); $('results').hidden=true; $('empty').hidden=false; notice(''); });
document.querySelectorAll('[data-operation]').forEach(button=>button.addEventListener('click',()=>run(button.dataset.operation)));
['date','store'].forEach(id=>$(id).addEventListener('change',()=>{ $('results').hidden=true; $('empty').hidden=false; notice(''); }));
const quickLabels={coverage:'Επάρκεια αποθέματος',shortages:'Είδη με έλλειψη',stock:'Υπόλοιπα ειδών','es-par-pdso-tim-diffs':'Διαφορές μεταξύ ΠΑΡ-ΠΔΣΟ-ΤΙΜ'};
function clearChatHistory() {
  chatHistory=[]; chatSessions[activeSource].history=chatHistory; chatSessions[activeSource].nodes=[];
  $('chat-log').replaceChildren(); $('chat-log').hidden=true; $('clear-chat').hidden=true;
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
function getColLabel(table, idx) {
  return (table?.columnMeta?.[idx]?.label) || table?.columns?.[idx] || ('Στήλη ' + (idx + 1));
}
function getColTip(columns, types, columnMeta, idx) {
  const raw = columns[idx] || ('Στήλη ' + (idx + 1));
  const meta = columnMeta?.[idx];
  const label = meta?.label || raw;
  const sqlType = types?.[idx] || '';
  return {
    title: label,
    body: meta?.description || (sqlType ? `Πεδίο βάσης «${raw}» (τύπος ${sqlType}).` : `Πεδίο βάσης «${raw}».`),
    meta: sqlType ? `Πεδίο SQL: ${raw} · ${sqlType}` : `Πεδίο SQL: ${raw}`
  };
}
function getExportColumns(table) {
  return (table.columns || []).map((_, i) => getColLabel(table, i));
}
const isNumericSqlType = t => /^(?:tinyint|smallint|int|bigint|decimal|numeric|float|real|money|smallmoney)(?:\(|$)/i.test(String(t || '').trim());
const isDiffCol = (raw, label) => /(?:diff|shortage|deviation|διαφ|αποκλ|ελλειψ)/i.test(String(raw || '') + ' ' + String(label || ''));
function parseCellNum(v) {
  if (v === null || v === undefined || v === '') return null;
  if (typeof v === 'number') return Number.isFinite(v) ? v : null;
  let s = String(v).trim().replace(/\s+/g, '');
  if (!s) return null;
  if (/^-?\d{1,3}(\.\d{3})+(,\d+)$/.test(s)) s = s.replaceAll('.', '').replace(',', '.');
  else if (/^-?\d+,\d+$/.test(s)) s = s.replace(',', '.');
  const n = Number(s);
  return Number.isFinite(n) ? n : null;
}
function formatGridCell(value, sqlType, diffCol) {
  if (value === null || value === undefined) return { text: 'NULL', isNum: false, isDiffAlert: false, rawTitle: '' };
  const rawStr = String(value);
  const midMatch = rawStr.match(/^(\d{4})-(\d{2})-(\d{2})T00:00:00(?:\.0+)?(?:Z|[+-]\d{2}:\d{2})?$/);
  if (midMatch) return { text: `${midMatch[3]}/${midMatch[2]}/${midMatch[1]}`, isNum: false, isDiffAlert: false, rawTitle: rawStr };
  const dtMatch = rawStr.match(/^(\d{4})-(\d{2})-(\d{2})T(\d{2}:\d{2})/);
  if (dtMatch && /date|time/i.test(sqlType || '')) return { text: `${dtMatch[3]}/${dtMatch[2]}/${dtMatch[1]} ${dtMatch[4]}`, isNum: false, isDiffAlert: false, rawTitle: rawStr };
  const numericCol = isNumericSqlType(sqlType) || diffCol;
  if (numericCol) {
    const n = parseCellNum(value);
    if (n !== null) {
      const isInt = /^(?:tinyint|smallint|int|bigint)(?:\(|$)/i.test(String(sqlType || '').trim());
      const formatted = new Intl.NumberFormat('el-GR', { minimumFractionDigits: diffCol ? 2 : 0, maximumFractionDigits: isInt ? 0 : 4 }).format(n);
      return { text: formatted, isNum: true, isDiffAlert: Boolean(diffCol && Math.abs(n) > 1e-9), rawTitle: '' };
    }
  }
  return { text: rawStr, isNum: false, isDiffAlert: false, rawTitle: rawStr.length > 34 ? rawStr : '' };
}
function buildTableElement(columns, types, rows, columnMeta) {
  const wrap=document.createElement('div'); wrap.className='chat-table-wrap erp-grid';
  const table=document.createElement('table'),head=document.createElement('thead'),header=document.createElement('tr'),body=document.createElement('tbody');
  const colFlags=columns.map((c,i)=>{
    const th=document.createElement('th'); th.className='th-has-tip'; th.tabIndex=0;
    const tip=getColTip(columns, types, columnMeta, i);
    const inner=document.createElement('span'); inner.className='th-tip-head';
    const textSpan=document.createElement('span'); textSpan.textContent=tip.title;
    const dot=document.createElement('span'); dot.className='col-info-dot'; dot.textContent='?'; dot.setAttribute('aria-hidden','true');
    inner.append(textSpan, dot); th.append(inner);
    th.setAttribute('aria-label', tip.title + ': ' + tip.body);
    HoverTip.bind(th, ()=>tip);
    header.append(th);
    return { sqlType: types?.[i] || '', diffCol: isDiffCol(c, tip.title) };
  });
  head.append(header);
  rows.forEach(row=>{
    const tr=document.createElement('tr');
    row.forEach((value,ci)=>{
      const td=document.createElement('td');
      const flag=colFlags[ci] || { sqlType: '', diffCol: false };
      const cell=formatGridCell(value, flag.sqlType, flag.diffCol);
      td.textContent=cell.text;
      if(cell.isNum) td.classList.add('cell-num');
      if(cell.isDiffAlert) td.classList.add('cell-diff-alert');
      if(cell.rawTitle) td.title=cell.rawTitle;
      tr.append(td);
    });
    body.append(tr);
  });
  table.append(head,body); wrap.append(table); return wrap;
}
function appendChatDetails(container, title, contentBuilder) {
  const details=document.createElement('details'); details.className='chat-details';
  const summary=document.createElement('summary'); summary.textContent=title;
  details.append(summary); contentBuilder(details); container.append(details);
}
async function downloadExcel(table, title) {
  const columns = table.useRawColumns ? table.columns : getExportColumns(table);
  const response=await fetch('/api/export/excel',{method:'POST',headers:{Authorization:'Bearer '+token,'Content-Type':'application/json'},body:JSON.stringify({title:title||'Αποτελέσματα',columns,types:table.types||null,rows:table.rows}),signal:AbortSignal.timeout(60000)});
  if(!response.ok){ let err={}; try{err=await response.json();}catch{} throw new Error(err.error||'Αποτυχία εξαγωγής Excel.'); }
  const url=URL.createObjectURL(await response.blob()),link=document.createElement('a');
  link.href=url;link.download='production-results.xlsx';link.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
}
function buildTableExplainTip(table, title) {
  const tm=table?.tableMeta;
  const desc=tm?.summary ? tm.summary.split(/(?<=[.!?;])\s+/)[0] : '';
  const body=[tm?.description && tm.description!==title ? tm.description : '', desc, `Σύνολο εγγραφών: ${table.rows.length}${tm?.scope ? ' · Ημ/νία: '+tm.scope : ''}`].filter(Boolean).join('\n');
  return { title: tm?.title || title || 'Αποτελέσματα ερωτήματος', body: body || 'Περάστε το ποντίκι πάνω από κάθε κεφαλίδα στήλης για αναλυτική εξήγηση.', meta: 'Επεξήγηση πίνακα' };
}
function createInteractiveTable(table, title, initialLimit, tableWrapClass) {
  const container=document.createElement('div');
  const toolbar=document.createElement('div');toolbar.className='chat-table-bar';
  const infoWrap=document.createElement('div');infoWrap.style.cssText='display:flex;align-items:center;gap:8px;flex-wrap:wrap';
  const info=document.createElement('span');info.className='muted';
  const total=table.rows.length;
  const normalInfoText=()=>shownAll || total<=initialLimit ? `${total} εγγραφές` : `Εμφανίζονται οι πρώτες ${initialLimit} από ${total} γραμμές`;
  let shownAll=total<=initialLimit, viewMode='normal', olapInstance=null;
  info.textContent=normalInfoText();
  const explainPill=document.createElement('span'); explainPill.className='table-explain-pill'; explainPill.tabIndex=0; explainPill.textContent='Τι βλέπω εδώ ⓘ';
  HoverTip.bind(explainPill, ()=>buildTableExplainTip(table, title));
  infoWrap.append(info, explainPill);
  const actions=document.createElement('div');actions.className='query-actions';
  let showAllBtn=null;
  if(total>initialLimit){
    showAllBtn=document.createElement('button');showAllBtn.type='button';showAllBtn.className='quiet';showAllBtn.textContent=`Εμφάνιση όλων (${total})`;
    actions.append(showAllBtn);
  }
  if(total>0 && window.OlapView){
    const unitPreset=window.OlapView.detectUnitSplitPreset ? window.OlapView.detectUnitSplitPreset(table) : null;
    let unitsBtn=null;
    const olapBtn=document.createElement('button');olapBtn.type='button';olapBtn.className='quiet olap-toggle-btn';olapBtn.textContent='Μετατροπή σε OLAP';
    const setMode=next=>{
      const currentEl=viewMode==='normal' ? tableEl : olapInstance.element;
      if(next==='normal'){
        if(olapInstance) olapInstance.element.replaceWith(tableEl);
        viewMode='normal';
        if(showAllBtn && !shownAll) showAllBtn.hidden=false;
        info.textContent=normalInfoText();
        olapBtn.textContent='Μετατροπή σε OLAP'; olapBtn.classList.remove('active-olap');
        if(unitsBtn){ unitsBtn.textContent='Μονάδες σε στήλες'; unitsBtn.classList.remove('active-olap'); }
        return;
      }
      if(!olapInstance) olapInstance=window.OlapView.create(table,tableWrapClass);
      if(next==='units' && unitPreset) olapInstance.applyPreset(unitPreset);
      olapInstance.setCompact(next==='units');
      if(currentEl!==olapInstance.element) currentEl.replaceWith(olapInstance.element);
      viewMode=next;
      if(showAllBtn) showAllBtn.hidden=true;
      info.textContent=next==='units' ? `Μονάδες σε στήλες · ${olapInstance.getSummary()}` : `Δυναμικό OLAP · ${total} αρχικές εγγραφές`;
      olapBtn.textContent=next==='olap' ? 'Προβολή κανονικού πίνακα' : 'Μετατροπή σε OLAP';
      olapBtn.classList.toggle('active-olap', next==='olap');
      if(unitsBtn){
        unitsBtn.textContent=next==='units' ? 'Κανονικές γραμμές' : 'Μονάδες σε στήλες';
        unitsBtn.classList.toggle('active-olap', next==='units');
      }
    };
    if(unitPreset){
      unitsBtn=document.createElement('button');unitsBtn.type='button';unitsBtn.className='quiet olap-toggle-btn';unitsBtn.textContent='Μονάδες σε στήλες';
      unitsBtn.addEventListener('click',()=>setMode(viewMode==='units'?'normal':'units'));
      actions.append(unitsBtn);
    }
    olapBtn.addEventListener('click',()=>setMode(viewMode==='olap'?'normal':'olap'));
    actions.append(olapBtn);
  }
  if(total>0){
    const xlsxBtn=document.createElement('button');xlsxBtn.type='button';xlsxBtn.className='quiet';xlsxBtn.textContent='Εξαγωγή Excel (.xlsx)';
    xlsxBtn.addEventListener('click',async()=>{
      xlsxBtn.disabled=true;
      const exportSrc=viewMode!=='normal' && olapInstance ? {...olapInstance.getExportTable(), useRawColumns:true} : table;
      const exportTitle=viewMode!=='normal' ? `${title || 'Αποτελέσματα'} (OLAP)` : title;
      try{ await downloadExcel(exportSrc,exportTitle); }
      catch(e){ notice(e.message,'error'); }
      finally{ xlsxBtn.disabled=false; }
    });
    const csvBtn=document.createElement('button');csvBtn.type='button';csvBtn.className='quiet';csvBtn.textContent='CSV';
    csvBtn.addEventListener('click',()=>{
      const exportSrc=viewMode!=='normal' && olapInstance ? {...olapInstance.getExportTable(), useRawColumns:true} : table;
      downloadCsv(exportSrc);
    });
    actions.append(xlsxBtn,csvBtn);
  }
  toolbar.append(infoWrap,actions);
  let tableEl=buildTableElement(table.columns,table.types,total>initialLimit?table.rows.slice(0,initialLimit):table.rows,table.columnMeta);
  tableEl.className=tableWrapClass + ' erp-grid';
  if(showAllBtn){
    showAllBtn.addEventListener('click',()=>{
      const full=buildTableElement(table.columns,table.types,table.rows,table.columnMeta);
      full.className=tableWrapClass + ' erp-grid';
      tableEl.replaceWith(full);tableEl=full;
      shownAll=true;
      info.textContent=normalInfoText();
      showAllBtn.remove();
      showAllBtn=null;
    });
  }
  container.append(toolbar,tableEl);
  return container;
}
function makeSaveField(labelText, control) {
  const wrap=document.createElement('div'), label=document.createElement('label');
  label.textContent=labelText; wrap.append(label, control); return wrap;
}
function buildChatSavePanel(suggestion, contextData, onSaved, onCancel) {
  let entryId=crypto.randomUUID();
  const targetSource=contextData?.source||'production';
  const suffix=sourceSuffix(targetSource);
  const panel=document.createElement('div'); panel.className='chat-save-panel';
  const head=document.createElement('div'); head.className='chat-save-panel-head';
  const badge=document.createElement('span'); badge.className='badge online';
  badge.textContent=suggestion.usedAi ? 'Αυτόματο συμπέρασμα AI' : 'Αυτόματη ανάλυση SQL';
  const hint=document.createElement('span'); hint.className='muted';
  hint.textContent='Ελέγξτε ή προσαρμόστε το συμπέρασμα πριν αποθηκευτεί μόνιμα.';
  head.append(badge, hint);

  const kindSel=document.createElement('select');
  if(suggestion.sql) kindSel.append(new Option('Query και επεξήγηση', 'query'));
  kindSel.append(new Option('Εταιρική γνώση / κανόνας', 'knowledge'));
  kindSel.value=suggestion.sql && suggestion.kind==='query' ? 'query' : 'knowledge';

  const titleInput=document.createElement('input');
  titleInput.type='text'; titleInput.maxLength=160; titleInput.required=true; titleInput.value=suggestion.title||'';
  const grid=document.createElement('div'); grid.className='chat-save-grid';
  grid.append(makeSaveField('Τύπος καταχώρισης', kindSel), makeSaveField('Τίτλος *', titleInput));

  const contentInput=document.createElement('textarea');
  contentInput.rows=4; contentInput.maxLength=6000; contentInput.required=true; contentInput.value=suggestion.content||'';

  const paramsInput=document.createElement('textarea');
  paramsInput.rows=2; paramsInput.maxLength=2000; paramsInput.value=suggestion.parameters||'';
  const resultsInput=document.createElement('textarea');
  resultsInput.rows=2; resultsInput.maxLength=2000; resultsInput.value=suggestion.results||'';
  const limitsInput=document.createElement('textarea');
  limitsInput.rows=2; limitsInput.maxLength=2000; limitsInput.value=suggestion.limitations||'';
  const sourceInput=document.createElement('input');
  sourceInput.type='text'; sourceInput.maxLength=500; sourceInput.value=suggestion.source||'Συνομιλία AI';

  const extra=document.createElement('details'); extra.className='chat-save-extra';
  const extraSum=document.createElement('summary');
  extraSum.textContent=suggestion.sql ? 'Παράμετροι, αποτελέσματα, περιορισμοί & SQL' : 'Παράμετροι, αποτελέσματα & περιορισμοί';
  const extraBody=document.createElement('div'); extraBody.className='chat-save-extra-body';
  extraBody.append(
    makeSaveField('Παράμετροι / πεδίο εφαρμογής', paramsInput),
    makeSaveField('Αποτελέσματα / μονάδες', resultsInput),
    makeSaveField('Περιορισμοί', limitsInput),
    makeSaveField('Πηγή', sourceInput)
  );
  if(suggestion.sql){
    const pre=document.createElement('pre'); pre.textContent=suggestion.sql;
    extraBody.append(makeSaveField('SQL query που θα αποθηκευτεί (όταν ο τύπος είναι Query)', pre));
  }
  extra.append(extraSum, extraBody);

  const errLine=document.createElement('p'); errLine.className='chat-save-error'; errLine.hidden=true;
  const confirmBtn=document.createElement('button'); confirmBtn.type='button'; confirmBtn.textContent='Επιβεβαίωση αποθήκευσης';
  const cancelBtn=document.createElement('button'); cancelBtn.type='button'; cancelBtn.className='quiet'; cancelBtn.textContent='Ακύρωση';
  const btns=document.createElement('div'); btns.className='chat-save-buttons';
  btns.append(confirmBtn, cancelBtn);

  cancelBtn.addEventListener('click', ()=>{ panel.remove(); onCancel(); });
  confirmBtn.addEventListener('click', async ()=>{
    errLine.hidden=true; errLine.textContent='';
    if(!titleInput.value.trim() || !contentInput.value.trim()){
      errLine.textContent='Συμπληρώστε τίτλο και συμπέρασμα/επεξήγηση.'; errLine.hidden=false; return;
    }
    confirmBtn.disabled=true; cancelBtn.disabled=true; confirmBtn.textContent='Αποθήκευση…';
    try{
      const latest=await api('/api/library'+suffix);
      const snapshot=await api('/api/library'+suffix, {
        id:entryId, kind:kindSel.value, title:titleInput.value.trim(), content:contentInput.value.trim(),
        sql:kindSel.value==='query' ? (suggestion.sql||'') : '',
        parameters:paramsInput.value.trim(), results:resultsInput.value.trim(),
        limitations:limitsInput.value.trim(), source:sourceInput.value.trim(),
        expectedRevision:latest.revision
      });
      if(targetSource===trainingSource) renderLibrary(snapshot);
      Promise.allSettled([loadKnowledge(), loadQueryCatalog()]);
      panel.remove();
      onSaved(kindSel.value);
    } catch(e){
      errLine.textContent=e.message; errLine.hidden=false;
      confirmBtn.disabled=false; cancelBtn.disabled=false; confirmBtn.textContent='Επιβεβαίωση αποθήκευσης';
    }
  });

  panel.append(head, grid, makeSaveField('Συμπέρασμα & επεξήγηση query *', contentInput), extra, errLine, btns);
  return panel;
}
function attachChatSaveAction(msg, data, turnContext) {
  const actions=document.createElement('div'); actions.className='chat-actions';
  const saveBtn=document.createElement('button'); saveBtn.type='button'; saveBtn.className='quiet chat-save-btn';
  saveBtn.textContent='Αποθήκευση στη γνώση ✦';
  const statusEl=document.createElement('span'); statusEl.className='chat-save-status'; statusEl.hidden=true;
  actions.append(saveBtn, statusEl);
  msg.append(actions);

  let panel=null, saved=false;
  saveBtn.addEventListener('click', async ()=>{
    if(saved) return;
    if(panel){
      panel.hidden=!panel.hidden;
      saveBtn.textContent=panel.hidden?'Εμφάνιση φόρμας αποθήκευσης':'Απόκρυψη φόρμας αποθήκευσης';
      if(!panel.hidden) scrollChat();
      return;
    }
    saveBtn.disabled=true; saveBtn.textContent='Σύνταξη συμπεράσματος…'; statusEl.hidden=true;
    if(window.NeuralFX) window.NeuralFX.setThinking(true);
    try{
      const suggestion=await api('/api/library/suggest'+sourceSuffix(turnContext?.source), {
        question:turnContext?.question||'',
        summary:data.summary||'',
        sql:data.sql||null,
        parameters:data.parameters||null,
        columns:data.table?.columns||null,
        types:data.table?.types||null,
        sampleRows:data.table?.rows?.slice(0,8)||null,
        rowCount:data.table?.rows?.length ?? null,
        warnings:data.warnings||null,
        scope:data.scope||null,
        storeId:data.storeId??null,
        queryTitle:data.queryTitle||null,
        history:(turnContext?.history||[]).slice(-6)
      });
      panel=buildChatSavePanel(
        suggestion, turnContext,
        kind=>{
          saved=true; panel=null;
          saveBtn.textContent='Αποθηκεύτηκε στη γνώση ✓'; saveBtn.classList.add('saved'); saveBtn.disabled=true;
          statusEl.textContent=kind==='query'?'Προστέθηκε στα ενεργά queries (Εκπαίδευση LLM).':'Προστέθηκε στους κανόνες γνώσης (Εκπαίδευση LLM).';
          statusEl.hidden=false;
        },
        ()=>{ panel=null; saveBtn.disabled=false; saveBtn.textContent='Αποθήκευση στη γνώση ✦'; }
      );
      msg.append(panel);
      saveBtn.disabled=false; saveBtn.textContent='Απόκρυψη φόρμας αποθήκευσης';
      scrollChat();
    } catch(e){
      statusEl.textContent=e.message; statusEl.hidden=false;
      saveBtn.disabled=false; saveBtn.textContent='Αποθήκευση στη γνώση ✦';
    } finally {
      if(window.NeuralFX) window.NeuralFX.setThinking(false);
      status().catch(()=>{});
    }
  });
}
async function copyText(text) {
  if(navigator.clipboard && navigator.clipboard.writeText){
    try{ await navigator.clipboard.writeText(text); return true; }catch{}
  }
  const ta=document.createElement('textarea');
  ta.value=text; ta.setAttribute('readonly',''); ta.className='sr-copy';
  document.body.append(ta); ta.select();
  let ok=false; try{ ok=document.execCommand('copy'); }catch{}
  ta.remove(); return ok;
}
function buildSsmsReadySql(sql, params, scope, storeId) {
  const cleanSql=String(sql||'').replace(/\r\n/g,'\n').trim();
  const body=cleanSql.endsWith(';') ? cleanSql : cleanSql+';';
  const matches=cleanSql.match(/@[A-Za-z_][A-Za-z0-9_]*/g)||[];
  const seen=[], seenLow=new Set();
  for(const m of matches){ const low=m.toLowerCase(); if(!seenLow.has(low)){ seenLow.add(low); seen.push(m); } }
  if(!seen.length) return body;

  const priority=['@CompanyId','@FiscalYearId','@StoreId','@Date','@From','@To'];
  const ordered=[
    ...priority.map(p=>seen.find(x=>x.toLowerCase()===p.toLowerCase())).filter(Boolean),
    ...seen.filter(x=>!priority.some(p=>p.toLowerCase()===x.toLowerCase()))
  ];
  const dateStr=scope || $('date')?.value || new Date().toISOString().slice(0,10);
  const dObj=new Date(dateStr+'T00:00:00Z');
  const nextDayStr=Number.isNaN(dObj.getTime()) ? dateStr : new Date(dObj.getTime()+86400000).toISOString().slice(0,10);
  const yearNum=dateStr.slice(0,4) || String(new Date().getFullYear());
  const storeNum=storeId ?? Number($('store')?.value || 1);
  const paramEntries=Object.entries(params||{});
  const getVal=name=>paramEntries.find(([k])=>k.toLowerCase()===name.toLowerCase())?.[1];

  const rows=ordered.map(name=>{
    const low=name.toLowerCase();
    if(low==='@companyid') return {name,type:'INT',val:'1',comment:'Συμπλήρωσε το ID της εταιρείας σου'};
    if(low==='@fiscalyearid') return {name,type:'INT',val:yearNum,comment:'Συμπλήρωσε το ID της χρήσης'};
    if(low==='@storeid') return {name,type:'INT',val:String(storeNum),comment:''};
    if(low==='@date') return {name,type:'DATETIME',val:`'${dateStr}'`,comment:''};
    if(low==='@from') return {name,type:'DATETIME',val:`'${dateStr}'`,comment:'Ημερομηνία Από (συμπεριλαμβάνεται)'};
    if(low==='@to') return {name,type:'DATETIME',val:`'${nextDayStr}'`,comment:'Ημερομηνία Έως (δεν συμπεριλαμβάνεται)'};
    const raw=getVal(name);
    if(raw===undefined || raw===null) return {name,type:'NVARCHAR(100)',val:"N''",comment:'Συμπλήρωσε τιμή'};
    const t=String(raw).trim();
    if(/^-?\d+$/.test(t) && (t==='0' || !t.startsWith('0')) && t.length<=9 && !/code/i.test(name)){
      return {name,type:'INT',val:t,comment:''};
    }
    const size=Math.min(4000,Math.max(20,Math.ceil((t.length+10)/10)*10));
    return {name,type:t.length>4000?'NVARCHAR(MAX)':`NVARCHAR(${size})`,val:`N'${t.replaceAll("'","''")}'`,comment:''};
  });
  const maxN=Math.max(14,...rows.map(r=>r.name.length+1));
  const maxT=Math.max(12,...rows.map(r=>r.type.length));
  const decls=rows.map(r=>{
    const stmt=`DECLARE ${r.name.padEnd(maxN,' ')} ${r.type.padEnd(maxT,' ')} = ${r.val};`;
    return r.comment ? `${stmt.padEnd(Math.max(stmt.length+1,54),' ')}-- ${r.comment}` : stmt;
  });
  return decls.join('\n')+'\n\n'+body;
}
function attachSqlCopyControls(details, data, preEl) {
  const bar=document.createElement('div'); bar.className='sql-copy-bar';
  const copySsmsBtn=document.createElement('button'); copySsmsBtn.type='button'; copySsmsBtn.className='quiet';
  copySsmsBtn.textContent='Copy για SSMS';
  const retouchBtn=document.createElement('button'); retouchBtn.type='button'; retouchBtn.className='quiet sql-retouch-btn';
  retouchBtn.textContent='AI Retouch & Copy ✦';
  const statusSpan=document.createElement('span'); statusSpan.className='sql-copy-status'; statusSpan.hidden=true;
  let retouchedPre=null, manualCopyBtn=null, lastRetouched=null;

  copySsmsBtn.addEventListener('click', async ()=>{
    const script=buildSsmsReadySql(data.sql, data.parameters, data.scope, data.storeId);
    const ok=await copyText(script);
    statusSpan.textContent=ok ? 'Αντιγράφηκε έτοιμο για SSMS ✓' : 'Δεν ήταν δυνατή η αυτόματη αντιγραφή.';
    statusSpan.hidden=false;
  });

  retouchBtn.addEventListener('click', async ()=>{
    retouchBtn.disabled=true; copySsmsBtn.disabled=true; retouchBtn.textContent='AI Retouch…';
    statusSpan.hidden=true;
    if(window.NeuralFX) window.NeuralFX.setThinking(true);
    try{
      const res=await api('/api/sql/retouch', {
        sql:data.sql,
        parameters:data.parameters||{},
        scope:data.scope || $('date')?.value || null,
        storeId:data.storeId ?? Number($('store')?.value || 1)
      });
      lastRetouched=res.sql;
      if(!retouchedPre){
        retouchedPre=document.createElement('pre'); retouchedPre.className='sql-retouched-pre';
        details.append(retouchedPre);
      }
      retouchedPre.textContent=res.sql;
      const ok=await copyText(res.sql);
      if(ok){
        if(manualCopyBtn){ manualCopyBtn.remove(); manualCopyBtn=null; }
        statusSpan.textContent=res.usedAi ? 'AI Retouch & Copy ολοκληρώθηκε ✓' : 'Μορφοποιήθηκε για SSMS & αντιγράφηκε ✓';
      } else {
        statusSpan.textContent='Το SQL ετοιμάστηκε παρακάτω — πατήστε Αντιγραφή.';
        if(!manualCopyBtn){
          manualCopyBtn=document.createElement('button'); manualCopyBtn.type='button'; manualCopyBtn.className='quiet';
          manualCopyBtn.textContent='Αντιγραφή SQL';
          manualCopyBtn.addEventListener('click', async ()=>{
            if(lastRetouched && await copyText(lastRetouched)){
              statusSpan.textContent='Αντιγράφηκε ✓'; manualCopyBtn.remove(); manualCopyBtn=null;
            }
          });
          bar.append(manualCopyBtn);
        }
      }
      statusSpan.hidden=false;
    } catch(e){
      statusSpan.textContent=e.message; statusSpan.hidden=false;
    } finally {
      retouchBtn.disabled=false; copySsmsBtn.disabled=false; retouchBtn.textContent='AI Retouch & Copy ✦';
      if(window.NeuralFX) window.NeuralFX.setThinking(false);
      status().catch(()=>{});
    }
  });

  bar.append(copySsmsBtn, retouchBtn, statusSpan);
  details.insertBefore(bar, preEl);
}
function appendAssistantMessage(data, turnContext) {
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
    appendChatDetails(msg,data.generated?'SQL που δημιούργησε το AI':'SQL που εκτελέστηκε',d=>{ const pre=document.createElement('pre'); pre.textContent=data.sql+'\n\nΠαράμετροι: '+JSON.stringify(data.parameters||{},null,2); d.append(pre); attachSqlCopyControls(d,data,pre); });
  }
  if((data.kind==='query' && data.sql) || (data.kind==='conversation' && data.summary)){
    attachChatSaveAction(msg,data,turnContext);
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
    appendChatDetails(msg,'SQL που δημιούργησε το AI',d=>{ const pre=document.createElement('pre'); pre.textContent=err.sql+'\n\nΠαράμετροι: '+JSON.stringify(err.parameters||{},null,2); d.append(pre); attachSqlCopyControls(d,err,pre); });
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
  const reqSource=activeSource;
  const historyToSend=chatHistory.slice(-10);
  appendUserMessage(promptText,date,storeId);
  chatHistory.push({role:'user',text:promptText});
  if(!operation) $('question').value='';
  setBusy(true, !operation); $('results').hidden=true; $('empty').hidden=true;
  notice(operation ? 'Γίνεται ανάκτηση από τον connector και έλεγχος δεδομένων…' : (reqSource==='entersoft' ? 'Το AI εξετάζει το ερώτημα στο Entersoft ERP…' : 'Το AI σκέφτεται και εξετάζει το ερώτημα…'), 'loading');
  try {
    const data=await api('/api/ask',{question:operation ? '' : questionText,date,storeId,operation,history:historyToSend,source:reqSource});
    if(data.kind==='query' && data.table){
      data.table.columnMeta=data.columnMeta||null;
      data.table.tableMeta={title:data.queryTitle,description:data.queryDescription,summary:data.summary,scope:data.scope,rows:data.table.rows.length};
    }
    chatHistory.push({
      role:'assistant',text:data.summary||'',sql:data.sql||null,kind:data.kind||data.operation||null,
      rowCount:data.table?.rows?.length ?? data.rows?.length ?? null,
      columns:data.table?.columns ?? null,
      sampleRows:data.table?.rows?.slice(0,8).map(r=>r.join(' | ')) ?? null
    });
    appendAssistantMessage(data, {question:promptText, history:historyToSend, source:reqSource});
    render(data); notice('');
  } catch(e) {
    chatHistory.push({role:'assistant',text:e.message,sql:e.sql||null,kind:'error'});
    notice(e.message, 'error');
    appendErrorMessage(e);
    if(e.sql){ $('results').hidden=false; $('result-title').textContent='Αποτυχία εκτέλεσης SQL'; $('metrics').hidden=true; $('stock-table').hidden=true; $('source').textContent='ERP · Αποτυχία'; $('source').className='badge'; $('summary').textContent=e.message; $('provenance').textContent='Επιλεγμένη ημερομηνία: '+(e.scope||date)+' · Χώρος: '+(e.storeId||storeId); $('warnings').replaceChildren(); const oldSql=$('executed-query'); if(oldSql)oldSql.remove(); appendSqlDetails(e); }
    else $('empty').hidden=false;
  }
  finally { setBusy(false, false); if(!operation) status().catch(()=>{}); }
}
function appendSqlDetails(data) {
  const details=document.createElement('details'),label=document.createElement('summary'),sql=document.createElement('pre'),params=document.createElement('pre');
  details.id='executed-query';details.className='card evidence';label.textContent=data.generated?'SQL που δημιούργησε το AI':'SQL που εκτελέστηκε';sql.textContent=data.sql;
  params.textContent='Παράμετροι ερωτήματος: '+JSON.stringify(data.parameters||{},null,2)+'\nΗμερομηνία επιλογής: '+(data.scope||$('date').value)+' · Χώρος: '+(data.storeId||$('store').value)+'\n@CompanyId / @FiscalYearId: από τις τοπικές ρυθμίσεις του connector. Τα φίλτρα ισχύουν μόνο όπου χρησιμοποιούνται στο SQL.';
  details.append(label,sql,params);attachSqlCopyControls(details,data,sql);$('results').append(details);
}
function downloadCsv(table) {
  const esc=v=>{const s=v===null||v===undefined?'':String(v);return /[",\r\n;]/.test(s)?'"'+s.replaceAll('"','""')+'"':s;};
  const cols=table.useRawColumns ? table.columns : getExportColumns(table);
  const lines=[cols.map(esc).join(';'),...table.rows.map(r=>r.map(esc).join(';'))];
  const blob=new Blob(['\uFEFF'+lines.join('\r\n')],{type:'text/csv;charset=utf-8'});
  const url=URL.createObjectURL(blob),link=document.createElement('a');
  link.href=url;link.download='query-results.csv';link.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
}
let currentResultTip = null;
HoverTip.bind($('result-title'), ()=>currentResultTip);
function render(data) {
  currentResultTip = null;
  $('results').hidden=false; $('summary').textContent=data.summary;
  let queryTable=$('query-results');
  if(queryTable) queryTable.remove();
  const oldSql=$('executed-query');if(oldSql)oldSql.remove();
  if(data.kind==='clarification') {
    $('result-title').textContent='Χρειάζεται διευκρίνιση';$('metrics').hidden=true;$('stock-table').hidden=true;
    $('source').textContent='Χωρίς εκτέλεση SQL';$('warnings').replaceChildren();$('provenance').textContent='Δώστε την πληροφορία στην επόμενη ερώτηση μαζί με το αρχικό αίτημα.';return;
  }
  if(data.kind==='query') {
    currentResultTip = buildTableExplainTip(data.table, data.queryTitle);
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

document.querySelectorAll('[data-training-source]').forEach(btn=>{
  btn.addEventListener('click',()=>{
    const next=btn.dataset.trainingSource;
    if(!next || next===trainingSource) return;
    trainingSource=next;
    document.querySelectorAll('[data-training-source]').forEach(b=>b.classList.toggle('active-source',b.dataset.trainingSource===trainingSource));
    libraryReady=false; libraryRevision='empty'; $('library-notice').textContent=''; $('schema-notice').textContent='';
    loadKnowledge().catch(e=>{ $('knowledge-status').textContent=e.message; });
    loadQueryCatalog().catch(e=>{ $('queries-status').textContent=e.message; });
    loadLibrary().catch(showLibraryError);
    loadSchema().catch(e=>{ $('schema-status').textContent=e.message; });
  });
});

async function loadKnowledge() {
  const activeToken=token, src=trainingSource;
  $('knowledge-status').textContent='Φόρτωση καταγεγραμμένων στοιχείων…';
  const data=await api('/api/knowledge'+sourceSuffix(src));
  if(token !== activeToken || !token || src!==trainingSource) return;
  const isEnt=src==='entersoft';
  $('knowledge-doc-table').hidden=isEnt;
  $('knowledge-footnote').hidden=isEnt;
  $('knowledge-rows').replaceChildren();
  (data.documents||[]).forEach(row=>{
    const tr=document.createElement('tr');
    [row.code,row.abbreviation,row.description,`${row.storeId} · ${row.storeName}`].forEach(value=>{const td=document.createElement('td');td.textContent=value;tr.append(td);});
    $('knowledge-rows').append(tr);
  });
  $('knowledge-text').textContent=data.markdown;
  $('knowledge-status').textContent=isEnt ? `Entersoft ERP · Πηγή: ${data.source} · Έκδοση: ${data.revision}` : `${data.documents.length} κωδικοί · Πηγή: ${data.source} · Έκδοση: ${data.revision}`;
}
$('refresh-knowledge').addEventListener('click',async()=>{
  $('refresh-knowledge').disabled=true;
  try{await loadKnowledge();}catch(e){$('knowledge-status').textContent=e.message;$('knowledge-rows').replaceChildren();$('knowledge-text').textContent='';}
  finally{$('refresh-knowledge').disabled=false;}
});

async function loadQueryCatalog() {
  const activeToken=token, src=trainingSource;
  const data=await api('/api/queries'+sourceSuffix(src));
  if(token !== activeToken || !token || src!==trainingSource) return;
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
  const activeToken=token, src=trainingSource, data=await api('/api/library'+sourceSuffix(src));
  if(activeToken!==token || !token || src!==trainingSource)return;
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
  try {const data=await api('/api/library/preview'+sourceSuffix(trainingSource),getDraft());$('entry-preview').textContent=data.markdown;$('entry-preview-panel').hidden=false;$('entry-preview-panel').open=true;}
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
    const snapshot=await api('/api/library'+sourceSuffix(trainingSource),draft);renderLibrary(snapshot);$('library-form').reset();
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
    const response=await fetch('/api/library/markdown'+sourceSuffix(trainingSource),{headers:{Authorization:'Bearer '+token}});
    if(!response.ok)throw new Error('Δεν ήταν δυνατή η λήψη της γνώσης.');
    const url=URL.createObjectURL(await response.blob()),link=document.createElement('a');link.href=url;link.download=trainingSource==='entersoft'?'entersoft-ai-knowledge.md':'ai-knowledge.md';link.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
  } catch(e){$('library-notice').textContent=e.message;}
  finally{setLibraryBusy(false);}
});
$('import-knowledge').addEventListener('click',()=>{ if(!libraryBusy) $('import-files').click(); });
$('import-files').addEventListener('change',async e=>{
  const files=[...(e.target.files||[])]; e.target.value='';
  if(!files.length || libraryBusy) return;
  setLibraryBusy(true); $('library-notice').textContent='Ανάγνωση και εισαγωγή αρχείων…';
  try{
    if(!libraryReady) await loadLibrary();
    const items=await Promise.all(files.map(async f=>({fileName:f.name, content:await f.text()})));
    const result=await api('/api/library/import'+sourceSuffix(trainingSource), {files:items, expectedRevision:libraryRevision});
    renderLibrary(result);
    $('library-notice').textContent=result.addedCount>0
      ? `Εισήχθησαν ${result.addedCount} νέες καταχωρίσεις (${trainingSource==='entersoft'?'Entersoft ERP':'Παραγωγή'}).`
      : 'Όλες οι ενότητες των αρχείων υπήρχαν ήδη στη γνώση.';
    Promise.allSettled([loadKnowledge(),loadQueryCatalog()]);
  }catch(err){ showLibraryError(err); }
  finally{ setLibraryBusy(false); }
});
$('logout').addEventListener('click',()=>{
  libraryReady=false;libraryRevision='empty';$('library-list').replaceChildren();$('library-count').textContent='';$('library-notice').textContent='';$('library-form').reset();
  document.querySelectorAll('[data-library-action]').forEach(x=>x.disabled=true);
});


async function loadSchema(){
 const activeToken=token, src=trainingSource, data=await api('/api/schema'+sourceSuffix(src));if(!token || token!==activeToken || src!==trainingSource)return;
 $('schema-status').textContent=data.available ? data.database+' · '+data.tables+' πίνακες · '+data.views+' views · '+data.columns+' στήλες · '+data.relations+' πεδία σχέσεων · Ανάκτηση: '+timestamp(data.capturedAt) : (src==='entersoft' ? 'Δεν υπάρχει ακόμη απογραφή Entersoft. Ρυθμίστε τη σύνδεση Entersoft DB στο ProductionAgent Server.' : 'Δεν υπάρχει ακόμη απογραφή. Χρειάζεται ο ενημερωμένος SQL connector.');
 $('download-schema').disabled=!data.available;
 if(data.error)$('schema-notice').textContent=data.error;
 else if(data.available)$('schema-notice').textContent=(data.warnings||[]).join(' ');
}
$('refresh-schema').addEventListener('click',async()=>{
 $('refresh-schema').disabled=true;
 try {const response=await api('/api/schema/refresh'+sourceSuffix(trainingSource),{});$('schema-notice').textContent=response.message;}
 catch(e){$('schema-notice').textContent=e.message;}finally{$('refresh-schema').disabled=false;}
});
$('download-schema').addEventListener('click',async()=>{
 try {const response=await fetch('/api/schema/markdown'+sourceSuffix(trainingSource),{headers:{Authorization:'Bearer '+token},signal:AbortSignal.timeout(60000)});
 if(!response.ok)throw new Error('Δεν ήταν δυνατή η λήψη του σχήματος.');
 const url=URL.createObjectURL(await response.blob()),link=document.createElement('a');link.href=url;link.download=trainingSource==='entersoft'?'entersoft-schema.md':'database-schema.md';link.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
 }catch(e){$('schema-notice').textContent=e.message;}
});
