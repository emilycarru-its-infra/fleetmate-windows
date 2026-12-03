using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>New Ticket, a ticket's people and attachments, and a comment's files: the rules both apps share.</summary>
public class TicketsCreateAttachTests
{
    private static TdxPerson Person(string name, string? email = null, bool withUid = true) =>
        new() { Uid = withUid ? Guid.NewGuid() : null, FullName = name, PrimaryEmail = email };

    // MARK: - New Ticket

    [Fact]
    public void ADraftNeedsATitleAndARequestor()
    {
        var draft = NewTicketDraft.For(Person("Avery Kim", "avery@example.edu"));
        Assert.Equal("A title is required.", draft.Validate());
        draft.Title = "   ";
        Assert.Equal("A title is required.", draft.Validate());
        draft.Title = "Projector shows no signal";
        Assert.Null(draft.Validate());
        draft.Requestor = Person("No Id", withUid: false);
        Assert.Equal("Pick a requestor.", draft.Validate());
        draft.Requestor = null;
        Assert.Equal("Pick a requestor.", draft.Validate());
    }

    [Fact]
    public void TheRequestCarriesTheChoicesAndAnHtmlDescription()
    {
        var me = Person("Avery Kim");
        var other = Person("Sam Patel");
        var draft = NewTicketDraft.For(me);
        draft.Title = "  Lab machines slow  ";
        draft.Description = "First line\r\n\nSecond <b>line</b>";
        draft.TypeId = 7;
        draft.StatusId = 2;
        draft.PriorityId = 3;
        draft.Responsible = other;

        var request = draft.ToRequest();

        Assert.Equal("Lab machines slow", request.Title);
        Assert.Equal("<p>First line</p><p>&nbsp;</p><p>Second &lt;b&gt;line&lt;/b&gt;</p>", request.Description);
        Assert.True(request.IsRichHtml);
        Assert.Equal(TdxClassification.ServiceRequest, request.Classification);
        Assert.Equal(7, request.TypeId);
        Assert.Equal(2, request.StatusId);
        Assert.Equal(3, request.PriorityId);
        Assert.Equal(me.Uid, request.RequestorUid);
        Assert.Equal(other.Uid, request.ResponsibleUid);
    }

    [Fact]
    public void ABlankDescriptionIsLeftOutAndAMissingTypeIsZero()
    {
        var draft = NewTicketDraft.For(Person("Avery Kim"));
        draft.Title = "Title";
        draft.Description = "  \n ";
        var request = draft.ToRequest();
        Assert.Null(request.Description);
        Assert.Null(request.IsRichHtml);
        Assert.Equal(0, request.TypeId);
    }

    [Fact]
    public void TheResponsibleIsToldOnlyWhenThereIsOne()
    {
        var draft = NewTicketDraft.For(Person("Avery Kim"));
        Assert.True(draft.ShouldNotifyResponsible);
        draft.Responsible = null;
        Assert.False(draft.ShouldNotifyResponsible);
        draft.Responsible = Person("Sam Patel");
        draft.NotifyResponsible = false;
        Assert.False(draft.ShouldNotifyResponsible);
    }

    [Fact]
    public void FilesAreAddedOnceEach()
    {
        var draft = new NewTicketDraft();
        Assert.Equal(2, draft.AddFiles(new[] { @"C:\a\one.png", @"C:\a\two.pdf", "", @"C:\a\one.png" }));
        Assert.Equal(0, draft.AddFiles(new[] { @"C:\a\two.pdf" }));
        Assert.Equal(2, draft.Files.Count);
    }

    [Theory]
    [InlineData("Avery Kim", "avery@example.edu", "Avery Kim · avery@example.edu")]
    [InlineData("Avery Kim", null, "Avery Kim")]
    [InlineData("Avery Kim", " ", "Avery Kim")]
    public void APickedPersonIsLabelledWithTheirEmail(string name, string? email, string expected) =>
        Assert.Equal(expected, NewTicketDraft.PersonLabel(Person(name, email)));

    [Fact]
    public void NobodyPickedIsSaid() => Assert.Equal("Nobody picked", NewTicketDraft.PersonLabel(null));

    [Fact]
    public void TheCreatedMessageNamesFilesThatDidNotAttach()
    {
        Assert.Equal("Created #12", NewTicketDraft.CreatedMessage(12, Array.Empty<string>()));
        Assert.Equal("Created #12, but these files did not attach: a.png, b.pdf",
            NewTicketDraft.CreatedMessage(12, new[] { "a.png", "b.pdf" }));
    }

