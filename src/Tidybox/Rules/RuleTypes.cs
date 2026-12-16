using Tidybox.Ai;
using Tidybox.Data;

namespace Tidybox.Rules;

// Ai null: no mail is queued for AI (tests that are not about AI).
public sealed record RuleOptions(IReadOnlyList<string> PaymentKeywords, int HourlyCap, AiOptions? Ai = null)
{
    public static readonly RuleOptions Default = new(RuleEngine.DefaultPaymentKeywords, 200);

    public static RuleOptions FromConfig(IConfiguration config) => new(
        config.GetSection("Rules:KeepPaymentKeywords").Get<string[]>() is { Length: > 0 } words ? words : RuleEngine.DefaultPaymentKeywords,
        config.GetValue("Rules:HourlyCap", Default.HourlyCap),
        AiOptions.FromConfig(config));
}

// Labels that changed on a stored message since the last round.
public sealed record LabelEdit(Message Message, IReadOnlyList<string> Added, IReadOnlyList<string> Removed);

public sealed record ClassificationBefore(string? Category, string? LabelPath, ClassificationSource Source, int? RuleId, bool NoAi = false)
{
    public static ClassificationBefore? Of(Classification? classification) => classification is null
        ? null
        : new(classification.Category, classification.LabelPath, classification.Source, classification.RuleId, classification.NoAi);
}

// LabelPath and Before go into the action log, for the log screen and for undo.
public sealed record MessageLabelChange(
    Message Message, IReadOnlyList<string> Add, IReadOnlyList<string> Remove, string? LabelPath = null, ClassificationBefore? Before = null);

public static class ActionReasons
{
    public const string Rule = "rule", Preview = "preview", UserMoved = "user-moved", Undo = "undo", Ai = "ai", Review = "review",
        SameKind = "same-kind", Service = "service";

    public static bool CanUndo(string reason) => reason is Rule or Preview or Ai or Review or SameKind or Service;
}
