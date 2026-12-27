using Blazored.LocalStorage;

using Corona.Theming;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

using MudBlazor.Services;

using ROH.Site.Components;
using ROH.Site.Helpers;
using ROH.Site.Helpers.Components.Layout;
using ROH.Site.Services;

using System.Globalization;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

ServicesManager servicesManager = new();

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddInteractiveWebAssemblyComponents();

builder.WebHost
    .ConfigureKestrel(
        options =>
        {
            options.ListenAnyIP(9010);
            options.Limits.MaxRequestBodySize = null;
        });

// Configure JWT authentication
string tokenKey = Environment.GetEnvironmentVariable("ROH_KEY_TOKEN") ?? ROH.Site.Api.AssetArchitectAdminAccess.DevelopmentTokenKey;
builder.Services
    .AddAuthentication(
        options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
    .AddJwtBearer(
        options => options.TokenValidationParameters =
            new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.ASCII.GetBytes(tokenKey)),
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ValidIssuer = "ROH.Services.Authentication.AuthService",
                ValidAudience = "ROH.Gateway"
            });

builder.Services.AddHttpClient();
builder.Services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
builder.Services.AddBlazoredLocalStorage();
//builder.Services.AddScoped<AuthenticationStateProvider, CustomAuthenticationStateProvider>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddMudServices();
builder.Services.AddSingleton<ROH.Site.Api.AssetArchitectAdminRuntime>();
builder.Services.AddSingleton<ROH.Site.Api.AssetArchitectAdminAccess>();
builder.Services.AddScoped<ROH.Site.Interfaces.Api.IAssetArchitectAdminService, ROH.Site.Api.AssetArchitectAdminService>();
builder.Services.AddSingleton(new ROH.Site.Api.WorldAdminAccess(
    Environment.GetEnvironmentVariable("ROH_WORLD_ADMIN_IDS"), Environment.GetEnvironmentVariable("ROH_KEY_TOKEN")));
builder.Services.AddSingleton(new Lazy<MongoDB.Driver.IMongoDatabase?>(ROH.Site.Api.WorldAdminService.Connect));
builder.Services.AddScoped<ROH.Site.Api.WorldAdminService>();
bool development = builder.Environment.IsDevelopment();
builder.Services.AddSingleton(sp => new ROH.Site.Api.ArchitectSandbox(development,
    Environment.GetEnvironmentVariable("ROH_ARCHITECT_SANDBOX_WORLD"), sp.GetRequiredService<ROH.Site.Api.WorldAdminAccess>()));
builder.Services.AddHostedService<ROH.Site.Api.ArchitectWorker>();
builder.Services.AddCoronaTheming(
    CoronaThemes.Dark(
        new CoronaThemeOverrides(
            Semantic: new CoronaSemanticTokenOverrides(
                ColorPrimary: "#c9a24d",
                SurfaceBackground: "#0b0f14",
                SurfaceBackgroundAlt: "#10162a",
                CardBackground: "#161a32",
                TextPrimary: "#e6d3a1",
                TextSecondary: "#d8caa8",
                BorderDefault: "rgba(201, 162, 77, 0.32)",
                FocusOutline: "rgba(201, 162, 77, 0.18)",
                ElevationCard: "0 14px 32px rgba(0, 0, 0, 0.62), inset 0 0 24px rgba(201, 162, 77, 0.05)",
                RadiusCard: "12px",
                SpacingCard: "1.25rem",
                SpacingCardHeader: "1.25rem",
                FontFamilyDefault: "Inter, system-ui, sans-serif",
                FontSizeHeading: "1rem",
                FontWeightHeading: "600"))));
builder.Services.AddScoped<DrawerState>();

servicesManager.ConfigureServices(builder.Services);

builder.Services.AddLocalization();

builder.Services.AddScoped<LanguageService>();

var app = builder.Build();

string[] supportedCultures = ["en", "pt", "es", "fr", "de", "it", "ja", "ko", "zh", "ru"];

app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture = new("en"),
    SupportedCultures = supportedCultures.Select(c => new CultureInfo(c)).ToList(),
    SupportedUICultures = supportedCultures.Select(c => new CultureInfo(c)).ToList()
});

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
#if !DEBUG
app.UseHttpsRedirection();
#endif
app.UseAntiforgery();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(ROH.Site.Client._Imports).Assembly)
    .AddAdditionalAssemblies(typeof(CoronaThemeProvider).Assembly);

app.Run();
