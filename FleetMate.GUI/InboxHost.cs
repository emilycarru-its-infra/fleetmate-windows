using FleetMate.Core.Services.Tickets;

namespace FleetMate.GUI;

/// <summary>The WPF app as the inbox helper's host: its services and its shutdown.</summary>
internal sealed class InboxHost : IInboxAgentHost
{
    private readonly App _app;

    public InboxHost(App app) => _app = app;

    public TdxService? Tdx => _app.TdxService;

    public string? TdxBaseUrl => _app.Config?.Tdx?.BaseUrl;

    public string? LegacyServiceKey => _app.Config?.TicketInboxLegacyServiceKey;

    public Task SignInSilentAsync() => _app.AttemptSilentTdxSsoAsync();

    public Task LoadBoardAsync() => _app.LoadBoardTicketsAsync();

    public void Shutdown(int exitCode) => _app.Shutdown(exitCode);
}
