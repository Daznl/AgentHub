using System.Text;
using System.Text.RegularExpressions;

namespace AgentHub.Services.Learning;

/// <summary>
/// Text for <c>Learning/</c>: the record lives in a public repository (owner's, 2026-12-16), and what AgentHub writes
/// there is what the orchestrator told the owner, which in past runs held tenant ids, admin account names, sign-in codes
/// and hostnames. <see cref="Redact"/> takes those out; the files' header format is read and written here too.
/// </summary>
public static partial class LearningText
{
    /// <summary>Longest free text kept for one record; the start says what happened.</summary>
    public const int MaxBody = 4000;

    private static readonly (Regex Pattern, string Replacement)[] Rules =
    [
        (Guid(), "<id>"),
        (Url(), "<url>"),
        (Email(), "<email>"),
        (UserPath(), "$1<user>"),
        (AdminAccount(), "<admin account>"),
        (Host(), "<host>"),
        (LongToken(), "<secret>"),
        (SignInCode(), "<code>"),
    ];

    /// <summary><paramref name="text"/> without ids, addresses, hostnames, user paths, admin accounts, codes or long tokens; cut to <see cref="MaxBody"/>.</summary>
    public static string Redact(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var s = text.Replace("\r\n", "\n").Trim();
        foreach (var (pattern, replacement) in Rules) s = pattern.Replace(s, replacement);
        return s.Length <= MaxBody ? s : s[..MaxBody].TrimEnd() + " …";
    }

    /// <summary>A header value: redacted, on one line.</summary>
    public static string Value(string? text) => Regex.Replace(Redact(text), @"\s+", " ");

    /// <summary>A record file: <c>---</c>, one <c>key: value</c> per line, <c>---</c>, then the body.</summary>
    public static string Format(IEnumerable<KeyValuePair<string, string?>> header, string body)
    {
        var sb = new StringBuilder("---\n");
        foreach (var (key, value) in header) sb.Append(($"{key}: {value}").TrimEnd()).Append('\n');
        sb.Append("---\n");
        if (body.Trim().Length > 0) sb.Append(body.Trim()).Append('\n');
        return sb.ToString();
    }

    /// <summary>The header (keys as written, case ignored) and body of a record file; an empty header when there is none.</summary>
    public static (Dictionary<string, string> Header, string Body) Parse(string text)
    {
        var header = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length == 0 || lines[0].Trim() != "---") return (header, text.Trim());
        var i = 1;
        for (; i < lines.Length && lines[i].Trim() != "---"; i++)
        {
            var line = lines[i];
            var hash = line.IndexOf(" #", StringComparison.Ordinal); // a comment after the value
            if (hash >= 0) line = line[..hash];
            var colon = line.IndexOf(':');
            if (colon > 0) header[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        var body = i < lines.Length ? string.Join('\n', lines.Skip(i + 1)).Trim() : "";
        return (header, body);
    }

    /// <summary>A safe file-name part: lower case letters, digits and dashes.</summary>
    public static string Slug(string? text)
    {
        var slug = Regex.Replace((text ?? "").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return slug.Length == 0 ? "step" : slug.Length > 40 ? slug[..40].TrimEnd('-') : slug;
    }

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
    private static partial Regex Guid();

    [GeneratedRegex(@"\bhttps?://[^\s)\]>""'`]+", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    [GeneratedRegex(@"\b[\w.+-]+@[\w-]+(\.[\w-]+)+\b")]
    private static partial Regex Email();

    // C:\Users\name, C:/Users/name, /c/Users/name
    [GeneratedRegex(@"((?:[A-Za-z]:|/[a-z])[\\/]+Users[\\/]+)[^\\/\s""'`]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserPath();

    [GeneratedRegex(@"\b[a-z]+admin-[a-z0-9]+\b", RegexOptions.IgnoreCase)]
    private static partial Regex AdminAccount();

    // three or more labels ending in a common top-level domain: dev hostnames, cloud resource names
    [GeneratedRegex(@"\b[a-z0-9-]+(\.[a-z0-9-]+)+\.(net|com|org|io|au|dev|app|cloud|ms|azure)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Host();

    // mixed-case tokens with digits, 32+ long: keys, secrets (run ids and commit ids are lower case, kept)
    [GeneratedRegex(@"\b(?=[A-Za-z0-9+/_=-]*[A-Z])(?=[A-Za-z0-9+/_=-]*[a-z])(?=[A-Za-z0-9+/_=-]*[0-9])[A-Za-z0-9+/_=-]{32,}")]
    private static partial Regex LongToken();

    // device sign-in codes: 8 or 9 capitals with at least one digit
    [GeneratedRegex(@"\b(?=[A-Z0-9]{8,9}\b)(?=[A-Z0-9]*[0-9])(?=[A-Z0-9]*[A-Z])[A-Z0-9]{8,9}\b")]
    private static partial Regex SignInCode();
}
