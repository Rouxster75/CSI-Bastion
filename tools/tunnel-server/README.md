# CSI BastionBrowser encrypted tunnel: server setup and testing

**Intended for personal devices and networks.** Personal tunnels usually break workplace IT policy. If you turn on **Settings → Work-device guard** (it's off by default), CSI BastionBrowser locks the tunnel off on work devices: domain-joined, Microsoft Entra ID–joined or MDM-enrolled ones.

## How it works

```
CSI BastionBrowser ──TLS 1.3 (HTTP/2 CONNECT)──► your server: Caddy + forwardproxy ──► websites
```

- Everything CSI BastionBrowser loads travels inside one encrypted connection to your server. Your local network or ISP only sees encrypted traffic going to your server.
- Site names are resolved on the server, so there are no DNS leaks. WebRTC can't bypass the tunnel.
- The server gets and renews its Let's Encrypt certificate automatically. CSI BastionBrowser checks that certificate every minute and warns you if renewal stops.
- **Kill switch** (on by default): if the tunnel drops, browsing stops rather than going out directly.
- If the network intercepts the tunnel (shown by a certificate that isn't from a public authority), CSI BastionBrowser never sends your password. It pauses browsing instead.
- CSI BastionBrowser sends your password only to your tunnel server, never to websites. It's stored encrypted with Windows DPAPI under your account.
- The server answers anyone without the password as an ordinary website (`probe_resistance`), so scanners can't tell it's a proxy.

## What you need

- A small Linux VPS (Ubuntu or Debian), for example a $4–6 a month plan from any provider.
- A domain or subdomain whose DNS **A record** points at the VPS's IP address.

## Set up the server (about 5 minutes)

1. Copy `install.sh` to the VPS and run:

   ```
   sudo bash install.sh tunnel.yourdomain.com you@yourdomain.com
   ```

2. When it finishes, it prints the **server**, **user name** and **password**.

## Connect CSI BastionBrowser (on a personal PC)

1. Go to **Menu → Settings → Encrypted tunnel**.
2. Enter the server, user name and password.
3. Click **Test connection**. You should see "✔ Works: TLS tunnel working, N ms".
4. Tick **Use my encrypted tunnel**, leave **Kill switch** ticked, and click **Save**.
5. The status bar now shows **🔒 Tunnel: connected**.

## Test plan (run it on a personal PC)

| # | Test | How | Expected |
|---|---|---|---|
| 1 | Connection | Settings → Test connection | ✔ Works, with latency shown |
| 2 | Wrong password | Enter a wrong password → Test connection | "the server rejected the user name or password" |
| 3 | End to end | Menu → Security check-up → Run full security check | PASS: tunnel server certificate, tunnel sign-in, traffic exits via tunnel, DNS leak protection |
| 4 | Real exit address | Open https://www.cloudflare.com/cdn-cgi/trace | `ip=` shows your VPS's address, not your home IP |
| 5 | DNS leak | Open https://dnsleaktest.com → Extended test | Only your VPS provider's resolvers appear |
| 6 | Kill switch | On the VPS: `sudo systemctl stop caddy`, then load a new site in CSI BastionBrowser | The page fails to load. Nothing goes out directly. Within a minute the status shows the server as unreachable. |
| 7 | Self-healing | `sudo systemctl start caddy` | Within about a minute the status returns to connected and pages load again, with no restart needed |
| 8 | No kill switch | Untick Kill switch, then repeat test 6 | After 2 failed checks CSI BastionBrowser browses directly and warns you. It switches back to the tunnel automatically. |
| 9 | Certificate renewal | On the VPS: `journalctl -u caddy \| grep -i renew` | Caddy renews automatically about 30 days before the certificate expires |

## Troubleshooting

| Problem | Fix |
|---|---|
| "server unreachable" | Check the VPS is running, port 443 is open, and the domain's DNS record points at it. |
| "invalid server certificate" | The certificate isn't issued yet or the domain is wrong. Run `journalctl -u caddy -f`. |
| "network is intercepting it" | You're on a network that decrypts TLS. CSI BastionBrowser won't send your password there. Use a different network. |
| Change the password | Edit `/etc/caddy/Caddyfile`, run `sudo systemctl reload caddy`, then update CSI BastionBrowser's settings. |
