# Cihaz sürücüleri

Doğrudan konuşulan cihazlar `src/HomeGuard.DeviceAdapters` içindedir (Hue, Shelly, ESPHome). Yeni sürücü için `SmartIntegrationBase` sınıfından türetin, `IntegrationCatalog` listesine ekleyin ve `tests/HomeGuard.Simulators` içine bir simülatör yazın.
