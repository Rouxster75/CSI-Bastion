# Changelog

CSI BastionBrowser uses MAJOR.MINOR.PATCH version numbers:

- **Major** (for example 2.0.0): big new features or changed default behaviour.
- **Minor** (for example 2.1.0): new features and improvements that don't change how you use the browser.
- **Patch** (for example 2.0.1): fixes only.

After a major or minor update, CSI BastionBrowser opens this page once. You can find it again at any time under Menu → What's new.

## 2.3.0 - 2026-12-31 (minor update)

### New
- **Private windows with Tor (optional, off by default).** Menu → New private window with Tor (Alt+Shift+N) opens a separate window that sends every connection through the Tor network, including the lookup of each site's name. Websites and your network can't see your IP address. Turn it on in Settings → Private windows with Tor.
- **Nothing leaks if Tor stops.** The Tor window's engine can only reach the internet through Tor. If Tor isn't connected yet, or stops, pages simply don't load: nothing is ever sent directly. WebRTC and QUIC can't go around Tor, and your PC never looks up site names itself.
- **Nothing is kept.** Every tab in a Tor window is private. Its cookies, cache and history are deleted when the window closes, and it never touches your normal tabs, history, bookmarks or settings. Extensions and SmartScreen are off in Tor windows.
- **Self-healing.** If Tor stops unexpectedly it is restarted on the same port and pages work again. Menu → New Tor circuit gives you new routes and a new exit address. The Tor tab shows connection progress, and "Connection details" shows exactly how the window is connected.
- **Uses the Tor you install yourself.** CSI BastionBrowser doesn't include Tor. It finds Tor Browser in its usual place, the Tor Expert Bundle in a "tor" folder next to the program, a tor.exe you choose in Settings, or a Tor that is already running. Bridges (obfs4, webtunnel, snowflake) can be added for networks that block Tor.
- **Respects work devices.** The work-device guard, when on, blocks Tor windows on work-managed PCs. On a managed PC with the guard off, CSI BastionBrowser warns that Tor is very likely against your organisation's IT policy before it opens one.

A Tor window is far more private than a normal window, but it isn't Tor Browser: Chromium-based browsers are easier to fingerprint. For the strongest anonymity, use Tor Browser.

### Improved
- **New emblem.** The program icon (taskbar, title bar and the .exe) and the logo on the new tab page are now the round "Securitas Fide Fundata" emblem on a white background, replacing the plain blue shield. On the new tab page the emblem sizes itself to the window and stays sharp on high-resolution screens.

## 2.2.1 - 2026-12-31 (patch update)

- **Updates come from the official repository out of the box.** Rouxster75/CSI-Bastion is built in as the update source, and automatic updates are on by default ("Install automatically"), so a new copy needs no setup apart from an access token while the repository is private. Settings → Updates shows the repository in use. Type another one to use it instead, or clear the box to go back to the official one.
- **Oval address bar.** The address bar is now a clean oval. The security badge is an oval that sits evenly inside the left end, the star is centred in the right end, and the text lines up between them. Before, the square corners of the badge and the star cut into the bar's rounded ends and its blue focus ring.

## 2.2.0 - 2026-12-31 (minor update)

A new look, modelled on the most popular browsers.

### New
- **Light and dark themes.** By default CSI BastionBrowser follows your Windows setting and switches when Windows does. Choose Light or Dark under Menu → Appearance or in Settings → Appearance. The title bar, tabs, menus, dialogs and the built-in pages all change, and web pages that support a dark mode use it too.
- **Chrome-style tabs.** Rounded tabs sit on the window frame, with the **+** button right after the last tab. Tabs show the site's icon, a loading spinner and a close button on hover. You can drag tabs to reorder them.
- **Coloured icons.** Round toolbar buttons: Back and Forward in blue, Reload in green (red while it shows Stop), Home in orange, and a gold star for bookmarked pages. Every menu item has a coloured icon.
- **Rounded address bar** with the security badge inside it, and a blue ring while you type.

- **Automatic updates.** CSI BastionBrowser looks for a new version on GitHub every time it starts and every 3 hours. It downloads and verifies the new version in the background, then installs it when you close the browser. To install straight away, click **Restart to update** in the status bar, and your tabs reopen. You can switch to "Ask before installing" or "Off" in Settings → Updates.
- **Offline updates from a release zip.** Menu → Install update from file: browse to any CSI BastionBrowser release zip, for example in a folder that collects every release. The newest version in that folder is installed, whichever zip you pick.
- **Signed releases.** Every release zip now carries the publisher's digital signature over the checksum of every file in it. Before installing, CSI BastionBrowser checks the signature and every file, both for automatic updates from GitHub and for zips you pick yourself. A changed, added or missing file, or a signature that doesn't match, means nothing is installed. Every new major or minor version automatically produces a new signed zip.

### Improved
- **Sharp at any display scaling.** Text and icons now render sharply at 125 %, 150 %, 200 % and more, instead of being stretched and blurry. Tabs, toolbar, address bar, menus and dialogs resize for the screen the window is on, and again when you move it to a screen with other scaling.
- **The window fits your screen.** At first start it opens at about 80 % of the screen, centred (nearly full screen on small displays). After that it reopens where you left it, maximised if you left it that way, as long as that screen is still connected.
- The Settings dialog lays out correctly at any scaling. Dark mode uses Windows' own dark drop-down lists and scroll bars.
- Menu commands now run after the menu has closed, so the menu no longer stays visible behind a dialog.

### Fixed
- The "Update available" link never appeared in the status bar.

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
