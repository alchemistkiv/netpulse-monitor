# Changelog

All notable changes to NetPulse Monitor are documented here.

## [1.1.0] - 2026-07-18

### Added

- Four-sample staggered ICMP quality bursts with live packet-loss and jitter measurements
- On-demand independent-target confirmation for suspicious quality bursts to suppress target-specific ICMP false positives
- Gaming-sensitive connection-quality incidents at 25% packet loss or 50 ms jitter
- Append-only, full diagnostic snapshots for every incident cycle from first failure through recovery
- Expandable incident diagnostics and per-incident evidence CSV downloads
- A dedicated connection-quality incident filter and worst-quality summaries

### Changed

- Existing databases migrate in place without deleting outage history
- Public-route latency now uses the average of successful quality-burst replies
- Complete incident evidence is retained indefinitely, independently of 90-day healthy-sample pruning
- Sample, incident summary, and evidence writes are committed atomically per monitoring cycle
- Nearby quality fluctuations remain grouped until three clean cycles, while every individual snapshot stays recorded

## [1.0.1] - 2026-07-18

### Added

- Incident filters for local adapter, gateway, ISP/upstream, DNS, and web/captive-portal failures
- Per-cause incident counters in the outage history
- Clear `BRIEF OUTAGE` labels for single-cycle and sub-10-second disconnects

### Changed

- Improved visibility of short DNS and gaming/voice-chat disruptions in the incident table

## [1.0.0] - 2026-07-18

### Added

- Lightweight Windows internet outage monitoring
- Route-aware active-adapter and gateway detection
- Public-route ICMP, direct DNS, and captive-portal-aware HTTP checks
- Evidence-based local adapter, gateway, ISP/upstream, DNS, and web-access diagnosis
- Durable SQLite WAL incident and sample history
- Observed uptime, unobserved-gap tracking, latency timeline, average, and P95 metrics
- Complete CSV incident export
- Responsive loopback-only dashboard
- No-admin per-user installer, Start menu shortcut, automatic startup, restart policy, and watchdog
- Self-contained Windows x64 release and reproducible GitHub Actions workflows
