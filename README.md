# TurboOCR Desktop

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

Aplikasi desktop open source (MIT) untuk OCR batch dokumen PDF dan gambar menggunakan GPU cloud **SaladCloud**, **RunPod**, atau **GPUtw**. Pengguna tidak perlu memiliki GPU sendiri. Alur utama: pilih folder → pilih format → mulai → unduh hasil JSON/Markdown.

> Proyek ini independen dan bukan produk resmi TurboOCR. Lihat [Kredit & atribusi](#kredit--atribusi).

![Halaman Proses OCR](docs/screenshot.png)

*Halaman Proses OCR.*

![Halaman Provider GPU](docs/screenshot-provider.png)

*Halaman Provider GPU.*

## Unduh rilis

Build siap pakai untuk macOS, Windows, dan Linux tersedia di halaman [Releases](https://github.com/syofyan/turboocr-desktop/releases). Setiap rilis memakai tag `vX.Y.Z` dan berisi arsip aplikasi Desktop *self-contained* `turboocr-desktop-<versi>-<rid>`, binary MCP `turboocr-mcp-<versi>-<rid>` (single-file), serta file checksum `SHA256SUMS.txt`.

## Fitur

- **Menu sederhana:** Provider GPU dan Proses OCR. Tag image aktif ditampilkan di kartu status pada sidebar.
- **Input:** folder atau drag & drop, opsional termasuk subfolder. Mendukung PDF, PNG, JPG/JPEG, WEBP, BMP, dan TIF/TIFF. Maksimal 50 MB per file.
- **Output:** JSON, Markdown, atau keduanya (default **Markdown**). Hasil disimpan di subfolder `json/` dan/atau `markdown/`; struktur subfolder input dipertahankan.
- **Provider:** SaladCloud, RunPod, dan GPUtw dengan API key sendiri. Tersedia tombol Tes Koneksi.
- **GPU:** preset Standar/Cepat mengikuti provider. Harga dan stok live diperbarui otomatis saat aplikasi mulai, saat mengganti provider, dan lewat tombol Perbarui Harga dan Stok. Jika GPU terpilih stoknya habis, aplikasi otomatis memilih GPU lain yang tersedia.
- **Image Docker:** tag terbaru dipilih otomatis dari Docker Hub (semver `vX.Y.Z`, maksimal 3 tag terbaru). Fallback internal: `v1.0.8`.
- **Progres dan ringkasan:** jumlah file selesai, halaman, sukses/gagal, halaman bertabel, durasi proses, durasi tertagih, estimasi biaya, serta daftar file gagal atau tanpa tabel.
- **Buka Folder Hasil:** tombol tersedia setelah proses selesai.
- **Pembatalan:** tombol Batalkan meminta konfirmasi lebih dahulu.
- **Auto-stop wajib:** box langsung dihapus setelah proses selesai, gagal, atau dibatalkan.
- **Privasi:** tanpa telemetry. API key disimpan lokal dengan izin file ketat; API key box dibuat acak per sesi.
- **Cross-platform:** macOS, Windows, Linux (.NET 10, Avalonia 12.1.6).

## Preset GPU

| Provider | Standar | Cepat |
|---|---|---|
| SaladCloud | RTX 5080 (priority medium) | RTX 5090 (priority medium) |
| RunPod | RTX PRO 4000 Blackwell | RTX PRO 4500 Blackwell |
| GPUtw | RTX 4090 | RTX 5090 |

Pilihan GPU lain juga tersedia di halaman Provider GPU, dikelompokkan berdasarkan arsitektur `sm_120` dan `sm_89`. Di GPUtw tersedia juga pilihan manual **RTX PRO 6000 96GB** (`sm120-pro6000`). DGX Spark 128GB belum didukung karena instance-nya ARM64, sedangkan image TurboOCR saat ini `amd64`.

Ukuran pool pipeline ditentukan otomatis oleh desktop berdasarkan VRAM GPU: **8 GB → 1, 12 GB → 2, 16 GB → 2, 24 GB → 3, 32 GB ke atas → 4**.

Pengaturan lanjutan:
- DPI: default `120`, rentang `50–300`.
- Concurrency: default `12`, rentang `1–16`.

## Kemampuan OCR

- **Model OCR:** PP-OCRv6 tier `small` (`OCR_MODEL=small`), mengikuti engine bawaan [TurboOCR](https://github.com/aiptimizer/TurboOCR).
- **Resolusi deteksi:** sisi maksimum 1920 px (`DET_MAX_SIDE_LIMIT=1920`).
- **Pengenalan tabel:** SLANeXt (`TABLE_BACKEND=slanext`).
- **Rumus ilmiah:** fitur formula tidak diaktifkan. Dokumen yang berisi rumus ilmiah tidak didukung.

## API key dan biaya

Aplikasi memakai pola *bring your own key*. Anda membayar langsung ke provider; aplikasi hanya mengatur pembuatan dan penghapusan box.

### SaladCloud

1. Masuk ke [SaladCloud Portal](https://portal.salad.com) dan buat API key.
2. Isi **API Key**, **Organisasi**, dan **Proyek** (default `default`).
3. Opsi tambahan: country codes dan priority (default `medium`).
4. Referensi: <https://docs.salad.com>.

Billing SaladCloud mulai saat container masuk state Starting/Running. Waktu unduh image dan provisioning sebelum container berjalan tidak dihitung.

### RunPod

1. Masuk ke [RunPod Console](https://www.runpod.io/console), buka **Settings → API Keys**, lalu buat API key.
2. Isi **RunPod API Key**.
3. Referensi: <https://docs.runpod.io>.

Billing RunPod mulai sejak pod dibuat/di-request, termasuk waktu unduh image.

### GPUtw

1. Masuk ke [GPUtw Dashboard](https://gputw.ai/dashboard), buka **API Keys**, lalu buat API key dengan scope `catalog:read`, `instances:read`, `instances:create`, `instances:manage`, dan `ports:manage`.
2. Isi **API Key GPUtw**.
3. Referensi: <https://docs.gputw.ai/rest-api-quickstart>.

Biaya GPUtw diambil dari billing ledger resmi `GET /api/instances/{id}/runs`: durasi tertagih = Σ `durationSec`, biaya = Σ `durationSec × hourlyRate / 3600`. Bila ledger tidak bisa diakses, aplikasi memakai estimasi lokal sejak box merespons. `startedAt`/`uptimeSec` pada `/status` adalah uptime container, bukan durasi billing. Instance dihapus lewat `POST /api/instances/delete` di blok `finally`.

### Estimasi biaya

Ringkasan menampilkan:
- **Durasi proses:** total waktu sejak mulai sampai box dihapus.
- **Durasi tertagih:** untuk GPUtw mengikuti `durationSec` ledger `/runs` (ditandai `API`); provider lain dihitung lokal sesuai aturan billing.
- **Biaya box:** untuk GPUtw mengikuti `Σ durationSec × hourlyRate / 3600` dari ledger (ditandai `API`); provider lain tarif × durasi tertagih.

Untuk provider selain GPUtw, angka biaya adalah estimasi. Tagihan sebenarnya tetap mengikuti dashboard provider.

## Auto-stop

- Box dibuat dengan API key TurboOCR acak per sesi.
- Pada blok `finally`, aplikasi langsung menghapus resource: container group SaladCloud, pod RunPod, atau instance GPUtw. Penghapusan diulang hingga 3 kali.
- Jika penghapusan tetap gagal, ringkasan menampilkan peringatan agar box dihapus manual melalui dashboard provider.
- Saat jendela ditutup ketika proses berjalan, aplikasi membatalkan proses dan menunggu penghapusan box selesai (maksimal 20 detik).
- Jika proses dibunuh paksa (`SIGKILL`) atau mesin mati mendadak, penghapusan otomatis tidak dapat berjalan; periksa dashboard provider.

### Auto-retry box gagal saat startup

- Jika box/instance mati sebelum `/health/ready` siap (mis. node SaladCloud memakai driver CUDA lama atau deploy GPUtw berstatus `FAILED`), aplikasi mendeteksinya lewat status instance provider (`/containers/{id}/instances` SaladCloud, pod RunPod, instance GPUtw), menghapus box gagal, lalu membuat box baru hingga **3 percobaan**.
- Box yang masih aktif tetapi belum siap sampai `ReadyTimeout` habis **tidak** di-retry otomatis; kegagalan dilaporkan agar log bisa diperiksa.
- Jika penghapusan box gagal, retry dihentikan untuk menghindari box orphan.

## Hasil pengujian

Pengujian batch menggunakan dataset yang sama untuk setiap GPU:

- **Total file:** 449 file
- **PDF:** 349 file — **259 file mengandung scanned image** (226 full scanned + 33 campuran) dan **90 file native only**. Total 868 halaman PDF: 627 halaman scanned/image, 240 halaman native, 1 halaman kosong.
- **Gambar:** 100 file (50 PNG, 50 JPG) = 100 halaman.
- **Total halaman:** 968 halaman (868 halaman PDF + 100 halaman gambar), 907 halaman bertabel.
- **Hasil:** 449 berhasil, 0 gagal
- **Pengaturan:** DPI 120, concurrency 12, image `v1.0.5`

| Provider | GPU | Tarif | Durasi proses | Durasi tertagih | Estimasi biaya |
|---|---|---|---:|---:|---:|
| SaladCloud | RTX 5060 Ti 16 GB | $0.16/jam | 10:43 | 02:48 | $0.0073 |
| SaladCloud | RTX 5070 Ti 16 GB | $0.16/jam | 07:30 | 02:33 | $0.0067 |
| SaladCloud | RTX 5080 16 GB | $0.15/jam | 10:47 | 03:44 | $0.0093 |
| SaladCloud | RTX 4090 24 GB | $0.16/jam | 10:07 | 02:47 | $0.0074 |
| SaladCloud | RTX 5090 32 GB | $0.37/jam | 10:01 | ±03:35* | ±$0.02* |
| RunPod | RTX PRO 4000 Blackwell 24 GB | $0.57/jam | 03:00 | 02:59 | $0.03 |
| RunPod | RTX PRO 4500 Blackwell 32 GB | $0.72/jam | 04:03 | 04:02 | $0.05 |
| GPUtw | RTX 5090 32 GB | $0.88/jam | 01:47 | 01:45 | $0.03 |
| GPUtw | RTX PRO 6000 96 GB | $2.52/jam | 02:00 | 01:56 | $0.08 |

\* Pengukuran manual sebelum perbaikan perhitungan durasi tertagih. Estimasi lama saat itu dihitung dari durasi proses ($0.06). Sebelum perbaikan yang sama, RTX 5080 SaladCloud juga sempat mencatat durasi proses 08:08 dengan estimasi lama $0.02.

Catatan:
- GPUtw RTX 5090 32 GB diuji dengan image `v1.0.8`; dua run berturut-turut konsisten menghasilkan 449/449 file sukses (968 halaman, 907 halaman bertabel) dengan durasi proses/tertagih 01:49/01:47 ($0.03) dan 01:47/01:45 ($0.03). Tarif live API GPUtw saat pengujian $0.875/jam (ditampilkan $0.88/jam).
- GPUtw RTX PRO 6000 96 GB diuji dengan image `v1.0.8`; dua run menghasilkan 449/449 file sukses (968 halaman, 907 halaman bertabel) dengan durasi proses/tertagih 02:51/02:47 ($0.12) dan 02:00/01:56 ($0.08). Tarif API $2.52/jam.
- Durasi proses mencakup unduh image/provisioning sampai box dihapus.
- Durasi tertagih SaladCloud dihitung sejak container mulai (state Starting); RunPod sejak pod dibuat/di-request; GPUtw memakai `durationSec` dari ledger `/instances/{id}/runs` (compute dimeter selama RUNNING).
- Tarif mengikuti harga live saat pengujian; tagihan aktual tetap mengikuti dashboard provider.
- Angka “durasi tertagih” dan biaya GPUtw pada tabel benchmark di atas dihitung sebelum aplikasi memakai ledger `/runs`, sehingga kemungkinan overestimate dan perlu diukur ulang untuk angka final.

## Batasan

- Input hanya PDF dan gambar (PNG, JPG/JPEG, WEBP, BMP, TIFF), maksimal 50 MB per file.
- Hanya OCR. Tidak ada ekstraksi field, template faktur, atau LLM.
- Rumus ilmiah tidak didukung karena fitur formula tidak diaktifkan.
- Tidak ada input endpoint/URL manual atau mode memakai box yang sudah ada.
- API key disimpan di file JSON lokal (`0600` di Unix), belum memakai OS keychain.
- DGX Spark 128GB (GPUtw) belum didukung karena arsitektur ARM64; image TurboOCR saat ini hanya `linux/amd64`.
- Tidak ada fitur pause/resume atau cache hasil.
- Rilis saat ini belum ditandatangani/di-notarize karena kredensial signing (Apple Developer ID + notary, sertifikat code signing Windows) belum tersedia. macOS dapat menampilkan peringatan Gatekeeper (klik kanan → **Open**, atau `xattr -dr com.apple.quarantine "TurboOCR Desktop.app"`); Windows dapat menampilkan SmartScreen (**More info** → **Run anyway**). Verifikasi integritas unduhan lewat `SHA256SUMS.txt`.

## MCP Server (AI Agent)

Tersedia `TurboOcr.Mcp` sebagai MCP server lokal (stdio; binary siap pakai tersedia di halaman [Releases](https://github.com/syofyan/turboocr-desktop/releases)) agar AI Agent dapat memindai folder, melihat estimasi biaya, menjalankan OCR, memantau status, dan membaca hasil. Aplikasi Desktop tetap tersedia terpisah dan berbagi settings yang sama. Default format output MCP adalah **Markdown**; format JSON atau keduanya dapat diminta eksplisit lewat parameter `format`. Jika parameter `gpu` tidak diisi, MCP memakai preset **Standar** sesuai provider (SaladCloud RTX 5080 priority medium; RunPod RTX PRO 4000 Blackwell; GPUtw RTX 4090). Detail tools dan konfigurasi Claude Desktop/Cursor/Cline/OpenCode ada di [docs/MCP.md](docs/MCP.md).

```bash
dotnet run --project src/TurboOcr.Mcp -c Release
```

## Build dan test

Prasyarat: .NET 10 SDK.

```bash
git clone https://github.com/syofyan/turboocr-desktop.git
cd turboocr-desktop

dotnet restore TurboOcr.Desktop.sln
dotnet build TurboOcr.Desktop.sln -c Release --no-restore
dotnet test TurboOcr.Desktop.sln -c Release --no-build
dotnet run --project src/TurboOcr.Desktop -c Release
```

Build release lokal:

```bash
./scripts/release.sh                       # RID mesin saat ini
./scripts/release.sh --version 0.2.1       # versi eksplisit
./scripts/release.sh --all                 # linux-x64, win-x64, osx-arm64, osx-x64
./scripts/release.sh --clean               # bersihkan dist/ lebih dahulu
```

Kontribusi, alur branch/PR, dan proses rilis dijelaskan di [CONTRIBUTING.md](CONTRIBUTING.md).

## Kredit & atribusi

- **TurboOCR upstream:** <https://github.com/aiptimizer/TurboOCR> (MIT).
- **Base image:** `ghcr.io/aiptimizer/turboocr:v3.5.6`.
- **Image Docker aplikasi:** `kapteng/dtractor-turboocr` (<https://hub.docker.com/r/kapteng/dtractor-turboocr>).
- **Library:** .NET 10, Avalonia 12.1.6, CommunityToolkit.Mvvm 8.4.2, xUnit.
- Daftar lengkap: [THIRD_PARTY.md](THIRD_PARTY.md).

## Keamanan & lisensi

- Dokumen yang diproses diunggah ke GPU cloud provider terpilih. Pengguna bertanggung jawab atas data yang dikirim.
- Laporkan kerentanan secara privat melalui [SECURITY.md](SECURITY.md).
- Lisensi MIT — lihat [LICENSE](LICENSE). Lihat juga [CONTRIBUTING.md](CONTRIBUTING.md) dan [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).
