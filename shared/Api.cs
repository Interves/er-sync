namespace Berry;

public enum Status { Waiting, Synced, PcNew, PhoneNew, Conflict, Missing, Error, Offline, Paused }
public enum Choice { Sync, UsePc, UsePhone, Both }

// Immutable from the UI's perspective. Use the id for actions, not the displayed name.
public sealed class Row
{
    internal TransferStats LastSync; // Session only, never part of the pairing or catalog format.
    internal string Version = "", WireId = "";
    public string Id = "", Name = "", PcName = "", PhoneName = "", LocalPath = "", DisplayPath = "", Message = "";
    public long PcSize, PhoneSize, PcTime, PhoneTime; // Unix milliseconds
    public bool Auto, LocalBound, RemoteBound, LocalMissing, RemoteMissing, Queued;
    public Status Status;
}
