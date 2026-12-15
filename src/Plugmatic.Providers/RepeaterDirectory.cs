using Plugmatic.Core.Model;
using Plugmatic.Location;

namespace Plugmatic.Providers;

/// <summary>
/// Orchestrates providers: one query per state the circle reaches -> merge -> distance filter
/// -> sort. The sources are keyed by state; the answer is not. [spec §6.2]
/// </summary>
public sealed class RepeaterDirectory(ProviderFetcher fetcher)
{
    /// <summary>US state name lookup for RepeaterBook (which queries by full state name).</summary>
    private static readonly Dictionary<string, string> StateNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AL"] = "Alabama", ["AK"] = "Alaska", ["AZ"] = "Arizona", ["AR"] = "Arkansas",
        ["CA"] = "California", ["CO"] = "Colorado", ["CT"] = "Connecticut", ["DE"] = "Delaware",
        ["FL"] = "Florida", ["GA"] = "Georgia", ["HI"] = "Hawaii", ["ID"] = "Idaho",
        ["IL"] = "Illinois", ["IN"] = "Indiana", ["IA"] = "Iowa", ["KS"] = "Kansas",
        ["KY"] = "Kentucky", ["LA"] = "Louisiana", ["ME"] = "Maine", ["MD"] = "Maryland",
        ["MA"] = "Massachusetts", ["MI"] = "Michigan", ["MN"] = "Minnesota", ["MS"] = "Mississippi",
        ["MO"] = "Missouri", ["MT"] = "Montana", ["NE"] = "Nebraska", ["NV"] = "Nevada",
        ["NH"] = "New Hampshire", ["NJ"] = "New Jersey", ["NM"] = "New Mexico", ["NY"] = "New York",
        ["NC"] = "North Carolina", ["ND"] = "North Dakota", ["OH"] = "Ohio", ["OK"] = "Oklahoma",
        ["OR"] = "Oregon", ["PA"] = "Pennsylvania", ["RI"] = "Rhode Island", ["SC"] = "South Carolina",
        ["SD"] = "South Dakota", ["TN"] = "Tennessee", ["TX"] = "Texas", ["UT"] = "Utah",
        ["VT"] = "Vermont", ["VA"] = "Virginia", ["WA"] = "Washington", ["WV"] = "West Virginia",
        ["WI"] = "Wisconsin", ["WY"] = "Wyoming", ["DC"] = "District of Columbia",
    };

    public static string StateName(string abbrOrName) =>
        StateNames.TryGetValue(abbrOrName, out var name) ? name : abbrOrName;

    /// <summary>Whether this is a state the sources can be asked for, by either spelling.</summary>
    public static bool KnowsState(string abbrOrName) =>
        StateNames.ContainsKey(abbrOrName)
        || StateNames.Values.Contains(abbrOrName, StringComparer.OrdinalIgnoreCase);

    public static string StateAbbr(string abbrOrName)
    {
        if (abbrOrName.Length == 2) return abbrOrName.ToUpperInvariant();
        var hit = StateNames.FirstOrDefault(kv => kv.Value.Equals(abbrOrName, StringComparison.OrdinalIgnoreCase));
        return hit.Key ?? abbrOrName;
    }

    /// <summary>Non-fatal provider problems from the last query (shown to the user).</summary>
    public List<string> Warnings { get; } = [];

    public async Task<List<Repeater>> QueryAsync(
        GeoPoint center, double radiusKm, IReadOnlyList<string> states, RepeaterQueryOptions opts,
        string? repeaterBookToken, string? brandMeisterKey, CancellationToken ct)
    {
        Warnings.Clear();
        var merged = new List<Repeater>();
        var gmrs = new List<Repeater>();
        var noHam = new List<(string State, string Why)>();
        var noGmrs = new List<(string State, string Why)>();

        foreach (var state in states)
        {
            var stateName = StateName(state);

            // RepeaterBook is primary but requires an approved token for live fetches; without
            // one, degrade to RadioID (DMR-complete) per the spec's risk plan.
            List<Repeater> ham = [];
            try
            {
                ham = await RepeaterBook.QueryAsync(fetcher, stateName, gmrs: false, repeaterBookToken, ct);
            }
            catch (ProviderException e)
            {
                noHam.Add((stateName, e.Message));
            }
            var dmr = await RadioIdNet.QueryAsync(fetcher, stateName, ct);

            // Merged within a state and not across them: the match is callsign and output
            // frequency, and RadioID rows have no coordinates yet to tell two towns apart.
            // One state's listings are one club's bookkeeping; two states' are not.
            var found = RepeaterMerge.Merge(ham, dmr);

            // Geocode coordinate-less entries (RadioID reports city/state only) via the
            // bundled GeoNames city centroids. The state asked for stands in for a row that
            // names none, which is why this happens before the states are pooled.
            foreach (var r in found.Where(r => r is { Lat: 0, Lon: 0, City.Length: > 0 }))
            {
                var abbr = StateAbbr(string.IsNullOrWhiteSpace(r.State) ? state : r.State);
                if (CityCentroids.Find(r.City!, abbr) is { } hit)
                {
                    r.Lat = hit.Lat;
                    r.Lon = hit.Lon;
                }
            }
            merged.AddRange(found);

            if (opts.IncludeGmrs)
                try
                {
                    gmrs.AddRange(await RepeaterBook.QueryAsync(fetcher, stateName, gmrs: true, repeaterBookToken, ct));
                }
                catch (ProviderException e)
                {
                    noGmrs.Add((stateName, e.Message));
                }
        }
        merged.AddRange(gmrs);

        // One warning however many states failed: without a token they all fail alike, and
        // the same paragraph four times buries the line that says what is missing.
        if (noHam.Count > 0)
            Warnings.Add($"RepeaterBook unavailable for {Names(noHam)} ({noHam[0].Why}); continuing with " +
                         "RadioID DMR data only there. Analog ham coverage needs a RepeaterBook token " +
                         "(plugmatic config set repeaterbook.token ...).");
        if (noGmrs.Count > 0)
            Warnings.Add($"GMRS repeater list unavailable for {Names(noGmrs)} ({noGmrs[0].Why}); " +
                         "fixed GMRS channels are still generated.");

        foreach (var r in merged)
            r.DistanceKm = r.Lat == 0 && r.Lon == 0 ? double.NaN : center.DistanceKm(r.Lat, r.Lon);
        var inRange = merged
            .Where(r => !double.IsNaN(r.DistanceKm) && r.DistanceKm <= radiusKm)
            .OrderBy(r => r.DistanceKm)
            .ToList();

        // BrandMeister static talkgroups for in-range DMR repeaters with IDs.
        // `is not null and not 0`: zero passes a null check but is not a DMR ID, and querying
        // it is a guaranteed-empty round trip to somebody else's free API on every fetch.
        foreach (var r in inRange.Where(r => r.HasDmr && r.DmrId is not null and not 0))
        {
            var tgs = await BrandMeister.StaticTalkgroupsAsync(fetcher, r.DmrId!.Value, brandMeisterKey, ct);
            foreach (var tg in tgs) if (!r.StaticTalkgroups.Contains(tg)) r.StaticTalkgroups.Add(tg);
        }
        return inRange;
    }

    private static string Names(List<(string State, string Why)> failed) =>
        string.Join(", ", failed.Select(f => f.State));
}
