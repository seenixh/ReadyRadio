namespace InternetRadio.Services;

/// <summary>
/// How long after a song's title comes the song is heard. Stations send their audio ahead (10 to 20 seconds of it is
/// usual), and the title comes with what's being sent, not with what's being played.
/// </summary>
public static class StreamLead
{
    // What the player holds besides its own buffer (measured: decoding and the sound device)
    private const double Holds = 0.6;
    private const double Most = 60;
    // Each piece of AAC audio comes with a header this long, which the player leaves out of what it says it has taken
    private const int AacHeader = 7;

    /// <param name="read">Bytes the player has got from the station (its counters start over after 4 GB, so only the
    /// difference between them counts).</param>
    /// <param name="taken">Bytes of those it has taken to play.</param>
    /// <param name="aacPieces">For AAC, how many pieces of audio it has taken; otherwise 0.</param>
    /// <param name="bytesPerSecond">How fast it takes them; 0 when it can't say.</param>
    /// <param name="buffer">The player's own buffer, in seconds.</param>
    public static double Seconds(int read, int taken, int aacPieces, double bytesPerSecond, double buffer)
    {
        double waiting = 0;
        if (bytesPerSecond > 1000)
        {
            int headers = unchecked(aacPieces * AacHeader);
            if (headers > 0 && taken > headers) bytesPerSecond *= 1 + (double)headers / taken;
            waiting = Math.Max(0, unchecked(read - taken - headers)) / bytesPerSecond;
        }
        return Math.Min(waiting + buffer + Holds, Most);
    }
}
