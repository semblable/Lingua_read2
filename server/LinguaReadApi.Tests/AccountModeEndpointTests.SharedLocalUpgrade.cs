using System.Net;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace LinguaReadApi.Tests;

public partial class AccountModeEndpointTests
{
    [PostgresStudyFact]
    public async Task SharedLocalUpgrade_RetriesInterruptedSchemaMigrationWithBothProfilesIntact()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await target.InitializePreviousAccountSchemaAsync(AccountMode.SharedLocal);
        var hostBefore = await File.ReadAllTextAsync(target.RecordFile);
        var record = InstallationStartup.ReadRecord(target.RecordFile)!;
        var configuration = target.Configuration("start", AccountMode.SharedLocal);
        var profiles = new[] { (Name: "First reader", Secret: (string?)null), (Name: "Second reader", Secret: Password) };
        var books = new List<(Book Book, Tag Tag, string? Secret)>();

        await using var db = target.PreviousContext();
        var french = await db.Languages.SingleAsync(x => x.Code == "fr");
        foreach (var (name, secret) in profiles)
        {
            var user = AccountLifecycle.NewUser();
            AccountLifecycle.SetPassword(user, secret, new PasswordHasher<User>());
            db.Users.Add(user);
            db.AccountAccess.Add(new AccountAccess
            {
                UserId = user.Id, Mode = AccountMode.SharedLocal, Role = AccountAccess.Profile,
                Enabled = true, DisplayName = name, NormalizedProfileName = AccountLifecycle.ProfileName(name).Key
            });
            db.UserSettings.Add(ManualStudySettings.Create(user.Id, DateTimeOffset.UtcNow));
            // The original AddAccountModes migration trimmed only ASCII spaces before lowercasing.
            var tag = new Tag { UserId = user.Id, Name = "\tParis\t", NormalizedName = "\tparis\t" };
            var book = new Book { UserId = user.Id, Title = "French reader", LanguageId = french.LanguageId };
            db.BookTags.Add(new BookTag { Book = book, Tag = tag });
            books.Add((book, tag, secret));
        }
        var firstOwner = books[0].Book.UserId;
        db.Tags.AddRange(
            new Tag { UserId = firstOwner, Name = "I", NormalizedName = "i" },
            new Tag { UserId = firstOwner, Name = "\u0130", NormalizedName = "\u0130" });
        await db.SaveChangesAsync();
        var previousHistory = (await db.Database.GetAppliedMigrationsAsync()).ToArray();

        var collision = new Tag { UserId = firstOwner, Name = "\t\u0130\t", NormalizedName = "\t\u0130\t" };
        db.Tags.Add(collision);
        await db.SaveChangesAsync();
        var preflight = await Assert.ThrowsAsync<InvalidOperationException>(() => target.StartAsync(configuration, new AccountRuntime()));
        Assert.Contains("colliding book tags", preflight.Message);
        Assert.Equal(previousHistory, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(hostBefore, await File.ReadAllTextAsync(target.RecordFile));
        db.Tags.Remove(collision);
        await db.SaveChangesAsync();

        // Fail after the tag UPDATE and the new column, as EF attempts to record the migration.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION interrupt_schema_upgrade() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Interrupted before committing the schema migration';
            END $$;
            CREATE TRIGGER interrupt_schema_upgrade AFTER INSERT ON "__EFMigrationsHistory"
                FOR EACH ROW EXECUTE FUNCTION interrupt_schema_upgrade();
            """);
        var failure = await Assert.ThrowsAsync<PostgresException>(() => target.StartAsync(configuration, new AccountRuntime()));
        Assert.Equal("Interrupted before committing the schema migration", failure.MessageText);
        Assert.Equal(previousHistory, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(hostBefore, await File.ReadAllTextAsync(target.RecordFile));
        Assert.Equal(2, await db.Tags.CountAsync(x => x.NormalizedName == "\tparis\t"));
        Assert.Equal(2, await db.BookTags.CountAsync());
        await db.Database.ExecuteSqlRawAsync("""
            DROP TRIGGER interrupt_schema_upgrade ON "__EFMigrationsHistory";
            DROP FUNCTION interrupt_schema_upgrade();
            """);

        for (var restart = 0; restart < 2; restart++)
        {
            var runtime = new AccountRuntime();
            await target.StartAsync(configuration, runtime);
            Assert.Equal(AccountMode.SharedLocal, runtime.Mode);
            Assert.Equal(record.Id, runtime.InstallationId);
        }
        Assert.Equal(db.Database.GetMigrations(), await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(hostBefore, await File.ReadAllTextAsync(target.RecordFile));
        Assert.Equal("i", (await db.Tags.AsNoTracking().SingleAsync(x => x.UserId == firstOwner && x.Name == "I")).NormalizedName);
        Assert.Equal("\u0130", (await db.Tags.AsNoTracking().SingleAsync(x => x.UserId == firstOwner && x.Name == "\u0130")).NormalizedName);

        using var fixture = new Fixture(AccountMode.SharedLocal, target.ConnectionString, existing: record);
        using var browser = fixture.Client();
        foreach (var (book, tag, secret) in books)
        {
            var link = await db.BookTags.AsNoTracking().Include(x => x.Tag).SingleAsync(x => x.BookId == book.BookId);
            Assert.Equal(tag.TagId, link.TagId);
            Assert.Equal(book.UserId, link.Tag.UserId);
            Assert.Equal("paris", link.Tag.NormalizedName);

            var selected = await Select(browser, book.UserId, secret);
            Assert.Equal(book.UserId, selected.Status.UserId);
            using var ownBook = await Send(browser, HttpMethod.Get, $"/api/books/{book.BookId}", session: selected);
            Assert.Equal(HttpStatusCode.OK, ownBook.StatusCode);
            var other = books.Single(x => x.Book.UserId != book.UserId).Book;
            using var otherBook = await Send(browser, HttpMethod.Get, $"/api/books/{other.BookId}", session: selected);
            Assert.Equal(HttpStatusCode.NotFound, otherBook.StatusCode);
        }
    }
}
