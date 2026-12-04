using Workman.Core.Domain;

namespace Workman.Core.Queries;

/// <summary>
/// The rows the JSON read API (doc 10) is built from. Keyed by id throughout: a ref is a label, and
/// the API's first rule is that nothing is addressed by one.
/// </summary>
public sealed record RefRow(
    Guid Id,
    Guid WorkspaceId,
    string Ref,
    string Kind,
    string Title,
    string? Intent,
    ItemStatus Status,
    Guid? RefScopeId,
    Guid? ParentId,
    string? QualifiedRef,
    bool RefShared,
    DateTimeOffset OpenedAt,
    string FullRef)
{
    public ScopeRef Scope => new(Id, WorkspaceId, Ref, Kind, Title, Intent, Status, RefScopeId, ParentId, QualifiedRef);
}

/// <summary>The nearest run and project at or above an item.</summary>
public sealed record Placement(Guid ItemId, Guid? RunId, Guid? ProjectId);

/// <summary>A journal event the caller may see, and the run its item is in.</summary>
public sealed record StreamPlacement(Guid? ItemId, Guid? RunId);

/// <summary>doc 10's <c>Rollup</c>: leaf kinds plus empty phases and features, every status including the two that close undone.</summary>
public sealed record LeafRollup(
    Guid Id,
    int Open,
    int InProgress,
    int Blocked,
    int Review,
    int Done,
    int Cancelled,
    int Superseded,
    int FindingsOpen,
    int WaitsOpen)
{
    public int Total => Open + InProgress + Blocked + Review + Done + Cancelled + Superseded;
}

public sealed record ClaimDetail(
    Guid Id,
    Guid ItemId,
    Guid? SessionId,
    string AgentName,
    ActorRole Role,
    string? Tree,
    DateTimeOffset AcquiredAt,
    DateTimeOffset HeartbeatAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? ReleasedAt,
    string? ClaimedBy,
    bool Unattended,
    DateTimeOffset LapsedAt);

public sealed record SessionRow(
    Guid Id,
    string Name,
    ActorRole Role,
    string? ExternalRole,
    string? Origin,
    string? LaunchedBy,
    string? ClaudeSessionId,
    string? Cwd,
    string? Tree,
    string? ClientName,
    string? ClientVersion,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt);

public sealed record SessionTokenRow(Guid Id, string Token);

public sealed record RunRow(
    Guid ProjectId,
    Guid Id,
    string? Branch,
    string? Worktree,
    int ActiveClaims,
    DateTimeOffset? LastEventAt);

public sealed record RunOfProjectRow(Guid ProjectId, Guid RunId);

public sealed record ScopeVerificationRow(Guid ScopeId, bool Passed, DateTimeOffset At, bool Confirmed);

public sealed record RunConfigRow(Guid RunId, string? Branch, string? Worktree);

/// <summary>
/// One row of a run board. <see cref="RollupTotal"/>/<see cref="RollupDone"/> count every descendant
/// (<see cref="WorkmanQueries.Rollup"/>), not only the counted ones an "X of Y" prints: <c>disagrees</c>
/// asks whether anything at all is unclosed below a closed item, as the text surfaces' <c>open</c> flag does.
/// </summary>
public sealed record BoardRow(
    Guid Id,
    Guid? ParentId,
    int Depth,
    decimal Seq,
    string Kind,
    ItemStatus Status,
    ItemResolution? Resolution,
    short Priority,
    string? Severity,
    DateTimeOffset OpenedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? ClosedAt,
    bool HasChildren,
    int CriteriaTotal,
    int CriteriaChecked,
    string? Commit,
    bool? VerificationPassed,
    VerifyRunner? VerificationRunBy,
    DateTimeOffset? VerificationAt,
    bool RequiresVerify,
    bool OrchestratorVerified,
    bool Forced,
    bool UnconsumedNotes,
    int RollupTotal,
    int RollupDone,
    string? VerificationConfirmedBy,
    bool Confirmed,
    bool VerifyManual,
    string? VerificationBasis,
    string? Deviation);

public sealed record ItemDetailRow(
    string? Intent,
    string? VerifyCmd,
    string RiskTags,
    short Priority,
    string? Severity,
    string? Source,
    ItemResolution? Resolution,
    string? ClosedBy,
    DateTimeOffset OpenedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? ClosedAt,
    bool VerifyManual);

public sealed record CriterionDetail(int Seq, string Text, bool Checked, string? Evidence, DateTimeOffset? CheckedAt);

public sealed record ReportRow(
    int Attempt,
    string? AgentName,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    string Status,
    string Files,
    string? Deviations,
    string? Risks,
    string? NotDone,
    string? Raw,
    DateTimeOffset At,
    Guid? SessionId);

public sealed record VerificationDetail(
    string? Command,
    string ResultLine,
    bool Passed,
    string? Counts,
    VerifyRunner RunBy,
    Guid? SessionId,
    string? RedCheck,
    DateTimeOffset At,
    string? ConfirmedBy,
    string? Quote,
    EvidenceBasis Basis,
    string? Reason,
    string? InheritedFrom);

public sealed record ArtifactRow(string Kind, string Value, DateTimeOffset At);

public sealed record ChildRow(Guid Id, int CriteriaTotal, int CriteriaChecked);

public sealed record FindingRow(Guid Id, string? Severity, string? Source);

public sealed record NoteDetail(
    Guid Id,
    NoteKind Kind,
    string Body,
    Guid? FromItemId,
    Guid? ToItemId,
    DateTimeOffset? ConsumedAt,
    DateTimeOffset CreatedAt,
    Guid? SessionId);

public sealed record AssumptionDetail(string Ref, string Statement, AssumptionState State, Guid? RevisitItemId);

public sealed record EventDetail(
    long Seq,
    Guid? ItemId,
    DateTimeOffset At,
    string Actor,
    ActorRole Role,
    string Kind,
    string? Summary,
    string Payload,
    Guid? SessionId,
    int? Count = null);

/// <summary>An inbox candidate the attention queries do not already produce.</summary>
public sealed record WaitingRow(Guid Id, DateTimeOffset Since);

/// <summary>The item columns an inbox row's structured fields read: a finding's source and target, a closer.</summary>
public sealed record InboxFactRow(Guid Id, string? Source, Guid? ParentId, string? ClosedBy);

/// <summary>The reason on the latest transition of an item into <c>blocked</c>.</summary>
public sealed record BlockedReasonRow(Guid ItemId, string? Reason);

public sealed record BacklogRow(Guid Id, Guid? OriginId);

/// <summary>
/// An open item with a due, for the calendar feed: a day as <c>YYYYMMDD</c> with the day after it (the all-day
/// event's exclusive end), or an instant as <c>YYYYMMDDTHHMMSSZ</c> in UTC.
/// </summary>
public sealed record CalendarRow(Guid Id, ItemStatus Status, string? Day, string? DayAfter, string? At);