    [Fact]
    public async Task CreatingStopsAtAnInvalidDraftWithoutCallingTeamDynamix()
    {
        var called = false;
        var result = await NewTicketCreator.CreateAsync(new NewTicketDraft(),
            (_, _, _) => { called = true; return Task.FromResult<TdxTicket?>(null); },
            (_, _, _) => Task.FromResult(true));
        Assert.False(result.Succeeded);
        Assert.Equal("A title is required.", result.Error);
        Assert.False(called);
    }

    [Fact]
    public async Task ARefusedTicketReportsAndAttachesNothing()
    {
        var draft = NewTicketDraft.For(Person("Avery Kim"));
        draft.Title = "Title";
        draft.Files.Add(@"C:\a\one.png");
        var uploads = 0;
        var result = await NewTicketCreator.CreateAsync(draft,
            (_, _, _) => Task.FromResult<TdxTicket?>(null),
            (_, _, _) => { uploads++; return Task.FromResult(true); });
        Assert.Equal(NewTicketCreator.NotCreated, result.Error);
        Assert.Equal(0, uploads);
    }

    [Fact]
    public async Task TheTicketExistsEvenWhenFilesFail()
    {
        var draft = NewTicketDraft.For(Person("Avery Kim"));
        draft.Title = "Title";
        draft.NotifyRequestor = false;
        draft.Files.AddRange(new[] { @"C:\a\ok.png", @"C:\a\unreadable.txt", @"C:\a\refused.pdf" });
        var progress = new List<string>();
        (bool Requestor, bool Responsible) notified = default;

        var result = await NewTicketCreator.CreateAsync(draft,
            (_, requestor, responsible) =>
            {
                notified = (requestor, responsible);
                return Task.FromResult<TdxTicket?>(new TdxTicket { Id = 55 });
            },
            (id, name, _) =>
            {
                Assert.Equal(55, id);
                return Task.FromResult(name != "refused.pdf");
            },
            progress.Add,
            path => path.EndsWith("unreadable.txt") ? throw new IOException("locked") : Task.FromResult(new byte[] { 1 }));

        Assert.True(result.Succeeded);
        Assert.Equal(55, result.Ticket!.Id);
        Assert.Equal(new[] { "unreadable.txt", "refused.pdf" }, result.FailedAttachments);
        Assert.Equal((false, true), notified);
        Assert.Equal("Creating…", progress[0]);
        Assert.Contains("Attaching ok.png…", progress);
    }

    // MARK: - People

    [Fact]
    public void OnlyPeopleWithAnIdCanBePicked()
    {
        var with = Person("A");
        var picked = TicketPeopleRules.Pickable(new[] { with, Person("B", withUid: false), new TdxPerson { Uid = Guid.Empty } });
        Assert.Same(with, Assert.Single(picked));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("a", false)]
    [InlineData(" a ", false)]
    [InlineData("ab", true)]
    public void ASearchNeedsTwoLetters(string? query, bool enough) => Assert.Equal(enough, TicketPeopleRules.IsLongEnough(query));

    [Fact]
    public void TheSearchBoxSaysWhatItNeeds()
    {
        Assert.Equal("Type at least 2 letters of a name or email.", TicketPeopleRules.Prompt());
        Assert.Equal("No matching people.", TicketPeopleRules.ResultStatus(0, "Pick one."));
        Assert.Equal("Pick one.", TicketPeopleRules.ResultStatus(3, "Pick one."));
    }

    private sealed class FakePeople : ITicketPeopleSource
    {
        public List<TdxPerson> Contacts { get; set; } = new();
        public List<TdxPerson> Members { get; set; } = new();
        public Dictionary<Guid, TdxPerson> People { get; } = new();
        public bool ContactsFail { get; set; }
        public bool MembersFail { get; set; }
        public bool WritesFail { get; set; }
        public bool ReadBackFails { get; set; }
        public int MemberReads { get; private set; }
        public List<Guid> Added { get; } = new();

        public Task<List<TdxPerson>> GetContactsAsync(int ticketId, CancellationToken ct = default)
        {
            if (ContactsFail || (ReadBackFails && Added.Count > 0)) throw new TdxRequestException("read contacts", "refused");
            return Task.FromResult(Contacts.ToList());
        }

        public Task AddContactAsync(int ticketId, Guid uid, CancellationToken ct = default)
        {
            if (WritesFail) throw new TdxRequestException("add contact", "refused");
            Added.Add(uid);
            Contacts.Add(People.GetValueOrDefault(uid) ?? new TdxPerson { Uid = uid, FullName = "Added" });
            return Task.CompletedTask;
        }

