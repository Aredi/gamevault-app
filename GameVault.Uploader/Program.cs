using GameVault.Uploader;

var builder = WebApplication.CreateSlimBuilder(args);
// 1 MB for any request, read before its sign-in is checked; the routes that take more (upload chunks, saves,
// pictures, reports) raise it for themselves
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = Endpoints.MaxBody);
var options = UploaderOptions.From(builder.Configuration);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<UploadStore>();
builder.Services.AddSingleton<ProfileStore>();
builder.Services.AddHostedService<GameFileWatcher>();
builder.Services.AddSingleton<SaveStore>();
builder.Services.AddSingleton<RemoteInstallStore>();
builder.Services.AddSingleton<RetroSaveStore>();
builder.Services.AddSingleton<RetroPlayerStore>();
builder.Services.AddSingleton<RoomStore>();
builder.Services.AddSingleton<HiddenPlayStore>();
builder.Services.AddSingleton<ReportStore>();
builder.Services.AddSingleton<InviteStore>();
builder.Services.AddSingleton<HypervisorStore>();
builder.Services.AddSingleton<ArchivePasswordStore>();
builder.Services.AddSingleton<GameEmulatorStore>();
builder.Services.AddSingleton<ChatStore>();
builder.Services.AddSingleton<ChatHub>();
builder.Services.AddSingleton<ChallengeStore>();
builder.Services.AddSingleton<RetroPresenceStore>();
builder.Services.AddSingleton<PlayerStatusStore>();
builder.Services.AddSingleton<SocialStore>();
builder.Services.AddSingleton<PcAchievementStore>();
builder.Services.AddSingleton<WishlistStore>();
builder.Services.AddSingleton<ResumeStore>();
builder.Services.AddHttpClient<AdminCheck>(client =>
{
    client.BaseAddress = new Uri(options.GameVaultUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient<GameVaultProxy>(client =>
{
    client.BaseAddress = new Uri(options.GameVaultUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(30);
});

builder.Services.AddHttpClient<GameRequestsProxy>(client =>
{
    if (!string.IsNullOrEmpty(options.RommCommUrl))
        client.BaseAddress = new Uri(options.RommCommUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddHttpClient<ZeroTierController>(client =>
{
    if (!string.IsNullOrEmpty(options.ZeroTierControllerUrl))
        client.BaseAddress = new Uri(options.ZeroTierControllerUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(20);
});
builder.Services.AddHttpClient<PcGamingWiki>(client =>
{
    client.BaseAddress = new Uri("https://www.pcgamingwiki.com/w/");
    client.DefaultRequestHeaders.UserAgent.ParseAdd($"SanctuaryVault/{UploaderOptions.Version} (+https://github.com/Aredi/gamevault-app)");
    client.Timeout = TimeSpan.FromSeconds(20);
});
builder.Services.AddHttpClient<ProtonDb>(client =>
{
    client.BaseAddress = new Uri("https://www.protondb.com/");
    client.DefaultRequestHeaders.UserAgent.ParseAdd($"SanctuaryVault/{UploaderOptions.Version} (+https://github.com/Aredi/gamevault-app)");
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient<SteamAchievements>(client =>
{
    client.BaseAddress = new Uri("https://api.steampowered.com/");
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient<SteamStore>(client =>
{
    client.BaseAddress = new Uri("https://store.steampowered.com/");
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient<GameLogos>(client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd($"SanctuaryVault/{UploaderOptions.Version} (+https://github.com/Aredi/gamevault-app)");
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddHttpClient<RommProxy>(client =>
{
    if (!string.IsNullOrEmpty(options.RommUrl))
        client.BaseAddress = new Uri(options.RommUrl.TrimEnd('/') + "/");
    // Games of several GB come through: the time goes to each read, not to the whole download
    client.Timeout = Timeout.InfiniteTimeSpan;
});

var app = builder.Build();
// Also served under the GameVault site (gamevault.example.com/sanctuary/ -> this service): same origin as the
// GameVault web page, whose sign-in the page then uses. The page's links are relative, so it needs the final slash.
app.UsePathBase("/sanctuary");
app.Use(async (context, next) =>
{
    // The page signs in with the GameVault account: no other site may show it in a frame (to make a player click)
    context.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    if (context.Request.PathBase.HasValue && !context.Request.Path.HasValue)
    {
        context.Response.Redirect(context.Request.PathBase + "/" + context.Request.QueryString);
        return;
    }
    await next();
});
// The web page (wwwroot): install a game on my PC, publish a game from a browser
app.UseDefaultFiles();
app.UseStaticFiles();
// The chat's live link: a ping each 30 s keeps it open through the proxies
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
app.MapUploadEndpoints();
app.MapChatEndpoints();
app.MapChallengeEndpoints();
app.MapSocialEndpoints();
app.MapPcGameHelpEndpoints();
app.MapYearRecapEndpoints();
app.MapPcAchievementEndpoints();
app.MapWishlistEndpoints();
app.MapResumeEndpoints();
app.Logger.LogInformation("GameVault Uploader {Version}: files in {Files}, profiles in {Profiles}, users checked by {Server}", UploaderOptions.Version, options.FilesDirectory, options.ProfilesDirectory, options.GameVaultUrl);
_ = app.Services.GetRequiredService<ProfileStore>();// says at once whether profiles are kept
_ = app.Services.GetRequiredService<SaveStore>();
_ = app.Services.GetRequiredService<RemoteInstallStore>();
_ = app.Services.GetRequiredService<RetroSaveStore>();
_ = app.Services.GetRequiredService<RetroPlayerStore>();
_ = app.Services.GetRequiredService<RoomStore>();
_ = app.Services.GetRequiredService<ReportStore>();
_ = app.Services.GetRequiredService<InviteStore>();
_ = app.Services.GetRequiredService<HypervisorStore>();
_ = app.Services.GetRequiredService<ArchivePasswordStore>();
_ = app.Services.GetRequiredService<GameEmulatorStore>();
_ = app.Services.GetRequiredService<ChatStore>();
_ = app.Services.GetRequiredService<ChallengeStore>();
app.Run();

public partial class Program { }
