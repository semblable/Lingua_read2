using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LinguaReadApi.Tests;

public partial class AccountModeEndpointTests
{
    [Theory]
    [InlineData(AccountMode.SharedLocal)]
    [InlineData(AccountMode.Online)]
    public async Task AccountAudio_UploadStreamsRangesAndStoresOnlyOwnerProgress(string mode)
    {
        var root = Directory.CreateTempSubdirectory("lingua-account-audio-");
        try
        {
            using var fixture = new Fixture(mode, webRootPath: root.FullName);
            using var browser = fixture.Client();
            SignedIn owner;
            SignedIn peer;
            if (mode == AccountMode.Online)
                (owner, peer) = await EnrollOnlineAccountsAsync(fixture, browser);
            else
            {
                var reader = await Create(browser, "Audio reader", Password);
                var other = await Create(browser, "Other reader", null);
                owner = await Select(browser, reader.Id, Password);
                peer = await Select(browser, other.Id);
            }
            Assert.Contains("audio", owner.Status.Capabilities!);

            var userId = owner.Status.UserId!.Value;
            int languageId;
            int bookId;
            using (var scope = fixture.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var language = new Language { Name = "Synthetic audio language", Code = "en" };
                var book = new Book { Title = "Synthetic audio book", Language = language, UserId = userId };
                db.Books.Add(book);
                await db.SaveChangesAsync();
                languageId = language.LanguageId;
                bookId = book.BookId;
            }
            var payload = Enumerable.Range(0, 64).Select(value => (byte)value).ToArray();
            using var lessonForm = new MultipartFormDataContent();
            lessonForm.Add(new StringContent("Audio test lesson"), "Title");
            lessonForm.Add(new StringContent(languageId.ToString()), "LanguageId");
            lessonForm.Add(new ByteArrayContent(payload), "AudioFile", "lesson.mp3");
            lessonForm.Add(new StringContent("1\n00:00:00,000 --> 00:00:04,000\nTest transcript."), "SrtFile", "lesson.srt");
            using var unauthenticated = await Send(browser, HttpMethod.Post, "/api/internal/upload/audio");
            Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
            using var oversized = await Send(browser, HttpMethod.Post, "/api/internal/upload/audio", session: owner,
                configure: request => request.Headers.Add("X-Upload-Content-Length", (AudioImportLimits.RequestBytes + 1).ToString()));
            Assert.Equal(HttpStatusCode.Forbidden, oversized.StatusCode);
            using var lesson = await Send(browser, HttpMethod.Post, "/api/texts/audio", session: owner,
                configure: request => request.Content = lessonForm);
            Assert.Equal(HttpStatusCode.Created, lesson.StatusCode);
            var textId = (await lesson.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("textId").GetInt32();

            using var bookForm = new MultipartFormDataContent();
            bookForm.Add(new ByteArrayContent(payload), "Files", "track.m4b");
            using var bookUpload = await Send(browser, HttpMethod.Post, $"/api/books/{bookId}/audiobook",
                session: owner, configure: request => request.Content = bookForm);
            Assert.Equal(HttpStatusCode.NoContent, bookUpload.StatusCode);
            using var bookResponse = await Send(browser, HttpMethod.Get, $"/api/books/{bookId}", session: owner);
            var track = (await bookResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("audiobookTracks")[0];
            var trackId = track.GetProperty("trackId").GetInt32();
            using var oldStaticPath = await Send(browser, HttpMethod.Get, "/" + track.GetProperty("filePath").GetString(), session: owner);
            Assert.Equal(HttpStatusCode.Forbidden, oldStaticPath.StatusCode);

            fixture.Services.GetRequiredService<IConfiguration>()["AccountMedia:QuotaGiB"] = "1";
            using var overQuota = await Send(browser, HttpMethod.Post, "/api/texts/audio", session: owner,
                configure: request =>
                {
                    // Report a size that would fit with one existing file. The
                    // quota must count both the lesson and the audiobook track.
                    request.Content = new MultipartFormDataContent();
                    request.Content.Headers.ContentLength = 1024L * 1024 * 1024 - payload.Length;
                });
            Assert.Equal(HttpStatusCode.Conflict, overQuota.StatusCode);

            foreach (var path in new[] { $"/api/media/audio-lessons/{textId}", $"/api/media/audiobooks/{bookId}/{trackId}" })
            {
                using var range = await Media(HttpMethod.Get, path, owner, owner.Context, new RangeHeaderValue(3, 5));
                Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
                Assert.Equal(new byte[] { 3, 4, 5 }, await range.Content.ReadAsByteArrayAsync());
                Assert.Equal("bytes 3-5/64", range.Content.Headers.ContentRange?.ToString());
                Assert.True(range.Headers.CacheControl?.NoStore == true);
                using var unsatisfiable = await Media(HttpMethod.Get, path, owner, owner.Context, new RangeHeaderValue(200, 300));
                Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, unsatisfiable.StatusCode);
                using var head = await Media(HttpMethod.Head, path, owner, owner.Context);
                Assert.Equal(HttpStatusCode.OK, head.StatusCode);
                Assert.Equal(payload.Length, head.Content.Headers.ContentLength);
                Assert.Empty(await head.Content.ReadAsByteArrayAsync());
                using var wrongOwner = await Media(HttpMethod.Get, path, peer, peer.Context);
                Assert.Equal(HttpStatusCode.NotFound, wrongOwner.StatusCode);
                using var stale = await Media(HttpMethod.Get, path, peer, owner.Context, new RangeHeaderValue(3, 5));
                Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
                using var unsigned = await Media(HttpMethod.Get, path, null, owner.Context);
                Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
            }

            using var subtitle = await Send(browser, HttpMethod.Get, $"/api/texts/{textId}/srt", session: owner);
            Assert.Contains("Test transcript.", await subtitle.Content.ReadAsStringAsync());
            using var seek = await Send(browser, HttpMethod.Put, "/api/activity/audiolessonprogress",
                new { textId, currentPosition = 3.125 }, owner);
            Assert.Equal(HttpStatusCode.OK, seek.StatusCode);
            using var position = await Send(browser, HttpMethod.Get, $"/api/activity/audiolessonprogress/{textId}", session: owner);
            Assert.Equal(3.125, (await position.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("currentPosition").GetDouble());
            using var forbiddenSeek = await Send(browser, HttpMethod.Put, "/api/activity/audiolessonprogress",
                new { textId, currentPosition = 1 }, peer);
            Assert.Equal(HttpStatusCode.NotFound, forbiddenSeek.StatusCode);
            using var otherTrack = await Send(browser, HttpMethod.Get, $"/api/activity/audiobookprogress/{bookId}", session: peer);
            Assert.Equal(HttpStatusCode.NotFound, otherTrack.StatusCode);
            using var logOut = await Send(browser, HttpMethod.Post, "/api/auth/logout", new { }, owner);
            Assert.Equal(HttpStatusCode.OK, logOut.StatusCode);
            using var revoked = await Media(HttpMethod.Get, $"/api/media/audio-lessons/{textId}", owner, owner.Context);
            Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);

            async Task<HttpResponseMessage> Media(HttpMethod method, string path, SignedIn? session, Guid context, RangeHeaderValue? range = null)
            {
                using var request = new HttpRequestMessage(method, $"{path}?protocol=1&context={context:D}");
                if (session != null) request.Headers.Add("Cookie", session.Cookie);
                request.Headers.Range = range;
                return await browser.SendAsync(request);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
