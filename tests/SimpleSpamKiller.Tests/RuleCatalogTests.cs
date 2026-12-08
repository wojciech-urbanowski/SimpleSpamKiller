using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Mailbox;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Tests;

public class RuleCatalogTests
{
    [Fact]
    public void CatalogHasUniqueIdsAndPolishDescriptions()
    {
        var catalog = RuleCatalog.Default;

        Assert.Equal(catalog.Count, catalog.Select(d => d.Id).Distinct().Count());
        Assert.All(catalog, d =>
        {
            Assert.Matches("^[a-z]+(-[a-z]+)*$", d.Id);
            Assert.False(string.IsNullOrWhiteSpace(d.Name));
            Assert.False(string.IsNullOrWhiteSpace(d.Description));
            Assert.NotEmpty(d.Parameters);
        });
    }

    [Fact]
    public void CatalogKeepsDocumentedIds()
    {
        // Instancje w chmurze odwołują się do tych identyfikatorów – nie wolno ich zmieniać.
        Assert.Equal(
            ["sender-address-in", "sender-domain-in", "sender-contains", "sender-name-ends-with", "subject-ends-with",
             "subject-contains", "sender-and-body-contains-any", "mark-old-read"],
            RuleCatalog.Default.Select(d => d.Id));
    }

    [Theory]
    [InlineData("Oferta specjalna /o2", "o2@o2.pl", true)]
    [InlineData("Oferta specjalna /O2", "O2@o2.pl", true)]
    [InlineData("Oferta specjalna /o2", "o2@o2.pl", true)]
    [InlineData("Oferta specjalna/o2", "o2@o2.pl", false)] // spacja przed „/o2” się liczy
    [InlineData("Oferta specjalna /o2", "inny@o2.pl", false)]
    [InlineData(null, "o2@o2.pl", false)]
    public async Task SenderNameEndsWith(string? name, string address, bool expected)
    {
        var rule = Compile("sender-name-ends-with", new { address = "o2@o2.pl", text = " /o2" });

        Assert.Equal(expected, await Matches(rule, FakeMessage.FromSender(1, name, address)));
    }

    [Theory]
    [InlineData("Promocja tylko dziś /o2", true)]
    [InlineData("Promocja tylko dziś /o2   ", true)]
    [InlineData("Promocja /o2 tylko dziś", false)]
    [InlineData("", false)]
    public async Task SubjectEndsWith(string subject, bool expected)
    {
        var rule = Compile("subject-ends-with", new { text = " /o2" });

        Assert.Equal(expected, await Matches(rule, new FakeMessage { Uid = 1, Subject = subject }));
    }

    [Theory]
    [InlineData("ZAŻÓŁĆ GĘŚLĄ jaźń", true)]
    [InlineData("Zażółć gęślą jaźń", true)]
    [InlineData("Zazolc gesla jazn", false)]
    public async Task SubjectContainsIgnoresCaseOfPolishLetters(string subject, bool expected)
    {
        var rule = Compile("subject-contains", new { text = "zażółć gęślą" });

        Assert.Equal(expected, await Matches(rule, new FakeMessage { Uid = 1, Subject = subject }));
    }

    [Fact]
    public async Task SubjectContainsComparesAfterUnicodeNormalization()
    {
        // „ó” złożone z „o” i znaku łączącego (NFD) ma pasować do „ó” jednoznakowego (NFC).
        var rule = Compile("subject-contains", new { text = "wiadomość" });

        Assert.True(await Matches(rule, new FakeMessage { Uid = 1, Subject = "Nowa wiadomość" }));
    }

    [Theory]
    [InlineData("<no-response@o2.pl>", null, "no-response@o2.pl", true)]
    [InlineData("<no-response@o2.pl>", "Poczta o2", "no-response@o2.pl", true)]
    [InlineData("Poczta o2", "Poczta o2", "x@o2.pl", true)]
    [InlineData("tsunami-news.pl>", "Newsy", "info@tsunami-news.pl", true)]
    [InlineData("<no-response@o2.pl>", null, "response@o2.pl", false)]
    public async Task SenderContainsWorksOnNameAndBracketedAddress(string text, string? name, string address, bool expected)
    {
        var rule = Compile("sender-contains", new { text });

        Assert.Equal(expected, await Matches(rule, FakeMessage.FromSender(1, name, address)));
    }

    [Theory]
    [InlineData("newsletter@biedronka.pl", true)]
    [InlineData("NewsLetter@Biedronka.PL", true)]
    [InlineData("newsletter@biedronka.pl.example.com", false)]
    [InlineData("biuro@biedronka.pl", false)]
    public async Task SenderAddressIn(string address, bool expected)
    {
        var rule = Compile("sender-address-in", new { addresses = new[] { "newsletter@biedronka.pl", " Noreply@OLX.pl " } });

        Assert.Equal(expected, await Matches(rule, FakeMessage.FromSender(1, null, address)));
    }

