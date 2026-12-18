using System.Numerics;

namespace MahjongXiv.Windows;

/// <summary>Color tokens and animation helpers for the advisor window and board overlay.</summary>
internal static class Styling
{
    public static readonly Vector4 Accent          = new(0.62f, 0.42f, 0.96f, 1.00f);
    public static readonly Vector4 AccentSoft      = new(0.78f, 0.60f, 1.00f, 1.00f);
    public static readonly Vector4 AccentMint      = new(0.46f, 0.86f, 0.66f, 1.00f);
    public static readonly Vector4 AccentMintSoft  = new(0.66f, 0.96f, 0.80f, 1.00f);
    public static readonly Vector4 AccentAmber     = new(0.92f, 0.74f, 0.34f, 1.00f);
    public static readonly Vector4 AccentAmberSoft = new(1.00f, 0.86f, 0.52f, 1.00f);
    public static readonly Vector4 AccentRose      = new(0.93f, 0.42f, 0.50f, 1.00f);
    public static readonly Vector4 AccentBlueSoft  = new(0.62f, 0.82f, 1.00f, 1.00f);

    public static readonly Vector4 TextStrong    = new(0.96f, 0.96f, 0.97f, 1.00f);
    public static readonly Vector4 TextSecondary = new(0.82f, 0.84f, 0.88f, 1.00f);
    public static readonly Vector4 TextDim       = new(0.67f, 0.70f, 0.75f, 1.00f);
    public static readonly Vector4 TextMuted     = new(0.50f, 0.53f, 0.58f, 1.00f);

    public const float TileRounding = 4f;

    public const double PulseMedium = 800.0;
    public const double PulseBreath = 2600.0;
    public const double PulseCalm   = 1900.0;

    public static float Pulse(double periodMs = PulseMedium)
    {
        double t = (Environment.TickCount64 % periodMs) / periodMs;
        return (float)((Math.Sin(t * Math.PI * 2.0) + 1.0) * 0.5);
    }

    public static Vector4 WithAlpha(Vector4 c, float a) => c with { W = a };
}
