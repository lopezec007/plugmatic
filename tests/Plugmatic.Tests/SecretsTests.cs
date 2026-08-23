using Plugmatic.Core;

namespace Plugmatic.Tests;

/// <summary>Reading `.env`, and deciding which source wins. [spec §5/§7.1]</summary>
public class DotEnvTests
{
    [Fact]
    public void Reads_the_shapes_people_actually_type()
    {
        var v = DotEnv.Parse("""
            # a comment
            PLAIN=value

            SPACED = spaced value
            QUOTED="quoted"
            SINGLE='single'
            export EXPORTED=exported
            TRAILING=trimmed
            """.Replace("TRAILING=trimmed", "TRAILING=trimmed   "));

        Assert.Equal("value", v["PLAIN"]);
        Assert.Equal("spaced value", v["SPACED"]);      // the shape in this repo's own .env
        Assert.Equal("quoted", v["QUOTED"]);
        Assert.Equal("single", v["SINGLE"]);
        Assert.Equal("exported", v["EXPORTED"]);
        Assert.Equal("trimmed", v["TRAILING"]);
    }

    [Fact]
    public void Ignores_what_is_not_a_setting()
    {
        var v = DotEnv.Parse("""
            # KEY=commented
            no-equals-sign
            =novalue
            EMPTY=
            """);
        Assert.Empty(v);
    }

    [Fact]
    public void Keys_are_case_insensitive_and_the_first_wins()
    {
        var v = DotEnv.Parse("DUP=first\nDUP=second\n");
        Assert.Equal("first", v["dup"]);
    }

    [Fact]
    public void A_value_containing_an_equals_sign_survives()
    {
        // JWTs and base64 are full of '='; splitting on the last one would corrupt them.
        var v = DotEnv.Parse("JWT=eyJhbGciOiJSUzI1NiJ9.payload==\n");
        Assert.Equal("eyJhbGciOiJSUzI1NiJ9.payload==", v["JWT"]);
    }
}

public class SecretResolutionTests : IDisposable
{
    private static readonly SecretSpec Spec = new("test.key", "TEST_PRIMARY", "TEST_ALIAS");

    public void Dispose()
    {
        foreach (var n in Spec.EnvNames) Environment.SetEnvironmentVariable(n, null);
        DotEnv.Reset();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void The_environment_wins_over_everything()
    {
        Environment.SetEnvironmentVariable("TEST_PRIMARY", "  from-env  ");
        var (value, source) = Secrets.Resolve(Spec, _ => "from-store");
        Assert.Equal("from-env", value);                 // trimmed
        Assert.Equal(SecretSource.Environment, source);
    }

    [Fact]
    public void An_alias_is_accepted_when_the_primary_name_is_unset()
    {
        Environment.SetEnvironmentVariable("TEST_ALIAS", "from-alias");
        var (value, source) = Secrets.Resolve(Spec, _ => null);
        Assert.Equal("from-alias", value);
        Assert.Equal(SecretSource.Environment, source);
    }

    [Fact]
    public void The_credential_store_answers_when_nothing_else_does()
    {
        var (value, source) = Secrets.Resolve(Spec, key => key == "test.key" ? "from-store" : null);
        Assert.Equal("from-store", value);
        Assert.Equal(SecretSource.CredentialStore, source);
    }

    [Fact]
    public void Nothing_configured_is_reported_as_such_rather_than_as_an_error()
    {
        var (value, source) = Secrets.Resolve(Spec, _ => null);
        Assert.Null(value);
        Assert.Equal(SecretSource.None, source);
        Assert.Equal("not set", Secrets.Describe(source));
    }

    [Fact]
    public void The_two_provider_secrets_answer_to_the_names_the_env_file_uses()
    {
        Assert.Equal("RB_TOKEN", Secrets.RepeaterBookToken.PrimaryEnvName);
        Assert.Equal("BM_API_KEY", Secrets.BrandMeisterKey.PrimaryEnvName);
        Assert.Equal("repeaterbook.token", Secrets.RepeaterBookToken.ConfigKey);
        Assert.Equal("brandmeister.apikey", Secrets.BrandMeisterKey.ConfigKey);
    }

    [Fact]
    public void Describing_a_source_never_reveals_the_value()
    {
        Environment.SetEnvironmentVariable("TEST_PRIMARY", "super-secret-token");
        var (_, source) = Secrets.Resolve(Spec, _ => null);
        Assert.DoesNotContain("super-secret-token", Secrets.Describe(source));
    }
}
