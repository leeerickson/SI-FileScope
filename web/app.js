// SI FileScope interface: talks to the local server (UiServer) with the page's token.
(() => {
  const $ = s => document.querySelector(s);
  const esc = s => String(s ?? '').replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  const T = window.TOKEN;
  const api = async (path, body) => {
    const r = await fetch('/api/' + path, { method: body ? 'POST' : 'GET', headers: { 'X-Token': T, 'Content-Type': 'application/json' }, body: body ? JSON.stringify(body) : undefined });
    const j = await r.json().catch(() => ({}));
    if (!r.ok) throw new Error(j.error || r.statusText);
    return j;
  };
  const fmtT = s => { s = Math.max(0, Math.round(s)); const h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, x = s % 60; return h ? `${h}:${String(m).padStart(2, '0')}:${String(x).padStart(2, '0')}` : `${m}:${String(x).padStart(2, '0')}`; };
  let info = {}, fileOk = false, refOk = false, fileMeta = null, refMeta = null, current = null;

  // ---------- segmented controls
  const opts = { viewing: 'Tv', loudness: 'EbuR128', depth: 'Full' };
  const saved = JSON.parse(localStorage.getItem('fs.opts') || '{}');
  Object.assign(opts, saved);
  document.querySelectorAll('.seg').forEach(seg => {
    const name = seg.dataset.name;
    seg.querySelectorAll('button').forEach(b => {
      b.classList.toggle('on', b.dataset.v === opts[name]);
      b.onclick = () => { opts[name] = b.dataset.v; seg.querySelectorAll('button').forEach(x => x.classList.toggle('on', x === b)); localStorage.setItem('fs.opts', JSON.stringify(opts)); updateMode(); };
    });
  });
  $('#neg').checked = !!saved.neg;
  $('#gpu').checked = saved.gpu !== false;
  $('#gpu').onchange = () => { opts.gpu = $('#gpu').checked; localStorage.setItem('fs.opts', JSON.stringify(opts)); };
  $('#neg').onchange = () => { opts.neg = $('#neg').checked; localStorage.setItem('fs.opts', JSON.stringify(opts)); };

  // ---------- engine status
  api('info').then(i => {
    info = i;
    $('#ver').textContent = 'v' + i.version;
    const ok = i.vmaf && i.v1;
    $('#engine').innerHTML = `<span class="dot ${ok ? 'ok' : i.vmaf ? 'warn' : 'error'}"></span><span>${ok ? 'VMAF v1 ready' : i.vmaf ? 'VMAF v0 only (older libvmaf)' : 'No VMAF in this FFmpeg: file checks only'}</span>`;
    $('#engine').title = i.ffmpeg;
  }).catch(e => { $('#engine').innerHTML = `<span class="dot error"></span><span>${esc(e.message)}</span>`; });

  // ---------- file fields
  async function probe(which) {
    const input = which === 'file' ? $('#file') : $('#ref'), out = which === 'file' ? $('#fileInfo') : $('#refInfo');
    const p = input.value.trim().replace(/^"(.*)"$/, '$1');
    input.value = p;
    if (which === 'ref') $('#clearRef').hidden = !p;
    if (!p) { out.textContent = ''; if (which === 'file') { fileOk = false; fileMeta = null; } else { refOk = false; refMeta = null; } updateMode(); return; }
    out.textContent = 'Reading…';
    try {
      const r = await api('probe', { path: p });
      const i = r.info;
      if (!r.video) throw new Error('No video stream in this file.');
      out.innerHTML = `<b>${esc(r.video)}</b> · ${fmtT(i.duration)}${r.audio.length ? ' · ' + r.audio.map(esc).join(', ') : ' · no audio'}`;
      if (which === 'file') { fileOk = true; fileMeta = i; } else { refOk = true; refMeta = i; }
    } catch (e) {
      out.innerHTML = `<span class="bad">${esc(e.message.replace(/^ffprobe failed: /, ''))}</span>`;
      if (which === 'file') fileOk = false; else refOk = false;
    }
    updateMode();
  }
  $('#file').addEventListener('change', () => probe('file'));
  $('#ref').addEventListener('change', () => probe('ref'));
  $('#clearRef').onclick = () => { $('#ref').value = ''; probe('ref'); };
  $('#pickFile').onclick = () => pick('file');
  $('#pickRef').onclick = () => pick('ref');

  async function pick(which) {
    const input = which === 'file' ? $('#file') : $('#ref');
    if (info.nativePicker) {
      const r = await api('pick', { kind: which === 'file' ? 'file' : 'reference' });
      if (r.path) { input.value = r.path; probe(which); }
      return;
    }
    browse(which === 'file' ? 'Pick the video to check' : 'Pick the original / master', input.value, p => { input.value = p; probe(which); });
  }

  function updateMode() {
    const hasRef = !!$('#ref').value.trim();
    let line;
    if (!fileOk) line = 'Add a video to start.';
    else if (hasRef && !refOk) line = 'The original can\u2019t be read: fix it or remove it.';
    else if (hasRef) {
      line = 'Full check: VMAF, PSNR, SSIM, MS-SSIM and banding against the original, plus every file check.';
      if (fileMeta && refMeta && fileMeta.video && refMeta.video) {
        const a = fileMeta.video.fps, b = refMeta.video.fps;
        if (Math.abs(a - b) / b > 0.002) line = `<span class="lvl-error">Frame rates differ (${a.toFixed(3)} vs ${b.toFixed(3)} fps): VMAF needs the same rate.</span>`;
        else if (Math.abs(fileMeta.duration - refMeta.duration) > 2) line += ` <span class="lvl-warn">Lengths differ by ${Math.abs(fileMeta.duration - refMeta.duration).toFixed(1)} s: only the overlap is scored.</span>`;
      }
    } else line = 'File check: blocking, blur, levels, freezes, black, loudness and bitrate. Add the original for VMAF.';
    $('#modeLine').innerHTML = line;
    $('#viewingGroup').classList.toggle('disabled', !hasRef);
    $('#go').disabled = !fileOk || (hasRef && !refOk);
  }

  // ---------- run
  $('#go').onclick = async () => {
    $('#err').hidden = true;
    try {
      await api('analyze', { file: $('#file').value.trim(), reference: $('#ref').value.trim(), viewing: opts.viewing, loudness: opts.loudness, depth: opts.depth, neg: $('#neg').checked, gpu: $('#gpu').checked });
      show('running'); poll();
    } catch (e) { $('#err').textContent = e.message; $('#err').hidden = false; }
  };
  $('#stop').onclick = () => api('cancel', {});
  let lastFrac = 0, lastT = 0;
  async function poll() {
    let j;
    try { j = await api('job'); } catch { setTimeout(poll, 1000); return; }
    if (j.running) {
      const p = j.progress || {};
      $('#runFile').textContent = j.file || '';
      $('#stage').textContent = p.stage || 'Working';
      const f = Math.max(0, Math.min(1, p.fraction || 0));
      $('#barFill').style.width = (f * 100).toFixed(1) + '%';
      $('#pct').textContent = (f * 100).toFixed(0) + '%';
      $('#speed').textContent = p.speed ? p.speed.toFixed(1) + '× real time' : '';
      $('#eta').textContent = f > 0.03 && j.elapsed > 5 ? `about ${fmtT(j.elapsed * (1 - f) / f)} left` : `${fmtT(j.elapsed)} so far`;
      setTimeout(poll, 700);
      return;
    }
    if (j.error) { show('setup'); $('#err').textContent = j.error; $('#err').hidden = false; return; }
    if (j.id) { await loadHistory(); openReport(j.id); }
    else show('setup');
  }

  function show(which) {
    $('#setup').hidden = which !== 'setup';
    $('#running').hidden = which !== 'running';
    $('#reportView').hidden = which !== 'report';
  }

  // ---------- reports
  function openReport(id) {
    current = id;
    const u = f => `/r/${encodeURIComponent(id)}/${f}?t=${T}`;
    $('#frame').src = u('report.html') + '&embed=1';
    $('#dlHtml').href = u('report.html') + '&download=1';
    $('#dlJson').href = u('report.json') + '&download=1';
    $('#dlCsv').href = u('frames.csv') + '&download=1';
    document.querySelectorAll('.hitem').forEach(h => h.classList.toggle('on', h.dataset.id === id));
    show('report');
  }
  $('#back').onclick = () => { current = null; document.querySelectorAll('.hitem').forEach(h => h.classList.remove('on')); show('setup'); };
  $('#reveal').onclick = () => current && api('reveal', { id: current });
  $('#pdf').onclick = async () => {
    if (!current) return;
    const b = $('#pdf'), t = b.textContent; b.textContent = 'Opening…'; b.disabled = true;
    try { const r = await api('pdf', { id: current }); if (!r.ok) alert('The PDF could not be made for this report.'); }
    finally { b.textContent = t; b.disabled = false; }
  };

  async function loadHistory() {
    const list = await api('reports').catch(() => []);
    const box = $('#histList');
    if (!list.length) { box.innerHTML = '<div class="empty">Reports you make appear here.</div>'; return; }
    box.innerHTML = list.map(r => `<div class="hitem${r.id === current ? ' on' : ''}" data-id="${esc(r.id)}" title="${esc(r.headline)}">
      <span class="dot ${esc(r.level)}"></span><span class="n">${esc(r.name)}</span>
      <span class="d">${esc(r.verdict)}${r.reference ? ' · vs ' + esc(r.reference) : ''} · ${new Date(r.created).toLocaleDateString(undefined, { month: 'short', day: 'numeric' })} ${new Date(r.created).toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' })}</span></div>`).join('');
    box.querySelectorAll('.hitem').forEach(h => h.onclick = () => openReport(h.dataset.id));
  }

  // ---------- built-in file browser (when the host has no native dialog)
  let brDone = null;
  async function browse(title, start, done) {
    brDone = done;
    $('#brTitle').textContent = title;
    $('#browser').hidden = false;
    let dir = '';
    if (start) { const k = Math.max(start.lastIndexOf('/'), start.lastIndexOf('\\')); dir = k > 0 ? start.slice(0, k) : ''; }
    await list(dir || localStorage.getItem('fs.lastDir') || '');
  }
  async function list(path) {
    const box = $('#brList');
    box.innerHTML = '<div class="msg">Loading…</div>';
    let r;
    try { r = await api('ls?path=' + encodeURIComponent(path)); } catch (e) { box.innerHTML = `<div class="msg">${esc(e.message)}</div>`; return; }
    $('#brPath').value = r.path;
    $('#brUp').disabled = r.parent == null;
    $('#brUp').onclick = () => list(r.parent || '');
    if (r.path) localStorage.setItem('fs.lastDir', r.path);
    const mb = b => b > 1e9 ? (b / 1e9).toFixed(1) + ' GB' : (b / 1e6).toFixed(1) + ' MB';
    box.innerHTML = (r.error ? `<div class="msg">${esc(r.error)}</div>` : '') +
      r.dirs.map(d => `<div class="dir" data-p="${esc(d.path)}">${esc(d.name)}</div>`).join('') +
      r.files.map(f => `<div class="vid" data-f="${esc(f.path)}">${esc(f.name)}<span class="sz">${mb(f.size)}</span></div>`).join('') +
      (!r.dirs.length && !r.files.length && !r.error ? '<div class="msg">No folders or video files here.</div>' : '');
    box.querySelectorAll('.dir').forEach(d => d.onclick = () => list(d.dataset.p));
    box.querySelectorAll('.vid').forEach(d => d.onclick = () => { $('#browser').hidden = true; brDone && brDone(d.dataset.f); });
  }
  $('#brPath').addEventListener('change', () => list($('#brPath').value.trim()));
  $('#brCancel').onclick = () => { $('#browser').hidden = true; };
  document.addEventListener('keydown', e => { if (e.key === 'Escape') $('#browser').hidden = true; });

  // ---------- start
  loadHistory();
  updateMode();
  api('job').then(j => { if (j.running) { show('running'); poll(); } });
})();
