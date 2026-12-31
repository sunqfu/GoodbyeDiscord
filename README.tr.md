<div align="center">

<img src="GoodbyeDiscord/Resources/logo.png" alt="Goodbye Discord Logo" width="128" />

# Goodbye Discord

**Discord ve kısıtlamasız web erişimi için optimize edilmiş, hafif ve güvenlik odaklı Windows DPI bypass istemcisi.**

`v2.1.4` &nbsp;·&nbsp; `.NET 10` &nbsp;·&nbsp; `Windows x64` &nbsp;·&nbsp; `10 Dil` &nbsp;·&nbsp; [`MIT Lisansı`](LICENSE)

<br />

[English](README.md) &nbsp;&nbsp;|&nbsp;&nbsp; **[Türkçe](README.tr.md)**

</div>

## Önizleme ve Ekran Görüntüleri

<p align="center">
  <img src="assets/screenshots/demo-tr.gif" alt="Goodbye Discord canlı önizleme (Ana Ekran ve Ayarlar)" width="240" />
  &nbsp;
  <img src="assets/screenshots/connected-tr.png" alt="Bağlı durumu" width="240" />
  &nbsp;
  <img src="assets/screenshots/settings-tr.png" alt="Ayarlar paneli" width="240" />
</p>

## Öne Çıkan Özellikler

| Özellik | Açıklama |
| :--- | :--- |
| **Modern Windows Arayüzü** | `.NET 10` (WPF + WinForms), yüksek DPI uyumlu (`PerMonitorV2`), sistem tepsisine küçültme ve global kısayol (`Ctrl+Alt+G`). |
| **Profiller, Tarayıcı ve Çoklu Motor** | ISS uyumlu hazır profiller, bölge duyarlı `ProfileFinder`, özel profil içe/dışa aktarma ve opsiyonel Zapret (`winws.exe`) UDP/Ses desteği. |
| **Discord Sağlık & WinDivert Onarım** | Canlı TLS + Discord Ses/UDP (STUN) + DoH DNS zehirlenme kontrolü, tek tık WinDivert sürücü onarımı ve anonimleştirilmiş tanılama çıktısı. |
| **Ağ ve VPN Farkındalığı** | Ağ bazlı en iyi profil hafızası, VPN aktifken otomatik duraklatma (WireGuard, WARP, OpenVPN, Tailscale) ve CLI komutları (`--connect`, `--disconnect`, `--toggle`, `--profile`). |
| **Güvenlik Sertleştirmeleri** | İkili dosya bütünlük kontrolü (`BinaryIntegrityService`), alt süreç yalıtımı (`JobObject`), sıkı girdi doğrulama (`InputValidator`) ve güvenli `.gdrollback` geri alma. |
| **10 Yerleşik Dil** | %100 anahtar eşliğiyle `tr-TR`, `en-US`, `de-DE`, `el-GR`, `es-ES`, `fr-FR`, `pt-PT`, `ru-RU`, `zh-CN`, `zh-TW`. |

## Hızlı Başlangıç

1. Release sayfasından uygun sürümü seçin:
   - Standart kurulum için `GoodbyeDiscord-v2.1.4-Setup-win-x64.exe`
   - Klasör içinde kullanılabilen sürüm için `GoodbyeDiscord-v2.1.4-Portable-win-x64.zip`
2. *(İsteğe bağlı)* PowerShell ile dosyanın SHA-256 özetini doğrulayın:
   ```powershell
   Get-FileHash .\GoodbyeDiscord-v2.1.4-Setup-win-x64.exe -Algorithm SHA256
   ```
   Sonucu release sayfasındaki `SHA256SUMS.txt` dosyasındaki ilgili satırla karşılaştırın.
