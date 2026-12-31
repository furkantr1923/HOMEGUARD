<p align="center"><img src="assets/logo.png" width="96" alt="HomeGuard"></p>
<h1 align="center">HomeGuard</h1>
<p align="center">Akıllı ev, yerel ağ yönetimi ve cihaz güvenliği merkezi · Windows 10/11 · Türkçe</p>

HomeGuard, evdeki ağı ve akıllı cihazları tek pencerede toplar: ağda kimlerin olduğunu bulur, bağlantıyı ölçer, ışık ve prizleri yönetir, kameraları gösterir, kurallarla otomatikleştirir. Her şey bilgisayarınızda çalışır; bulut hesabı ve telemetri yoktur.

![Genel bakış](screenshots/genel-bakis.png)

> **Dürüstlük ilkesi:** Bir cihazı ağda *görmek*, onu *izlemek* ve *kontrol etmek* farklı şeylerdir. HomeGuard bu üçünü ayrı gösterir. Bir komut, ancak cihaz yeni durumunu bildirdiğinde "onaylandı" sayılır.

## Özellikler

| Alan | Neler var |
|---|---|
| Evim | Kat ve oda düzeni, sürükle bırak, oda komutları, ışığı açık odanın parladığı ev kesiti |
| Ağ | Keşif, cihaz kimliği (MAC öncelikli), üretici ve tür tahmini, ağ haritası, elle ekleme, birleştirme |
| İzleme | Ping, gecikme, paket kaybı, DNS, HTTP/TCP hedefleri, kesinti geçmişi, hız testi, Wi-Fi bilgisi |
| Akıllı ev | Işık, priz, perde, termostat, fan, medya, kilit, sensör; gruplar |
| Kamera | ONVIF arama, RTSP canlı görüntü, isteğe bağlı kayıt, hareket olayları, karttaki kayıtlar |
| Otomasyon | Tetikleyici → koşul (VE/VEYA) → eylem; döngü koruması, riskli eylem onayı, geçmiş |
| Güvenlik | Açık formüllü puan, her maddede gerekçe ve öneri |
| Kayıt | Bildirim merkezi, 11 rapor (PDF/CSV), otomatik yedek, geri yükleme |

## Ekran görüntüleri
Görüntülerdeki cihazlar **demo evinden** ya da **simülatörlerden** gelir; gerçek bir ev değildir.

| | |
|---|---|
| ![Evim](screenshots/evim.png) | ![Akıllı ev](screenshots/akilli-ev.png) |
| ![Keşif](screenshots/ag-kesfi.png) | ![Güvenlik](screenshots/guvenlik.png) |
| ![Kamera](screenshots/kamera.png) | ![Açık tema](screenshots/acik-tema.png) |

## Kurulum
1. `HomeGuard-Setup.exe` dosyasını çalıştırın, klasörü seçin ve ilerleyin. Yönetici izni gerekmez.
2. Ya da taşınabilir klasörü açıp `HomeGuard.exe` dosyasını çalıştırın; veriler aynı klasörde kalır.

.NET ve görüntü motoru paketin içindedir. Kurulum dosyası dijital imzalı olmadığından SmartScreen uyarısı çıkabilir. Kaldırma sırasında verileriniz siz istemedikçe silinmez.

## İlk kullanım
1. Evinizi oluşturun ya da **demo evini** deneyin.
2. **Ağ keşfi** sayfasında ağınızı seçip onay verin ve tarayın.
3. **Entegrasyonlar** sayfasından cihazlarınızı bağlayın.
4. Cihazları odalara sürükleyin, ilk otomasyonunuzu kurun.

## Desteklenen sistemler ve protokoller
Home Assistant (WebSocket/REST) · MQTT 3.1.1/5 (Zigbee2MQTT ve Tasmota şablonları) · Philips Hue Bridge (CLIP v2) · Shelly Gen1/Gen2+ · ESPHome web_server · ONVIF ve RTSP · UPnP IGD (yalnızca okuma) · OpenWrt ubus

Tuya, Xiaomi, Tapo, SmartThings gibi buluta bağlı markalar doğrudan değil, **Home Assistant üzerinden** çalışır. Ayrıntı: [Entegrasyon rehberi](docs/ENTEGRASYONLAR.md)

## Güvenlik ve gizlilik
- Parola ve belirteçler Windows DPAPI ile şifrelenir; günlüklere yazılmaz.
- Kendi imzalı sertifikalar yalnızca parmak izini onaylarsanız kabul edilir; TLS doğrulaması kapatılmaz.
- Yalnızca özel IP aralığı, bağlı olunan ağ ve açık onay ile taranır. Parola denenmez.
- Kamera kaydı kendiliğinden başlamaz; ses varsayılan olarak kapalıdır.
- Dışarı giden bağlantılar: 1.1.1.1 ve 9.9.9.9 denetimi, example.com DNS sorgusu, siz onaylarsanız Cloudflare hız testi ve kendi SMTP hesabınız.

Ayrıntı: [Güvenlik ve gizlilik](docs/GUVENLIK-GIZLILIK.md)

## Geliştirme
```
dotnet build HomeGuard.slnx
dotnet run --project tests/HomeGuard.Tests
dotnet publish src/HomeGuard.Desktop -c Release -r win-x64 --self-contained -o artifacts/app
iscc installer/HomeGuard.iss
```
.NET 10 SDK gerekir. Mimari: [docs/MIMARI.md](docs/MIMARI.md) · Test sonuçları: [docs/TESTLER.md](docs/TESTLER.md) · Bağımlılıklar: [UCUNCU-TARAF.md](UCUNCU-TARAF.md)

## Bilinen sınırlamalar
- Bu sürüm **gerçek akıllı ev donanımıyla ve gerçek bir Windows kurulumuyla henüz sınanmadı**; protokol testleri simülatörlerle, uygulama denemeleri Wine üzerinde yapıldı.
- Router'ların çoğu yalnızca temel bilgi verir. Yönetim işlemleri (Wi-Fi aç/kapat, yeniden başlatma) yalnızca OpenWrt'de vardır.
- Hangi cihazın hangi kabloya bağlı olduğu yerel ağdan öğrenilemez; harita oda düzenini gösterir.
- RTSPS ve kameranın gizlilik maskesini uygulamadan değiştirme desteklenmez.
- İngilizce arayüz ana ekranları kapsar; bazı ayrıntılı iletiler Türkçe kalır.
- Bilgisayar kapalıyken izleme ve otomasyon çalışmaz.

## Lisans
© 2026 Furkan Baykal. **Tüm hakları saklıdır.** Kod yalnızca inceleme ve portfolyo amacıyla görünürdür; izinsiz kullanılamaz, kopyalanamaz ve dağıtılamaz. Bkz. [LICENSE](LICENSE)
