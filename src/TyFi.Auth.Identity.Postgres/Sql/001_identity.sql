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