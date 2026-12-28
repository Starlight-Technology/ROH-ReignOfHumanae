//-----------------------------------------------------------------------
// <copyright file="Program.cs" company="Starlight-Technology">
//     Author: https://github.com/Starlight-Technology/ROH-ReignOfHumanae
//     Copyright (c) Starlight-Technology. All rights reserved.
// </copyright>
//-----------------------------------------------------------------------
using AutoMapper;

using FluentValidation;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;

using ROH.Context.File;
using ROH.Context.File.Interface;
using ROH.Context.File.Repository;
using ROH.Mapping.GameFile;
using ROH.Mapping.Version;
using ROH.Service.Exception;
using ROH.Service.Exception.Communication;
using ROH.Service.Exception.Interface;
using ROH.Service.File;
using ROH.Service.File.Communication;
using ROH.Service.File.Interface;
using ROH.StandardModels.Version;
using ROH.Validations.Version;
using ROH.VersionFiles;

using System.Text;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

string tokenKey = Environment.GetEnvironmentVariable("ROH_KEY_TOKEN") ?? "thisisaverysecurekeywith32charslong!";
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options => options.TokenValidationParameters = new TokenValidationParameters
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
builder.Services.AddAuthorization();
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = 1_073_741_824);

//Registry Interfaces
builder.Services.AddScoped<IFileContext, FileContext>();
builder.Services.AddScoped<IGameFileRepository, GameFileRepository>();
builder.Services.AddScoped<IGameVersionFileRepository, GameVersionFileRepository>();

builder.Services.AddScoped<IGameVersionService, GameVersionService>();
builder.Services.AddScoped<IGameVersionFileService, GameVersionFileService>();
builder.Services.AddScoped<IGameFileService, GameFileService>();

builder.Services.AddScoped<IValidator<GameVersionModel>, GameVersionModelValidator>();
builder.Services.AddScoped<IValidator<GameVersionFileModel>, GameVersionFileModelValidator>();

builder.Services.AddScoped<ILogService, LogService>();
builder.Services.AddScoped<IExceptionHandler, ExceptionHandler>();

builder.WebHost
    .ConfigureKestrel(
        options =>
        {
            options.ListenAnyIP(
                9100,
                listenOptions =>
                {
                    listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
                });
            options.ListenAnyIP(
                9200,
                listenOptions =>
                {
                    listenOptions.Protocols = HttpProtocols.Http2;
                });
            options.Limits.MaxRequestBodySize = 1_073_741_824;
        });

// Auto Mapper Configurations
MapperConfiguration mappingConfig = new(
    mc =>
    {
        mc.AddProfile(new GameVersionFileMapping());
        mc.AddProfile(new GameVersionMapping());
        mc.AddProfile(new GameFileMapping());
    },
    NullLoggerFactory.Instance);

IMapper mapper = mappingConfig.CreateMapper();
builder.Services.AddSingleton(mapper);

WebApplication app = builder.Build();

// Apply pending migrations
using (IServiceScope scope = app.Services.CreateScope())
{
    ROH.Context.File.FileContext db = (ROH.Context.File.FileContext)scope.ServiceProvider.GetRequiredService<IFileContext>();
    db.Database.Migrate();
}

static string GetSafeStoredFilePath(ROH.Context.File.Entities.GameFile file)
{
    string rootPath = Path.GetFullPath(file.Path);
    string relativePath = NormalizeRelativePath(file.Name);
    string filePath = Path.GetFullPath(Path.Combine(rootPath, relativePath));
    string rootWithSeparator = rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
        + Path.DirectorySeparatorChar;

    return !filePath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase)
        ? throw new InvalidOperationException("Invalid file path.")
        : filePath;
}

