# Qoder görevi: TeamToPhone güvenli bağlantı denetimi ve geliştirme planı

İlgili depolar:
- Host (Windows): https://github.com/dincer552/teamstophone-host
- Android: https://github.com/dincer552/teamtophone-apk

## Amaç
Şirket bilgisayarında oturum açılmış Microsoft Teams'in yerel önbelleğini salt okunur okuyup kullanıcının Android telefonunda görüntülemek. İlk tercih doğrudan bağlantıdır. Farklı ağlardan erişim ancak kurumun BT/veri güvenliği onayı varsa ayrıca tasarlanacaktır.

## İlk iş: yalnızca denetim
Bu dosyayı okuduktan sonra önce iki depoyu da incele. Henüz kodu, sürümleri, firewall kurallarını veya çalışma biçimini değiştirme. Gerçek Teams mesajlarını, token'ları, çerezleri, kullanıcı kimliklerini veya şirket verisini rapora kopyalama.

Raporla:
1. Host'un Teams IndexedDB/LevelDB yolunu bulma, dosyaları okuma ve yenileme davranışı.
2. /api/ping, /api/state, /api/messages uçları, token kontrolü ve hata/log davranışı.
3. Android'in URL/token saklama, HTTP bağlantısı, WebView ve hata yönetimi davranışı.
4. Bilgisayar ve telefon aynı ağdayken ping/state/messages uçları için test planı ve sonuçları. Test verisi mümkünse sentetik olsun.
5. Host'un tüm ağ arayüzlerinde dinlemesi, HTTP'nin şifresiz olması, token'ın URL query içinde taşınması ve access.log riskleri.
6. Kurumsal ağ kısıtları: VLAN, istemci izolasyonu, inbound firewall ve VPN ihtimallerini birbirinden ayır. Kurum politikalarını aşmaya çalışma.

## Tasarım hedefleri

### Aşama 1 — Yerel ağda doğrudan bağlantı
- Host yalnızca kullanıcının açıkça seçtiği ağ arayüzünde dinleyebilmeli; varsayılan olarak loopback veya güvenilir özel ağ ile sınırlı olmalı.
- HTTP yerine TLS kullanılmalı. Sertifika doğrulaması Android'de güvenli biçimde yapılmalı; tüm sertifikaları kabul eden TrustManager veya hostname verifier kesinlikle eklenmemeli.
- Token güçlendirilmeli ve URL query yerine mümkünse Authorization header ile taşınmalı. Loglarda token, mesaj gövdesi veya hassas query yazılmamalı.
- Host salt okunur kalmalı. Teams önbelleğine hiçbir yazma/silme yapılmamalı.
- Değişiklikler geriye dönük uyumluluk ve migration planıyla sunulmalı.

### Aşama 2 — Ayrı ağlar için relay (henüz uygulama)
Yalnızca kurumun açık onayı alındıktan sonra tasarla. Host dışarıya doğru TLS bağlantısı kurmalı; şirket bilgisayarında internete açık inbound port açılmamalı. Relay mesajları kalıcı depolamamalı. Mümkünse içerik host ile telefon arasında uçtan uca şifrelenmeli; relay yalnızca şifreli paketleri taşımalı. Kimlik doğrulama, cihaz eşleştirme, iptal, rate limit ve denetim kaydı tasarlanmalı. Kurumsal veriyi kişisel Azure/başka bir sunucuya göndermeden önce açık onay şart.

## Kabul kriterleri
- Aynı ağda Android'den host'a bağlanma ve sohbet listesini/mesajları görüntüleme doğrulanır.
- Yanlış token reddedilir; token loglarda görünmez.
- TLS sertifika doğrulaması gerçek ve sıkı biçimde yapılır.
- Host kapandığında Android anlaşılır hata gösterir.
- Teams önbelleği salt okunur kalır.
- Otomatik testler ve manuel test adımları raporlanır.
- Her dosya değişikliği, gerekçesi ve geri alma adımı açıklanır.

## Çalışma kuralı
Önce denetim raporunu ve mimari öneriyi hazırla. Kullanıcı onayı olmadan kod değişikliği, commit, push, release, sunucu kurulumu veya veri aktarımı yapma. Gerçek şirket mesajlarını test çıktısına koyma.
