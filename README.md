# Atmos Wallpaper

Live depth wallpapers for Windows. Atmos splits a still image into depth layers on your own computer and turns it into a wallpaper that moves with your mouse.

**[Download for Windows](https://github.com/ismailkaraabc/atmos-wallpaper/releases/latest)** · [Project page](https://yavruetre.com/proje/atmos/) · [Türkçe](#türkçe)

![A mountain photo moving with the mouse](docs/img/parallax-mountain.webp)

The clips on this page are frames drawn by the app's own renderer, not mock-ups.

| | |
|---|---|
| ![The Basket of Apples by Paul Cézanne with depth](docs/img/parallax-cezanne.webp) | ![Fruit Still Life with Two Parrots with depth](docs/img/parallax-parrots.webp) |

## What it does

- **Depth from a single image.** A depth model estimates how far every pixel is. For photos with a clear subject, a second model fills in what is hidden behind it, so the foreground can slide over a complete background.
- **Reacts to the mouse.** Near and far parts move at different speeds. You can also let the image drift on its own, add a slow Ken Burns move or a depth-of-field blur.
- **Discover.** 35 topics in 7 groups (nature, animals, architecture, night and space, transport, art, featured). Images come from Wikimedia Commons, ESA/Hubble, ESA/Webb, the Art Institute of Chicago, the Cleveland Museum of Art and SMK. Only openly licensed images are downloaded, and the author and license are shown for each one.
- **Automatic rotation.** Pick topics or use your own library, choose how often the wallpaper changes, and optionally show a different image on every screen.
- **Your own photos.** Drop in any image or watch a folder.
- **Quiet by design.** Pauses on battery or when a full-screen app is running. No account, no ads, no analytics. The AI runs locally.
- **12 languages.** English, Türkçe, Deutsch, Español, Français, Português, Italiano, Русский, 日本語, 中文, 한국어, Polski.

## Screenshots

![Studio](docs/img/studio-en.webp)

![Discover](docs/img/discover-en.webp)

## How it works

![A photo and its depth map](docs/img/depth-map.webp)

1. [Depth Anything V2 Small](https://github.com/DepthAnything/Depth-Anything-V2) produces a depth map (right, brighter is closer).
2. The depth map is turned into a motion map: objects get one constant value so they stay rigid and upright, and only the ground and receding planes keep a slope.
3. Where a near object covers something far, the image is split into two surfaces and [LaMa](https://github.com/advimman/lama) fills in the hidden background.
4. An OpenGL fragment shader draws both surfaces behind the desktop icons.
5. Optional: [Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN) sharpens small images.

The models run through ONNX Runtime in a child process of `Atmos.exe`. Nothing is uploaded.

## Install

Download `AtmosSetup-1.3.2.exe` from [Releases](https://github.com/ismailkaraabc/atmos-wallpaper/releases/latest) and run it. It installs per user (no administrator rights) into `%LOCALAPPDATA%\Programs\Atmos` and adds an uninstaller. A portable zip is there too.

The download is about 340 MB because it carries the three AI models. The files are not code-signed, so Windows SmartScreen may warn on first run ("More info" then "Run anyway"). SHA-256 sums are listed on the release page.

Requirements: Windows 10 or 11 (64-bit) and a graphics card with current drivers.

## Build from source

Atmos is plain C# compiled with the .NET Framework compiler that ships with Windows. No Visual Studio, NuGet or SDK is needed.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This writes `Atmos.exe` next to the sources. To run it you also need a `depth` folder beside the exe with `onnxruntime.dll`, `model.onnx`, `lama_fp32.onnx` and `upscale_x2.onnx`. They are too large for the repository. Copy the folder from the portable zip on the release page, or fetch the files from the projects listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt). Atmos checks each model against a SHA-256 fingerprint before using it.

`tools\build-all.ps1` builds the portable zip and the installer into `dist\`.

| File | What is in it |
|---|---|
| `Program.cs` | Entry point and command-line test modes |
| `AtmosApp.cs`, `AtmosApp.Topics.cs`, `Ui.xaml` | The WPF app |
| `GL.cs` | OpenGL renderer and the shader |
| `Live.cs` | The window that sits behind the desktop icons |
| `Depth.cs`, `Ort.cs` | Depth, layers, inpainting and upscaling through ONNX Runtime |
| `Sources.cs` | Image sources and the network allowlist |
| `Library.cs`, `Images.cs`, `Caption.cs`, `Loc.cs`, `Common.cs` | Settings, image handling, desktop caption, localization |
| `Strings.txt` | All UI text in 12 languages |
| `tools\setup\Setup.cs` | The installer and uninstaller |

Useful test modes: `--frame <photo> <depth.png> <out.png> <options>` draws one frame off screen, `--depth <in> <out>` writes a depth map, `--ui-test <page> <seconds> shot=<png>` opens a page and saves a screenshot. Set the `ATMOS_DATA` environment variable to keep test data away from your real library.

## Privacy

See [PRIVACY.md](PRIVACY.md). In short, Atmos talks only to the image sources listed above and, once a day, reads `version.json` from this repository to see whether a newer version exists; if one does, it can download the update from this repository's releases (both can be turned off).

## License

Atmos Wallpaper is free software under the [GNU General Public License v3.0](LICENSE).
Copyright © 2026 İsmail Kara.

The AI models and ONNX Runtime keep their own licenses, see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt). Downloaded images belong to their authors and stay under the license shown in the app.

Images on this page:
[Ama Dablam, Nepal](https://commons.wikimedia.org/wiki/File:Ama_Dablam,_Nepal.jpg) by Vyacheslav Argenberg, CC BY 4.0.
[The Basket of Apples](https://www.artic.edu/artworks/111436) by Paul Cézanne, c. 1893, Art Institute of Chicago, CC0.
[Fruit Still Life with Two Parrots](https://open.smk.dk/artwork/image/KMSsp207) by Balthasar van der Ast, 1623, SMK, public domain.
The screenshots show thumbnails of images from Wikimedia Commons and museum open-access collections, each credited inside the app.

---

## Türkçe

Windows için canlı derinlik duvar kâğıtları. Atmos durağan bir görseli bilgisayarında derinlik katmanlarına ayırır ve fareyle birlikte kıpırdayan bir duvar kâğıdına çevirir.

**[Windows için indir](https://github.com/ismailkaraabc/atmos-wallpaper/releases/latest)** · [Proje sayfası](https://yavruetre.com/proje/atmos/)

![Keşfet](docs/img/kesfet-tr.webp)

### Ne yapıyor

- **Tek görselden derinlik.** Bir derinlik modeli her pikselin ne kadar uzakta olduğunu kestirir. Belirgin bir öznesi olan fotoğraflarda ikinci bir model öznenin arkasında kalan yeri doldurur, böylece ön plan eksiksiz bir arka planın üstünde kayar.
- **Fareye tepki.** Yakın ve uzak kısımlar farklı hızlarda hareket eder. İstersen görsel kendi kendine süzülür, yavaş bir Ken Burns hareketi ya da alan derinliği bulanıklığı eklenir.
- **Keşfet.** 7 grupta 35 konu var. Görseller Wikimedia Commons, ESA/Hubble, ESA/Webb, Art Institute of Chicago, Cleveland Museum of Art ve SMK arşivlerinden gelir. Yalnız açık lisanslı görseller iner, her birinin sahibi ve lisansı gösterilir.
- **Otomatik değişim.** Konu seç ya da kendi kitaplığını kullan, değişim sıklığını belirle, istersen her ekranda ayrı görsel göster.
- **Kendi fotoğrafların.** Herhangi bir görseli ekleyebilir ya da bir klasörü izletebilirsin.
- **Sessiz çalışır.** Pilde ve tam ekran uygulamada duraklar. Hesap, reklam, analitik yok. Yapay zekâ bilgisayarında çalışır.
- **12 dil.**

### Kurulum

[Releases](https://github.com/ismailkaraabc/atmos-wallpaper/releases/latest) sayfasından `AtmosSetup-1.3.2.exe` dosyasını indirip çalıştır. Yönetici izni istemez, `%LOCALAPPDATA%\Programs\Atmos` klasörüne kurulur. Taşınabilir zip de aynı sayfada.

İndirme yaklaşık 340 MB, çünkü üç yapay zekâ modeli içinde geliyor. Dosyalar imzalı değil, bu yüzden Windows SmartScreen ilk açılışta uyarabilir ("Ek bilgi", sonra "Yine de çalıştır"). SHA-256 özetleri sürüm sayfasında yazıyor.

Gereksinimler: Windows 10 ya da 11 (64 bit) ve sürücüsü güncel bir ekran kartı.

### Kaynaktan derleme

Atmos düz C# ile yazıldı ve Windows'la gelen .NET Framework derleyicisiyle derlenir. Visual Studio, NuGet ya da SDK gerekmez.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Çalıştırmak için `Atmos.exe` dosyasının yanında modellerin durduğu `depth` klasörü gerekir. Bu dosyalar depoya sığmıyor. Klasörü sürüm sayfasındaki taşınabilir zipten kopyalayabilirsin.

### Lisans

Atmos Wallpaper özgür yazılımdır ve [GNU Genel Kamu Lisansı v3.0](LICENSE) ile dağıtılır. Modeller ve ONNX Runtime kendi lisanslarına tabidir, ayrıntılar [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) dosyasında. Gizlilik için [PRIVACY.md](PRIVACY.md) dosyasına bak.
