#!/usr/bin/env bash
set -euo pipefail

if [[ "$EUID" -ne 0 ]]; then
  echo "Run this installer as root: sudo bash install-vm.sh" >&2
  exit 1
fi

SCRIPT_DIR="$(cd -- "$(dirname -- "$0")" && pwd)"
APP_DIR="/opt/teamtophone-relay"
STATE_DIR="/var/lib/teamtophone-relay"
CONFIG_DIR="/etc/teamtophone-relay"
SERVICE_NAME="teamtophone-relay"

if ! command -v node >/dev/null 2>&1; then
  echo "Node.js 22.12+ is required." >&2
  exit 1
fi
NODE_MAJOR="$(node -p 'Number(process.versions.node.split(".")[0])')"
if [[ "$NODE_MAJOR" -lt 22 ]]; then
  echo "Node.js 22.12+ is required; found $(node --version)." >&2
  exit 1
fi

if ! command -v cloudflared >/dev/null 2>&1; then
  echo "cloudflared is required. Install and authenticate the Cloudflare Tunnel first." >&2
  exit 1
fi
if ! systemctl is-active --quiet cloudflared; then
  echo "cloudflared.service must be active before deploying the Relay." >&2
  exit 1
fi

if ! id teamtophone >/dev/null 2>&1; then
  useradd --system --home-dir /nonexistent --shell /usr/sbin/nologin teamtophone
fi

install -d -o root -g root -m 0755 "$APP_DIR"
install -d -o teamtophone -g teamtophone -m 0700 "$STATE_DIR"
install -d -o root -g root -m 0700 "$CONFIG_DIR"

cp -f "$SCRIPT_DIR/server.js" "$SCRIPT_DIR/package.json" "$APP_DIR/"
if [[ -d "$SCRIPT_DIR/node_modules" ]]; then
  cp -a "$SCRIPT_DIR/node_modules/." "$APP_DIR/node_modules/"
else
  (cd "$APP_DIR" && npm install --omit=dev --no-audit --no-fund)
fi
chown -R root:root "$APP_DIR"
chmod -R go-w "$APP_DIR"

if [[ ! -f "$CONFIG_DIR/relay.env" ]]; then
  ENROLLMENT_TOKEN="$(openssl rand -hex 32)"
  umask 077
  printf 'TTP_ENROLLMENT_TOKEN=%s\n' "$ENROLLMENT_TOKEN" > "$CONFIG_DIR/relay.env"
  chown root:root "$CONFIG_DIR/relay.env"
  chmod 0600 "$CONFIG_DIR/relay.env"
  echo
  echo "ONE-TIME HOST ENROLLMENT TOKEN (copy into the Host app using a secure channel):"
  echo "$ENROLLMENT_TOKEN"
  echo "This token is displayed only once. It is not stored in GitHub."
  unset ENROLLMENT_TOKEN
else
  chown root:root "$CONFIG_DIR/relay.env"
  chmod 0600 "$CONFIG_DIR/relay.env"
  echo "Existing Relay environment preserved; enrollment token was not displayed."
fi

install -m 0644 "$SCRIPT_DIR/teamtophone-relay.service" "/etc/systemd/system/$SERVICE_NAME.service"
systemctl daemon-reload
systemctl enable --now "$SERVICE_NAME"
systemctl restart "$SERVICE_NAME"

echo
systemctl --no-pager --full status "$SERVICE_NAME" || true
systemctl --no-pager --full status cloudflared || true
echo
echo "Relay health check (local):"
curl --fail --silent --show-error http://127.0.0.1:3000/health
echo
echo "Public health check:"
curl --fail --silent --show-error https://teamtophone-relay.dinceryuksek.com/health
echo
echo "Cloudflare Tunnel ingress must map teamtophone-relay.dinceryuksek.com to http://localhost:3000."
echo "The installer does not change Cloudflare, DNS, firewall rules, Caddy, or SSH routing."
