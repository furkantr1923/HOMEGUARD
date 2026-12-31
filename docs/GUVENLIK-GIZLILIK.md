# Güvenlik ve gizlilik

- **Kapsam:** Yalnızca özel IP aralıkları, bilgisayarın bağlı olduğu alt ağ ve kullanıcının onayladığı aralık taranır.
- **Yapılmayanlar:** Parola deneme, açık istismarı, gizli tarama, cihazlara izinsiz erişim yoktur.
- **Sırlar:** DPAPI ile Windows hesabına bağlı şifrelenir. Başka bilgisayara taşınan yedekte parolaların yeniden girilmesi gerekir.
- **Günlük:** Parola, belirteç ve adres içindeki kimlik bilgileri maskelenir.
- **TLS:** Doğrulama kapatılmaz; bilinmeyen sertifika yalnızca parmak izi onayıyla kabul edilir ve sabitlenir.
- **Kamera:** Kullanıcı yetki beyanı ister. Kayıt elle başlatılır, ekranda görünür, ses varsayılan kapalıdır.
- **Riskli komutlar:** Kilit açma ve kapı açma ayrıca onay ister; otomasyonda da açık izin gerekir.
- **Telemetri yoktur.**

Güvenlik puanı yalnızca ölçülebilen maddelerden hesaplanır: `alınan ağırlık ÷ değerlendirilen ağırlık × 100`. Bir garanti değildir.
