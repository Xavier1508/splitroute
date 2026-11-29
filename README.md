# SplitRoute

SplitRoute is a Windows desktop app that keeps selected IPv4 destinations on a
physical Wi-Fi/LAN gateway while a corporate VPN (GlobalProtect, OpenVPN, or a
similar default-route VPN) stays connected. It is a split-routing manager, not
a firewall bypass.

Typical use: keep a corporate VPN for internal targets while routing AI/API
endpoints through the local internet connection, or keep VPN endpoints
reachable on restrictive campus/private networks.

## Features

- .NET 10 WPF GUI with a standalone process and embedded app icon.
- .NET 10 Windows Service (`LocalSystem`) that owns the route engine.
- Native `iphlpapi` route add/delete; no PowerShell or `route.exe` fallback.
- IPv4 `/32` routes with interface metric handling, verification, and rollback.
- Auto-refresh on gateway/network changes; route snapshots and conflict safety.
- Network profiles: Auto, Home/Hotspot, Campus/Private LAN.
- SSID auto-detection with tray/GUI notifications and a manual profile selector.
- Campus preflight: SSID, gateway, DNS, captive portal, VPN endpoint TCP checks.
- VPN endpoint hosts routed through the physical gateway.
- Routes table with search, diagnostics/self-test, logs, and data-folder access.
- Export/import JSON configuration.
- Built-in updater: signed/hashed update package, UAC once per update, rollback.
- One Desktop shortcut; no PowerShell branding.

## Security model

| Component | Location | Access |
| --- | --- | --- |
| GUI | `%USERPROFILE%\Documents\SplitRoute` | User |
| Service | `%ProgramFiles%\SplitRoute\service` | SYSTEM/Administrators write; Users read |
| Data/config/token/log | `%ProgramData%\SplitRoute\data` | SYSTEM/Administrators write; user read |

The service accepts a fixed IPC command set (`status`, `enable`, `disable`,
`refresh`, `getconfig`, `setconfig`, `logs`, `selftest`, `preflight`). It does
not execute shell commands or arbitrary paths. The IPC token is rotated on
service start.

See [SECURITY.md](SECURITY.md) for the threat model and reporting process.

## Install

1. Open `installer\Setup.exe`.
2. Right-click -> **Run as administrator**.
3. Click **Install / Repair**.
4. Open the Desktop shortcut **SplitRoute**.

Setup installs the GUI, the service in Program Files, migrates data from the
legacy OpenCode Route Bypass layout if present, configures ACLs, runs a route
self-test, and creates one shortcut.

Only `Setup.exe` is needed for the first install or a repair. Future releases
use the in-app updater.

## Campus / Private LAN mode

Open **Settings**:

- **Campus SSID patterns**: one SSID fragment per line, e.g. `BINUS`, `Campus`.
- **VPN endpoint hosts**: GP portal/gateway and OpenVPN hostnames. They are
  resolved and routed through the physical gateway so they do not loop through
  the VPN tunnel.
- **Profile** (Overview card): Auto-detect, Home/Hotspot, or Campus/Private LAN.

Automatic mode enables the Campus profile when the current SSID matches a
pattern. The tray and GUI show the active profile and SSID. Manual selection is
always available.

**Preflight** reports:

- SSID and effective profile
- physical gateway
- DNS resolution for VPN endpoints
- TCP 443 reachability
- captive portal HTTP response
- configured endpoint count

Preflight cannot make a blocked port work. If a campus firewall blocks VPN
traffic, use an allowed transport/proxy, ask campus IT for an allowlist, or use
a hotspot. SplitRoute does not evade firewall policy.

## Add AI endpoints

Settings -> **HOSTS**: one hostname per line. No scheme, path, port, or
wildcard. Add each subdomain separately. **EXTRA IPs** accepts literal IPv4
addresses. The service resolves A records and installs `/32` routes.

Routes tab shows the live table: IP, host, gateway, ifIndex, metric, adapter,
and status. A shared CDN IP affects all traffic to that IP. IPv6 is not
supported yet.

## Updates

**Settings -> Check for Updates** queries GitHub Releases for
`Xavier1508/splitroute`.

- The app downloads `SplitRoute-update.zip` and verifies `SHA256SUMS.txt`.
- `SplitRoute.Updater.exe` asks for UAC once, stops the service, backs up the
  installed binaries, swaps app/service binaries, starts the service, and
  verifies a fresh heartbeat.
- On failure it restores the backup and restarts the service.
- Config/data are preserved.
- Automatic checks notify through the tray; installation is always confirmed.

## Build from source

Prerequisite: .NET 10 SDK.

```powershell
powershell -ExecutionPolicy Bypass -File src\build.ps1
powershell -ExecutionPolicy Bypass -File src\release.ps1
```

Outputs:

```
dist\payload\SplitRoute.exe
dist\payload\service\SplitRoute.Service.exe
dist\payload\SplitRoute.Updater.exe
dist\SplitRoute-update.zip
installer\Setup.exe
SHA256SUMS.txt
```

`Setup.exe` is about 160 MB because it is self-contained and embeds the GUI,
service, and updater. It is a GitHub Release asset, not a repository file.
GitHub's repository file limit is 100 MB; releases support larger assets.

## GitHub

Repository: `https://github.com/Xavier1508/splitroute`

The repo contains source, build scripts, license, security policy, and CI.
Binaries are built by GitHub Actions and attached to Releases together with
`SHA256SUMS.txt` and `SplitRoute-update.zip`. Do not commit `data/`, binaries,
or `payload.zip`.

Code signing is recommended before broad distribution. SHA256 provides
integrity; an Authenticode signature provides publisher authenticity.

## Uninstall

Use one of these:

- Windows Settings -> Installed apps -> **SplitRoute** -> Uninstall
- Start Menu -> **Uninstall SplitRoute**
- `installer\Setup.exe` as Administrator -> **Uninstall**

The uninstaller stops/removes the Windows Service and Program Files binaries.
`%ProgramData%\SplitRoute\data` is kept; delete that folder manually if
config/log removal is desired.

## Troubleshooting

- **OFFLINE**: service missing/stopped. Run `installer\Setup.exe` -> Repair.
- **WAIT**: no physical gateway.
- **ERROR**: DNS, route conflict, or access denied. Check Logs.
- **Campus profile not detected**: add an SSID fragment in Settings, or select
  Campus manually.
- **VPN endpoint unreachable**: run Preflight; the campus firewall may block
  the port. SplitRoute cannot bypass that.
- **Wrong taskbar icon**: run Setup Repair; the running process should be
  `SplitRoute.exe`.

## License

MIT. See [LICENSE](LICENSE).
