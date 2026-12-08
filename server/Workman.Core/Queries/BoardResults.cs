using Workman.Core.Domain;

namespace Workman.Core.Queries;

/// <summary>
/// The read side the renderers consume. Every record here is the shape of one rendered block, not a
/// row of a table: these exist because <see cref="WorkmanQueries"/> answers "what is actionable"
/// and "what is unclosed", and <c>work_brief</c> additionally needs the constraints, the notes and
/// the last piece of evidence in scope.
/// </summary>
public sealed record ScopeRef(
    Guid Id,
    Guid WorkspaceId,
    string Ref,
    string Kind,
    string Title,
    string? Intent,
    ItemStatus Status,
    Guid? RefScopeId,
    Guid? ParentId,
    string? QualifiedRef);

public sealed record ScopeHeader(
    string Kind,
    string Ref,
    string? RunRef,
    string? ProjectRef,
    string? Branch,
    string? Head,
    string? Goal);

public sealed record ConstraintRow(
    string Ref,
    ConstraintKind Kind,
    string Text,
    string? Route,
    string Severity);

public sealed record AssumptionRow(
    string Ref,
    string? QualifiedRef,
    string Statement,
    EvidenceLevel Evidence,
    string? EvidenceNote,
    ReversalCost? Reversal,
    AssumptionState State,
    string? RevisitRef,
    ItemStatus? RevisitStatus,
    DateTimeOffset? RevisitClosedAt,
    Guid? ScopeItemId,
    string Callable,
    DateTimeOffset? RevisitAt = null);

public sealed record NoteRow(
    NoteKind Kind,
    string Body,
    string? ToRef,
    string? ToQualifiedRef,
    string? FromRef,
    Guid Id,
    Guid? ToItemId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? AcknowledgedAt = null);

public sealed record ItemReportRow(
    Guid ItemId,
    int N,
    string Status,
    string? AgentName,
    string? Raw);

public sealed record VerificationRow(
    Guid ItemId,
    string ItemRef,
    string? Command,
    string ResultLine,
    bool Passed,
    VerifyRunner RunBy,
    DateTimeOffset At,
    string? ConfirmedBy,
    string? Quote,
    EvidenceBasis Basis,
    string? Reason,
    string? InheritedFrom);

/// <summary>
/// Per-item evidence and shape for the flag vocabulary of doc 06 §2, keyed by <see cref="Id"/>: a
/// bare ref names one item per run, and keying on it merged twins across runs (ws/10).
/// <see cref="RefShared"/> says the bare ref is not unique in the workspace, so a printed URI or
/// call must carry <see cref="QualifiedRef"/>.
/// </summary>
public sealed record ItemFacts(
    Guid Id,
    string Ref,
    string QualifiedRef,
    bool RefShared,
    int CriteriaTotal,
    int CriteriaChecked,
    int VerificationsPassed,
    int OrchestratorVerifications,
    string? Commit,
    long OpenChildren,
    bool ReviewRequired,
    bool RequiresVerify,
    string? Severity,
    string? ParentRef,
    DateTimeOffset? StartedAt,
    bool Moved,
    string? HeldBy,
    string? VerifyCmd,
    bool VerifyManual,
    int Confirmations,
    int Substitutes,
    int Inherits,
    string? LastHolder,
    DateTimeOffset? LapsedAt,
    string? FollowUp = null);

public sealed record BlockerRow(
    string FindingRef,
    string QualifiedRef,
    string FindingTitle,
    string? TargetRef,
    Guid FindingId,
    string? TargetQualifiedRef = null);

public sealed record BlockedRow(
    Guid ItemId,
    string Ref,
    string BlockedByRef,
    Guid? RefScopeId,
    Guid BlockedById,
    Guid? BlockedByScopeId);

public sealed record ClaimRow(
    string ItemRef,
    string QualifiedRef,
    string AgentName,
    DateTimeOffset ExpiresAt,
    string? Tree,
    Guid ItemId,
    bool Unattended,
    Guid? RunId,
    string? RunRef,
    string? RunQualifiedRef);

/// <summary>
/// doc 16 §2 — an <c>in_progress</c> item no live claim holds: who held it last and when that lease lapsed. Offered
/// by <c>work_next</c> and the brief as resume or take over, never as fresh work.
/// </summary>
public sealed record UnattendedRow(
    Guid Id,
    string Ref,
    string QualifiedRef,
    string Kind,
    string Title,
    string? VerifyCmd,
    string Holder,
    DateTimeOffset LapsedAt,
    string? Tree);

/// <summary>
/// A lease the watch floor shows (doc 13): the claim itself, plus the title and qualified ref a
/// human needs to know what is being worked on. <see cref="ExpiresAt"/> is the instant, never a
/// remaining duration — the client counts down against it, and a number computed here is wrong by
/// the time it is read.
/// </summary>
public sealed record LiveClaimRow(
    string ItemRef,
    string QualifiedRef,
    string Title,
    string AgentName,
    DateTimeOffset ExpiresAt);

public sealed record StaleRow(string Ref, string QualifiedRef, DateTimeOffset StartedAt, Guid Id);

/// <summary>One entry of the dashboard's project switcher (doc 13), with the runs under it.</summary>
public sealed record ProjectRow(
    Guid Id,
    string Ref,
    string Title,
    ItemStatus Status,
    int RunCount,
    DateTimeOffset? ArchivedAt,
    DateTimeOffset? LastActivityAt,
    int OpenRuns);

/// <summary>A phase with nothing left to do and no gate recorded against it (doc 07 §2).</summary>
public sealed record GateRow(string PhaseRef, string QualifiedRef, int TaskCount);

/// <summary>
/// One item closed without the orchestrator verification doc 07 §3 demands. A bare ref would do for
/// the rendered line, which is always read inside one run — but not for doc 13's queue, which
/// spans every run under a project and where <c>phase-4</c> names four different phases.
/// </summary>
public sealed record UnverifiedRow(string Ref, string QualifiedRef, Guid Id, DateTimeOffset? ClosedAt);

/// <summary>A close that rests on a person's confirmation (mcp-fit/4): who confirmed it, and their latest words.</summary>
public sealed record ConfirmedRow(
    string Ref,
    string QualifiedRef,
    Guid Id,
    DateTimeOffset? ClosedAt,
    string ConfirmedBy,
    string Quote);

/// <summary>A close that rests on a substitute or an inherited verification (doc 16 §3): its basis, and what it stood on.</summary>
public sealed record DeviatedRow(
    string Ref,
    string QualifiedRef,
    Guid Id,
    DateTimeOffset? ClosedAt,
    EvidenceBasis Basis,
    string? Command,
    string? Reason,
    string? InheritedFrom);

/// <param name="Count">How many identical refusals a <c>refused</c> event stands for (doc 16 §4); 1 for every other kind.</param>
public sealed record EventRow(
    long Seq,
    string? ItemRef,
    DateTimeOffset At,
    string Actor,
    ActorRole Role,
    string Kind,
    string? Summary,
    int Count = 1);

/// <summary>One journalled refusal under an audit's scope: its tool, its reason codes, and how many it stands for.</summary>
public sealed record RefusalTallyRow(string Tool, string[] Codes, int Count);

public sealed record CriterionRow(Guid ItemId, string ItemRef, int Seq, string Text, bool Checked, string? Evidence);

public sealed record LinkRow(
    Guid FromId, Guid ToId, string FromRef, string ToRef, LinkType Type, ItemStatus FromStatus, Guid? FromScopeId, Guid? ToScopeId);

public sealed record AuditRow(string Check, string Ref, string Problem, string Route);
