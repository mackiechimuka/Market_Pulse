# MarketPulse identity and tenancy

## Account and organization model

- A user has one normalized, unique email address and may belong to multiple organizations through OrganizationMembership.
- The registration workflow creates the user, organization, and initial Owner membership in one transaction. External sign-in creates a verified user only when the provider supplies a verified email; the user must then create the first organization.
- Invitations are scoped to one organization, grant only Admin or Member, and are stored as SHA-256 token hashes. They expire after seven days, can be revoked, and are atomically consumed on acceptance.
- Existing accounts must authenticate as the invited email before acceptance. An invitation does not silently attach itself to another signed-in account.

## Sign-in and recovery

- Password sign-in uses the password service and returns a 15-minute signed access token. Refresh tokens are opaque, stored as hashes, held in an HttpOnly, Secure, SameSite=Strict cookie, and rotated on use. “Remember me” controls whether the browser refresh cookie persists for 30 days; otherwise it is a session cookie.
- Password recovery responses do not reveal whether an email exists. Reset tokens are random, hashed in the database, expire after one hour, are one-use, and successful recovery revokes all refresh sessions.
- Email verification tokens are also hashed, expire, and are atomically consumed.
- Google and Microsoft use OpenID Connect authorization-code flow with PKCE, HTTPS metadata, short-lived external cookies, and no saved provider tokens. Configure credentials only in user secrets or a secret store. A provider is hidden from use until all required settings exist.
- A provider identity is matched by its stable provider subject. Email equality never links accounts automatically. An account collision requires the user to sign in and explicitly link the provider. The API prevents unlinking the final available sign-in method.

## Tenant authorization

- Access tokens contain the user subject and organization membership claims. The client keeps access tokens in memory and sends the selected organization slug using X-MarketPulse-Tenant.
- Tenant middleware resolves a tenant from that header or a tenant subdomain, confirms the organization and the user's active membership, then derives the request's tenant and role claims from the database. It never trusts a role supplied by the client.
- If the user has exactly one active membership, it is selected automatically. With multiple memberships, the client requires an explicit organization selection.
- Tenant-owned EF queries use the scoped tenant context. Identity and organization administration endpoints apply explicit authorization policies; owner/admin grants are never inferred from client input.

## Browser and API protections

- The API accepts only configured HTTPS client origins. Client:AllowedOrigins is an array of exact origins; do not use wildcards with credentialed CORS.
- Refresh and logout also validate the request Origin. Add the same HTTPS origins to this setting.
- Identity endpoints use a per-client-IP fixed-window rate limit. If the API runs behind a reverse proxy, configure trusted forwarded headers in the deployment before relying on the client IP for rate limiting.
- Email delivery must be supplied through IEmailSender before running outside Development. Development logging is intentionally registered only in Development.

## Required configuration

Provide these values through user secrets or a managed secret store:

- Jwt:SigningKey: base64-encoded key with sufficient entropy for HMAC-SHA256.
- ConnectionStrings:DefaultConnection: production database connection string.
- Client:BaseUrl: public HTTPS client origin used in recovery and invitation links.
- Client:AllowedOrigins: exact HTTPS origins accepted by CORS and refresh/logout Origin checks.
- Api:PublicBaseUrl: public HTTPS API origin used for external-account linking callbacks.
- Authentication:Google:ClientId and Authentication:Google:ClientSecret.
- Authentication:Microsoft:ClientId, Authentication:Microsoft:ClientSecret, and Authentication:Microsoft:TenantId.
- Smtp:Host, Smtp:Port, Smtp:FromAddress, and Smtp:UseTls=true; provide Smtp:Username and Smtp:Password when required by the relay.

Register each OIDC callback URL with the provider as /signin-google or /signin-microsoft on the API origin. Use a real email sender outside Development; startup fails closed if one is not configured.

## Schema and verification

AddIdentitySecurityWorkflows adds password-reset tokens, short-lived account-link sessions, invitation revocation state, and refresh-cookie persistence state. Review the migration and apply it through the normal deployment migration step. The API does not automatically migrate a running database at startup.

EF tooling targets an isolated in-memory database unless MARKETPULSE_MIGRATION_CONNECTION is explicitly set to the intended migration database connection. Never point it at the currently running database without scheduling that change.

Run the API and identity test projects in a development environment after applying migrations. Tests use isolated in-memory SQLite databases. Never use EnsureCreated for a deployed database; apply reviewed migrations through the deployment process.
