using System.Globalization;
using Plugmatic.Core.Model;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Plugmatic.Core.Build;

public sealed class ProfileTalkgroup
{
    public string Name { get; set; } = "";
    public uint Id { get; set; }
    public bool Private { get; set; }
    /// <summary>Preferred timeslot when the repeater has no static-TG hint (1 or 2).</summary>
    public int Slot { get; set; } = 1;
}

/// <summary>How generated channels are named. Extensible — add a member + a case in the builder.</summary>
public enum ChannelNameStyle
{
    /// <summary>"WA0ABC Colorado" / "WA0ABC 310815": repeater callsign + talkgroup (no kHz, no "TG"). Default.</summary>
    Callsign,
    /// <summary>"145115 WA0ABC" / "775 Colorado": kHz fragment first (the original style).</summary>
    Frequency,
}

/// <summary>What, if anything, a generated analog channel decodes on receive.</summary>
public enum RxTonePolicy
{
    /// <summary>
    /// Carrier squelch: the channel opens on any signal. Default, and the safe one — an RX
    /// tone that is wrong or stale fails *silently*, leaving a channel that looks fine and
    /// hears nothing, whereas a wrong TX tone fails obviously by not opening the repeater.
    /// It also keeps simplex traffic and stations the repeater is not encoding audible.
    /// </summary>
    None,

    /// <summary>
    /// Decode the repeater's published downlink tone (RepeaterBook "TSQ") where one exists;
    /// channels without a published downlink stay on carrier squelch. Quieter, at the cost
    /// of trusting third-party data for whether you hear anything at all.
    /// </summary>
    Downlink,
}

/// <summary>Build profile (profiles/*.yaml). [spec §6.3.2]</summary>
public sealed class BuildProfile
{
    public string Name { get; set; } = "default";
    /// <summary>Channel naming style: callsign (default) | frequency.</summary>
    public ChannelNameStyle NameStyle { get; set; } = ChannelNameStyle.Callsign;
    /// <summary>
    /// Search radius in kilometres, the unit everything else here already speaks: provider
    /// distances, the fetch table, `--radius` with no suffix. It was `radiusMi` once, alone in
    /// miles; a profile still carrying that key is refused by <see cref="Load"/> rather than
    /// quietly built at this default.
    /// </summary>
    public double RadiusKm { get; set; } = 100;
    public int MaxChannels { get; set; } = 1000;
    /// <summary>by-town | by-repeater | by-network</summary>
    public string ZoneStrategy { get; set; } = "by-town";
    public bool AnalogHam { get; set; } = true;
    public bool DigitalHam { get; set; } = true;
    /// <summary>
    /// D-Star repeaters, one channel each. Independent of <see cref="DigitalHam"/>, which is
    /// DMR: the two modes share no hardware and almost no radios do both, so a profile that
    /// wants one rarely wants the other. Radios without D-Star ignore this.
    /// </summary>
    public bool DStarHam { get; set; } = true;
    public bool Gmrs { get; set; } = true;
    public bool Noaa { get; set; } = true;
    /// <summary>
    /// The national calling frequencies, band by band, in their own zone. Each radio gets the
    /// ones it can transmit on in the mode the band plan calls for. [spec §6.3.7]
    /// </summary>
    public bool HamCalling { get; set; } = true;
    /// <summary>Tokens: {call} {city} {mhz} {khz}. Result must fit 16 chars after substitution.</summary>
    public string NamingTemplate { get; set; } = "{khz} {call}";
    public List<ProfileTalkgroup> Talkgroups { get; set; } = [];
    /// <summary>Cap DMR channels per repeater (talkgroup fan-out control).</summary>
    public int MaxTalkgroupsPerRepeater { get; set; } = 8;

