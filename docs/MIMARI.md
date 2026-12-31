# Mimari

```
HomeGuard.Desktop (WPF, MVVM)
        │
HomeGuard.Runtime ── bileşen kökü; bütün servisleri kurar ve kapatır
        │
        ├─ DeviceRegistry      cihaz kimliği, birleştirme, geçmiş
        ├─ NetworkDiscovery    ARP, ICMP, mDNS, SSDP, NetBIOS, TCP
        ├─ NetworkMonitoring   ölçüm, kesinti, varlık, hız testi, Wi-Fi
        ├─ SmartHome           komut → onay akışı, demo evi
        │    └─ HomeAssistant · Mqtt · DeviceAdapters (Hue, Shelly, ESPHome)
        ├─ Onvif               kamera arama, canlı yayın adresi, olay, kayıt
        ├─ RouterIntegrations  UPnP IGD (okuma), OpenWrt ubus
        ├─ Automation · Scheduler · Notifications · Security · Reporting
        └─ Storage             SQLite, geçişler, yedek, DPAPI kasası
HomeGuard.Core                 ortak modeller ve sözleşmeler
```

## Öne çıkan kararlar
- **Kimlik MAC'tir, IP değil.** IP değişince cihaz aynı kalır. MAC yoksa kayıt "kesin değil" diye işaretlenir.
- **Komut, onayla biter.** Sonuç üç türlüdür: onaylandı, yanıt alınamadı, başarısız.
- **Sürücü sözleşmesi:** Yeni bir sistem `ISmartIntegration` uygulanarak eklenir; arayüz değişmez.
- **Metin anahtarı Türkçedir.** İngilizce karşılıklar `src/HomeGuard.Core/Resources/en.json` dosyasındadır.
- **Arayüz şablonları** `Views/*.view` dosyalarında kısaltmalı yazılır; `tools/xaml.py` bunlardan `.xaml` üretir. Üretilen dosyalar depodadır, derlemek için Python gerekmez.
- **Veri klasörü:** `%LOCALAPPDATA%\HomeGuard`; taşınabilir sürümde `Veri` klasörü.
