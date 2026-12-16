using Microsoft.AspNetCore.Http.HttpResults;
using Tidybox.Rules;

namespace Tidybox.Accounts;

public sealed record AccountFailure(string AccountId, string Reason);

public sealed record PerAccountTotal(int Applied, int Skipped, IReadOnlyList<AccountFailure> Failed);

// The same Gmail work account by account: one that fails is reported and the rest still go through.
public static class PerAccount
{
    public const string AccountGone = "Không còn tài khoản này.";
    public const string Unexpected = "Tidybox gặp lỗi ở tài khoản này, xem log.";

    public static async Task<PerAccountTotal> ApplyAsync(
        IEnumerable<string> accountIds, Func<string, Task<IResult>> work, ILogger log, CancellationToken ct)
    {
        var (applied, skipped) = (0, 0);
        var failed = new List<AccountFailure>();
        foreach (var accountId in accountIds)
        {
            IResult result;
            try
            {
                result = await work(accountId);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "Work on account {AccountId} failed; carrying on with the others", accountId);
                failed.Add(new AccountFailure(accountId, Unexpected));
                continue;
            }

            if (result is Ok<ApplyOutcome> { Value: { } outcome })
                (applied, skipped) = (applied + outcome.Applied, skipped + outcome.Skipped);
            else
                failed.Add(new AccountFailure(accountId, ReasonOf(result)));
        }
        return new PerAccountTotal(applied, skipped, failed);
    }

    public static string ReasonOf(IResult result) => (result as ProblemHttpResult)?.ProblemDetails.Detail ?? AccountGone;
}
