# Synthetic samples

This folder holds synthetic test PDFs for manual smoke tests only. They contain no real invoice or personal data.

- `generate_synthetic_pdf.py` — pure-standard-library generator for a one-page text/table PDF.
- `sample-table.pdf` — generated sample (one page, drawn table grid + text).

Regenerate:

```bash
python3 generate_synthetic_pdf.py
```

To smoke-test TurboOCR Desktop, copy `sample-table.pdf` into a temporary input folder, run the app with your own SaladCloud/RunPod key, and verify `json/sample-table.json` and/or `markdown/sample-table.md` are written. OCR quality on this simple vector/text PDF is not representative of scanned invoices; it only exercises the end-to-end flow.
