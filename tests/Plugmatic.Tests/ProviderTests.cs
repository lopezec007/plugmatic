using Plugmatic.Core.Model;
using Plugmatic.Providers;

namespace Plugmatic.Tests;

public class ProviderTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"plugmatic-cache-{Guid.NewGuid():N}.sqlite");
    public void Dispose() { try { File.Delete(_dbPath); } catch { } }

    private const string RepeaterBookJson = """
        {"count":3,"results":[
          {"Callsign":"W0UPS","Frequency":"145.11500","Input Freq":"144.51500","PL":"100.0","TSQ":"",
           "Nearest City":"Fort Collins","State":"Colorado","Lat":"40.57","Long":"-105.09",
           "Operational Status":"On-air","FM Analog":"Yes","DMR":"No"},
          {"Callsign":"MILNER","Frequency":"446.88750","Input Freq":"441.88750","PL":"D023",
           "Nearest City":"Steamboat","State":"Colorado","Lat":"40.44","Long":"-106.85",
           "Operational Status":"On-air","FM Analog":"No","DMR":"Yes","DMR Color Code":"1","DMR ID":"310847"},
          {"Callsign":"KOFFLINE","Frequency":"147.00000","Input Freq":"147.60000","PL":"",
           "Nearest City":"Nowhere","State":"Colorado","Lat":"40.0","Long":"-105.0",
           "Operational Status":"Off-air","FM Analog":"Yes","DMR":"No"}
        ]}
        """;

    private const string RadioIdJson = """
        {"count":3,"results":[
          {"locator":"310847","callsign":"MILNER","city":"Steamboat","state":"Colorado","status":"on-air",
           "frequency":"446.88750","color_code":"1","offset":"-5.000","ipsc_network":"BM",
           "talkgroups":[{"description":"Colorado","talkgroup":"3108","timeslot":"1"}]},
          {"locator":"310999","callsign":"K0NEW","city":"Greeley","state":"Colorado","status":"on-air",
           "frequency":"448.50000","color_code":"2","offset":"-5.000","ipsc_network":"RMHAM"},
          {"locator":"310111","callsign":"K0GONE","city":"Denver","state":"Colorado","status":"off-line",
           "frequency":"449.00000","color_code":"1","offset":"-5.000"}
        ]}
        """;

    [Fact]
    public void Repeaterbook_parse_filters_offair_and_reads_fields()
    {
        var reps = RepeaterBook.Parse(RepeaterBookJson, gmrs: false);
        Assert.Equal(2, reps.Count);
        var w0ups = reps[0];
        Assert.Equal("W0UPS", w0ups.Callsign);
        Assert.Equal(Frequency.FromMHz(145.115m), w0ups.Output);
        Assert.Equal(Frequency.FromMHz(144.515m), w0ups.Input);
        Assert.Equal(SelectiveCall.Ctcss(100.0m), w0ups.UplinkTone);
        Assert.Equal(RepeaterMode.Fm, w0ups.Mode);
        var milner = reps[1];
        Assert.Equal(RepeaterMode.Dmr, milner.Mode);
        Assert.Equal(1, milner.ColorCode);
        Assert.Equal(310847u, milner.DmrId);
        Assert.Equal(SelectiveCall.Parse("D023N"), milner.UplinkTone);
    }

    [Fact]
    public void Radioid_parse_reads_dmr_fields()
    {
        var reps = RadioIdNet.Parse(RadioIdJson);
        Assert.Equal(2, reps.Count);                                 // off-line filtered
        Assert.Equal(Frequency.FromMHz(441.8875m), reps[0].Input);   // offset applied
        Assert.Equal(310847u, reps[0].DmrId);                        // from "locator"
        Assert.Equal([(3108u, 1)], reps[0].StaticTalkgroups);        // embedded talkgroups
        Assert.Equal("BM", reps[0].Network);
        Assert.Equal(2, reps[1].ColorCode);
    }

    [Fact]
    public void Merge_dedupes_by_callsign_and_frequency()
    {
        var primary = RepeaterBook.Parse(RepeaterBookJson, gmrs: false);
        var enrich = RadioIdNet.Parse(RadioIdJson);
        var merged = RepeaterMerge.Merge(primary, enrich);
        // MILNER appears once (merged), K0NEW added
        Assert.Equal(3, merged.Count);
        var milner = merged.Single(r => r.Callsign == "MILNER");
        Assert.Contains("repeaterbook", milner.Sources);
        Assert.Contains("radioid", milner.Sources);
    }

    [Fact]
    public async Task Offline_serves_stale_cache_and_never_touches_network()
    {
        using var cache = new ProviderCache(_dbPath) { Ttl = TimeSpan.Zero };   // everything stale
        cache.Put("repeaterbook", "ham:Colorado", RepeaterBookJson);

        var fetcher = new ProviderFetcher(cache, offline: true,
            handlerFactory: () => throw new InvalidOperationException("network touched in --offline!"));
        var body = await fetcher.GetAsync("repeaterbook", "ham:Colorado", "https://example.invalid", null,
            CancellationToken.None);
        Assert.Equal(RepeaterBookJson, body);

        // Missing key: readable failure, still no socket.
        await Assert.ThrowsAsync<ProviderException>(() =>
            fetcher.GetAsync("radioid", "state:Colorado", "https://example.invalid", null, CancellationToken.None));
    }

    [Fact]
    public async Task Ttl_expiry_forces_refetch_online()
    {
        using var cache = new ProviderCache(_dbPath) { Ttl = TimeSpan.Zero };
        cache.Put("x", "k", "old");
        var fetcher = new ProviderFetcher(cache, offline: false,
            handlerFactory: () => new StubHandler("fresh"));
        var body = await fetcher.GetAsync("x", "k", "https://example.invalid/x", null, CancellationToken.None);
        Assert.Equal("fresh", body);
    }

    // ------------------------------------------------------- a radius is not a state

    private const string WyomingBookJson = """
        {"count":2,"results":[
          {"Callsign":"KC7SNO","Frequency":"146.77500","Input Freq":"146.17500","PL":"114.8","TSQ":"",
           "Nearest City":"Cheyenne","State":"Wyoming","Lat":"41.14","Long":"-104.82",
           "Operational Status":"On-air","FM Analog":"Yes","DMR":"No"},
          {"Callsign":"W7VNJ","Frequency":"146.94000","Input Freq":"146.34000","PL":"173.8","TSQ":"",
           "Nearest City":"Casper","State":"Wyoming","Lat":"42.85","Long":"-106.30",
           "Operational Status":"On-air","FM Analog":"Yes","DMR":"No"}
        ]}
        """;

    // RadioID gives a city and a state and no coordinates; one row here gives no state either.
    private const string WyomingRadioIdJson = """
        {"count":1,"results":[
          {"locator":"315601","callsign":"KC7SNO","city":"Cheyenne","status":"on-air",
           "frequency":"449.92500","color_code":"1","offset":"-5.000","ipsc_network":"BM"}
        ]}
        """;

    private const string Nothing = """{"count":0,"results":[]}""";

    private static readonly Plugmatic.Location.GeoPoint FortCollins = new(40.5853, -105.0844, null);

    /// <summary>Offline, so nothing here can reach a network or start the Python helper.</summary>
    private static Task<List<Repeater>> Query(RepeaterDirectory directory, params string[] states) =>
        directory.QueryAsync(FortCollins, 100, states, new RepeaterQueryOptions(false, true),
            null, null, CancellationToken.None);

    [Fact]
    public async Task A_repeater_across_the_state_line_is_in_range_like_any_other()
    {
        using var cache = new ProviderCache(_dbPath);
        cache.Put("repeaterbook", "ham:Colorado", RepeaterBookJson);
        cache.Put("radioid", "state:Colorado", RadioIdJson);
        cache.Put("repeaterbook", "ham:Wyoming", WyomingBookJson);
        cache.Put("radioid", "state:Wyoming", WyomingRadioIdJson);
        var directory = new RepeaterDirectory(new ProviderFetcher(cache, offline: true));

        var found = await Query(directory, "CO", "WY");

        Assert.Empty(directory.Warnings);
        Assert.Contains(found, r => r.Callsign == "W0UPS");                          // Fort Collins
        var cheyenne = Assert.Single(found, r => r is { Callsign: "KC7SNO", HasFm: true });
        Assert.InRange(cheyenne.DistanceKm, 55, 75);
        // The DMR row named no state; the state it was listed under places it.
        Assert.Contains(found, r => r is { Callsign: "KC7SNO", HasDmr: true, DistanceKm: > 55 and < 75 });
        // In a state that was asked for is not the same as in range: Casper is 280 km off.
        Assert.DoesNotContain(found, r => r.Callsign == "W7VNJ");
        Assert.True(found.SequenceEqual(found.OrderBy(r => r.DistanceKm)));

        var homeOnly = await Query(directory, "CO");
        Assert.DoesNotContain(homeOnly, r => r.Callsign == "KC7SNO");
    }

    [Fact]
    public async Task A_state_the_primary_source_cannot_answer_for_is_named_once_and_costs_only_itself()
    {
        using var cache = new ProviderCache(_dbPath);
        cache.Put("repeaterbook", "ham:Colorado", RepeaterBookJson);
        cache.Put("radioid", "state:Colorado", RadioIdJson);
        foreach (var state in new[] { "Wyoming", "Nebraska" }) cache.Put("radioid", $"state:{state}", Nothing);
        var directory = new RepeaterDirectory(new ProviderFetcher(cache, offline: true));

        var found = await Query(directory, "CO", "WY", "NE");

        Assert.Contains(found, r => r.Callsign == "W0UPS");
        var warning = Assert.Single(directory.Warnings);
        Assert.Contains("Wyoming, Nebraska", warning);
        Assert.DoesNotContain("Colorado", warning);
    }

    // ------------------------------------------------------- offsets the sources got wrong

    /// <summary>
    /// RadioID's `offset` is free text typed by the repeater's owner, and every case below is
    /// a real row from one state's export. The rule has to rescue the first and refuse the
    /// rest — a reading that is merely *in band* is not the same as a reading that is right.
    /// </summary>
    [Theory]
    // Output MHz, offset text, expected input MHz (null = no usable input)
    [InlineData(147.165, "+600", 147.765)]      // kHz written as MHz — W1VAN, the bug
    [InlineData(446.8875, "-5.000", 441.8875)]  // ordinary, believed as-is
    [InlineData(224.32, "-1.600", 222.72)]      // the 1.25 m split, believed as-is
    [InlineData(462.55, "+5.000", 467.55)]      // GMRS: no amateur band rule to apply
    [InlineData(146.2, "-25.000", null)]        // 121.200 — not a 2 m pair, and not kHz either
    [InlineData(146.835, "-5.000", null)]       // the 70 cm split typed on a 2 m machine
    [InlineData(445.0125, "+5.000", null)]      // sign backwards; 450.0125 is out of the band
    [InlineData(449.0, "-293.0", null)]         // kHz reading is in band and is not a real split
    [InlineData(449.0, "0.000", null)]          // no split at all is not a repeater
    [InlineData(449.0, "", null)]               // nothing to read
    [InlineData(449.0, "n/a", null)]            // not a number
    public void Offsets_are_believed_reinterpreted_or_refused(double outputMHz, string offset, double? expected)
    {
        var output = Frequency.FromMHz((decimal)outputMHz);
        var r = RepeaterOffset.Resolve(output, offset);

        if (expected is null)
        {
            Assert.NotNull(r.Problem);
            return;
        }
        Assert.Null(r.Problem);
        Assert.Equal(Frequency.FromMHz((decimal)expected.Value), r.Input);
    }

    /// <summary>
    /// The one rescue that is allowed is never silent. It changes where the radio transmits,
    /// which is the operator's business and not plugmatic's to quietly decide.
    /// </summary>
    [Fact]
    public void A_reinterpreted_offset_says_so_and_an_ordinary_one_does_not()
    {
        var rescued = RepeaterOffset.Resolve(Frequency.FromMHz(147.165m), "+600");
        Assert.Contains("kHz", rescued.Note);
        Assert.Contains("+600", rescued.Note);

        Assert.Null(RepeaterOffset.Resolve(Frequency.FromMHz(146.94m), "-0.600").Note);
    }

    /// <summary>
    /// A stated input gets the same coherence check as a computed one, including the case
    /// that reads as harmless and is not: an input equal to the output would transmit on the
    /// repeater's own output frequency.
    /// </summary>
    [Theory]
    [InlineData(146.94, 146.34, false)]
    [InlineData(146.94, 146.94, true)]     // no split: not a repeater pair
    [InlineData(146.94, 121.2, true)]      // out of the band the output is in
    [InlineData(462.55, 467.55, false)]    // GMRS pairs are not amateur pairs; no rule
    public void A_stated_pair_is_checked_by_the_same_rule(double outMHz, double inMHz, bool problem) =>
        Assert.Equal(problem, RepeaterOffset.ProblemWithPair(
            Frequency.FromMHz((decimal)outMHz), Frequency.FromMHz((decimal)inMHz)) is not null);

    /// <summary>The problem and the reading both survive the parse into the record.</summary>
    [Fact]
    public void Radioid_parse_carries_the_offset_verdict_onto_the_repeater()
    {
        const string json = """
            {"count":2,"results":[
              {"locator":"310540","callsign":"W1VAN","city":"Fort Collins","state":"Colorado",
               "status":"on-air","frequency":"147.16500","color_code":"2","offset":"+600"},
              {"locator":"310541","callsign":"W1VAN","city":"Fort Collins","state":"Colorado",
               "status":"on-air","frequency":"146.20000","color_code":"2","offset":"-25.000"}
            ]}
            """;
        var reps = RadioIdNet.Parse(json);

        Assert.Equal(Frequency.FromMHz(147.765m), reps[0].Input);
        Assert.Null(reps[0].InputProblem);
        Assert.NotNull(reps[0].InputNote);

        Assert.NotNull(reps[1].InputProblem);
    }

    /// <summary>
    /// A repeater listed by both sources should not be lost because one of them typed the
    /// offset wrong — but a usable input is never replaced by another source's.
    /// </summary>
    [Fact]
    public void A_coherent_pair_from_either_source_wins_over_a_broken_one()
    {
        Repeater Make(string source, ulong inputHz, string? problem) => new()
        {
            Callsign = "W0UPS", Output = Frequency.FromMHz(145.115m), Input = new Frequency(inputHz),
            InputProblem = problem, Lat = 40.57, Lon = -105.09, Sources = { source },
        };

        var merged = RepeaterMerge.Merge(
            [Make("repeaterbook", 999_000_000, "the source's input is nonsense")],
            [Make("radioid", 144_515_000, null)]);

        var one = Assert.Single(merged);
        Assert.Null(one.InputProblem);
        Assert.Equal(Frequency.FromMHz(144.515m), one.Input);
    }

    [Fact]
    public void Brandmeister_parse_reads_slots()
    {
        var tgs = BrandMeister.Parse("""[{"talkgroup":"3108","slot":"1"},{"talkgroup":"310815","slot":"2"}]""");
        Assert.Equal([(3108u, 1), (310815u, 2)], tgs);
    }

    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new StringContent(body) });
    }
}
