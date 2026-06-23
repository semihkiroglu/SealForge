using MudBlazor;

namespace SealForge.Web.Theme;

public static class AppTheme
{
    public static MudTheme Instance { get; } = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = "#6366f1",
            Secondary = "#6b7280",
            Tertiary = "#8b5cf6",
            Info = "#3b82f6",
            Success = "#10b981",
            Warning = "#f59e0b",
            Error = "#ef4444",
            AppbarBackground = "#ffffff",
            AppbarText = "#1a1d23",
            DrawerBackground = "#f8f9fb",
            DrawerText = "#1a1d23",
            Background = "#f1f3f5",
            Surface = "#ffffff",
            DrawerIcon = "#6366f1",
            TextPrimary = "#1a1d23",
            TextSecondary = "#6b7280",
            Dark = "#111318",
            DarkLighten = "#1a1d23",
            LinesDefault = "#e5e7eb",
            LinesInputs = "#d1d5db",
        },
        PaletteDark = new PaletteDark
        {
            Primary = "#818cf8",
            Secondary = "#9ca3af",
            Tertiary = "#a78bfa",
            Info = "#60a5fa",
            Success = "#34d399",
            Warning = "#fbbf24",
            Error = "#f87171",
            Background = "#0f1117",
            Surface = "#1a1d23",
            DrawerBackground = "#14171c",
            DrawerText = "#e5e7eb",
            AppbarBackground = "#14171c",
            AppbarText = "#e5e7eb",
            DrawerIcon = "#818cf8",
            TextPrimary = "#f3f4f6",
            TextSecondary = "#9ca3af",
            Dark = "#0a0b0f",
            DarkLighten = "#111318",
            LinesDefault = "#2a2d35",
            LinesInputs = "#3a3d45",
        },
        Typography = new Typography
        {
            Default = new DefaultTypography
            {
                FontFamily = new[] { "Inter", "Segoe UI", "Roboto", "sans-serif" },
                FontSize = ".875rem",
                FontWeight = "400",
                LineHeight = "1.5",
            },
            H4 = new H4Typography
            {
                FontSize = "1.5rem",
                FontWeight = "600",
                LineHeight = "1.3",
            },
            H5 = new H5Typography
            {
                FontSize = "1.25rem",
                FontWeight = "600",
                LineHeight = "1.35",
            },
            H6 = new H6Typography
            {
                FontSize = "1.0625rem",
                FontWeight = "600",
                LineHeight = "1.4",
            },
            Subtitle1 = new Subtitle1Typography
            {
                FontSize = ".9375rem",
                FontWeight = "500",
            },
            Subtitle2 = new Subtitle2Typography
            {
                FontSize = ".8125rem",
                FontWeight = "500",
                LineHeight = "1.375",
            },
            Body1 = new Body1Typography
            {
                FontSize = ".875rem",
                FontWeight = "400",
                LineHeight = "1.625",
            },
            Body2 = new Body2Typography
            {
                FontSize = ".8125rem",
                FontWeight = "400",
                LineHeight = "1.5",
            },
            Button = new ButtonTypography
            {
                FontSize = ".875rem",
                FontWeight = "500",
                LineHeight = "1.75",
                TextTransform = "none",
            },
            Caption = new CaptionTypography
            {
                FontSize = ".75rem",
                FontWeight = "400",
            },
            Overline = new OverlineTypography
            {
                FontSize = ".6875rem",
                FontWeight = "600",
                LineHeight = "1.25",
                LetterSpacing = ".08em",
                TextTransform = "uppercase",
            },
        },
        Shadows = new Shadow
        {
            Elevation = new[]
            {
                "none",
                "0 1px 2px 0 rgb(0 0 0 / 0.03), 0 1px 3px 0 rgb(0 0 0 / 0.04)",
                "0 1px 3px 0 rgb(0 0 0 / 0.05), 0 1px 4px 0 rgb(0 0 0 / 0.06)",
                "0 4px 6px -1px rgb(0 0 0 / 0.07), 0 2px 4px -2px rgb(0 0 0 / 0.08)",
                "0 10px 15px -3px rgb(0 0 0 / 0.08), 0 4px 6px -4px rgb(0 0 0 / 0.05)",
                "0 20px 25px -5px rgb(0 0 0 / 0.10), 0 8px 10px -6px rgb(0 0 0 / 0.05)",
                "0 25px 50px -12px rgb(0 0 0 / 0.12)",
            },
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "8px",
            AppbarHeight = "64px",
            DrawerWidthLeft = "260px",
        },
    };
}
