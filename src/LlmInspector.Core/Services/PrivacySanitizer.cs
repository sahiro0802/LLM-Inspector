using System.Text.RegularExpressions;

namespace LlmInspector.Core.Services;

/// <summary>
/// Sanitizes logs and exported reports by redacting usernames, absolute local paths,
/// private/Tailscale IPs, and bearer/API tokens.
/// </summary>
public static partial class PrivacySanitizer
{
    public static string Sanitize(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        string result = input;

        string userName = Environment.UserName;
        if (!string.IsNullOrWhiteSpace(userName) && userName.Length >= 2)
        {
            result = result.Replace(userName, "<USER>", StringComparison.OrdinalIgnoreCase);
        }

        result = WindowsUserPathRegex().Replace(result, @"$1<USER>$2");
        result = UnixHomePathRegex().Replace(result, "$1/<USER>");
        result = DrivePathRegex().Replace(result, "<LOCAL_PATH>");
        result = BearerTokenRegex().Replace(result, "$1 <REDACTED>");
        result = ApiKeyRegex().Replace(result, "$1=<REDACTED>");
        result = TailscaleOrPrivateIpRegex().Replace(result, match =>
        {
            string ip = match.Value;
            return ip == "127.0.0.1" ? ip : "<PRIVATE_IP>";
        });

        return result;
    }

    [GeneratedRegex(@"([A-Za-z]:\\Users\\)[^\\/\s""']+(.*)", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsUserPathRegex();

    [GeneratedRegex(@"(/home/|/Users/)[^/\s""']+", RegexOptions.IgnoreCase)]
    private static partial Regex UnixHomePathRegex();

    [GeneratedRegex(@"[A-Za-z]:\\(?:[^\s""'<>|]+\\)*[^\s""'<>|]*", RegexOptions.IgnoreCase)]
    private static partial Regex DrivePathRegex();

    [GeneratedRegex(@"(Bearer|Basic)\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"(api[_-]?key|token|secret|password)\s*[:=]\s*[^\s,;""']+", RegexOptions.IgnoreCase)]
    private static partial Regex ApiKeyRegex();

    [GeneratedRegex(@"\b(?:100\.(?:6[4-9]|[7-9]\d|1[01]\d|12[0-7])\.\d{1,3}\.\d{1,3}|192\.168\.\d{1,3}\.\d{1,3}|10\.\d{1,3}\.\d{1,3}\.\d{1,3}|172\.(?:1[6-9]|2\d|3[0-1])\.\d{1,3}\.\d{1,3})\b")]
    private static partial Regex TailscaleOrPrivateIpRegex();
}
