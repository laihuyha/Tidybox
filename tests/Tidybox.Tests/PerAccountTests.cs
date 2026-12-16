using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Tidybox.Accounts;
using Tidybox.Rules;

namespace Tidybox.Tests;

public sealed class PerAccountTests
{
    [Fact]
    public async Task AddsUpEveryAccount_AndReportsTheOnesThatFail()
    {
        var total = await PerAccount.ApplyAsync(["a", "b", "c", "d"], id => Task.FromResult(id switch
        {
            "a" => Results.Ok(new ApplyOutcome(3, 1)),
            "b" => Results.Problem("Tài khoản cần kết nối lại.", statusCode: StatusCodes.Status409Conflict),
            "c" => Results.NotFound(),
            _ => Results.Ok(new ApplyOutcome(2, 0)),
        }), NullLogger.Instance, CancellationToken.None);

        Assert.Equal((5, 1), (total.Applied, total.Skipped));
        Assert.Equal([new AccountFailure("b", "Tài khoản cần kết nối lại."), new AccountFailure("c", PerAccount.AccountGone)], total.Failed);
    }

    [Fact]
    public async Task OneAccountThrowing_DoesNotStopTheOthers()
    {
        var total = await PerAccount.ApplyAsync(["a", "b"], id =>
            id == "a" ? throw new InvalidOperationException("bug") : Task.FromResult(Results.Ok(new ApplyOutcome(1, 0))),
            NullLogger.Instance, CancellationToken.None);

        Assert.Equal(1, total.Applied);
        Assert.Equal([new AccountFailure("a", PerAccount.Unexpected)], total.Failed);
    }

    [Fact]
    public async Task Shutdown_IsNotSwallowed()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => PerAccount.ApplyAsync(["a"],
            _ => throw new OperationCanceledException(), NullLogger.Instance, cancel.Token));
    }
}
