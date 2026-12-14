using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace LinguaReadApi.Tests;

[Collection("Postgres study database")]
public sealed class TagKeyUpgradeTests
{
    private const string Previous = "20261212202735_AddAccountModes";

    [PostgresStudyFact]
    public async Task AlreadyStampedUpgrade_RefusesOwnerCollisionsThenPreservesLinksAndOtherOwners()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using var db = target.Context();
        await db.Database.MigrateAsync(Previous);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        db.Users.AddRange(new User { Id = first, UserName = "first" }, new User { Id = second, UserName = "second" });
        var padded = new Tag { UserId = first, Name = "\tParis\t", NormalizedName = "\tparis\t" };
        var conflicting = new Tag { UserId = first, Name = "Paris", NormalizedName = "paris" };
        var unrelated = new Tag { UserId = second, Name = "\nParis", NormalizedName = "\nparis" };
        db.Tags.AddRange(padded, conflicting, unrelated);
        var book = new Book { UserId = first, Title = "Test", Language = new Language { Name = "French", Code = "fr" } };
        db.BookTags.Add(new BookTag { Book = book, Tag = padded });
        await db.SaveChangesAsync();

        var failure = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync());
        Assert.Contains("colliding book tags", failure.MessageText);
        Assert.Contains(first.ToString(), failure.MessageText);
        Assert.DoesNotContain("Paris", failure.MessageText);
        Assert.Equal(Previous, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal("\nparis", (await db.Tags.AsNoTracking().SingleAsync(t => t.UserId == second)).NormalizedName);

        conflicting.Name = "London";
        conflicting.NormalizedName = "london";
        await db.SaveChangesAsync();
        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();
        var linked = await db.BookTags.AsNoTracking().Include(link => link.Tag).SingleAsync();
        Assert.Equal(book.BookId, linked.BookId);
        Assert.Equal(padded.TagId, linked.TagId);
        Assert.Equal(first, linked.Tag.UserId);
        Assert.Equal("paris", linked.Tag.NormalizedName);
        Assert.Equal("paris", (await db.Tags.AsNoTracking().SingleAsync(t => t.UserId == second)).NormalizedName);
        Assert.Equal(3, await db.Tags.CountAsync());
    }

    [PostgresStudyFact]
    public async Task LegacyUpgrade_UsesSameWhitespaceRulesAsPreviouslyStampedDatabase()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using var db = target.Context();
        await db.Database.MigrateAsync("20261212095315_AddSrsCardRemoval");
        db.Users.Add(new User { Id = Guid.NewGuid(), UserName = "owner" });
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("""INSERT INTO "Tags" ("Name") VALUES (E'\tParis\t')""");
        await db.Database.MigrateAsync();
        Assert.Equal("paris", (await db.Tags.AsNoTracking().SingleAsync()).NormalizedName);
    }
}
