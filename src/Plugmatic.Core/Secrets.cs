namespace Plugmatic.Core;

/// <summary>
/// Minimal `.env` reader. Not a general dotenv implementation — no interpolation, no `export`
/// prefixes, no multi-line values. Enough to read `KEY = value` out of a file the operator
/// hand-edits, tolerating the whitespace and quotes people actually type.
///
/// Values are secrets. Nothing here logs, prints or includes a value in an exception.
/// </summary>
public static class DotEnv
{
    /// <summary>
    /// Parse dotenv text into a dictionary. Blank lines and `#` comments are skipped, keys and
    /// values are trimmed, and one layer of matching quotes is removed. A duplicate key keeps
    /// the first occurrence, which is what a reader scanning top-down would see.
    /// </summary>
    public static Dictionary<string, string> Parse(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;

            var key = line[..eq].Trim();
            if (key.StartsWith("export ", StringComparison.Ordinal)) key = key[7..].Trim();
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
                value = value[1..^1];
            if (key.Length > 0 && value.Length > 0) result.TryAdd(key, value);
        }
        return result;
    }

    /// <summary>
    /// The nearest `.env`, searching the working directory and the binary's directory and
    /// then walking up to the filesystem root, and finally ~/Plugmatic. Null if there is none.
    /// </summary>
    public static string? Find()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, ".env");
                if (File.Exists(candidate)) return candidate;
            }
        var inRoot = Path.Combine(PlugmaticPaths.Root, ".env");
        return File.Exists(inRoot) ? inRoot : null;
    }

    /// <summary>Contents of <see cref="Find"/>, or empty. Read once per process.</summary>
    public static Dictionary<string, string> Values => _cached ??= Load();

    private static Dictionary<string, string>? _cached;

    private static Dictionary<string, string> Load()
    {
        try
        {
            return Find() is { } path ? Parse(File.ReadAllText(path)) : [];
        }
        catch (IOException)
        {
            return [];      // an unreadable .env is not worth failing a build over
        }
    }

    /// <summary>Test seam: forget the cached file so the next read picks up a change.</summary>
    public static void Reset() => _cached = null;
}

/// <summary>Where a secret came from, so `doctor` can say and nobody has to guess.</summary>
public enum SecretSource { None, Environment, DotEnvFile, CredentialStore }

/// <summary>One provider credential and the names it answers to. [spec §5/§7.1, I7]</summary>
public sealed record SecretSpec(string ConfigKey, string PrimaryEnvName, params string[] AlsoEnvNames)
{
    public IEnumerable<string> EnvNames => [PrimaryEnvName, .. AlsoEnvNames];
}

/// <summary>
/// Resolves provider credentials from, in order: the process environment, the project `.env`,
/// then the OS credential store.
///
/// Environment first is the usual contract, and `.env` beats the credential store because a
/// key the operator has just written into the file in front of them should be the one that
/// gets used — a stale entry in `credentials.dat` silently winning would be the worst of the
/// three outcomes. `doctor` reports which source answered, so the precedence is never a
/// mystery. The value itself is never printed.
/// </summary>
public static class Secrets
{
    public static readonly SecretSpec RepeaterBookToken =
        new("repeaterbook.token", "RB_TOKEN", "REPEATERBOOK");

    public static readonly SecretSpec BrandMeisterKey =
        new("brandmeister.apikey", "BM_API_KEY", "BRANDMEISTER");

    public static readonly SecretSpec[] All = [RepeaterBookToken, BrandMeisterKey];

    /// <summary>
    /// Look up one credential. `fromStore` is the OS credential store, injected so that Core
    /// stays free of the CLI's platform-specific store.
    /// </summary>
    public static (string? Value, SecretSource Source) Resolve(
        SecretSpec spec, Func<string, string?>? fromStore = null)
    {
        foreach (var name in spec.EnvNames)
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } fromEnv)
                return (fromEnv.Trim(), SecretSource.Environment);

        foreach (var name in spec.EnvNames)
            if (DotEnv.Values.TryGetValue(name, out var fromFile) && fromFile.Length > 0)
                return (fromFile, SecretSource.DotEnvFile);

        if (fromStore?.Invoke(spec.ConfigKey) is { Length: > 0 } stored)
            return (stored.Trim(), SecretSource.CredentialStore);

        return (null, SecretSource.None);
    }

    /// <summary>How to describe a source in output, without ever naming the value.</summary>
    public static string Describe(SecretSource source) => source switch
    {
        SecretSource.Environment => "environment",
        SecretSource.DotEnvFile => $".env ({DotEnv.Find() ?? "?"})",
        SecretSource.CredentialStore => "credential store",
        _ => "not set",
    };
}
