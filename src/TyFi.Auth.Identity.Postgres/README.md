# TyFi.Auth.Identity.Postgres

Install this optional package alongside `TyFi.Auth.Identity` when the application keeps its passwordless
accounts and refresh tokens in PostgreSQL. Each app owns its own database. Installing
the package does not connect to a server, create tables, or migrate any users.

## Database schema

Copy this SQL into your application's next migration, using its own naming and numbering
conventions. Run it once with a migration role in the database that owns the accounts.
It creates new tables; do not reapply it if they already exist.

```sql
CREATE TABLE auth_accounts (
   id uuid PRIMARY KEY,
   email text NOT NULL UNIQUE,
   roles text[] NOT NULL DEFAULT '{}',
   pending_code_hash text,
   pending_code_expires_utc timestamptz,
   pending_code_attempts integer NOT NULL DEFAULT 0,
   failed_login_attempts integer NOT NULL DEFAULT 0,
   lockout_end_utc timestamptz,
   created_at_utc timestamptz NOT NULL DEFAULT now(),
   last_login_utc timestamptz,
   last_code_sent_utc timestamptz,
   concurrency_stamp text NOT NULL DEFAULT gen_random_uuid()::text
);

CREATE TABLE auth_refresh_tokens (
   token_hash text PRIMARY KEY,
   family_id text NOT NULL,
   account_id uuid NOT NULL REFERENCES auth_accounts (id),
   expires_utc timestamptz NOT NULL,
   rotated_utc timestamptz,
   revoked_utc timestamptz
);

CREATE INDEX idx_auth_refresh_tokens_family_id ON auth_refresh_tokens (family_id);
CREATE INDEX idx_auth_refresh_tokens_account_id ON auth_refresh_tokens (account_id);
```

## Application setup

Give the app's runtime role schema usage and SELECT, INSERT, UPDATE on `auth_accounts`
and `auth_refresh_tokens`. Configure its connection string through its secret store.
Register a singleton data source and supply the stores to the identity engine:

```csharp
using Npgsql;
using TyFi.Auth.Identity;
using TyFi.Auth.Identity.Postgres;

var connectionString = builder.Configuration.GetConnectionString("Identity")
    ?? throw new InvalidOperationException("Missing Identity connection string.");
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
builder.Services.AddAuthentication<NpgsqlUserAccountStore, AppEmailSender, NpgsqlRefreshTokenStore>(builder.Configuration);
```

`AppEmailSender` is the application's implementation of `IEmailSender`. Accounts use UUID
identifiers and normalized email addresses. The store persists the supplied roles unchanged:
it does not grant bootstrap roles or expose an administrator directory. Each store operation
uses the supplied pool directly, without depending on an application-specific database session.