        public Task RemoveContactAsync(int ticketId, Guid uid, CancellationToken ct = default)
        {
            if (WritesFail) throw new TdxRequestException("remove contact", "refused");
            return Task.CompletedTask;
        }

        public Task<List<TdxPerson>> GetGroupMembersAsync(int groupId, CancellationToken ct = default)
        {
            MemberReads++;
            if (MembersFail) throw new TdxRequestException("read group", "refused");
            return Task.FromResult(Members.ToList());
        }

        public Task<TdxPerson> GetPersonAsync(Guid uid, CancellationToken ct = default) =>
            People.TryGetValue(uid, out var person) ? Task.FromResult(person) : throw new TdxRequestException("read person", "gone");

        public Task<List<TdxPerson>> SearchAsync(string text, int max, CancellationToken ct = default) =>
            Task.FromResult(new List<TdxPerson> { Person(text) });
    }

    [Fact]
    public async Task LoadingReadsContactsGroupMembersAndAttributePeople()
    {
        var source = new FakePeople { Contacts = { Person("Contact One") }, Members = { Person("Member One") } };
        var manager = Person("Manager");
        source.People[manager.Uid!.Value] = manager;
        var ticket = new TdxTicket
        {
            Id = 9,
            ResponsibleGroupId = 4,
            Attributes = new List<TdxAttribute>
            {
                new() { Name = "Line manager", Value = manager.Uid.ToString() },
                new() { Name = "Gone", Value = Guid.NewGuid().ToString() },
            },
        };

        var snapshot = await new TicketPeopleLoader(source).LoadAsync(ticket);

        Assert.Equal(9, snapshot.TicketId);
        Assert.Null(snapshot.Error);
        Assert.Equal("Contact One", Assert.Single(snapshot.Contacts!).DisplayName);
        Assert.Equal("Member One", Assert.Single(snapshot.GroupMembers).DisplayName);
        Assert.Equal("Line manager", Assert.Single(snapshot.AttributePeople).Label);
    }

    [Fact]
    public async Task AFailedContactReadIsReportedAndLeavesTheOtherSourcesUsable()
    {
        var source = new FakePeople { ContactsFail = true, Members = { Person("Member One") } };
        var snapshot = await new TicketPeopleLoader(source).LoadAsync(new TdxTicket { Id = 1, ResponsibleGroupId = 4 });
        Assert.Null(snapshot.Contacts);
        Assert.Contains("refused", snapshot.Error);
        Assert.Single(snapshot.GroupMembers);
    }

    [Fact]
    public async Task AGroupThatCannotBeReadLeavesTheContacts()
    {
        var source = new FakePeople { MembersFail = true, Contacts = { Person("Contact One") } };
        var snapshot = await new TicketPeopleLoader(source).LoadAsync(new TdxTicket { Id = 1, ResponsibleGroupId = 4 });
        Assert.Empty(snapshot.GroupMembers);
        Assert.Single(snapshot.Contacts!);
        Assert.Null(snapshot.Error);
    }

    [Fact]
    public async Task GroupMembersAreReadOncePerGroup()
    {
        var source = new FakePeople { Members = { Person("Member One") } };
        var loader = new TicketPeopleLoader(source);
        await loader.LoadAsync(new TdxTicket { Id = 1, ResponsibleGroupId = 4 });
        await loader.LoadAsync(new TdxTicket { Id = 2, ResponsibleGroupId = 4 });
        Assert.Equal(1, source.MemberReads);
    }

    [Fact]
    public async Task AddingAContactReadsTheListBack()
    {
        var source = new FakePeople();
        var added = Person("New Contact");
        source.People[added.Uid!.Value] = added;

        var change = await new TicketPeopleLoader(source).AddAsync(1, added, Array.Empty<TdxPerson>());

        Assert.True(change.Succeeded);
        Assert.Equal(added.Uid, Assert.Single(change.Contacts).Uid);
    }

    [Fact]
    public async Task AContactAlreadyOnTheTicketIsNotAddedAgain()
    {
        var source = new FakePeople();
        var existing = Person("Existing");
        var change = await new TicketPeopleLoader(source).AddAsync(1, existing, new[] { existing });
        Assert.Empty(source.Added);
        Assert.Single(change.Contacts);
    }

    [Fact]
    public async Task WhenTheReadBackFailsTheNewContactIsStillShown()
    {
        var source = new FakePeople { ReadBackFails = true };
        var added = Person("New Contact");
        var change = await new TicketPeopleLoader(source).AddAsync(1, added, Array.Empty<TdxPerson>());
        Assert.True(change.Succeeded);
        Assert.Same(added, Assert.Single(change.Contacts));
    }

