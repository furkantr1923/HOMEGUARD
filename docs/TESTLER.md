# Test sonuçları — 1.0.0

**Ortam.** Otomatik testler Linux üzerinde .NET 10 ile; Windows sürümü ve kurulum **Wine** üzerinde çalıştırıldı. Gerçek Windows kurulumu, gerçek akıllı ev donanımı ve gerçek router ile **test yapılmadı**.

- Otomatik testler: **56/56 başarılı** (keşif testi sanal ağda, `HG_LAN=1` ile).
- Uçtan uca deneme (`HomeGuard.exe`, Wine, sanal ağ): başarılı.
- Demo turu: 16 sayfa, 13 iletişim penceresi, iki tema, iki dil; bağlama hatası yok.

| Madde | Durum | Nasıl sınandı |
|---|---|---|
| 1–2 Açılış, genel bakış | ✅ | Wine, öz sınama |
| 3–8 Ev, kat, oda, cihaz işlemleri | ✅ | Otomatik test |
| 9–12 Keşif, IP, MAC, sınıflandırma | ✅ simülatör | Sanal ağda gerçek ARP/ICMP/mDNS/SSDP/TCP paketleri, 11 sanal cihaz |
| 13–16 Ping, gecikme, kayıp, DNS | ✅ | Otomatik test ve Wine |
| 17–21 Bağlantı geçmişi, bildirimler | ✅ | Otomatik test |
| 22–26 Home Assistant, ampul, priz, sensör | ✅ simülatör | Otomatik test ve Wine |
| 27–30 MQTT | ✅ | Gerçek yerel broker, sanal cihaz |
| 31–32 Kamera arama ve bağlantı | ✅ simülatör | Sanal ONVIF kamera, gerçek H.264 RTSP yayını; canlı görüntü ve kayıt |
| 33 Router ekranı | ✅ simülatör | OpenWrt ve UPnP simülatörü |
| 34–37 Otomasyon, geçmiş, görevler | ✅ | Otomatik test. Windows Görev Zamanlayıcı kaydı gerçek Windows'ta sınanmadı |
| 38–43 Bildirim, rapor, yedek, sırlar | ✅ | Otomatik test ve Wine |
| 44–47 Yanlış belirteç/parola, kesinti | ✅ simülatör | Otomatik test |
| 48 Büyük liste | ✅ | 1500 cihaz |
| 49 Uzun çalışma | ⚠️ kısmen | 30 günlük veri hızlandırılmış üretildi; gerçek 30 gün çalıştırılmadı |
| 50–52 Yeniden başlatma, Türkçe, tema | ✅ | Otomatik test ve Wine |
| 53–54 Kurulum, kaldırma | ✅ Wine | Sessiz kurulum, açılış, kaldırma, verinin korunması |
| 55 Temiz Windows | ❌ yapılmadı | Temiz bir Windows kurulumu elde yoktu |
