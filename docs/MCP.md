# MCP Server (AI Agent)

`TurboOcr.Mcp` adalah MCP server lokal (transport **stdio**) agar AI Agent seperti Claude Desktop, Cursor, atau Cline dapat memakai TurboOCR Desktop tanpa membuka GUI. Aplikasi Desktop tetap tersedia terpisah dan berbagi file settings yang sama.

## Ringkasan

- Project: `src/TurboOcr.Mcp` (.NET 10, console `Exe`, package `ModelContextProtocol`).
- Referensi: `TurboOcr.Core` saja (tanpa dependensi Avalonia/UI).
- Transport: **stdio** — stdout khusus protokol MCP, seluruh log ke stderr.
- Kredensial: membaca `turboocr.desktop.json` yang sama dengan Desktop app, atau override lewat environment variable.
- **Default format:** `markdown` jika parameter `format` tidak diisi (`json`/`both` dapat dipilih eksplisit).
- **Default GPU:** jika parameter `gpu` tidak diisi, MCP memakai preset **Standar** sesuai provider: SaladCloud `sm120-5080` (RTX 5080, priority medium), RunPod `sm120-pro4000` (RTX PRO 4000 Blackwell), atau GPUtw `sm89-4090` (RTX 4090). Sebutkan `gpu` untuk memilih GPU tertentu/preset Cepat (`sm120-5090`, `sm120-pro4500`, atau `sm120-5090` untuk GPUtw). GPUtw juga menyediakan pilihan manual `sm120-pro6000` (RTX PRO 6000 96GB); DGX Spark 128GB belum didukung karena ARM64. Priority SaladCloud untuk GPU eksplisit mengikuti settings (`saladPriority`).
- Satu job aktif pada satu waktu; lock file yang sama dipakai Desktop dan MCP.
- Box GPU tetap dihapus otomatis di blok `finally` (sukses, gagal, cancel, timeout).

## Unduh rilis

Sejak rilis yang menyertakan MCP, setiap GitHub Release menyediakan binary siap pakai dengan tag/versi yang sama dengan Desktop:

| Platform | Aset release |
|---|---|
| macOS Apple Silicon | `turboocr-mcp-<versi>-osx-arm64.tar.gz` |
| macOS Intel | `turboocr-mcp-<versi>-osx-x64.tar.gz` |
| Linux x64 | `turboocr-mcp-<versi>-linux-x64.tar.gz` |
| Windows x64 | `turboocr-mcp-<versi>-win-x64.zip` |

Contoh: untuk versi `0.2.2`, aset macOS Apple Silicon bernama `turboocr-mcp-0.2.2-osx-arm64.tar.gz`.

Ekstrak arsip (isi folder `turboocr-mcp/`), lalu arahkan `command` MCP client ke binary `TurboOcr.Mcp` (Windows: `TurboOcr.Mcp.exe`). Checksum tersedia di `SHA256SUMS.txt`.

Contoh langkah di macOS/Linux:

```bash
VERSI="0.2.2" # sesuaikan dengan tag rilis yang diunduh
mkdir -p "$HOME/.local/bin/turboocr-mcp"
tar -xzf "turboocr-mcp-${VERSI}-osx-arm64.tar.gz" -C "$HOME/.local/bin/turboocr-mcp" --strip-components=1
chmod +x "$HOME/.local/bin/turboocr-mcp/TurboOcr.Mcp"
```

## Build / publish

```bash
dotnet build src/TurboOcr.Mcp/TurboOcr.Mcp.csproj -c Release

# publish self-contained untuk mesin saat ini (contoh macOS arm64)
dotnet publish src/TurboOcr.Mcp/TurboOcr.Mcp.csproj \
  -c Release -r osx-arm64 --self-contained true \
  -o publish/mcp
```

Binary: `publish/mcp/TurboOcr.Mcp` (Windows: `TurboOcr.Mcp.exe`).

## Konfigurasi MCP client

Contoh untuk Claude Desktop (`~/Library/Application Support/Claude/claude_desktop_config.json` di macOS):

```json
{
  "mcpServers": {
    "turboocr": {
      "command": "/path/absolut/ke/TurboOcr.Mcp",
      "env": {
        "TURBOOCR_SETTINGS_PATH": "/path/absolut/ke/turboocr.desktop.json"
      }
    }
  }
}
```

Untuk Cursor/Cline, isi `command` dan `env` yang sama pada pengaturan MCP server mereka. Jika `TURBOOCR_SETTINGS_PATH` tidak diisi, MCP membaca lokasi default settings Desktop:

### OpenCode (V2)

OpenCode V2 mendukung MCP lokal lewat `mcp.servers` (bukan `env`, gunakan `environment`).

Tambahkan lewat CLI (disarankan, mempertahankan konfigurasi lain):

```bash
opencode mcp add turboocr --global \
  --env TURBOOCR_SETTINGS_PATH="/path/absolut/ke/turboocr.desktop.json" \
  -- /path/absolut/ke/TurboOcr.Mcp
```

Atau tambahkan manual di config global `~/.config/opencode/opencode.jsonc` (atau project `opencode.jsonc`):

```jsonc
{
  "$schema": "https://opencode.ai/config.json",
  "mcp": {
    "servers": {
      "turboocr": {
        "type": "local",
        "command": ["/path/absolut/ke/TurboOcr.Mcp"],
        "environment": {
          "TURBOOCR_SETTINGS_PATH": "/path/absolut/ke/turboocr.desktop.json"
        },
        "protocol": "legacy"
      }
    }
  }
}
```

