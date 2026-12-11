using SealForge.Infrastructure.Persistence;
using SealForge.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace SealForge.Web.Infrastructure;

/// <summary>
/// Applies the schema and required bootstrap rows. Failures are deliberately
/// not caught: a partial schema must not serve requests.
/// </summary>
public static class DatabaseStartupInitializer
{
    public static async Task InitializeAsync(
        SealForgeDbContext db,
        string workerDbPassword,
        CancellationToken cancellationToken = default,
        Func<CancellationToken, Task>? migrate = null,
        Func<CancellationToken, Task>? ensureRealm = null,
        Func<CancellationToken, Task>? ensureWorkerRole = null,
        Func<CancellationToken, Task>? ensureCompatibility = null)
    {
        await (migrate ?? (token => db.Database.MigrateAsync(token)))(cancellationToken);
        if (db.Database.IsRelational())
            await (ensureCompatibility ?? (token => EnsureBaselineCompatibilityAsync(db, token)))(cancellationToken);
        await (ensureRealm ?? (token => AuthRealmBootstrapper.EnsureLocalRealmAsync(db, token)))(cancellationToken);
        await (ensureWorkerRole ?? (token => DbRoleBootstrapper.EnsureWorkerRoleAsync(db, workerDbPassword, token)))(cancellationToken);
    }

    /// <summary>
    /// The baseline was squashed after the first 1.0 deployment. A database
    /// that already recorded the old Initial migration will not run the new
    /// baseline, so apply the additive post-baseline changes idempotently.
    /// Fresh databases already have them and take the no-op path.
    /// </summary>
    internal static Task EnsureBaselineCompatibilityAsync(
        SealForgeDbContext db,
        CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlRawAsync(BaselineCompatibilitySql, cancellationToken);

    private const string BaselineCompatibilitySql = """
        ALTER TABLE public.signing_jobs
            ADD COLUMN IF NOT EXISTS "NupkgInnerEntries" text NOT NULL DEFAULT '[]'::text;

        CREATE OR REPLACE FUNCTION public.sealforge_lock_signing_authorization(
            p_assignment_id pg_catalog.uuid,
            p_certificate_id pg_catalog.uuid,
            p_token_id pg_catalog.uuid)
        RETURNS void
        LANGUAGE plpgsql
        SECURITY DEFINER
        SET search_path = pg_catalog, pg_temp
        AS $$
        DECLARE
            v_user_id pg_catalog.uuid;
            v_api_client_id pg_catalog.uuid;
        BEGIN
            IF p_assignment_id IS NOT NULL THEN
                SELECT "UserId", "ApiClientId"
                    INTO v_user_id, v_api_client_id
                    FROM public.signing_permissions
                    WHERE "Id" = p_assignment_id FOR SHARE;
                IF v_user_id IS NOT NULL THEN
                    PERFORM 1 FROM public.users WHERE "Id" = v_user_id FOR SHARE;
                END IF;
                IF v_api_client_id IS NOT NULL THEN
                    PERFORM 1 FROM public.api_clients WHERE "Id" = v_api_client_id FOR SHARE;
                END IF;
            END IF;
            IF p_certificate_id IS NOT NULL THEN
                PERFORM 1 FROM public.token_certificates
                    WHERE "Id" = p_certificate_id FOR SHARE;
            END IF;
            IF p_token_id IS NOT NULL THEN
                PERFORM 1 FROM public.registered_tokens
                    WHERE "Id" = p_token_id FOR SHARE;
            END IF;
        END;
        $$;

        CREATE OR REPLACE FUNCTION public.sealforge_lock_signing_authorization_for_update(
            p_assignment_id pg_catalog.uuid,
            p_certificate_id pg_catalog.uuid,
            p_token_id pg_catalog.uuid)
        RETURNS void
        LANGUAGE plpgsql
        SECURITY DEFINER
        SET search_path = pg_catalog, pg_temp
        AS $$
        DECLARE
            v_user_id pg_catalog.uuid;
            v_api_client_id pg_catalog.uuid;
        BEGIN
            IF p_assignment_id IS NOT NULL THEN
                SELECT "UserId", "ApiClientId"
                    INTO v_user_id, v_api_client_id
                    FROM public.signing_permissions
                    WHERE "Id" = p_assignment_id FOR UPDATE;
                IF v_user_id IS NOT NULL THEN
                    PERFORM 1 FROM public.users WHERE "Id" = v_user_id FOR SHARE;
                END IF;
                IF v_api_client_id IS NOT NULL THEN
                    PERFORM 1 FROM public.api_clients WHERE "Id" = v_api_client_id FOR SHARE;
                END IF;
            END IF;
            IF p_certificate_id IS NOT NULL THEN
                PERFORM 1 FROM public.token_certificates
                    WHERE "Id" = p_certificate_id FOR SHARE;
            END IF;
            IF p_token_id IS NOT NULL THEN
                PERFORM 1 FROM public.registered_tokens
                    WHERE "Id" = p_token_id FOR SHARE;
            END IF;
        END;
        $$;

        REVOKE ALL ON FUNCTION public.sealforge_lock_signing_authorization(pg_catalog.uuid, pg_catalog.uuid, pg_catalog.uuid) FROM PUBLIC;
        REVOKE ALL ON FUNCTION public.sealforge_lock_signing_authorization_for_update(pg_catalog.uuid, pg_catalog.uuid, pg_catalog.uuid) FROM PUBLIC;
        """;
}
