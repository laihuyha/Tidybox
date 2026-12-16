using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Tidybox.Data;

namespace Tidybox.Tests;

internal sealed class ManualClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 8, 8, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class FixedDbFactory(DbContextOptions<TidyboxDb> options) : IDbContextFactory<TidyboxDb>
{
    public TidyboxDb CreateDbContext() => new(options);
}

internal sealed class SqliteTestDb : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public SqliteTestDb()
    {
        _connection.Open();
        Options = new DbContextOptionsBuilder<TidyboxDb>().UseSqlite(_connection).Options;
        using var db = Create();
        db.Database.Migrate();
    }

    public DbContextOptions<TidyboxDb> Options { get; }
    public FixedDbFactory Factory => new(Options);
    public TidyboxDb Create() => new(Options);
    public void Dispose() => _connection.Dispose();
}
