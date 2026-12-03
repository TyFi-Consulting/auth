# TyFi.Auth.Identity.Postgres

Use this package with `TyFi.Auth.Identity` when the application keeps its passwordless
accounts and refresh tokens in PostgreSQL. Each app owns its own database. Installing
the package does not connect to a server, create tables, or migrate any users.

1. Apply `sql/001_identity.sql` from the NuGet package once through the application's
   migration runner. The same SQL is embedded as `TyFi.Auth.Identity.Postgres.Sql.001_identity.sql`
   in the assembly containing `NpgsqlUserAccountStore`. The script is for a fresh schema;
   do not reapply it to an existing installation. Use a migration role for DDL.
2. Give the app's runtime role schema usage and SELECT, INSERT, UPDATE on `auth_accounts`
   and `auth_refresh_tokens`. Configure the app's connection string through its secret store.
3. Register a singleton data source and supply the stores to the identity engine:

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