using Avalonia.Media;

namespace TurboOcr.Desktop.ViewModels;

/// <summary>Palet brush untuk binding state GPU (gaya kartu GPU DTractor Desktop).</summary>
public static class UiPalette
{
    public static readonly IBrush White = new SolidColorBrush(Color.Parse("#FFFFFF"));
    public static readonly IBrush Primary = new SolidColorBrush(Color.Parse("#2D6AE3"));
    public static readonly IBrush PrimaryHover = new SolidColorBrush(Color.Parse("#2357C2"));
    public static readonly IBrush PrimarySoft = new SolidColorBrush(Color.Parse("#EDF4FF"));
    public static readonly IBrush Slate900 = new SolidColorBrush(Color.Parse("#111827"));
    public static readonly IBrush Slate700 = new SolidColorBrush(Color.Parse("#374151"));
    public static readonly IBrush Slate600 = new SolidColorBrush(Color.Parse("#4B5563"));
    public static readonly IBrush Slate500 = new SolidColorBrush(Color.Parse("#6B7280"));
    public static readonly IBrush Slate300 = new SolidColorBrush(Color.Parse("#D1D5DB"));
    public static readonly IBrush Slate200 = new SolidColorBrush(Color.Parse("#E5E9F0"));
    public static readonly IBrush Slate100 = new SolidColorBrush(Color.Parse("#F1F4F9"));
    public static readonly IBrush Slate50 = new SolidColorBrush(Color.Parse("#F8FAFC"));
    public static readonly IBrush Success = new SolidColorBrush(Color.Parse("#0B7A5C"));
    public static readonly IBrush SuccessSoft = new SolidColorBrush(Color.Parse("#E7F7F1"));
    public static readonly IBrush Warning = new SolidColorBrush(Color.Parse("#A15C00"));
    public static readonly IBrush WarningSoft = new SolidColorBrush(Color.Parse("#FFF6E5"));
    public static readonly IBrush Danger = new SolidColorBrush(Color.Parse("#B9382E"));
    public static readonly IBrush DangerSoft = new SolidColorBrush(Color.Parse("#FDF0EF"));
    public static readonly IBrush Indigo = new SolidColorBrush(Color.Parse("#4F5FBF"));
    public static readonly IBrush IndigoSoft = new SolidColorBrush(Color.Parse("#EEF0FB"));
    public static readonly IBrush Teal = new SolidColorBrush(Color.Parse("#1F7A78"));
    public static readonly IBrush TealSoft = new SolidColorBrush(Color.Parse("#E6F5F4"));
}
