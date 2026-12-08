using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Tests;

public class LocalConfigLoaderTests
{
    [Fact]
    public void ExampleDevConfigLoadsAndAllRulesCompile()
    {
        var config = LocalConfigLoader.Load(RepoFiles.Find("examples/dev-config.json"));

        var account = Assert.Single(config.Accounts);
        Assert.Equal("o2", account.ProviderId);
        Assert.Equal(account.Address, account.EffectiveLogin);
        Assert.Equal(7, config.LookBackDays);
        Assert.Equal(new TimeOnly(23, 55), config.Report!.Time);
        Assert.Equal("nadawca@gmail.com", config.Gmail!.Address);
        var rules = RuleSet.Compile(config.Rules);
        Assert.Empty(rules.Problems);
        Assert.Equal(config.Rules.Count, rules.Rules.Count);
        Assert.All(config.Rules, r => Assert.NotNull(RuleCatalog.Find(r.DefinitionId)));
    }

    [Fact]
    public void ExampleTestAccountHasExpectedFields()
    {
        var account = TestAccount.Load(RepoFiles.Find("examples/test-account.json"));

        Assert.Equal("o2", account.ProviderId);
        Assert.Contains('@', account.Address);
    }

    [Fact]
    public void DefaultsApplyWhenOptionalFieldsAreMissing()
    {
        var config = LocalConfigLoader.Parse("""
            { "accounts": [ { "address": "a@o2.pl", "password": "p", "provider": "O2" } ],
              "rules": [ { "id": "r", "definition": "subject-contains", "parameters": { "text": "x" } } ] }
            """);

        var account = Assert.Single(config.Accounts);
        Assert.Equal("o2", account.ProviderId);
        Assert.Equal(AccountConfig.DefaultIntervalMinutes, account.IntervalMinutes);
        Assert.False(account.UseIdle);
        Assert.True(account.Enabled);
        var rule = Assert.Single(config.Rules);
        Assert.Equal(RuleMode.Active, rule.Mode);
        Assert.Equal("r", rule.Name);
        Assert.Equal(AgentConfig.DefaultLookBackDays, config.LookBackDays);
    }

    [Theory]
    [InlineData("""{ "accounts": [ { "address": "a@o2.pl", "password": "p", "provider": "gmail" } ] }""", "nieznany dostawca")]
    [InlineData("""{ "accounts": [ { "address": "a", "password": "p", "provider": "o2" } ] }""", "adres e-mail")]
    [InlineData("""{ "accounts": [ { "address": "a@o2.pl", "provider": "o2" } ] }""", "password")]
    [InlineData("""{ "accounts": [ { "address": "a@o2.pl", "password": "p", "provider": "o2" }, { "address": "A@o2.pl", "password": "p", "provider": "o2" } ] }""", "więcej niż raz")]
    [InlineData("""{ "rules": [ { "id": "r", "definition": "x", "mode": "maybe" } ] }""", "dozwolone")]
    [InlineData("""{ "rules": [ { "id": "r", "definition": "x" }, { "id": "r", "definition": "y" } ] }""", "więcej niż raz")]
    [InlineData("""{ "lookBackDays": 0 }""", "lookBackDays")]
    [InlineData("""[]""", "obiektem")]
    public void InvalidConfigIsRejectedWithPolishMessage(string json, string expectedFragment)
    {
        var error = Assert.Throws<ConfigException>(() => LocalConfigLoader.Parse(json));

        Assert.Contains(expectedFragment, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void JsonErrorDoesNotEchoFileContent()
    {
        var error = Assert.Throws<ConfigException>(() => LocalConfigLoader.Parse("""
            { "accounts": [ { "password": "TajneHaslo123" ,, } ] }
            """));

        Assert.DoesNotContain("TajneHaslo123", error.Message);
    }

    [Fact]
    public void AccountToStringHasNoPassword()
    {
        var account = new AccountConfig("a@o2.pl", null, "TajneHaslo123", "o2");

        Assert.DoesNotContain("TajneHaslo123", account.ToString());
    }
}
