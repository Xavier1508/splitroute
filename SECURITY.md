# Security policy

## Supported versions

1.1.x is the current line.

## Reporting

Open a private GitHub Security Advisory at
`https://github.com/Xavier1508/splitroute/security/advisories/new`.
Do not open a public issue for privilege escalation, service, IPC, installer,
or updater vulnerabilities.

## Threat model

SplitRoute installs a Windows Service running as `LocalSystem` because adding
and removing IPv4 routes requires elevated privileges. The security boundary is:

- `%ProgramFiles%\SplitRoute\service` is writable only by SYSTEM and
  Administrators.
- `%ProgramData%\SplitRoute\data` is writable by SYSTEM and Administrators;
  the interactive user has read-only access for the IPC token and logs.
- The GUI is unprivileged. It sends only fixed IPC commands:
  `status`, `enable`, `disable`, `refresh`, `getconfig`, `setconfig`, `logs`,
  `selftest`, `preflight`.
- The service does not execute shell commands, PowerShell, or arbitrary paths
  from configuration.
- Config values are validated and bounded.
- The IPC token is rotated on every service start.
- Updates are checked against a SHA256 checksum from the GitHub release and
  applied by an elevated updater with a backup/rollback path.
- No telemetry, analytics, or remote-control endpoint exists.

## Release integrity

- Build from a tagged commit using `src\build.ps1`.
- Publish `SHA256SUMS.txt`; verify `SplitRoute-update.zip` before applying.
- Authenticode code signing is recommended for public releases. Unsigned
  builds trigger SmartScreen and are not equivalent to a signed release.
- GitHub Actions build artifacts and attestations are recommended.

## Known limitations

- IPv4 only.
- Routing is IP-based, not domain/SNI-based. A shared CDN IP affects all
  traffic to that IP.
- SplitRoute cannot bypass a VPN kill switch, campus firewall, captive portal,
  server-side policy, or an application-level proxy.
- Split routing may violate an employer, campus, or VPN policy. Users are
  responsible for authorization.

## Legacy layout

Versions before 1.1 installed the service from the user's Documents folder.
Setup 1.1 stops the legacy service, moves the service to Program Files, moves
data to ProgramData, and removes the legacy layout.
