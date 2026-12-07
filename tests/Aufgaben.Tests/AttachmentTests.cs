using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Aufgaben.Api.Contracts;
using Aufgaben.Api.Data;
using Aufgaben.Api.Infrastructure;
using Aufgaben.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Aufgaben.Tests;

public class AttachmentRuleTests
{
    // 1×1-PNG
    internal static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    public void Images_are_recognized_by_their_first_bytes_not_by_name()
    {
        Assert.Equal("image/png", AttachmentRules.ImageType(Png));
        Assert.Equal("image/jpeg", AttachmentRules.ImageType([0xFF, 0xD8, 0xFF, 0xE0, 0, 0]));
        Assert.Equal("image/gif", AttachmentRules.ImageType("GIF89a......"u8.ToArray()));
        Assert.Equal("image/webp", AttachmentRules.ImageType("RIFF\0\0\0\0WEBPVP8 "u8.ToArray()));
        Assert.Null(AttachmentRules.ImageType("<svg xmlns=\"http://www.w3.org/2000/svg\"><script/></svg>"u8.ToArray()));
        Assert.Null(AttachmentRules.ImageType("%PDF-1.7"u8.ToArray()));
    }

    [Fact]
    public void Declared_content_type_is_cleaned_and_image_wins()
    {
        Assert.Equal("image/png", AttachmentRules.ContentType("application/pdf", Png));
        Assert.Equal("text/html", AttachmentRules.ContentType("text/html; charset=utf-8", "<p>x</p>"u8.ToArray()));
        Assert.Equal("application/octet-stream", AttachmentRules.ContentType("<script>alert(1)</script>", "x"u8.ToArray()));
        Assert.Equal("application/octet-stream", AttachmentRules.ContentType(null, "x"u8.ToArray()));
        // Angegebener Bildtyp ohne Bildinhalt gilt nicht
        Assert.Equal("application/octet-stream", AttachmentRules.ContentType("image/png", "<script>alert(1)</script>"u8.ToArray()));
        Assert.Equal("application/octet-stream", AttachmentRules.ContentType("image/svg+xml", "<svg/>"u8.ToArray()));
    }

    [Theory]
    [InlineData("rechnung.pdf.exe")]
    [InlineData("datei.exe.")]
    [InlineData("skript.PS1")]
    [InlineData("verknuepfung.lnk ")]
    public void Programs_and_scripts_are_blocked(string name)
    {
        var e = Assert.Throws<ApiException>(() => AttachmentRules.CheckFile(name, [1, 2, 3]));
        Assert.Equal(400, e.Status);
    }

    [Fact]
    public void Empty_and_too_large_files_are_rejected_names_are_cleaned()
    {
        Assert.Equal(400, Assert.Throws<ApiException>(() => AttachmentRules.CheckFile("a.txt", [])).Status);
        Assert.Equal(413, Assert.Throws<ApiException>(() => AttachmentRules.CheckFile("a.txt", new byte[AttachmentRules.MaxFileBytes + 1])).Status);
        Assert.Equal("anhang", AttachmentRules.CheckFile("  ", [1]));
        Assert.Equal("Angebot Dach.pdf", AttachmentRules.CheckFile("Angebot Dach.pdf", [1]));
    }
}

/// <summary>Erledigt, und es kommt ein zusätzlicher oder geänderter Anhang zurück.</summary>
public class ReturnedAttachmentTests
{
    private static TaskAttachment A(int id, int? by, string sha, string name = "Formular.pdf") =>
        new() { Id = id, FileName = name, AddedById = by, Sha256 = sha };

