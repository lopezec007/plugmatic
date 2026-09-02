using System.Globalization;
using Plugmatic.Core.Model;
using Plugmatic.Core.Validation;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Plugmatic.Core.Build;

/// <summary>Raised when a user channel file cannot be parsed or fails validation.</summary>
public sealed class UserChannelException(string message, IReadOnlyList<string> errors)
    : Exception(message)
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

/// <summary>The special value in `radios:` meaning every registered radio.</summary>
public static class UserChannelRadios
{
    public const string All = "all";
}

/// <summary>
/// One user channel after parsing, with every field resolved to an IR type but not yet
/// bound to a radio. Power, name width and band limits are per-radio and are applied when
/// the channel is materialised.
/// </summary>
public sealed record ResolvedUserChannel
{
    public required string Name { get; init; }
    public string? ShortName { get; init; }
    public required Frequency Rx { get; init; }
    public required Frequency Tx { get; init; }
    public SelectiveCall RxTone { get; init; } = SelectiveCall.None;
    public SelectiveCall TxTone { get; init; } = SelectiveCall.None;
    public bool IsDigital { get; init; }
    public int ColorCode { get; init; }
    public TimeSlot TimeSlot { get; init; } = TimeSlot.TS1;
    public string? TalkgroupName { get; init; }
    public uint TalkgroupId { get; init; }
    public CallType TalkgroupType { get; init; } = CallType.Group;
    public string? RxGroupList { get; init; }
    /// <summary>Null means "whatever this radio calls High".</summary>
    public PowerLevel? Power { get; init; }
    public bool TxEnabled { get; init; } = true;
    public bool WideBandwidth { get; init; } = true;
    public EmissionMode Modulation { get; init; } = EmissionMode.Fm;
    public int Squelch { get; init; } = 3;
    public AdmitCriterion? Admit { get; init; }
    public string? Zone { get; init; }
    /// <summary>Lower-case model names, or a single "all".</summary>
    public required IReadOnlyList<string> Radios { get; init; }
    /// <summary>1-based position in the file, for error messages.</summary>
    public required int Index { get; init; }
    /// <summary>File this came from, for error messages.</summary>
    public string Source { get; init; } = "";