    [Fact]
    public async Task ARefusedAddNamesThePersonAndKeepsTheList()
    {
        var existing = Person("Existing");
        var change = await new TicketPeopleLoader(new FakePeople { WritesFail = true })
            .AddAsync(1, Person("New Contact"), new[] { existing });
        Assert.False(change.Succeeded);
        Assert.StartsWith("Couldn't add New Contact.", change.Error);
        Assert.Single(change.Contacts);
    }

    [Fact]
    public async Task RemovingAContactDropsThemFromTheList()
    {
        var keep = Person("Keep");
        var drop = Person("Drop");
        var change = await new TicketPeopleLoader(new FakePeople()).RemoveAsync(1, drop, new[] { keep, drop });
        Assert.Equal(keep.Uid, Assert.Single(change.Contacts).Uid);
    }

    [Fact]
    public async Task ARefusedRemoveNamesThePersonAndKeepsTheList()
    {
        var drop = Person("Drop");
        var change = await new TicketPeopleLoader(new FakePeople { WritesFail = true }).RemoveAsync(1, drop, new[] { drop });
        Assert.StartsWith("Couldn't remove Drop.", change.Error);
        Assert.Single(change.Contacts);
    }

    [Fact]
    public void TheGroupRowListsItsMembers()
    {
        Assert.Equal("A, B", TicketPeopleLoader.GroupMembersLine(new[] { Person("A"), Person("B") }));
        Assert.Null(TicketPeopleLoader.GroupMembersLine(Array.Empty<TdxPerson>()));
    }

    [Fact]
    public void ContactsAndGroupMembersReachTheNotifyList()
    {
        var ticket = new TdxTicket
        {
            Id = 1, ResponsibleGroupId = 4, ResponsibleGroupName = "Endpoint Team",
            RequestorName = "Avery", RequestorEmail = "avery@example.edu",
        };
        var recipients = TicketNotifyRecipients.Build(ticket,
            new[] { Person("Member One", "member@example.edu") },
            new[] { Person("Contact One", "contact@example.edu"), Person("Avery", "avery@example.edu") },
            null);
        Assert.Equal(
            new[] { "Endpoint Team (Responsible Group)", "Avery (Requestor, Contact)", "Contact One (Contact)" },
            recipients.Select(r => r.Label));
    }

    // MARK: - Attachments

    [Fact]
    public void AttachmentRowsAreNewestFirstAndCarryTheirWords()
    {
        var older = new TdxAttachment { Id = Guid.NewGuid(), Name = "old.png", Size = 2048, CreatedDate = new DateTime(2026, 3, 1) };
        var newer = new TdxAttachment
        {
            Id = Guid.NewGuid(), Name = "setup.exe", Size = 10, CreatedDate = new DateTime(2026, 3, 4), CreatedFullName = "Avery Kim",
        };
        var rows = TicketAttachmentList.Rows(new TdxTicket { Attachments = new List<TdxAttachment> { older, newer } });

        Assert.Equal(new[] { "setup.exe", "old.png" }, rows.Select(r => r.Name));
        Assert.False(rows[0].CanOpen);
        Assert.True(rows[1].CanOpen);
        Assert.Equal("Open old.png", rows[1].OpenTooltip);
        Assert.Equal("Save setup.exe", rows[0].SaveTooltip);
        Assert.Equal("setup.exe, 10 B · Avery Kim · Mar 4, 2026", rows[0].SpokenName);
    }

    [Fact]
    public void ATicketWithNoAttachmentsHasNoRows() => Assert.Empty(TicketAttachmentList.Rows(new TdxTicket()));

    [Fact]
    public void TheHeadingCountsTheFiles()
    {
        Assert.Equal("Attachments · 3", TicketAttachmentList.Header(3));
        Assert.Equal("Attachments, 3", TicketAttachmentList.SpokenHeader(3));
    }

    [Theory]
    [InlineData("report.pdf", ".pdf")]
    [InlineData("..\\..\\evil.png", ".png")]
    [InlineData("noextension", ".")]
    [InlineData("trailing.", ".")]
    public void TheSaveDialogOffersTheWrittenExtension(string name, string expected) =>
        Assert.Equal(expected, TicketAttachmentFiles.SaveExtension(new TdxAttachment { Name = name }));

