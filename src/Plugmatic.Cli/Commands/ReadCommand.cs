using System.CommandLine;
using Plugmatic.Cli.Services;
using Plugmatic.Core;
using Plugmatic.Core.Model;
using Plugmatic.Core.Runs;
using Plugmatic.Radios;
using Plugmatic.Radios.Dm32uv.Format;

namespace Plugmatic.Cli.Commands;

/// <summary>read = the backup mechanism; a backup is just a read run. [spec §7.4]</summary>
public static class ReadCommand
{
    public static Command Build()
    {
        var radio = Common.RadioOption();
        var port = new Option<string?>("--port") { Description = "Serial port (auto-detected when omitted)" };
        var cmd = new Command("read", "Read and archive the radio's codeplug");
        cmd.Options.Add(radio);
        cmd.Options.Add(port);
        cmd.SetAction(async (pr, ct) =>
            await RunAsync(Common.Resolve(pr.GetValue(radio)), pr.GetValue(port), ct));
        return cmd;
    }

    public static async Task<int> RunAsync(IRadioDefinition radio, string? port, CancellationToken ct, string? tag = null)
    {
        var runs = new RunManager();
        var run = runs.CreateRun(radio.Model, "read");
        if (tag is not null) run.Tags.Add(tag);
        Console.WriteLine($"Run: {run.Directory}");
        var outcome = RunOutcome.Failed;
        try
        {
            await using var session = await RadioSession.OpenAsync(radio, port, run, ct);
            var id = await session.IdentifyAsync(ct);
            run.Extra["radio"] = new System.Text.Json.Nodes.JsonObject
            {
                ["model"] = radio.Model, ["reportedId"] = id.Model, ["firmware"] = id.FirmwareVersion,
            };
            run.Extra["port"] = session.PortName;
            Console.WriteLine($"Radio: {id.Model}, firmware {id.FirmwareVersion}, build {id.BuildDate}");

            var image = await session.Protocol.ReadImageAsync(session.Link, WriteFlow.ConsoleProgress(), ct);
            run.WriteArtifact("read.bin", image);
            var ir = radio.Codec.Decode(image);
            run.WriteArtifact("read.yaml", IrYaml.Serialize(ir));

            Console.WriteLine($"Read complete: {ir.Channels.Count} channels, {ir.Zones.Count} zones, " +
                              $"{ir.Contacts.Count} contacts, {ir.RxGroupLists.Count} group lists.");
            outcome = RunOutcome.Success;
            return 0;
        }
        catch (CliError e)
        {
            Console.Error.WriteLine(e.Message);
            return e.ExitCode;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Read failed: {e.Message}");
            return 3;
        }
        finally
        {
            runs.Finalize(run, outcome);
        }
    }
}

public static class Common
{
    public static Option<string> RadioOption() => new("--radio")
    {
        Description = $"Radio model ({RadioRegistry.SupportedList()})",
        DefaultValueFactory = _ => "dm32uv",
    };

    public static IRadioDefinition Resolve(string? model)
    {
        if (!RadioRegistry.TryGet(model, out var radio))
            throw new CliError($"Unsupported radio '{model}'. Supported: {RadioRegistry.SupportedList()}.", 1);
        return radio;
    }

    /// <summary>
    /// This radio's capabilities as they apply to **this operator's unit** — the model's own
    /// declaration, plus any transmit-range modification they have told plugmatic about.
    ///
    /// Every command that builds or validates a plug goes through here, so a modified unit is
    /// treated consistently and an unmodified one is unaffected. `Codec.Capabilities` stays the
    /// stock claim: it is what the conformance suite checks, and a physical change to one radio
    /// must not rewrite what the project says the model does.
    /// </summary>
    public static RadioCapabilities CapabilitiesFor(IRadioDefinition radio) =>
        WithModification(radio.Codec.Capabilities, radio.ExtendedTransmit,
                         declared: ExtendedTxStore.Get(radio.Model).Enabled);

    /// <summary>
    /// The rule itself, with the config lookup lifted out so it can be tested without a
    /// config file: the *description* travels either way, and only the operator's declaration
    /// moves the bands.
    ///
    /// Carrying the description on an undeclared radio is the point of this split. A build
    /// that comes out receive-only can then name the modification and where it is written up,
    /// instead of stopping at "462/467 MHz is outside its transmit bands" — which is true of a
    /// stock unit and says nothing about what the operator can do about it. `TxBands` still
    /// moves only on a declaration, because that is the part that is a claim about hardware.
    /// </summary>
    public static RadioCapabilities WithModification(
        RadioCapabilities caps, ExtendedTransmit? mod, bool declared)
    {
        if (mod is null) return caps;
        return declared
            ? caps with { TxBands = mod.TxBands, AvailableExtendedTransmit = mod }
            : caps with { AvailableExtendedTransmit = mod };
    }

    /// <summary>
    /// Printed wherever a modification is in force, because the whole point of it is that the
    /// radio will now transmit where it previously refused.
    /// </summary>
    public static void AnnounceExtendedTransmit(IRadioDefinition radio)
    {
        if (radio.ExtendedTransmit is not { } mod) return;
        var (enabled, declared) = ExtendedTxStore.Get(radio.Model);
        if (!enabled) return;
        Console.WriteLine($"{radio.DisplayName}: {mod.Name} declared for this unit " +
                          $"{(declared is null ? "" : $"({declared}) ")}— transmit bands are now " +
                          $"{radio.Codec.Capabilities.BandSummary(mod.TxBands)}.");
        Console.WriteLine(mod.Caveat);
    }
}
