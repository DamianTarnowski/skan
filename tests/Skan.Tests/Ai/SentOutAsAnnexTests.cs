namespace Skan.Tests.Ai;

/// <summary>Contracts that were sent out as an annex to something else and have that over their titles.</summary>
public class SentOutAsAnnexTests
{
    private const string Contract = """
        # UMOWA
        zawarta między Portem a Latarnikiem, zwanymi dalej stronami umowy.
        § 1. Przedmiot umowy
        1. Latarnik pilnuje lampy.
        2. Port płaci wykonawcy.
        § 2. Termin
        Umowę zawiera się na rok.
        § 3. Kary
        Strony nie przewidują kar.
        """;

    [Theory]
    [InlineData("Załącznik nr 10 do SWZ\n")]
    [InlineData("LA.271.4.2026\nZałącznik nr 10 do SWZ\n")]
    public void Their_sections_are_cited_without_it(string top)
    {
        var document = ProvisionTests.Lines(top + Contract);
        Assert.Equal(["załącznik nr 10", "§ 1", "§ 1 ust. 1", "§ 1 ust. 2", "§ 2", "§ 3"], ProvisionTests.Addresses(document));
        var paragraph = Assert.Single(document.Provisions().Find("§ 1 ust. 2"));
        Assert.Equal("załącznik nr 10, § 1 ust. 2", paragraph.Path);
        Assert.Same(paragraph, Assert.Single(document.Provisions().Find("załącznik nr 10 § 1 ust. 2")));
    }

    [Fact]
    public void An_annex_of_their_own_comes_after_them()
    {
        var document = ProvisionTests.Lines("Załącznik nr 10 do SWZ\n" + Contract + "\n# Załącznik nr 1 do umowy\n1. Lampa.\n2. Olej.");
        Assert.Equal(["§ 3", "załącznik nr 1", "załącznik nr 1 ust. 1", "załącznik nr 1 ust. 2"], ProvisionTests.Addresses(document)[^4..]);
    }

    [Fact]
    public void Where_annexes_are_all_there_is_each_is_named()
    {
        var document = ProvisionTests.Lines("# Załącznik nr 1\n" + Contract + "\n# Załącznik nr 2\n" + Contract);
        Assert.Contains("załącznik nr 1 § 2", ProvisionTests.Addresses(document));
        Assert.Contains("załącznik nr 2 § 2", ProvisionTests.Addresses(document));
    }
}