    [Theory]
    [InlineData("info@tsunami-news.pl", true)]
    [InlineData("info@mail.tsunami-news.pl", true)]
    [InlineData("info@nottsunami-news.pl", false)]
    [InlineData("tsunami-news.pl@example.com", false)]
    [InlineData("x@podatki.biz", true)]
    public async Task SenderDomainInIncludesSubdomains(string address, bool expected)
    {
        // Wpisy jak w starej czarnej liście („@domena>”) są przyjmowane i normalizowane.
        var rule = Compile("sender-domain-in", new { domains = new[] { "tsunami-news.pl", "@podatki.biz>" } });

        Assert.Equal(expected, await Matches(rule, FakeMessage.FromSender(1, null, address)));
    }

    [Fact]
    public async Task SenderAndBodyFetchesBodyOnlyForMatchingSender()
    {
        var rule = Compile("sender-and-body-contains-any", new { sender = "noreply@olx.pl", fragments = new[] { "://reurl.cc/", "://rb.gy/" } });
        var otherSender = new FakeMessage { Uid = 1, From = [new MessageSender(null, "jan@example.com")], Body = "https://rb.gy/abc" };
        var olxWithLink = new FakeMessage { Uid = 2, From = [new MessageSender("OLX", "noreply@olx.pl")], Body = "Kliknij https://RB.GY/abc" };
        var olxWithoutLink = new FakeMessage { Uid = 3, From = [new MessageSender("OLX", "noreply@olx.pl")], Body = "Twoje ogłoszenie" };

        Assert.False(await Matches(rule, otherSender));
        Assert.True(await Matches(rule, olxWithLink));
        Assert.False(await Matches(rule, olxWithoutLink));
        Assert.Equal(0, otherSender.BodyFetches);
        Assert.Equal(1, olxWithLink.BodyFetches);
    }

    [Fact]
    public void MarkOldReadCompilesDays()
    {
        var rule = Assert.IsType<MarkOldReadRule>(RuleCatalog.Find("mark-old-read")!.Compile(Rule.Instance("mark-old-read", new { days = 7 })));

        Assert.Equal(7, rule.Days);
    }

    [Theory]
    [InlineData("subject-ends-with", """{ "text": "   " }""", "pusty")]
    [InlineData("subject-ends-with", """{ "text": 5 }""", "tekstem")]
    [InlineData("subject-ends-with", """{ }""", "brak parametru")]
    [InlineData("subject-ends-with", """{ "text": "x", "extra": "y" }""", "nieznany parametr")]
    [InlineData("sender-address-in", """{ "addresses": [] }""", "pusta")]
    [InlineData("sender-address-in", """{ "addresses": ["brak-malpy"] }""", "nie jest adresem")]
    [InlineData("sender-domain-in", """{ "domains": ["localhost"] }""", "nie jest domeną")]
    [InlineData("sender-name-ends-with", """{ "address": "a@b@c", "text": "x" }""", "nie jest adresem")]
    [InlineData("mark-old-read", """{ "days": 0 }""", "liczba dni")]
    [InlineData("mark-old-read", """{ "days": "7" }""", "liczba dni")]
    public void InvalidParametersAreRejectedWithPolishMessage(string definition, string parametersJson, string expectedFragment)
    {
        var parameters = System.Text.Json.JsonDocument.Parse(parametersJson).RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone());
        var instance = new RuleInstanceConfig("r1", definition, "Moja reguła", RuleMode.Active, parameters);

        var error = Assert.Throws<RuleConfigException>(() => RuleCatalog.Find(definition)!.Compile(instance));
        Assert.Contains(expectedFragment, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Moja reguła", error.Message);
    }

    [Fact]
    public void RuleSetSkipsOffRulesAndReportsProblemsWithoutStoppingOthers()
    {
        var set = RuleSet.Compile(
        [
            Rule.Instance("subject-ends-with", new { text = " /o2" }, id: "a"),
            Rule.Instance("subject-contains", new { text = "x" }, RuleMode.Test, id: "b"),
            Rule.Instance("subject-contains", new { text = "y" }, RuleMode.Off, id: "c"),
            Rule.Instance("no-such-definition", new { text = "z" }, id: "d"),
            Rule.Instance("subject-contains", new { text = "" }, id: "e"),
            Rule.Instance("mark-old-read", new { days = 7 }, RuleMode.Test, id: "f"),
        ]);

        Assert.Equal(["a"], set.ActiveMessageRules.Select(r => r.Id));
        Assert.Equal(["b"], set.TestMessageRules.Select(r => r.Id));
        Assert.Equal(["f"], set.MarkOldReadRules.Select(r => r.Id));
        Assert.Equal(["d", "e"], set.Problems.Select(p => p.RuleId));
        Assert.Contains("nieznana definicja", set.Problems[0].Message);
    }

    private static MessageRule Compile(string definition, object parameters) =>
        Assert.IsType<MessageRule>(RuleCatalog.Find(definition)!.Compile(Rule.Instance(definition, parameters)));

    private static async Task<bool> Matches(MessageRule rule, IMessageView message) =>
        await rule.MatchesAsync(message, TestContext.Current.CancellationToken);
}
