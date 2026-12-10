'use strict';
(function (global) {
  const NUMERIC_SQL = /^(tinyint|smallint|int|bigint|decimal|numeric|float|real|money|smallmoney)$/i;
  const AGG_LABELS = { SUM: 'Άθροισμα', COUNT: 'Πλήθος', AVG: 'Μ.Ο.', MIN: 'Ελάχ.', MAX: 'Μέγ.' };
  const numberFmt = new Intl.NumberFormat('el-GR', { maximumFractionDigits: 4 });
  const normText = v => String(v ?? '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();

  const baseSqlType = t => String(t || '').trim().replace(/\(.*\)$/, '').trim();
  const colLabel = (table, idx) => (table?.columnMeta?.[idx]?.label) || table?.columns?.[idx] || ('Στήλη ' + (idx + 1));
  const colDesc = (table, idx) => table?.columnMeta?.[idx]?.description || '';
  const colMetaLine = (table, idx) => {
    const raw = table?.columns?.[idx] || '';
    const sqlType = table?.types?.[idx] || '';
    return raw ? (sqlType ? `Πεδίο SQL: ${raw} · ${sqlType}` : `Πεδίο SQL: ${raw}`) : '';
  };
  const colTip = (table, idx, extra) => ({
    title: colLabel(table, idx),
    body: [colDesc(table, idx), extra].filter(Boolean).join('\n'),
    meta: colMetaLine(table, idx)
  });
  function isNumericCol(table, colIdx) {
    const t = table.types && table.types[colIdx];
    if (t && NUMERIC_SQL.test(baseSqlType(t))) return true;
    if (t && /char|text|date|time|uniqueidentifier|bit/i.test(baseSqlType(t))) return false;
    let seen = 0, nums = 0;
    for (let i = 0; i < Math.min(table.rows.length, 40); i++) {
      const v = table.rows[i][colIdx];
      if (v === null || v === undefined || v === '') continue;
      seen++;
      if (typeof v === 'number' || /^-?\d+(?:\.\d+)?$/.test(String(v).trim())) nums++;
    }
    return seen > 0 && nums === seen;
  }
  function parseNum(v) {
    if (v === null || v === undefined || v === '') return null;
    if (typeof v === 'number') return Number.isFinite(v) ? v : null;
    let s = String(v).trim().replace(/\s+/g, '');
    if (!s) return null;
    if (/^-?\d{1,3}(\.\d{3})+(,\d+)$/.test(s)) s = s.replaceAll('.', '').replace(',', '.');
    else if (/^-?\d+,\d+$/.test(s)) s = s.replace(',', '.');
    const n = Number(s);
    return Number.isFinite(n) ? n : null;
  }
  function formatAggValue(val, agg) {
    if (val === null || val === undefined) return '—';
    if (agg === 'COUNT') return new Intl.NumberFormat('el-GR', { maximumFractionDigits: 0 }).format(val);
    return numberFmt.format(val);
  }
  function createBucket(len) {
    return Array.from({ length: len }, () => ({ sum: 0, count: 0, min: Infinity, max: -Infinity }));
  }
  function pushBucket(acc, row, measures) {
    for (let m = 0; m < measures.length; m++) {
      const b = acc[m];
      const raw = row[measures[m].col];
      if (measures[m].agg === 'COUNT') {
        if (raw !== null && raw !== undefined && raw !== '') b.count++;
        continue;
      }
      const n = parseNum(raw);
      if (n === null) continue;
      b.sum += n;
      b.count++;
      if (n < b.min) b.min = n;
      if (n > b.max) b.max = n;
    }
  }
  function evalBucket(b, agg) {
    if (agg === 'COUNT') return b.count;
    if (b.count === 0) return null;
    if (agg === 'SUM') return b.sum;
    if (agg === 'AVG') return b.sum / b.count;
    if (agg === 'MIN') return b.min;
    if (agg === 'MAX') return b.max;
    return null;
  }

  const isUnitColName = n => /(cntunit|munit|unitshort|\bunit\b|μοναδ|μ\.?μ\.?)/i.test(String(n || ''));
  const isQtyColName = n => /(quant|qty|ποσοτ)/i.test(String(n || ''));
  const isLineSeqColName = n => /(linenum|line_?no|\bseq\b|γραμμη)/i.test(String(n || ''));

  function detectUnitSplitPreset(table) {
    if (!table || !table.columns || !table.rows || !table.rows.length) return null;
    const unitCandidates = [];
    const qtyCandidates = [];
    table.columns.forEach((name, idx) => {
      if (!isNumericCol(table, idx) && isUnitColName(name)) unitCandidates.push({ name, idx });
      else if (isNumericCol(table, idx) && isQtyColName(name)) qtyCandidates.push({ name, idx });
    });
    if (!unitCandidates.length) return null;
    unitCandidates.sort((a, b) => Number(/id$/i.test(a.name)) - Number(/id$/i.test(b.name)));
    const unitIdx = unitCandidates[0].idx;
    let qtyIdx = qtyCandidates.length ? qtyCandidates[0].idx : -1;
    if (qtyIdx < 0) {
      qtyIdx = table.columns.findIndex((n, i) => i !== unitIdx && isNumericCol(table, i) && !/^bz.*id$|^id$/i.test(n.trim()));
    }
    if (qtyIdx < 0) return null;

    const distinctUnits = new Set();
    for (const r of table.rows) {
      const v = r[unitIdx];
      if (v !== null && v !== undefined && String(v).trim() !== '') distinctUnits.add(String(v).trim());
      if (distinctUnits.size >= 2) break;
    }
    if (distinctUnits.size < 2) return null;

    const rowCols = [];
    table.columns.forEach((name, idx) => {
      if (idx !== unitIdx && idx !== qtyIdx && !isLineSeqColName(name)) rowCols.push(idx);
    });
    if (!rowCols.length) return null;
    return {
      rows: rowCols,
      cols: [unitIdx],
      values: [{ col: qtyIdx, agg: 'SUM' }],
      filterCol: -1,
      filterText: '',
      sortCol: -1,
      sortDir: 'desc',
      omitRowTotal: true
    };
  }

  function defaultState(table) {
    const unitPreset = detectUnitSplitPreset(table);
    if (unitPreset) {
      return {
        ...unitPreset,
        rows: [...unitPreset.rows],
        cols: [...unitPreset.cols],
        values: unitPreset.values.map(v => ({ ...v }))
      };
    }
    const dims = [], meas = [];
    table.columns.forEach((name, idx) => {
      if (isNumericCol(table, idx)) {
        const looksId = /^bz.*id$|^id$/i.test(name.trim());
        meas.push({ idx, looksId });
      } else {
        dims.push(idx);
      }
    });
    meas.sort((a, b) => Number(a.looksId) - Number(b.looksId));
    const rows = dims.slice(0, 2);
    if (!rows.length && table.columns.length) rows.push(0);
    const values = meas.length
      ? [{ col: meas[0].idx, agg: 'SUM' }]
      : (table.columns.length ? [{ col: 0, agg: 'COUNT' }] : []);
    return { rows, cols: [], values, filterCol: -1, filterText: '', sortCol: -1, sortDir: 'desc', omitRowTotal: false };
  }

  function computePivot(table, state) {
    const filterQ = normText(state.filterText.trim());
    const filteredRows = !filterQ ? table.rows : table.rows.filter(r => {
      if (state.filterCol >= 0) return normText(r[state.filterCol]).includes(filterQ);
      return r.some(cell => normText(cell).includes(filterQ));
    });

    const rowFields = state.rows, colFields = state.cols, measures = state.values;
    const colKeyMap = new Map();
    const rowGroupMap = new Map();
    const grandBuckets = new Map();
    const overallTotals = createBucket(measures.length);

    for (const row of filteredRows) {
      const rVals = rowFields.map(idx => (row[idx] === null || row[idx] === undefined || row[idx] === '') ? '(Κενό)' : String(row[idx]));
      const rKey = JSON.stringify(rVals);
      const cVals = colFields.map(idx => (row[idx] === null || row[idx] === undefined || row[idx] === '') ? '(Κενό)' : String(row[idx]));
      const cKey = colFields.length ? JSON.stringify(cVals) : '__all__';

      if (colFields.length && !colKeyMap.has(cKey)) colKeyMap.set(cKey, cVals);
      let rEntry = rowGroupMap.get(rKey);
      if (!rEntry) {
        rEntry = { labels: rVals, cells: new Map(), rowTotal: createBucket(measures.length) };
        rowGroupMap.set(rKey, rEntry);
      }
      let cellBucket = rEntry.cells.get(cKey);
      if (!cellBucket) {
        cellBucket = createBucket(measures.length);
        rEntry.cells.set(cKey, cellBucket);
      }
      pushBucket(cellBucket, row, measures);
      pushBucket(rEntry.rowTotal, row, measures);

      if (colFields.length) {
        let colTotal = grandBuckets.get(cKey);
        if (!colTotal) {
          colTotal = createBucket(measures.length);
          grandBuckets.set(cKey, colTotal);
        }
        pushBucket(colTotal, row, measures);
      }
      pushBucket(overallTotals, row, measures);
    }

    const colKeys = colFields.length
      ? [...colKeyMap.entries()].sort((a, b) => a[0].localeCompare(b[0], 'el')).map(([k, labels]) => ({ key: k, label: labels.join(' · ') }))
      : [{ key: '__all__', label: '' }];
    const hasSplitCols = colFields.length > 0;
    const omitRowTotal = Boolean(state.omitRowTotal) || colFields.some(idx => isUnitColName(table.columns[idx]));
    const showRowTotal = hasSplitCols && !omitRowTotal;
    const effectiveMeasures = measures.length ? measures : [];

    const headers = [], headerMeta = [], types = [];
    if (rowFields.length) {
      rowFields.forEach(idx => {
        headers.push(colLabel(table, idx));
        headerMeta.push(colTip(table, idx, 'Ομαδοποίηση γραμμών OLAP · Κλικ για ταξινόμηση'));
        types.push('nvarchar');
      });
    } else {
      headers.push('Σύνολο');
      headerMeta.push({ title: 'Σύνολο', body: 'Συνοπτική γραμμή όλων των εγγραφών του πίνακα.', meta: 'Κλικ για ταξινόμηση' });
      types.push('nvarchar');
    }
    colKeys.forEach(ck => {
      effectiveMeasures.forEach(m => {
        const lbl = colLabel(table, m.col);
        const mLabel = `${lbl} (${AGG_LABELS[m.agg]})`;
        headers.push(ck.label ? `${ck.label} · ${mLabel}` : mLabel);
        headerMeta.push(colTip(table, m.col, `Υπολογισμός OLAP: ${AGG_LABELS[m.agg]}${ck.label ? ' για «' + ck.label + '»' : ''} · Κλικ για ταξινόμηση`));
        types.push('decimal');
      });
    });
    if (showRowTotal) {
      effectiveMeasures.forEach(m => {
        const lbl = colLabel(table, m.col);
        headers.push(`Σύνολο · ${lbl} (${AGG_LABELS[m.agg]})`);
        headerMeta.push(colTip(table, m.col, `Οριζόντιο σύνολο (${AGG_LABELS[m.agg]}) σε όλες τις στήλες · Κλικ για ταξινόμηση`));
        types.push('decimal');
      });
    }

    const rowEntries = [...rowGroupMap.values()];
    if (!rowFields.length && !rowEntries.length && filteredRows.length === 0) {
      rowEntries.push({ labels: ['Όλες οι εγγραφές'], cells: new Map(), rowTotal: overallTotals });
    } else if (!rowFields.length && rowEntries.length) {
      rowEntries[0].labels = ['Όλες οι εγγραφές'];
    }

    const builtRows = rowEntries.map(entry => {
      const display = [...entry.labels];
      const raw = [...entry.labels];
      colKeys.forEach(ck => {
        const bucket = entry.cells.get(ck.key);
        effectiveMeasures.forEach((m, mi) => {
          const val = bucket ? evalBucket(bucket[mi], m.agg) : null;
          display.push(formatAggValue(val, m.agg));
          raw.push(val === null ? null : String(Number(val.toFixed(6))));
        });
      });
      if (showRowTotal) {
        effectiveMeasures.forEach((m, mi) => {
          const val = evalBucket(entry.rowTotal[mi], m.agg);
          display.push(formatAggValue(val, m.agg));
          raw.push(val === null ? null : String(Number(val.toFixed(6))));
        });
      }
      return { display, raw };
    });

    if (state.sortCol >= 0 && state.sortCol < headers.length) {
      const idx = state.sortCol, dir = state.sortDir === 'asc' ? 1 : -1;
      builtRows.sort((a, b) => {
        const va = a.raw[idx], vb = b.raw[idx];
        const na = types[idx] === 'decimal' ? (va === null ? -Infinity : Number(va)) : null;
        const nb = types[idx] === 'decimal' ? (vb === null ? -Infinity : Number(vb)) : null;
        if (na !== null && nb !== null) return (na - nb) * dir;
        return String(va ?? '').localeCompare(String(vb ?? ''), 'el') * dir;
      });
    }

    const totalDisplay = rowFields.length ? rowFields.map((_, i) => i === 0 ? 'Γενικό Σύνολο' : '') : ['Γενικό Σύνολο'];
    const totalRaw = [...totalDisplay];
    colKeys.forEach(ck => {
      const bucket = hasSplitCols ? grandBuckets.get(ck.key) : overallTotals;
      effectiveMeasures.forEach((m, mi) => {
        const val = bucket ? evalBucket(bucket[mi], m.agg) : null;
        totalDisplay.push(formatAggValue(val, m.agg));
        totalRaw.push(val === null ? null : String(Number(val.toFixed(6))));
      });
    });
    if (showRowTotal) {
      effectiveMeasures.forEach((m, mi) => {
        const val = evalBucket(overallTotals[mi], m.agg);
        totalDisplay.push(formatAggValue(val, m.agg));
        totalRaw.push(val === null ? null : String(Number(val.toFixed(6))));
      });
    }

    return {
      headers,
      headerMeta,
      types,
      rows: builtRows,
      totalRow: { display: totalDisplay, raw: totalRaw },
      matchedCount: filteredRows.length,
      groupCount: builtRows.length
    };
  }

  function createOlapView(table, wrapClass) {
    const state = defaultState(table);
    let dragPayload = null;
    let currentPivot = computePivot(table, state);

    const root = document.createElement('div');
    root.className = 'olap-root';

    const builder = document.createElement('div');
    builder.className = 'olap-builder';

    const fieldsBox = document.createElement('div');
    fieldsBox.className = 'olap-fields-box';
    const fieldsHead = document.createElement('div');
    fieldsHead.className = 'olap-zone-title';
    fieldsHead.textContent = 'Πεδία αποτελέσματος (σύρετε ή πατήστε +)';
    const fieldsList = document.createElement('div');
    fieldsList.className = 'olap-field-pool';
    fieldsBox.append(fieldsHead, fieldsList);

    const zonesGrid = document.createElement('div');
    zonesGrid.className = 'olap-zones';

    function makeZone(key, title) {
      const box = document.createElement('div');
      box.className = 'olap-zone';
      box.dataset.zone = key;
      const head = document.createElement('div');
      head.className = 'olap-zone-title';
      head.textContent = title;
      const list = document.createElement('div');
      list.className = 'olap-drop-list';
      box.append(head, list);

      box.addEventListener('dragover', e => { e.preventDefault(); box.classList.add('over'); });
      box.addEventListener('dragleave', () => box.classList.remove('over'));
      box.addEventListener('drop', e => {
        e.preventDefault(); box.classList.remove('over');
        if (!dragPayload) return;
        moveFieldToZone(dragPayload.col, dragPayload.fromZone, dragPayload.fromIndex, key);
        dragPayload = null;
      });
      return { box, list };
    }

    const rowZone = makeZone('rows', 'Γραμμές (Ομαδοποίηση)');
    const colZone = makeZone('cols', 'Στήλες (Cross-Tab)');
    const valZone = makeZone('values', 'Τιμές / Αθροίσματα');
    zonesGrid.append(rowZone.box, colZone.box, valZone.box);

    const filterRow = document.createElement('div');
    filterRow.className = 'olap-controls';
    const filterColSelect = document.createElement('select');
    filterColSelect.setAttribute('aria-label', 'Στήλη φίλτρου OLAP');
    filterColSelect.append(new Option('Όλες οι στήλες', '-1'));
    table.columns.forEach((c, idx) => filterColSelect.append(new Option(colLabel(table, idx), String(idx))));
    const filterInput = document.createElement('input');
    filterInput.type = 'search';
    filterInput.placeholder = 'Γρήγορο φίλτρο τιμών πριν τα αθροίσματα…';
    const resetBtn = document.createElement('button');
    resetBtn.type = 'button';
    resetBtn.className = 'quiet';
    resetBtn.textContent = 'Επαναφορά OLAP';
    const metaLabel = document.createElement('span');
    metaLabel.className = 'muted';
    filterRow.append(filterColSelect, filterInput, resetBtn, metaLabel);

    const tableHost = document.createElement('div');
    tableHost.className = wrapClass + ' olap-table-host erp-grid';

    builder.append(fieldsBox, zonesGrid, filterRow);
    root.append(builder, tableHost);

    function removeFromZone(zone, index) {
      if (zone === 'rows') state.rows.splice(index, 1);
      else if (zone === 'cols') state.cols.splice(index, 1);
      else if (zone === 'values') state.values.splice(index, 1);
    }

    function moveFieldToZone(col, fromZone, fromIndex, targetZone) {
      if (fromZone && fromZone === targetZone) return;
      if (fromZone === 'rows' || fromZone === 'cols' || fromZone === 'values') {
        removeFromZone(fromZone, fromIndex);
      }
      if (targetZone === 'rows') {
        state.cols = state.cols.filter(c => c !== col);
        if (!state.rows.includes(col)) state.rows.push(col);
      } else if (targetZone === 'cols') {
        state.rows = state.rows.filter(c => c !== col);
        if (!state.cols.includes(col)) state.cols.push(col);
      } else if (targetZone === 'values') {
        const agg = isNumericCol(table, col) ? 'SUM' : 'COUNT';
        if (!state.values.some(v => v.col === col && v.agg === agg)) {
          state.values.push({ col, agg });
        }
      }
      state.sortCol = -1;
      renderAll();
    }

    function renderPool() {
      fieldsList.replaceChildren();
      table.columns.forEach((name, idx) => {
        const numeric = isNumericCol(table, idx);
        const chip = document.createElement('div');
        chip.className = 'olap-chip' + (numeric ? ' numeric' : '');
        chip.draggable = true;
        chip.addEventListener('dragstart', () => { dragPayload = { col: idx, fromZone: 'pool', fromIndex: -1 }; });

        const label = document.createElement('span');
        label.textContent = (numeric ? '# ' : '') + colLabel(table, idx);
        if (global.HoverTip) global.HoverTip.bind(label, () => colTip(table, idx));
        const quickAdd = document.createElement('span');
        quickAdd.className = 'olap-quick-add';
        [['rows', '+Γ', 'Προσθήκη στις Γραμμές'], ['cols', '+Σ', 'Προσθήκη στις Στήλες'], ['values', '+Τ', 'Προσθήκη στις Τιμές']].forEach(([zone, txt, tip]) => {
          const b = document.createElement('button');
          b.type = 'button';
          b.className = 'olap-mini-btn';
          b.title = tip;
          b.textContent = txt;
          b.addEventListener('click', () => moveFieldToZone(idx, 'pool', -1, zone));
          quickAdd.append(b);
        });
        chip.append(label, quickAdd);
        fieldsList.append(chip);
      });
    }

    function renderZoneList(zoneKey, listEl, items) {
      listEl.replaceChildren();
      if (!items.length) {
        const empty = document.createElement('span');
        empty.className = 'olap-empty-hint';
        empty.textContent = 'Σύρετε πεδίο εδώ';
        listEl.append(empty);
        return;
      }
      items.forEach((item, idx) => {
        const colIdx = zoneKey === 'values' ? item.col : item;
        const pill = document.createElement('div');
        pill.className = 'olap-pill';
        pill.draggable = true;
        pill.addEventListener('dragstart', () => { dragPayload = { col: colIdx, fromZone: zoneKey, fromIndex: idx }; });

        const name = document.createElement('span');
        name.textContent = colLabel(table, colIdx);
        if (global.HoverTip) global.HoverTip.bind(name, () => colTip(table, colIdx));
        pill.append(name);

        if (zoneKey === 'values') {
          const sel = document.createElement('select');
          sel.setAttribute('aria-label', 'Συνάρτηση συνάθροισης');
          Object.entries(AGG_LABELS).forEach(([k, label]) => sel.append(new Option(label, k)));
          sel.value = item.agg;
          sel.addEventListener('change', () => { item.agg = sel.value; renderTable(); });
          pill.append(sel);
        }

        const rm = document.createElement('button');
        rm.type = 'button';
        rm.className = 'olap-rm-btn';
        rm.title = 'Αφαίρεση';
        rm.textContent = '×';
        rm.addEventListener('click', () => { removeFromZone(zoneKey, idx); state.sortCol = -1; renderAll(); });
        pill.append(rm);
        listEl.append(pill);
      });
    }

    function renderTable() {
      currentPivot = computePivot(table, state);
      metaLabel.textContent = `${currentPivot.groupCount} ομάδες από ${currentPivot.matchedCount} γραμμές`;
      tableHost.replaceChildren();
      if (!state.values.length && !state.rows.length) {
        const p = document.createElement('p');
        p.className = 'muted olap-warn';
        p.textContent = 'Επιλέξτε τουλάχιστον ένα πεδίο σε Γραμμές ή Τιμές.';
        tableHost.append(p);
        return;
      }
      const tbl = document.createElement('table');
      const thead = document.createElement('thead');
      const hr = document.createElement('tr');
      currentPivot.headers.forEach((h, i) => {
        const th = document.createElement('th');
        th.className = 'olap-sort-th th-has-tip' + (state.sortCol === i ? ' sorted' : '');
        const tip = currentPivot.headerMeta?.[i];
        th.textContent = h + (state.sortCol === i ? (state.sortDir === 'asc' ? ' ▲' : ' ▼') : '');
        if (tip && global.HoverTip) global.HoverTip.bind(th, () => tip);
        else th.title = 'Κλικ για ταξινόμηση';
        th.addEventListener('click', () => {
          if (state.sortCol === i) state.sortDir = state.sortDir === 'asc' ? 'desc' : 'asc';
          else { state.sortCol = i; state.sortDir = currentPivot.types[i] === 'decimal' ? 'desc' : 'asc'; }
          renderTable();
        });
        hr.append(th);
      });
      thead.append(hr);

      const isDiffCol = currentPivot.headers.map(h => /(?:διαφ|αποκλ|ελλειψ|diff|shortage)/i.test(String(h || '')));
      const tbody = document.createElement('tbody');
      currentPivot.rows.forEach(r => {
        const tr = document.createElement('tr');
        r.display.forEach((val, ci) => {
          const td = document.createElement('td');
          if (currentPivot.types[ci] === 'decimal') td.className = 'olap-num';
          if (isDiffCol[ci]) {
            const rawNum = parseNum(r.raw[ci]);
            if (rawNum !== null && Math.abs(rawNum) > 1e-9) td.classList.add('cell-diff-alert');
          }
          td.textContent = val;
          tr.append(td);
        });
        tbody.append(tr);
      });

      const tfoot = document.createElement('tfoot');
      const fr = document.createElement('tr');
      fr.className = 'olap-total-row';
      currentPivot.totalRow.display.forEach((val, ci) => {
        const td = document.createElement('td');
        if (currentPivot.types[ci] === 'decimal') td.className = 'olap-num';
        if (isDiffCol[ci]) {
          const rawNum = parseNum(currentPivot.totalRow.raw[ci]);
          if (rawNum !== null && Math.abs(rawNum) > 1e-9) td.classList.add('cell-diff-alert');
        }
        td.textContent = val;
        fr.append(td);
      });
      tfoot.append(fr);

      tbl.append(thead, tbody, tfoot);
      tableHost.append(tbl);
    }

    function renderAll() {
      renderPool();
      renderZoneList('rows', rowZone.list, state.rows);
      renderZoneList('cols', colZone.list, state.cols);
      renderZoneList('values', valZone.list, state.values);
      renderTable();
    }

    filterColSelect.addEventListener('change', () => { state.filterCol = Number(filterColSelect.value); renderTable(); });
    filterInput.addEventListener('input', () => { state.filterText = filterInput.value; renderTable(); });
    resetBtn.addEventListener('click', () => {
      Object.assign(state, defaultState(table));
      filterColSelect.value = '-1';
      filterInput.value = '';
      renderAll();
    });

    renderAll();

    return {
      element: root,
      setCompact(compact) {
        builder.hidden = Boolean(compact);
      },
      applyPreset(preset) {
        Object.assign(state, { ...preset, rows: [...preset.rows], cols: [...preset.cols], values: preset.values.map(v => ({ ...v })) });
        filterColSelect.value = '-1';
        filterInput.value = '';
        renderAll();
      },
      getSummary() {
        return `${currentPivot.groupCount} ομάδες από ${currentPivot.matchedCount} γραμμές`;
      },
      getExportTable() {
        return {
          columns: currentPivot.headers,
          types: currentPivot.types,
          rows: [...currentPivot.rows.map(r => r.raw), currentPivot.totalRow.raw]
        };
      }
    };
  }

  global.OlapView = { create: createOlapView, computePivot, defaultState, detectUnitSplitPreset };
})(window);