    [Fact]
    public void SavingCopiesTheStagedFile()
    {
        var folder = Path.Combine(Path.GetTempPath(), "FleetMateTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var staged = Path.Combine(folder, "staged.txt");
            var target = Path.Combine(folder, "saved.txt");
            File.WriteAllText(staged, "new");
            File.WriteAllText(target, "old");
            TicketAttachmentFiles.SaveCopy(staged, target, "https://tickets.example.edu/");
            Assert.Equal("new", File.ReadAllText(target));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AFileWithoutTheDownloadedMarkIsNotOpened()
    {
        var path = Path.Combine(Path.GetTempPath(), "FleetMateTests-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, "x");
        try
        {
            Assert.Equal("a.txt could not be marked as downloaded, so it was not opened. Save it instead.",
                TicketAttachmentFiles.OpenRefusal(path, "a.txt"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // MARK: - Comment files

    private static PendingCommentAttachment File1(string name) => new($@"C:\a\{name}", name, 100);

    [Fact]
    public async Task ACommentWithNothingToSendDoesNothing()
    {
        var outcome = await CommentPostFlow.RunAsync(
            Array.Empty<PendingCommentAttachment>(), false, _ => Task.CompletedTask, _ => Task.FromResult("posted"));
        Assert.False(outcome.Attempted);
    }

    [Fact]
    public async Task FilesGoUpBeforeTheTextAndTheCountIsInTheMessage()
    {
        var order = new List<string>();
        var progress = new List<string>();
        var outcome = await CommentPostFlow.RunAsync(new[] { File1("a.png"), File1("b.pdf") }, true,
            f => { order.Add("upload " + f.Name); return Task.CompletedTask; },
            count => { order.Add("post"); return Task.FromResult($"Comment added with {count} files"); },
            progress.Add);

        Assert.Equal(new[] { "upload a.png", "upload b.pdf", "post" }, order);
        Assert.True(outcome.CommentPosted);
        Assert.False(outcome.IsError);
        Assert.Equal("Comment added with 2 files", outcome.Message);
        Assert.Equal(new[] { "Uploading 2 files…", "Adding comment…" }, progress);
    }

    [Fact]
    public async Task AFailedFileKeepsTheTextBackAndLeavesOnlyThatFileOnTheDraft()
    {
        var posted = false;
        var landed = new List<string>();
        var outcome = await CommentPostFlow.RunAsync(new[] { File1("ok.png"), File1("bad.pdf") }, true,
            f => f.Name == "bad.pdf" ? throw new InvalidOperationException("TeamDynamix refused it") : Task.CompletedTask,
            _ => { posted = true; return Task.FromResult("posted"); },
            landed: files => landed.AddRange(files.Select(f => f.Name)));

        Assert.False(posted);
        Assert.False(outcome.CommentPosted);
        Assert.True(outcome.IsError);
        Assert.Equal(new[] { "ok.png" }, landed);
        Assert.Equal(new[] { "ok.png" }, outcome.Landed.Select(f => f.Name));
        Assert.Equal("A file was not attached, so the comment was not posted. Post again to retry. TeamDynamix refused it.", outcome.Message);
    }

    [Fact]
    public async Task FilesWithNoTextJustAttach()
    {
        var posted = false;
        var one = await CommentPostFlow.RunAsync(new[] { File1("a.png") }, false, _ => Task.CompletedTask,
            _ => { posted = true; return Task.FromResult(""); });
        var two = await CommentPostFlow.RunAsync(new[] { File1("a.png"), File1("b.png") }, false, _ => Task.CompletedTask,
            _ => Task.FromResult(""));
        Assert.False(posted);
        Assert.Equal("Attached 1 file to the ticket", one.Message);
        Assert.Equal("Attached 2 files to the ticket", two.Message);
        Assert.False(one.CommentPosted);
    }

    [Fact]
    public async Task TheFilesAreOffTheDraftBeforeTheCommentIsPosted()
    {
        var landed = false;
        var landedBeforePost = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => CommentPostFlow.RunAsync(new[] { File1("a.png") }, true,
            _ => Task.CompletedTask,
            _ => { landedBeforePost = landed; throw new InvalidOperationException("refused"); },
            landed: _ => landed = true));
        Assert.True(landedBeforePost);
    }

    [Fact]
    public void TheCommentButtonCountsFilesAsADraft()
    {
        Assert.Equal("Add Comment (Draft)", TicketsPageSync.AddCommentLabel(false, "", hasFiles: true));
        Assert.Equal("Add Comment", TicketsPageSync.AddCommentLabel(true, "", hasFiles: true));
    }
}
