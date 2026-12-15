using System.CommandLine;
using Plugmatic.Cli.Services;
using Plugmatic.Core;
using Plugmatic.Core.Build;
using Plugmatic.Core.Model;
using Plugmatic.Core.Runs;
using Plugmatic.Radios;
using Plugmatic.Core.Validation;
using Plugmatic.Radios.Dm32uv.Format;

namespace Plugmatic.Cli.Commands;

/// <summary>fetch (cached) -> build -> validate -> generated.yaml + manifest. [spec §7.3]</summary>
public static class BuildCommand
{
    public static Command Build()
    {
        var location = new Option<string>("--location") { Required = true };
        var format = new Option<string?>("--format");
        var radio = Common.RadioOption();
        var profileOpt = new Option<string?>("--profile") { Description = "Profile name (in ~/Plugmatic/config/profiles or ./profiles) or a yaml path" };
        var radius = new Option<string?>("--radius") { Description = "Overrides the profile radius, in km (100, 100km)" };
        var noNoaa = new Option<bool>("--no-noaa");
        var offline = new Option<bool>("--offline");
        var outOpt = new Option<string?>("--out") { Description = "Also write generated.yaml here" };
        var channelsOpt = new Option<string[]>("--channels")
        {
            Description = "Your own channel file(s) to merge in " +
                          "(default: ~/Plugmatic/config/channels.yaml if it exists)",
            AllowMultipleArgumentsPerToken = true,
        };
        var noUserChannels = new Option<bool>("--no-channels")
        { Description = "Ignore the default channel file for this build" };

        var cmd = new Command("build", "Build a codeplug for a location (no hardware)");
        foreach (var o in new Option[] { location, format, radio, profileOpt, radius, noNoaa, offline,
                                         outOpt, channelsOpt, noUserChannels })
            cmd.Options.Add(o);
        cmd.SetAction(async (pr, ct) =>
        {
          // Everything from here on reports a CliError as a message, not a stack trace —
          // including the setup before a run directory exists, which is where a bad profile
          // or a bad channel definition is found.
          try
          {
            var def = Common.Resolve(pr.GetValue(radio));
            var profile = LoadProfile(pr.GetValue(profileOpt));

            // Two lines of the operator's YAML can produce thirty-odd validation errors at
            // the far end of a build, none of which mention the profile. Say it here, where
            // it is one line and the fetch has not happened yet.
            if (profile.TalkgroupProblems() is { Count: > 0 } tgProblems)
                throw new CliError(
                    $"{tgProblems.Count} problem(s) in the talkgroups of profile '{profile.Name}':\n  "
                    + string.Join("\n  ", tgProblems)
                    + $"\n\nThe file is in {PlugmaticPaths.ProfilesDir}.", 1);

            // Load and check the operator's own channels before anything slow happens: a typo
            // in the file should not cost a provider fetch to discover.
            bool skipUserChannels = pr.GetValue(noUserChannels);
            var channelFiles = skipUserChannels ? [] : ChannelsCommand.ResolveFiles(pr.GetValue(channelsOpt));
            var userChannels = skipUserChannels
                ? Plugmatic.Core.Build.UserChannelSet.Empty
                : ChannelsCommand.LoadAll(profile, channelFiles);
            var caps = Common.CapabilitiesFor(def);
            var userCheck = userChannels.Validate(caps);
            if (!userCheck.Ok)
                throw new CliError(
                    $"{userCheck.Errors.Count} problem(s) with your channels on {def.Model}:\n  "
                    + string.Join("\n  ", userCheck.Errors)
                    + "\n\nCheck them all with: plugmatic channels check", 1);
            foreach (var w in userChannels.Warnings.Concat(userCheck.Warnings))
                Console.WriteLine($"warning: {w}");
            if (pr.GetValue(noNoaa)) profile.Noaa = false;
            var radiusText = pr.GetValue(radius)
                ?? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{profile.RadiusKm}km");

            var runs = new RunManager();
            var run = runs.CreateRun(def.Model, "build");
            var outcome = RunOutcome.Failed;
            try
            {
                var repeatersTask = FetchCommand.FetchAsync(
                    pr.GetValue(location)!, pr.GetValue(format), radiusText,
                    pr.GetValue(offline), profile.Gmrs, ct, out var fetchCtx);
                var repeaters = await repeatersTask;
                Console.WriteLine($"{repeaters.Count} repeaters in range.");

                var (gmrsEnabled, ack) = GmrsPolicyStore.Get();
                Common.AnnounceExtendedTransmit(def);
                var builder = new CodeplugBuilder(caps);   // settings read from config
                var result = builder.Build(repeaters, profile, new GmrsPolicy(gmrsEnabled, ack), userChannels);

                var errors = CodeplugValidator.Validate(result.Codeplug, caps);
                if (errors.Count > 0)
                {
                    Console.Error.WriteLine("Validation failed:\n  " + string.Join("\n  ", errors));
                    return 1;
                }

                var yaml = IrYaml.Serialize(result.Codeplug);
                var path = run.WriteArtifact("generated.yaml", yaml);
                if (pr.GetValue(outOpt) is { } outPath) File.Copy(path, outPath, overwrite: true);

                run.Extra["inputs"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["locationRaw"] = pr.GetValue(location),
                    ["resolvedLat"] = fetchCtx.Center.Lat,
                    ["resolvedLon"] = fetchCtx.Center.Lon,
                    ["radiusKm"] = fetchCtx.RadiusKm,
                    ["profile"] = profile.Name,
                    ["providerFetchTimestamps"] = new System.Text.Json.Nodes.JsonObject(
                        fetchCtx.Fetcher.FetchTimestamps.Select(kv =>
                            new KeyValuePair<string, System.Text.Json.Nodes.JsonNode?>(
                                kv.Key, kv.Value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")))),
                };
                run.Extra["gmrs"] = new System.Text.Json.Nodes.JsonObject
                { ["txEnabled"] = gmrsEnabled, ["acknowledgedUtc"] = ack };
                // Recorded so a run can be traced back to the channel file it was built from.
                run.Extra["userChannels"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["files"] = new System.Text.Json.Nodes.JsonArray(
                        [.. channelFiles.Select(f => System.Text.Json.Nodes.JsonValue.Create(f))]),
                    ["fromProfile"] = profile.ChannelsYaml is not null,
                    ["count"] = userChannels.Buildable(caps).Count,
                };

                var p = result.Codeplug;
                Console.WriteLine($"\nGenerated: {p.Channels.Count} channels " +
                    $"({p.Channels.Count(c => c is DigitalChannel)} DMR, {p.Channels.Count(c => c is AnalogChannel)} FM), " +
                    $"{p.Zones.Count} zones, {p.Contacts.Count} contacts, {p.RxGroupLists.Count} group lists.");
                Console.WriteLine($"GMRS TX: {(gmrsEnabled ? $"ENABLED (acknowledged {ack})" : "disabled - GMRS channels RX-only")}");
                // Before the notes, which can run to dozens of skipped repeaters: a warning
                // is about the shape of the plug and is the line that should be seen.
                foreach (var warning in result.Warnings) Console.WriteLine($"warning: {warning}");
                foreach (var note in result.Notes) Console.WriteLine($"note: {note}");
                Console.WriteLine($"\n{path}");
                Console.WriteLine($"Write it with: plugmatic write --radio {def.Model} --plug {run.Directory}");
                outcome = RunOutcome.Success;
                return 0;
            }
            catch (CliError e)
            {
                Console.Error.WriteLine(e.Message);
                return e.ExitCode;
            }
            finally
            {
                runs.Finalize(run, outcome);
            }
          }
          catch (CliError e)
          {
            Console.Error.WriteLine(e.Message);
            return e.ExitCode;
          }
        });
        return cmd;
    }

    public const string DefaultProfileName = "colorado-default";

    public static BuildProfile LoadProfile(string? nameOrPath)
    {
        // A malformed profile is the operator's file, not a crash: report it the way every
        // other bad input is reported rather than as an unhandled exception.
        static BuildProfile Read(string path)
        {
            try { return BuildProfile.Load(path); }
            catch (Exception e) when (e is FormatException or YamlDotNet.Core.YamlException)
            {
                throw new CliError($"Could not read profile {path}: {e.Message}", 1);
            }
        }

        // No --profile means the default profile, and the *file* is the default profile when
        // one exists: it is where the operator's channels and settings live, and requiring
        // --profile to pick up your own config would defeat keeping it in one place. The
        // built-in below is the fallback for an installation with no profile file at all.
        string name = nameOrPath ?? DefaultProfileName;
        if (nameOrPath is not null && File.Exists(nameOrPath)) return Read(nameOrPath);
        foreach (var dir in new[] { PlugmaticPaths.ProfilesDir, Path.Combine(AppContext.BaseDirectory, "profiles"), "profiles" })
        {
            var candidate = Path.Combine(dir, name + ".yaml");
            if (File.Exists(candidate)) return Read(candidate);
        }
        if (name is DefaultProfileName) return BuildProfile.ColoradoDefault();
        throw new CliError($"Profile '{name}' not found (looked in {PlugmaticPaths.ProfilesDir}).", 1);
    }
}
