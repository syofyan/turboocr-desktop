# Arsitektur TurboOCR Desktop

## Ringkasan

Aplikasi desktop .NET 10 + Avalonia 12.1.6 (MVVM, CommunityToolkit.Mvvm) dengan pemisahan ketat:

```text
src/TurboOcr.Core/          class library .NET 10 tanpa dependensi UI (dipakai Desktop dan MCP)
  Domain/           model provider-agnostic + perilaku murni (CloudModels, AppSettings, OcrModels, ImageCatalog)
  Application/
    Ports/          ICloudProvider, ITurboOcrClient/Factory, ISettingsStore, IImageTagService
    OcrJobService   orkestrasi batch: discovery → buat box → tunggu ready → OCR paralel → tulis output → finally terminate
    InputFileDiscovery, PdfInspector, OcrOutputLayout, CostEstimator
  Infrastructure/
    Ocr/            HttpTurboOcrClient + TurboOcrClientFactory
    Salad/          SaladCloudProvider (Container Groups API)
    RunPod/         RunPodProvider (Pods v2 API, proxy port 8090)
    GpuTw/          GpuTwProvider (REST API, custom image instance, port publik 8090)
    DockerHub/      DockerHubTagService (tag katalog + fallback)
    Storage/        JsonSettingsStore (0600), AppDataPaths

src/TurboOcr.Desktop/       aplikasi Avalonia (referensi TurboOcr.Core)
  Application/Ports/  port khusus UI: IFolderPicker, IFolderOpener, IConfirmDialog
  Infrastructure/Platform/ ShellFolderOpener
  ViewModels/       MainViewModel
  Views/            MainWindow.axaml, AvaloniaFolderPicker, AvaloniaConfirmDialog

src/TurboOcr.Mcp/           MCP server lokal (stdio, referensi TurboOcr.Core)
  OcrTools          deklarasi tools MCP (scan_input, list_providers_gpus, estimate_cost, start_ocr,
                    get_job_status, cancel_job, get_job_summary, list_results, read_result)
  OcrMcpService     manajemen job, lock lintas proses, state orphan, validasi path/parameter
```

## UI & navigasi

`MainWindow.axaml` memakai sidebar kiri dengan tiga halaman (`MainViewModel.CurrentPage`):

- **Ekstraksi** — alur utama minimal: kartu **Pilih Folder** untuk folder input (dialog folder atau drag & drop folder/file ke kartu; `DropPathResolver` menentukan folder, `MainWindow` menangani event drag/drop Avalonia 12), folder output (otomatis `<input>/ocr-output` bila belum diisi), tiga kartu format (JSON/Markdown/Keduanya), expander `Opsi lanjutan` untuk DPI/concurrency, tombol mulai/batal, progress, ringkasan, dan warning.
- **Provider & GPU** — kartu provider SaladCloud/RunPod/GPUtw, kredensial (opsi SaladCloud dilipat), tombol **Tes koneksi** (`ValidateCredentialsAsync`), preset **Standar** / **Cepat** yang mengikuti provider (SaladCloud: RTX 5080 / RTX 5090 dengan priority medium; RunPod: RTX PRO 4000 Blackwell / RTX PRO 4500 Blackwell; GPUtw: RTX 4090 / RTX 5090), tombol **Perbarui Harga & Stok** (`GetLivePricingAsync` → badge `LIVE`/`ESTIMASI` + stok), dan daftar GPU berkelompok per arsitektur (`Blackwell · sm_120` / `Ada · sm_89`) dalam baris radio bergaya DTractor Desktop. GPU yang stoknya habis dinonaktifkan dan ditolak saat mulai.
- **Image** tidak punya halaman/menu sendiri: 3 tag terbaru diambil dari Docker Hub, tag terbaru dipilih otomatis saat startup dan sebelum setiap mulai OCR, dan tag aktif ditampilkan di kartu status provider pada sidebar.
- **Tentang & Kredit** — kredit upstream, disclaimer, privasi, auto-stop, dan lisensi.

Settings disimpan saat pindah halaman, mulai OCR, dan saat aplikasi ditutup. Saat job berjalan dan window ditutup, `CloseCoordinator` menahan semua permintaan close berulang sampai `ShutdownAsync` (cancel + tunggu auto-stop) selesai.

## Alur job OCR

1. `MainViewModel` memvalidasi input (kredensial provider, folder, tag image, DPI 50–300, concurrency 1–16), menyimpan settings, lalu memanggil `OcrJobService.RunAsync`.
2. `InputFileDiscovery` mengumpulkan `.pdf` dan gambar (`.png`, `.jpg`, `.jpeg`, `.webp`, `.bmp`, `.tif`, `.tiff`) secara opsional rekursif; file > 50 MB langsung ditandai gagal dan tidak diunggah. `PdfInspector` menghitung estimasi halaman PDF untuk progres; gambar dihitung 1 halaman.
3. Box API key dibuat acak per sesi (32 byte → 64 hex). `ICloudProvider.BuildEnvironment` menyuntikkan `TURBOOCR_API_KEY`. Desktop juga menyuntikkan `PIPELINE_POOL_SIZE` berdasarkan VRAM GPU terpilih: **8 GB→1, 12 GB→2, 16 GB→2, 24 GB→3, 32 GB ke atas→4** (override eksplisit dari kode desktop, bukan auto-detect image).
4. `ICloudProvider.CreateWorkspaceAsync` membuat resource GPU:
   - **SaladCloud**: `POST /organizations/{org}/projects/{project}/containers` (`autostart_policy=false`, `restart_policy=never`, `networking.auth=false`, port `8090`), tunggu status pending selesai, lalu `POST .../start`. Probe: startup `GET /health/ready` (initial 30s, period 5s, failure threshold 20, timeout 10s); readiness `GET /health/live` (initial 5s, period 5s, failure threshold 3, timeout 5s).
   - **RunPod**: `POST /v2/pods` (image, GPU, disk, port `8090/http`, env). Proxy URL `https://<pod-id>-8090.proxy.runpod.net`.
   - **GPUtw**: `GET /gpus/active` → `GET /nodes/available?catalogId=…` → `POST /instances/create` (custom image, env, `webUiPort`/port `8090`, profil GPU 1 offer). Setelah `RUNNING`, `PATCH /instances/{id}/ports` membuka port `8090` publik (`catalog:read`, `instances:read`, `instances:create`, `instances:manage`, `ports:manage`). Proxy URL `https://8090-<instance-id>.gputw.ai`.
