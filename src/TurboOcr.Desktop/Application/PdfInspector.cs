using System.Text;
using System.Text.RegularExpressions;

namespace TurboOcr.Desktop.Application;

/// <summary>
/// Penghitung jumlah halaman PDF secara heuristik (scan objek /Type /Page pada byte stream).
/// Cukup untuk estimasi progres; bila 0, pemanggil memakai fallback 1.
/// </summary>
public static class PdfInspector
{
    static readonly Regex PageObjRegex = new(@"/Type\s*/Page(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    const int CarrySize = 64;

    public static async Task<int> CountPagesAsync(string path, CancellationToken ct = default)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        return await CountPagesAsync(fs, ct).ConfigureAwait(false);
    }

    public static async Task<int> CountPagesAsync(Stream stream, CancellationToken ct = default)
    {
        var buffer = new byte[64 * 1024];
        var carry = Array.Empty<byte>();
        long totalRead = 0;
        long lastCountedEnd = 0;
        var count = 0;

        while (true)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (n == 0) break;
            totalRead += n;

            var combined = new byte[carry.Length + n];
            Buffer.BlockCopy(carry, 0, combined, 0, carry.Length);
            Buffer.BlockCopy(buffer, 0, combined, carry.Length, n);

            var text = Encoding.Latin1.GetString(combined);
            var combinedStart = totalRead - combined.Length;
            foreach (Match m in PageObjRegex.Matches(text))
            {
                // Match yang berakhir tepat di ujung chunk ditunda: karakter berikutnya
                // (mis. 's' pada /Pages) belum terlihat.
                var atBoundary = m.Index + m.Length == combined.Length;
                var absEnd = combinedStart + m.Index + m.Length;
                if (atBoundary || absEnd <= lastCountedEnd) continue;
                count++;
                lastCountedEnd = absEnd;
            }

            var keep = Math.Min(CarrySize, combined.Length);
            carry = combined[^keep..];
        }

        if (carry.Length > 0)
        {
            var text = Encoding.Latin1.GetString(carry);
            var start = totalRead - carry.Length;
            foreach (Match m in PageObjRegex.Matches(text))
            {
                var absEnd = start + m.Index + m.Length;
                if (absEnd <= lastCountedEnd) continue;
                count++;
                lastCountedEnd = absEnd;
            }
        }

        return count;
    }
}
