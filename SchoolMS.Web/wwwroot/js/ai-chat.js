/* Floating AI chat box. Everything from the server is placed with textContent (never as HTML). */
(function () {
  'use strict';
  var panel = document.getElementById('aiPanel');
  var fab = document.getElementById('aiFab');
  if (!panel || !fab) return;
  var body = document.getElementById('aiBody');
  var form = document.getElementById('aiForm');
  var input = document.getElementById('aiInput');
  var send = document.getElementById('aiSend');
  var STORE = 'aiChat.v1.' + panel.dataset.user;
  var KEEP = 12;
  var state = { turns: [], context: null, open: false, wide: false };
  var info = null;
  var busy = false;
  var charts = [];

  try { state = Object.assign(state, JSON.parse(sessionStorage.getItem(STORE) || '{}')); } catch (e) { /* start fresh */ }
  function save() {
    state.turns = state.turns.slice(-KEEP);
    try { sessionStorage.setItem(STORE, JSON.stringify(state)); }
    catch (e) { state.turns = state.turns.slice(-3); try { sessionStorage.setItem(STORE, JSON.stringify(state)); } catch (x) { /* too big: not remembered */ } }
  }

  function el(tag, cls, text) {
    var n = document.createElement(tag);
    if (cls) n.className = cls;
    if (text != null) n.textContent = text;
    return n;
  }
  function button(text, onClick, cls) {
    var b = el('button', cls, text);
    b.type = 'button';
    b.addEventListener('click', onClick);
    return b;
  }
  // "**bold**" and new lines only
  function rich(node, text) {
    String(text || '').split('**').forEach(function (part, i) {
      part.split('\n').forEach(function (line, j) {
        if (j) node.appendChild(el('br'));
        if (line) node.appendChild(i % 2 ? el('strong', null, line) : document.createTextNode(line));
      });
    });
    return node;
  }

  // ── charts ──────────────────────────────────────────────────────────
  var chartLibrary;
  function loadCharts() {
    if (window.Chart) return Promise.resolve();
    if (!chartLibrary) chartLibrary = new Promise(function (ok, fail) {
      var s = document.createElement('script');
      s.src = 'https://cdnjs.cloudflare.com/ajax/libs/Chart.js/4.4.1/chart.umd.min.js';
      s.onload = ok;
      s.onerror = function () { chartLibrary = null; s.remove(); fail(); };
      document.head.appendChild(s);
    });
    return chartLibrary;
  }
  function css(name) { return getComputedStyle(panel).getPropertyValue(name).trim(); }
  var grouped = new Intl.NumberFormat('en-IN', { maximumFractionDigits: 2 });
  function formatValue(v, type) {
    if (v == null) return '—';
    if (type === 'money') return (v < 0 ? '-₹' : '₹') + grouped.format(Math.abs(v));
    return grouped.format(v) + (type === 'percent' ? '%' : '');
  }
  function shortValue(v, type) {
    var a = Math.abs(v), t;
    if (a >= 1e7) t = grouped.format(+(a / 1e7).toFixed(1)) + ' Cr';
    else if (a >= 1e5) t = grouped.format(+(a / 1e5).toFixed(1)) + ' L';
    else if (a >= 1e3) t = grouped.format(+(a / 1e3).toFixed(1)) + 'k';
    else t = grouped.format(a);
    return (v < 0 ? '-' : '') + (type === 'money' ? '₹' : '') + t + (type === 'percent' ? '%' : '');
  }

  function drawChart(host, data, type) {
    var old = host._chart;
    if (old) { old.destroy(); charts.splice(charts.indexOf(old), 1); }
    host.textContent = '';
    var canvas = el('canvas');
    canvas.setAttribute('role', 'img');
    canvas.setAttribute('aria-label', 'Chart. Yahi data neeche table me hai.');
    host.appendChild(canvas);
    var colors = [1, 2, 3, 4, 5, 6, 7, 8].map(function (i) { return css('--ai-s' + i); });
    var pie = type === 'pie';
    var longest = data.labels.reduce(function (m, l) { return Math.max(m, l.length); }, 0);
    var horizontal = type === 'bar' && !data.stacked && data.series.length === 1 && (longest > 12 && data.labels.length > 3);
    host.style.height = (horizontal ? Math.max(180, data.labels.length * 26 + 50) : pie ? 260 : 230) + 'px';
    var datasets = data.series.map(function (s, i) {
      var color = s.name === 'Other' ? css('--ai-muted') : colors[i % colors.length];
      if (pie) return { label: s.name, data: s.values, backgroundColor: data.labels.map(function (l, j) { return l === 'Other' ? css('--ai-muted') : colors[j % colors.length]; }), borderColor: css('--ai-surface'), borderWidth: 2 };
      if (type === 'line') return { label: s.name, data: s.values, borderColor: color, backgroundColor: color, borderWidth: 2, pointRadius: data.labels.length > 35 ? 0 : 4, pointHoverRadius: 6, tension: 0, spanGaps: true };
      return { label: s.name, data: s.values, backgroundColor: color, borderRadius: 4, maxBarThickness: 34, borderWidth: data.stacked ? 1 : 0, borderColor: css('--ai-surface') };
    });
    var ink = css('--ai-ink2'), grid = css('--ai-line');
    var valueAxis = { beginAtZero: true, stacked: !!data.stacked && type === 'bar', grid: { color: grid }, border: { display: false }, ticks: { color: css('--ai-muted'), font: { size: 10 }, callback: function (v) { return shortValue(v, data.valueType); } } };
    var nameAxis = { stacked: !!data.stacked && type === 'bar', grid: { display: false }, border: { color: grid }, ticks: { color: ink, font: { size: 10 }, autoSkip: !horizontal, maxRotation: 45, callback: function (v) { var l = this.getLabelForValue(v); return l.length > 24 ? l.slice(0, 23) + '…' : l; } } };
    var chart = new window.Chart(canvas, {
      type: pie ? 'pie' : type,
      data: { labels: data.labels, datasets: datasets },
      options: {
        responsive: true, maintainAspectRatio: false, animation: false, indexAxis: horizontal ? 'y' : 'x',
        interaction: pie ? { mode: 'nearest', intersect: true } : { mode: 'index', intersect: false, axis: horizontal ? 'y' : 'x' },
        plugins: {
          legend: { display: pie || datasets.length > 1, position: pie ? 'right' : 'top', labels: { color: ink, boxWidth: 10, boxHeight: 10, font: { size: 11 } } },
          tooltip: { callbacks: { label: function (c) {
            var v = pie ? c.parsed : horizontal ? c.parsed.x : c.parsed.y;
            if (!pie) return ' ' + c.dataset.label + ': ' + formatValue(v, data.valueType);
            var total = c.dataset.data.reduce(function (a, b) { return a + (b || 0); }, 0);
            return ' ' + c.label + ': ' + formatValue(v, data.valueType) + (total ? ' (' + (v * 100 / total).toFixed(1) + '%)' : '');
          } } }
        },
        scales: pie ? {} : horizontal ? { x: valueAxis, y: nameAxis } : { x: nameAxis, y: valueAxis }
      }
    });
    host._chart = chart;
    charts.push(chart);
  }

  function chartSection(card, data) {
    var tools = el('div', 'ai-chart-tools');
    var host = el('div', 'ai-chart');
    var canPie = data.series.length === 1 && data.valueType !== 'percent' && data.series[0].values.every(function (v) { return v == null || v >= 0; }) && data.labels.length <= 8;
    var current = data.type;
    var types = [['bar', 'Bar'], ['line', 'Line']];
    if (canPie || data.type === 'pie') types.push(['pie', 'Pie']);
    function show(type) {
      current = type;
      Array.prototype.forEach.call(tools.children, function (b) { b.setAttribute('aria-pressed', String(b.dataset.type === type)); });
      loadCharts().then(function () { drawChart(host, data, current); })
        .catch(function () { host.textContent = 'Chart library load nahi hui (internet check karein). Data neeche table me hai.'; host.style.height = 'auto'; });
    }
    types.forEach(function (t) { var b = button(t[1], function () { show(t[0]); }); b.dataset.type = t[0]; tools.appendChild(b); });
    card.appendChild(tools);
    card.appendChild(host);
    if (data.note) card.appendChild(el('div', 'ai-note', data.note));
    // the canvas needs its final size, so draw once the card is on the page
    // (a timer, not requestAnimationFrame: that one never fires while the tab is in the background)
    setTimeout(function () { show(current); }, 0);
  }

  function table(data) {
    var wrap = el('div', 'ai-table');
    var t = el('table');
    var numeric = data.columns.map(function (c) { return c.type === 'money' || c.type === 'number' || c.type === 'percent'; });
    var head = t.createTHead().insertRow();
    data.columns.forEach(function (c, i) { head.appendChild(el('th', numeric[i] ? 'ai-num' : null, c.label)); });
    var tb = t.createTBody();
    data.rows.forEach(function (r) {
      var tr = tb.insertRow();
      r.forEach(function (v, i) { var td = tr.insertCell(); td.textContent = v; if (numeric[i]) td.className = 'ai-num'; });
    });
    wrap.appendChild(t);
    return wrap;
  }

  function copyTable(data, btn) {
    var lines = [data.columns.map(function (c) { return c.label; })].concat(data.rows)
      .map(function (r) { return r.join('\t'); }).join('\n');
    var done = function (text) { btn.textContent = text; setTimeout(function () { btn.textContent = 'Copy'; }, 1500); };
    if (!navigator.clipboard) return done('Copy nahi hua');
    navigator.clipboard.writeText(lines).then(function () { done('Copy ho gaya'); }, function () { done('Copy nahi hua'); });
  }

  function post(url, data) {
    return fetch(url, { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest' }, body: JSON.stringify(data) });
  }

  function download(spec, btn) {
    btn.disabled = true;
    btn.textContent = 'Excel ban rahi hai…';
    post('/Assistant/Export', spec).then(function (r) {
      var type = r.headers.get('Content-Type') || '';
      if (!r.ok || type.indexOf('spreadsheet') < 0) throw new Error();
      var m = /filename="?([^";]+)/.exec(r.headers.get('Content-Disposition') || '');
      return r.blob().then(function (blob) {
        var a = el('a');
        a.href = URL.createObjectURL(blob);
        a.download = m ? m[1] : 'report.xlsx';
        document.body.appendChild(a);
        a.click();
        a.remove();
        setTimeout(function () { URL.revokeObjectURL(a.href); }, 1000);
        btn.textContent = 'Excel download';
        btn.disabled = false;
      });
    }).catch(function () { btn.textContent = 'Excel nahi bani — dobara'; btn.disabled = false; });
  }

  function card(block) {
    var c = el('div', 'ai-card');
    c.appendChild(el('h4', null, block.title));
    if (block.chips && block.chips.length) {
      var chips = el('div', 'ai-chips');
      block.chips.forEach(function (x) { chips.appendChild(el('span', 'ai-chip', x)); });
      c.appendChild(chips);
    }
    if (block.kpis && block.kpis.length) {
      var k = el('div', 'ai-kpis');
      block.kpis.forEach(function (x) { var d = el('div', 'ai-kpi'); d.appendChild(el('b', null, x.value)); d.appendChild(el('span', null, x.label)); k.appendChild(d); });
      c.appendChild(k);
    }
    // the headline figures are already in the tiles: keep only the extra lines of the summary
    var lines = String(block.summary || '').split('\n');
    if (block.kpis && block.kpis.length && lines.length && lines[0].indexOf(' — ') > 0 && !(block.spec.compare || []).length) lines.shift();
    if (lines.join('').trim()) c.appendChild(rich(el('p', 'ai-summary'), lines.join('\n')));
    if (block.chart) chartSection(c, block.chart);
    if (block.table) {
      c.appendChild(table(block.table));
      var actions = el('div', 'ai-actions');
      var excel = button('Excel download', function () { download(block.spec, excel); });
      var copy = button('Copy', function () { copyTable(block.table, copy); });
      actions.appendChild(excel);
      actions.appendChild(copy);
      c.appendChild(actions);
    }
    if (block.rule) c.appendChild(el('div', 'ai-rule', 'Hisaab: ' + block.rule));
    return c;
  }

  function suggestions(list) {
    var box = el('div', 'ai-suggest');
    (list || []).forEach(function (s) { box.appendChild(button(s, function () { ask(s); })); });
    return box;
  }

  function renderTurn(turn, last) {
    var nodes = [];
    nodes.push(el('div', 'ai-msg ai-user', turn.q));
    if (turn.error) nodes.push(el('div', 'ai-msg ai-bot ai-error', turn.error));
    var r = turn.reply;
    if (r) {
      if (r.text) nodes.push(rich(el('div', 'ai-msg ai-bot'), r.text));
      (r.warnings || []).forEach(function (w) { nodes.push(el('div', 'ai-warn', '⚠ ' + w)); });
      (r.blocks || []).forEach(function (b) { nodes.push(card(b)); });
      if (r.engine === 'ai-model') nodes.push(el('div', 'ai-note', 'Sawaal AI model ne samjha — upar ke filters ek baar jaanch lein. Numbers database se hi hain.'));
      if (last && r.suggestions && r.suggestions.length) nodes.push(suggestions(r.suggestions));
    }
    nodes.forEach(function (n) { body.appendChild(n); });
    return nodes;
  }

  function welcome() {
    body.appendChild(rich(el('div', 'ai-msg ai-bot'), 'Namaste! 👋 Mujhse **fees, pending, attendance, marks, students, kharcha, salary** — kuch bhi puchiye. Date, class, batch ya koi condition bhi likh sakte hain.'));
    if (info) body.appendChild(suggestions(info.suggestions));
  }

  function renderAll() {
    charts.forEach(function (c) { c.destroy(); });
    charts = [];
    body.textContent = '';
    if (!state.turns.length) return welcome();
    state.turns.forEach(function (t, i) { renderTurn(t, i === state.turns.length - 1); });
    body.scrollTop = body.scrollHeight;
  }

  function loadInfo() {
    if (info) return;
    fetch('/Assistant/Info', { credentials: 'same-origin', headers: { 'X-Requested-With': 'XMLHttpRequest' } })
      .then(function (r) { return r.ok ? r.json() : null; })
      .then(function (d) {
        if (!d) return;
        info = d;
        document.getElementById('aiEngine').textContent = d.engine === 'built-in' ? 'Data se seedha jawab · offline engine' : d.engine.replace('built-in + ', 'AI model: ');
        if (!state.turns.length) renderAll();
      }).catch(function () { /* the box still works */ });
  }

  function ask(question) {
    question = (question || '').trim();
    if (!question || busy) return;
    busy = true;
    send.disabled = true;
    if (!state.turns.length) body.textContent = '';
    Array.prototype.forEach.call(body.querySelectorAll('.ai-suggest'), function (n) { n.remove(); });
    var mine = el('div', 'ai-msg ai-user', question);
    var typing = el('div', 'ai-typing');
    typing.setAttribute('aria-label', 'Jawab ban raha hai');
    for (var i = 0; i < 3; i++) typing.appendChild(el('i'));
    body.appendChild(mine);
    body.appendChild(typing);
    body.scrollTop = body.scrollHeight;

    var turn = { q: question };
    post('/Assistant/Ask', { question: question, context: state.context })
      .then(function (r) {
        var type = r.headers.get('Content-Type') || '';
        if (r.redirected || type.indexOf('json') < 0) throw new Error('Login khatam ho gaya hai. Page refresh karke dobara login karein.');
        return r.json().then(function (data) {
          if (!r.ok) throw new Error(data.error || data.message || 'Jawab nahi mil saka.');
          turn.reply = data;
          state.context = data.context || null;
        });
      })
      .catch(function (e) { turn.error = e instanceof TypeError ? 'Server se connection nahi ho pa raha.' : e.message; })
      .then(function () {
        mine.remove();
        typing.remove();
        state.turns.push(turn);
        save();
        var nodes = renderTurn(turn, true);
        // show the start of a long answer, not its end
        body.scrollTop = Math.max(0, nodes[0].offsetTop - body.offsetTop - 8);
        busy = false;
        send.disabled = false;
      });
  }

  function open(show) {
    state.open = show;
    panel.hidden = !show;
    panel.classList.toggle('ai-wide', state.wide);
    fab.style.display = show && (state.wide || window.innerWidth <= 600) ? 'none' : '';
    fab.setAttribute('aria-expanded', String(show));
    if (show) { loadInfo(); if (!body.childNodes.length) renderAll(); input.focus(); }
    save();
  }

  fab.addEventListener('click', function () { open(panel.hidden); });
  panel.addEventListener('click', function (e) {
    var b = e.target.closest('[data-ai]');
    if (!b) return;
    var action = b.dataset.ai;
    if (action === 'close') open(false);
    if (action === 'expand') { state.wide = !state.wide; open(true); }
    if (action === 'clear') { state.turns = []; state.context = null; save(); renderAll(); input.focus(); }
    if (action === 'help') ask('help');
  });
  panel.addEventListener('keydown', function (e) { if (e.key === 'Escape') { open(false); fab.focus(); } });
  form.addEventListener('submit', function (e) {
    e.preventDefault();
    if (busy) return;
    var q = input.value;
    input.value = '';
    input.style.height = '';
    ask(q);
  });
  input.addEventListener('keydown', function (e) {
    if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); form.requestSubmit(); }
  });
  input.addEventListener('input', function () { input.style.height = 'auto'; input.style.height = Math.min(input.scrollHeight, 100) + 'px'; });
  // charts take their colours from the theme
  new MutationObserver(function () { if (!panel.hidden && state.turns.length) renderAll(); })
    .observe(document.body, { attributes: true, attributeFilter: ['class'] });

  if (state.open) open(true);
})();
