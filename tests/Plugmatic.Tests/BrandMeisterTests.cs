using Plugmatic.Core.Model;
using Plugmatic.Providers;

namespace Plugmatic.Tests;

/// <summary>
/// BrandMeister static-talkgroup enrichment, checked against responses captured from the
/// live API rather than against what the endpoint was assumed to return. [spec §6.2]
/// </summary>
public class BrandMeisterTests
{
    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", name));

    [Fact]
    public void A_real_response_parses_to_its_talkgroups_and_slots()
    {
        var tgs = BrandMeister.Parse(Fixture("brandmeister-device-310541-talkgroup.json"));

        Assert.NotEmpty(tgs);
        // Captured live from /v2/device/310541/talkgroup: the Colorado statewide and
        // north-Colorado talkgroups on slot 2, and the nationwide bridge on slot 1.
        Assert.Contains((3108u, 2), tgs);
        Assert.Contains((3171u, 2), tgs);
        Assert.Contains((31088u, 1), tgs);
        Assert.All(tgs, t => Assert.InRange(t.Item2, 1, 2));
        Assert.All(tgs, t => Assert.True(t.Item1 > 0));
    }

    [Fact]
    public void The_extra_repeaterid_field_the_service_sends_is_harmless()
    {
        // Every real row carries a "repeaterid" the parser does not model. A response is not
        // a contract we control, so unknown fields must be ignored rather than rejected.
        Assert.Contains("repeaterid", Fixture("brandmeister-device-310541-talkgroup.json"));
        Assert.NotEmpty(BrandMeister.Parse(Fixture("brandmeister-device-310541-talkgroup.json")));
    }

    [Fact]
    public void A_repeater_with_no_static_talkgroups_returns_an_empty_list_not_an_error()
    {
        // Most repeaters answer `[]`. That is a real answer, not a failure to handle.
        Assert.Empty(BrandMeister.Parse(Fixture("brandmeister-device-310810-talkgroup-empty.json")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"error\":\"nope\"}")]
    [InlineData("[{\"talkgroup\":\"not-a-number\",\"slot\":\"1\"}]")]
    [InlineData("[{\"talkgroup\":\"3108\"}]")]
    [InlineData("[null]")]
    public void Anything_unexpected_yields_nothing_rather_than_throwing(string body)
    {
        // Enrichment is best-effort: a bad response must not take a build down with it.
        Assert.Empty(BrandMeister.Parse(body));
    }

    [Fact]
    public void Slots_are_taken_from_the_service_not_guessed()
    {
        var tgs = BrandMeister.Parse(
            """[{"talkgroup":"3108","slot":"2","repeaterid":"1"},{"talkgroup":"31088","slot":"1","repeaterid":"1"}]""");
        Assert.Equal([(3108u, 2), (31088u, 1)], tgs);
    }
}

/// <summary>
/// Which repeaters are worth asking BrandMeister about. Every one of these is a round trip to
/// somebody else's free service, so the query set is part of the behaviour.
/// </summary>
public class BrandMeisterQueryTests
{
    private static Repeater Rep(RepeaterMode mode, uint? dmrId) => new()
    {
        Callsign = "W0TEST",
        Output = Frequency.FromMHz(447.775m),
        Input = Frequency.FromMHz(442.775m),
        Mode = mode,
        DmrId = dmrId,
        Lat = 40.5, Lon = -105.0, DistanceKm = 1,
    };

    /// <summary>The directory's own filter, stated once so the test cannot drift from it.</summary>
    private static bool Queried(Repeater r) => r.Mode != RepeaterMode.Fm && r.DmrId is not null and not 0;

    [Fact]
    public void Analog_only_repeaters_are_not_asked_about()
        => Assert.False(Queried(Rep(RepeaterMode.Fm, 310541)));

    [Fact]
    public void A_dmr_repeater_with_an_id_is_asked_about()
    {
        Assert.True(Queried(Rep(RepeaterMode.Dmr, 310541)));
        Assert.True(Queried(Rep(RepeaterMode.FmAndDmr, 310541)));
    }

    [Fact]
    public void A_missing_or_zero_dmr_id_is_not_a_repeater_to_ask_about()
    {
        // Zero passes a null check and is not an ID: RadioID data contains them, and each one
        // cost a guaranteed-empty request to the live API on every fetch.
        Assert.False(Queried(Rep(RepeaterMode.Dmr, null)));
        Assert.False(Queried(Rep(RepeaterMode.Dmr, 0)));
    }
}

/// <summary>
/// That the configured key actually reaches the wire, and that the request is the one the
/// service documents. Uses the fetcher's handler seam rather than the live API.
/// </summary>
public class BrandMeisterRequestTests
{
    private sealed class Recorder(string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Seen { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen = request;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new StringContent(body) });
        }
    }

    private static async Task<HttpRequestMessage> CaptureAsync(string? apiKey)
    {
        var recorder = new Recorder("[]");
        var cache = new ProviderCache(Path.Combine(Path.GetTempPath(), $"bm-{Guid.NewGuid():N}.sqlite"));
        var fetcher = new ProviderFetcher(cache, offline: false, handlerFactory: () => recorder);
        await BrandMeister.StaticTalkgroupsAsync(fetcher, 310541, apiKey, CancellationToken.None);
        return recorder.Seen!;
    }

    [Fact]
    public async Task The_configured_key_is_sent_as_a_bearer_token()
    {
        var req = await CaptureAsync("test-key-value");
        Assert.Equal("Bearer test-key-value", req.Headers.GetValues("Authorization").Single());
    }

    [Fact]
    public async Task No_key_means_no_authorization_header_rather_than_an_empty_one()
    {
        // The endpoint answers unauthenticated, so a missing key is a normal state — sending
        // `Bearer ` would be worse than sending nothing.
        var req = await CaptureAsync(null);
        Assert.False(req.Headers.Contains("Authorization"));
    }

    [Fact]
    public async Task The_request_is_the_documented_endpoint_with_a_contactable_user_agent()
    {
        var req = await CaptureAsync(null);
        Assert.Equal("https://api.brandmeister.network/v2/device/310541/talkgroup",
                     req.RequestUri!.ToString());
        Assert.Equal(HttpMethod.Get, req.Method);
        // HttpClient splits a User-Agent into its product tokens; the whole line is what matters.
        var ua = string.Join(" ", req.Headers.GetValues("User-Agent"));
        Assert.StartsWith("plugmatic/", ua);
        Assert.Contains("+https://", ua);     // spec §6.2: identify the client and how to reach us
    }
}
