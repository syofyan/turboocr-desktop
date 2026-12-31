#!/usr/bin/env python3
"""Generate a tiny synthetic one-page PDF with a drawn table.

Pure standard library; output is intentionally simple and contains no real data.
Usage: python3 generate_synthetic_pdf.py [output.pdf]
"""
import sys
from pathlib import Path


def build_pdf() -> bytes:
    lines = [
        "BT /F1 14 Tf 50 748 Td (TurboOCR Desktop - Synthetic Table Sample) Tj ET",
        "BT /F1 9 Tf 50 730 Td (Synthetic test document. Not a real invoice. No real personal data.) Tj ET",
    ]
    # Draw a 4-column x 4-row table.
    x0, y0, w, h = 50, 560, 512, 24
    for row in range(5):
        y = y0 + row * h
        lines.append(f"0.6 w 50 {y} m 562 {y} l S")
    for col in range(5):
        x = x0 + col * (w // 4)
        lines.append(f"{x} {y0} m {x} {y0 + 4 * h} l S")

    rows = [
        ["Item", "Qty", "Unit Price", "Amount"],
        ["Synthetic Widget A", "10", "12.50", "125.00"],
        ["Synthetic Widget B", "3", "7.25", "21.75"],
        ["Total", "", "", "146.75"],
    ]
    for r, cells in enumerate(rows):
        y = y0 + (3 - r) * h + 7
        for c, cell in enumerate(cells):
            x = x0 + c * (w // 4) + 6
            lines.append(f"BT /F1 9 Tf {x} {y} Td ({cell}) Tj ET")

    content = ("\n".join(lines) + "\n").encode("latin-1")

    objects = [
        b"<< /Type /Catalog /Pages 2 0 R >>",
        b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] "
        b"/Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
        b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        b"<< /Length " + str(len(content)).encode("ascii") + b" >>\nstream\n" + content + b"endstream",
    ]

    out = bytearray(b"%PDF-1.4\n")
    offsets = [0]
    for i, obj in enumerate(objects, start=1):
        offsets.append(len(out))
        out += f"{i} 0 obj\n".encode("ascii") + obj + b"\nendobj\n"

    xref_pos = len(out)
    out += f"xref\n0 {len(objects) + 1}\n".encode("ascii")
    out += b"0000000000 65535 f \n"
    for off in offsets[1:]:
        out += f"{off:010d} 00000 n \n".encode("ascii")
    out += (
        f"trailer\n<< /Size {len(objects) + 1} /Root 1 0 R >>\n"
        f"startxref\n{xref_pos}\n%%EOF\n"
    ).encode("ascii")
    return bytes(out)


def main() -> None:
    target = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).with_name("sample-table.pdf")
    target.write_bytes(build_pdf())
    print(f"wrote {target} ({target.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
