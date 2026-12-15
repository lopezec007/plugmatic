using System.CommandLine;
using Plugmatic.Cli.Services;
using Plugmatic.Core;
using Plugmatic.Core.Model;
using Plugmatic.Location;
using Plugmatic.Providers;


namespace Plugmatic.Cli.Commands;

/// <summary>fetch --location ... — summary table, cache only, no run dir. [spec §7.2]</summary>
public static class FetchCommand
{
    public static Command Build()
    {
        var location = new Option<string>("--location") { Required = true, Description = "ZIP, lat/long, or UTM" };
        var format = new Option<string?>("--format") { Description = "Force location format: zip|latlong|utm" };
        var radius = new Option<string>("--radius") { DefaultValueFactory = _ => "100km", Description = "In km, e.g. 100 or 100km" };
        var offline = new Option<bool>("--offline") { Description = "Cache only; never touch the network" };
        var gmrs = new Option<bool>("--gmrs") { Description = "Include GMRS repeaters" };

        var cmd = new Command("fetch", "Fetch repeaters for a location (summary table)");
        foreach (var o in new Option[] { location, format, radius, offline, gmrs }) cmd.Options.Add(o);
        cmd.SetAction(async (pr, ct) =>
        {
            var repeaters = await FetchAsync(
                pr.GetValue(location)!, pr.GetValue(format), pr.GetValue(radius)!,
                pr.GetValue(offline), pr.GetValue(gmrs), ct, out _);
            Print(repeaters);
            return 0;
        });
        return cmd;
    }

    public static Task<List<Repeater>> FetchAsync(
        string locationInput, string? formatText, string radiusText, bool offline, bool gmrs,
        CancellationToken ct, out FetchContext context)
    {
        LocationFormat? forced = formatText?.ToLowerInvariant() switch
        {
            null => null, "zip" => LocationFormat.Zip, "latlong" => LocationFormat.LatLong,
            "utm" => LocationFormat.Utm,
            _ => throw new CliError($"Unknown --format '{formatText}' (zip|latlong|utm)", 1),
        };

        GeoPoint center;
        try { center = new LocationResolver().Resolve(locationInput, forced); }
        catch (FormatException e) { throw new CliError(e.Message, 1); }
        Console.WriteLine($"Resolved {locationInput} -> {center}");

        double radiusKm = ParseRadiusKm(radiusText);

        // The sources answer by state, so ask every state the circle reaches and let the
        // distance to each repeater decide. Which state the point itself is in is not a limit.
        var states = StatesInRange.Of(center, radiusKm).Where(RepeaterDirectory.KnowsState).ToList();
        if (states.Count == 0)
            throw new CliError("No US state within range of this location; the repeater sources used here cover the US only.", 1);
        Console.WriteLine($"Searching {string.Join(", ", states.Select(RepeaterDirectory.StateName))}");

        var (token, _) = CredentialStore.Resolve(Secrets.RepeaterBookToken);
        var (bmKey, _) = CredentialStore.Resolve(Secrets.BrandMeisterKey);

        var cache = new ProviderCache();
        var fetcher = new ProviderFetcher(cache, offline);
        var service = new RepeaterDirectory(fetcher);
        context = new FetchContext(center, radiusKm, states, fetcher, cache, service);
        return QueryAndWarnAsync(service, center, radiusKm, states, gmrs, offline, token, bmKey, ct);
    }

    private static async Task<List<Repeater>> QueryAndWarnAsync(RepeaterDirectory service,
        GeoPoint center, double radiusKm, IReadOnlyList<string> states, bool gmrs, bool offline,
        string? token, string? bmKey, CancellationToken ct)
    {
        var result = await service.QueryAsync(center, radiusKm, states,
            new RepeaterQueryOptions(gmrs, offline),
            string.IsNullOrEmpty(token) ? null : token,
            string.IsNullOrEmpty(bmKey) ? null : bmKey, ct);
        foreach (var w in service.Warnings) Console.Error.WriteLine($"warning: {w}");
        return result;
    }

    public sealed record FetchContext(GeoPoint Center, double RadiusKm, IReadOnlyList<string> States,
        ProviderFetcher Fetcher, ProviderCache Cache, RepeaterDirectory Service);

    public static double ParseRadiusKm(string text)
    {
        text = text.Trim().ToLowerInvariant();
        double factor = 1.0;
        if (text.EndsWith("mi")) { factor = 1.609344; text = text[..^2]; }
        else if (text.EndsWith("km")) { text = text[..^2]; }
        if (!double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var value) || value <= 0)
            throw new CliError($"Cannot parse radius '{text}' (kilometres, e.g. 100 or 100km).", 1);
        return value * factor;
    }

    private static void Print(List<Repeater> repeaters)
    {
        if (repeaters.Count == 0)
        {
            Console.WriteLine("No repeaters in range.");
            return;
        }
        Console.WriteLine();
        Console.WriteLine($"{"Callsign",-10} {"Output",10} {"Input",10} {"Mode",-9} {"CC",2} {"Tone",-7} {"Dist",7}  City (sources)");
        foreach (var r in repeaters)
            // An input the source got wrong is shown as '?' rather than as a number. Printing
            // the value we could not trust, in the column the operator reads as "where this
            // transmits", is how a data problem becomes a transmit problem.
            Console.WriteLine($"{r.Callsign,-10} {r.Output,10} {(r.InputProblem is null ? r.Input.ToString() : "?"),10} " +
                              $"{ModeText(r),-9} " +
                              $"{r.ColorCode?.ToString() ?? "-",2} {r.UplinkTone,-7} {r.DistanceKm,6:0.0}km" +
                              $"  {r.City} ({string.Join("+", r.Sources)})");
        Console.WriteLine($"\n{repeaters.Count} repeaters.");

        foreach (var r in repeaters.Where(r => r.InputNote is not null))
            Console.WriteLine($"note:    {r.Callsign} {r.Output}: {r.InputNote}, giving an input of {r.Input}.");
        var broken = repeaters.Where(r => r.InputProblem is not null).ToList();
        foreach (var r in broken)
            Console.WriteLine($"unusable {r.Callsign} {r.Output}: {r.InputProblem}.");
        if (broken.Count > 0)
            Console.WriteLine($"{broken.Count} of {repeaters.Count} have no usable input frequency and are " +
                              "not programmed. The listing is the source's; the repeater may be fine.");
    }

    private static string ModeText(Repeater r)
    {
        var parts = new List<string>(3);
        if (r.HasFm) parts.Add(r.Service == Core.Model.RepeaterService.Gmrs ? "GMRS" : "FM");
        if (r.HasDmr) parts.Add("DMR");
        if (r.HasDStar) parts.Add("DV");
        return parts.Count > 0 ? string.Join("+", parts) : "?";
    }
}
