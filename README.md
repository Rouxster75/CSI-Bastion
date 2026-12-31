# CSI BastionBrowser

A full desktop web browser with hardened security, encrypted DNS and self-healing. It is built on the Chromium engine (Microsoft Edge WebView2), so sites render and run at the same speed as Chrome or Edge.

## Start it

Double-click `bin\CSI-BastionBrowser.exe`. That's all you need to do: the secure defaults are already on.

To rebuild from source, run `.\build.ps1`. It uses the C# compiler that ships with Windows, so no SDK is needed. The first build downloads uBlock Origin Lite and checks its SHA-256 (see `tools\get-ubol.ps1`).

## Versions

CSI BastionBrowser uses **MAJOR.MINOR.PATCH** version numbers, kept in the `VERSION` file. The current version is 2.1.0.

| Update | When | Example | Command |
|---|---|---|---|
| Major | Big new features or changed default behaviour | 2.3.1 → 3.0.0 | `.\build.ps1 -Bump major` |
| Minor | New features and improvements | 2.3.1 → 2.4.0 | `.\build.ps1 -Bump minor` |
| Patch | Fixes only | 2.3.1 → 2.3.2 | `.\build.ps1 -Bump patch` |

`-Bump` updates `VERSION`, stamps the version into `CSI-BastionBrowser.exe` and adds a section to [CHANGELOG.md](CHANGELOG.md) for you to fill in. Add `-Package` to create `dist\CSI-BastionBrowser-<version>-win-x64.zip`. After a major or minor update, the browser shows **What's new** once. You can open it again under Menu → What's new.

## Updates

**Menu → Check for updates** looks for the latest release on GitHub. It also checks once a day by itself, and you can turn that off in **Settings → Updates**. When there's a newer version:

1. The release zip (`CSI-BastionBrowser-<version>-win-x64.zip`) is downloaded and checked against GitHub's SHA-256 checksum. If there's no checksum or it doesn't match, nothing is installed.
2. The package is unpacked, rejecting any unsafe file paths. CSI BastionBrowser checks that it holds a complete copy of the announced version.
3. The browser closes, your current version is backed up, the new files are copied, and the browser reopens with your tabs. If copying fails, the backup is restored.

**Menu → Roll back** restores the previous version. **Menu → Install update from file** installs a release zip you downloaded yourself, and shows its SHA-256 first.

The update source (owner/repository) is set in Settings → Updates, or in `update-source.txt` next to the program. A private repository needs a fine-grained, read-only access token with *Contents: read* permission. The token is stored encrypted with Windows DPAPI and is only sent to `api.github.com`. To update from a script, run `CSI-BastionBrowser.exe --update-now`. It exits with 0 when an update was started, 2 when already up to date, and 1 on an error.

## What protects you (on by default)