    public bool AppliesTo(string model) =>
        Radios.Any(r => r.Equals(UserChannelRadios.All, StringComparison.OrdinalIgnoreCase)
                     || r.Equals(model, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// True when this channel named the model outright rather than reaching it through `all`.
    /// The difference decides whether an incompatibility is a mistake or just a radio that
    /// cannot come along.
    /// </summary>
    public bool NamesRadioExplicitly(string model) =>
        Radios.Any(r => r.Equals(model, StringComparison.OrdinalIgnoreCase));

    /// <summary>The name to use on a radio `width` characters wide, or null if neither fits.</summary>
    public string? NameFor(int width) =>
        Name.Length <= width ? Name
        : ShortName is { } s && s.Length <= width ? s
        : null;

    public string Where => $"{(Source.Length > 0 ? Source + " " : "")}channel #{Index}" +
                           (Name.Length > 0 ? $" ('{Name}')" : "");
}

/// <summary>
/// User-supplied channels: parsed, checked for everything that can be checked without a
/// radio, and then checked again against each radio they target.
///
/// Two-phase on purpose. "Is 100.1 a real CTCSS tone" has one answer everywhere; "does this
/// name fit" and "can this radio reach 220 MHz" have a different answer per model, and a
/// file that targets `all` has to be told which radio rejected it and why. [spec §6.3.6]
/// </summary>
public sealed class UserChannelSet(
    IReadOnlyList<ResolvedUserChannel> channels, IReadOnlyList<string>? warnings = null)
{
    public static readonly UserChannelSet Empty = new([]);

    public IReadOnlyList<ResolvedUserChannel> Channels { get; } = channels;
    public int Count => Channels.Count;

    /// <summary>
    /// Problems that do not stop a build: a radio model this version cannot program yet,
    /// most often. Reported once, not once per channel.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; } = warnings ?? [];

    public IReadOnlyList<ResolvedUserChannel> For(string model) =>
        [.. Channels.Where(c => c.AppliesTo(model))];

    /// <summary>Every model named across the file, excluding the "all" wildcard.</summary>
    public IReadOnlyList<string> NamedRadios =>
        [.. Channels.SelectMany(c => c.Radios)
                    .Where(r => !r.Equals(UserChannelRadios.All, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(r => r, StringComparer.Ordinal)];

    public bool TargetsAll => Channels.Any(c =>
        c.Radios.Any(r => r.Equals(UserChannelRadios.All, StringComparison.OrdinalIgnoreCase)));

    // ------------------------------------------------------------------ loading

    /// <summary>
    /// Parse and phase-1 validate one or more files. `knownRadios` is the registry's model
    /// list; an unknown name in `radios:` is a typo that would otherwise silently drop the
    /// channel from every build.
    /// </summary>
    public static UserChannelSet Load(IEnumerable<string> paths, IReadOnlyCollection<string> knownRadios)
    {
        var set = TryLoad(paths, knownRadios, out var errors);
        if (errors.Count > 0)
            throw new UserChannelException(
                $"{errors.Count} problem(s) in the user channel file(s):", errors);
        return set;
    }

    /// <summary>
    /// Parse and phase-1 validate, returning the channels that resolved *and* the problems
    /// found. Channels that failed are simply absent, so the caller can still run the
    /// per-radio checks over the rest — being shown six errors, fixing them, and only then
    /// being shown four more is a bad way to edit a file.
    /// </summary>
    public static UserChannelSet TryLoad(IEnumerable<string> paths,
                                         IReadOnlyCollection<string> knownRadios,
                                         out List<string> errors)
    {
        var all = new List<ResolvedUserChannel>();
        errors = [];
        foreach (var path in paths)
        {
            if (!File.Exists(path))
            {
                errors.Add($"{path}: no such file");
                continue;
            }
            all.AddRange(ParseOne(path, File.ReadAllText(path), knownRadios, errors));
        }

        // Duplicate names across the whole set, not per file: two files both defining
        // "Work 1" produce one radio channel, and which one wins would be arbitrary.
        foreach (var group in all.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                                 .Where(g => g.Count() > 1))
            errors.Add($"duplicate channel name '{group.Key}' at " +
                       string.Join(" and ", group.Select(c => c.Where)));
        return new UserChannelSet(all, UnsupportedModelWarnings(all, knownRadios));
    }

    /// <summary>
    /// One warning per radio model the file names that this build cannot program. Not an
    /// error: the file may legitimately describe a radio you own and plugmatic does not
    /// support yet, and those channels simply wait for it.
    /// </summary>
    private static List<string> UnsupportedModelWarnings(
        List<ResolvedUserChannel> channels, IReadOnlyCollection<string> knownRadios)
    {
        var warnings = new List<string>();
        var unknown = channels
            .SelectMany(c => c.Radios.Select(r => (Model: r, Channel: c)))
            .Where(x => !x.Model.Equals(UserChannelRadios.All, StringComparison.OrdinalIgnoreCase)
                     && !knownRadios.Contains(x.Model, StringComparer.OrdinalIgnoreCase))
            .GroupBy(x => x.Model, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.Ordinal);
        foreach (var group in unknown)
        {
            var names = group.Select(x => x.Channel.Name).Distinct(StringComparer.Ordinal).ToList();
            warnings.Add(
                $"No support for radio '{group.Key}' yet — no codec or protocol for that model, " +
                $"so {names.Count} channel(s) naming it are not built for anything: " +
                $"{string.Join(", ", names.Select(n => $"'{n}'"))}. " +
                $"Known models: {string.Join(", ", knownRadios.OrderBy(r => r, StringComparer.Ordinal))}.");
        }
        return warnings;
    }

    /// <summary>Parse and phase-1 validate one YAML document already in hand.</summary>
    public static UserChannelSet TryLoad(string text, IReadOnlyCollection<string> knownRadios,
                                         string source, out List<string> errors)
    {
        errors = [];
        var parsed = ParseOne(source, text, knownRadios, errors);
        return new UserChannelSet(parsed, UnsupportedModelWarnings(parsed, knownRadios));
    }

    public static UserChannelSet LoadText(string text, IReadOnlyCollection<string> knownRadios,
                                          string source = "<text>")
    {
        var errors = new List<string>();
        var parsed = ParseOne(source, text, knownRadios, errors).ToList();
        foreach (var group in parsed.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                                    .Where(g => g.Count() > 1))
            errors.Add($"duplicate channel name '{group.Key}' at " +
                       string.Join(" and ", group.Select(c => c.Where)));
        if (errors.Count > 0)
            throw new UserChannelException($"{errors.Count} problem(s) in {source}:", errors);
        return new UserChannelSet(parsed, UnsupportedModelWarnings(parsed, knownRadios));
    }

    private static List<ResolvedUserChannel> ParseOne(
        string source, string text, IReadOnlyCollection<string> knownRadios, List<string> errors)
    {
        var result = new List<ResolvedUserChannel>();
        UserChannelFile? file;
        try
        {
            // Unmatched properties are NOT ignored here, unlike the profile loader: this file
            // is hand-written, and a misspelled `frequency:` that is quietly dropped leaves a
            // channel with no RX frequency and no explanation.
            file = new DeserializerBuilder()
                .WithNamingConvention(CamelCaseNamingConvention.Instance)
                .Build()
                .Deserialize<UserChannelFile>(text);
        }
        catch (YamlException e)
        {
            errors.Add($"{source}(line {e.Start.Line}): {InnermostMessage(e)}");
            return result;
        }
        if (file is null) return result;
        if (file.Channels.Count == 0)
            errors.Add($"{source}: no channels (expected a top-level 'channels:' list)");

        int index = 0;
        foreach (var spec in file.Channels)
        {
            index++;
            var local = new List<string>();
            var resolved = Resolve(spec, index, Path.GetFileName(source), knownRadios, local);
            errors.AddRange(local);
            if (resolved is not null) result.Add(resolved);
        }
        return result;
    }

    private static string InnermostMessage(Exception e) =>
        e.InnerException is null ? e.Message : InnermostMessage(e.InnerException);

    // ------------------------------------------------------------------ phase 1

    private static ResolvedUserChannel? Resolve(
        UserChannelSpec s, int index, string source,
        IReadOnlyCollection<string> knownRadios, List<string> errors)
    {
        string where = $"{source} channel #{index}" +
                       (string.IsNullOrWhiteSpace(s.Name) ? "" : $" ('{s.Name.Trim()}')");
        void Err(string message) => errors.Add($"{where}: {message}");
        int before = errors.Count;

        // ---- required fields
        string name = (s.Name ?? "").Trim();
        if (name.Length == 0) Err("'name' is required");

        Frequency rx = default;
        if (string.IsNullOrWhiteSpace(s.Rx)) Err("'rx' is required");
        else if (ParseFrequency(s.Rx, out rx, out var rxErr) is false) Err($"'rx': {rxErr}");

        if (s.Radios is null || s.Radios.Count == 0)
            Err($"'radios' is required — list the models this channel belongs on, " +
                $"or '{UserChannelRadios.All}' for every radio " +
                $"(known: {string.Join(", ", knownRadios.OrderBy(r => r, StringComparer.Ordinal))})");
        // A model this build has no support for is not an error: the file is allowed to
        // describe a radio you own but plugmatic cannot program yet, and it stays in the file
        // waiting for that support to land. Reported once per model by the caller.
        var radios = s.Radios ?? [];

        // ---- TX frequency: explicit, or rx + offset, or rx. If both are given they must agree.
        long offsetHz = 0;
        bool haveOffset = !string.IsNullOrWhiteSpace(s.Offset);
        if (haveOffset && !ParseOffset(s.Offset!, out offsetHz, out var offErr))
        {
            Err($"'offset': {offErr}");
            haveOffset = false;
        }

        Frequency tx = rx;
        bool haveTx = !string.IsNullOrWhiteSpace(s.Tx);
        if (haveTx && !ParseFrequency(s.Tx!, out tx, out var txErr))
        {
            Err($"'tx': {txErr}");
            haveTx = false;
        }

        if (haveTx && haveOffset)
        {
            long implied = (long)tx.Hz - (long)rx.Hz;
            if (implied != offsetHz)
                Err($"'tx' and 'offset' disagree: rx {rx} {(offsetHz < 0 ? "-" : "+")} " +
                    $"{Math.Abs(offsetHz) / 1_000_000m:0.######} MHz would be " +
                    $"{new Frequency((ulong)((long)rx.Hz + offsetHz))}, but 'tx' says {tx}. " +
                    $"Give one or the other, or make them agree " +
                    $"(the offset implied by these two is {implied / 1_000_000m:+0.######;-0.######;0} MHz).");
        }
        else if (haveOffset)
        {
            long txHz = (long)rx.Hz + offsetHz;
            if (txHz <= 0) Err($"'offset' {s.Offset} puts the TX frequency at or below zero");
            else tx = new Frequency((ulong)txHz);
        }

        // ---- tones
        var (rxTone, txTone) = ResolveTones(s, Err);

        bool wide = true;
        if (!string.IsNullOrWhiteSpace(s.Bandwidth))
        {
            switch (s.Bandwidth.Trim().ToLowerInvariant().Replace(" ", "").Replace("khz", ""))
            {
                case "wide" or "25": wide = true; break;
                case "narrow" or "12.5": wide = false; break;
                default: Err($"'bandwidth' '{s.Bandwidth}' is not wide (25 kHz) or narrow (12.5 kHz)"); break;
            }
        }

        // ---- DMR
        bool isDigital = s.Dmr is not null;
        int colorCode = 0;
        var slot = TimeSlot.TS1;
        string? tgName = null;
        uint tgId = 0;
        var tgType = CallType.Group;
        if (s.Dmr is { } dmr)
        {
            if (dmr.ColorCode is null) Err("'dmr.colorCode' is required on a DMR channel");
            else if (dmr.ColorCode is < 0 or > 15) Err($"'dmr.colorCode' {dmr.ColorCode} is outside 0-15");
            else colorCode = dmr.ColorCode.Value;

            if (dmr.TimeSlot is null) Err("'dmr.timeSlot' is required on a DMR channel");
            else if (dmr.TimeSlot is not (1 or 2)) Err($"'dmr.timeSlot' {dmr.TimeSlot} must be 1 or 2");
            else slot = dmr.TimeSlot == 2 ? TimeSlot.TS2 : TimeSlot.TS1;

            if (dmr.Talkgroup is null) Err("'dmr.talkgroup' is required on a DMR channel (name and id)");
            else
            {
                if (string.IsNullOrWhiteSpace(dmr.Talkgroup.Name)) Err("'dmr.talkgroup.name' is required");
                else tgName = dmr.Talkgroup.Name.Trim();
                if (dmr.Talkgroup.Id is null) Err("'dmr.talkgroup.id' is required");
                else if (dmr.Talkgroup.Id is 0 or > 0xFFFFFF)
                    Err($"'dmr.talkgroup.id' {dmr.Talkgroup.Id} is outside the 24-bit DMR range 1-16777215");
                else tgId = dmr.Talkgroup.Id.Value;

                tgType = (dmr.Talkgroup.Type ?? "group").Trim().ToLowerInvariant() switch
                {
                    "group" => CallType.Group,
                    "private" => CallType.Private,
                    "all" => CallType.All,
                    var other => Bad(other),
                };
                CallType Bad(string other)
                {
                    Err($"'dmr.talkgroup.type' '{other}' is not group, private or all");
                    return CallType.Group;
                }
            }

            // DMR is always 12.5 kHz, so "narrow" here is redundant but true and there is no
            // reason to reject it. "wide" is a false statement about the channel.
            if (s.Bandwidth is not null && wide)
                Err($"'bandwidth: {s.Bandwidth}' is wrong for a DMR channel — DMR is always " +
                    "12.5 kHz (narrow). Say 'narrow', or leave it out.");
            if (s.Modulation is not null)
                Err("'modulation' does not apply to a DMR channel — DMR is its own modulation");
            if (s.Tone is not null || s.RxTone is not null || s.TxTone is not null)
                Err("CTCSS/DCS tones do not apply to a DMR channel — " +
                    "use 'dmr.colorCode' instead, which is what squelches a digital channel");
        }

        // ---- power / bandwidth / squelch / admit
        var mode = EmissionMode.Fm;
        if (!string.IsNullOrWhiteSpace(s.Modulation))
        {
            mode = s.Modulation.Trim().ToLowerInvariant() switch
            {
                "fm" or "nfm" => EmissionMode.Fm,
                "am" => EmissionMode.Am,
                "usb" or "ssb" => EmissionMode.Usb,   // "ssb" above 10 MHz conventionally means USB
                "lsb" => EmissionMode.Lsb,
                "cw" => EmissionMode.Cw,
                _ => Unknown(),
            };
            EmissionMode Unknown()
            {
                Err($"'modulation' '{s.Modulation}' is not one of: fm, am, usb, lsb, cw");
                return EmissionMode.Fm;
            }
        }

        PowerLevel? power = null;
        if (!string.IsNullOrWhiteSpace(s.Power))
        {
            if (Enum.TryParse<PowerLevel>(s.Power.Trim(), ignoreCase: true, out var parsed)) power = parsed;
            else Err($"'power' '{s.Power}' is not one of: " +
                     string.Join(", ", Enum.GetNames<PowerLevel>().Select(n => n.ToLowerInvariant())));
        }

        // Where the rules fix the emission, the frequency and the modulation have to agree.
        // That is true whichever radio carries the channel, so it belongs in this pass.
        if (!isDigital && rx.Hz != 0 && BandPlan.ModulationConflict(rx, mode) is { } clash)
            Err($"'modulation': {clash}");

        int squelch = 3;
        if (s.Squelch is { } sq)
        {
            if (sq is < 0 or > 15) Err($"'squelch' {sq} is outside 0-15");
            else squelch = sq;
        }

        AdmitCriterion? admit = null;
        if (!string.IsNullOrWhiteSpace(s.Admit))
        {
            admit = s.Admit.Trim().ToLowerInvariant().Replace("-", "").Replace("_", "") switch
            {
                "always" => AdmitCriterion.Always,
                "channelfree" or "free" or "busylockout" => AdmitCriterion.ChannelFree,
                "tone" or "colorcode" or "toneorcolorcode" => AdmitCriterion.ToneOrColorCode,
                _ => null,
            };
            if (admit is null)
                Err($"'admit' '{s.Admit}' is not one of: always, channel-free, tone");
        }

        if (s.ShortName is { } shortName && shortName.Trim().Length == 0)
            Err("'shortName' is empty — omit it instead");

        if (errors.Count > before) return null;

        return new ResolvedUserChannel
        {
            Name = name,
            ShortName = s.ShortName?.Trim(),
            Rx = rx,
            Tx = tx,
            RxTone = rxTone,
            TxTone = txTone,
            IsDigital = isDigital,
            ColorCode = colorCode,
            TimeSlot = slot,
            TalkgroupName = tgName,
            TalkgroupId = tgId,
            TalkgroupType = tgType,
            RxGroupList = s.Dmr?.RxGroupList?.Trim(),
            Power = power,
            TxEnabled = s.TxEnabled ?? true,
            WideBandwidth = wide,
            Modulation = mode,
            Squelch = squelch,
            Admit = admit,
            Zone = string.IsNullOrWhiteSpace(s.Zone) ? null : s.Zone.Trim(),
            Radios = [.. radios.Select(r => r.Trim())],
            Index = index,
            Source = source,
        };
    }

    private static (SelectiveCall Rx, SelectiveCall Tx) ResolveTones(
        UserChannelSpec s, Action<string> err)
    {
        // The nested block and the shorthand are two spellings of one thing; using both for
        // the same direction is a contradiction rather than something to silently resolve.
        if (s.Tone?.Rx is not null && s.RxTone is not null)
            err("both 'tone.rx' and the 'rxTone' shorthand are set — use one");
        if (s.Tone?.Tx is not null && s.TxTone is not null)
            err("both 'tone.tx' and the 'txTone' shorthand are set — use one");

        var rx = s.Tone?.Rx is { } rxBlock
            ? ParseToneBlock(rxBlock, "tone.rx", err)
            : ParseToneShorthand(s.RxTone, "rxTone", err);
        var tx = s.Tone?.Tx is { } txBlock
            ? ParseToneBlock(txBlock, "tone.tx", err)
            : ParseToneShorthand(s.TxTone, "txTone", err);
        return (rx, tx);
    }

    private static SelectiveCall ParseToneShorthand(string? text, string field, Action<string> err)
    {
        if (string.IsNullOrWhiteSpace(text)) return SelectiveCall.None;
        text = text.Trim();
        if (text.Equals("none", StringComparison.OrdinalIgnoreCase)) return SelectiveCall.None;
        try
        {
            var call = SelectiveCall.Parse(text);
            return CheckStandard(call, field, text, err);
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentException)
        {
            err($"'{field}': '{text}' is not a CTCSS tone (e.g. 100.0) or a DCS code (e.g. D023N)");
            return SelectiveCall.None;
        }
    }

    private static SelectiveCall ParseToneBlock(UserToneSpec t, string field, Action<string> err)
    {
        bool hasType = !string.IsNullOrWhiteSpace(t.Type);
        bool hasTone = !string.IsNullOrWhiteSpace(t.Tone);
        string type = (t.Type ?? "").Trim().ToLowerInvariant();

        if (type == "none")
        {
            if (hasTone) err($"'{field}': type is 'none' but a tone '{t.Tone}' was given");
            return SelectiveCall.None;
        }
        if (!hasType && !hasTone) return SelectiveCall.None;
        if (!hasType) { err($"'{field}': tone '{t.Tone}' given without a 'type' (ctcss or dcs)"); return SelectiveCall.None; }
        if (!hasTone) { err($"'{field}': type '{t.Type}' given without a 'tone'"); return SelectiveCall.None; }

        string text = t.Tone!.Trim();
        bool inverted = false;
        if (!string.IsNullOrWhiteSpace(t.Polarity))
        {
            switch (t.Polarity.Trim().ToLowerInvariant())
            {
                case "normal" or "n": inverted = false; break;
                case "inverted" or "invert" or "i": inverted = true; break;
                default:
                    err($"'{field}.polarity' '{t.Polarity}' is not normal or inverted");
                    break;
            }
            if (type != "dcs")
                err($"'{field}.polarity' applies only to DCS — a CTCSS tone has no polarity");
        }

        switch (type)
        {
            case "ctcss" or "ctc" or "pl":
            {
                // The type/value mismatch the operator most often makes: a DCS code under a
                // CTCSS heading. Say so, rather than failing to parse "D023N" as a number.
                if (text.StartsWith('D') || text.StartsWith('d'))
                {
                    err($"'{field}': type is 'ctcss' but '{text}' is a DCS code — " +
                        "set type to 'dcs', or give a CTCSS tone like 100.0");
                    return SelectiveCall.None;
                }
                if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var hz))
                {
                    err($"'{field}': type is 'ctcss' but '{text}' is not a frequency in Hz (e.g. 100.0)");
                    return SelectiveCall.None;
                }
                return CheckStandard(SelectiveCall.Ctcss(hz), field, text, err);
            }
            case "dcs" or "dpl" or "dtcs":
            {
                string digits = text;
                if (digits.StartsWith('D') || digits.StartsWith('d')) digits = digits[1..];
                // A trailing N/I is accepted here and must not contradict `polarity`.
                if (digits.Length > 0 && char.ToUpperInvariant(digits[^1]) is 'N' or 'I')
                {
                    bool fromSuffix = char.ToUpperInvariant(digits[^1]) == 'I';
                    if (!string.IsNullOrWhiteSpace(t.Polarity) && fromSuffix != inverted)
                        err($"'{field}': '{text}' says " +
                            $"{(fromSuffix ? "inverted" : "normal")} but polarity says " +
                            $"{(inverted ? "inverted" : "normal")}");
                    inverted = fromSuffix;
                    digits = digits[..^1];
                }
                if (digits.Length == 0 || !digits.All(c => c is >= '0' and <= '9'))
                {
                    err($"'{field}': type is 'dcs' but '{text}' is not a DCS code (e.g. 023 or D023N)");
                    return SelectiveCall.None;
                }
                if (digits.Any(c => c > '7'))
                {
                    err($"'{field}': '{text}' is not a DCS code — DCS codes are octal, " +
                        "so the digits 8 and 9 never appear in one");
                    return SelectiveCall.None;
                }
                return CheckStandard(SelectiveCall.Dcs(Convert.ToInt32(digits, 8), inverted), field, text, err);
            }
            default:
                err($"'{field}.type' '{t.Type}' is not 'ctcss', 'dcs' or 'none'");
                return SelectiveCall.None;
        }
    }

    /// <summary>Reject tones that parse but are not on the standard lists any radio offers.</summary>
    private static SelectiveCall CheckStandard(SelectiveCall call, string field, string text, Action<string> err)
    {
        switch (call.Kind)
        {
            case ToneKind.Ctcss when !ToneStandards.IsStandardCtcss(call.Value):
                err($"'{field}': {call} Hz is not a standard CTCSS tone " +
                    $"(closest is {ToneStandards.NearestCtcss(call.Value):0.0})");
                return SelectiveCall.None;
            case ToneKind.Dcs when !ToneStandards.IsStandardDcs(call.Value):
                err($"'{field}': {call} is not a standard DCS code " +
                    $"(closest is D{ToneStandards.NearestDcs(ToneStandards.OctalDigitsOf(call.Value)):D3})");
                return SelectiveCall.None;
            default:
                return call;
        }
    }

    // ------------------------------------------------------------------ phase 2

    /// <summary>
    /// What one radio makes of the channels aimed at it. Errors mean the file is wrong and
    /// the build stops; warnings mean this particular radio cannot carry a channel and will
    /// be built without it.
    /// </summary>
    public sealed record RadioCheck(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
    {
        public bool Ok => Errors.Count == 0;
    }

    /// <summary>
    /// Why this radio cannot carry this channel, if it cannot. These are facts about the
    /// hardware — a band it does not reach, a modulation it does not have — as opposed to
    /// mistakes in the file.
    /// </summary>
    private static List<string> IncompatibleReasons(ResolvedUserChannel c, RadioCapabilities caps)
    {
        var reasons = new List<string>();
        if (!caps.CanReceive(c.Rx))
            reasons.Add($"RX {c.Rx} MHz is outside its range ({caps.RxBandSummary})");
        else if (c.TxEnabled && !caps.InBand(c.Tx))
        {
            var why = $"TX {c.Tx} MHz is outside its transmit bands ({caps.TxBandSummary}) — " +
                      "set 'txEnabled: false' to keep it as a listen-only channel";
            // Where the radio has a documented modification that would reach this frequency,
            // "you cannot" is only true of a stock unit, and the operator's may not be one.
            if (caps.ModificationWouldReach(c.Tx))
                why += $", or, if this unit has been modified — {caps.AvailableExtendedTransmit!.Name} " +
                       $"— declare it with 'plugmatic config extended-tx enable --radio {caps.Model}' " +
                       "(that command shows the procedure before it records anything)";
            reasons.Add(why);
        }
        if (!c.IsDigital && !caps.SupportsMode(c.Modulation))
            reasons.Add($"it has no {c.Modulation.ToString().ToUpperInvariant()} " +
                        $"(this radio does {string.Join("/", caps.Modes).ToUpperInvariant()})");
        if (c.IsDigital && !caps.SupportsDigital)
            reasons.Add("this is a DMR channel and that radio is analog-only");
        if (!c.IsDigital && !caps.SupportsInvertedDcs
            && (c.RxTone is { Kind: ToneKind.Dcs, Inverted: true }
                || c.TxTone is { Kind: ToneKind.Dcs, Inverted: true }))
            reasons.Add("it has no representation for an inverted DCS code");
        return reasons;
    }

    /// <summary>
    /// Check the channels aimed at one radio.
    ///
    /// Whether an incompatibility is an error or a warning depends on how the channel asked
    /// for the radio. `radios: [all]` means "every radio that can" — a radio that cannot is
    /// skipped with a warning, which is the whole point of writing `all`. Naming a radio
    /// explicitly means you meant that radio, so a channel it cannot carry is a mistake in
    /// the file and stops the build.
    /// </summary>
    public RadioCheck Validate(RadioCapabilities caps)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        foreach (var c in For(caps.Model))
        {
            void Err(string m) => errors.Add($"{c.Where} on {caps.Model}: {m}");

            var reasons = IncompatibleReasons(c, caps);
            if (reasons.Count > 0)
            {
                string why = string.Join("; ", reasons);
                if (c.NamesRadioExplicitly(caps.Model))
                    Err($"this channel names {caps.Model}, but {why}");
                else
                    warnings.Add($"{c.Where}: not programmed on {caps.Model} — {why}");
                continue;   // nothing else about this radio is worth saying
            }

            // ---- mistakes in the file, which no radio can work around
            if (c.NameFor(caps.MaxNameLength) is null)
                Err($"name is {c.Name.Length} characters but this radio shows " +
                    $"{caps.MaxNameLength} — add a 'shortName' of at most {caps.MaxNameLength}");

            // A channel in no zone is unreachable from the front panel of a zoned radio: the
            // zone list is the only way to select one. Radios without zones ignore the field.
            if (caps.HasZones && c.Zone is null)
                Err($"'zone' is required on {caps.Model} — a channel in no zone cannot be " +
                    "selected on the radio (name an existing zone to merge into it)");

            // Only meaningful where zones exist: on a radio with none, the field is carried
            // for grouping and never reaches the display, so its width is nobody's problem.
            if (caps.HasZones && c.Zone is { } zone && zone.Length > caps.MaxNameLength)
                Err($"zone name '{zone}' is {zone.Length} characters but this radio shows " +
                    $"{caps.MaxNameLength}");

            // The rules that follow from the frequency itself — NOAA stays receive-only, the
            // GMRS interstitials stay inside their power class — apply to a hand-written
            // channel exactly as they do to a generated one. Checking them here means the
            // build does not get as far as the encoder before saying so.
            foreach (var e in CodeplugValidator.FrequencyClassErrors(
                         Materialise(c, caps, contactName: null), caps))
                Err(e);

            // Power is the one case with a sensible fallback: the operator asked for a step
            // this radio does not have, and the nearest one it does have is what they meant.
            if (c.Power is { } p && !caps.PowerLevels.Contains(p))
                warnings.Add($"{c.Where}: {caps.Model} has no '{p.ToString().ToLowerInvariant()}' " +
                             $"power step; using '{caps.NearestPower(p).ToString().ToLowerInvariant()}'");
        }

        return new RadioCheck(errors, warnings);
    }

    /// <summary>The channels this radio can actually be built with, incompatibilities removed.</summary>
    public IReadOnlyList<ResolvedUserChannel> Buildable(RadioCapabilities caps) =>
        [.. For(caps.Model).Where(c => IncompatibleReasons(c, caps).Count == 0)];

    /// <summary>Throwing form of <see cref="Validate"/>.</summary>
    public void ValidateOrThrow(RadioCapabilities caps)
    {
        var check = Validate(caps);
        if (!check.Ok)
            throw new UserChannelException(
                $"{check.Errors.Count} problem(s) with user channels on {caps.Model}:", check.Errors);
    }

    // ------------------------------------------------------------------ materialise

    /// <summary>
    /// Build the IR channel for one radio. Assumes <see cref="Validate"/> passed; anything it
    /// would have rejected is clamped here rather than thrown, so a caller that skips
    /// validation still produces a plug the encoder can write.
    /// </summary>
    public static Channel Materialise(ResolvedUserChannel c, RadioCapabilities caps, string? contactName)
    {
        string name = c.NameFor(caps.MaxNameLength)
                      ?? c.Name[..Math.Min(c.Name.Length, caps.MaxNameLength)].TrimEnd();
        var power = c.Power is { } p && caps.PowerLevels.Contains(p)
            ? p
            : caps.NearestPower(c.Power ?? PowerLevel.High);
        var permit = c.TxEnabled ? TxPermit.Allowed : TxPermit.Inhibited;

        Channel ch = c.IsDigital
            ? new DigitalChannel
            {
                ColorCode = c.ColorCode,
                TimeSlot = c.TimeSlot,
                TxContactName = contactName,
                RxGroupListName = c.RxGroupList,
                Admit = c.Admit ?? AdmitCriterion.ToneOrColorCode,
            }
            : new AnalogChannel
            {
                WideBandwidth = c.WideBandwidth,
                Mode = c.Modulation,
                RxTone = c.RxTone,
                TxTone = c.TxTone,
                Admit = c.Admit ?? AdmitCriterion.Always,
            };
        ch.Name = name;
        ch.RxFrequency = c.Rx;
        ch.TxFrequency = c.Tx;
        ch.TxPermit = permit;
        ch.Power = power;
        ch.SquelchLevel = c.Squelch;
        return ch;
    }

    // ------------------------------------------------------------------ parsing helpers

    /// <summary>
    /// "146.520" (MHz by default), "146520 kHz", "146520000 Hz". Unit-suffixed because an
    /// offset is naturally written in kHz and a frequency in MHz, and mixing them up silently
    /// is worse than asking.
    /// </summary>
    public static bool ParseFrequency(string? text, out Frequency freq, out string error)
    {
        freq = default;
        error = "";
        if (!TryParseScaled(text, out decimal hz, out error)) return false;
        if (hz <= 0) { error = $"'{text}' is not a positive frequency"; return false; }
        freq = new Frequency((ulong)decimal.Round(hz));
        return true;
    }

    /// <summary>Same, signed, and zero is legal (an offset of nothing is a simplex channel).</summary>
    public static bool ParseOffset(string? text, out long hz, out string error)
    {
        hz = 0;
        if (!TryParseScaled(text, out decimal value, out error)) return false;
        hz = (long)decimal.Round(value);
        return true;
    }

    private static bool TryParseScaled(string? text, out decimal hz, out string error)
    {
        hz = 0;
        error = "";
        if (string.IsNullOrWhiteSpace(text)) { error = "empty"; return false; }
        string t = text.Trim().Replace("_", "");
        decimal scale = 1_000_000m;                       // bare numbers are MHz
        foreach (var (suffix, factor) in new (string, decimal)[]
                 { ("mhz", 1_000_000m), ("khz", 1_000m), ("hz", 1m), ("m", 1_000_000m), ("k", 1_000m) })
        {
            if (t.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                scale = factor;
                t = t[..^suffix.Length].Trim();
                break;
            }
        }
        if (t.StartsWith('+')) t = t[1..];
        if (!decimal.TryParse(t, NumberStyles.Number | NumberStyles.AllowLeadingSign,
                              CultureInfo.InvariantCulture, out var value))
        {
            error = $"'{text}' is not a number (MHz by default; add 'kHz' or 'Hz' for other units)";
            return false;
        }
        hz = value * scale;
        return true;
    }
}
