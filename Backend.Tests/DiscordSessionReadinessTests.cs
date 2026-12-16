using Discord;
using Xunit;

namespace Backend.Tests;

public sealed class DiscordSessionReadinessTests
{
    private sealed record Bot(ulong Id);
    private readonly DiscordSessionReadiness<Bot> _session = new();
    private readonly Bot _bot = new(7);

    [Fact]
    public void First_connection_requires_ready()
    {
        Assert.False(_session.IsReady(ConnectionState.Connected, LoginState.LoggedIn, null));
        Assert.False(_session.IsReady(ConnectionState.Connected, LoginState.LoggedIn, _bot));
        _session.MarkReady(_bot);
        Assert.True(_session.IsReady(ConnectionState.Connected, LoginState.LoggedIn, _bot));
    }

    [Fact]
    public void Resumed_session_recovers_without_second_ready()
    {
        _session.MarkReady(_bot);
        Assert.False(_session.IsReady(ConnectionState.Disconnected, LoginState.LoggedIn, _bot));
        Assert.False(_session.IsReady(ConnectionState.Connecting, LoginState.LoggedIn, _bot));
        Assert.False(_session.IsReady(ConnectionState.Connected, LoginState.LoggedIn, null));
        Assert.True(_session.IsReady(ConnectionState.Connected, LoginState.LoggedIn, _bot));
    }

    [Fact]
    public void New_session_with_same_bot_id_waits_for_its_own_ready()
    {
        _session.MarkReady(_bot);
        var newSession = new Bot(_bot.Id);
        Assert.False(_session.IsReady(ConnectionState.Connected, LoginState.LoggedIn, newSession));
        _session.MarkReady(newSession);
        Assert.True(_session.IsReady(ConnectionState.Connected, LoginState.LoggedIn, newSession));
        Assert.False(_session.IsReady(ConnectionState.Connected, LoginState.LoggedIn, _bot));
    }

    [Fact]
    public void Disconnected_logged_out_or_stopped_is_never_ready()
    {
        _session.MarkReady(_bot);
        Assert.False(_session.IsReady(ConnectionState.Disconnected, LoginState.LoggedIn, _bot));
        Assert.False(_session.IsReady(ConnectionState.Connected, LoginState.LoggedOut, _bot));
        _session.Reset();
        Assert.False(_session.IsReady(ConnectionState.Connected, LoginState.LoggedIn, _bot));
    }
}
