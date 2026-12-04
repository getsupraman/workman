namespace Workman.Core.Rendering;

/// <summary>
/// doc 16 §3 — the one wording of evidence that is not the planned check, on every text surface, as
/// <see cref="Confirmed"/> is for a person's word: what was done instead, and why. Never dressed as the plan.
/// </summary>
public static class Deviated
{
    public static string Substitute(string? command, string? reason)
        => $"Substitute: {Glyph.Flat(command)} — {Glyph.Flat(reason)}";

    public static string Inherited(string? source, string? reason)
        => $"Inherited from {Glyph.Flat(source)} — {Glyph.Flat(reason)}";
}
