#!/usr/bin/env bash
# CSI BastionBrowser tunnel server: Caddy + forwardproxy, an HTTPS (TLS 1.3) forward proxy with automatic Let's Encrypt certificates.
# Run on a fresh Ubuntu/Debian VPS that YOU own, after pointing a DNS A/AAAA record for your domain at it:
#   sudo bash install.sh tunnel.example.com you@example.com
# Prints the server / user name / password to enter in CSI BastionBrowser > Settings > Encrypted tunnel.
set -euo pipefail

DOMAIN="${1:?usage: sudo bash install.sh <domain> <email>}"
EMAIL="${2:?usage: sudo bash install.sh <domain> <email>}"
PROXY_USER="bastionbrowser"
PROXY_PASS="$(head -c 32 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | head -c 28)"

[ "$(id -u)" -eq 0 ] || { echo "Please run with sudo."; exit 1; }
case "$(uname -m)" in
  x86_64) ARCH=amd64 ;;
  aarch64|arm64) ARCH=arm64 ;;
  *) echo "Unsupported CPU: $(uname -m)"; exit 1 ;;
esac

echo "==> Checking that $DOMAIN points at this server"
MYIP="$(curl -fsS4 https://api.ipify.org || true)"
DNSIP="$(getent ahostsv4 "$DOMAIN" | awk 'NR==1{print $1}' || true)"
if [ -n "$MYIP" ] && [ "$MYIP" != "$DNSIP" ]; then
  echo "WARNING: $DOMAIN resolves to '${DNSIP:-nothing}' but this server is $MYIP."
  echo "Let's Encrypt can't issue a certificate until the DNS record points here."
fi

echo "==> Installing packages"
apt-get update -y
apt-get install -y curl ca-certificates ufw

echo "==> Downloading Caddy with the forwardproxy plugin (official caddyserver.com build service)"
curl -fsSL "https://caddyserver.com/api/download?os=linux&arch=${ARCH}&p=github.com%2Fcaddyserver%2Fforwardproxy" -o /usr/local/bin/caddy.new
chmod 755 /usr/local/bin/caddy.new
/usr/local/bin/caddy.new list-modules | grep -q '^http.handlers.forward_proxy$' || { echo "Download is missing forward_proxy - aborting."; exit 1; }
mv -f /usr/local/bin/caddy.new /usr/local/bin/caddy

id caddy >/dev/null 2>&1 || useradd --system --home /var/lib/caddy --create-home --shell /usr/sbin/nologin caddy
mkdir -p /etc/caddy /var/www/cover
cat > /var/www/cover/index.html <<'EOF'
<!doctype html><html><head><meta charset="utf-8"><title>Welcome</title></head>
<body style="font-family:sans-serif;margin:15vh auto;max-width:40em"><h1>Welcome</h1><p>This site is under construction.</p></body></html>
EOF

echo "==> Writing /etc/caddy/Caddyfile"
cat > /etc/caddy/Caddyfile <<EOF
{
	email ${EMAIL}
	order forward_proxy before file_server
}

:443, ${DOMAIN} {
	tls {
		protocols tls1.3
	}
	forward_proxy {
		basic_auth ${PROXY_USER} ${PROXY_PASS}
		hide_ip
		hide_via
		probe_resistance
	}
	file_server {
		root /var/www/cover
	}
}
EOF
chown root:caddy /etc/caddy/Caddyfile
chmod 640 /etc/caddy/Caddyfile
/usr/local/bin/caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile

echo "==> Installing the service (Caddy renews the certificate automatically)"
cat > /etc/systemd/system/caddy.service <<'EOF'
[Unit]
Description=Caddy (CSI BastionBrowser tunnel server)
After=network-online.target
Wants=network-online.target

[Service]
User=caddy
Group=caddy
ExecStart=/usr/local/bin/caddy run --environ --config /etc/caddy/Caddyfile --adapter caddyfile
ExecReload=/usr/local/bin/caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile --force
Restart=on-failure
RestartSec=5
LimitNOFILE=1048576
AmbientCapabilities=CAP_NET_BIND_SERVICE
NoNewPrivileges=true
ProtectSystem=full
PrivateTmp=true

[Install]
WantedBy=multi-user.target
EOF
systemctl daemon-reload
systemctl enable --now caddy

echo "==> Firewall: SSH, HTTP (certificate checks) and HTTPS only"
ufw allow OpenSSH
ufw allow 80/tcp
ufw allow 443/tcp
ufw --force enable

echo "==> Waiting for the certificate"
for i in $(seq 1 30); do
  if curl -fsS -o /dev/null "https://${DOMAIN}/"; then OK=1; break; fi
  sleep 4
done

echo
if [ "${OK:-0}" = "1" ]; then echo "Tunnel server is running with a valid certificate."; else echo "Caddy is running but the certificate isn't ready yet - check: journalctl -u caddy -f"; fi
echo "------------------------------------------------------------"
echo " Enter these in CSI BastionBrowser > Settings > Encrypted tunnel:"
echo "   Tunnel server : ${DOMAIN}"
echo "   User name     : ${PROXY_USER}"
echo "   Password      : ${PROXY_PASS}"
echo "------------------------------------------------------------"
echo "Keep the password private. To change it, edit /etc/caddy/Caddyfile and run: systemctl reload caddy"
