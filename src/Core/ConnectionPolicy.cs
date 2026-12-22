namespace SonnyWave;

internal enum LinkAction { Stay, Attach, Wait }
internal readonly record struct LinkDecision(LinkAction Action, MediaSourceInfo? Choice = null);

// Pure selection policy. No COM calls, UI timer or persistence required to test a sequence.
internal sealed class ConnectionPolicy
{
    public int Generation { get; private set; }
    public bool ManualOther { get; private set; }
    int misses, sequence;
    int? inFlight;
    public int? BeginScan(bool requested)
    {
        if (inFlight.HasValue && !requested) return null;
        return inFlight = ++sequence;
    }
    public bool OwnsScan(int ticket) => ticket == inFlight;
    public void EndScan(int ticket)
    {
        if (OwnsScan(ticket)) inFlight = null;
    }

    public void Restart(bool manualOther = false)
    {
        ++Generation;
        inFlight = null;
        ManualOther = manualOther;
        misses = 0;
    }

    public LinkDecision Evaluate(IEnumerable<MediaSourceInfo> items, MusicApp target, bool autoConnect,
        bool locked, string? current, bool disconnected, bool requested)
    {
        var selected = requested || autoConnect && !ManualOther
            ? MediaSourceInfo.Pick(items, target, requested || locked, current)
            : items.Where(x => x.Id == current).Select(x => (MediaSourceInfo?)x).FirstOrDefault();

        if (selected is MediaSourceInfo choice)
        {
            misses = 0;
            if (choice.Id != current || disconnected || requested)
                return new(LinkAction.Attach, choice);
        }
        else if (requested || current != null && ++misses >= 2)
        {
            misses = 0;
            ManualOther = false;
            return new(LinkAction.Wait);
        }
        return new(LinkAction.Stay);
    }
}
