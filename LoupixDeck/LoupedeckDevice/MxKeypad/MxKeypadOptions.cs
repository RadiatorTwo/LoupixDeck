namespace LoupixDeck.LoupedeckDevice.MxKeypad;

/// <summary>
/// The timing of the driver. None of it was measured here; every value is taken from a
/// reference or chosen between two of them, and the tests shorten them.
/// </summary>
public sealed record MxKeypadOptions
{
    /// <summary>How long a HID++ request waits for its answer. Julusian and keydeck both use 500 ms.</summary>
    public int RequestTimeoutMs { get; init; } = 500;

    /// <summary>How long an image packet waits for its answer. keydeck waits 500 ms, mx-keypad 2 s.</summary>
    public int ImageAnswerTimeoutMs { get; init; } = 1000;

    /// <summary>
    /// The shortest time from one image to the next. keydeck found that the screen takes one
    /// update each 33 ms and loses what comes faster.
    /// </summary>
    public int ImageIntervalMs { get; init; } = 34;

    /// <summary>How long to wait before an image the screen was too busy for is sent again.</summary>
    public int BusyRetryDelayMs { get; init; } = 35;

    /// <summary>How often in a row an image is sent again after "busy" before it is given up.</summary>
    public int MaxBusyRetries { get; init; } = 10;

    /// <summary>After this many image packets in a row without an answer, images are sent without
    /// waiting for one.</summary>
    public int MaxMissingAnswers { get; init; } = 3;

    /// <summary>How often the keep-alive is sent (keydeck: every 3 s).</summary>
    public int KeepAliveIntervalMs { get; init; } = 3000;

    /// <summary>For how long each keep-alive holds (keydeck: 10 s, the most the keypad takes).</summary>
    public int KeepAliveMs { get; init; } = MxKeypadProtocol.MaxKeepAliveMs;

    /// <summary>
    /// Sends all changed keys as one image. Off, every key is its own image of one or two
    /// packets, which is the write mx-keypad found reliable; a page change then takes one
    /// <see cref="ImageIntervalMs"/> per key. Set LOUPIXDECK_MX_KEYPAD_SINGLE_KEYS=1 to turn it off.
    /// </summary>
    public bool CombineKeys { get; init; } =
        Environment.GetEnvironmentVariable("LOUPIXDECK_MX_KEYPAD_SINGLE_KEYS") != "1";

    /// <summary>The JPEG quality to start with; it is lowered when an image does not fit.</summary>
    public int JpegQuality { get; init; } = 90;

    /// <summary>How long closing waits for the side buttons to be handed back.</summary>
    public int CloseTimeoutMs { get; init; } = 1000;
}
