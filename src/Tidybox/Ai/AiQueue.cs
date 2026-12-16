using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Tidybox.Data;
using Tidybox.Rules;
using Tidybox.Sync;

namespace Tidybox.Ai;

public static partial class AiQueue
{
    // D22: only while AI is on for the whole tool and for the account; a pause still queues.
    public static async Task<bool> AcceptsNewMailAsync(TidyboxDb db, Account account, AiOptions? options, CancellationToken ct) =>
        options is not null && options.IsOn(account)
        && await db.AiStates.AsNoTracking().AnyAsync(s => s.Id == AiState.SingleId && s.Enabled, ct);

    // D18, on top of what already kept the message from the rules (Source=User, SPAM/TRASH, a matching rule).
    public static bool MaySend(Message message) => message.IsInbound && !message.IsDeleted && !LooksLikeCode(message.Subject);

    public static bool LooksLikeCode(string? subject) => subject is not null && CodeWords().IsMatch(Categories.Fold(subject));

    public static void Add(TidyboxDb db, Message message, AiPriority priority, DateTime now)
    {
        db.AiJobs.Add(new AiJob { MessageId = message.Id, Priority = priority, State = AiJobState.Queued, EnqueuedAtUtc = now });
        message.State = MessageState.AiQueued;
    }

    // Matched on the folded subject: lower case, no diacritics.
    [GeneratedRegex(@"\b(ma (xac minh|xac thuc|xac nhan|otp|dang nhap|kich hoat|bao mat)|otp|verification code|security code|one[- ]time (code|password|passcode)|login code|sign[- ]in code|passcode|2fa)\b")]
    private static partial Regex CodeWords();
}
