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


## Ek görev: Qoder benzeri masaüstü–telefon–sunucu mimarisi ve Azure VM değerlendirmesi

Kullanıcının gözlemi: Qoder masaüstü uygulaması ve telefon uygulaması aynı hesaba bağlı şekilde çalışabiliyor; masaüstünde üretilen çıktılar telefonda da görülebiliyor. Biz de TeamToPhone için benzer bir eşitleme/relay mimarisi kurmak istiyoruz. Bunun Qoder'ın gerçek iç mimarisi olduğu varsayılmamalı; yalnızca gözlemlenebilir davranıştan hareketle olası mimariler karşılaştırılmalı.

### İncelenecek sorular
1. Qoder'ın kamuya açık dokümantasyonunda veya kullanıcıya açık ayarlarında masaüstü ve mobil arasında senkronizasyonun nasıl açıklandığını araştır. Kaynak göster; doğrulanamayan iç mimariyi gerçekmiş gibi sunma.
2. Kullanıcının kendi Windows bilgisayarında Qoder masaüstü uygulaması çalışırken hangi yerel TCP portlarının dinlendiğini, hangi süreçlerin bu portlara sahip olduğunu salt okunur şekilde envanterle. Yalnızca port numarası, bind adresi, süreç adı/PID ve bağlantı yönü gibi teknik metaveriyi raporla.
3. Qoder'ın yerel portu varsa bunun belgelenmiş/resmî bir API olup olmadığını ayırt et. Yalnızca resmî veya kullanıcı tarafından yetkilendirilmiş arayüzleri değerlendir. Kimlik doğrulamayı atlatma, TLS trafiğini çözme, token/çerez/session ele geçirme, özel protokolü tersine mühendislikle kopyalama veya Qoder servisinden içerik çekme yapma.
4. Bizim TeamToPhone host uygulamamızın 5088 (veya dinamik seçilen) portundaki mevcut API'sinin hangi güvenli ve sınırlı bilgileri sunduğunu belirle: ping, host durumu, sohbet listesi ve mesaj uçları. Gerçek mesajları rapora dahil etme. Bu portu Qoder portuyla karıştırma.
5. Azure VM'miz (kullanıcının mevcut VM'i) relay için kullanılabilir mi? Kaynak tüketimi, ağ erişimi, güvenlik, bakım, TLS, kimlik doğrulama ve olası maliyetleri değerlendir. VM'nin mevcut servisleriyle port çakışması ve kaynak sınırlarını salt okunur kontrol et; servis durdurma/yeniden başlatma veya kurulum yapma.
6. Üç mimariyi karşılaştır:
   - A: Aynı LAN'da doğrudan host → telefon.
   - B: Host → Azure VM'ye dışarı yönlü TLS/WebSocket bağlantısı; telefon → VM'ye TLS bağlantısı; VM yalnızca eşleştirilmiş oturumlar arasında relay.
   - C: VM'de mesajları depolayan merkezi sunucu.
   Tercih olarak B'yi değerlendir; ancak şirket Teams verisinin kişisel Azure VM'ye aktarılması için kurum BT/veri güvenliği onayı gerektiğini açıkça belirt. Onay yoksa A ile sınırlı kal.
7. Relay için önerilen protokolü tarif et: cihaz eşleştirme ve iptal, kısa ömürlü erişim belirteci, host tarafından başlatılan outbound bağlantı, TLS doğrulaması, mümkünse host-telefon uçtan uca şifreleme, replay koruması, rate limit, minimum metadata ve içerik loglamama. Mesajları VM diskine/veritabanına yazma.
8. Host'un yerel portundan veya Azure VM'deki bir porttan bilgi alınabilecekse hangi endpoint, kimlik doğrulama ve veri kapsamıyla alınacağını açıkla. Yetkisiz port taraması veya üçüncü taraf uygulama verisi toplama yapma.

### Rapor formatı
- Doğrulanan bulgular / kaynaklar
- Henüz doğrulanamayan varsayımlar
- Yerel port envanteri (hassas içerik olmadan)
- Azure VM uygunluk tablosu
- A/B/C mimari karşılaştırması
- Önerilen veri akışı ve güvenlik sınırları
- Uygulama adımları ve test planı
- Kurum onayı gerektiren noktalar

### Ek çalışma kısıtı
Bu ek görev de yalnızca denetim ve tasarım içindir. Kullanıcı açıkça onaylamadan kod, firewall, Azure VM, DNS, TLS sertifikası, servis, port veya GitHub release değişikliği yapma. Gerçek Teams mesajlarını, kullanıcı bilgilerini, tokenları veya Qoder oturum verilerini hiçbir rapora yazma.
