# Entegrasyon rehberi

| Sistem | Gerekenler | Not |
|---|---|---|
| Home Assistant | Adres ve uzun ömürlü erişim belirteci (Profil → Güvenlik) | Tuya, Xiaomi, Tapo gibi markalar için önerilen yol |
| MQTT | Sunucu adresi, varsa kullanıcı ve parola | Cihazın durum ve komut topic'lerini siz tanımlarsınız; Zigbee2MQTT ve Tasmota şablonu hazırdır |
| Philips Hue | Bridge v2 adresi | Bağlan'dan önce köprünün düğmesine basın; sertifika parmak izini onaylayın |
| Shelly | Cihaz IP'si, varsa parola | Gen1 ve Gen2+ |
| ESPHome | Cihaz adresi | YAML'da `web_server` açık olmalı |
| ONVIF / RTSP kamera | Kamera adresi ve kamera kullanıcısı | Kameranın arayüzünde ONVIF'i açın; yalnızca izleme yetkili ayrı bir kullanıcı önerilir |
| OpenWrt | Router adresi ve hesabı | `uhttpd-mod-ubus` ve `rpcd` paketleri gerekir |
| UPnP IGD | Router'da UPnP açık olmalı | Yalnızca okunur; HomeGuard port yönlendirmesi eklemez |

## Sorun giderme
- **"Bağlantıyı reddetti":** Adres doğru, port ya da servis kapalı.
- **"Sertifika onayı bekleniyor":** Parmak izini cihazınkiyle karşılaştırıp onaylayın.
- **Komut "yanıt alınamadı":** Komut gitti, cihaz yeni durumunu bildirmedi; cihazı elle denetleyin.
