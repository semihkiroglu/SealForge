using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorizationLockHardening : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Replace the function for databases that already applied the
            // previous migration and add a write-strength variant for callers
            // that are about to change the locked assignment.
            migrationBuilder.Sql("""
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
    -- Fixed lock order: permission, its principal, certificate, token.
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
    -- Same order as the shared variant. The assignment lock is exclusive so
    -- a migration that retires certificates cannot race a final publication.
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
""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
DROP FUNCTION IF EXISTS public.sealforge_lock_signing_authorization_for_update(pg_catalog.uuid, pg_catalog.uuid, pg_catalog.uuid);
""");
        }
    }
}