    [Fact]
    public void Additional_and_changed_files_count_identical_copies_do_not()
    {
        var task = new TaskItem
        {
            Title = "Formular ausfüllen",
            CreatedById = 1,
            AssigneeId = 2,
            Attachments =
            [
                A(1, 1, "aaa"), // mitgegeben
                A(2, null, "bbb", "Alt.pdf"), // aus der Zeit, bevor festgehalten wurde, wer hochlädt
                A(3, 2, "aaa"), // unverändert noch einmal hochgeladen
                A(4, 2, "bbb", "Kopie.pdf"), // derselbe Inhalt unter anderem Namen
                A(5, 2, "ccc"), // ausgefüllt: gleicher Name, anderer Inhalt
                A(6, 3, "ddd", "Foto.png"), // zusätzlich, von einer dritten Person
                A(7, 1, "eee", "Nachtrag.pdf"), // von der Person selbst, die die Aufgabe angelegt hat
            ],
        };
        Assert.Equal(new[] { 5, 6 }, TaskService.NewAttachments(task).Select(a => a.Id));

        task.Attachments.Clear();
        Assert.Empty(TaskService.NewAttachments(task));
    }

    [Fact]
    public void The_notification_names_the_files_and_shortens_long_lists()
    {
        Assert.Equal("", TaskService.AttachmentLine([]));
        Assert.Equal("Neuer Anhang: Formular.pdf", TaskService.AttachmentLine([A(1, 2, "a")]));
        Assert.Equal("Neue Anhänge: Formular.pdf, Foto.png", TaskService.AttachmentLine([A(1, 2, "a"), A(2, 2, "b", "Foto.png")]));
        var many = Enumerable.Range(1, 8).Select(i => A(i, 2, $"h{i}", $"Bild {i}.png")).ToList();
        Assert.Equal("Neue Anhänge: Bild 1.png, Bild 2.png, Bild 3.png, Bild 4.png, Bild 5.png und 3 weitere", TaskService.AttachmentLine(many));
    }

    [Fact]
    public void The_texts_reuse_the_completed_activity_and_teams_previews_the_attachment()
    {
        var n = new Notification
        {
            Kind = NotificationOutbox.CompletedWithAttachment,
            Title = "Formular ausfüllen",
            ActorName = "Maria Klein",
            Body = "Neuer Anhang: Formular.pdf",
        };
        var (type, subject, preview) = NotificationTexts.For(n);
        Assert.Equal("taskCompleted", type); // vorhandene Aktivität, kein neues Teams-Paket
        Assert.Equal("Erledigt mit neuem Anhang: Formular ausfüllen", subject);
        Assert.Equal("Maria Klein hat „Formular ausfüllen“ erledigt", preview);
        Assert.Equal("Neuer Anhang: Formular.pdf", NotificationTexts.TeamsPreview(n));

        // Ohne neuen Anhang bleibt die Vorschau in Teams, wie sie war
        var plain = new Notification { Kind = NotificationOutbox.Completed, Title = "Formular ausfüllen", ActorName = "Maria Klein" };
        Assert.Equal("Maria Klein hat „Formular ausfüllen“ erledigt", NotificationTexts.TeamsPreview(plain));
    }
}