Catatan OpenCode:
- Gunakan path absolut pada `command`; kalau ingin memakai `dotnet run --project ...`, set `cwd` ke folder repo.
- `protocol: "legacy"` disarankan agar OpenCode langsung memakai handshake `initialize` standar (server ini memakai SDK MCP 2.5.0); tanpa itu OpenCode mencoba probe revisi 2026-07-28 lalu fallback.
- `codemode` default `true`: tools diakses agent lewat Code Mode (mis. `tools.turboocr.scan_input`). Set `"codemode": false` jika ingin tools tampil langsung di native tool list.
- Perubahan config berlaku live; cek status dengan `opencode mcp list` atau `/mcps` di OpenCode.
- Tools berbayar tetap butuh `start_ocr(..., confirm=true)`; minta agent menampilkan `scan_input`/`estimate_cost` dulu sebelum konfirmasi.

### Lokasi default settings

- macOS: `~/Library/Application Support/TurboOcrDesktop/turboocr.desktop.json`
- Windows: `%APPDATA%\TurboOcrDesktop\turboocr.desktop.json`
- Linux: `~/.config/turboocr-desktop/turboocr.desktop.json`

### Environment variable opsional

| Variable | Fungsi |
|---|---|
| `TURBOOCR_SETTINGS_PATH` | Path file settings JSON |
| `TURBOOCR_PROVIDER` | Override provider (`salad` / `runpod` / `gputw`) |
| `TURBOOCR_RUNPOD_API_KEY` | Override API key RunPod |
| `TURBOOCR_GPUTW_API_KEY` | Override API key GPUtw |
| `TURBOOCR_SALAD_API_KEY` | Override API key SaladCloud |
| `TURBOOCR_SALAD_ORGANIZATION` | Override organisasi SaladCloud |
| `TURBOOCR_SALAD_PROJECT` | Override proyek SaladCloud |
| `TURBOOCR_SALAD_COUNTRY_CODES` | Override daftar country codes |
| `TURBOOCR_SALAD_PRIORITY` | Override priority SaladCloud |

Untuk GPUtw, buat API key dengan scope `catalog:read`, `instances:read`, `instances:create`, `instances:manage`, dan `ports:manage`. API key **tidak pernah** dikembalikan oleh tool. Untuk mengisi kredensial, gunakan Desktop app (halaman Provider GPU) atau file settings/env lokal — jangan mengirim API key melalui chat/agent.

## Tools

| Tool | Kegunaan |
|---|---|
| `scan_input` | Hitung file, PDF vs gambar, estimasi halaman, file >50 MB. Tidak membuat box. |
| `list_providers_gpus` | Provider, GPU, harga live/estimasi, stok, tag image terbaru. |
| `estimate_cost` | Estimasi jumlah file/halaman dan tarif per jam sebelum mulai. |
| `start_ocr` | Mulai job OCR berbayar; wajib `confirm=true`; langsung mengembalikan `job_id`. |
| `get_job_status` | Status, fase, progres file/halaman, ringkasan sementara. |
| `cancel_job` | Batalkan job dan tunggu cleanup box (maks. 30 detik). |
| `get_job_summary` | Ringkasan akhir: sukses/gagal, halaman, durasi, biaya (`billing_source`: `provider` bila memakai ledger GPUtw, atau `calculated`), file. |
| `list_results` | Daftar file hasil relatif terhadap folder output. |
| `read_result` | Baca isi file `.md`/`.json` dengan `offset_chars` dan `max_chars`. |

Status job: `running`, `succeeded`, `completed_with_errors`, `failed`, `cancelled`.

Respons tool berupa JSON. Jika gagal: `{"ok":false,"error":{"code":"...","message":"..."}}` dengan kode seperti `invalid_input`, `invalid_format`, `invalid_dpi`, `confirmation_required`, `credentials_missing`, `gpu_unavailable`, `job_busy`, `job_not_found`, `job_not_completed`, `invalid_path`.

## Alur yang disarankan untuk AI Agent

1. `scan_input(input_directory, include_subfolders)` — yakinkan jumlah file dan estimasi halaman.
2. `list_providers_gpus()` — cek provider/GPU/harga/stok.
3. `estimate_cost(...)` — tampilkan estimasi ke pengguna.
4. Minta persetujuan pengguna, lalu panggil `start_ocr(..., confirm=true)`.
5. Polling `get_job_status(job_id)` sampai status bukan `running`.
6. Panggil `get_job_summary(job_id)`, lalu `list_results` dan `read_result` untuk membaca hasil.
7. Jika perlu berhenti: `cancel_job(job_id)`.

Contoh pemakaian:

```text
scan_input(input_directory="/data/faktur", include_subfolders=true)
list_providers_gpus()
estimate_cost(input_directory="/data/faktur", provider="salad", gpu="sm120-5090", format="markdown")
start_ocr(input_directory="/data/faktur", format="markdown", confirm=true)
get_job_status(job_id="job-...")
get_job_summary(job_id="job-...")
list_results(job_id="job-...")
read_result(job_id="job-...", relative_path="markdown/01-faktur.md", max_chars=20000)
```

## Keamanan & pemulihan

- **Satu job aktif**: lock file `ocr-job.lock` di folder data aplikasi mencegah Desktop dan MCP menjalankan box bersamaan.
- **Orphan cleanup**: saat MCP start, jika ada state job lama (`mcp-job-state.json`) dan lock bebas, MCP mencoba menghapus box lama lewat provider sebelum melayani request.
- **Path**: `read_result` hanya mengizinkan file `.md`/`.json` di dalam folder output job; path traversal ditolak.
- **Privasi**: dokumen tetap diunggah ke GPU cloud (SaladCloud/RunPod/GPUtw). Agent akan membaca hasil OCR; gunakan hanya untuk data yang diizinkan.
