# Contributing to TurboOCR Desktop

Thanks for helping! This project is a small .NET 10 + Avalonia desktop app for batch OCR of tabular PDFs using cloud GPUs.

## Development setup

Prerequisites: .NET 10 SDK, Git. `dotnet restore` downloads packages (Avalonia 12.1.6, CommunityToolkit.Mvvm 8.4.2, xUnit).

```bash
git clone https://github.com/syofyan/turboocr-desktop.git
cd turboocr-desktop
dotnet build TurboOcr.Desktop.sln -c Release
dotnet test tests/TurboOcr.Desktop.Tests/TurboOcr.Desktop.Tests.csproj -c Release
dotnet run --project src/TurboOcr.Desktop
```

## Architecture rules

- `Domain/` contains provider-agnostic models and pure behavior (no HTTP, no UI).
- `Application/Ports/` defines `ICloudProvider`, `ITurboOcrClient`, `ISettingsStore`, `IImageTagService`, `IFolderPicker`.
- `Application/` contains use-cases: `OcrJobService`, `InputFileDiscovery`, `OcrOutputLayout`, `PdfInspector`, `CostEstimator`.
- `Infrastructure/` holds adapters: SaladCloud, RunPod, TurboOCR HTTP client, Docker Hub tags, local settings storage.
- `ViewModels/` + `Views/` are Avalonia MVVM. Keep network and filesystem logic out of code-behind.
- **Auto-stop is mandatory and uniform:** every provider adapter must delete its resource directly (SaladCloud container group / RunPod pod) via `TerminateWorkspaceAsync`; `OcrJobService` calls it in a `finally` block (including error and cancellation) with 3 retries. Never make auto-stop optional or replace deletion with a stop-only fallback.
- Never add custom endpoint/external URL input; new providers are added as new `ICloudProvider` adapters with the same lifecycle contract.
- JSON and Markdown outputs come directly from the TurboOCR server; do not convert Markdown from JSON.

## Tests & TDD

- Every behavior change needs a test that failed first and passes after the fix.
- Tests must not require real API keys or network: use `FakeHttp` / fake providers / temp directories.
- Run the full suite before opening a PR; output should be warning-free.
- Cover lifecycle paths: success, per-file failure, provisioning failure, cancellation, cleanup retry/fallback.

## Pull requests

- Keep changes focused; explain the user-facing effect and the verification commands you ran.
- Do not commit API keys, local settings, test result data, or `bin/`/`obj/`.
- Update `README.md` / `THIRD_PARTY.md` when adding dependencies or changing provider/image behavior.
- By contributing, you agree your contributions are licensed under the MIT License.
