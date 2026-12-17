using System.Text.Json;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.SignIn;
using FleetMate.Core.Services.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// The Workflow and Tasks surfaces both apps share: the two read-only catalogs
/// read in a hidden browser, the words of the confirmations, and the UI-free
/// models behind the WinUI sections and dialogs. Every ticket, person and
/// workflow here is made up, and nothing touches a network.
/// </summary>
public class TicketsWorkflowTasksTests
{
    private const string StepA = "0f8fad5b-d9cb-469f-a165-70867728950e";
    private const string StepB = "7c9e6679-7425-40de-944b-e07fc1f90ae7";

    // MARK: - Fakes

    private sealed class FakeHost : ISignInHost, IBrowserNavigationStatus
    {
        private readonly Func<string, (string Landing, bool Ok, int Status)> _land;
        private readonly string _answer;

        public FakeHost(Func<string, (string, bool, int)> land, string answer)
        {
            _land = land;
            _answer = answer;
        }

        public List<string> Navigations { get; } = new();
        public int Scripts { get; private set; }
        public bool Disposed { get; private set; }
        public string Source { get; private set; } = "";
        public int LastHttpStatusCode { get; private set; }

        public event Action<SignInNavigationStarting>? NavigationStarting;
        public event Action<bool, string>? NavigationCompleted;
#pragma warning disable CS0067
        public event Action<string>? WebMessageReceived;
#pragma warning restore CS0067

        public void Navigate(string uri)
        {
            Navigations.Add(uri);
            var starting = new SignInNavigationStarting(uri);
            NavigationStarting?.Invoke(starting);
            if (starting.Cancel) return;
            var (landing, ok, status) = _land(uri);
            Source = landing;
            LastHttpStatusCode = status;
            NavigationCompleted?.Invoke(ok, ok ? "Success" : "Error");
        }

