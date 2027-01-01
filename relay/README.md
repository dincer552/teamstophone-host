# TeamToPhone Cloudflare Tunnel Relay

Google Cloud VM'de çalışan Relay servisi. Public IPv4 gerektirmez.

## Public uçlar

- Health: `https://teamtophone-relay.dinceryuksek.com/health`
- Host: `wss://teamtophone-relay.dinceryuksek.com/v1/host`
- Android: `wss://teamtophone-relay.dinceryuksek.com/v1/device`

Cloudflare Tunnel `teamtophone-google-vm` remote configuration kuralları:
- `gcp-ssh.dinceryuksek.com` → `ssh://localhost:22` (DYSSH, korunmalı)
- `teamtophone-relay.dinceryuksek.com` → `http://localhost:3000`
- Son kural `http_status:404`

Relay Node listener `127.0.0.1:3000` üzerinde kalır. Cloudflare edge'de HTTPS/WSS sonlanır, cloudflared tüneli üzerinden loopback'e taşınır. TCP 3000 public firewall'a açılmaz. VM'ye external IPv4 atamak gerekmez.

## Servisler

- `teamtophone-relay.service`: Node.js Relay; restricted `teamtophone` hesabıyla çalışır.
- `cloudflared.service`: Cloudflare Tunnel connector; Cloudflare'de remote-managed ingress ayarları tutulur.
- Caddy, TeamToPhone Relay trafik yolunda kullanılmaz. Relay istekleri doğrudan cloudflared → localhost:3000 yolunu izler.

## İlk kurulum / güncelleme

Gerekli önkoşullar:
- Node.js 22.12+
- çalışan `cloudflared` systemd servisi ve Cloudflare'de yukarıdaki remote ingress yapılandırması
- Relay'in `127.0.0.1:3000` üzerinde çalışmasına uygun VM

Güncelleme:
```bash
cd relay
sudo bash install-vm.sh
```

Script mevcut `/etc/teamtophone-relay/relay.env` ve `/var/lib/teamtophone-relay/state.json` dosyalarını korur; yeni token üretmez ve mevcut Host kayıtlarını sıfırlamaz. Cloudflare Tunnel konfigürasyonunu, DNS'i veya firewall'ı değiştirmez. Caddy kurmaz ya da yeniden başlatmaz.

## Runtime verileri

- `/etc/teamtophone-relay/relay.env`: tek kullanımlık Host enrollment token; root-only.
- `/var/lib/teamtophone-relay/state.json`: Host ID ve salted credential hash'leri; servis hesabına özel.
- `/opt/teamtophone-relay`: Node uygulaması.
- `/etc/systemd/system/teamtophone-relay.service`: systemd servis dosyası.

Mesaj içerikleri, E2E zarflar, pairing secret veya erişim tokenları diske/loglara yazılmaz. Relay yalnızca Host ve telefonun canlı socket'lerini RAM'de tutar.

## İşletim

```bash
sudo systemctl status teamtophone-relay
sudo journalctl -u teamtophone-relay -n 100 --no-pager
sudo systemctl status cloudflared
curl -fsS http://127.0.0.1:3000/health
curl -fsS https://teamtophone-relay.dinceryuksek.com/health
```

Gerçek şirket mesajlarını kullanarak test yapmayın. Sentetik veriyle health, WSS, kayıt, eşleştirme ve şifreli round-trip testleri yapılmalıdır.

## Güvenlik sınırı

TLS, Cloudflare edge ile tünel arasındaki taşıma yolunu korur. Host ve Android ayrıca RELAY_PROTOCOL.md'deki TTP1 uçtan uca şifreli zarfı kullanır. Relay mesajları çözemez ve saklamaz.

Şirket Teams verisinin kişisel Google Cloud projesinden geçmesi için şirket BT/veri güvenliği onayı gerekir. Onay alınana kadar gerçek şirket mesajlarını Relay üzerinden aktarmayın.
