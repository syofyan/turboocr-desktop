# Security Policy

## Supported versions

Security fixes are provided for the latest released version of TurboOCR Desktop (currently the `0.1.x` line).

## Reporting a vulnerability

Please **do not** open a public issue for security problems.

Use GitHub private vulnerability reporting:
<https://github.com/syofyan/turboocr-desktop/security/advisories/new>

Include as much as you can:

- affected version/commit and operating system,
- reproduction steps or proof of concept,
- impact assessment (e.g. credential exposure, box left running, arbitrary file write),
- any suggested fix.

We aim to acknowledge reports within a few days and will coordinate disclosure.

## Secrets & API keys

- Never paste API keys, box API keys, or private documents into issues, logs, or screenshots.
- Provider API keys are stored only in the local settings file (JSON, mode `0600` on Unix):
  - macOS: `~/Library/Application Support/TurboOcrDesktop/turboocr.desktop.json`
  - Linux: `${XDG_CONFIG_HOME:-~/.config}/turboocr-desktop/turboocr.desktop.json`
  - Windows: `%APPDATA%\TurboOcrDesktop\turboocr.desktop.json`
- The TurboOCR box API key is generated randomly per run (32 random bytes, hex) and injected via `TURBOOCR_API_KEY`; it is never written to settings or logs.
- The app sends no telemetry. Document PDFs are uploaded only to the cloud provider the user selected.
- Before pushing to a public repository, run the secret scan described in [README.md](README.md#secret-scan).

## Known design limits (security-relevant)

- The local settings file is protected by filesystem permissions, not by an OS keychain. Treat access to the user account as access to the keys; revoke keys at the provider if the machine is compromised.
- The box is reachable through a provider-generated public URL protected by the per-run TurboOCR API key. Auto-stop deletes the box directly (SaladCloud container group / RunPod pod) in a `finally` block for both providers, but if the process is killed with `SIGKILL` or the machine loses power mid-run, verify in the provider dashboard that the box is gone.
