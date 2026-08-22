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

    /// <summary>Load and phase-1 validate, turning failures into a readable CLI error.</summary>
    public static UserChannelSet Load(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return UserChannelSet.Empty;
        try
        {
            return UserChannelSet.Load(files, [.. RadioRegistry.All.Select(r => r.Model)]);
        }
        catch (UserChannelException e)
        {
            throw new CliError(e.Message + "\n  " + string.Join("\n  ", e.Errors), 1);
        }
    }

    private static Command Check()
    {
        var fileOpt = new Option<string[]>("--file", "-f")
        { Description = "Channel file(s) to check (default: ~/Plugmatic/config/channels.yaml)", AllowMultipleArgumentsPerToken = true };
        var radioOpt = new Option<string?>("--radio")
        { Description = "Check against one radio only (default: every radio the file targets)" };

        var cmd = new Command("check", "Validate your channel file against each radio it targets");
        cmd.Options.Add(fileOpt);
        cmd.Options.Add(radioOpt);
        cmd.SetAction(pr =>
        {
          try
          {
            var files = ResolveFiles(pr.GetValue(fileOpt));
            if (files.Count == 0)
                throw new CliError(
                    $"No channel file. Pass --file <path>, or create {PlugmaticPaths.UserChannelsFile} " +
                    "(start from: plugmatic channels example).", 1);

            // Phase 1 does not stop the run: the channels that parsed are still checked
            // against each radio, so one pass reports everything wrong with the file.
            var set = UserChannelSet.TryLoad(
                files, [.. RadioRegistry.All.Select(r => r.Model)], out var fileErrors);
            foreach (var e in fileErrors) Console.WriteLine($"  {e}");
            Console.WriteLine($"{set.Count} channel(s) read from {string.Join(", ", files)}" +
                              (fileErrors.Count > 0 ? $", {fileErrors.Count} rejected." : "."));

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
                var def = Common.Resolve(model);
                var mine = set.For(model);
                var errors = set.Validate(def.Codec.Capabilities);
                if (errors.Count == 0)
                {
                    Console.WriteLine($"  {model,-8} {mine.Count} channel(s): ok");
                    continue;
                }
                failed++;
                Console.WriteLine($"  {model,-8} {mine.Count} channel(s): {errors.Count} problem(s)");
                foreach (var e in errors) Console.WriteLine($"      {e}");
            }
            if (failed > 0 || fileErrors.Count > 0)
            {
                Console.Error.WriteLine("\nThis file is not ready to build with.");
                return 1;
            }
            Console.WriteLine("\nAll good — these channels can be programmed on every radio they target.");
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
        # These are merged into every build alongside the generated repeater, GMRS and NOAA
        # channels. Yours take the low memory slots and win any name collision.
        #
        # Check this file at any time, without hardware:
        #     plugmatic channels check --file channels.yaml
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

        # Fields not shown: `squelch` (0-15, default 3), `dmr.rxGroupList` (defaults to the
        # generated "RX All"), `dmr.talkgroup.type` (group | private — Parrot-style test
        # talkgroups are private), and `tone.*.polarity` (normal | inverted, DCS only).
        """;
}
