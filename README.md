# TurboOCR Desktop

[![build](https://github.com/syofyan/turboocr-desktop/actions/workflows/build.yml/badge.svg)](https://github.com/syofyan/turboocr-desktop/actions/workflows/build.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

Aplikasi desktop open source (MIT) untuk **OCR batch dokumen PDF bertabel** sekaligus dengan GPU cloud (SaladCloud / RunPod), tanpa perlu punya GPU atau mesin besar. Pilih folder PDF → pilih format → mulai → dapatkan hasil JSON/Markdown yang mempertahankan tabel dan layout.

> **Bukan produk resmi TurboOCR.** Proyek ini independen dan **not affiliated with the upstream TurboOCR project**. Lihat [Kredit & atribusi](#kredit--atribusi).

![Preview UI TurboOCR Desktop](docs/screenshot.svg)

> Preview di atas adalah ilustrasi layout yang mengikuti `src/TurboOcr.Desktop/Views/MainWindow.axaml`.

## Fitur

- **Batch PDF**: pilih folder input, opsional sertakan subfolder (rekursif). Hanya file `.pdf` yang diproses, dengan urutan deterministik.
- **Output fleksibel**:
  - **JSON** — `POST /ocr/pdf?mode=ocr&layout=1&tables=1&dpi=120` (teks + confidence + bounding box + layout + tabel HTML).
  - **Markdown** — `POST /ocr/pdf?markdown=1&as_pages=1&dpi=120&mode=ocr` (HTML `<table>` langsung dari server; bukan konversi dari JSON).
  - **Keduanya** — 2 request per PDF (Markdown lalu JSON+layout+tables); perkiraan waktu bisa mendekati 2×.
- **Struktur output rapi**: subfolder `json/` dan/atau `markdown/` di folder hasil; struktur subfolder input dipertahankan.
- **Provider GPU cloud** dengan pola adapter yang sama:
  - **SaladCloud** (Container Group): start/stop lewat API, container group dihapus setelah batch.
  - **RunPod** (Pod): pod dibuat dan di-terminate setelah batch; proxy URL mengikuti port OCR **8090** (`https://<pod-id>-8090.proxy.runpod.net`).
- **Image TurboOCR**: repository `kapteng/dtractor-turboocr`; tag diambil dari Docker Hub API publik, difilter semver `vX.Y.Z`, diurutkan terbaru, dengan fallback bawaan (`v1.0.4`, ditandai *direkomendasikan*) saat offline/rate-limit. Tag bermasalah (mis. `v1.0.0`) diberi peringatan.
- **Pengaturan**: provider & kredensial, pilihan tag image, GPU, folder input/output, subfolder, format output, DPI (default `120`, rentang `50–300`), concurrency (default `12`, rentang `1–16`).
- **Progres & ringkasan**: `file · halaman · waktu`, ringkasan jumlah file/halaman/halaman bertabel/gagal, durasi, estimasi biaya box, peringatan file dengan 0 tabel dan daftar file gagal.
- **Guard ukuran**: PDF > **50 MB** ditandai gagal dan tidak diunggah (batas body TurboOCR).
- **Auto-stop wajib**: box selalu di-terminate di blok `finally` — sukses, error, timeout, dibatalkan, atau aplikasi ditutup. Tidak ada opsi untuk mematikan auto-stop.
- **Privasi**: tanpa telemetry; API key hanya disimpan lokal dengan izin file ketat; API key box di-generate acak per sesi dan tidak ditulis ke log.
- **Cross-platform**: macOS, Windows, Linux (Avalonia 12.1.6, .NET 10).

## Cara mendapatkan API key

Aplikasi memakai pola *bring your own key*: Anda membayar provider langsung dan aplikasi hanya mengelola lifecycle box.

### SaladCloud

1. Masuk ke [SaladCloud Portal](https://portal.salad.com).
2. Buka pengaturan organisasi / **API Access** dan buat API key.
3. Di aplikasi pilih provider **SaladCloud**, isi:
   - **SaladCloud API Key**,
   - **Organization** (nama organisasi, huruf kecil),
   - **Project** (default `default`),
   - **Country codes** (opsional, mis. `US, JP, SG`; kosongkan untuk semua),
   - **Priority** (default `low`).
4. Referensi API: <https://docs.salad.com>.

Biaya praktis mulai saat container berjalan (termasuk starting image). Image TurboOCR berukuran ±9,3 GB sehingga pull pertama bisa beberapa menit.

### RunPod

1. Masuk ke [RunPod Console](https://www.runpod.io/console).
2. Buka **Settings → API Keys** dan buat API key.
3. Di aplikasi pilih provider **RunPod**, isi **RunPod API Key**.
4. Referensi API: <https://docs.runpod.io>.

> **Perhatian biaya RunPod:** billing dimulai sejak request pembuatan pod (termasuk unduh image), jadi provisioning yang lama tetap terhitung. Box tetap dihentikan otomatis setelah batch.

## Estimasi biaya

Harga GPU di aplikasi adalah tarif statis untuk **estimasi** (bukan billing resmi provider; tagihan sebenarnya mengikuti dashboard masing-masing provider). Harga default di kode:

| Provider | GPU | Harga estimasi |
|---|---|---:|
| SaladCloud | RTX 5090 (32 GB) | $0.37/jam |
| SaladCloud | RTX 4090 (24 GB) | $0.25/jam |
| RunPod | RTX 5090 (32 GB) | $1.39/jam |
| RunPod | RTX 4090 (24 GB) | $0.89/jam |

Benchmark acuan (100 PDF, 442 halaman, RTX 5090, waktu proses dari klien belum termasuk provisioning & upload):

| Mode | c8 | c12 | c16 | Ukuran output |
|---|---:|---:|---:|---:|
| JSON + layout + tables | 47,81 dtk | **44,10 dtk** | 44,56 dtk | 7,78 MiB |
| Markdown langsung | 50,29 dtk | 45,60 dtk | **44,62 dtk** | 3,89 MiB |
| Keduanya (2 request/PDF) | — | ≈ 90 dtk (perkiraan) | — | ±11,7 MiB |

Contoh estimasi kasar:

- **SaladCloud** — 100 PDF selesai ±44–90 detik → biaya proses ≈ **$0.005–$0.01**; ditambah provisioning/upload image beberapa menit (mis. 3 menit ≈ $0.02) → total tipikal **< $0.05 per batch**.
- **RunPod** — 100 PDF selesai ±44–90 detik → biaya proses ≈ **$0.02–$0.04**; ditambah provisioning beberapa menit (mis. 3 menit ≈ $0.07) → total tipikal **±$0.1–$0.15 per batch**.

Angka di atas hanya perkiraan; provisioning bisa lebih lama tergantung region/ketersediaan GPU dan pull image. Aplikasi menghitung estimasi dari durasi box hidup × tarif per jam dan menampilkannya di ringkasan.

## Auto-stop

- Box dibuat dengan API key TurboOCR acak per sesi (`TURBOOCR_API_KEY`, 32 byte acak, di-inject via env provider).
- Saat batch selesai — **sukses, error per file, gagal provisioning setelah box dibuat, timeout, atau dibatalkan** — aplikasi memanggil `TerminateWorkspaceAsync` di blok `finally` (retry 3×). Bila terminate tetap gagal, aplikasi mencoba `StopWorkspaceAsync` sebagai fallback dan menampilkan peringatan di ringkasan.
- SaladCloud memakai `restart_policy: never` agar box tidak restart-loop saat startup gagal.
- Saat jendela ditutup ketika job masih berjalan, aplikasi membatalkan job dan menunggu auto-stop selesai (maks. 20 detik) sebelum menutup.
- **Batas:** jika proses dibunuh paksa (`SIGKILL`) atau mesin mati mendadak, `finally` tidak sempat jalan — periksa dashboard provider untuk memastikan box sudah berhenti.

## Batasan (v0.1)

- **Hanya PDF**, maksimal **50 MB per file**. Bukan input gambar/Word/Excel.
- **Pure OCR**, bukan ekstraksi field/faktur, tanpa LLM/vLLM/Orchestrator, tanpa template faktur/trust key/LicenseServer.
- **Tidak ada custom endpoint/URL manual**; v1 selalu membuat box sendiri lewat provider terpilih (belum ada mode memakai box existing dengan input key manual).
- Output hanya **JSON**, **Markdown**, atau keduanya; tabel pada JSON berbentuk HTML di `tables[].html`; Markdown berisi `<table>` langsung dari server.
- Daftar tag hanya mengambil tag semver `vX.Y.Z` dari halaman pertama Docker Hub (`page_size=100`); fallback offline berisi `v1.0.4`.
- Jumlah halaman untuk estimasi progres dihitung heuristik dari objek `/Type /Page` di PDF (bisa 0 untuk PDF dengan object stream terkompresi; progress memakai fallback 1 halaman per file).
- API key disimpan di file JSON lokal (`0600` di Unix), belum memakai OS keychain.
- Build v0.1 belum code-signed/notarized; macOS/Windows bisa menampilkan peringatan keamanan.
- Tidak ada fitur pause/resume atau cache hasil.

## Kredit & atribusi

- **TurboOCR upstream** — <https://github.com/aiptimizer/TurboOCR> (MIT): OCR engine C++/CUDA/TensorRT/PP-OCR.
- **Base image** — `ghcr.io/aiptimizer/turboocr:v3.5.6`.
- **Image Docker aplikasi** — `kapteng/dtractor-turboocr` (<https://hub.docker.com/r/kapteng/dtractor-turboocr>), dibangun di atas base image upstream.
- Library: .NET 10, Avalonia 12.1.6, CommunityToolkit.Mvvm 8.4.2, xUnit.
- Daftar lengkap ada di [THIRD_PARTY.md](THIRD_PARTY.md).

**TurboOCR Desktop bukan produk resmi TurboOCR dan tidak berafiliasi dengan proyek TurboOCR upstream.**

## Build & jalankan

Prasyarat: .NET 10 SDK.

```bash
git clone https://github.com/syofyan/turboocr-desktop.git
cd turboocr-desktop

dotnet restore TurboOcr.Desktop.sln
dotnet build TurboOcr.Desktop.sln -c Release --no-restore
dotnet test tests/TurboOcr.Desktop.Tests/TurboOcr.Desktop.Tests.csproj -c Release --no-build

dotnet run --project src/TurboOcr.Desktop -c Release
```

Publish mandiri (contoh macOS arm64):

```bash
dotnet publish src/TurboOcr.Desktop/TurboOcr.Desktop.csproj -c Release -r osx-arm64 --self-contained true -o publish/osx-arm64
```

CI (`.github/workflows/build.yml`) menjalankan build + test di setiap push/PR; `.github/workflows/release.yml` membangun artefak macOS/Windows/Linux dan mengunggahnya ke GitHub Releases saat tag `v*` di-push.

## Menjalankan test

```bash
dotnet test tests/TurboOcr.Desktop.Tests/TurboOcr.Desktop.Tests.csproj
```

Test tidak membutuhkan API key asli maupun jaringan: HTTP di-stub dengan `FakeHttp`, provider/OCR client memakai fake, settings memakai folder temp, dan output ditulis ke folder temp.

Cakupan test utama: kontrak endpoint & retry OCR, parsing JSON/markdown, discovery PDF + guard 50 MB, output layout, katalog tag Docker Hub + fallback semver, settings store + permission `0600`, cost estimator, adapter SaladCloud (probe/env/create/start/cleanup) dan RunPod (payload pod, proxy port 8090, cleanup), `OcrJobService` (auto-stop `finally`, both-mode 2 request, warning 0 tabel, error per file, oversize, concurrency, cancel, timeout, cleanup retry/fallback), dan `MainViewModel` (validasi, progres, ringkasan, cancel, shutdown).

## Secret scan sebelum push

Jangan pernah commit API key, settings lokal, atau data dokumen asli (`.gitignore` sudah mengecualikan `bin/`, `obj/`, `.superpowers/`, dan `*.local.json`).

```bash
git grep -nIE '(AKIA[0-9A-Z]{16}|ghp_[A-Za-z0-9]{30,}|sk-[A-Za-z0-9]{20,}|Salad-Api-Key:\s*[A-Za-z0-9]{16,})' -- ':!*.md' || echo "no obvious secrets"
# opsional bila tersedia:
gitleaks detect --no-git --redact
```

## Keamanan & privasi

- PDF yang diproses **diunggah ke GPU cloud** (SaladCloud/RunPod). Anda bertanggung jawab atas data yang dikirim dan kepatuhan terhadap kebijakan data Anda.
- API key provider disimpan lokal di `turboocr.desktop.json` dengan mode file `0600` (Unix); tidak ada telemetry dan tidak ada pengiriman data ke pihak lain selain provider terpilih.
- Laporkan kerentanan secara privat melalui [SECURITY.md](SECURITY.md).

## Lisensi

MIT — lihat [LICENSE](LICENSE). Lihat juga [THIRD_PARTY.md](THIRD_PARTY.md), [CONTRIBUTING.md](CONTRIBUTING.md), dan [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).
