# Security Policy

## Supported versions

Security fixes are provided for the latest published release of NetPulse Monitor.

## Reporting a vulnerability

Please do not open a public GitHub issue for a suspected security vulnerability.

Use GitHub's **Private vulnerability reporting** feature on this repository. Include:

- The affected version
- Reproduction steps or a proof of concept
- Expected and observed behavior
- The practical impact
- Any suggested mitigation

You should receive an acknowledgement within seven days. Please allow time for investigation and a coordinated fix before publishing details.

## Security model

NetPulse Monitor:

- Binds its dashboard and API only to `127.0.0.1`
- Does not collect analytics or telemetry
- Does not upload monitoring history
- Does not require administrator privileges
- Stores runtime history in the current user's local application-data directory

The Windows release is currently unsigned. Users should download releases only from this repository and verify the published SHA-256 checksum.
