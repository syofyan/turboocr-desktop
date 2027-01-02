# Berkontribusi ke TurboOCR Desktop

Terima kasih sudah ingin membantu. Proyek ini adalah aplikasi desktop .NET 10 + Avalonia untuk OCR batch PDF dan gambar bertabel dengan GPU cloud (SaladCloud/RunPod/GPUtw), ditambah MCP server lokal `TurboOcr.Mcp` untuk AI Agent.

## Persiapan development

Prasyarat: .NET 10 SDK dan Git.

```bash
git clone https://github.com/syofyan/turboocr-desktop.git
cd turboocr-desktop
dotnet restore TurboOcr.Desktop.sln
dotnet build TurboOcr.Desktop.sln -c Release --no-restore
dotnet test TurboOcr.Desktop.sln -c Release --no-build
```

Menjalankan aplikasi desktop:

```bash
dotnet run --project src/TurboOcr.Desktop -c Release
```

Menjalankan MCP server (stdio, untuk AI Agent):

```bash
dotnet run --project src/TurboOcr.Mcp -c Release
```

## Struktur project

- `src/TurboOcr.Core/` — class library tanpa dependensi UI: `Domain/`, `Application/` (termasuk `OcrJobService`, `ProviderCredentialResolver`, `CostEstimator`), `Infrastructure/` (SaladCloud, RunPod, GPUtw, HTTP client OCR, Docker Hub, settings storage, `JobLock`).
- `src/TurboOcr.Desktop/` — aplikasi Avalonia (ViewModels, Views, port khusus UI seperti `IFolderPicker`, `IFolderOpener`, `IConfirmDialog`, implementasi `ShellFolderOpener`).
- `src/TurboOcr.Mcp/` — MCP server lokal (stdio) yang hanya mereferensikan `TurboOcr.Core` (tools: `scan_input`, `list_providers_gpus`, `estimate_cost`, `start_ocr`, `get_job_status`, `cancel_job`, `get_job_summary`, `list_results`, `read_result`).
- `tests/TurboOcr.Core.Tests/`, `tests/TurboOcr.Desktop.Tests/`, `tests/TurboOcr.Mcp.Tests/`.

## Aturan arsitektur

- `TurboOcr.Core` tidak boleh mereferensikan Avalonia atau API UI.
- `Domain/` berisi model provider-agnostic dan perilaku murni (tanpa HTTP/UI).
- `Application/Ports/` mendefinisikan `ICloudProvider`, `ITurboOcrClient`, `ISettingsStore`, `IImageTagService`; port khusus UI tetap di Desktop.
- `Infrastructure/` berisi adapter provider dan layanan platform.
- `ViewModels/` + `Views/` adalah MVVM Avalonia; logika jaringan/filesystem tidak ditaruh di code-behind.
- **Auto-stop wajib dan seragam:** setiap provider harus menghapus resource langsung (SaladCloud container group / RunPod pod / GPUtw instance) lewat `TerminateWorkspaceAsync`; `OcrJobService` memanggilnya di blok `finally` (termasuk error/cancel/timeout) dengan retry 3×. Jangan membuat auto-stop opsional atau mengganti delete dengan stop.
- Jangan menambah input endpoint/URL manual; provider baru dibuat sebagai adapter `ICloudProvider` dengan kontrak siklus hidup yang sama.
- JSON dan Markdown berasal langsung dari server TurboOCR; jangan mengonversi Markdown dari JSON.
- MCP dan Desktop berbagi `turboocr.desktop.json` dan `JobLock`; hanya boleh ada satu job OCR aktif.

## Test & TDD

- Setiap perubahan perilaku harus punya test yang gagal dulu lalu lulus setelah perbaikan.
- Test tidak boleh membutuhkan API key asli atau jaringan; gunakan fake HTTP/provider, `FakeOcrClient`, dan direktori temp.
- Jalankan seluruh test (Core, Desktop, MCP) sebelum membuka PR; build Release harus tanpa warning (warning diperlakukan sebagai error).
- Cek format dengan `dotnet format TurboOcr.Desktop.sln --verify-no-changes --no-restore` (CI juga menjalankannya).
- Test yang bergantung waktu memakai injeksi `TimeProvider` / `ManualTimeProvider` (`tests/Shared/`); hindari delay nyata untuk timeout atau ticker.
- Cakup jalur lifecycle: sukses, gagal per file, gagal provisioning, auto-retry startup, timeout, cancel, cleanup retry.

## Alur perubahan dan Pull Request

1. Sinkronkan `main`, lalu buat branch baru untuk setiap perubahan (`feat/...`, `fix/...`, `docs/...`, `chore/...`).
2. Commit perubahan dan push branch.
3. Buka Pull Request ke `main`; workflow `build.yml` menjalankan restore, build, dan seluruh test di Ubuntu, Windows, dan macOS.
4. Pastikan semua pemeriksaan lulus, lalu merge.
5. Hapus branch setelah merge.

CI (`build.yml`) berjalan pada Pull Request, push ke `main`, `merge_group`, dan manual (`workflow_dispatch`).

## Rilis

Rilis versi baru melalui **GitHub → Actions → Release → Run workflow**, lalu pilih `patch`, `minor`, atau `major`:

- Workflow menghitung versi dari tag terakhir dan menjalankan seluruh test,
- membangun artefak Desktop (`turboocr-desktop-<versi>-<rid>`) dan binary MCP (`turboocr-mcp-<versi>-<rid>`) untuk `linux-x64`, `win-x64`, `osx-arm64`, `osx-x64`,
- setelah semua artefak berhasil dibuat, menaikkan `<Version>` di `Directory.Build.props`, membuat commit `chore(release): vX.Y.Z`, membuat dan push tag `vX.Y.Z`,
- menerbitkan GitHub Release beserta catatan rilis dan `SHA256SUMS.txt`.

Alternatif manual: naikkan `<Version>` di `Directory.Build.props` ke versi yang sama, commit ke `main`, lalu push tag `v*` (mis. `v0.2.2`); workflow release tetap berjalan tanpa membuat commit versi otomatis. Versi di `Directory.Build.props` harus cocok dengan tag.

Catatan: workflow rilis melakukan push commit versi langsung ke `main` menggunakan `GITHUB_TOKEN`. Jika `main` diberi branch protection/ruleset, izinkan bypass untuk GitHub Actions atau sesuaikan alur rilis.

## Hal yang tidak boleh di-commit

- API key, file settings lokal (`turboocr.desktop.json`), atau data dokumen asli.
- `bin/`, `obj/`, `dist/`, atau hasil build lain.
- Gunakan fixture sintetis untuk test.

Dengan berkontribusi, Anda menyetujui kontribusi dilisensikan di bawah MIT License.
