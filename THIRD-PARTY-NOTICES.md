# Third-party software

CSI BastionBrowser includes the following third-party software.

| Component | Version | Licence | Source |
|---|---|---|---|
| Microsoft Edge WebView2 SDK (`Microsoft.Web.WebView2.Core.dll`, `WebView2Loader.dll`) | 1.0.4402.50 | BSD-3-Clause (see `WebView2-LICENSE.txt`) | https://www.nuget.org/packages/Microsoft.Web.WebView2 |
| uBlock Origin Lite (`extensions\ubol`) | 2026.1228.1533 | GPL-3.0 | https://github.com/uBlockOrigin/uBOL-home |

uBlock Origin Lite is redistributed unmodified, exactly as published in its official GitHub release. `tools\get-ubol.ps1` downloads it and checks its SHA-256. You can get the full source code and the GPL-3.0 licence text from the project's repository linked above. The extension folder also contains its own licence files.

The browser engine itself is the Microsoft Edge WebView2 Runtime, which is installed separately with Windows and updated by Microsoft.

NordVPN is a trademark of Nord Security. CSI BastionBrowser is not affiliated with or endorsed by Nord Security. The NordVPN tunnel option connects to NordVPN's servers using the subscription and service credentials of the person using it.
