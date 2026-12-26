# Yeelight Kontrol

Yeelight ve Yeelight yapımı Xiaomi Mi akıllı ampuller için sade, reklamsız kontrol uygulamaları: **Android** ve **Windows** paneli. Ampulle doğrudan yerel ağ üzerinden konuşur; bulut hesabı, Mi Home uygulaması ya da "LAN kontrolü" ayarı gerekmez.

> Yeelight veya Xiaomi'nin resmi uygulaması değildir; bu şirketlerle bir bağlantısı yoktur.

<p align="center">
  <img src="ekran/android_01_beyaz.png" width="200" alt="Beyaz ışık ve renk sıcaklığı">
  <img src="ekran/android_02_renk.png" width="200" alt="Renk tekerleği">
  <img src="ekran/android_03_sahne.png" width="200" alt="Sahneler">
  <img src="ekran/android_04_muzik.png" width="200" alt="Müzik modu">
</p>

## Özellikler

| | Android | Windows |
|---|:---:|:---:|
| Aç / kapat, parlaklık | ✓ | ✓ |
| Renk sıcaklığı ve renk tekerleği | ✓ | ✓ |
| 10 hazır sahne (Okuma, Rahat, Gece, Film, Mum, Disko, Gün doğumu…) | ✓ | ✓ |
| Ampulün kendi zamanlayıcısı (şu kadar dakika sonra kapan) | ✓ | ✓ |
| Müzik modu: ışık sese göre yanıp söner | mikrofondan | bilgisayarın sesinden |
| Ekran modu: ışık ekranın baskın rengini alır | — | ✓ |
| Hızlı Ayarlar kutucuğu ile tek dokunuşla aç/kapat | ✓ | — |
| Bildirim alanında (tepside) çalışır, istenirse Windows açılışında başlar | — | ✓ |

## Hangi ampuller

Model kimliği `yeelink.light` ile başlayan ampuller desteklenir: Yeelight ampuller ve Yeelight'ın Xiaomi için ürettiği Mi markalı ampuller. Farklı kimlikli Xiaomi lambalar (ör. `mijia.light`, `philips.light`) çalışmaz.

Yalnızca **Yeelight Color5** (`yeelink.light.color5`) ile denendi; başka modellerde bazı özellikler (ör. renk) ampul desteklemiyorsa çalışmaz.

## Kurulum

Ampulle konuşmak için ampulün **token**'ı (32 karakterlik anahtar) gerekir. Token, Mi Home hesabınızdaki ampulden "token extractor" türü araçlarla alınır; uygulamaya bir kez girilir.

- **Android** (8.0 ve üstü): [Releases](../../releases) sayfasından APK'yı indirip kurun. Token, telefonun Keystore'unda şifreli saklanır.
- **Windows**: Releases'taki `Yeelight-Color5.exe`'yi çalıştırın (kurulum gerekmez, .NET Framework 4 Windows'ta hazırdır). Token, Windows'un kullanıcıya özel şifrelemesiyle (DPAPI) saklanır.

Ampul ve cihaz aynı ağda olmalıdır. Ampul ağda kendiliğinden bulunur; bulunamazsa IP adresi elle girilebilir.

## Derleme

**Android** (JDK 17+):

```sh
cd Android
./gradlew :app:testDebugUnitTest :app:assembleRelease
```

**Windows**: `work\Derle.cmd` önce testleri çalıştırır, geçerse `work\Yeelight-Color5.exe`'yi üretir. Windows'taki .NET Framework derleyicisini (`csc`) kullanır; ek kurulum gerekmez.

## Lisans

[MIT](LICENSE).
