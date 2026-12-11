using Microsoft.EntityFrameworkCore;
using Online.Favorites.Data;

namespace Online.Favorites.Tests;

public sealed class FavoritesStoreTests
{
    [Fact]
    public async Task Added_categories_are_numbered_in_order()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        using var t = new TestDatabase();
        await t.Store.AddCategoryAsync("News", cancellationToken);
        await t.Store.AddCategoryAsync(" Billing ", cancellationToken);

        var names = (await t.Store.GetCategoriesAsync(cancellationToken)).Select(c => (c.Ordinal, c.Name));
        Assert.Equal([(1, "News"), (2, "Billing")], names);
    }

    [Fact]
    public async Task Moving_swaps_with_the_neighbour_and_stops_at_the_ends()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        using var t = new TestDatabase();
        var a = await t.Store.AddCategoryAsync("A", cancellationToken);
        await t.Store.AddCategoryAsync("B", cancellationToken);
        var c = await t.Store.AddCategoryAsync("C", cancellationToken);

        await t.Store.MoveCategoryAsync(c.Id, -1, cancellationToken);
        await t.Store.MoveCategoryAsync(a.Id, -1, cancellationToken); // already first: no change

        Assert.Equal(["A", "C", "B"], (await t.Store.GetCategoriesAsync(cancellationToken)).Select(x => x.Name));
    }

    [Fact]
    public async Task Deleting_a_site_renumbers_only_its_own_category()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // The legacy app filtered on the wrong column here and never renumbered.
        using var t = new TestDatabase();
        var news = await t.Store.AddCategoryAsync("News", cancellationToken);
        var other = await t.Store.AddCategoryAsync("Other", cancellationToken);
        var first = await t.Store.AddSiteAsync(news.Id, "One", cancellationToken);
        await t.Store.AddSiteAsync(news.Id, "Two", cancellationToken);
        await t.Store.AddSiteAsync(news.Id, "Three", cancellationToken);
        await t.Store.AddSiteAsync(other.Id, "Elsewhere", cancellationToken);

        await t.Store.DeleteSiteAsync(first.Id, cancellationToken);

        using var read = t.NewContext();
        var newsSites = await read.Sites.Where(s => s.CategoryId == news.Id).OrderBy(s => s.Ordinal).Select(s => new { s.Ordinal, s.Name }).ToListAsync(cancellationToken);
        Assert.Equal([new { Ordinal = 1, Name = "Two" }, new { Ordinal = 2, Name = "Three" }], newsSites);
        Assert.Equal(1, (await read.Sites.SingleAsync(s => s.CategoryId == other.Id, cancellationToken)).Ordinal);
    }

    [Fact]
    public async Task Deleting_a_category_removes_its_sites_and_links()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var t = new TestDatabase();
        var news = await t.Store.AddCategoryAsync("News", cancellationToken);
        var site = await t.Store.AddSiteAsync(news.Id, "WBRZ-TV", cancellationToken);
        await t.Store.SaveLinkAsync(site.Id, LinkEnvironment.Public, "https://www.wbrz.com/", cancellationToken);

        await t.Store.DeleteCategoryAsync(news.Id, cancellationToken);

        using var read = t.NewContext();
        Assert.Empty(await read.Sites.ToListAsync(cancellationToken));
        Assert.Empty(await read.Links.ToListAsync(cancellationToken));
    }

    [Fact]
    public async Task Saving_a_link_twice_for_one_environment_updates_it()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var t = new TestDatabase();
        var site = await t.Store.AddSiteAsync((await t.Store.AddCategoryAsync("News", cancellationToken)).Id, "WBRZ-TV", cancellationToken);

        await t.Store.SaveLinkAsync(site.Id, LinkEnvironment.Public, "https://old.example/", cancellationToken);
        await t.Store.SaveLinkAsync(site.Id, LinkEnvironment.Public, "https://new.example/", cancellationToken);

        using var read = t.NewContext();
        Assert.Equal("https://new.example/", (await read.Links.SingleAsync(cancellationToken)).Url);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("not a url")]
    [InlineData("")]
    public async Task Unsafe_or_invalid_urls_are_rejected(string url)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var t = new TestDatabase();
        var site = await t.Store.AddSiteAsync((await t.Store.AddCategoryAsync("News", cancellationToken)).Id, "Site", cancellationToken);

        await Assert.ThrowsAsync<FavoritesValidationException>(() => t.Store.SaveLinkAsync(site.Id, LinkEnvironment.Public, url, cancellationToken));
    }

    [Fact]
    public async Task Every_change_evicts_the_cached_menu()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var t = new TestDatabase();
        var category = await t.Store.AddCategoryAsync("News", cancellationToken);
        await t.Store.RenameCategoryAsync(category.Id, "Headlines", cancellationToken);

        Assert.Equal([FavoritesStore.MenuCacheTag, FavoritesStore.MenuCacheTag], t.Cache.EvictedTags);
    }

    [Fact]
    public async Task Ai_assistants_are_seeded()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var t = new TestDatabase();
        var names = (await t.Store.GetQuickLinksAsync(cancellationToken)).Select(q => q.Name);
        Assert.Equal(["ChatGPT", "Claude", "Gemini", "Copilot", "Perplexity", "Grok"], names);
    }

    [Theory]
    [InlineData("../secret.svg")]
    [InlineData("sub/icon.svg")]
    [InlineData(@"sub\icon.svg")]
    [InlineData(".hidden.svg")]
    [InlineData("icon.png")]
    public async Task Assistant_icons_must_be_plain_svg_file_names(string icon)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var t = new TestDatabase();
        await Assert.ThrowsAsync<FavoritesValidationException>(() =>
            t.Store.AddQuickLinkAsync("Test", "https://example.com/", false, icon, cancellationToken));
    }

    [Theory]
    [InlineData("githubcopilot.svg")]
    [InlineData("OpenAI-black-monoblossom.svg")]
    [InlineData("meta_ai.v2.svg")]
    public async Task Assistant_icons_accept_ordinary_file_names(string icon)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var t = new TestDatabase();
        await t.Store.AddQuickLinkAsync("Test", "https://example.com/", false, icon, cancellationToken);
        Assert.Contains(await t.Store.GetQuickLinksAsync(cancellationToken), q => q.Icon == icon);
    }
}
