<div align="center">

# NetPulse Monitor

**A lightweight Windows internet outage monitor, connection uptime tracker, and network diagnostics dashboard.**

[![Latest release](https://img.shields.io/github/v/release/alchemistkiv/netpulse-monitor)](https://github.com/alchemistkiv/netpulse-monitor/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-35bff5)](#requirements)

[Download for Windows](https://github.com/alchemistkiv/netpulse-monitor/releases/latest) · [How it works](#how-diagnosis-works) · [Troubleshooting](#troubleshooting)

</div>

![NetPulse Monitor internet outage and uptime dashboard](https://raw.githubusercontent.com/alchemistkiv/netpulse-monitor/main/docs/assets/dashboard.png)

NetPulse Monitor runs quietly in the background and records when your internet connection drops or becomes unstable. Its local dashboard separates **PC/Wi-Fi problems**, **router or gateway failures**, **ISP/upstream outages**, **DNS failures**, **web-access or captive-portal issues**, and **packet-loss or jitter spikes** so you have useful evidence instead of a generic “offline” message.

It is designed for people who game, stream, work remotely, host services, or need a durable internet reliability report without running bandwidth-heavy speed tests.

## Why NetPulse Monitor?

- **Automatic outage history** — records confirmed incidents with start time, recovery time, duration, likely cause, confidence, and supporting evidence.
- **Filterable incident history** — instantly filter local, gateway, ISP, DNS, and web failures with per-cause counters and clear brief-outage labels.
- **Connection uptime tracking** — shows observed uptime for the last 24 hours, 7 days, and 30 days.
- **Failure-domain diagnosis** — distinguishes the local adapter, default gateway/router, ISP or upstream route, DNS, and web access.
- **Low-overhead monitoring** — no speed tests, large downloads, or continuous traceroutes. Only a few tiny checks every 3 seconds; every second during a problem.
- **Micro-outage capture** — a single failed cycle is retained as a brief incident, so short gaming and voice-chat disconnects do not disappear from history.
- **Packet-loss and jitter detection** — four tiny, staggered ICMP samples measure real-time connection quality without a speed test or packet flood.
- **Complete incident evidence** — every failure and recovery cycle stores adapter, gateway, public route, DNS, web, latency, packet loss, jitter, diagnosis, endpoints, and raw probe detail indefinitely.
- **Direct DNS monitoring** — queries the configured DNS server directly instead of trusting only the Windows DNS cache.
- **Captive-portal detection** — validates expected status codes and content with redirects disabled.
- **Route-aware adapter selection** — follows the adapter Windows actually uses for the public route, even when multiple network interfaces exist.
- **Durable local storage** — SQLite WAL database, automatic recovery, 90-day healthy-sample retention, and incidents that are never automatically deleted.
- **Sleep/offline awareness** — time when the PC was asleep or the monitor was stopped is reported as unobserved, not falsely counted as successful uptime.
- **CSV export** — download the complete incident history for support tickets, reports, or spreadsheet analysis.
- **Private by design** — no accounts, cloud database, analytics, telemetry, or remote API. The dashboard binds only to `127.0.0.1`.
- **Self-healing startup** — per-user Scheduled Task, restart policy, and five-minute watchdog trigger. Administrator access is not required.

## Quick start

### Requirements

- Windows 10 or Windows 11, 64-bit
- No administrator rights required
- No separate .NET installation required — the release is self-contained

### Install

1. Open the [latest GitHub Release](https://github.com/alchemistkiv/netpulse-monitor/releases/latest).
2. Download `NetPulse-Monitor-win-x64.zip`.
3. Extract the **entire zip** to a normal folder. Do not run the installer from inside the zip preview.
4. Double-click `INSTALL.cmd`.
5. The dashboard opens at [http://127.0.0.1:5137](http://127.0.0.1:5137).

The installer copies the app to:

```text
%LOCALAPPDATA%\Programs\NetPulseMonitor
```

It also adds **NetPulse Monitor** to the Start menu and configures automatic background monitoring when you sign in.

> NetPulse Monitor is currently unsigned. Windows SmartScreen may show an “unrecognized app” warning for a freshly downloaded release. Verify that the download came from this repository, choose **More info**, then **Run anyway**. Release checksums are published beside each release asset.

### Open the dashboard later

- Open **NetPulse Monitor** from the Windows Start menu, or
- Double-click `OPEN_DASHBOARD.cmd`, or
- Visit [http://127.0.0.1:5137](http://127.0.0.1:5137).

### Update

Download and extract the newest release, then run `INSTALL.cmd` again. The application files are replaced safely; the monitoring database and outage history remain intact.

### Uninstall

Run `UNINSTALL.cmd` from an extracted release folder.

The normal uninstall removes the application, Start menu shortcut, background process, and Scheduled Task while preserving historical data. To remove the data too, run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall.ps1 -DeleteData
```

## What NetPulse checks

| Check | Purpose | Typical failure domain |
|---|---|---|
| Active adapter and local IPv4 address | Confirms Ethernet or Wi-Fi is connected | PC, adapter, cable, Wi-Fi |
| Default gateway ICMP | Confirms the router/gateway is reachable | Router, modem, LAN, Wi-Fi |
| Four-sample public IP ICMP burst | Measures route reachability, packet loss, latency, and jitter beyond the gateway | Connection quality, ISP, modem WAN, upstream network |
| Direct DNS query | Tests the DNS server configured on the active adapter | DNS server, router DNS forwarding |
| Validated HTTP connectivity check | Confirms usable web access and detects redirects/captive portals | Captive portal, firewall, filtering, upstream web route |

Checks run concurrently with short timeouts. A successful DNS and HTTP result takes priority over a missing ping response because many routers and public endpoints intentionally block ICMP.

The primary quality burst is checked against an independent secondary target whenever it reaches 25% packet loss or 50 ms jitter. A dedicated incident opens only when the combined confirmation remains above the threshold, which avoids treating target-specific ICMP rate limiting as a general connection problem. If a target blocks every public ICMP reply while DNS and web checks still succeed, quality is shown as unavailable instead of creating a false outage.

## How diagnosis works

| Dashboard diagnosis | Evidence |
|---|---|
| **PC or local adapter** | No active Ethernet/Wi-Fi adapter or no default gateway was assigned |
| **Gateway or local network** | The PC has a network connection, but the default gateway and public route fail |
| **ISP or upstream network** | The gateway responds, but the public internet probe does not |
| **DNS resolution** | The public route works by IP, but the configured DNS server cannot resolve names |
| **Web access or captive portal** | IP and DNS work, but validated HTTP checks fail or return unexpected content |
| **Packet loss or jitter** | DNS and web access still work, but the quality burst measures at least 25% loss or 50 ms jitter |

The classification is evidence-based, not a legal determination of ISP responsibility. NetPulse cannot read DOCSIS signal levels, fiber ONT alarms, router event logs, or ISP infrastructure logs without device-specific access.

## Dashboard and data

The dashboard includes:

- Current status and likely failure domain
- Live gateway, public-route, DNS, and HTTP latency
- Live packet loss and jitter
- 24-hour latency/outage timeline
- 24-hour, 7-day, and 30-day observed uptime
- Average and P95 public-route latency
- Complete incident history, quality filter, and cause breakdown
- Expandable failure-to-recovery snapshots for every newly recorded incident
- Summary CSV plus per-incident complete evidence CSV exports and the exact local data path
- A stale-monitor warning when background checks stop updating

Runtime data is stored under:

```text
%LOCALAPPDATA%\NetPulseMonitor\
├── netpulse-monitor.db
└── service-errors.log
```

Healthy high-frequency samples are retained for 90 days. Confirmed incidents and their full evidence snapshots are not automatically deleted. The application directory can be replaced or upgraded without removing the database.

## Resource and privacy model

NetPulse is intended to coexist with gaming and streaming:

- One gateway ping and four staggered, 32-byte public-route quality pings per monitoring cycle
- A second four-ping target only when the primary burst reports suspicious loss or jitter
- One small DNS query to the configured resolver
- One tiny HTTP connectivity request, with a fallback only when needed
- Three-second normal interval; one-second degraded interval
- No bandwidth test, packet flood, continuous traceroute, remote upload, or telemetry
- SQLite WAL mode with bounded queries and cached long-period statistics
- Dashboard and APIs available only on loopback (`127.0.0.1:5137`)

## Troubleshooting

### The dashboard does not open

1. Run `OPEN_DASHBOARD.cmd`.
2. Check [http://127.0.0.1:5137/api/health](http://127.0.0.1:5137/api/health).
3. Review `%LOCALAPPDATA%\NetPulseMonitor\service-errors.log`.
4. Open Task Scheduler and confirm **NetPulse Monitor** is running.
5. If another application already uses port `5137`, stop that application before starting NetPulse.

### The installer says the executable is missing

Extract the complete release zip first. `INSTALL.cmd`, `Install.ps1`, `NetPulse-Monitor.exe`, and the `wwwroot` folder must remain together during installation.

### Ping looks unavailable but the dashboard says connected

This is expected when a router or public endpoint blocks ICMP. Valid DNS and HTTP checks provide stronger proof that the internet is usable.

### Antivirus or SmartScreen warns about the release

The executable is open source but currently not code-signed. Download only from the official Releases page, compare the SHA-256 checksum, or build from source.

## Build from source

Install the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0), then run:

```powershell
git clone https://github.com/alchemistkiv/netpulse-monitor.git
cd netpulse-monitor
dotnet restore NetPulseMonitor.sln
dotnet test NetPulseMonitor.sln -c Release
dotnet publish src/NetPulseMonitor/NetPulseMonitor.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

## Architecture

```text
Background monitor
  ├─ route-aware adapter discovery
  ├─ gateway ICMP and public packet-loss/jitter burst
  ├─ direct configured-DNS query
  └─ validated HTTP connectivity checks
          ↓
Diagnosis + confirmation state machine
          ↓
SQLite WAL history, incidents, and append-only evidence snapshots
          ↓
Loopback-only ASP.NET Core API
          ↓
Responsive local dashboard
```

The application is a self-contained .NET 9 ASP.NET Core process with a vanilla HTML/CSS/JavaScript dashboard. There is no external database, account, browser extension, or cloud dependency.

## Contributing and security

Bug reports and pull requests are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md) before submitting changes. Please report security problems according to [SECURITY.md](SECURITY.md), not through a public issue.

## License

NetPulse Monitor is available under the [MIT License](LICENSE).
