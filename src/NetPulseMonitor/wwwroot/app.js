const $ = id => document.getElementById(id);
const state = { status: null, timeline: [], incidents: [], incidentFilter: 'All', incidentEvidence: {}, expandedIncidentId: null, stats: {}, loading: false };
const reasonNames = {
  Healthy: 'Connected',
  LocalAdapter: 'PC or local adapter',
  Gateway: 'Gateway or local network',
  IspOrUpstream: 'ISP or upstream network',
  Dns: 'DNS resolution',
  WebAccess: 'Web access or captive portal',
  Unknown: 'Unknown',
  ConnectionQuality: 'Packet loss or jitter'
};
const nf = new Intl.NumberFormat('en-US', { maximumFractionDigits: 1 });
const dateFmt = new Intl.DateTimeFormat('en-US', { month: 'short', day: '2-digit', hour: '2-digit', minute: '2-digit' });
const evidenceDateFmt = new Intl.DateTimeFormat('en-US', { month: 'short', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit' });

function age(iso) {
  if (!iso) return '—';
  const seconds = Math.max(0, (Date.now() - new Date(iso)) / 1000);
  if (seconds < 4) return 'just now';
  if (seconds < 60) return `${Math.round(seconds)} sec ago`;
  return `${Math.round(seconds / 60)} min ago`;
}

function duration(seconds) {
  if (seconds == null) return '—';
  seconds = Math.max(0, seconds);
  if (seconds < 60) return `${Math.round(seconds)} sec`;
  if (seconds < 3600) return `${Math.floor(seconds / 60)} min ${Math.round(seconds % 60)} sec`;
  return `${Math.floor(seconds / 3600)} hr ${Math.round((seconds % 3600) / 60)} min`;
}

function latency(value) { return value == null ? '—' : `${nf.format(value)} ms`; }
function pct(value) { return value == null ? '—' : `${nf.format(value)}%`; }
function escapeHtml(value) {
  return String(value ?? '').replace(/[&<>'"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', "'": '&#39;', '"': '&quot;' }[c]));
}
async function get(url) {
  const response = await fetch(url, { cache: 'no-store' });
  if (!response.ok) throw new Error(`${response.status} ${url}`);
  return response.json();
}

async function refresh(all = true) {
  if (state.loading) return;
  state.loading = true;
  try {
    const jobs = [get('/api/status')];
    if (all) jobs.push(
      get('/api/timeline?hours=24'),
      get('/api/incidents?limit=200'),
      get('/api/stats?hours=24'),
      get('/api/stats?hours=168'),
      get('/api/stats?hours=720'));
    const result = await Promise.all(jobs);
    state.status = result[0];
    if (all) [state.timeline, state.incidents, state.stats.h24, state.stats.h168, state.stats.h720] = result.slice(1);
    render(all);
  } catch (error) {
    showToast(`Dashboard data could not be loaded: ${error.message}`);
  } finally {
    state.loading = false;
  }
}

function render(all = true) {
  renderStatus();
  if (!all) return;
  renderStats();
  renderTimeline();
  renderIncidents();
  renderCauses();
}

function renderStatus() {
  const snapshot = state.status;
  const current = snapshot?.current;
  const diagnosis = snapshot?.diagnosis;
  const online = current?.isOnline;
  const hero = $('hero');
  hero.classList.remove('status-online', 'status-offline', 'status-unknown');
  hero.classList.add(current ? (online ? 'status-online' : 'status-offline') : 'status-unknown');
  $('statusTitle').textContent = diagnosis?.title ?? (current ? (online ? 'Internet connected' : 'Connection problem detected') : 'Measuring connection');
  $('statusExplanation').textContent = diagnosis?.explanation ?? (current?.detail || 'Checking the local adapter, gateway, public route, DNS, and web access independently.');
  $('reasonChip').textContent = current ? `${online ? 'STATUS' : 'LIKELY CAUSE'} · ${reasonNames[current.reason] ?? current.reason}` : 'BUILDING DIAGNOSIS';
  $('lastCheck').textContent = current ? `Last check ${age(current.timestamp)}` : 'Waiting for the first check';
  $('liveLatency').textContent = current?.publicLatencyMs == null ? '—' : Math.round(current.publicLatencyMs);
  $('dataPath').textContent = snapshot?.dataPath ?? '%LOCALAPPDATA%\\NetPulseMonitor';
  $('monitorSince').textContent = snapshot?.monitoringSince
    ? `Monitoring since ${dateFmt.format(new Date(snapshot.monitoringSince))}`
    : 'Starting monitor';
  setCheck('checkInterface', !!current?.interfaceName, current != null,
    `${current?.interfaceName ?? 'No connection'}${current?.localAddress ? ` · ${current.localAddress}` : ''}`, 'interfaceDetail');
  setCheck('checkGateway', current?.gatewayLatencyMs != null, current != null,
    current?.gatewayAddress ?? 'No default gateway', 'gatewayDetail', 'gatewayLatency', current?.gatewayLatencyMs);
  setCheck('checkInternet', current?.publicLatencyMs != null, current != null, null, null, 'publicLatency', current?.publicLatencyMs);
  const loss = current?.packetLossPercent, jitter = current?.jitterMs;
  const qualityKnown = loss != null || jitter != null;
  const qualityOk = (loss ?? 0) < 25 && (jitter ?? 0) < 50;
  const qualityDetail = qualityKnown
    ? `Loss ${loss == null ? '—' : pct(loss)} · Jitter ${jitter == null ? '—' : latency(jitter)}`
    : 'ICMP quality unavailable; DNS and web checks remain authoritative';
  setCheck('checkQuality', qualityOk, current != null && qualityKnown, qualityDetail, 'qualityDetail');
  $('qualityValue').textContent = qualityKnown
    ? `${loss == null ? '—' : pct(loss)} · ${jitter == null ? '—' : latency(jitter)}`
    : '—';
  setCheck('checkDns', current?.dnsLatencyMs != null, current != null, null, null, 'dnsLatency', current?.dnsLatencyMs);
  setCheck('checkHttp', current?.httpLatencyMs != null, current != null, null, null, 'httpLatency', current?.httpLatencyMs);
}

function setCheck(id, ok, known, detail, detailId, valueId, value) {
  const element = $(id);
  element.classList.remove('ok', 'fail');
  if (known) element.classList.add(ok ? 'ok' : 'fail');
  if (detailId) $(detailId).textContent = detail;
  if (valueId) $(valueId).textContent = latency(value);
}

function renderStats() {
  const a = state.stats.h24, b = state.stats.h168, c = state.stats.h720;
  if (!a) return;
  $('uptime24').textContent = pct(a.uptimePercent);
  $('downtime24').textContent = a.incidentCount ? `${duration(a.totalDowntimeSeconds)} downtime` : 'No recorded outages';
  $('uptime7').textContent = pct(b.uptimePercent);
  $('incidents7').textContent = `${b.incidentCount} recorded incident${b.incidentCount === 1 ? '' : 's'}`;
  $('uptime30').textContent = pct(c.uptimePercent);
  $('incidents30').textContent = `${c.incidentCount} recorded incident${c.incidentCount === 1 ? '' : 's'}`;
  $('avgLatency').textContent = latency(a.averageLatencyMs);
  $('p95Latency').textContent = `P95 ${latency(a.p95LatencyMs)}`;
}

function renderIncidents() {
  const body = $('incidentRows');
  renderIncidentFilters();
  const incidents = state.incidentFilter === 'All'
    ? state.incidents
    : state.incidents.filter(incident => incident.reason === state.incidentFilter);
  if (!incidents.length) {
    const scope = state.incidentFilter === 'All' ? '' : `${reasonNames[state.incidentFilter] ?? state.incidentFilter} `;
    body.innerHTML = '<tr><td colspan="4" class="empty-row">No recorded outages yet. Monitoring is active.</td></tr>';
    if (scope) body.innerHTML = `<tr><td colspan="4" class="empty-row">No ${escapeHtml(scope)}incidents recorded.</td></tr>`;
    return;
  }
  body.innerHTML = incidents.map(incident => {
    const end = incident.endedAt ? new Date(incident.endedAt) : new Date();
    const seconds = (end - new Date(incident.startedAt)) / 1000;
    const isBrief = incident.endedAt && (seconds < 10 || incident.failedChecks === 1);
    const stateBadge = incident.endedAt
      ? (isBrief ? '<span class="incident-state brief">BRIEF OUTAGE</span>Recovered' : 'Recovered')
      : '<span class="incident-state ongoing">ONGOING</span>';
    const cssClass = incident.reason === 'IspOrUpstream' ? 'isp' : incident.reason === 'LocalAdapter' ? 'local' : incident.reason === 'ConnectionQuality' ? 'quality' : '';
    const quality = [];
    if (incident.worstPacketLossPercent != null) quality.push(`${pct(incident.worstPacketLossPercent)} worst loss`);
    if (incident.worstJitterMs != null) quality.push(`${latency(incident.worstJitterMs)} worst jitter`);
    quality.push(`${incident.evidenceCount ?? 0} saved snapshot${incident.evidenceCount === 1 ? '' : 's'}`);
    const expanded = state.expandedIncidentId === incident.id;
    const evidence = renderIncidentEvidence(incident, state.incidentEvidence[incident.id]);
    return `<tr><td>${dateFmt.format(new Date(incident.startedAt))}<small>${stateBadge}</small></td>` +
      `<td>${duration(seconds)}</td><td><span class="reason-badge ${cssClass}">${escapeHtml(reasonNames[incident.reason] ?? incident.reason)}</span></td>` +
      `<td>${escapeHtml(incident.title)}<small>${escapeHtml(incident.confidence)} confidence · ${incident.failedChecks} checks</small>` +
      `<small class="incident-quality">${escapeHtml(quality.join(' · '))}</small>` +
      `<div class="incident-actions"><button class="incident-details-btn" data-incident-id="${incident.id}" aria-expanded="${expanded}">${expanded ? 'Hide diagnostics' : 'View diagnostics'}</button>` +
      `<a href="/api/incidents/${incident.id}/evidence.csv">Evidence CSV</a></div></td></tr>` +
      `<tr class="incident-detail-row" id="incident-detail-${incident.id}"${expanded ? '' : ' hidden'}><td colspan="4">${evidence}</td></tr>`;
  }).join('');
}

function renderIncidentEvidence(incident, entry) {
  if (!entry) return '<div class="incident-evidence-empty">Open diagnostics to load every saved failure and recovery snapshot.</div>';
  if (entry.loading) return '<div class="incident-evidence-empty">Loading complete incident evidence…</div>';
  if (entry.error) return `<div class="incident-evidence-empty">Evidence could not be loaded: ${escapeHtml(entry.error)}</div>`;
  if (!entry.rows.length) return '<div class="incident-evidence-empty">This incident predates complete evidence capture. Its original summary remains intact.</div>';
  const truncated = (incident.evidenceCount ?? 0) > entry.rows.length
    ? `<p class="evidence-limit">Showing ${entry.rows.length} snapshots here. Evidence CSV contains all ${incident.evidenceCount} records.</p>`
    : '';
  return `<div class="incident-evidence-head"><div><b>Complete failure-to-recovery record</b><small>${entry.rows.length} diagnostic snapshots loaded</small></div>` +
    `<a href="/api/incidents/${incident.id}/evidence.csv">Download complete CSV</a></div>${truncated}` +
    `<div class="evidence-snapshots">${entry.rows.map(row => {
      const phase = row.phase === 'recovery' ? 'RECOVERY' : 'FAILURE';
      const metrics = [
        ['Adapter', `${row.interfaceUp ? '✓' : '×'} ${row.interfaceType ?? row.interfaceName ?? 'unavailable'}${row.localAddress ? ` · ${row.localAddress}` : ''}`],
        ['Gateway', `${row.gatewayReachable ? '✓' : '×'} ${row.gatewayAddress ?? 'unavailable'}${row.gatewayLatencyMs == null ? '' : ` · ${latency(row.gatewayLatencyMs)}`}`],
        ['Public route', `${row.publicIpReachable ? '✓' : '×'} ${row.publicIp ?? 'probe target'}${row.publicLatencyMs == null ? '' : ` · ${latency(row.publicLatencyMs)}`}`],
        ['Quality', `Loss ${row.packetLossPercent == null ? '—' : pct(row.packetLossPercent)} · Jitter ${row.jitterMs == null ? '—' : latency(row.jitterMs)}`],
        ['DNS', `${row.dnsReachable ? '✓' : '×'}${row.dnsLatencyMs == null ? '' : ` · ${latency(row.dnsLatencyMs)}`}`],
        ['Web', `${row.httpReachable ? '✓' : '×'}${row.httpLatencyMs == null ? '' : ` · ${latency(row.httpLatencyMs)}`}`]
      ];
      return `<article class="evidence-snapshot"><header><span class="snapshot-phase ${row.phase}">${phase}</span>` +
        `<time>${evidenceDateFmt.format(new Date(row.timestamp))}</time><b>${escapeHtml(reasonNames[row.reason] ?? row.reason)}</b></header>` +
        `<div class="snapshot-grid">${metrics.map(([label, value]) => `<div><small>${label}</small><span>${escapeHtml(value)}</span></div>`).join('')}</div>` +
        `<p>${escapeHtml(row.title)} · ${escapeHtml(row.confidence)} confidence</p>` +
        `${row.detail ? `<code>${escapeHtml(row.detail)}</code>` : ''}</article>`;
    }).join('')}</div>`;
}

function renderIncidentFilters() {
  const counts = { All: state.incidents.length };
  for (const incident of state.incidents) counts[incident.reason] = (counts[incident.reason] || 0) + 1;
  document.querySelectorAll('.incident-filter').forEach(button => {
    const reason = button.dataset.reason;
    button.classList.toggle('active', reason === state.incidentFilter);
    button.setAttribute('aria-pressed', reason === state.incidentFilter ? 'true' : 'false');
    button.querySelector('span').textContent = counts[reason] || 0;
  });
}

function renderCauses() {
  const root = $('causeBars');
  const counts = {};
  for (const incident of state.incidents) counts[incident.reason] = (counts[incident.reason] || 0) + 1;
  const entries = Object.entries(counts).sort((a, b) => b[1] - a[1]);
  if (!entries.length) {
    root.innerHTML = '<p class="muted">Failure-domain distribution will appear after the first incident.</p>';
    return;
  }
  const max = entries[0][1];
  root.innerHTML = entries.map(([key, count]) =>
    `<div class="cause-row"><div class="cause-meta"><span>${escapeHtml(reasonNames[key] ?? key)}</span><b>${count} incident${count === 1 ? '' : 's'}</b></div>` +
    `<div class="cause-track"><div class="cause-fill" style="width:${count / max * 100}%"></div></div></div>`).join('');
}

function renderTimeline() {
  const canvas = $('timelineChart');
  const empty = $('chartEmpty');
  const rows = state.timeline;
  if (rows.length < 2) { empty.style.display = 'grid'; return; }
  empty.style.display = 'none';
  const box = canvas.getBoundingClientRect();
  const dpr = Math.min(devicePixelRatio || 1, 2);
  canvas.width = Math.max(1, box.width * dpr);
  canvas.height = Math.max(1, box.height * dpr);
  const ctx = canvas.getContext('2d');
  ctx.scale(dpr, dpr);
  const w = box.width, h = box.height, p = { l: 42, r: 13, t: 14, b: 28 };
  const chartWidth = w - p.l - p.r, chartHeight = h - p.t - p.b;
  ctx.clearRect(0, 0, w, h);
  const times = rows.map(row => new Date(row.timestamp).getTime());
  const now = Date.now(), minTime = now - 86400000, maxTime = now;
  const values = rows.map(row => row.publicLatencyMs).filter(value => value != null);
  const maxValue = Math.max(50, Math.min(500, Math.ceil((Math.max(...values, 50) * 1.15) / 25) * 25));
  ctx.strokeStyle = 'rgba(255,255,255,.07)'; ctx.fillStyle = '#65717c'; ctx.font = '9px Segoe UI'; ctx.lineWidth = 1;
  for (let i = 0; i <= 4; i++) {
    const y = p.t + chartHeight * i / 4;
    ctx.beginPath(); ctx.moveTo(p.l, y); ctx.lineTo(w - p.r, y); ctx.stroke();
    ctx.fillText(`${Math.round(maxValue * (1 - i / 4))} ms`, 3, y + 3);
  }
  for (let i = 0; i <= 4; i++) {
    const x = p.l + chartWidth * i / 4;
    const label = i === 4 ? 'Now' : `${24 - i * 6}h ago`;
    ctx.fillText(label, x - 17, h - 7);
  }
  const x = time => p.l + (time - minTime) / (maxTime - minTime) * chartWidth;
  const y = value => p.t + chartHeight - (Math.min(value, maxValue) / maxValue) * chartHeight;
  ctx.fillStyle = 'rgba(255,82,101,.17)';
  rows.forEach((row, index) => {
    if (row.isOnline) return;
    const x1 = x(times[index]);
    const x2 = x(times[index + 1] ?? Math.min(now, times[index] + 5000));
    ctx.fillRect(x1, p.t, Math.max(2, x2 - x1), chartHeight);
  });
  const gradient = ctx.createLinearGradient(0, p.t, 0, p.t + chartHeight);
  gradient.addColorStop(0, 'rgba(40,224,126,.22)'); gradient.addColorStop(1, 'rgba(40,224,126,0)');
  ctx.beginPath(); let started = false;
  rows.forEach((row, index) => {
    if (row.publicLatencyMs == null) return;
    const xx = x(times[index]), yy = y(row.publicLatencyMs);
    if (!started) { ctx.moveTo(xx, yy); started = true; } else ctx.lineTo(xx, yy);
  });
  ctx.lineTo(x(times[times.length - 1]), p.t + chartHeight); ctx.lineTo(x(times[0]), p.t + chartHeight); ctx.closePath();
  ctx.fillStyle = gradient; ctx.fill();
  ctx.beginPath(); started = false;
  rows.forEach((row, index) => {
    if (row.publicLatencyMs == null) { started = false; return; }
    const xx = x(times[index]), yy = y(row.publicLatencyMs);
    if (!started) { ctx.moveTo(xx, yy); started = true; } else ctx.lineTo(xx, yy);
  });
  ctx.strokeStyle = '#28e07e'; ctx.lineWidth = 1.5; ctx.stroke();
}

function showToast(message) {
  const toast = $('toast');
  toast.textContent = message;
  toast.classList.add('show');
  clearTimeout(showToast.timer);
  showToast.timer = setTimeout(() => toast.classList.remove('show'), 3500);
}

$('refreshButton').addEventListener('click', () => refresh(true));
document.querySelectorAll('.incident-filter').forEach(button => {
  button.addEventListener('click', () => {
    state.incidentFilter = button.dataset.reason;
    renderIncidents();
  });
});
$('incidentRows').addEventListener('click', async event => {
  const button = event.target.closest('.incident-details-btn');
  if (!button) return;
  const incidentId = Number(button.dataset.incidentId);
  if (state.expandedIncidentId === incidentId) {
    state.expandedIncidentId = null;
    renderIncidents();
    return;
  }
  state.expandedIncidentId = incidentId;
  if (!state.incidentEvidence[incidentId]) {
    state.incidentEvidence[incidentId] = { loading: true, error: null, rows: [] };
    renderIncidents();
    try {
      const rows = await get(`/api/incidents/${incidentId}/evidence`);
      state.incidentEvidence[incidentId] = { loading: false, error: null, rows };
    } catch (error) {
      state.incidentEvidence[incidentId] = { loading: false, error: error.message, rows: [] };
    }
  }
  renderIncidents();
});
window.addEventListener('resize', renderTimeline);
refresh(true);
setInterval(() => refresh(false), 3000);
setInterval(() => refresh(true), 30000);
