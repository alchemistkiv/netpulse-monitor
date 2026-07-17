function statsNote(stats) {
  const parts = [];
  if (stats.incidentCount) parts.push(`${stats.incidentCount} incident${stats.incidentCount === 1 ? '' : 's'}`);
  if (stats.unknownSeconds > 60) parts.push(`${duration(stats.unknownSeconds)} unobserved`);
  return parts.length ? parts.join(' · ') : 'No recorded outages';
}

function renderStats() {
  const a = state.stats.h24, b = state.stats.h168, c = state.stats.h720;
  if (!a) return;
  $('uptime24').textContent = pct(a.uptimePercent);
  $('downtime24').textContent = statsNote(a);
  $('uptime7').textContent = pct(b.uptimePercent);
  $('incidents7').textContent = statsNote(b);
  $('uptime30').textContent = pct(c.uptimePercent);
  $('incidents30').textContent = statsNote(c);
  $('avgLatency').textContent = latency(a.averageLatencyMs);
  $('p95Latency').textContent = `P95 ${latency(a.p95LatencyMs)}`;
}