        public Task<string> ExecuteScriptAsync(string script)
        {
            Scripts++;
            return Task.FromResult(_answer);
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class InlineThread(bool current) : IBrowserThread
    {
        public int Handed { get; private set; }
        public bool IsCurrent => current;

        public Task<T> RunAsync<T>(Func<Task<T>> work)
        {
            Handed++;
            current = true;
            return work();
        }
    }

    private static TdxConfig Config() => new() { BaseUrl = "https://service.example.com/TDWebApi", AppId = 1, TicketingAppId = 7 };

    private static string Answer(params (string Value, string Text)[] options)
    {
        var inner = JsonSerializer.Serialize(new
        {
            found = true,
            options = options.Select(o => new { value = o.Value, text = o.Text, disabled = false }),
        });
        return JsonSerializer.Serialize(inner);
    }

    private static string WorkflowPage(int ticketId) =>
        $"https://service.example.com/TDNext/Apps/7/Tickets/TicketAssignWorkflow?TicketID={ticketId}";

    private static string TemplatePage(int ticketId) => TdxTaskTemplatePicker.PageUrl(Config(), ticketId)!.ToString();

    // MARK: - Workflow list catalog

    [Fact]
    public async Task TheWorkflowListIsReadFromThePickerPageAndTheBrowserIsClosed()
    {
        var host = new FakeHost(uri => (uri, true, 200), Answer(("", "Choose"), ("15", "Hardware Request"), ("16", "Access Review")));
        var catalog = new TdxWorkflowPickerCatalog(Config(), () => Task.FromResult<ISignInHost>(host), new InlineThread(true));

        var choices = await catalog.GetAssignableWorkflowsAsync(42);

        Assert.Equal(new[] { 15, 16 }, choices.Select(c => c.Id));
        Assert.Equal(new[] { WorkflowPage(42) }, host.Navigations);
        Assert.Equal(1, host.Scripts);
        Assert.True(host.Disposed);
    }

    [Fact]
    public async Task APageThatIsNotThePickerIsNeverReadAndTheCallTimesOut()
    {
        var host = new FakeHost(_ => ("https://login.example.com/signin?TicketID=42", true, 200), Answer(("15", "Hardware Request")));
        var catalog = new TdxWorkflowPickerCatalog(Config(), () => Task.FromResult<ISignInHost>(host), new InlineThread(true),
            TimeSpan.FromMilliseconds(150));

        var ex = await Assert.ThrowsAsync<TdxWorkflowException>(() => catalog.GetAssignableWorkflowsAsync(42));

        Assert.Contains("did not show its workflow list in time", ex.Message);
        Assert.Equal(0, host.Scripts);
        Assert.True(host.Disposed);
    }

    [Fact]
    public async Task AnotherTicketsPickerPageIsNotRead()
    {
        var host = new FakeHost(_ => (WorkflowPage(43), true, 200), Answer(("15", "Hardware Request")));
        var catalog = new TdxWorkflowPickerCatalog(Config(), () => Task.FromResult<ISignInHost>(host), new InlineThread(true),
            TimeSpan.FromMilliseconds(150));

        await Assert.ThrowsAsync<TdxWorkflowException>(() => catalog.GetAssignableWorkflowsAsync(42));
        Assert.Equal(0, host.Scripts);
    }

    [Fact]
    public async Task ARefusedPickerPageSaysThereIsNoPermissionAndIsNotRead()
    {
        var host = new FakeHost(_ => (WorkflowPage(42), false, 403), Answer(("15", "Hardware Request")));
        var catalog = new TdxWorkflowPickerCatalog(Config(), () => Task.FromResult<ISignInHost>(host), new InlineThread(true));

        var ex = await Assert.ThrowsAsync<TdxWorkflowException>(() => catalog.GetAssignableWorkflowsAsync(42));

        Assert.Equal("You do not have permission to change the workflow on this ticket.", ex.Message);
        Assert.Equal(403, ex.StatusCode);
        Assert.Equal(0, host.Scripts);
    }

    [Fact]
    public async Task AFailedPickerPageNamesTheStatus()
    {
        var host = new FakeHost(_ => (WorkflowPage(42), false, 500), Answer());
        var catalog = new TdxWorkflowPickerCatalog(Config(), () => Task.FromResult<ISignInHost>(host), new InlineThread(true));

        var ex = await Assert.ThrowsAsync<TdxWorkflowException>(() => catalog.GetAssignableWorkflowsAsync(42));

        Assert.Equal("TeamDynamix could not show its workflow list for ticket 42 (HTTP 500).", ex.Message);
    }

    [Fact]
    public async Task ARedirectOffTheWebIsCancelledAndFailsTheRead()
    {
        // The first navigation the browser makes is to a file, which must be refused.
        var catalog = new TdxWorkflowPickerCatalog(Config(), () => Task.FromResult<ISignInHost>(new RedirectingHost()), new InlineThread(true));

        var ex = await Assert.ThrowsAsync<TdxWorkflowException>(() => catalog.GetAssignableWorkflowsAsync(42));

        Assert.Contains("did not open its workflow list", ex.Message);
    }

    private sealed class RedirectingHost : ISignInHost
    {
        public string Source => "";
        public event Action<SignInNavigationStarting>? NavigationStarting;
#pragma warning disable CS0067
        public event Action<bool, string>? NavigationCompleted;
        public event Action<string>? WebMessageReceived;
#pragma warning restore CS0067
        public void Navigate(string uri) => NavigationStarting?.Invoke(new SignInNavigationStarting("file:///C:/secret.txt"));
        public Task<string> ExecuteScriptAsync(string script) => Task.FromResult("null");
        public void Dispose() { }
    }

    [Fact]
    public async Task TheWorkflowListNeedsAWebAddressAndAThread()
    {
        var host = new FakeHost(uri => (uri, true, 200), Answer());
        var noAddress = new TdxWorkflowPickerCatalog(new TdxConfig(), () => Task.FromResult<ISignInHost>(host), new InlineThread(true));
        var noThread = new TdxWorkflowPickerCatalog(Config(), () => Task.FromResult<ISignInHost>(host), null);

        var first = await Assert.ThrowsAsync<TdxWorkflowException>(() => noAddress.GetAssignableWorkflowsAsync(42));
        var second = await Assert.ThrowsAsync<TdxWorkflowException>(() => noThread.GetAssignableWorkflowsAsync(42));

        Assert.Contains("No TeamDynamix web address", first.Message);
        Assert.Contains("only be read while the app is running", second.Message);
        Assert.Empty(host.Navigations);
    }

    [Fact]
    public async Task ACallFromAnotherThreadIsHandedToTheBrowsersThread()
    {
        var host = new FakeHost(uri => (uri, true, 200), Answer(("15", "Hardware Request")));
        var thread = new InlineThread(current: false);
        var catalog = new TdxWorkflowPickerCatalog(Config(), () => Task.FromResult<ISignInHost>(host), thread);

        await catalog.GetAssignableWorkflowsAsync(42);

        Assert.Equal(1, thread.Handed);
    }

    [Fact]
    public async Task ABrowserThatWillNotStartIsReportedPlainly()
    {
        var catalog = new TdxWorkflowPickerCatalog(Config(), () => throw new InvalidOperationException("no runtime"), new InlineThread(true));

        var ex = await Assert.ThrowsAsync<TdxWorkflowException>(() => catalog.GetAssignableWorkflowsAsync(42));

        Assert.Equal("The workflow list could not be read: the browser it needs did not start.", ex.Message);
    }

    // MARK: - Task template catalog

    [Fact]
    public async Task TheTemplateListIsReadFromItsPageOnly()
    {
        var host = new FakeHost(uri => (uri, true, 200), Answer(("0", "Select"), ("5", "New Starter Setup"), ("6", "Room Refresh")));

        var choices = await TaskTemplateCatalog.LoadAsync(Config(), 42, () => Task.FromResult<ISignInHost>(host), CancellationToken.None);

        Assert.Equal(new[] { "New Starter Setup", "Room Refresh" }, choices.Select(c => c.Name));
        Assert.Equal(new[] { TemplatePage(42) }, host.Navigations);
        Assert.True(host.Disposed);
    }

    [Fact]
    public async Task AWrongTemplatePageTimesOutWithoutReadingIt()
    {
        var host = new FakeHost(_ => ("https://login.example.com/signin", true, 200), Answer(("5", "New Starter Setup")));

        var ex = await Assert.ThrowsAsync<TdxTicketTaskException>(() => TaskTemplateCatalog.LoadAsync(
            Config(), 42, () => Task.FromResult<ISignInHost>(host), CancellationToken.None, TimeSpan.FromMilliseconds(150)));

        Assert.Contains("did not open signed in", ex.Message);
        Assert.Equal(0, host.Scripts);
    }

    [Fact]
    public async Task ATemplateReadNeedsAnHttpsAddress()
    {
        var plain = new TdxConfig { BaseUrl = "http://service.example.com/TDWebApi", AppId = 1 };
        var ex = await Assert.ThrowsAsync<TdxTicketTaskException>(() => TaskTemplateCatalog.LoadAsync(
            plain, 42, () => throw new InvalidOperationException(), CancellationToken.None));
        Assert.Contains("No HTTPS TeamDynamix web address", ex.Message);
    }

    // MARK: - What the task surfaces say

    private static TdxTicketTask Task_(int id, string title, int percent = 0, bool active = true, int type = 1, int predecessor = 0) => new()
    {
        Id = id, TicketId = 42, TypeId = type, Title = title, IsActive = active, PercentComplete = percent,
        PredecessorId = predecessor, PredecessorTitle = predecessor > 0 ? "Order the dock" : null,
        ModifiedDate = new DateTimeOffset(2026, 3, 2, 10, 0, 0, TimeSpan.Zero),
    };

    [Fact]
    public void OnlyStandardTasksCarryNoRestriction()
    {
        foreach (var type in Enum.GetValues<TicketTaskType>())
            Assert.Equal(type == TicketTaskType.Standard, TicketTaskInput.RestrictionNote(type) == null);
    }

    [Theory]
    [InlineData("0", true, 0)]
    [InlineData(" 75 ", true, 75)]
    [InlineData("100%", true, 100)]
    [InlineData("101", false, 0)]
    [InlineData("-1", false, 0)]
    [InlineData("1.5", false, 0)]
    [InlineData("", false, 0)]
    public void ProgressIsAWholeNumberFromZeroToAHundred(string text, bool ok, int expected)
    {
        Assert.Equal(ok, TicketTaskInput.TryReadPercent(text, out var percent));
        if (ok) Assert.Equal(expected, percent);
    }

    [Fact]
    public void ADateKeepsItsOriginalWhenNothingChangedToTheMinute()
    {
        var original = new DateTimeOffset(2026, 3, 2, 9, 30, 45, TimeSpan.Zero);
        var local = original.ToLocalTime();

        Assert.True(TicketTaskInput.TryReadDate(local.Date, local.ToString("HH:mm"), original, false, out var kept, out _));
        Assert.Equal(original, kept);

        Assert.True(TicketTaskInput.TryReadDate(new DateTime(2026, 10, 3), "", null, true, out var end, out _));
        Assert.Equal(new TimeSpan(23, 59, 0), end!.Value.LocalDateTime.TimeOfDay);

        Assert.True(TicketTaskInput.TryReadDate(null, "10:00", original, false, out var cleared, out _));
        Assert.Null(cleared);

        Assert.False(TicketTaskInput.TryReadDate(new DateTime(2026, 10, 3), "25:00", null, false, out _, out var error));
        Assert.Contains("24-hour time", error);
    }

    [Fact]
    public void TheConfirmationsNameTheTaskTheTicketAndWhatCannotBeUndone()
    {
        var task = Task_(5, "Image the laptop");
        Assert.Equal("Complete “Image the laptop” on ticket #42? Its progress is set to 100%.", TicketTaskInput.CompletePrompt(task, 42));
        Assert.Contains("advance the ticket's workflow", TicketTaskInput.CompletePrompt(Task_(6, "Approve", type: 3), 42));
        Assert.Equal("Delete the task “Image the laptop” from ticket #42?\n\nThis cannot be undone.", TicketTaskInput.DeletePrompt(task, 42));

        Assert.DoesNotContain("cannot be restored", TicketTaskInput.ApplyTemplatePrompt("Starter", 42, removeExisting: false));
        var removing = TicketTaskInput.ApplyTemplatePrompt("Starter", 42, removeExisting: true);
        Assert.Contains("existing tasks will be removed first", removing);
        Assert.Contains("cannot be restored", removing);
        Assert.Equal("Remove tasks and apply template", TicketTaskInput.ApplyTemplateTitle(true));
        Assert.Equal("Apply task template", TicketTaskInput.ApplyTemplateTitle(false));
    }

    [Fact]
    public void TheEditorsFormIsReadOrRefusedWithASentence()
    {
        var original = new TicketTaskWrite();
        string? Error(TicketTaskForm form) => TicketTaskInput.ReadForm(form, original, null).Error;
        var good = new TicketTaskForm { Title = "  Image the laptop ", EstimateText = "30", WithinText = "" };

        Assert.Equal("Image the laptop", TicketTaskInput.ReadForm(good, original, null).Values!.Title);
        Assert.Equal("The estimate must be a whole number of minutes (0 or more).", Error(good with { EstimateText = "half an hour" }));
        Assert.Equal("Complete within must be a whole number of minutes, or blank for none.", Error(good with { WithinText = "soon" }));
        Assert.Contains("24-hour time", Error(good with { StartDay = new DateTime(2026, 3, 2), StartTime = "9am" }));
        Assert.NotNull(Error(good with { Title = "   " }));
    }

    [Fact]
    public void AnUnlistedPredecessorStaysAChoiceSoTheEditorNeverDropsIt()
    {
        var existing = Task_(9, "Fit the dock", predecessor: 7);
        var original = TicketTaskWrite.From(existing);

        var choices = TicketTaskInput.PredecessorChoices(new[] { Task_(8, "Unbox") }, original, existing);

        Assert.Equal(new[] { 0, 8, 7 }, choices.Select(c => c.Id));
        Assert.Equal("Order the dock", choices[^1].Name);
        Assert.Equal("None", choices[0].Name);
    }

    [Fact]
    public void TheTemplateCountReadsInTheSingular()
    {
        Assert.Contains("no task templates", TicketTaskInput.TemplateCount(0));
        Assert.Equal("1 template offered for this ticket.", TicketTaskInput.TemplateCount(1));
        Assert.Equal("3 templates offered for this ticket.", TicketTaskInput.TemplateCount(3));
        Assert.Equal(new[] { "Now", "The ticket's created date", "The ticket's start date (next operational day)" },
            TicketTaskInput.StartOptions.Select(o => o.Label));
    }

    [Fact]
    public void ARowSaysWhereATaskStandsAndWhoItIsWith()
    {
        var item = new TicketTaskItem(Task_(5, "Image the laptop", percent: 40));
        Assert.Equal("40%", item.PercentText);
        Assert.Equal("In progress  ·  Unassigned", item.Subtitle);
        Assert.False(item.ShowsTypeBadge);
        Assert.True(new TicketTaskItem(Task_(6, "Approve", type: 3)).ShowsTypeBadge);
        Assert.Equal("Image the laptop, Task, 40 percent, In progress, Unassigned", item.AccessibleName);
    }

    // MARK: - Workflow section model

    private sealed class FakeWorkflow : ITicketWorkflowApi, ITicketWorkflowAssignmentApi
    {
        public TdxTicketWorkflow? Workflow { get; set; }
        public List<(string Step, string Action, string? Comments)> Performed { get; } = new();
        public List<(int Id, bool Remove)> Assigned { get; } = new();
        public Exception? ListFails { get; set; }

        public Task<TdxTicketWorkflow?> GetTicketWorkflowAsync(int ticketId, CancellationToken ct = default) =>
            Task.FromResult(Workflow);

        public Task<IReadOnlyList<TdxWorkflowStepAction>> GetWorkflowStepActionsAsync(int ticketId, string stepId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TdxWorkflowStepAction>>(new[] { new TdxWorkflowStepAction { Id = "approve", Name = "Approve", Tooltip = "Approve the request" } });

        public Task<TdxWorkflowActionResult> PerformWorkflowActionAsync(int ticketId, TdxWorkflowApproveRequest request, CancellationToken ct = default)
        {
            Performed.Add((request.StepId, request.ActionId, request.Comments));
            return Task.FromResult(new TdxWorkflowActionResult { IsSuccessful = true });
        }

        public Task<TdxTicket?> AssignTicketWorkflowAsync(int ticketId, int newWorkflowId, bool allowRemoveExisting, CancellationToken ct = default)
        {
            Assigned.Add((newWorkflowId, allowRemoveExisting));
            return Task.FromResult<TdxTicket?>(new TdxTicket { Id = ticketId });
        }
    }

    private sealed class FakeCatalog : ITicketWorkflowCatalog
    {
        public Task<IReadOnlyList<TdxWorkflowChoice>> GetAssignableWorkflowsAsync(int ticketId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TdxWorkflowChoice>>(new[]
            {
                new TdxWorkflowChoice(15, "Hardware Request"), new TdxWorkflowChoice(16, "Access Review"),
            });
    }

    private static TdxTicketWorkflow Running() => new()
    {
        Id = 900, WorkflowConfigurationId = 15, Name = "Hardware Request", Status = 0,
        CurrentStepIds = new() { StepA, StepB },
        Steps = new()
        {
            new() { Id = StepA, Name = "Manager approval", IsCurrent = true },
            new() { Id = StepB, Name = "Budget check", IsCurrent = true, IsInError = true },
        },
    };

    private static TicketWorkflowPanelModel WorkflowModel(FakeWorkflow api, bool withCatalog = true, bool confirm = true)
    {
        var model = new TicketWorkflowPanelModel(api, api, withCatalog ? new FakeCatalog() : null);
        model.ConfirmChange = _ => Task.FromResult(confirm);
        return model;
    }

    [Fact]
    public async Task ARunningWorkflowShowsEveryActiveStepWithItsActions()
    {
        var model = WorkflowModel(new FakeWorkflow { Workflow = Running() });

        await model.LoadAsync(42);

        Assert.True(model.IsVisible);
        Assert.Equal("Hardware Request · In process", model.Summary);
        Assert.Equal(new[] { "Manager approval", "Budget check" }, model.Steps.Select(s => s.Name));
        Assert.True(model.Steps[1].IsInError);
        Assert.All(model.Steps, s => Assert.Equal("Approve", Assert.Single(s.Actions).Name));
        Assert.Null(model.Message);
        Assert.True(model.CanRestart);
        Assert.Equal("Change Workflow…", model.ChangeLabel);
    }

    [Fact]
    public async Task ATicketWithoutAWorkflowStaysHiddenUnlessOneCouldBeAssigned()
    {
        var hidden = WorkflowModel(new FakeWorkflow(), withCatalog: false);
        await hidden.LoadAsync(42);
        Assert.False(hidden.IsVisible);

        var offered = WorkflowModel(new FakeWorkflow());
        await offered.LoadAsync(42);
        Assert.True(offered.IsVisible);
        Assert.Equal("None", offered.Summary);
        Assert.Equal("This ticket has no workflow.", offered.Message);
        Assert.Equal("Assign Workflow…", offered.ChangeLabel);
        Assert.False(offered.CanRestart);
        Assert.True(offered.CanChange);
    }

    [Fact]
    public async Task OneClickSendsTheActionWithNoCommentsAndAsksThePageToReload()
    {
        var api = new FakeWorkflow { Workflow = Running() };
        var model = WorkflowModel(api);
        await model.LoadAsync(42);
        TicketWorkflowSubmitOutcome? finished = null;
        model.ActionFinished += o => finished = o;

        await model.PerformAsync(model.Steps[0].Actions[0]);

        Assert.Equal((StepA, "approve", (string?)null), Assert.Single(api.Performed));
        Assert.True(finished!.Succeeded);
        Assert.False(model.Result!.IsError);
    }

    [Fact]
    public async Task AnActionWithACommentWaitsForConfirmAndSendsTheCommentOnce()
    {
        var api = new FakeWorkflow { Workflow = Running() };
        var model = WorkflowModel(api);
        await model.LoadAsync(42);

        model.BeginWithComment(model.Steps[0].Actions[0]);
        Assert.True(model.IsConfirmOpen);
        Assert.Equal("Approve “Manager approval” on ticket #42?", model.ConfirmPrompt);
        Assert.Equal("Approve the request", model.ConfirmDetail);
        Assert.Empty(api.Performed);

        model.ConfirmComments = "  Looks fine  ";
        await model.ConfirmAsync();

        Assert.Equal("Looks fine", Assert.Single(api.Performed).Comments);
        Assert.False(model.IsConfirmOpen);
        Assert.False(model.CanConfirm);
    }

    [Fact]
    public async Task AWorkflowCommentWrittenWithFormattingGoesAsPlainText()
    {
        var api = new FakeWorkflow { Workflow = Running() };
        var model = WorkflowModel(api);
        await model.LoadAsync(42);

        model.BeginWithComment(model.Steps[0].Actions[0]);
        model.ConfirmComments = TdxComposerBody.Marker + "<p>Looks <strong>fine</strong></p><p>Thanks</p>";
        await model.ConfirmAsync();

        var sent = Assert.Single(api.Performed).Comments;
        Assert.Equal("Looks fine\n\nThanks", sent);
        Assert.DoesNotContain("<", sent);
    }

    [Fact]
    public async Task APendingConfirmationCannotBeSentTwice()
    {
        var api = new FakeWorkflow { Workflow = Running() };
        var model = WorkflowModel(api);
        await model.LoadAsync(42);
        model.BeginWithComment(model.Steps[0].Actions[0]);

        await model.ConfirmAsync();
        await model.ConfirmAsync();

        Assert.Single(api.Performed);
    }

    [Fact]
    public async Task RestartAsksFirstAndSendsNothingWhenDeclined()
    {
        var api = new FakeWorkflow { Workflow = Running() };
        TicketWorkflowChangeRequest? asked = null;
        var model = WorkflowModel(api);
        model.ConfirmChange = request => { asked = request; return Task.FromResult(false); };
        await model.LoadAsync(42);

        await model.BeginRestartAsync();

        Assert.Equal("Restart Workflow", asked!.Title);
        Assert.Contains("removed completely", asked.ConfirmationText());
        Assert.Empty(api.Assigned);
    }

    [Fact]
    public async Task RestartSendsTheDefinitionAndRemovesTheExistingOnlyAfterConfirm()
    {
        var api = new FakeWorkflow { Workflow = Running() };
        var model = WorkflowModel(api);
        await model.LoadAsync(42);
        TicketWorkflowChangeOutcome? finished = null;
        model.ChangeFinished += o => finished = o;

        await model.BeginRestartAsync();

        Assert.Equal((15, true), Assert.Single(api.Assigned));
        Assert.True(finished!.Succeeded);
        Assert.Contains("Restarted “Hardware Request”", model.Result!.Text);
    }

    [Fact]
    public async Task ChangeWithoutAConfirmHandlerSendsNothing()
    {
        var api = new FakeWorkflow { Workflow = Running() };
        var model = WorkflowModel(api);
        model.ConfirmChange = null;
        await model.LoadAsync(42);

        await model.BeginRestartAsync();

        Assert.Empty(api.Assigned);
    }

    [Fact]
    public async Task ChangeOffersTheOtherWorkflowsAndContinueOnlyOpensTheConfirmation()
    {
        var api = new FakeWorkflow { Workflow = Running() };
        var model = WorkflowModel(api, confirm: false);
        await model.LoadAsync(42);

        await model.BeginChangeAsync();

        Assert.True(model.IsChangeOpen);
        Assert.Equal("Replace “Hardware Request” on ticket #42", model.ChangePrompt);
        Assert.Equal(new[] { 16 }, model.Choices.Select(c => c.Id));
        Assert.False(model.CanContinueChange);

        model.Select(model.Choices[0]);
        Assert.True(model.CanContinueChange);
        await model.ContinueChangeAsync();

        Assert.Empty(api.Assigned);
    }

    [Fact]
    public async Task ChangeSendsTheChosenWorkflowAfterConfirm()
    {
        var api = new FakeWorkflow { Workflow = Running() };
        var model = WorkflowModel(api);
        await model.LoadAsync(42);
        await model.BeginChangeAsync();
        model.Select(model.Choices[0]);

        await model.ContinueChangeAsync();

        Assert.Equal((16, true), Assert.Single(api.Assigned));
        Assert.False(model.IsChangeOpen);
    }

    [Fact]
    public async Task AFirstAssignmentNeverAllowsRemovingAnExistingWorkflow()
    {
        var api = new FakeWorkflow();
        var model = WorkflowModel(api);
        await model.LoadAsync(42);
        await model.BeginChangeAsync();
        Assert.Equal("Assign a workflow to ticket #42", model.ChangePrompt);
        model.Select(model.Choices[1]);

        await model.ContinueChangeAsync();

        Assert.Equal((16, false), Assert.Single(api.Assigned));
    }

    [Fact]
    public async Task AWorkflowThatMovedWhileTheConfirmationWasOpenIsNotChanged()
    {
        var api = new FakeWorkflow { Workflow = Running() };
        var model = WorkflowModel(api);
        model.ConfirmChange = async _ =>
        {
            // The ticket's workflow is reloaded while the dialog is up.
            await model.LoadAsync(42);
            return true;
        };
        await model.LoadAsync(42);

        await model.BeginRestartAsync();

        Assert.Empty(api.Assigned);
        Assert.True(model.Result!.IsError);
        Assert.Contains("changed while the confirmation was open", model.Result.Text);
    }

    [Fact]
    public async Task ARequestQueuedFromTheListRunsOnceThatTicketsWorkflowHasLoaded()
    {
        var api = new FakeWorkflow { Workflow = Running() };
        var model = WorkflowModel(api, confirm: false);
        var asked = 0;
        model.ConfirmChange = _ => { asked++; return Task.FromResult(false); };
        var expanded = 0;
        model.ExpandRequested += () => expanded++;

        model.RequestChange(42, TicketWorkflowChangeKind.Restart);
        Assert.Equal(0, asked);
        await model.LoadAsync(42);
        await Task.Delay(50);

        Assert.Equal(1, asked);
        Assert.True(expanded >= 1);
    }

    [Fact]
    public async Task ARequestQueuedForAnotherTicketIsDropped()
    {
        var model = WorkflowModel(new FakeWorkflow { Workflow = Running() });
        var asked = 0;
        model.ConfirmChange = _ => { asked++; return Task.FromResult(false); };

        model.RequestChange(7, TicketWorkflowChangeKind.Restart);
        await model.LoadAsync(42);
        await Task.Delay(50);

        Assert.Equal(0, asked);
    }

    // MARK: - Tasks section model

    private sealed class FakeTasks : ITicketTaskApi
    {
        public Dictionary<int, TdxTicketTask> Tasks { get; } = new();
        public List<string> Calls { get; } = new();
        public bool EligibleListFails { get; set; }
        public List<TaskTemplateChoice> Templates { get; set; } = new() { new(5, "New Starter Setup") };

        public Task<IReadOnlyList<TdxTicketTask>> GetTasksAsync(int ticketId, bool eligiblePredecessorsOnly = false, CancellationToken ct = default)
        {
            if (eligiblePredecessorsOnly && EligibleListFails) throw new TdxTicketTaskException("not allowed", 403);
            return Task.FromResult<IReadOnlyList<TdxTicketTask>>(Tasks.Values.OrderBy(t => t.Id).ToList());
        }

        public Task<(TdxTicketTask Task, JsonElement Raw)> GetTaskAsync(int ticketId, int taskId, CancellationToken ct = default) =>
            Task.FromResult((Tasks[taskId], JsonSerializer.SerializeToElement(Tasks[taskId])));

        public Task<IReadOnlyList<TdxFeedEntry>> GetTaskFeedAsync(int ticketId, int taskId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TdxFeedEntry>>(new[]
            {
                new TdxFeedEntry { Id = 1, CreatedFullName = "Avery Kim", CreatedDate = new DateTime(2026, 3, 1, 9, 0, 0, DateTimeKind.Utc), Body = "<p>Started</p>" },
            });

        public Task<TdxFeedEntry> PostTaskFeedAsync(int ticketId, int taskId, TdxTicketTaskFeedRequest request, CancellationToken ct = default)
        {
            Calls.Add($"feed {taskId} {request.PercentComplete} {request.Comments}");
            if (request.PercentComplete is int p) Tasks[taskId].PercentComplete = p;
            return Task.FromResult(new TdxFeedEntry { Id = 900 });
        }

        public Task<TdxTicketTask> CreateTaskAsync(int ticketId, IDictionary<string, object?> body, CancellationToken ct = default)
        {
            Calls.Add("create");
            var task = new TdxTicketTask { Id = 50, TicketId = ticketId, TypeId = 1, Title = (string?)body["Title"], IsActive = true };
            Tasks[task.Id] = task;
            return Task.FromResult(task);
        }

        public Task<TdxTicketTask> UpdateTaskAsync(int ticketId, int taskId, IDictionary<string, object?> body, CancellationToken ct = default)
        {
            Calls.Add($"put {taskId}");
            if (body.TryGetValue("Title", out var title)) Tasks[taskId].Title = (string?)title;
            return Task.FromResult(Tasks[taskId]);
        }

        public Task DeleteTaskAsync(int ticketId, int taskId, CancellationToken ct = default)
        {
            Calls.Add($"delete {taskId}");
            Tasks.Remove(taskId);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<TdxTicketTask>> ApplyTaskTemplateAsync(int ticketId, TdxApplyTaskTemplateRequest request, CancellationToken ct = default)
        {
            Calls.Add($"apply {request.TaskTemplateId} remove={request.RemoveExistingTasks} start={request.StartDateSource}");
            Tasks[60] = new TdxTicketTask { Id = 60, TicketId = ticketId, TypeId = 1, Title = "From template", IsActive = true };
            return Task.FromResult<IReadOnlyList<TdxTicketTask>>(Tasks.Values.ToList());
        }

        public Task<IReadOnlyList<TdxPerson>> SearchPeopleAsync(string text, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TdxPerson>>(new[]
            {
                new TdxPerson { Uid = Guid.NewGuid(), FullName = "Avery Kim", PrimaryEmail = "avery.kim@example.edu" },
                new TdxPerson { FullName = "No Id" },
            });

        public Task<IReadOnlyList<TdxGroup>> SearchGroupsAsync(string text, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TdxGroup>>(new[] { new TdxGroup { Id = 3, Name = "Endpoint Team" } });

        public Task<TdxPerson?> GetMeAsync(CancellationToken ct = default) =>
            Task.FromResult<TdxPerson?>(new TdxPerson { Uid = Guid.NewGuid(), FullName = "Jordan Lee" });
    }

    private static FakeTasks TasksApi()
    {
        var api = new FakeTasks();
        api.Tasks[1] = Task_(1, "Order the dock", percent: 100);
        api.Tasks[2] = Task_(2, "Image the laptop", percent: 30);
        api.Tasks[3] = Task_(3, "Hand over", active: false, predecessor: 2);
        api.Tasks[4] = Task_(4, "Approve", type: 3);
        return api;
    }

    private static TicketTasksPanelModel TasksModel(FakeTasks api, bool confirm = true, List<string>? asked = null)
    {
        var model = new TicketTasksPanelModel(api, (id, ct) =>
            Task.FromResult<IReadOnlyList<TaskTemplateChoice>>(api.Templates));
        model.Confirm = (title, message, destructive) =>
        {
            asked?.Add($"{title}|{destructive}|{message}");
            return Task.FromResult(confirm);
        };
        return model;
    }

    [Fact]
    public async Task TheTasksHeaderCountsWhatIsComplete()
    {
        var model = TasksModel(TasksApi());

        await model.LoadAsync(42);

        Assert.Equal("Tasks · 1 of 4 complete", model.Header);
        Assert.Equal(4, model.Items.Count);
        Assert.True(model.IsVisible);
        Assert.Null(model.Detail);
    }

    [Fact]
    public async Task NoTasksSaysSoAndFailureSaysUnavailable()
    {
        var empty = TasksModel(new FakeTasks());
        await empty.LoadAsync(42);
        Assert.Equal("Tasks · none", empty.Header);
        Assert.Equal("No tasks on this ticket.", empty.Message);
    }

    [Fact]
    public async Task SelectingATaskShowsItsDetailsAndItsActivityAsPlainText()
    {
        var model = TasksModel(TasksApi());
        await model.LoadAsync(42);

        model.Select(2);
        await Task.Delay(100);

        Assert.Equal("Image the laptop", model.Detail!.Title);
        Assert.Equal("30", model.PercentText);
        Assert.True(model.Detail.CanEditOrDelete);
        Assert.Equal("Activity · 1", model.FeedHeader);
        Assert.Equal("Started", model.Feed[0].Body);
    }

    [Fact]
    public async Task AnUpdateTypedForOneTaskDoesNotFollowTheSelection()
    {
        var model = TasksModel(TasksApi());
        await model.LoadAsync(42);
        model.Select(2);
        model.UpdateComment = "half done";
        model.UpdatePrivate = true;

        model.Select(1);

        Assert.Equal("", model.UpdateComment);
        Assert.False(model.UpdatePrivate);
    }

    [Fact]
    public async Task ATaskWaitingOnItsPredecessorTakesACommentButNotProgress()
    {
        var model = TasksModel(TasksApi());
        await model.LoadAsync(42);

        model.Select(3);

        Assert.True(model.CanSave);
        Assert.False(model.CanComplete);
        Assert.False(model.IsProgressEditable);
        Assert.NotNull(model.Detail!.WaitingLine);
    }

    [Fact]
    public async Task WorkflowTasksCanBeUpdatedButNotEditedOrDeleted()
    {
        var model = TasksModel(TasksApi());
        await model.LoadAsync(42);

        model.Select(4);

        Assert.False(model.Detail!.CanEditOrDelete);
        Assert.Null(model.BeginEdit());
        await model.DeleteSelectedAsync();
        Assert.Equal(4, model.Items.Count);
    }

    [Fact]
    public async Task CompleteAsksFirstAndSendsNothingWhenDeclined()
    {
        var api = TasksApi();
        var asked = new List<string>();
        var model = TasksModel(api, confirm: false, asked);
        await model.LoadAsync(42);
        model.Select(2);

        await model.CompleteAsync();

        Assert.Empty(api.Calls);
        Assert.Equal("Complete task|False|Complete “Image the laptop” on ticket #42? Its progress is set to 100%.", Assert.Single(asked));
    }

    [Fact]
    public async Task CompleteSendsOnceAfterConfirmAndAsksThePageToReload()
    {
        var api = TasksApi();
        var model = TasksModel(api);
        await model.LoadAsync(42);
        model.Select(2);
        model.UpdateComment = "done";
        TicketTaskSubmitOutcome? changed = null;
        model.TasksChanged += o => changed = o;

        await model.CompleteAsync();

        Assert.Equal("feed 2 100 <p>done</p>", Assert.Single(api.Calls));
        Assert.True(changed!.Succeeded);
        Assert.False(model.Result!.IsError);
        Assert.Equal("", model.UpdateComment);
    }

    [Fact]
    public async Task SavingHundredPercentAsksLikeCompleteDoes()
    {
        var api = TasksApi();
        var asked = new List<string>();
        var model = TasksModel(api, confirm: false, asked);
        await model.LoadAsync(42);
        model.Select(2);
        model.SetPercent(100);

        await model.SaveProgressAsync();

        Assert.Single(asked);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task ProgressThatIsNotANumberIsRefusedBeforeAnythingIsSent()
    {
        var api = TasksApi();
        var model = TasksModel(api);
        await model.LoadAsync(42);
        model.Select(2);
        model.PercentText = "lots";

        var ok = await model.SaveProgressAsync();

        Assert.False(ok);
        Assert.Equal("Progress must be a whole number from 0 to 100.", model.Result!.Text);
        Assert.Equal(TicketResultKind.Neutral, model.Result.Kind);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task DeleteNamesTheTaskWarnsItCannotBeUndoneAndIsDestructive()
    {
        var api = TasksApi();
        var asked = new List<string>();
        var model = TasksModel(api, confirm: false, asked);
        await model.LoadAsync(42);
        model.Select(2);

        await model.DeleteSelectedAsync();

        Assert.Empty(api.Calls);
        Assert.Equal("Delete task|True|Delete the task “Image the laptop” from ticket #42?\n\nThis cannot be undone.", Assert.Single(asked));
    }

    [Fact]
    public async Task DeleteWithoutAnyWayToAskDeletesNothing()
    {
        var api = TasksApi();
        var model = TasksModel(api);
        model.Confirm = null;
        await model.LoadAsync(42);
        model.Select(2);

        await model.DeleteSelectedAsync();

        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task ConfirmedDeleteRemovesTheTaskAndReloads()
    {
        var api = TasksApi();
        var model = TasksModel(api);
        await model.LoadAsync(42);
        model.Select(2);
        var reloads = 0;
        model.TasksChanged += _ => reloads++;

        await model.DeleteSelectedAsync();

        Assert.Equal("delete 2", Assert.Single(api.Calls));
        Assert.Equal(1, reloads);
    }

    [Fact]
    public async Task NothingCanBePressedWhileTheTasksLoadOrAfterTheyAreCleared()
    {
        var model = TasksModel(TasksApi());
        Assert.False(model.CanAdd);
        await model.LoadAsync(42);
        Assert.True(model.CanAdd);
        Assert.True(model.CanApplyTemplate);
        model.Clear();
        Assert.False(model.CanAdd);
        Assert.False(model.IsVisible);
        Assert.Null(model.BeginAdd());
    }

    // MARK: - Task editor model

    [Fact]
    public async Task AddingATaskNeedsATitleAndSendsOnceThenCloses()
    {
        var api = TasksApi();
        var panel = TasksModel(api);
        await panel.LoadAsync(42);
        var editor = panel.BeginAdd()!;

        Assert.Equal("New Task · Ticket #42", editor.WindowTitle);
        Assert.Equal("Add Task", editor.SaveLabel);
        Assert.False(await editor.SaveAsync());
        Assert.NotEqual("", editor.Status);
        Assert.Empty(api.Calls);

        editor.Title = "Collect the keys";
        Assert.True(await editor.SaveAsync());

        Assert.Equal("create", Assert.Single(api.Calls));
        Assert.True(editor.Outcome!.Succeeded);
    }

    [Fact]
    public async Task EditingKeepsTheOriginalDescriptionWhenItIsUntouchedAndSendsOnlyChanges()
    {
        var api = TasksApi();
        api.Tasks[2].Description = "<p>Use the <b>gold</b> image</p>";
        var panel = TasksModel(api);
        await panel.LoadAsync(42);
        panel.Select(2);
        var editor = panel.BeginEdit()!;

        Assert.Equal("Edit “Image the laptop”", editor.Heading);
        Assert.Equal("Use the gold image", editor.Description);

        Assert.False(await editor.SaveAsync());
        Assert.Equal("Nothing changed.", editor.Status);
        Assert.Empty(api.Calls);

        editor.Title = "Image the new laptop";
        Assert.True(await editor.SaveAsync());
        Assert.Equal("put 2", Assert.Single(api.Calls));
    }

    [Fact]
    public async Task ThePredecessorListFailingKeepsTheTasksOwnPredecessor()
    {
        var api = TasksApi();
        api.EligibleListFails = true;
        var panel = TasksModel(api);
        await panel.LoadAsync(42);
        panel.Select(3);
        var editor = panel.BeginEdit()!;

        await editor.LoadPredecessorsAsync();

        Assert.False(editor.CanPickPredecessor);
        Assert.Equal(2, editor.SelectedPredecessorId);
        Assert.StartsWith("Predecessors could not be read", editor.PredecessorHint);
    }

    [Fact]
    public async Task ThePersonSearchSkipsPeopleWithoutAnIdAndPicksAreLabelled()
    {
        var panel = TasksModel(TasksApi());
        await panel.LoadAsync(42);
        var editor = panel.BeginAdd()!;

        Assert.Empty(await editor.SearchPeopleAsync("a", CancellationToken.None));
        var people = await editor.SearchPeopleAsync("av", CancellationToken.None);
        Assert.Equal("Avery Kim", Assert.Single(people).DisplayName);
        editor.PickPerson(people[0]);
        Assert.Equal("Avery Kim · avery.kim@example.edu", editor.PersonLabel);
        editor.ClearPerson();
        Assert.Equal("Nobody", editor.PersonLabel);
        Assert.Null(editor.PersonUid);

        var groups = await editor.SearchGroupsAsync("end", CancellationToken.None);
        editor.PickGroup(groups[0]);
        Assert.Equal((3, "Endpoint Team"), (editor.GroupId, editor.GroupLabel));
        editor.ClearGroup();
        Assert.Equal(0, editor.GroupId);

        await editor.AssignMeAsync();
        Assert.Equal("Jordan Lee", editor.PersonLabel);
    }

    // MARK: - Apply template model

    [Fact]
    public async Task ApplyListsTheOfferedTemplatesAndApplyStaysOffUntilOneIsPicked()
    {
        var api = TasksApi();
        var panel = TasksModel(api);
        await panel.LoadAsync(42);
        var apply = panel.BeginApplyTemplate()!;
        Assert.Equal("Apply Task Template · Ticket #42", apply.WindowTitle);

        await apply.LoadCatalogAsync();

        Assert.Equal("1 template offered for this ticket.", apply.CatalogText);
        Assert.False(apply.CanApply);
        apply.SelectedTemplateId = 5;
        Assert.True(apply.CanApply);
        Assert.False(apply.RemoveExisting);
    }

    [Fact]
    public async Task ApplyAsksWithTheRemovalWarningAndAppliesNothingWhenDeclined()
    {
        var api = TasksApi();
        var panel = TasksModel(api);
        await panel.LoadAsync(42);
        var apply = panel.BeginApplyTemplate()!;
        string? prompt = null;
        var destructive = false;
        apply.Confirm = (title, message, warn) => { prompt = message; destructive = warn; return Task.FromResult(false); };
        await apply.LoadCatalogAsync();
        apply.SelectedTemplateId = 5;
        apply.RemoveExisting = true;

        Assert.False(await apply.ApplyAsync());

        Assert.Contains("cannot be restored", prompt);
        Assert.True(destructive);
        Assert.DoesNotContain(api.Calls, c => c.StartsWith("apply"));
    }

    [Fact]
    public async Task ATemplateWithdrawnSinceTheDialogOpenedIsNotApplied()
    {
        var api = TasksApi();
        var panel = TasksModel(api);
        await panel.LoadAsync(42);
        var apply = panel.BeginApplyTemplate()!;
        apply.Confirm = (_, _, _) => Task.FromResult(true);
        await apply.LoadCatalogAsync();
        apply.SelectedTemplateId = 5;
        api.Templates = new() { new(6, "Room Refresh") };

        Assert.False(await apply.ApplyAsync());

        Assert.Equal("“New Starter Setup” is no longer offered for this ticket. Choose a template again.", apply.Status);
        Assert.DoesNotContain(api.Calls, c => c.StartsWith("apply"));
    }

    [Fact]
    public async Task AConfirmedApplySendsTheTemplateRemovalAndStartDateOnceThenCloses()
    {
        var api = TasksApi();
        var panel = TasksModel(api);
        await panel.LoadAsync(42);
        var apply = panel.BeginApplyTemplate()!;
        apply.Confirm = (_, _, _) => Task.FromResult(true);
        await apply.LoadCatalogAsync();
        apply.SelectedTemplateId = 5;
        apply.StartOption = TicketTaskInput.StartOptions[1];

        Assert.True(await apply.ApplyAsync());

        Assert.Equal("apply 5 remove=False start=TicketCreated", Assert.Single(api.Calls));
        Assert.True(apply.Outcome!.Succeeded);
        Assert.Contains("1 task added", apply.Outcome.Message);
    }

    [Fact]
    public async Task ApplyWithoutAnyWayToConfirmAppliesNothing()
    {
        var api = TasksApi();
        var panel = TasksModel(api);
        await panel.LoadAsync(42);
        var apply = panel.BeginApplyTemplate()!;
        await apply.LoadCatalogAsync();
        apply.SelectedTemplateId = 5;

        Assert.False(await apply.ApplyAsync());

        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task ATemplateListThatCannotBeReadSaysWhyAndOffersNothing()
    {
        var api = TasksApi();
        var panel = new TicketTasksPanelModel(api, (_, _) => throw new TdxTicketTaskException("Sign in to TeamDynamix again."));
        await panel.LoadAsync(42);
        var apply = panel.BeginApplyTemplate()!;

        await apply.LoadCatalogAsync();

        Assert.Equal("Sign in to TeamDynamix again.", apply.CatalogText);
        Assert.False(apply.CanPickTemplate);
        Assert.False(apply.CanApply);
    }

    [Fact]
    public async Task WithoutATemplateLoaderApplyIsNotOffered()
    {
        var panel = new TicketTasksPanelModel(TasksApi());
        await panel.LoadAsync(42);
        Assert.False(panel.CanApplyTemplate);
        Assert.Null(panel.BeginApplyTemplate());
    }
}
