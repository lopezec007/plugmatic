namespace Plugmatic.Tests;

/// <summary>
/// The gate that exists because nothing else in this suite can see the bug it catches.
///
/// Twice now an encoder and a decoder have agreed with each other and both been wrong. The
/// AnyTone's CTCSS table was missing its leading 62.5 Hz entry, so 71 channels went out one
/// tone low. The UV-5R stores DCS as a one-based index into the standard table rather than as
/// octal digits, so a channel written as D047 came out as D263. Both survived a byte-exact
/// round trip — a round trip only proves the two directions are inverses, never that either
/// matches the radio. Both were caught by a person looking at the screen.
///
/// An anchor is that observation, kept. These tests make sure the observations still hold and
/// that a radio cannot quietly ship without any.
/// </summary>
public class RadioAnchorConformance
{
    public static TheoryData<string> Radios => Conformance.Radios;

    [Theory, MemberData(nameof(Radios))]
    public void Every_declared_anchor_still_holds(string model)
    {
        var radio = Conformance.Radio(model);
        foreach (var anchor in radio.Codec.Anchors)
            Assert.True(anchor.Holds(),
                $"{model}: {anchor}, but the codec now says '{anchor.Actual()}'. " +
                $"Observed: {anchor.Verified}. Either the table regressed, or the radio was " +
                "misread — and only the radio can settle that.");
    }

    [Theory, MemberData(nameof(Radios))]
    public void An_anchor_is_an_observation_not_a_restatement(string model)
    {
        // Guards the concept itself. An anchor whose expected value is computed from the table
        // it checks proves nothing; these must be filled in by hand from a display.
        foreach (var a in Conformance.Radio(model).Codec.Anchors)
        {
            Assert.False(string.IsNullOrWhiteSpace(a.Displayed), $"{model}: anchor with no displayed value");
            Assert.False(string.IsNullOrWhiteSpace(a.Verified),
                $"{model}: anchor '{a}' does not say who read it or when");
            Assert.DoesNotContain("derived", a.Verified, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("computed", a.Verified, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("assumed", a.Verified, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Where we know the evidence is thin, said out loud. A radio that writes to hardware
    /// should have two anchors per lookup table — one cannot tell an off-by-one apart from a
    /// wrong table, which is exactly how the AnyTone shipped 71 wrong channels.
    ///
    /// Entries here are debts, not exemptions. Each names what nobody has read off the screen
    /// yet. Adding to this list must be a deliberate act, which is why it fails the test below
    /// if the gap is not recorded.
    /// </summary>
    private static readonly Dictionary<string, string> KnownAnchorDebts = new(StringComparer.Ordinal)
    {
        ["d878uv/CTCSS"] =
            "one observation (index 12 -> 97.4, the reading that found the off-by-one). The " +
            "corrected table was written to the radio but 100.0 was never read back off the screen.",
        ["d878uv/DCS"] =
            "one observation (0x003B -> D073N). Only three channels in range use DCS and none is inverted, " +
            "so the 0x8000 inverted-polarity bit is still untested.",
        ["uv5r/CTCSS"] =
            "no observation at all. The DCS table on this radio turned out to be an index rather than a " +
            "code, so its CTCSS table deserves the same scepticism until somebody reads one off the screen.",
        ["dm32uv/CTCSS"] =
            "one observation (0x0885 -> 88.5). A second with different digits — 0x1273 should read 127.3 " +
            "on 'W0DMR' — would rule out a nibble-order error that 88.5 alone cannot.",
        ["dm32uv/DCS"] =
            "one observation (0x8263 -> D263N). A second with a digit above 3 — 0x8445 should read D445N " +
            "on 'GMRS RU-Low' — would exercise the 3-bit octal masking that 263 leaves untested.",
    };

    [Theory, MemberData(nameof(Radios))]
    public void A_radio_that_writes_to_hardware_has_anchors_or_a_recorded_debt(string model)
    {
        var radio = Conformance.Radio(model);
        if (!radio.SupportsWrite) return;      // build-only radios cannot mis-program anything

        // Every radio here has tone tables; a future one might not, in which case it declares
        // anchors for whatever lookup it does have and this list grows.
        foreach (var table in new[] { "CTCSS", "DCS" })
        {
            int have = radio.Codec.Anchors.Count(a => a.Table == table);
            if (have >= 2) continue;
            Assert.True(KnownAnchorDebts.ContainsKey($"{model}/{table}"),
                $"{model} writes to hardware but has {have} hardware anchor(s) for its {table} table, " +
                $"and the gap is not recorded. Read two values off the radio's display and declare " +
                $"them, or add '{model}/{table}' to KnownAnchorDebts saying what is missing and why.");
        }
    }

    [Fact]
    public void The_debt_list_does_not_outlive_the_debts()
    {
        // A debt that has been paid off must be deleted, or the list stops meaning anything.
        foreach (var (key, _) in KnownAnchorDebts)
        {
            var (model, table) = (key.Split('/')[0], key.Split('/')[1]);
            var radio = Conformance.Radio(model);
            Assert.True(radio.Codec.Anchors.Count(a => a.Table == table) < 2,
                $"{key} now has two anchors — remove it from KnownAnchorDebts.");
        }
    }
}
