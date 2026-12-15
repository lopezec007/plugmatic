using Plugmatic.Location;

namespace Plugmatic.Tests;

public class LocationTests
{
    private readonly LocationResolver _resolver = new();

    [Fact]
    public void Zip_80525_resolves_to_fort_collins()
    {
        var p = _resolver.Resolve("80525");
        Assert.InRange(p.Lat, 40.4, 40.7);
        Assert.InRange(p.Lon, -105.2, -104.9);
        Assert.Contains("Fort Collins", p.Description);
        Assert.Equal("CO", LocationResolver.StateForZip("80525"));
    }

    [Fact]
    public void Zip_plus4_is_accepted()
    {
        var p = _resolver.Resolve("80525-1234");
        Assert.Contains("Fort Collins", p.Description);
    }

    [Fact]
    public void Decimal_latlong_parses()
    {
        var p = _resolver.Resolve("40.5384, -105.0512");
        Assert.Equal(40.5384, p.Lat, 4);
        Assert.Equal(-105.0512, p.Lon, 4);
    }

    [Fact]
    public void Utm_round_trips_fort_collins()
    {
        // 13T 495000 4487000 ~ Fort Collins area
        var p = _resolver.Resolve("13T 495000 4487000");
        Assert.InRange(p.Lat, 40.4, 40.6);
        Assert.InRange(p.Lon, -105.2, -104.9);
    }

    [Fact]
    public void Unknown_zip_fails_readably()
    {
        var ex = Assert.Throws<FormatException>(() => _resolver.Resolve("00000"));
        Assert.Contains("00000", ex.Message);
    }

    [Fact]
    public void Distance_haversine_sane()
    {
        var fc = new GeoPoint(40.5853, -105.0844, null);      // Fort Collins
        var denver = (39.7392, -104.9903);
        Assert.InRange(fc.DistanceKm(denver.Item1, denver.Item2), 90, 100);
    }

    private static readonly GeoPoint FortCollins = new(40.5853, -105.0844, null);

    [Fact]
    public void A_radius_that_crosses_a_state_line_takes_in_the_state_beyond_it()
    {
        // Cheyenne is nearer Fort Collins than Denver is. Nebraska's panhandle is about 130 km
        // off: outside the radius and inside the margin, so it is asked and contributes nothing.
        Assert.Equal(["CO", "WY", "NE"], StatesInRange.Of(FortCollins, 100));
        Assert.Equal(["CO", "WY"], StatesInRange.Of(FortCollins, 60));
    }

    [Fact]
    public void A_radius_that_stays_inside_one_state_asks_for_that_state_only()
    {
        Assert.Equal(["CO"], StatesInRange.Of(new GeoPoint(39.7392, -104.9903, null), 10));
    }

    [Fact]
    public void Four_states_meet_at_a_point_and_all_four_are_in_range_of_it()
    {
        var corners = StatesInRange.Of(new GeoPoint(36.999, -109.045, null), 30);
        Assert.Equal(["AZ", "CO", "NM", "UT"], corners.Order());
    }

    [Fact]
    public void The_nearest_state_is_the_one_the_point_is_in_not_the_one_whose_middle_is_closest()
    {
        // Kimball, in the Nebraska panhandle: closer to the middle of Colorado than to the
        // middle of Nebraska, which is what the old single-state lookup went by.
        Assert.Equal("NE", StatesInRange.Of(new GeoPoint(41.2358, -103.6630, null), 1)[0]);
    }

    [Fact]
    public void A_point_with_nothing_around_it_still_names_a_state_to_ask()
    {
        Assert.Single(StatesInRange.Of(new GeoPoint(30.0, -140.0, null), 100));
    }
}
