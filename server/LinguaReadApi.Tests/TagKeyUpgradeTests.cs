using LinguaReadApi.Data;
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
    public async Task LegacyUpgrade_UsesSameWhitespaceAndDottedIRulesAsPreviouslyStampedDatabase()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using var db = target.Context();
        await db.Database.MigrateAsync("20261212095315_AddSrsCardRemoval");
        db.Users.Add(new User { Id = Guid.NewGuid(), UserName = "owner" });
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("""INSERT INTO "Tags" ("Name") VALUES (E'\tParis\t'), ('I'), (U&'\0130')""");
        await db.Database.MigrateAsync();
        var keys = await db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Name, x => x.NormalizedName);
        Assert.Equal("paris", keys["\tParis\t"]);
        Assert.Equal("i", keys["I"]);
        Assert.Equal("\u0130", keys["\u0130"]);
    }

    [PostgresStudyFact]
    public async Task StartupPreflightAndReconcile_NormalizesNonAsciiSpaces_AndDetectsCollisions()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using var db = target.Context();
        await db.Database.MigrateAsync();
        var owner = Guid.NewGuid();
        db.Users.Add(new User { Id = owner, UserName = "tagowner" });
        var nbspTag = new Tag { UserId = owner, Name = "\u00A0Paris\u00A0", NormalizedName = "\u00A0paris\u00A0" };
        var ideoTag = new Tag { UserId = owner, Name = "\u3000Tokyo\u3000", NormalizedName = "\u3000tokyo\u3000" };
        var book = new Book { UserId = owner, Title = "Tags", Language = new Language { Name = "French", Code = "fr" } };
        db.Tags.AddRange(nbspTag, ideoTag);
        db.BookTags.AddRange(new BookTag { Book = book, Tag = nbspTag }, new BookTag { Book = book, Tag = ideoTag });
        await db.SaveChangesAsync();

        await InstallationStartup.ReconcileTagKeysAsync(db, CancellationToken.None);
        Assert.Equal("paris", (await db.Tags.AsNoTracking().SingleAsync(t => t.TagId == nbspTag.TagId)).NormalizedName);
        Assert.Equal("tokyo", (await db.Tags.AsNoTracking().SingleAsync(t => t.TagId == ideoTag.TagId)).NormalizedName);
        Assert.Equal(2, await db.BookTags.CountAsync());

        // Adding a conflicting NBSP/ideographic variant is detected by PreflightTagsAsync.
        db.Tags.Add(new Tag { UserId = owner, Name = "Paris\u3000", NormalizedName = "paris\u3000" });
        await db.SaveChangesAsync();
        var err = await Assert.ThrowsAsync<InvalidOperationException>(() => InstallationStartup.PreflightTagsAsync(db, CancellationToken.None));
        Assert.Contains("colliding book tags", err.Message);
    }
}
