using System.Globalization;
using System.Text.RegularExpressions;
using sc2arcade.crawler;

namespace sc2arcade.v2test;

public static partial class V2RequestPolicy
{
    public static DateTimeOffset GetNotBefore(Dictionary<string, string> headers, DateTimeOffset now, bool success)
    {
        // v2 currently omits quota headers. Its draft anonymous budget is 30/10s;
        // retain the production three-second minimum rather than v1's missing-header fallback.
        var lookup = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
        bool hasLimit = lookup.Keys.Any(k => k.Contains("ratelimit", StringComparison.OrdinalIgnoreCase) || k.Contains("rate-limit", StringComparison.OrdinalIgnoreCase));
        if (success && !hasLimit && !lookup.ContainsKey("Retry-After")) return now.AddSeconds(3);
        var deadline = Sc2ArcadeRequestPolicy.GetNotBefore(lookup, now, success);
        // v2 documents structured RateLimit fields. Respect every exhausted policy;
        // unknown/malformed formats retain at least the conservative one-minute delay.
        if (lookup.TryGetValue("RateLimit", out var structured))
        {
            deadline = Max(deadline, now.AddMinutes(1));
            foreach (var policy in structured.Split(','))
            {
                var remaining = Remaining().Match(policy);
                var reset = Reset().Match(policy);
                if (remaining.Success && reset.Success
                    && long.TryParse(remaining.Groups[1].Value, CultureInfo.InvariantCulture, out var r)
                    && long.TryParse(reset.Groups[1].Value, CultureInfo.InvariantCulture, out var t) && r <= 1)
                    deadline = Max(deadline, t >= (DateTimeOffset.MaxValue - now).TotalSeconds ? DateTimeOffset.MaxValue : now.AddSeconds(t));
            }
        }
        return deadline;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
    [GeneratedRegex(@"(?:^|;)\s*r\s*=\s*(\d+)(?:\s*;|\s*$)")]
    private static partial Regex Remaining();
    [GeneratedRegex(@"(?:^|;)\s*t\s*=\s*(\d+)(?:\s*;|\s*$)")]
    private static partial Regex Reset();
}
