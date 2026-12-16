using System.Net;
using System.Net.Sockets;

namespace Tidybox;

public sealed record AppPaths(string Root)
{
    public string Database => Path.Combine(Root, "tidybox.db");
    public string Keys => Path.Combine(Root, "keys");
    public string ClientSecret => Path.Combine(Root, "client_secret.json");
    public string ClaudeConfig => Path.Combine(Root, "claude-config");
    public string AiWorkDir => Path.Combine(Root, "ai");

    public static AppPaths FromConfig(IConfiguration config)
    {
        var root = config["Tidybox:DataDir"] is { Length: > 0 } dir
            ? Path.GetFullPath(dir)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tidybox");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + Path.DirectorySeparatorChar;
        // Other local users must not be able to plant settings, hooks or keys in here.
        if (!root.StartsWith(profile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Tidybox:DataDir must be inside {profile}");
        var paths = new AppPaths(root);
        foreach (var d in new[] { paths.Root, paths.Keys, paths.ClaudeConfig, paths.AiWorkDir })
            Directory.CreateDirectory(d);
        // Outside Windows the token keys are not encrypted at rest (no DPAPI), so nobody but this user may enter the folder.
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(paths.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return paths;
    }
}

public sealed class AppUrls
{
    public const string DefaultHost = "127.0.0.1";
    public const int DefaultPort = 5178;
    public const string CallbackPath = "/oauth/callback";

    public AppUrls(int port, string host = DefaultHost)
    {
        Port = port;
        Address = ParseLoopback(host);
        Origin = $"http://{Address}:{port}";
        AllowedHosts = [Address.ToString(), "localhost"];
        AllowedOrigins = new HashSet<string>(AllowedHosts.Select(h => $"http://{h}:{port}"), StringComparer.OrdinalIgnoreCase);
    }

    public int Port { get; }
    public IPAddress Address { get; }
    public string Origin { get; }
    public string OAuthRedirect => $"{Origin}{CallbackPath}";
    public IReadOnlyList<string> AllowedHosts { get; }
    public IReadOnlySet<string> AllowedOrigins { get; }

    public static AppUrls FromConfig(IConfiguration config) =>
        new(config.GetValue("Tidybox:Port", DefaultPort), config["Tidybox:Host"] is { Length: > 0 } host ? host : DefaultHost);

    private static IPAddress ParseLoopback(string host) =>
        IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && IPAddress.IsLoopback(ip)
            ? ip
            : throw new InvalidOperationException(
                $"Tidybox:Host must be an IPv4 loopback address (127.x.x.x), got '{host}': the API has no login and Google only accepts loopback redirects for desktop clients.");
}