[Collection("api")]
public sealed class AttachmentApiTests(AppFixture app)
{
    private static async Task<T> Read<T>(HttpResponseMessage res)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web)!;
    }

    private static async Task<HttpResponseMessage> Upload(HttpClient client, int taskId, string name, byte[] data, string type = "application/octet-stream")
    {
        using var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return await client.PostAsync($"/api/tasks/{taskId}/attachments?name={Uri.EscapeDataString(name)}", content);
    }

    /// <summary>Fehlermeldung aus der JSON-Antwort, im Rohtext stehen Umlaute als Escape-Folgen.</summary>
    private static async Task<string> Error(HttpResponseMessage res) =>
        JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString() ?? "";

    [Fact]
    public async Task Pasted_screenshot_is_stored_previewed_downloaded_and_removed()
    {
        var thomas = await app.LoginAsync("dev-thomas");
        var task = await Read<TaskDto>(await thomas.PostAsJsonAsync("/api/tasks", new { title = "Mangel Treppenhaus dokumentieren" }));

        var shot = await Read<AttachmentDto>(await Upload(thomas, task.Id, "Bildschirmfoto 2026-11-21 14-05-09.png", AttachmentRuleTests.Png, "image/png"));
        Assert.Equal("image/png", shot.ContentType);
        Assert.Equal(AttachmentRuleTests.Png.Length, shot.Size);

        // In der Aufgabe sichtbar, mit Eintrag im Verlauf
        var detail = JsonDocument.Parse(await thomas.GetStringAsync($"/api/tasks/{task.Id}")).RootElement;
        Assert.Contains(detail.GetProperty("task").GetProperty("attachments").EnumerateArray(), a => a.GetProperty("id").GetInt32() == shot.Id);
        Assert.Contains(detail.GetProperty("events").EnumerateArray(), e => e.GetProperty("kind").GetString() == "anhang");

        // Vorschau als Bild, Download weiterhin als Datei
        var preview = await thomas.GetAsync($"/api/tasks/{task.Id}/attachments/{shot.Id}/vorschau");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Equal("image/png", preview.Content.Headers.ContentType?.MediaType);
        Assert.Equal(AttachmentRuleTests.Png, await preview.Content.ReadAsByteArrayAsync());
        var download = await thomas.GetAsync($"/api/tasks/{task.Id}/attachments/{shot.Id}");
        Assert.Equal("application/octet-stream", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);

        // Entfernen löscht auch den Inhalt
        await Read<TaskDto>(await thomas.DeleteAsync($"/api/tasks/{task.Id}/attachments/{shot.Id}"));
        Assert.Equal(HttpStatusCode.NotFound, (await thomas.GetAsync($"/api/tasks/{task.Id}/attachments/{shot.Id}")).StatusCode);
        Assert.False(await app.WithDbAsync(db => db.AttachmentBlobs.AnyAsync(b => b.AttachmentId == shot.Id)));
    }

    [Fact]
    public async Task Other_files_get_no_preview_and_programs_are_refused()
    {
        var thomas = await app.LoginAsync("dev-thomas");
        var task = await Read<TaskDto>(await thomas.PostAsJsonAsync("/api/tasks", new { title = "Angebot prüfen" }));

        // Ein „Bild“, das in Wahrheit HTML ist, bekommt keine Vorschau
        var fake = await Read<AttachmentDto>(await Upload(thomas, task.Id, "bild.png", Encoding.UTF8.GetBytes("<script>alert(1)</script>"), "image/png"));
        Assert.Equal("application/octet-stream", fake.ContentType);
        Assert.Equal(HttpStatusCode.NotFound, (await thomas.GetAsync($"/api/tasks/{task.Id}/attachments/{fake.Id}/vorschau")).StatusCode);

        var exe = await Upload(thomas, task.Id, "rechnung.pdf.exe", [0x4D, 0x5A, 0x90, 0x00]);
        Assert.Equal(HttpStatusCode.BadRequest, exe.StatusCode);
        Assert.Contains("„.exe“", await Error(exe));

        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(thomas, task.Id, "leer.txt", [])).StatusCode);
        var tooLarge = await Upload(thomas, task.Id, "gross.bin", new byte[AttachmentRules.MaxFileBytes + 1]);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Contains("10 MB", await Error(tooLarge));
    }

    [Fact]
    public async Task Only_people_who_may_edit_can_add_and_the_count_is_limited()
    {
        var thomas = await app.LoginAsync("dev-thomas");
        var maria = await app.LoginAsync("dev-maria");
        var task = await Read<TaskDto>(await thomas.PostAsJsonAsync("/api/tasks", new { title = "Private Notiz" }));

        // Fremde private Aufgabe: weder hochladen noch löschen noch sehen
        Assert.Equal(HttpStatusCode.NotFound, (await Upload(maria, task.Id, "a.txt", [1])).StatusCode);
        var mine = await Read<AttachmentDto>(await Upload(thomas, task.Id, "a.txt", [1], "text/plain"));
        Assert.Equal(HttpStatusCode.NotFound, (await maria.DeleteAsync($"/api/tasks/{task.Id}/attachments/{mine.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await maria.GetAsync($"/api/tasks/{task.Id}/attachments/{mine.Id}")).StatusCode);

        for (var i = 1; i < AttachmentRules.MaxPerTask; i++)
        {
            await Read<AttachmentDto>(await Upload(thomas, task.Id, $"teil-{i}.txt", [1], "text/plain"));
        }
        var over = await Upload(thomas, task.Id, "zu-viel.txt", [1]);
        Assert.Equal(HttpStatusCode.BadRequest, over.StatusCode);
        Assert.Contains($"{AttachmentRules.MaxPerTask} Anhänge", await Error(over));
    }

    [Fact]
    public async Task Completing_with_a_filled_in_form_tells_the_creator_about_the_new_attachment()
    {
        var anna = await app.LoginAsync("dev-anna");
        var maria = await app.LoginAsync("dev-maria");
        var annaId = await app.WithDbAsync(db => db.Users.Where(u => u.EntraOid == "dev-anna").Select(u => u.Id).SingleAsync());
        var mariaId = await app.WithDbAsync(db => db.Users.Where(u => u.EntraOid == "dev-maria").Select(u => u.Id).SingleAsync());
        var form = Encoding.UTF8.GetBytes("Name:\nDatum:\n");

        var task = await Read<TaskDto>(await anna.PostAsJsonAsync("/api/tasks", new { title = "Selbstauskunft ausfüllen", assigneeId = mariaId }));
        var given = await Read<AttachmentDto>(await Upload(anna, task.Id, "Selbstauskunft.txt", form, "text/plain"));
        Assert.False(given.IsNew);
        Assert.Equal(annaId, given.AddedById);

        // Dieselbe Datei unverändert noch einmal hochgeladen: nichts Neues
        var copy = await Read<AttachmentDto>(await Upload(maria, task.Id, "Selbstauskunft.txt", form, "text/plain"));
        Assert.False(copy.IsNew);
        // Ausgefüllt: gleicher Name, anderer Inhalt
        var filled = await Read<AttachmentDto>(await Upload(maria, task.Id, "Selbstauskunft.txt", Encoding.UTF8.GetBytes("Name: Maria Klein\nDatum: 07.12.2026\n"), "text/plain"));
        Assert.True(filled.IsNew);
        Assert.Equal(mariaId, filled.AddedById);

        var done = await Read<TaskDto>(await maria.PostAsync($"/api/tasks/{task.Id}/complete", null));
        Assert.Equal(new[] { filled.Id }, done.Attachments.Where(a => a.IsNew).Select(a => a.Id));

        // Eine Nachricht an Anna, die den Anhang nennt (der Versand schickt sie über Teams und E-Mail)
        var note = await app.WithDbAsync(db => db.Notifications.SingleAsync(n => n.UserId == annaId && n.TaskId == task.Id));
        Assert.Equal(NotificationOutbox.CompletedWithAttachment, note.Kind);
        Assert.Equal("Neuer Anhang: Selbstauskunft.txt", note.Body);
        Assert.Equal("Maria Klein", note.ActorName);

        // In Annas Liste trägt die erledigte Aufgabe den Hinweis
        var delegated = await Read<List<TaskDto>>(await anna.GetAsync("/api/tasks?view=delegiert"));
        Assert.Contains(delegated.Single(t => t.Id == task.Id).Attachments, a => a.IsNew && a.AddedById == mariaId);

        // Kommt nichts Neues zurück, bleibt es bei der üblichen Nachricht
        var plain = await Read<TaskDto>(await anna.PostAsJsonAsync("/api/tasks", new { title = "Unterlagen ablegen", assigneeId = mariaId }));
        await Read<AttachmentDto>(await Upload(anna, plain.Id, "Unterlagen.txt", form, "text/plain"));
        await Read<AttachmentDto>(await Upload(maria, plain.Id, "Kopie.txt", form, "text/plain"));
        await Read<TaskDto>(await maria.PostAsync($"/api/tasks/{plain.Id}/complete", null));
        var usual = await app.WithDbAsync(db => db.Notifications.SingleAsync(n => n.UserId == annaId && n.TaskId == plain.Id));
        Assert.Equal(NotificationOutbox.Completed, usual.Kind);
        Assert.Equal("", usual.Body);
    }
}
