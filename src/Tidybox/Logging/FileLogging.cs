using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace Tidybox.Logging;

public sealed class FileLogOptions
{
    public bool Enabled { get; init; } = true;
    public LogEventLevel MinimumLevel { get; init; } = LogEventLevel.Information;
    public int RetainedFiles { get; init; } = 14;
    public int FileSizeLimitMb { get; init; } = 20;
}

// Added next to the default providers (never replacing them), so the console and the Windows Event Log stay as they were.
// Only ids and counts are logged anywhere in the app: no subject, sender, snippet, address or token (PRODUCT.md).
public static class FileLogging
{
    public const string Folder = "logs";

    public static WebApplicationBuilder AddTidyboxFileLog(this WebApplicationBuilder builder, AppPaths paths)
    {
        var options = builder.Configuration.GetSection("Tidybox:FileLog").Get<FileLogOptions>() ?? new FileLogOptions();
        if (!options.Enabled) return builder;

        var dir = Path.Combine(paths.Root, Folder);
        Directory.CreateDirectory(dir);
        var logger = new LoggerConfiguration()
            .MinimumLevel.Is(options.MinimumLevel)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("System", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.With<DropRequestPath>()
            // Async: requests and workers hand events to a queue and never wait on the disk. A failing disk only loses log lines.
            .WriteTo.Async(sink => sink.File(
                new CompactJsonFormatter(),
                Path.Combine(dir, "tidybox-.json"),
                fileSizeLimitBytes: options.FileSizeLimitMb * 1024L * 1024,
                rollingInterval: RollingInterval.Day,
                rollOnFileSizeLimit: true,
                retainedFileCountLimit: options.RetainedFiles))
            .CreateLogger();
        builder.Logging.AddSerilog(logger, dispose: true);
        return builder;
    }

    // ASP.NET Core puts the raw path in every request scope; /api/services/{domain} would carry a sender domain. Route templates stay.
    private sealed class DropRequestPath : ILogEventEnricher
    {
        public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory) => logEvent.RemovePropertyIfPresent("RequestPath");
    }
}
