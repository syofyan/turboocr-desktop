using Avalonia.Media;

namespace TurboOcr.Desktop.ViewModels;

/// <summary>Palet brush untuk binding state GPU (gaya kartu GPU DTractor Desktop).</summary>
public static class UiPalette
{
    public static readonly IBrush White = new SolidColorBrush(Color.Parse("#FFFFFF"));
    public static readonly IBrush Primary = new SolidColorBrush(Color.Parse("#2563EB"));
    public static readonly IBrush PrimaryHover = new SolidColorBrush(Color.Parse("#1D4ED8"));
    public static readonly IBrush PrimarySoft = new SolidColorBrush(Color.Parse("#EFF6FF"));
    public static readonly IBrush Slate900 = new SolidColorBrush(Color.Parse("#0F172A"));
    public static readonly IBrush Slate700 = new SolidColorBrush(Color.Parse("#334155"));
    public static readonly IBrush Slate600 = new SolidColorBrush(Color.Parse("#475569"));
    public static readonly IBrush Slate500 = new SolidColorBrush(Color.Parse("#64748B"));
    public static readonly IBrush Slate300 = new SolidColorBrush(Color.Parse("#CBD5E1"));
    public static readonly IBrush Slate200 = new SolidColorBrush(Color.Parse("#E2E8F0"));
    public static readonly IBrush Slate100 = new SolidColorBrush(Color.Parse("#F1F5F9"));
    public static readonly IBrush Slate50 = new SolidColorBrush(Color.Parse("#F8FAFC"));
    public static readonly IBrush Success = new SolidColorBrush(Color.Parse("#059669"));
    public static readonly IBrush SuccessSoft = new SolidColorBrush(Color.Parse("#D1FAE5"));
    public static readonly IBrush Warning = new SolidColorBrush(Color.Parse("#B45309"));
    public static readonly IBrush WarningSoft = new SolidColorBrush(Color.Parse("#FEF3C7"));
    public static readonly IBrush Danger = new SolidColorBrush(Color.Parse("#DC2626"));
    public static readonly IBrush DangerSoft = new SolidColorBrush(Color.Parse("#FEE2E2"));
    public static readonly IBrush Indigo = new SolidColorBrush(Color.Parse("#4F46E5"));
    public static readonly IBrush IndigoSoft = new SolidColorBrush(Color.Parse("#EEF2FF"));
    public static readonly IBrush Teal = new SolidColorBrush(Color.Parse("#0F766E"));
    public static readonly IBrush TealSoft = new SolidColorBrush(Color.Parse("#CCFBF1"));
}
