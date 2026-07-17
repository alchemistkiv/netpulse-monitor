const baseRenderStatus = renderStatus;

renderStatus = function () {
  baseRenderStatus();
  const snapshot = state.status;
  const fresh = snapshot?.lastSuccessfulProbe && Date.now() - new Date(snapshot.lastSuccessfulProbe).getTime() <= 20000;
  $('monitorPill').classList.toggle('stale', !fresh);
  $('monitorLabel').textContent = fresh ? 'Monitor active' : 'Monitor delayed';
  if (!fresh && snapshot) {
    $('hero').classList.remove('status-online', 'status-offline');
    $('hero').classList.add('status-unknown');
    $('statusTitle').textContent = 'Monitoring data is stale';
    $('statusExplanation').textContent = snapshot.monitorError || 'The background monitor is retrying. Existing history is safe.';
    $('reasonChip').textContent = 'MONITORING WARNING';
  }
};
