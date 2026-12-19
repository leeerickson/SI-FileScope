// SI FileScope interface: talks to the local server (UiServer) with the page's token.
(() => {
  const $ = s => document.querySelector(s);
  const $$ = s => [...document.querySelectorAll(s)];
  const esc = s => String(s ?? '').replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  const T = window.TOKEN;
  const api = async (path, body) => {
    const r = await fetch('/api/' + path, { method: body ? 'POST' : 'GET', headers: { 'X-Token': T, 'Content-Type': 'application/json' }, body: body ? JSON.stringify(body) : undefined });
    const j = await r.json().catch(() => ({}));
    if (!r.ok) throw new Error(j.error || r.statusText);
    return j;
  };
  const fmtT = s => { s = Math.max(0, Math.round(s)); const h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, x = s % 60; return h ? `${h}:${String(m).padStart(2, '0')}:${String(x).padStart(2, '0')}` : `${m}:${String(x).padStart(2, '0')}`; };
  const fmtBytes = b => !b ? '–' : b > 1e9 ? (b / 1e9).toFixed(2) + ' GB' : b > 1e6 ? (b / 1e6).toFixed(1) + ' MB' : (b / 1e3).toFixed(0) + ' kB';
  const fmtRate = b => !b ? '–' : b >= 1e6 ? (b / 1e6).toFixed(2) + ' Mb/s' : (b / 1e3).toFixed(0) + ' kb/s';
  let info = {}, fileOk = false, refOk = false, fileMeta = null, refMeta = null, current = null, reports = [];

  // ================================================================= views
  function view(name) {
    $$('.tab').forEach(t => t.classList.toggle('on', t.dataset.view === name));
    $$('.view').forEach(v => v.hidden = v.id !== 'v-' + name);
  }
  $$('.tab').forEach(t => t.onclick = () => { if (t.dataset.view === 'help') openHelp(); else { history.replaceState(null, '', '#'); view(t.dataset.view); } });
  $('#allReports').onclick = () => view('reports');
  document.addEventListener('click', e => {
    const h = e.target.closest('[data-help]');
    if (h) { e.preventDefault(); openHelp(h.dataset.help); return; }
    const a = e.target.closest('a[href^="#help/"]');
    if (a) { e.preventDefault(); openHelp(a.getAttribute('href').slice(6)); }
  });
  document.addEventListener('keydown', e => {
    if (e.key === 'F1') { e.preventDefault(); openHelp(); }
    if (e.key === 'Escape') $('#browser').hidden = true;
  });

  // ================================================================= settings
  const opts = { viewing: 'Tv', loudness: 'EbuR128', depth: 'Full' };
  const saved = JSON.parse(localStorage.getItem('fs.opts') || '{}');
  Object.assign(opts, saved);
  const persist = () => localStorage.setItem('fs.opts', JSON.stringify(opts));
  $$('.seg').forEach(seg => {
    const name = seg.dataset.name;
    seg.querySelectorAll('button').forEach(b => {
      b.classList.toggle('on', b.dataset.v === opts[name]);
      b.onclick = () => { opts[name] = b.dataset.v; seg.querySelectorAll('button').forEach(x => x.classList.toggle('on', x === b)); persist(); updateMode(); };
    });
  });
  $('#neg').checked = !!saved.neg;
  $('#gpu').checked = saved.gpu !== false;
  $('#gpu').onchange = () => { opts.gpu = $('#gpu').checked; persist(); updateMode(); };
  $('#neg').onchange = () => { opts.neg = $('#neg').checked; persist(); updateMode(); };

  const LOUD = {
    EbuR128: ['−23 LUFS', '−1 dBTP', 'EBU R128: European and most international broadcast.'],
    AtscA85: ['−24 LKFS', '−2 dBTP', 'ATSC A/85: North American broadcast (CALM Act).'],
    Streaming16: ['−16 LUFS', '−1 dBTP', 'Web −16: podcasts and most streaming platforms.'],
    Streaming14: ['−14 LUFS', '−1 dBTP', 'Web −14: music and video platforms that normalise louder.'],
  };
  // mirrors FullReference.PickModel so the plan names the model the run will use
  function modelFor() {
    const v = refMeta && refMeta.video;
    if (!v) return { name: '–', note: '' };
    const uhd = v.height > 1440 || v.width > 2560, h = v.fps >= 49 ? 'hfr_' : '', hn = v.fps >= 49 ? ', high frame rate variant' : '';
    if (opts.viewing === 'LegacyV0' || (info.vmaf && !info.v1)) return { name: uhd ? 'vmaf_4k_v0.6.1' : 'vmaf_v0.6.1', note: opts.viewing === 'LegacyV0' ? 'VMAF v0, for comparing with older scores' : 'VMAF v0: this FFmpeg has no v1 models' };
    if (['smpte2084', 'arib-std-b67'].includes(v.colorTransfer)) return { name: uhd ? 'hdr_vmaf_v1.1.8_1d5h_2160' : 'hdr_vmaf_v1.1.8_3d0h', note: 'HDR VMAF v1 (falls back to PSNR/SSIM/banding if this FFmpeg can\u2019t run it)' };
    if (opts.viewing === 'Phone') return { name: `vmaf_v1.0.16_${h}5d0h`, note: 'VMAF v1 phone (5 screen heights)' + hn };
    if (opts.viewing === 'TvFar' && uhd) return { name: `vmaf_v1.0.16_${h}3d0h_2160`, note: 'VMAF v1 4K TV at 3 screen heights, scale 0–110' + hn };
    if (uhd) return { name: `vmaf_v1.0.16_${h}1d5h_2160`, note: 'VMAF v1 4K at 1.5 screen heights' + hn };
    return { name: `vmaf_v1.0.16_${h}3d0h`, note: 'VMAF v1 1080p TV at 3 screen heights' + hn };
  }
  function explainSettings() {
    const X = {
      Tv: 'For most HD and UHD work. 1080p model at 3 screen heights; the 4K model at 1.5 screen heights when the original is 2160p.',
      TvFar: 'A 4K living-room TV watched from the sofa (3 screen heights). Scores run to about 110. HD originals use the TV model.',
      Phone: 'Small screen relatively far away. Scores read higher than on TV for the same file.',
      LegacyV0: 'The original vmaf_v0.6.1 model. Use only to compare with older v0 scores from other tools.',
    };
    $('#xViewing').textContent = X[opts.viewing];
    const L = LOUD[opts.loudness];
    $('#xLoudness').innerHTML = `Integrated <b>${L[0]}</b> ±1 LU, true peak ≤ <b>${L[1]}</b>. ${L[2]}`;
    $('#xDepth').textContent = opts.depth === 'Full'
      ? 'Blocking and blur on every frame. Most thorough; recommended under an hour of material.'
      : 'Blocking and blur on about 5 frames a second. Much quicker on long files. Freeze, black and levels still check every frame.';
    $('#xOptions').textContent = ($('#neg').checked ? 'NEG adds a second VMAF score that ignores sharpening gains. ' : 'Turn on NEG when comparing encoders or pre-processing. ')
      + ($('#gpu').checked ? 'GPU decoding speeds up HEVC, AV1 and 4K; numbers are identical.' : 'GPU decoding is off: decoding uses the CPU only.');
  }

  // ================================================================= engine status
  api('info').then(i => {
    info = i;
    $('#ver').textContent = 'v' + i.version;
    const ok = i.vmaf && i.v1;
    $('#engine').innerHTML = `<span class="dot ${ok ? 'ok' : i.vmaf ? 'warn' : 'error'}"></span><span>${ok ? 'VMAF v1 ready' : i.vmaf ? 'VMAF v0 only (older libvmaf)' : 'No VMAF in this FFmpeg: file checks only'}</span>`;
    $('#engine').title = i.ffmpeg;
    $('#repDir').textContent = 'Saved in ' + (i.reportsDir || 'Documents/SI FileScope/Reports');
    fillAbout();
    updateMode();
  }).catch(e => { $('#engine').innerHTML = `<span class="dot error"></span><span>${esc(e.message)}</span>`; });

  // ================================================================= file fields
  function specGrid(r, i) {
    const v = i.video, cells = [];
    const c = (k, val, cls = '') => cells.push(`<div class="cell ${cls}"><span>${k}</span><b title="${String(val).replace(/<[^>]+>/g, '').replace(/"/g, '')}">${val}</b></div>`);
    c('Container', esc(i.format || '–'));
    c('Duration', fmtT(i.duration) + (v && v.fps ? ` <i>${(v.frames || Math.round(i.duration * v.fps)).toLocaleString()} fr</i>` : ''));
    c('Size', fmtBytes(i.size));
    c('Overall bitrate', fmtRate(i.bitRate));
    if (v) {
      c('Video codec', esc(v.codec.toUpperCase() + (v.profile ? ' ' + v.profile : '')));
      c('Resolution', `${v.width}×${v.height}` + (v.dar ? ` <i>${esc(v.dar)}</i>` : ''));
      c('Frame rate', `${v.fps ? v.fps.toFixed(3).replace(/\.?0+$/, '') : '–'} fps` + (v.variableFrameRate ? ' <i class="lvl-warn">VFR</i>' : ''), v.variableFrameRate ? 'warn' : '');
      const sc = v.fieldOrder && ['tt', 'bb', 'tb', 'bt'].includes(v.fieldOrder) ? (v.fieldOrder[0] === 't' ? 'Interlaced TFF' : 'Interlaced BFF') : 'Progressive';
      c('Scan', sc);
      c('Pixel format', esc(v.pixFmt || '–') + ` <i>${v.bitDepth}-bit</i>`);
      c('Video bitrate', fmtRate(v.bitRate));
      const hdr = v.colorTransfer === 'smpte2084' ? 'HDR10 (PQ)' : v.colorTransfer === 'arib-std-b67' ? 'HLG' : 'SDR';
      c('Dynamic range', hdr, hdr !== 'SDR' ? 'info' : '');
      const tags = [v.colorPrimaries, v.colorTransfer, v.colorSpace].filter(Boolean);
      c('Color', tags.length ? esc(tags.join(' / ')) + (v.colorRange ? ` <i>${esc(v.colorRange === 'pc' ? 'full' : v.colorRange === 'tv' ? 'limited' : v.colorRange)}</i>` : '') : '<span class="lvl-warn">untagged</span>', tags.length ? '' : 'warn');
    }
    const aud = (i.audio || []).map(a => `<div class="trk"><b>A${a.index}</b> ${esc(a.codec.toUpperCase())} · ${a.channels} ch${a.channelLayout ? ' ' + esc(a.channelLayout) : ''} · ${(a.sampleRate / 1000).toFixed(1)} kHz${a.bitRate ? ' · ' + fmtRate(a.bitRate) : ''}${a.language ? ' · ' + esc(a.language) : ''}</div>`).join('');
    return `<div class="spec">${cells.join('')}</div><div class="tracks"><span class="caps">Audio</span>${aud || '<div class="trk none">No audio tracks</div>'}</div>`;
  }

  async function probe(which) {
    const input = which === 'file' ? $('#file') : $('#ref'), out = which === 'file' ? $('#fileInfo') : $('#refInfo');
    const p = input.value.trim().replace(/^"(.*)"$/, '$1');
    input.value = p;
    if (which === 'ref') $('#clearRef').hidden = !p;
    if (!p) { out.innerHTML = ''; if (which === 'file') { fileOk = false; fileMeta = null; } else { refOk = false; refMeta = null; } updateMode(); return; }
    out.innerHTML = '<div class="reading"><span class="spin"></span>Reading the file…</div>';
    try {
      const r = await api('probe', { path: p });
      const i = r.info;
      if (!r.video) throw new Error('No video stream in this file.');
      out.innerHTML = `<div class="okline"><span class="dot ok"></span><b>${esc(i.name || p.split(/[\\/]/).pop())}</b><span>${esc(r.video)}</span></div>` + specGrid(r, i);
      if (which === 'file') { fileOk = true; fileMeta = i; } else { refOk = true; refMeta = i; }
    } catch (e) {
      out.innerHTML = `<div class="badline"><span class="dot error"></span>${esc(e.message.replace(/^ffprobe failed: /, ''))}</div>`;
      if (which === 'file') { fileOk = false; fileMeta = null; } else { refOk = false; refMeta = null; }
    }
    updateMode();
  }
  ['file', 'ref'].forEach(w => {
    const el = $('#' + w);
    el.addEventListener('change', () => probe(w));
    el.addEventListener('keydown', e => { if (e.key === 'Enter') el.blur(); });
  });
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

  // compatibility between the two files, shown under step 2
  function compat() {
    const box = $('#compat');
    if (!(fileOk && refOk && fileMeta.video && refMeta.video)) { box.hidden = true; return { blocking: false }; }
    const a = fileMeta.video, b = refMeta.video, rows = [];
    let blocking = false;
    const row = (lvl, k, t) => rows.push(`<li class="${lvl}"><span class="dot ${lvl}"></span><b>${k}</b>${t}</li>`);
    if (Math.abs(a.fps - b.fps) / b.fps > 0.002) { blocking = true; row('error', 'Frame rate', `${a.fps.toFixed(3)} vs ${b.fps.toFixed(3)} fps. VMAF needs the same rate: convert one file first.`); }
    else row('ok', 'Frame rate', `Both ${b.fps.toFixed(3).replace(/\.?0+$/, '')} fps.`);
    const dd = Math.abs(fileMeta.duration - refMeta.duration);
    row(dd > 2 ? 'warn' : 'ok', 'Length', dd > 2 ? `Differ by ${dd.toFixed(1)} s. Only the overlap is scored.` : `Match within ${dd.toFixed(2)} s. Offset up to ±12 frames is found automatically.`);
    if (a.width !== b.width || a.height !== b.height) row('info', 'Resolution', `${a.width}×${a.height} is scaled to ${b.width}×${b.height} with bicubic before scoring.`);
    else row('ok', 'Resolution', `Both ${b.width}×${b.height}.`);
    const ia = ['tt', 'bb', 'tb', 'bt'].includes(a.fieldOrder), ib = ['tt', 'bb', 'tb', 'bt'].includes(b.fieldOrder);
    if (ia || ib) row('info', 'Scan', 'Interlaced input: deinterlaced before scoring.');
    const ha = ['smpte2084', 'arib-std-b67'].includes(a.colorTransfer), hb = ['smpte2084', 'arib-std-b67'].includes(b.colorTransfer);
    if (ha !== hb) row('warn', 'Dynamic range', 'One file is HDR and the other SDR: scores will mostly measure the tone mapping.');
    else if (hb) row('info', 'Dynamic range', 'HDR: HDR VMAF model where this FFmpeg supports it; otherwise PSNR, SSIM and banding only.');
    box.innerHTML = `<div class="caps">Compatibility</div><ul>${rows.join('')}</ul>`;
    box.hidden = false;
    return { blocking };
  }

  function updateMode() {
    const hasRef = !!$('#ref').value.trim();
    const c = compat();
    explainSettings();
    let line, next = '';
    if (!fileOk) { line = 'Add a video in step 1 to start.'; next = 'Next: choose the video to check.'; }
    else if (hasRef && !refOk) { line = '<span class="lvl-error">The original can\u2019t be read: fix it or remove it.</span>'; }
    else if (hasRef && info.ffmpeg && !info.vmaf) { line = '<span class="lvl-error">This FFmpeg has no libvmaf, so a full check can\u2019t run. Remove the original for a file check, or use the FFmpeg that ships with SI FileScope.</span>'; }
    else if (c.blocking) { line = '<span class="lvl-error">These two files can\u2019t be compared: see Compatibility in step 2.</span>'; }
    else if (hasRef) { line = '<b>Full check</b>: every frame scored against the original, plus every file check.'; next = 'Ready. Press Analyze.'; }
    else { line = '<b>File check</b>: picture, levels, timing, loudness and bitrate. Add the original in step 2 for VMAF.'; next = 'Ready. Press Analyze, or add the original first for VMAF.'; }
    $('#modeLine').innerHTML = line;
    $('#nextHint').textContent = next;
    $('#viewingGroup').classList.toggle('disabled', !hasRef);
    const noVmaf = hasRef && info.ffmpeg && !info.vmaf;
    const ready = fileOk && (!hasRef || refOk) && !c.blocking && !noVmaf;
    $('#go').disabled = !ready;

    // step rail
    const state = { 1: fileOk ? 'done' : 'cur', 2: !fileOk ? '' : hasRef ? (refOk ? 'done' : 'cur') : 'skip', 3: fileOk ? 'done' : '', 4: ready ? 'cur' : '' };
    $$('#rail li').forEach(li => { li.className = state[li.dataset.s] || ''; });
    ['step1', 'step2', 'step3', 'step4'].forEach((id, k) => $('#' + id).classList.toggle('active', state[k + 1] === 'cur'));

    // plan
    const L = LOUD[opts.loudness], m = modelFor(), items = [];
    const it = (on, t, d) => items.push(`<li class="${on ? 'on' : 'off'}"><span class="ck">${on ? '✓' : '–'}</span><div><b>${t}</b><span>${d}</span></div></li>`);
    const full = hasRef && refOk && !noVmaf;
    it(full, 'VMAF', full ? `<span class="mono">${esc(m.name)}</span> · ${esc(m.note)}` : 'Needs the original');
    it(full && $('#neg').checked, 'VMAF NEG', full ? ($('#neg').checked ? '<span class="mono">vmaf_v0.6.1neg</span> · ignores enhancement gains' : 'Off: turn on in Options') : 'Needs the original');
    it(full, 'PSNR · SSIM · MS-SSIM', full ? 'Y, Cb, Cr and 6:1:1 YUV PSNR; libvmaf SSIM and MS-SSIM, every frame' : 'Needs the original');
    it(full, 'Banding (CAMBI)', full ? 'At the encode\u2019s real size and bit depth' : 'Needs the original');
    it(fileOk, 'Picture checks', `Blocking and blur (${opts.depth === 'Full' ? 'every frame' : 'about 5 fps'}); freezes, black, legal levels, scan type on every frame`);
    it(fileOk, 'Loudness', `BS.1770 integrated, LRA, true peak per track against ${L[0]} / ${L[1]}; silences`);
    it(fileOk, 'Bitrate and GOP', 'Per-second bitrate, peak, keyframe positions, GOP length');
    it(fileOk, 'Worst moments', full ? 'Side-by-side frame grabs: original | this file' : 'Frame grabs of the worst blocking, blur and faults');
    $('#plan').innerHTML = fileOk ? `<ul>${items.join('')}</ul><div class="out">Output: report.html, report.pdf, report.json, frames.csv · ${$('#gpu').checked ? 'GPU decoding on' : 'CPU decoding'}</div>` : '';
  }

  // ================================================================= run
  $('#go').onclick = async () => {
    $('#err').hidden = true;
    try {
      await api('analyze', { file: $('#file').value.trim(), reference: $('#ref').value.trim(), viewing: opts.viewing, loudness: opts.loudness, depth: opts.depth, neg: $('#neg').checked, gpu: $('#gpu').checked });
      startRun(!!$('#ref').value.trim()); poll();
    } catch (e) { $('#err').textContent = e.message; $('#err').hidden = false; }
  };
  $('#stop').onclick = () => api('cancel', {});

  const STAGES = [
    ['Reading the file', 'ffprobe reads streams and timing'],
    ['Scoring against the reference', 'Offset search, scaling, libvmaf: VMAF, PSNR, SSIM, MS-SSIM, CAMBI', true],
    ['Checking the picture', 'Blocking, blur, levels, freezes, black, scan type'],
    ['Loudness and bitrate', 'BS.1770 loudness per track, packet sizes, keyframes'],
    ['Grabbing the worst frames', 'Exact frames for every worst moment'],
    ['Writing the report', 'HTML, PDF, JSON and CSV'],
  ];
  let runStages = [];
  function startRun(full) {
    runStages = STAGES.filter(s => full || !s[2]);
    $('#stages').innerHTML = runStages.map(s => `<li><span class="sd"></span><div><b>${s[0]}</b><span>${s[1]}</span></div></li>`).join('');
    $('#log').textContent = '';
    $('#barFill').style.width = '0';
    show('running');
  }
  async function poll() {
    let j;
    try { j = await api('job'); } catch { setTimeout(poll, 1000); return; }
    if (j.running) {
      if (!runStages.length) startRun(true);
      const p = j.progress || {};
      $('#runFile').textContent = j.file || '';
      const f = Math.max(0, Math.min(1, p.fraction || 0));
      $('#barFill').style.width = (f * 100).toFixed(1) + '%';
      $('#pct').textContent = (f * 100).toFixed(0) + '%';
      $('#speed').textContent = p.speed ? p.speed.toFixed(1) + '× real time' : '';
      $('#eta').textContent = f > 0.03 && j.elapsed > 5 ? `about ${fmtT(j.elapsed * (1 - f) / f)} left · ${fmtT(j.elapsed)} elapsed` : `${fmtT(j.elapsed)} elapsed`;
      const k = runStages.findIndex(s => (p.stage || '').startsWith(s[0]));
      if (k >= 0) $$('#stages li').forEach((li, n) => {
        li.className = n < k ? 'done' : n === k ? 'cur' : '';
        if (n === k) li.style.setProperty('--sf', ((p.stageFraction || 0) * 100).toFixed(0) + '%');
      });
      if (j.log && j.log.length) { const lg = $('#log'); lg.textContent = j.log.join('\n'); lg.scrollTop = lg.scrollHeight; }
      setTimeout(poll, 700);
      return;
    }
    runStages = [];
    if (j.error) { show('setup'); $('#err').textContent = j.error; $('#err').hidden = false; return; }
    if (j.id) { await loadHistory(); openReport(j.id); }
    else show('setup');
  }

  function show(which) {
    view('analyze');
    $('#setup').hidden = which !== 'setup';
    $('#running').hidden = which !== 'running';
    $('#reportView').hidden = which !== 'report';
    $('#side').hidden = which === 'report';
    $('.layout').classList.toggle('wide', which === 'report');
  }

  // ================================================================= reports
  function openReport(id) {
    current = id;
    const r = reports.find(x => x.id === id);
    const u = f => `/r/${encodeURIComponent(id)}/${f}?t=${T}`;
    $('#frame').src = u('report.html') + '&embed=1';
    $('#dlHtml').href = u('report.html') + '&download=1';
    $('#dlJson').href = u('report.json') + '&download=1';
    $('#dlCsv').href = u('frames.csv') + '&download=1';
    $('#rTitle').innerHTML = r ? `<span class="dot ${esc(r.level)}"></span><b>${esc(r.name)}</b><span>${esc(r.verdict)}${r.reference ? ' · vs ' + esc(r.reference) : ''}</span>` : '';
    $$('.hitem').forEach(h => h.classList.toggle('on', h.dataset.id === id));
    show('report');
  }
  $('#back').onclick = () => { current = null; $$('.hitem').forEach(h => h.classList.remove('on')); show('setup'); };
  $('#reveal').onclick = () => current && api('reveal', { id: current });
  async function openPdf(id, b) {
    const t = b.textContent; b.textContent = 'Opening…'; b.disabled = true;
    try { const r = await api('pdf', { id }); if (!r.ok) { b.textContent = 'PDF failed'; setTimeout(() => b.textContent = t, 2500); return; } }
    catch { b.textContent = 'PDF failed'; setTimeout(() => b.textContent = t, 2500); return; }
    finally { b.disabled = false; }
    b.textContent = t;
  }
  $('#pdf').onclick = () => current && openPdf(current, $('#pdf'));

  const when = d => new Date(d).toLocaleDateString(undefined, { month: 'short', day: 'numeric' }) + ' ' + new Date(d).toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });
  async function loadHistory() {
    reports = await api('reports').catch(() => []);
    $('#repCount').textContent = reports.length || '';
    const box = $('#histList');
    if (!reports.length) box.innerHTML = '<div class="empty">Reports you make appear here.</div>';
    else {
      box.innerHTML = reports.slice(0, 8).map(r => `<div class="hitem${r.id === current ? ' on' : ''}" data-id="${esc(r.id)}" title="${esc(r.headline)}">
        <span class="dot ${esc(r.level)}"></span><span class="n">${esc(r.name)}</span>
        <span class="d">${esc(r.verdict)}${r.reference ? ' · vs ' + esc(r.reference) : ''} · ${when(r.created)}</span></div>`).join('');
      box.querySelectorAll('.hitem').forEach(h => h.onclick = () => openReport(h.dataset.id));
    }
    renderTable();
  }
  function renderTable() {
    const q = $('#repSearch').value.trim().toLowerCase();
    const list = reports.filter(r => !q || [r.name, r.verdict, r.reference, r.headline].join(' ').toLowerCase().includes(q));
    $('#repEmpty').hidden = reports.length > 0;
    $('#repRows').innerHTML = list.map(r => `<tr data-id="${esc(r.id)}">
      <td><span class="dot ${esc(r.level)}"></span></td>
      <td><b>${esc(r.name)}</b><div class="hl">${esc(r.headline || '')}</div></td>
      <td class="lvl-${esc(r.level)}">${esc(r.verdict)}</td>
      <td>${r.reference ? esc(r.reference) : '<span class="muted">file check</span>'}</td>
      <td class="nowrap">${when(r.created)}</td>
      <td class="acts"><button class="btn small" data-a="open">Open</button><button class="btn small" data-a="pdf">PDF</button><button class="btn small" data-a="folder">Folder</button><button class="btn small danger" data-a="del">Delete</button></td></tr>`).join('')
      || (reports.length ? '<tr><td colspan="6" class="muted">No reports match.</td></tr>' : '');
    $$('#repRows button').forEach(b => b.onclick = async () => {
      const id = b.closest('tr').dataset.id;
      if (b.dataset.a === 'open') openReport(id);
      if (b.dataset.a === 'pdf') openPdf(id, b);
      if (b.dataset.a === 'folder') api('reveal', { id });
      if (b.dataset.a === 'del') {
        if (!b.classList.contains('confirm')) { b.classList.add('confirm'); b.textContent = 'Confirm delete'; setTimeout(() => { b.classList.remove('confirm'); b.textContent = 'Delete'; }, 4000); return; }
        await api('delete', { id }).catch(() => {});
        if (current === id) current = null;
        loadHistory();
      }
    });
  }
  $('#repSearch').addEventListener('input', renderTable);

  // ================================================================= help
  const H = window.FS_HELP;
  let helpBuilt = false;
  function buildHelp() {
    if (helpBuilt) return; helpBuilt = true;
    const groups = [];
    H.sections.forEach(s => { let g = groups.find(x => x.name === s.group); if (!g) groups.push(g = { name: s.group, items: [] }); g.items.push(s); });
    $('#tocList').innerHTML = groups.map(g => `<div class="tg"><div class="caps">${esc(g.name)}</div>${g.items.map(s => `<a href="#help/${s.id}" data-id="${s.id}">${esc(s.title)}</a>`).join('')}</div>`).join('');
    $('#helpBody').innerHTML = `<header class="hhead"><div class="caps">SI FileScope</div><h1>Help and reference</h1><p>Everything the app measures, how to use it step by step, how to read the results, and the standards behind them. Press <kbd>F1</kbd> anytime.</p></header>` +
      H.sections.map(s => `<section class="hsec" id="h-${s.id}" data-id="${s.id}"><div class="caps grp">${esc(s.group)}</div><h2>${esc(s.title)}</h2>${s.html}</section>`).join('');
    fillAbout();
    const body = $('#helpBody');
    body.addEventListener('scroll', () => {
      const top = body.getBoundingClientRect().top + 40;
      let cur = null;
      $$('.hsec').forEach(s => { if (!s.hidden && s.getBoundingClientRect().top <= top) cur = s.dataset.id; });
      if (body.scrollTop + body.clientHeight >= body.scrollHeight - 4) { const vis = $$('.hsec').filter(x => !x.hidden); if (vis.length) cur = vis[vis.length - 1].dataset.id; }
      cur = cur || H.sections[0].id;
      $$('#tocList a').forEach(a => a.classList.toggle('on', a.dataset.id === cur));
    });
    $('#helpSearch').addEventListener('input', () => {
      const q = $('#helpSearch').value.trim().toLowerCase();
      $$('.hsec').forEach(s => s.hidden = q && !s.textContent.toLowerCase().includes(q));
      $$('#tocList a').forEach(a => a.hidden = q && $('#h-' + a.dataset.id).hidden);
      $$('#tocList .tg').forEach(g => g.hidden = !g.querySelector('a:not([hidden])'));
    });
  }
  function openHelp(id) {
    buildHelp();
    view('help');
    let target = null;
    if (id && id.startsWith('ref-')) { target = document.getElementById(id); id = 'references'; }
    const sec = $('#h-' + (id || 'overview')) || $('#h-overview');
    if ($('#helpSearch').value) { $('#helpSearch').value = ''; $('#helpSearch').dispatchEvent(new Event('input')); }
    const body = $('#helpBody');
    const el = target || sec;
    body.scrollTop = id ? el.offsetTop - 16 : 0;
    if (target) { target.classList.add('flash'); setTimeout(() => target.classList.remove('flash'), 1600); }
    body.dispatchEvent(new Event('scroll'));
    history.replaceState(null, '', '#help/' + (id || 'overview'));
  }
  function fillAbout() {
    const v = $('#aboutVer'); if (!v) return;
    v.textContent = info.version || '–';
    $('#aboutFf').textContent = (info.ffmpeg || '–').replace(/\s+Copyright.*$/i, '');
    if (info.reportsDir) $('#aboutDir').textContent = info.reportsDir;
  }

  // ================================================================= built-in file browser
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
    box.innerHTML = (r.error ? `<div class="msg">${esc(r.error)}</div>` : '') +
      r.dirs.map(d => `<div class="dir" data-p="${esc(d.path)}">${esc(d.name)}</div>`).join('') +
      r.files.map(f => `<div class="vid" data-f="${esc(f.path)}">${esc(f.name)}<span class="sz">${fmtBytes(f.size)}</span></div>`).join('') +
      (!r.dirs.length && !r.files.length && !r.error ? '<div class="msg">No folders or video files here.</div>' : '');
    box.querySelectorAll('.dir').forEach(d => d.onclick = () => list(d.dataset.p));
    box.querySelectorAll('.vid').forEach(d => d.onclick = () => { $('#browser').hidden = true; brDone && brDone(d.dataset.f); });
  }
  $('#brPath').addEventListener('change', () => list($('#brPath').value.trim()));
  $('#brCancel').onclick = () => { $('#browser').hidden = true; };

  // ================================================================= start
  loadHistory();
  updateMode();
  if (location.hash.startsWith('#help')) openHelp(location.hash.slice(6) || undefined);
  api('job').then(j => { if (j.running) { startRun(true); poll(); } });
})();