3. Arşivin tamamını bir klasöre çıkartın.
   > [!IMPORTANT]
   > `essentials\` klasörünü `GoodbyeDiscord.exe` ile aynı dizinde tutun — **WinDivert** sürücüsü ve `goodbyedpi.exe` diskten yüklenmek zorundadır.
4. **`GoodbyeDiscord.exe`** dosyasını çalıştırın, uygun preset'i seçin ve başlatın.

> [!NOTE]
> Paket **self-contained** olarak derlendiği için ayrıca .NET Runtime kurmanıza gerek yoktur.

> [!NOTE]
> En güncel sürüm **v2.1.4**'tür. `main` dalında bu sürümün kaynak kodu bulunur; sürümlere ait kaynak anlık görüntüleri GitHub tag'lerinde ve Releases bölümünde kalır.

> [!IMPORTANT]
> Mevcut v2.1.1 ve v2.1.2 kurulumları, yeniden yayımlanan paketlerden birini veya v2.1.3'ü elle kurana kadar güncellemeleri bulamaz. Yeniden yayımlanan paketlerde güncelleme beslemesi açıktır. v2.1.3'te **Güncellemeleri otomatik indir** seçeneğini açarsanız uygulama başlangıçta ve altı saatte bir güncellemeleri kontrol edip indirir; kurulum için yine onay gerekir.

## Kaynaktan Derleme

**Gereksinimler:** Windows (x64) ve **.NET 10 SDK**.

```powershell
cd GoodbyeDiscord
.\publish.ps1
```

Bu komut self-contained uygulamayı, portable ZIP'i, setup EXE'yi ve `SHA256SUMS.txt` dosyasını `GoodbyeDiscord\publish\` altında üretir. Mevcut geliştirme kaynak kodu v2.1.4 paketleri oluşturur.

<details>
<summary><strong>Uygulama İçi Otomatik Güncellemeyi Etkinleştirme</strong></summary>

Bu depo `sunqfu/GoodbyeDiscord` releases akışından güncelleme kontrol edecek şekilde yapılandırılmıştır. Bir fork için kendi release akışınızı kullanmak üzere `GoodbyeDiscord/Services/UpdateService.cs` içindeki `ReleasesUrl` değerini değiştirin:

1. `GoodbyeDiscord/Services/UpdateService.cs` içindeki `ReleasesUrl` satırını güncelleyin:
   ```csharp
   private const string ReleasesUrl = "https://api.github.com/repos/<kullanici>/<repo>/releases?per_page=30";
   ```
2. `.\publish.ps1` ile uygulamayı yeniden derleyin.
3. GitHub Releases dosya adlarını şu kalıplarda tutun:
   ```text
   GoodbyeDiscord-vX.Y.Z-Portable-win-x64.zip
   GoodbyeDiscord-vX.Y.Z-Setup-win-x64.exe
   ```

</details>

## Proje Yapısı

```text
GoodbyeDiscord/
  GoodbyeDiscord/                Ana WPF + WinForms uygulaması
    Controls/ & Converters/      Özel arayüz bileşenleri ve dönüştürücüler
    Models/ & ViewModels/        Veri modelleri ve MVVM view model'leri
    Services/                    DPI servisi, bütünlük kontrolü, güncelleyici, preset, dil
    Resources/                   Uygulama teması ve logo
    essentials/goodbyedpi/       goodbyedpi.exe, WinDivert sürücüleri ve üçüncü parti lisanslar
    local/                       10 adet JSON dil dosyası
    publish.ps1                  Release paketleme betiği
  GoodbyeDiscord.Tests/          Otomatik test projesi
  LICENSE                        MIT Lisansı + üçüncü parti bildirimler
  README.md                      İngilizce dokümantasyon
  README.tr.md                   Türkçe dokümantasyon
```

## Teşekkürler ve Lisans

Geliştirici: **sunqfu**

Bu proje **GoodbyeDPI (ValdikSS)** temel alınarak geliştirilmiştir ve [MIT Lisansı](LICENSE) ile lisanslanmıştır.

Paketle birlikte gelen üçüncü parti bileşenlerin (`GoodbyeDPI`, `WinDivert`, `uthash`, `getline`) lisans metinleri [`GoodbyeDiscord/essentials/goodbyedpi/licenses/`](GoodbyeDiscord/essentials/goodbyedpi/licenses/) dizininde yer almaktadır.
