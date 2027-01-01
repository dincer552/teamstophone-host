# Qoder görev talimatı — TeamToPhone Windows Host geçişi

Bu görev yalnızca şirket bilgisayarındaki Windows Host uygulaması içindir. Google Cloud VM, Cloudflare hesabı, DNS, firewall, SSH, Cloud NAT veya Relay sunucusunda işlem yapma. VM/Cloudflare yönetimi ayrı olarak ChatGPT tarafındadır.

## Hedef mimari

- Windows Host: Microsoft Teams'in yerel WebView2 IndexedDB önbelleğini salt okunur okur.
- Host dışarıya doğru TLS doğrulamalı WebSocket açar:
  `wss://teamtophone-relay.dinceryuksek.com/v1/host`
- Cloudflare Tunnel, public IPv4 olmadan bu trafiği Google VM'deki `127.0.0.1:3000` Relay servisine taşır.
- Android uygulaması aynı Relay'e `/v1/device` yoluyla bağlanır.
- Host/Android uygulama verisini TTP1 AES-256-CBC + HMAC-SHA256 ile uçtan uca şifreler. Relay içerik depolamaz.

## Qoder'ın görevi

1. `https://github.com/dincer552/teamstophone-host` deposunun en güncel `main` dalını al.
2. `build-desktop.bat` ile Host'u derle. Derleme hatası varsa çözüm için önce hatayı raporla; kaynak kodu değiştirmek gerekiyorsa değişikliği ayrı commit/PR ile yap.
3. Alternatif olarak GitHub Actions'ın `TeamToPhone-Host` artifact'ını kullan.
4. Güncel `TeamToPhone.exe` dosyasını aynı Windows kullanıcısı altında çalıştır.
5. Mevcut `%LOCALAPPDATA%\TeamToPhone\config.ini` dosyasını, DPAPI ile şifreli credential/pair secret'ları veya Teams önbelleğini silme, taşıma ya da sıfırlama.
6. Eski tam Relay adresi `wss://35.208.151.239.nip.io` kayıtlıysa yeni Host sürümü bunu otomatik olarak `wss://teamtophone-relay.dinceryuksek.com` adresine geçirir. Host ID, host credential ve pair ID/secret aynı kalmalıdır.
7. Host arayüzünde Relay'in bağlandığını ve Host kimlik doğrulamasının tamamlandığını doğrula. Secret, token veya gerçek Teams mesajlarını terminale/loga yazdırma.
8. Host'ta üretilen yeni TTP1 telefon eşleştirme davetini yalnızca sahibinin telefonuna güvenli kanaldan aktar. Davet parola gibi gizlidir; ekran görüntüsü, issue veya loga ekleme.
9. Android APK, kaydedilmiş eski `35.208.151.239.nip.io` hostname'li daveti otomatik yeni domaine dönüştürebilir. APK güncellendikten sonra uygulamayı açıp bağlantı durumunu kontrol et. Gerekmedikçe yeni pairing secret üretme.

## Yasak / sınırlar

- Şirket bilgisayarında inbound port açma, Windows Firewall kuralı ekleme veya VPN/kurum kısıtlarını aşma.
- Teams önbelleğine yazma/silme yapma; Teams'e mesaj gönderme.
- Token, cookie, credential, pairing secret veya gerçek şirket mesajlarını toplama/raporlama.
- Şirket verisini kişisel Google Cloud projesine göndermeden önce BT/veri güvenliği onayı gerektiğini unutma. Onay yoksa yalnızca sentetik test yap; gerçek şirket içeriği aktarma.
- Google VM'ye, Cloudflare'e veya DNS'e bağlanmaya çalışma.

## Kabul kriterleri

- Host yalnızca outbound WSS bağlantısı kurar; şirkette internetten erişilebilen listener yoktur.
- Relay hostname'i `teamtophone-relay.dinceryuksek.com` olur.
- Host credential, Host ID ve pairing secret korunur; enrollment yeniden yapılmaz.
- TLS sertifika/hostname doğrulaması açık kalır; trust-all callback eklenmez.
- Relay bağlantı, reconnect ve Host resume başarılı olur.
- Gerçek Teams mesajı veya gizli kimlik bilgileri test raporunda bulunmaz.