5. `OcrJobService` menunggu `GET /health/ready` di URL proxy hingga siap (poll dengan timeout). Selama menunggu, status instance dicek berkala lewat `ICloudProvider.HasActiveInstanceAsync` (SaladCloud: `GET /containers/{id}/instances`, state aktif `allocating/downloading/creating/running/starting`; RunPod: status pod; GPUtw: `GET /instances/{id}`, status `DEPLOYING`/`RUNNING` aktif); bila instance tidak aktif 2× berturut-turut sebelum siap, box dianggap gagal startup, dihapus, dan dibuat box baru (maks. 3 percobaan; timeout box yang masih aktif tidak di-retry). Setelah siap, file diproses dengan `SemaphoreSlim` sebesar concurrency.
   - JSON PDF: `POST /ocr/pdf?mode=ocr&layout=1&tables=1&dpi={dpi}` → simpan raw JSON ke `json/<rel>.json`.
   - JSON gambar: `POST /ocr/raw?layout=1&tables=1` dengan `Content-Type` gambar → respons satu halaman dinormalisasi ke `{"pages":[...]}` lalu disimpan ke `json/<rel>.json`.
   - Markdown PDF: `POST /ocr/pdf?markdown=1&as_pages=1&dpi={dpi}&mode=ocr` → gabungkan `pages[].markdown` menjadi `markdown/<rel>.md`.
   - Markdown gambar: `POST /ocr/markdown?embed=1` → simpan respons `text/markdown` ke `markdown/<rel>.md`.
   - Both: Markdown dulu, lalu JSON; 2 unit progres per halaman (gambar = 1 halaman).
   - `HttpTurboOcrClient` mengirim `Authorization: Bearer <TURBOOCR_API_KEY>`, retry status 429/500/502/503/504 serta timeout/jaringan (exponential backoff, menghormati `Retry-After`), dan tidak pernah menulis API key ke pesan error.
6. Di blok `finally`, box **langsung dihapus** secara seragam untuk semua provider lewat `TerminateWorkspaceAsync` (SaladCloud: `DELETE` container group; RunPod: `DELETE` pod; GPUtw: `POST /instances/delete`, termasuk retry `abandonMaintenance` bila instance sedang maintenance), retry 3×. Tidak ada fallback stop; bila tetap gagal, ringkasan berisi peringatan untuk menghapus manual di dashboard provider. Ringkasan memuat jumlah file/halaman/halaman bertabel/gagal, file 0 tabel, durasi proses, durasi billing, dan biaya. Untuk GPUtw, `OcrJobService` mengambil billing ledger aktual dari `GET /instances/{id}/runs` setelah cleanup (masih bisa diakses untuk instance TERMINATED), lalu memakai Σ `durationSec` dan Σ `durationSec × hourlyRate / 3600` dengan `BillingSource = Provider`; fallback lokal memakai waktu box merespons. Provider lain memakai estimasi lokal: RunPod = waktu request create; SaladCloud = `update_time` instance state Starting/Running dari `/containers/{id}/instances` (fallback waktu endpoint merespons).

## Kontrak output

- JSON ditulis apa adanya dari server untuk PDF, dan envelope `pages[]` hasil normalisasi untuk gambar (UTF-8, compact) agar struktur `pages[].results/layout/tables` seragam.
- Markdown diambil dari `pages[].markdown` lalu digabung dengan pemisah dua newline (`\n\n`) dan newline akhir; tabel sudah berupa `<table>` dari TurboOCR.
- Subfolder relatif input dipertahankan di bawah `json/` atau `markdown/` untuk mencegah tabrakan nama.

## Settings & keamanan

- Settings lokal JSON camelCase di `AppDataPaths.SettingsFilePath()`; `JsonSettingsStore.Save` menulis secara atomik lewat file sementara di folder yang sama (mode `0600` sejak dibuat di Unix) lalu rename.
- API key provider hanya disimpan di file lokal; tidak ada logging header/nilai secret.
- Box API key tidak pernah disimpan ke settings; hanya di memori selama run.
- PDF diunggah hanya ke provider yang dipilih; tidak ada telemetry.

## Provider baru

Tambahkan adapter baru yang mengimplementasikan `ICloudProvider` dengan pola yang sama (credential validation, create, get, start/stop/terminate, `BuildEnvironment`, `BuildProxyHeaders`). Jangan menambah input custom endpoint/URL manual; daftarkan adapter di `App.axaml.cs` dan `Program.cs` (MCP), lalu tambahkan test seperti `SaladCloudProviderTests`/`RunPodProviderTests`/`GpuTwProviderTests`.
