using System.Text;

namespace LoupixDeck.LoupedeckDevice.MxKeypad;

/// <summary>
/// Writes every HID report to and from the keypad to the log when the environment variable
/// LOUPIXDECK_DEBUG_HID is 1. The driver was written without the keypad and has run on one
/// under Windows only, so this is how an owner can show what theirs sends.
/// </summary>
public static class MxKeypadTrace
{
    /// <summary>How much of an image report is shown: its header and the start of the JPEG.</summary>
    private const int ImageBytesShown = 24;

    public static bool Enabled { get; } = Environment.GetEnvironmentVariable("LOUPIXDECK_DEBUG_HID") == "1";

    public static void Out(ReadOnlySpan<byte> report)
    {
        if (Enabled)
            Console.WriteLine($"[MxKeypad] > {Format(report)}");
    }

    public static void In(ReadOnlySpan<byte> report)
    {
        if (Enabled)
            Console.WriteLine($"[MxKeypad] < {Format(report)}");
    }

    /// <summary>
    /// The report as hex bytes. An image report is cut after its header, and the zeros that
    /// pad any other report to its length are left out; the full length follows either way.
    /// </summary>
    public static string Format(ReadOnlySpan<byte> report)
    {
        int shown = report.Length;
        if (report.Length > 0 && report[0] == MxKeypadProtocol.ImageReportId)
        {
            shown = Math.Min(shown, ImageBytesShown);
        }
        else
        {
            while (shown > 4 && report[shown - 1] == 0)
                shown--;
        }

        StringBuilder text = new((shown * 3) + 16);
        for (int i = 0; i < shown; i++)
        {
            if (i > 0)
                text.Append(' ');
            text.Append(report[i].ToString("x2"));
        }

        if (shown < report.Length)
            text.Append(" ...");
        text.Append($" ({report.Length} bytes)");
        return text.ToString();
    }
}