    /// <summary>
    /// Mistakes in the `talkgroups:` list that no radio can work around, checked before a
    /// build spends a provider fetch discovering them.
    ///
    /// A contact name is the whole handle: it is what a channel points at, and it is the only
    /// thing the radio shows when a call comes in. Two talkgroups sharing one produce a pair
    /// of channels per repeater that look identical on the display and key different
    /// talkgroups — and there is no way to tell which is which from the front panel.
    ///
    /// Found the long way round. A profile carrying `Parrot` on both 9990 and 4000 built a
    /// plug that failed validation with thirty-two "duplicate channels" errors and one
    /// "duplicate contact name", none of which named the profile, the talkgroups, or anything
    /// the operator could act on. All thirty-three were the same two lines of YAML.
    /// </summary>
    public IReadOnlyList<string> TalkgroupProblems()
    {
        var problems = new List<string>();

        foreach (var tg in Talkgroups.Where(t => string.IsNullOrWhiteSpace(t.Name)))
            problems.Add($"talkgroup {tg.Id} has no name — a channel points at a talkgroup by " +
                         "name, so it needs one");

        foreach (var group in Talkgroups.Where(t => !string.IsNullOrWhiteSpace(t.Name))
                                        .GroupBy(t => t.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                                        .Where(g => g.Count() > 1))
            problems.Add(
                $"talkgroups {string.Join(" and ", group.Select(t => t.Id).Order())} are both named " +
                $"'{group.Key}' — the name is all the radio shows, so two talkgroups cannot share " +
                "one; rename one of them");

        foreach (var group in Talkgroups.GroupBy(t => t.Id).Where(g => g.Count() > 1))
            problems.Add(
                $"talkgroup id {group.Key} is listed {group.Count()} times " +
                $"(as {string.Join(" and ", group.Select(t => $"'{t.Name}'"))}) — keep one");

        return problems;
    }
    /// <summary>RX tone squelch on analog channels: none (default) | downlink.</summary>
    public RxTonePolicy RxTone { get; set; } = RxTonePolicy.None;

    /// <summary>
    /// The `channels:` section, still as YAML text. Kept unparsed here because this loader
    /// ignores unmatched properties — reasonable for profile settings, wrong for hand-written
    /// channels where a misspelled key must not be silently dropped. It is handed to
    /// <see cref="UserChannelSet"/>, which parses it strictly. Null when the profile has none.
    /// </summary>
    [YamlIgnore]
    public string? ChannelsYaml { get; set; }

    /// <summary>Where this profile came from, for error messages that name a file.</summary>
    [YamlIgnore]
    public string Source { get; set; } = "profile";

    public static BuildProfile Load(string path)
    {
        var text = File.ReadAllText(path);
        var profile = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build()
            .Deserialize<BuildProfile>(text)
            ?? throw new FormatException($"Empty profile: {path}");
        // The loader ignores keys it does not know, so a profile from before the change of
        // unit would otherwise lose its radius without a word and build at the default.
        if (LegacyRadiusMiles(text) is { } miles)
            throw new FormatException(
                $"'radiusMi: {miles.ToString(CultureInfo.InvariantCulture)}' is no longer read: distances are in " +
                $"kilometres. Replace that line with 'radiusKm: {Math.Round(miles * 1.609344).ToString(CultureInfo.InvariantCulture)}'.");
        if (profile.RadiusKm <= 0)
            throw new FormatException($"'radiusKm' must be more than zero (it is {profile.RadiusKm.ToString(CultureInfo.InvariantCulture)}).");
        profile.ChannelsYaml = ExtractSection(text, "channels");
        profile.Source = Path.GetFileName(path);
        return profile;
    }

    /// <summary>The value of a top-level `radiusMi` key, if the profile still has one.</summary>
    private static double? LegacyRadiusMiles(string yaml)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
            return null;
        foreach (var entry in root.Children)
            if (entry.Key is YamlScalarNode { Value: "radiusMi" } && entry.Value is YamlScalarNode value)
                return double.TryParse(value.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var miles)
                    ? miles : 0;
        return null;
    }

    /// <summary>
    /// Lift one top-level key back out as a standalone YAML document, so it can be re-parsed
    /// under different rules than the rest of the file. Returns null when the key is absent.
    /// </summary>
    internal static string? ExtractSection(string yaml, string key)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
            return null;
        foreach (var entry in root.Children)
        {
            if (entry.Key is not YamlScalarNode k || k.Value != key) continue;
            var doc = new YamlDocument(new YamlMappingNode(new YamlScalarNode(key), entry.Value));
            using var writer = new StringWriter();
            new YamlStream(doc).Save(writer, assignAnchors: false);
            return writer.ToString();
        }
        return null;
    }

    public static BuildProfile ColoradoDefault() => new()
    {
        Name = "colorado-default",
        Talkgroups =
        [
            new ProfileTalkgroup { Name = "Local 2", Id = 2, Slot = 2 },
            new ProfileTalkgroup { Name = "Colorado", Id = 3108, Slot = 1 },
            new ProfileTalkgroup { Name = "North Colorado", Id = 3171, Slot = 1 },
            new ProfileTalkgroup { Name = "TAC 310", Id = 310, Slot = 1 },
            new ProfileTalkgroup { Name = "TAC 311", Id = 311, Slot = 1 },
            new ProfileTalkgroup { Name = "TAC 312", Id = 312, Slot = 1 },
            new ProfileTalkgroup { Name = "Parrot", Id = 9990, Private = true, Slot = 2 },
        ],
    };
}

public sealed record GmrsPolicy(bool TxEnabled, string? AcknowledgedUtc);

/// <param name="Notes">What the build did that the operator did not ask for in so many
/// words: a repeater skipped, a tone left off. Read once, mostly.</param>
public sealed record BuildResult(Codeplug Codeplug, List<string> Notes)
{
    /// <summary>
    /// What the build had to do to the plug's **shape** because of a limit of the radio, and
    /// which the operator can undo by changing the profile. A town cut into two zones is the
    /// case this exists for: the plug is valid and nothing is lost, but the zone list is not
    /// the one that was asked for, and among forty notes about skipped repeaters nobody saw
    /// the one line that said so. Towns combined to fit the radio's zone count, and a plug
    /// past the profile's own channel budget, are the same kind of thing and are here too.
    /// </summary>
    public List<string> Warnings { get; init; } = [];
}
