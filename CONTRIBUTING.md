# Contributing to NetPulse Monitor

Thanks for helping improve NetPulse Monitor.

## Before you start

1. Search existing issues and pull requests.
2. Open an issue for a significant behavior or architecture change.
3. Keep the monitoring loop lightweight and privacy-preserving.
4. Do not add telemetry, cloud dependencies, bandwidth tests, or administrator requirements without explicit project discussion.

## Development setup

Requirements:

- Windows 10 or 11
- .NET 9 SDK
- Git

```powershell
git clone https://github.com/alchemistkiv/netpulse-monitor.git
cd netpulse-monitor
dotnet restore NetPulseMonitor.sln
dotnet test NetPulseMonitor.sln -c Release
```

Run the application from source:

```powershell
dotnet run --project src/NetPulseMonitor/NetPulseMonitor.csproj -c Release
```

Then open `http://127.0.0.1:5137`.

## Pull requests

- Add or update tests for behavior changes.
- Run the full Release test suite.
- Keep user-facing text in English.
- Preserve loopback-only API binding.
- Preserve durable incident history during updates.
- Explain performance and privacy implications.
- Include screenshots for visible dashboard changes.

Use concise commits and describe what changed, why it changed, user impact, and the checks you ran.
