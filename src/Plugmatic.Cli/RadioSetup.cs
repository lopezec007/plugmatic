using Plugmatic.Radios;

namespace Plugmatic.Cli;

/// <summary>
/// The one place a radio is registered. Both the CLI and the conformance suite call this, so
/// adding a radio means adding exactly one line — and a radio cannot be shipped to users
/// while being invisible to the tests that check it, or the reverse.
/// </summary>
public static class RadioSetup
{
    private static bool _done;

    public static void RegisterAll()
    {
        if (_done) return;
        _done = true;

        RadioRegistry.Register(Plugmatic.Radios.Dm32uv.Dm32uvRadio.Instance);
        RadioRegistry.Register(Plugmatic.Radios.Dm32uvRf.Dm32uvRfRadio.Instance);
        RadioRegistry.Register(Plugmatic.Radios.D878uv.D878uvRadio.Instance);
        RadioRegistry.Register(Plugmatic.Radios.Uv5r.Uv5rRadio.Instance);
        RadioRegistry.Register(Plugmatic.Radios.Ha1g.Ha1gRadio.Instance);
        RadioRegistry.Register(Plugmatic.Radios.Thd75a.Thd75aRadio.Instance);
    }
}
