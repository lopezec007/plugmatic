using System.CommandLine;
using Plugmatic.Cli.Services;
using Plugmatic.Core;
using Plugmatic.Core.Build;
using Plugmatic.Radios;

namespace Plugmatic.Cli.Commands;

/// <summary>
/// `plugmatic channels` — inspect and check the operator's own channel file without touching
/// hardware or the network. A file that only ever gets checked as a side effect of a build is
/// a file you debug at the worst possible moment. [spec §7.4]
/// </summary>
public static class ChannelsCommand
{
    public static Command Build()
    {
        var cmd = new Command("channels", "Your own channel definitions (see 'channels check')");
        cmd.Subcommands.Add(Check());
        cmd.Subcommands.Add(Example());
        return cmd;
    }

    /// <summary>Resolve which files a command should read. Shared with `build`.</summary>
    public static IReadOnlyList<string> ResolveFiles(IReadOnlyList<string>? explicitPaths)
    {
        if (explicitPaths is { Count: > 0 }) return explicitPaths;
        return File.Exists(PlugmaticPaths.UserChannelsFile) ? [PlugmaticPaths.UserChannelsFile] : [];
    }

    /// <summary>Every registered model, for validating a `radios:` list.</summary>
    public static string[] KnownRadios => [.. RadioRegistry.All.Select(r => r.Model)];

    /// <summary>
    /// Everything the operator's channels can come from: the profile's own `channels:`
    /// section first, then any files given on the command line. The profile is the natural
    /// home — one file holding the whole build — and the flag stays for a list kept separately.
    /// </summary>
    public static UserChannelSet LoadAll(BuildProfile? profile, IReadOnlyList<string> files)
    {
        var set = TryLoadAll(profile, files, out var errors);
        if (errors.Count > 0)
            throw new CliError(
                $"{errors.Count} problem(s) in your channel definitions:\n  "
                + string.Join("\n  ", errors), 1);
        return set;
    }

    /// <summary>Non-throwing form, so `check` can report every problem in one pass.</summary>
    public static UserChannelSet TryLoadAll(
        BuildProfile? profile, IReadOnlyList<string> files, out List<string> errors)
    {
        var channels = new List<ResolvedUserChannel>();
        var warnings = new List<string>();
        errors = [];

        if (profile?.ChannelsYaml is { } yaml)
        {
            var fromProfile = UserChannelSet.TryLoad(yaml, KnownRadios, profile.Source, out var e);
            channels.AddRange(fromProfile.Channels);
            warnings.AddRange(fromProfile.Warnings);
            errors.AddRange(e);
        }
        if (files.Count > 0)
        {
            var fromFiles = UserChannelSet.TryLoad(files, KnownRadios, out var e);
            channels.AddRange(fromFiles.Channels);
            warnings.AddRange(fromFiles.Warnings);
            errors.AddRange(e);
        }

        // Duplicate names are checked across every source together: the profile and a
        // --channels file both defining "Work 1" produce one radio channel, and which one
        // wins would be arbitrary.
        foreach (var group in channels.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                                      .Where(g => g.Count() > 1))
            errors.Add($"duplicate channel name '{group.Key}' at " +
                       string.Join(" and ", group.Select(c => c.Where)));

        return new UserChannelSet(channels, [.. warnings.Distinct(StringComparer.Ordinal)]);
    }

    private static Command Check()
    {
        var fileOpt = new Option<string[]>("--file", "-f")
        { Description = "Extra channel file(s) (default: ~/Plugmatic/config/channels.yaml)", AllowMultipleArgumentsPerToken = true };
        var radioOpt = new Option<string?>("--radio")
        { Description = "Check against one radio only (default: every radio the channels target)" };
        var profileOpt = new Option<string?>("--profile")
        { Description = "Profile whose 'channels:' section to check (default: colorado-default)" };

        var cmd = new Command("check", "Validate your channels against each radio they target");
        cmd.Options.Add(fileOpt);
        cmd.Options.Add(radioOpt);
        cmd.Options.Add(profileOpt);
        cmd.SetAction(pr =>
        {
          try
          {
            var files = ResolveFiles(pr.GetValue(fileOpt));
            var profile = BuildCommand.LoadProfile(pr.GetValue(profileOpt));
            if (files.Count == 0 && profile.ChannelsYaml is null)
                throw new CliError(
                    "No channels to check. Add a 'channels:' section to your profile, pass " +
                    $"--file <path>, or create {PlugmaticPaths.UserChannelsFile} " +
                    "(start from: plugmatic channels example).", 1);

            // Phase 1 does not stop the run: the channels that parsed are still checked
            // against each radio, so one pass reports everything wrong.
            var set = TryLoadAll(profile, files, out var fileErrors);
            foreach (var e in fileErrors) Console.WriteLine($"  {e}");
            var sources = new List<string>();
            if (profile.ChannelsYaml is not null) sources.Add($"profile '{profile.Name}'");
            sources.AddRange(files);
            Console.WriteLine($"{set.Count} channel(s) read from {string.Join(", ", sources)}" +
                              (fileErrors.Count > 0 ? $", {fileErrors.Count} rejected." : "."));
            foreach (var w in set.Warnings) Console.WriteLine($"  warning: {w}");

            // Phase 2 against every radio the file actually targets. A file saying `all` is
            // checked against all of them, which is the only way "fits on the UV-5R" gets asked.
            var models = pr.GetValue(radioOpt) is { } one
                ? [Common.Resolve(one).Model]
                : set.TargetsAll
                    ? RadioRegistry.All.Select(r => r.Model).OrderBy(m => m, StringComparer.Ordinal).ToList()
                    : set.NamedRadios.ToList();

            int failed = fileErrors.Count > 0 ? 1 : 0;
            foreach (var model in models)
            {
                var caps = Common.CapabilitiesFor(Common.Resolve(model));
                var check = set.Validate(caps);
                int builds = set.Buildable(caps).Count;
                string summary = $"{builds} of {set.For(model).Count} channel(s)";
                Console.WriteLine($"  {model,-8} {summary}: " +
                                  (check.Ok ? check.Warnings.Count == 0 ? "ok"
                                            : $"ok, {check.Warnings.Count} skipped"
                                            : $"{check.Errors.Count} problem(s)"));
                foreach (var e in check.Errors) Console.WriteLine($"      error:   {e}");
                foreach (var w in check.Warnings) Console.WriteLine($"      warning: {w}");
                if (!check.Ok) failed++;
            }
            if (failed > 0 || fileErrors.Count > 0)
            {
                Console.Error.WriteLine("\nThis file is not ready to build with.");
                return 1;
            }
            Console.WriteLine("\nAll good — nothing here stops a build.");
            return 0;
          }
          catch (CliError e)
          {
            Console.Error.WriteLine(e.Message);
            return e.ExitCode;
          }
        });
        return cmd;
    }

