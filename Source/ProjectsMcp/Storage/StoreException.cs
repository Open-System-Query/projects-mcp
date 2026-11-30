using ProjectsMcp.Models;

namespace ProjectsMcp.Storage;

public sealed class StoreException : Exception
{
    public StoreException(
        String code,
        String message,
        Int64? currentVersion = null,
        Int64? currentRevision = null,
        String? holderAgentId = null,
        DateTimeOffset? expiresAtUtc = null,
        List<EventRecord>? recentEvents = null)
        : base(message)
    {
        Code = code;
        CurrentVersion = currentVersion;
        CurrentRevision = currentRevision;
        HolderAgentId = holderAgentId;
        ExpiresAtUtc = expiresAtUtc;
        RecentEvents = recentEvents;
    }

    public String Code { get; }

    public Int64? CurrentVersion { get; }

    public Int64? CurrentRevision { get; }

    public String? HolderAgentId { get; }

    public DateTimeOffset? ExpiresAtUtc { get; }

    public List<EventRecord>? RecentEvents { get; }

    public ErrorPayload ToPayload()
    {
        return new ErrorPayload
        {
            Code = Code,
            Message = Message,
            CurrentVersion = CurrentVersion,
            CurrentRevision = CurrentRevision,
            HolderAgentId = HolderAgentId,
            ExpiresAtUtc = ExpiresAtUtc,
            RecentEvents = RecentEvents
        };
    }
}
