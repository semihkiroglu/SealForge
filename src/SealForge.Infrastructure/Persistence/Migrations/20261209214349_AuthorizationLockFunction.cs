using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorizationLockFunction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
CREATE OR REPLACE FUNCTION public.sealforge_lock_signing_authorization(
    p_assignment_id uuid,
    p_certificate_id uuid,
    p_token_id uuid)
RETURNS void
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog, public
AS $$
DECLARE
    v_user_id uuid;
    v_api_client_id uuid;
BEGIN
    -- Fixed lock order: permission, its principal, certificate, token. Every
    -- caller must use this function so concurrent revoke/publish cannot
    -- deadlock, and disabling a principal cannot commit after reauthorization.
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

REVOKE ALL ON FUNCTION public.sealforge_lock_signing_authorization(uuid, uuid, uuid) FROM PUBLIC;
""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DROP FUNCTION IF EXISTS public.sealforge_lock_signing_authorization(uuid, uuid, uuid);""");
        }
    }
}
