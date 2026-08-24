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
    ///
    /// Every tone table on every radio that writes to hardware is pinned to that radio's own
    /// display by at least two readings. The TH-D75A's four original debts — CTCSS, DCS, the
    /// power step list and which CTCSS byte is transmit — were all closed on 2026-08-24. One
    /// narrower debt remains, opened the same day the write path landed.
    /// </summary>
    private static readonly Dictionary<string, string> KnownAnchorDebts = new(StringComparer.Ordinal)
    {
        ["thd75a/cross-tone"] =
            "Three of the four cross-tone arrangements are unread. Index 3 (CTCSS out, a " +
            "different CTCSS in) is anchored on memory 037 and also settles which byte is " +
            "transmit; indices 0, 1 and 2 — the ones involving DCS in only one direction — come " +
            "from the same four-entry table and were confirmed only by round-tripping a " +
            "constructed record through an independent decoder. Index 0 is the one that matters: " +
            "the builder generates it for any repeater with a DCS uplink and no downlink tone. " +
            "Closed by: programming such a repeater and reading the tone screen — expect the DCS " +
            "code under transmit/encode and nothing under receive/decode, and confirm the " +
            "squelch opens on an untoned signal.",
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
