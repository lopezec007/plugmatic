using Plugmatic.Cli;
using Plugmatic.Core.Build;
using Plugmatic.Core.Model;
using Plugmatic.Radios;

namespace Plugmatic.Tests;

/// <summary>
/// Shared plumbing for the conformance suite: the radio list, and the strongest fixture
/// available for each one.
/// </summary>
public static class Conformance
{
    static Conformance() => RadioSetup.RegisterAll();

    /// <summary>Every radio that ships, by model name. New radios join automatically.</summary>
    public static TheoryData<string> Radios
    {
        get
        {
            RadioSetup.RegisterAll();
            var data = new TheoryData<string>();
            foreach (var r in RadioRegistry.All.OrderBy(r => r.Model, StringComparer.Ordinal))
                data.Add(r.Model);
            return data;
        }
    }

    public static IRadioDefinition Radio(string model)
    {
        RadioSetup.RegisterAll();
        Assert.True(RadioRegistry.TryGet(model, out var radio), $"'{model}' is not registered");
        return radio;
    }

    /// <summary>
    /// A real image read off this radio, if the operator has ever read one. Far stronger than
    /// anything synthetic — it contains the unmodelled bytes, the erased slots and the odd
    /// factory values that a hand-built fixture never would. Null when there is none, and the
    /// tests that need one say so rather than silently passing.
    /// </summary>
    public static byte[]? RealImage(IRadioDefinition radio)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                               "Plugmatic", "radios", radio.Model);
        if (!Directory.Exists(dir)) return null;
        var file = Directory.EnumerateFiles(dir, "*.bin", SearchOption.AllDirectories)
            .Where(f => new FileInfo(f).Length == radio.Codec.ImageSize)
            .OrderBy(f => f, StringComparer.Ordinal)
            .FirstOrDefault();
        return file is null ? null : File.ReadAllBytes(file);
    }

    /// <summary>A small, fully-populated plug this radio should be able to represent.</summary>
    public static Codeplug SamplePlug(RadioCapabilities caps)
    {
        var builder = new CodeplugBuilder(caps, new GeneralSettings { RadioId = 3121234, Callsign = "W0XYZ" });
        var profile = BuildProfile.ColoradoDefault();
        var repeaters = new List<Repeater>
        {
            new()
            {
                Callsign = "W0UPS", Output = Frequency.FromMHz(145.115m), Input = Frequency.FromMHz(144.515m),
                Mode = RepeaterMode.Fm, UplinkTone = SelectiveCall.Ctcss(100.0m),
                City = "Fort Collins", Lat = 40.57, Lon = -105.09, DistanceKm = 5,
            },
            new()
            {
                Callsign = "N0DMR", Output = Frequency.FromMHz(448.775m), Input = Frequency.FromMHz(443.775m),
                Mode = RepeaterMode.Dmr, ColorCode = 2, DmrId = 310999,
                City = "Loveland", Lat = 40.4, Lon = -105.07, DistanceKm = 15,
                StaticTalkgroups = { (310815, 2) },
            },
        };
        return builder.Build(repeaters, profile, new GmrsPolicy(true, "2026-08-01T00:00:00Z")).Codeplug;
    }
}

/// <summary>
/// Several conformance checks need an image read off the actual radio, and silently skipping
/// them makes a green run mean less than it looks like it does. This says out loud which
/// radios are covered on this machine.
/// </summary>
public class ConformanceCoverage(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void Report_which_radios_have_a_real_image_to_test_against()
    {
        Plugmatic.Cli.RadioSetup.RegisterAll();
        var missing = new List<string>();
        foreach (var radio in Plugmatic.Radios.RadioRegistry.All.OrderBy(r => r.Model, StringComparer.Ordinal))
        {
            var image = Conformance.RealImage(radio);
            output.WriteLine($"{radio.Model,-8} image {(image is null ? "MISSING" : $"{image.Length:N0} bytes")}" +
                             $"  anchors {radio.Codec.Anchors.Count}" +
                             $"  write {(radio.SupportsWrite ? "yes" : "no")}");
            if (image is null) missing.Add(radio.Model);
        }
        if (missing.Count > 0)
            output.WriteLine(
                $"\nNo image for: {string.Join(", ", missing)}. The image-backed checks did not run for " +
                "them — read one with `plugmatic read --radio <model>` to cover them. This is expected " +
                "on a machine that has never had the radio attached (CI, a fresh clone).");
    }
}
