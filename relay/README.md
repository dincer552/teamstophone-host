# TeamToPhone Google Cloud Relay

This directory contains the Relay service deployed on the Google Cloud VM.

## Purpose

- Accept an outbound TLS WebSocket connection from the Windows Host at /v1/host.
- Accept an outbound TLS WebSocket connection from the Android app at /v1/device.
- Authenticate the Host with a one-time enrollment token, then a long-lived credential whose salted scrypt hash is stored on disk.
- Route only authenticated Host/phone traffic.
- Forward encrypted application envelopes without decrypting or persisting them.
- Keep live Host/device sockets and pending connection mappings in memory only.

The Relay must never store Teams messages, attachment URLs, message HTML, encrypted envelopes, pairing secrets or access tokens.

## Endpoints

- Public HTTPS health: https://35.208.151.239.nip.io/health
- Host WebSocket: wss://35.208.151.239.nip.io/v1/host
- Android WebSocket: wss://35.208.151.239.nip.io/v1/device
- Local Node listener: 127.0.0.1:3000 only. Public TLS terminates at Caddy.

## VM install

The Google VM already has Node.js 24 and systemd. The installer:

1. Creates a restricted teamtophone Linux service account.
2. Copies only this Relay application to /opt/teamtophone-relay.
3. Installs the pinned ws runtime dependency.
4. Creates a one-time 256-bit Host enrollment token in /etc/teamtophone-relay/relay.env (root-only).
5. Installs teamtophone-relay.service with a 160 MiB memory ceiling.
6. Installs/configures Caddy for automatic HTTPS certificate issuance and renewal.
7. Runs the Relay behind Caddy and binds Node only to 127.0.0.1.

The Google Cloud firewall must allow TCP 80 and 443 to the VM's teamtophone-relay network tag before Caddy can obtain its public certificate. Do not expose TCP 3000. Keep SSH 22 limited to trusted administration paths.

Run from a checkout of the repository:

    cd relay
    sudo bash install-vm.sh

The installer prints the one-time enrollment token once. Copy it into the Windows Host setup screen. Do not paste it into tickets, GitHub, chat logs or source files. If it is lost before Host enrollment, rotate it securely by editing the root-only environment file and restarting the service.

## Runtime data

- /etc/teamtophone-relay/relay.env: one-time Host enrollment token; root-only.
- /var/lib/teamtophone-relay/state.json: Host IDs and salted credential hashes only; service-account-only.
- /opt/teamtophone-relay: Node application and ws dependency.
- /etc/caddy/Caddyfile: TLS reverse proxy.
- /etc/systemd/system/teamtophone-relay.service: service definition.

The JSON state file must not include credentials in plaintext. Runtime logs contain event types and short opaque ID prefixes only; no message content.

## Operations

    sudo systemctl status teamtophone-relay
    sudo journalctl -u teamtophone-relay -n 100 --no-pager
    sudo systemctl status caddy
    sudo journalctl -u caddy -n 100 --no-pager
    curl -fsS http://127.0.0.1:3000/health
    curl -fsS https://35.208.151.239.nip.io/health

Do not run test messages containing real corporate data.

## Security boundary

TLS protects both transport hops. The Host and Android also use the TTP1 end-to-end encrypted envelope described in the root RELAY_PROTOCOL.md. The Relay checks routing metadata only and forwards the envelope without decrypting it.

The company must approve routing corporate Teams data through this personal Google Cloud project before any real messages are allowed. Use synthetic data until approval is recorded.