| Protection | What it does |
|---|---|
| HTTPS-Only | Upgrades every site to an encrypted connection. If a site has no HTTPS, you get a plain-English warning first. |
| Post-quantum TLS | Uses Chromium's TLS 1.3 with hybrid X25519 + ML-KEM-768 key exchange wherever the site supports it. |
| Strict certificates | Refuses expired, forged or self-signed certificates. You can't click through the warning. |
| TLS inspection detection | Spots security products or corporate proxies that decrypt your traffic, using Certificate Transparency checks, and tells you. |
| Private DNS relay | Resolves every hostname with DNS-over-HTTPS (Cloudflare, Quad9, Google, Mullvad or your own provider) through a local relay bound to 127.0.0.1. If your chosen built-in provider is blocked, it tries the others. |
| Tracker blocking | Built-in list plus the StevenBlack/hosts list and EasyPrivacy's whole-domain rules, refreshed weekly, on top of strict tracking prevention. |
| Advanced ad blocking | Bundled uBlock Origin Lite (EasyList, EasyPrivacy, uBlock filters, Peter Lowe's list, malware lists). It runs in normal tabs. Private tabs use the blocklist and tracking prevention, because the engine doesn't run extensions in InPrivate mode. |
| WebRTC leak protection | Your local and public IP addresses are never exposed. |
| Site isolation and sandbox | Each site runs in its own sandboxed process. Native objects are never exposed to web pages. SmartScreen is on. |
| Private tabs | Press Ctrl+Shift+N. Private tabs keep no history, cookies or form data. |

## Encrypted tunnel (personal devices)

You can send all browsing through one encrypted TLS tunnel. Choose the provider under **Settings → Encrypted tunnel**:

- **My own server:** Caddy + forwardproxy, with automatic Let's Encrypt certificates. See [tools/tunnel-server/README.md](tools/tunnel-server/README.md).
- **NordVPN (HTTPS proxy):** choose a country and enter your NordVPN **service credentials**, found in Nord Account → NordVPN → Advanced settings → Set up NordVPN manually. These are not your email and password. CSI BastionBrowser looks up NordVPN's recommended servers at `*.proxy.nordvpn.com` on port 89, the same encrypted HTTPS proxies that NordVPN's browser extensions use. If a server stops answering, it switches to the next one. This is unofficial: it isn't endorsed by Nord Security and could stop working if NordVPN changes its service. It protects the browser only. For the whole PC, use the NordVPN app.

Both providers come with:

- a kill switch (on by default)
- a certificate and interception check before the password is ever sent
- a health check every minute that fixes problems by itself
- no DNS leaks
- a password stored encrypted with Windows DPAPI

Server setup and a full test plan are in [tools/tunnel-server/README.md](tools/tunnel-server/README.md). The same tests (kill switch, exit address, DNS leak) apply to NordVPN.

## Work-device guard (off by default)

CSI BastionBrowser detects whether this PC is a work device: domain-joined, Microsoft Entra ID–joined or MDM-enrolled. You'll find the guard under **Settings → Encrypted tunnel → Work-device guard**.

- **Off (default):** the tunnel and encrypted DNS work as on a personal PC. On a work device, Settings shows a warning that these features often break workplace IT policy, and checking that is your responsibility.
- **On:** on a work device, the tunnel is locked off and the organisation's DNS is used instead of encrypted DNS.

Either way, TLS inspection by an organisation is detected and shown, and it is never bypassed.

## Self-healing

- A crashed or hung page is reloaded automatically (up to 3 times).
- If the engine crashes, it restarts and every tab is restored.
- If the app crashes, the watchdog relaunches it and restores your session. After repeated crashes it starts in safe mode.
- Dropped connections are retried automatically (after 1, 2 and 4 seconds). Tabs reload when the network comes back.
- If a network blocks encrypted DNS, CSI BastionBrowser falls back to normal DNS for that session and retries every 5 minutes.
- If graphics acceleration keeps crashing, it is turned off.
- Damaged settings or profile files are quarantined and rebuilt.
- The address bar corrects typos (`htp://`, `.con`, `bbc,co,uk`), tries `www.` when a site isn't found, and otherwise falls back to a search.

## Diagnostics

Open **Menu → Security check-up** (Ctrl+Shift+S) and click **Run full security check**. It tests the protections against live sites and shows a pass or fail for each. It also shows engine processes, memory, self-healing activity and the log.

To run the same check from the command line:

```
CSI-BastionBrowser.exe --selftest result.json
```

Settings, the browser profile and logs are kept in `%LOCALAPPDATA%\BastionBrowser`. That folder name stays the same after the rename to CSI BastionBrowser, so your existing settings carry over. To use a separate data folder, for example for a portable copy or a test run alongside your normal browser, set the `CSI_BASTIONBROWSER_DATA` environment variable to a folder path before starting the app.

Test hooks for developers (they only work with local addresses, and the Security check-up shows a warning when one is in use):

- `CSI_BASTIONBROWSER_NORD_API` points at a local stand-in for NordVPN's server list (`http://127.0.0.1:<port>/...`).
- `CSI_BASTIONBROWSER_UPDATE_API` points at a local stand-in for GitHub's releases API.
- `CSI_BASTIONBROWSER_DEBUG_PORT` opens the DevTools protocol on 127.0.0.1 for automated tests. The window opens off-screen and doesn't take focus. Never set this for normal use.

## Keyboard shortcuts

| Keys | Action |
|---|---|
| Ctrl+T | New tab |
| Ctrl+W | Close tab |
| Ctrl+Shift+T | Reopen closed tab |
| Ctrl+Shift+N | New private tab |
| Ctrl+L | Go to the address bar |
| Ctrl+Tab | Switch tab |
| Ctrl+1 to 9 | Jump to a tab |
| Ctrl+D | Bookmark this page |
| Ctrl+H | History |
| Ctrl+J | Downloads |
| Ctrl+F | Find on page |
| Ctrl+P | Print |
| F11 | Full screen |
| F12 | Developer tools |
| Ctrl+Shift+Del | Clear browsing data |

## Honest limits

- No software is unhackable. CSI BastionBrowser reduces risk; it can't remove all of it. Keep Windows and the WebView2 runtime updated, since the engine updates automatically with Edge.
- On a managed or corporate network that inspects TLS, the organisation can still see your traffic. CSI BastionBrowser tells you when this is happening and does not try to bypass it.
- A browser doesn't need its own certificate. Encryption uses the website's certificate. Free CAs such as Let's Encrypt issue certificates only for servers and domains you control, so they belong on your own server or tunnel endpoint, not in the browser.

## Files

- Settings, profile, history and logs: `%LOCALAPPDATA%\BastionBrowser\`
- Source: `src\`
- Microsoft WebView2 SDK 1.0.4402.50 (signed by Microsoft): `lib\`
- Version history: [CHANGELOG.md](CHANGELOG.md). Third-party licences: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)
