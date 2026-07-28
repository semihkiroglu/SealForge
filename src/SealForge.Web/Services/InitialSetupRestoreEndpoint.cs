using Microsoft.AspNetCore.Mvc;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

/// <summary>
/// Public initial-setup endpoint for restoring a PostgreSQL backup. The route is
/// usable only while setup is still required; the restore service enforces that
/// guard before starting pg_restore.
/// </summary>
public static class InitialSetupRestoreEndpoint
{
    public static RouteHandlerBuilder MapInitialSetupRestoreEndpoint(
        this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapPost("/api/setup/restore", HandleAsync)
            .AllowAnonymous()
            .DisableAntiforgery()
            .WithName("RestoreInitialSetupBackup")
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status500InternalServerError)
            .Produces(StatusCodes.Status503ServiceUnavailable)
            .Produces(StatusCodes.Status504GatewayTimeout);
    }

    private static async Task<IResult> HandleAsync(
        HttpRequest request,
        [FromServices] SealForgeDbContext db,
        [FromServices] InitialSetupRestoreService restoreService,
        CancellationToken cancellationToken)
    {
        // Require the active one-time setup code for this destructive operation.
        // The setup code is consumed on first successful validation (single-use).
        // Validate before file parsing to fail fast, but the restore coordinator
        // must block concurrent access independently — setup-code consumption
        // happens only after the coordinator gate is entered.
        var setupCode = request.Headers["X-Setup-Code"].FirstOrDefault();
        var clientIp = request.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        // Fast pre-check: reject obviously missing/invalid codes before touching the coordinator.
        // The code is not consumed here — consume only inside the coordinator gate.
        if (string.IsNullOrWhiteSpace(setupCode))
        {
            return Results.Json(new
            {
                error = new { code = RestoreBackupErrorCodes.SetupCodeMissing, message = "The X-Setup-Code header is required." }
            }, statusCode: StatusCodes.Status401Unauthorized);
        }

        if (!request.HasFormContentType)
        {
            return Error(RestoreBackupResult.Failure(
                RestoreBackupErrorCodes.InvalidFile,
                "Expected a multipart/form-data request containing a backup file."));
        }

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException)
        {
            return Error(RestoreBackupResult.Failure(
                RestoreBackupErrorCodes.InvalidFile,
                "The multipart backup upload could not be read."));
        }

        var file = form.Files.GetFile("file")
            ?? form.Files.GetFile("backup")
            ?? form.Files.FirstOrDefault();
        if (file is null)
        {
            return Error(RestoreBackupResult.Failure(
                RestoreBackupErrorCodes.InvalidFile,
                "A backup file is required."));
        }

        var validation = restoreService.ValidateBackupFile(file.FileName, file.Length);
        if (!validation.IsValid)
        {
            return Error(RestoreBackupResult.Failure(
                RestoreBackupErrorCodes.InvalidFile,
                validation.ErrorMessage!));
        }

        await using var upload = file.OpenReadStream();
        var result = await restoreService.RestoreAsync(
            db,
            upload,
            file.FileName,
            setupCode,
            clientIp,
            file.Length,
            cancellationToken);

        if (!result.Succeeded)
            return Error(result);

        return Results.Ok(new
        {
            success = true,
            setupComplete = true,
            message = "The PostgreSQL backup was restored and initial setup is complete."
        });
    }

    private static IResult Error(RestoreBackupResult result)
    {
        var statusCode = result.ErrorCode switch
        {
            RestoreBackupErrorCodes.InvalidFile => StatusCodes.Status400BadRequest,
            RestoreBackupErrorCodes.SetupCodeMissing => StatusCodes.Status401Unauthorized,
            RestoreBackupErrorCodes.SetupCodeInvalid => StatusCodes.Status401Unauthorized,
            RestoreBackupErrorCodes.SetupCodeRateLimited => StatusCodes.Status429TooManyRequests,
            RestoreBackupErrorCodes.SetupCodeExpired => StatusCodes.Status409Conflict,
            RestoreBackupErrorCodes.SetupAlreadyCompleted => StatusCodes.Status409Conflict,
            RestoreBackupErrorCodes.RestoreInProgress => StatusCodes.Status409Conflict,
            RestoreBackupErrorCodes.DatabaseUnavailable => StatusCodes.Status503ServiceUnavailable,
            RestoreBackupErrorCodes.RestoreTimeout => StatusCodes.Status504GatewayTimeout,
            _ => StatusCodes.Status500InternalServerError
        };

        return Results.Json(new
        {
            error = new
            {
                code = result.ErrorCode ?? RestoreBackupErrorCodes.RestoreFailed,
                message = result.ErrorMessage ?? "The PostgreSQL backup restore failed.",
                pgRestoreOutput = result.PgRestoreOutput
            }
        }, statusCode: statusCode);
    }
}