    private static Command Example()
    {
        var outOpt = new Option<string?>("--out") { Description = "Write the example here instead of stdout" };
        var cmd = new Command("example", "Print a commented example channel file");
        cmd.Options.Add(outOpt);
        cmd.SetAction(pr =>
        {
            var text = ExampleText;
            if (pr.GetValue(outOpt) is { } path)
            {
                if (File.Exists(path)) throw new CliError($"{path} already exists; not overwriting it.", 1);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                File.WriteAllText(path, text);
                Console.WriteLine($"Wrote {path}");
                Console.WriteLine($"Check it with: plugmatic channels check --file {path}");
            }
            else Console.Write(text);
            return 0;
        });
        return cmd;
    }

    public const string ExampleText = """
        # plugmatic — your own channels.
        #
        # These are merged into every build alongside the generated repeater, calling, GMRS
        # and NOAA channels. Yours take the low memory slots and win any collision.
        #
        # This same list can live as a `channels:` section in your profile, which keeps the
        # whole build in one file. Both are read; this one is for a list kept separately.
        #
        # Check at any time, without hardware or network:
        #     plugmatic channels check
        #
        # Required: name, rx, radios (and zone, on radios that have zones).
        channels:

          # --- simplex, no tones -------------------------------------------------------
          - name: Home Simplex
            shortName: HOME          # used where `name` is too wide (the UV-5R shows 7 chars)
            rx: 146.520              # MHz unless you add a unit: "146520 kHz" also works
            radios: [all]
            zone: Personal           # a zone of your own; it sorts just after GMRS

          # --- a repeater, by offset ---------------------------------------------------
          - name: Club Repeater
            shortName: CLUB
            rx: 447.775
            offset: -5 MHz           # or give `tx:` instead — supplying both, disagreeing, is an error
            tone:
              tx: { type: ctcss, tone: 103.5 }
              rx: { type: ctcss, tone: 103.5 }
            power: high
            bandwidth: wide          # wide (25 kHz, default) | narrow (12.5 kHz)
            modulation: fm           # fm (default) | am | usb | lsb | cw
            admit: channel-free      # always (default) | channel-free | tone
            radios: [all]
            zone: Personal

          # --- merging into a zone plugmatic already builds -----------------------------
          # `zone: GMRS` lands this next to the standard GMRS 1-22, rather than in a
          # second zone of its own. Matching is case-insensitive.
          - name: Work Simplex
            shortName: WORK
            rx: 462.6625             # GMRS 5
            txTone: D023N            # shorthand for tone.tx — a DCS code, normal polarity
            rxTone: D023N
            radios: [all]
            zone: GMRS

          # --- a DMR channel -----------------------------------------------------------
          # Every dmr field is required once the block is present. Analog-only radios must
          # not be listed here; `radios: [all]` on a DMR channel skips them with a note.
          - name: KB0VGD Local
            rx: 447.325
            offset: -5 MHz
            dmr:
              colorCode: 1
              timeSlot: 2
              talkgroup: { name: Local 2, id: 2 }
            radios: [d878uv, dm32uv]
            zone: Fort Collins       # merges into the generated Fort Collins zone

          # --- receive-only ------------------------------------------------------------
          - name: Marine 16
            shortName: MAR16
            rx: 156.800
            txEnabled: false         # default is true
            radios: [all]
            zone: Personal

          # --- a radio plugmatic cannot program yet ------------------------------------
          # Naming an unsupported model is a warning, not an error: the channel waits in the
          # file until that radio is supported, and every other radio still builds.
          - name: WWV 10 MHz
            shortName: WWV 10
            rx: 10
            modulation: am
            txEnabled: false
            radios: [thd75a]
            zone: NIST

        # `radios: [all]` means "every radio that can". A radio that cannot reach the
        # frequency, or has no such modulation, is skipped with a warning. Naming a radio
        # outright means you meant it, so one that cannot carry the channel is an error.
        #
        # Fields not shown: `squelch` (0-15, default 3), `dmr.rxGroupList` (defaults to the
        # generated "RX All"), `dmr.talkgroup.type` (group | private — Parrot-style test
        # talkgroups are private), and `tone.*.polarity` (normal | inverted, DCS only).
        # Power steps: extralow | low | medium | high | turbo — a radio without the one you
        # ask for uses its nearest, and says so.
        """;
}