static string NormalizeRelativePath(string fileName)
{
    string safeName = string.IsNullOrWhiteSpace(fileName) ? "download.bin" : fileName;
    return safeName
        .Replace('\\', Path.DirectorySeparatorChar)
        .Replace('/', Path.DirectorySeparatorChar)
        .TrimStart(Path.DirectorySeparatorChar);
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    _ = app.UseSwagger();
    _ = app.UseSwaggerUI();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapPost(
    "UploadFile",
    async (IGameVersionFileService gameVersionFileService, GameVersionFileModel file) => await gameVersionFileService.NewFileAsync(
        file)
        .ConfigureAwait(false)
)
    .WithName("UploadFile")
    .RequireAuthorization();

app.MapGet(
    "GetAllVersionFiles",
    async (IGameVersionFileService gameVersionFileService, string versionGuid) => await gameVersionFileService.GetFilesAsync(
        versionGuid)
        .ConfigureAwait(false)
)
    .WithName("GetAllVersionFiles")
    .RequireAuthorization();

app.MapGet(
    "DownloadFile",
    async (IGameVersionFileService gameVersionFileService, string fileGuid) => await gameVersionFileService.DownloadFileAsync(
        new Guid(fileGuid))
        .ConfigureAwait(false)
)
    .WithName("DownloadFile")
    .RequireAuthorization();

app.MapGet(
    "DownloadFileRaw",
    async (
        ROH.Context.File.Interface.IGameFileRepository fileRepository,
        ROH.Context.File.Interface.IGameVersionFileRepository versionFileRepository,
        string fileGuid,
        CancellationToken cancellationToken) =>
    {
        if (!Guid.TryParse(fileGuid, out Guid guid))
            return Results.BadRequest();

        var versionFile = await versionFileRepository.GetFileAsync(guid, cancellationToken).ConfigureAwait(true);
        var file = versionFile?.GameFile ?? await fileRepository.GetFileAsync(guid, cancellationToken).ConfigureAwait(true);
        if (file is null)
            return Results.NotFound();

        string filePath = GetSafeStoredFilePath(file);
        if (!System.IO.File.Exists(filePath))
            return Results.NotFound();

        var stream = System.IO.File.OpenRead(filePath);
        string downloadName = Path.GetFileName(NormalizeRelativePath(file.Name));
        return Results.File(stream, "application/octet-stream", downloadName, lastModified: System.IO.File.GetLastWriteTimeUtc(filePath), entityTag: null, enableRangeProcessing: true);
    })
    .WithName("DownloadFileRaw")
    .RequireAuthorization();

app.MapGet(
    "FileChecksum",
    async (
        ROH.Context.File.Interface.IGameFileRepository fileRepository,
        ROH.Context.File.Interface.IGameVersionFileRepository versionFileRepository,
        string fileGuid,
        CancellationToken cancellationToken) =>
    {
        if (!Guid.TryParse(fileGuid, out Guid guid))
            return Results.BadRequest();

        var versionFile = await versionFileRepository.GetFileAsync(guid, cancellationToken).ConfigureAwait(true);
        var file = versionFile?.GameFile ?? await fileRepository.GetFileAsync(guid, cancellationToken).ConfigureAwait(true);
        if (file is null)
            return Results.NotFound();

        string filePath = GetSafeStoredFilePath(file);
        if (!System.IO.File.Exists(filePath))
            return Results.NotFound();

        using var sha = System.Security.Cryptography.SHA256.Create();
        await using var fs = System.IO.File.OpenRead(filePath);
        byte[] hash = sha.ComputeHash(fs);
        string checksum = BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();

        var resp = new ROH.StandardModels.Response.DefaultResponse(objectResponse: checksum);
        return Results.Ok(resp);
    })
    .WithName("FileChecksum")
    .RequireAuthorization();

app.MapPost(
    "UploadBuildZip",
    async (IGameVersionFileService gameVersionFileService, HttpRequest request, CancellationToken cancellationToken) =>
    {
        BuildZipUpload? upload = await BuildZipUpload.ReadAsync(request, cancellationToken);
        if (upload is null)
            return Results.BadRequest();

        await using Stream stream = upload.File.OpenReadStream();
        ROH.StandardModels.Response.DefaultResponse result = await gameVersionFileService
            .UploadBuildZipAsync(stream, upload.VersionGuid, cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(result);
    })
    .WithName("UploadBuildZip")
    .Accepts<IFormFile>("multipart/form-data")
    .RequireAuthorization();

app.MapPost(
    "ConfirmBuildUpload",
    async (IGameVersionFileService gameVersionFileService, BuildUploadConfirmation confirmation, CancellationToken cancellationToken) =>
    {
        ROH.StandardModels.Response.DefaultResponse result = await gameVersionFileService
            .ConfirmBuildUploadAsync(confirmation, cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(result);
    })
    .WithName("ConfirmBuildUpload")
    .RequireAuthorization();

await app.RunAsync().ConfigureAwait(false);
