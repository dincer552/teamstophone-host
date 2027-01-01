# TeamToPhone Host

Windows masaüstü ajanı, Microsoft Teams'in yeni istemcisindeki WebView2 IndexedDB önbelleğini salt okunur okur ve yetkilendirilmiş Android cihazlara Google Cloud Relay üzerinden veri sağlar.

## Güncel Relay adresi

- Relay taban adresi: `wss://teamtophone-relay.dinceryuksek.com`
- Host WebSocket: `wss://teamtophone-relay.dinceryuksek.com/v1/host`
- Android WebSocket: `wss://teamtophone-relay.dinceryuksek.com/v1/device`
- Sağlık kontrolü: `https://teamtophone-relay.dinceryuksek.com/health`
- Taşıma: Cloudflare Tunnel `teamtophone-google-vm`; VM'de public IPv4 veya internetten erişilebilir Host portu gerekmez.

SSH için aynı tüneldeki `gcp-ssh.dinceryuksek.com` kuralı ayrı tutulur. Relay hostname'i Cloudflare Tunnel üzerinden doğrudan `http://localhost:3000` hedefine gider; Node servisi yalnızca `127.0.0.1:3000` üzerinde dinler.

**Güvenlik:** İlk kayıt anahtarı GitHub'a, kaynak koda, README'ye veya build artifact'ına konulmaz. Anahtar yalnızca VM'deki `/etc/teamtophone-relay/relay.env` dosyasında root erişimiyle korunur. Host ilk kez kaydedilirken güvenli kanaldan alınarak uygulamadaki parola alanına girilir. Host kaydı tamamlanınca anahtar tek kullanımlık olarak geçersizleşir; kalıcı Host kimlik bilgisi Windows DPAPI ile korunur.

## Mimari

- Windows Host: Teams önbelleğini salt okunur okur ve dışarıya doğru WSS bağlantısı kurar.
- Cloudflare Tunnel: Gelen bağlantıyı public VM IP'si olmadan Relay'in loopback portuna taşır.
- Google Cloud Relay: Host ve telefon arasındaki canlı bağlantıyı yönlendirir; mesaj içeriğini veya şifreli zarfları kalıcı depolamaz.
- Android APK: Aynı WSS Relay'e bağlanır ve TTP1 cihaz eşleştirmesi yapar.

Ortak iletişim sözleşmesi: [RELAY_PROTOCOL.md](RELAY_PROTOCOL.md)

## Güvenlik ve veri kullanımı

- Şirket bilgisayarında internetten erişilebilen gelen port açılmaz.
- Host yalnızca `wss://` kullanır; varsayılan .NET TLS sertifika/hostname doğrulaması korunur.
- Enrollment ve Host kimlik bilgileri Windows DPAPI CurrentUser kapsamında korunur.
- Telefon eşleştirme sırrı Host tarafından üretilir ve Relay'ye gönderilmez.
- Uygulama verisi AES-256-CBC + HMAC-SHA256 ile uçtan uca şifrelenir. Relay yalnızca yönlendirme metaverisini ve şifreli zarfı görür.
- Teams önbelleği salt okunurdur; Host Teams'e mesaj göndermez ve önbelleğe yazmaz.
- Loglara token, eşleştirme sırrı veya mesaj içeriği yazılmaz.

**Kurum politikası:** Şirket Teams verisini kişisel Google Cloud projesine göndermeden önce şirket BT/veri güvenliği onayı alınmalıdır. Onay yoksa yalnızca sentetik test verisi kullanın; gerçek şirket mesajlarını Relay üzerinden aktarmayın.

## Host kurulumu (Qoder / şirket Windows bilgisayarı)

1. Bu deponun güncel `main` sürümünü alın ve `build-desktop.bat` ile Windows Host'u derleyin (veya GitHub Actions'tan `TeamToPhone-Host` artifact'ını indirin).
2. Mevcut TeamToPhone kurulumunu kaldırmayın ve `%LOCALAPPDATA%\\TeamToPhone\\config.ini` dosyasını silmeyin.
3. Güncel EXE'yi aynı Windows kullanıcısı altında çalıştırın.
4. Eski tam Relay URL'si `wss://35.208.151.239.nip.io` olarak kayıtlıysa Host bunu otomatik olarak yeni hostname'e geçirir. Host ID, DPAPI credential ve pairing secret korunur.
5. Durum alanında Relay bağlantısının ve Host doğrulamasının tamamlandığını kontrol edin.
6. Android tarafına yeni Host'un ürettiği TTP1 davetini aktarın. Eski daveti kullanan yeni APK da eski hostname'i otomatik dönüştürür.

Qoder yalnızca şirket bilgisayarındaki Windows Host dosyalarını derleme/çalıştırma ve yerel teşhis için kullanır. Google VM, Cloudflare, DNS, firewall veya Relay servisine Qoder üzerinden müdahale etmeyin.

## Yapılandırma ve veri kaynağı

Yapılandırma: `%LOCALAPPDATA%\\TeamToPhone\\config.ini`

Relay URL ve Host/pair kimlikleri saklanır. Enrollment token, Host credential ve pair secret DPAPI ile şifreli tutulur. Bu bilgiler aynı Windows kullanıcı hesabına bağlıdır; başka hesaba taşınırsa yeniden kayıt/eşleştirme gerekir.

Teams cache source:
`%LOCALAPPDATA%\\Packages\\MSTeams_8wekyb3d8bbwe\\LocalCache\\Microsoft\\MSTeams\\EBWebView\\WV2Profile_*\\IndexedDB\\https_teams.microsoft.com_0.indexeddb.leveldb`

- `TeamsStore.cs`: önbelleği salt okunur işler.
- `RelayClient.cs`: outbound WSS, yeniden bağlanma, Host kaydı ve E2E aktarım.
- `RelayCrypto.cs`: TTP1 proof ve AES-256-CBC + HMAC-SHA256.
- `HttpServer.cs`: eski LAN API yardımcıları; yeni Relay modunda yerel HTTP listener başlatılmaz.

## Derleme ve doğrulama

Windows üzerinde: `build-desktop.bat`

GitHub Actions Windows runner'da Host'u derler, sentetik şifreleme testlerini çalıştırır ve `TeamToPhone-Host` artifact'ı üretir.
