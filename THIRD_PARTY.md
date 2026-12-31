# Third-Party Notices & Credits

TurboOCR Desktop is an independent open-source project (MIT, see [LICENSE](LICENSE)).
**It is not affiliated with, endorsed by, or an official product of the upstream TurboOCR project.**

## OCR engine & container image

- **TurboOCR upstream** — <https://github.com/aiptimizer/TurboOCR>
  - License: MIT
  - Credit: OCR engine (C++/CUDA/TensorRT, PP-OCR) used inside the TurboOCR container.
- **Base container image** — `ghcr.io/aiptimizer/turboocr:v3.5.6`
  - Built and published by the TurboOCR upstream project (see repository above).
- **Docker image used by this app** — `kapteng/dtractor-turboocr`
  - Docker Hub: <https://hub.docker.com/r/kapteng/dtractor-turboocr>
  - Built on top of `ghcr.io/aiptimizer/turboocr:v3.5.6` with TensorRT engines and an API-key-protected HTTP entrypoint (port 8090).
  - Tags are listed by the app from the public Docker Hub API; the latest tag is selected automatically (fallback tag is `v1.0.5`).

## Runtime libraries

| Library | Version | License | Project |
|---|---:|---|---|
| .NET / ASP.NET Core runtime libraries | 10.0 | MIT | <https://github.com/dotnet/runtime> |
| Avalonia | 12.1.6 | MIT | <https://github.com/AvaloniaUI/Avalonia> |
| Avalonia.Desktop | 12.1.6 | MIT | <https://github.com/AvaloniaUI/Avalonia> |
| Avalonia.Themes.Fluent | 12.1.6 | MIT | <https://github.com/AvaloniaUI/Avalonia> |
| Avalonia.Fonts.Inter | 12.1.6 | MIT (font: SIL OFL 1.1) | <https://github.com/AvaloniaUI/Avalonia> |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | <https://github.com/CommunityToolkit/dotnet> |

## Test-only libraries (not redistributed with the app)

| Library | Version | License |
|---|---:|---|
| Microsoft.NET.Test.Sdk | 17.14.1 | MIT |
| xunit | 2.9.3 | Apache-2.0 |
| xunit.runner.visualstudio | 3.1.4 | Apache-2.0 |

## Cloud providers

TurboOCR Desktop talks directly to the user's own accounts at:

- **SaladCloud** — <https://salad.com> (API: Container Groups)
- **RunPod** — <https://runpod.io> (API: Pods v2)

API keys and billing remain the user's responsibility. This project is not affiliated with SaladCloud or RunPod.

## Fonts and trademarks

"TurboOCR" refers to the upstream open-source project. All other trademarks are the property of their respective owners. The Inter font bundled via Avalonia.Fonts.Inter is licensed under the SIL Open Font License 1.1.
