# Changelog

CSI BastionBrowser uses MAJOR.MINOR.PATCH version numbers:

- **Major** (for example 2.0.0): big new features or changed default behaviour.
- **Minor** (for example 2.1.0): new features and improvements that don't change how you use the browser.
- **Patch** (for example 2.0.1): fixes only.

After a major or minor update, CSI BastionBrowser opens this page once. You can find it again at any time under Menu → What's new.

## 2.1.0 - 2026-12-31 (minor update)

The app is now called **CSI BastionBrowser**.

### Fixed
- **The search box on the new tab page sometimes did nothing.** When you pressed Go or Enter, the start page it replaced was counted as a failed connection. The automatic retry then reloaded the start page over your search a second later. This happened most on networks that inspect traffic, where pages load more slowly. Replaced pages are now ignored, and the retry only repeats the address that actually failed.
- Starting a new address while a page was still loading could show a wrong "Not secure" page and drop what you typed.
- After going Back to the start page, its search box and buttons stopped working and the address bar showed a long "data:" address.
- Pressing Stop no longer counts as a connection problem that gets retried.

### New
- **Updates.** Menu → Check for updates finds new versions on GitHub. Each download is checked against GitHub's SHA-256 checksum before anything is installed. Your current version is backed up first, so Menu → Roll back can restore it. You can also install an update from a downloaded file. CSI BastionBrowser checks once a day, and you can turn this off in Settings → Updates. A private repository needs a read-only access token.
- **Tidier new tab page.** "Your protection" is now one line that shows the overall status. Click it to see the details. It opens by itself if something needs your attention and remembers whether you left it open. It works with the keyboard and screen readers.
- A blue shield logo replaces the emoji (purple in private tabs).

### Improved
- **Clearer NordVPN problems.** If the server list can't be loaded, CSI BastionBrowser now explains why: the network blocks NordVPN, there's a proxy, the connection is intercepted, NordVPN is down, there are no servers in that country, and so on. It also says what to do. It waits before retrying (an hour when a network blocks NordVPN) and offers to turn the tunnel off when the network refuses it. The Security check-up has a new "Encrypted tunnel" section, and Settings → Test connection checks your sign-in details step by step.
- Toolbar buttons have names for screen readers.
- Release packages use standard zip file paths.

## 2.0.0 - 2026-12-31 (major update)

### New
- **Advanced ad blocking.** CSI Bastion now ships with uBlock Origin Lite. It blocks ads, trackers and malicious sites using EasyList, EasyPrivacy, the uBlock filters, Peter Lowe's list and malware lists. It's on by default and you can turn it off in Settings.
- **NordVPN as a tunnel provider.** In Settings → Encrypted tunnel, choose "NordVPN (HTTPS proxy)" and a country, then enter your NordVPN service credentials. All browsing goes through one encrypted connection to NordVPN. CSI Bastion picks the least busy servers and switches to another one if a server stops answering. The kill switch, leak checks and work-device guard all apply. This uses NordVPN's servers without official support from Nord Security.
- **Encrypted DNS failover.** If your chosen provider is blocked on a network, CSI Bastion tries the other built-in providers (Cloudflare, Quad9, Google, Mullvad) before falling back to normal DNS.
- **Bigger tracker list.** "Update blocklist" now adds EasyPrivacy's whole-domain rules to the StevenBlack hosts list. The list also refreshes itself once a week.
- **Version numbers and What's new.** Versions follow MAJOR.MINOR.PATCH, and this page appears after a major or minor update.

### Improved
- The tunnel check now also recognises genuine certificates by their Certificate Transparency proofs. Interception by the network is still detected.
- The self-test now checks advanced ad blocking.
- If the tunnel has no server yet (for example, the NordVPN list couldn't be loaded), browsing is paused by the kill switch rather than leaking outside the tunnel.

## 1.1.0 - 2026-12-31 (minor update)

- Renamed to CSI Bastion. The program is now `CSI-Bastion.exe` and the shortcuts are called "CSI Bastion". Existing settings carry over.
- Added the optional `CSI_BASTION_DATA` setting for a separate data folder, for portable copies or test runs.

## 1.0.0 - 2026-12-31

- First release: a hardened Chromium (WebView2) browser.
- Security: HTTPS-Only, strict certificates, TLS-inspection detection, a private DNS relay (DNS-over-HTTPS), tracker blocking and WebRTC leak protection.
- Encrypted tunnel to your own server, with a kill switch and a work-device guard.
- Self-healing and a built-in security self-test.
