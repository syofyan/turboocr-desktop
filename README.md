# TurboOCR Desktop

[![build](https://github.com/syofyan/turboocr-desktop/actions/workflows/build.yml/badge.svg)](https://github.com/syofyan/turboocr-desktop/actions/workflows/build.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

Aplikasi desktop open source (MIT) untuk **OCR batch dokumen PDF dan gambar bertabel** sekaligus dengan GPU cloud (SaladCloud / RunPod), tanpa perlu punya GPU atau mesin besar. Pilih folder → pilih format → mulai → dapatkan hasil JSON/Markdown yang mempertahankan tabel dan layout.

> **Bukan produk resmi TurboOCR.** Proyek ini independen dan **not affiliated with the upstream TurboOCR project**. Lihat [Kredit & atribusi](#kredit--atribusi).

![Halaman Ekstraksi TurboOCR Desktop](docs/screenshot.png)

> Tampilan halaman **Ekstraksi** (render UI aktual).

### Tampilan Provider & GPU

![Halaman Provider dan GPU](docs/screenshot-provider.png)

> Tampilan halaman **Provider dan GPU** dengan pilihan GPU per arsitektur (`sm_120` / `sm_89`), preset Standar/Cepat, harga, dan status ketersediaan.

## Fitur

- **UI sederhana dengan sidebar**: menu **Provider GPU** dan **Proses OCR**; tag image aktif tampil di kartu status provider (tanpa halaman terpisah). Pengaturan lanjutan (DPI/concurrency, country codes/priority) dilipat agar tidak mengintimidasi.
- **Batch PDF & gambar**: pilih folder input lewat dialog **atau drag & drop folder** (file yang di-drop juga diterima sebagai folder induknya) ke kartu **Pilih Folder**, opsional sertakan subfolder (rekursif). Folder hasil otomatis disarankan `<folder input>/ocr-output`. File yang diproses: `.pdf`, `.png`, `.jpg`, `.jpeg`, `.webp`, `.bmp`, `.tif`, `.tiff` (urutan deterministik; ekstensi lain diabaikan).
- **Output fleksibel**:
  - **JSON** — PDF: `POST /ocr/pdf?mode=ocr&layout=1&tables=1&dpi=120` (teks + confidence + bounding box + layout + tabel HTML). Gambar: `POST /ocr/raw?layout=1&tables=1` dengan `Content-Type` sesuai format gambar; respons satu halaman dinormalisasi ke envelope `{"pages":[{...}]}` agar bentuk output sama dengan PDF.
  - **Markdown** — PDF: `POST /ocr/pdf?markdown=1&as_pages=1&dpi=120&mode=ocr`. Gambar: `POST /ocr/markdown?embed=1` (respons `text/markdown` langsung, tabel HTML `<table>` dari server; bukan konversi dari JSON).
  - **Keduanya** — 2 request per file (Markdown lalu JSON+layout+tables); perkiraan waktu bisa mendekati 2×.
- **Struktur output rapi**: subfolder `json/` dan/atau `markdown/` di folder hasil; struktur subfolder input dipertahankan.
- **Provider GPU cloud** dengan pola adapter yang sama:
  - **SaladCloud** (Container Group): start/stop lewat API, container group dihapus setelah batch.
  - **RunPod** (Pod): pod dibuat dan di-terminate setelah batch; proxy URL mengikuti port OCR **8090** (`https://<pod-id>-8090.proxy.runpod.net`).
  - Tombol **Tes koneksi** untuk memvalidasi API key sebelum mulai.
- **Pilihan GPU per arsitektur** (kartu pilihan bergaya DTractor: radio bulat, harga di kanan, badge `LIVE`/`ESTIMASI` + ketersediaan stok; tombol **Perbarui Harga & Stok** mengambil harga & stok live dari provider; preset mengikuti provider: **SaladCloud** Standar = RTX 4090 / Cepat = RTX 5090, **RunPod** Standar = RTX PRO 4000 Blackwell / Cepat = RTX PRO 4500 Blackwell):
  - **SaladCloud** — `sm_120` (Blackwell): RTX 5060 Ti 16GB, RTX 5070 Ti 16GB, RTX 5080 16GB, RTX 5090 32GB. `sm_89` (Ada): RTX 4060 Ti 16GB, RTX 4070 Ti Super 16GB, RTX 4080 16GB, RTX 4090 24GB.
  - **RunPod** — `sm_120` (Blackwell): RTX PRO 4000 Blackwell 24GB, RTX PRO 4500 Blackwell 32GB, GeForce RTX 5090 32GB. `sm_89` (Ada): RTX 5000 Ada 32GB, GeForce RTX 4090 24GB, RTX 6000 Ada 48GB.
- **Image TurboOCR**: repository `kapteng/dtractor-turboocr`; tag diambil dari Docker Hub API publik, difilter semver `vX.Y.Z`, diurutkan terbaru dan **dibatasi 3 tag terbaru** saja. **Tag terbaru selalu dipilih otomatis** saat aplikasi start dan sebelum setiap proses OCR dimulai (tidak ada tag yang di-pin/direkomendasikan); tag aktif ditampilkan di kartu status provider pada sidebar. Fallback internal `v1.0.5` hanya dipakai bila Docker Hub gagal diakses.
- **Pengaturan**: provider & kredensial, pilihan tag image, GPU, folder input/output, subfolder, format output, DPI (default `120`, rentang `50–300`), concurrency (default `12`, rentang `1–16`).
- **Progres & ringkasan**: `file · halaman · waktu`, ringkasan jumlah file/halaman/halaman bertabel/gagal, durasi, estimasi biaya box, peringatan file dengan 0 tabel dan daftar file gagal.
- **Buka Folder Hasil**: setelah OCR selesai, tombol **Buka Folder Hasil** muncul di ringkasan untuk membuka folder output di Finder/Explorer/file manager.
- **Guard ukuran**: PDF > **50 MB** ditandai gagal dan tidak diunggah (batas body TurboOCR).
- **Auto-stop wajib & seragam**: box (container group SaladCloud / pod RunPod) **langsung dihapus** (DELETE) di blok `finally` — sukses, error, timeout, dibatalkan, atau aplikasi ditutup. Tidak ada opsi untuk mematikan auto-stop.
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
   - **Priority** (default `high`).
4. Referensi API: <https://docs.salad.com>.

Biaya praktis mulai saat container berjalan (termasuk starting image). Image TurboOCR berukuran ±9,3 GB sehingga pull pertama bisa beberapa menit.

### RunPod

1. Masuk ke [RunPod Console](https://www.runpod.io/console).
2. Buka **Settings → API Keys** dan buat API key.
3. Di aplikasi pilih provider **RunPod**, isi **RunPod API Key**.
4. Referensi API: <https://docs.runpod.io>.

> **Perhatian biaya RunPod:** billing dimulai sejak request pembuatan pod (termasuk unduh image), jadi provisioning yang lama tetap terhitung. Pod tetap dihapus otomatis setelah batch.

## Estimasi biaya

Ringkasan menampilkan **Durasi proses** (total sejak mulai sampai box dihapus) dan **Durasi tertagih** (dasar perhitungan biaya). Aturan awal billing mengikuti provider: **SaladCloud** baru ditagih sejak container mulai (state Starting/Running, diambil dari `update_time` instance API `/containers/{id}/instances`; fallback ke waktu endpoint merespons), sedangkan **RunPod** ditagih sejak pod dibuat/di-request (`createdAt` pod, fallback waktu request create). Estimasi biaya = tarif per jam × durasi tertagih.

Harga GPU di aplikasi awalnya berupa tarif statis untuk **estimasi**; harga & stok live otomatis di-refresh saat aplikasi start dan saat memilih/mengganti provider bila kredensial lengkap, serta bisa diperbarui manual lewat **Perbarui Harga & Stok** di halaman Provider & GPU (SaladCloud: `/gpu-classes` + `/availability/sce-gpu-availability`; RunPod: `/v2/catalog/gpus`). Jika GPU yang dipilih ternyata stok habis, aplikasi otomatis beralih ke GPU tersedia (prioritas preset Standar, lalu Cepat) dan menampilkan pemberitahuan. Bila refresh gagal, aplikasi tetap memakai estimasi statis dan menampilkan pesan. Tidak ada badge rekomendasi GPU. Tagihan sebenarnya tetap mengikuti dashboard masing-masing provider. Harga default di kode:

| Provider | Arsitektur | GPU | VRAM | Harga estimasi |
|---|---|---|---:|---:|
| SaladCloud | `sm_120` | RTX 5060 Ti | 16 GB | $0.10/jam |
| SaladCloud | `sm_120` | RTX 5070 Ti | 16 GB | $0.16/jam |
| SaladCloud | `sm_120` | RTX 5080 | 16 GB | $0.21/jam |
| SaladCloud | `sm_120` | RTX 5090 | 32 GB | $0.37/jam |
| SaladCloud | `sm_89` | RTX 4060 Ti | 16 GB | $0.10/jam |
| SaladCloud | `sm_89` | RTX 4070 Ti Super | 16 GB | $0.14/jam |
| SaladCloud | `sm_89` | RTX 4080 | 16 GB | $0.16/jam |
| SaladCloud | `sm_89` | RTX 4090 | 24 GB | $0.25/jam |
| RunPod | `sm_120` | RTX PRO 4000 Blackwell | 24 GB | $0.57/jam |
| RunPod | `sm_120` | RTX PRO 4500 Blackwell | 32 GB | $0.72/jam |
| RunPod | `sm_120` | GeForce RTX 5090 | 32 GB | $1.39/jam |
| RunPod | `sm_89` | RTX 5000 Ada | 32 GB | $0.83/jam |
| RunPod | `sm_89` | GeForce RTX 4090 | 24 GB | $0.89/jam |
| RunPod | `sm_89` | RTX 6000 Ada | 48 GB | $1.09/jam |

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

- Box dibuat dengan API key TurboOCR acak per sesi (`TURBOOCR_API_KEY`, 32 byte acak, di-inject via env provider). Ukuran pool pipeline ditentukan desktop via env `PIPELINE_POOL_SIZE` mengikuti VRAM GPU: **8 GB→1, 12 GB→2, 16 GB→2, 24 GB→3, 32 GB ke atas→4**.
- Saat batch selesai — **sukses, error per file, gagal provisioning setelah box dibuat, timeout, atau dibatalkan** — aplikasi memanggil `TerminateWorkspaceAsync` di blok `finally` (retry 3×) untuk **langsung menghapus** resource: `DELETE` container group di SaladCloud atau `DELETE` pod di RunPod. Tidak ada fallback stop; bila 3 percobaan tetap gagal, ringkasan menampilkan peringatan agar user menghapus manual di dashboard provider.
- Pembuatan box yang gagal setelah request terkirim juga dibersihkan langsung: SaladCloud menghapus container group berdasarkan nama, RunPod mencari pod berdasarkan nama lalu menghapusnya.
- SaladCloud memakai `restart_policy: never` agar box tidak restart-loop saat startup gagal.
- Saat jendela ditutup ketika job masih berjalan, aplikasi membatalkan job dan menunggu penghapusan box selesai (maks. 20 detik) sebelum menutup.
- **Batas:** jika proses dibunuh paksa (`SIGKILL`) atau mesin mati mendadak, `finally` tidak sempat jalan — periksa dashboard provider untuk memastikan box sudah berhenti.

## Batasan (v0.1)

- **Input PDF atau gambar** (PNG, JPG/JPEG, WEBP, BMP, TIFF), maksimal **50 MB per file**. Gambar dihitung 1 halaman; bukan input Word/Excel.
- **Pure OCR**, bukan ekstraksi field/faktur, tanpa LLM/vLLM/Orchestrator, tanpa template faktur/trust key/LicenseServer.
- **Tidak ada custom endpoint/URL manual**; v1 selalu membuat box sendiri lewat provider terpilih (belum ada mode memakai box existing dengan input key manual).
- Output hanya **JSON**, **Markdown**, atau keduanya; tabel pada JSON berbentuk HTML di `tables[].html`; Markdown berisi `<table>` langsung dari server.
- Daftar tag hanya mengambil tag semver `vX.Y.Z` dari halaman pertama Docker Hub (`page_size=100`), dibatasi 3 tag terbaru; fallback internal berisi `v1.0.5`.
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

Build release lokal untuk mesin ini (membuat `dist/turboocr-desktop-<versi>-<rid>.tar.gz` atau `.zip`; macOS dibungkus `TurboOCR Desktop.app` lengkap dengan icon dan `Info.plist`):

```bash
./scripts/release.sh                        # RID mesin saat ini
./scripts/release.sh --version 0.1.0        # set versi eksplisit (default: tag v* / csproj)
./scripts/release.sh osx-arm64 win-x64      # build RID tertentu
./scripts/release.sh --all                  # semua RID: linux-x64, win-x64, osx-arm64, osx-x64
./scripts/release.sh --clean                # hapus dist/ dulu
```

Versi yang tampil di sidebar/Tentang dibaca dari metadata build (`-p:Version`). Script lokal mengambil versi dari `--version` atau tag git `v*` terakhir (fallback `<Version>` di csproj); workflow release mengambilnya dari tag `v*` yang di-push.

CI (`.github/workflows/build.yml`) tidak berjalan otomatis saat push ke `main`; bisa dijalankan manual (`workflow_dispatch`) atau lewat pull request. `.github/workflows/release.yml` membangun artefak macOS/Windows/Linux dan mengunggahnya ke GitHub Releases saat tag `v*` di-push.

## Menjalankan test

```bash
dotnet test tests/TurboOcr.Desktop.Tests/TurboOcr.Desktop.Tests.csproj
```

Test tidak membutuhkan API key asli maupun jaringan: HTTP di-stub dengan `FakeHttp`, provider/OCR client memakai fake, settings memakai folder temp, dan output ditulis ke folder temp.

Cakupan test utama: kontrak endpoint & retry OCR (PDF dan gambar `/ocr/raw` & `/ocr/markdown`), parsing JSON/markdown, discovery PDF+gambar + guard 50 MB, output layout, katalog tag Docker Hub + fallback semver, settings store + permission `0600`, cost estimator, adapter SaladCloud (probe/env/create/start/cleanup) dan RunPod (payload pod, proxy port 8090, cleanup), `OcrJobService` (auto-stop `finally` dengan delete langsung, both-mode 2 request, warning 0 tabel, error per file, oversize, concurrency, cancel, timeout, cleanup retry + peringatan hapus manual), dan `MainViewModel` (validasi, progres, ringkasan, cancel, shutdown).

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
