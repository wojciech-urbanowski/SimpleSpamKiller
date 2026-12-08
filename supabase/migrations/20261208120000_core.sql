-- SimpleSpamKiller – rdzeń chmury: ustawienia, konta, instancje reguł, katalog definicji, agent i rejestracja,
-- właściciele. Projekt: docs/ARCHITEKTURA.md, „Chmura (Supabase)” i „Hasła”.
--
-- Bezpieczeństwo (jak w Glebosaurusie):
-- * tabele i funkcje pomocnicze leżą w schemacie spamkiller, którego Data API nie wystawia; RLS włączone na każdej
--   tabeli bez żadnych zasad, więc nawet przypadkowy grant nic nie odsłoni;
-- * agent (klucz publikowalny = rola anon) woła tylko funkcje public.agent_* „security definer” z pustym search_path,
--   a każda (poza rejestracją) sprawdza token agenta – w bazie jest tylko jego skrót SHA-256;
-- * strona właściciela (rola authenticated) woła tylko public.owner_*, a każda zaczyna od spamkiller.require_owner()
--   (konto z listy właścicieli i token aal2 – zalogowanie z TOTP);
-- * funkcje administracyjne (spamkiller.admin_*) woła wyłącznie właściciel przez połączenie z bazą (hasło bazy);
-- * hasła skrzynek i hasło aplikacji Gmail są tu tylko jako szyfrogram dla klucza publicznego agenta (RSA-OAEP,
--   SHA-256) – bez klucza prywatnego z Raspberry Pi nie da się ich odczytać;
-- * Data API ładuje pg_safeupdate: każde UPDATE/DELETE (także w wyzwalaczach) ma WHERE.

create schema if not exists spamkiller;
revoke all on schema spamkiller from public;

alter default privileges for role postgres revoke execute on functions from public;

-- ---------------------------------------------------------------------------------------------------------------------
-- Tabele
-- ---------------------------------------------------------------------------------------------------------------------

-- Jeden wiersz. config_version rośnie przy każdej zmianie konfiguracji (wyzwalacze niżej) – agent pyta co poll_minutes,
-- czy zna najnowszą wersję, i dopiero wtedy dostaje całą konfigurację.
create table spamkiller.settings (
    id                    int primary key default 1 check (id = 1),
    config_version        bigint not null default 1,
    poll_minutes          int not null default 15 check (poll_minutes between 1 and 1440),
    look_back_days        int not null default 7 check (look_back_days between 1 and 365),
    report_time           text not null default '23:55' check (report_time ~ '^([01][0-9]|2[0-3]):[0-5][0-9]$'),
    report_time_zone      text not null default 'Europe/Warsaw' check (length(report_time_zone) between 1 and 64),
    report_recipients     text[] not null default '{}' check (cardinality(report_recipients) <= 20),
    gmail_address         text check (gmail_address ~ '^[^@[:space:]]+@[^@[:space:]]+$'),
    gmail_password_enc    text check (length(gmail_password_enc) <= 2000),
    gmail_password_key    text check (length(gmail_password_key) <= 64),
    gmail_password_set_at timestamptz,
    updated_at            timestamptz not null default now()
);
insert into spamkiller.settings (id) values (1);

create table spamkiller.accounts (
    id               uuid primary key default gen_random_uuid(),
    address          text not null check (address ~ '^[^@[:space:]]+@[^@[:space:]]+$' and length(address) <= 254),
    login            text check (length(login) <= 254),
    provider         text not null default 'o2' check (provider ~ '^[a-z0-9-]{1,20}$'),
    enabled          boolean not null default true,
    interval_minutes int not null default 2 check (interval_minutes between 1 and 1440),
    use_idle         boolean not null default false,
    spam_folder      text check (length(spam_folder) <= 200),
    password_enc     text check (length(password_enc) <= 2000),
    password_key     text check (length(password_key) <= 64),
    password_set_at  timestamptz,
    note             text check (length(note) <= 500),
    sort             int not null default 0,
    created_at       timestamptz not null default now(),
    updated_at       timestamptz not null default now()
);
create unique index accounts_address_key on spamkiller.accounts (lower(address));

-- Katalog definicji reguł – publikuje go agent (definicje są w kodzie programu); strona buduje z niego formularze.
create table spamkiller.rule_definitions (
    id          text primary key check (id ~ '^[a-z]+(-[a-z]+)*$'),
    name        text not null,
    description text not null,
    action      text not null,
    parameters  jsonb not null check (jsonb_typeof(parameters) = 'array'),
    sort        int not null
);

create table spamkiller.catalog (
    id            int primary key default 1 check (id = 1),
    hash          text not null,
    agent_version text,
    updated_at    timestamptz not null default now()
);

create table spamkiller.rule_instances (
    id            text primary key check (id ~ '^[a-z0-9][a-z0-9_-]{0,63}$'),
    definition_id text not null check (definition_id ~ '^[a-z]+(-[a-z]+)*$'),
    name          text not null check (length(trim(name)) between 1 and 100),
    mode          text not null default 'active' check (mode in ('active', 'test', 'off')),
    parameters    jsonb not null default '{}' check (jsonb_typeof(parameters) = 'object' and pg_column_size(parameters) <= 32768),
    note          text check (length(note) <= 500),
    sort          int not null default 0,
    created_at    timestamptz not null default now(),
    updated_at    timestamptz not null default now()
);

-- Agent: jeden aktywny (rejestracja nowego odwołuje poprzednie). Klucz publiczny (SPKI, base64) służy stronie i
-- importowi do szyfrowania haseł; odcisk = pierwsze 16 znaków szesnastkowych SHA-256 z SPKI.
create table spamkiller.agents (
    id                  uuid primary key default gen_random_uuid(),
    name                text not null check (name ~ '^[a-z0-9][a-z0-9_-]{0,39}$'),
    token_hash          bytea unique,
    public_key          text not null check (length(public_key) between 200 and 2000),
    key_fingerprint     text not null check (key_fingerprint ~ '^[0-9a-f]{16}$'),
    created_at          timestamptz not null default now(),
    revoked_at          timestamptz,
    last_seen_at        timestamptz,
    agent_version       text check (length(agent_version) <= 40),
    config_version_seen bigint,
    status              jsonb check (pg_column_size(status) <= 65536)
);

create table spamkiller.enrollment_codes (
    code_hash  bytea primary key,
    name       text not null check (name ~ '^[a-z0-9][a-z0-9_-]{0,39}$'),
    created_at timestamptz not null default now(),
    expires_at timestamptz not null,
    used_at    timestamptz
);

create table spamkiller.owners (
    user_id  uuid primary key references auth.users on delete cascade,
    email    text not null,
    added_at timestamptz not null default now()
);

alter table spamkiller.settings enable row level security;
alter table spamkiller.accounts enable row level security;
alter table spamkiller.rule_definitions enable row level security;
alter table spamkiller.catalog enable row level security;
alter table spamkiller.rule_instances enable row level security;
alter table spamkiller.agents enable row level security;
alter table spamkiller.enrollment_codes enable row level security;
alter table spamkiller.owners enable row level security;

-- ---------------------------------------------------------------------------------------------------------------------
-- Wersja konfiguracji
-- ---------------------------------------------------------------------------------------------------------------------

-- Zmiana kont albo reguł: wersja + 1 (wyzwalacz na instrukcję – jedno podbicie na instrukcję).
create function spamkiller.bump_config_version() returns trigger
language plpgsql set search_path = '' as $$
begin
    update spamkiller.settings set config_version = config_version + 1 where id = 1;
    return null;
end
$$;

-- Zmiana ustawień bez jawnej zmiany wersji: wersja + 1 (podbicie z bump_config_version zmienia ją jawnie – bez podwójnego).
create function spamkiller.settings_touch() returns trigger
language plpgsql set search_path = '' as $$
begin
    if new.config_version = old.config_version then
        new.config_version := old.config_version + 1;
    end if;
    new.updated_at := now();
    return new;
end
$$;

create trigger accounts_config_version after insert or update or delete on spamkiller.accounts
    for each statement execute function spamkiller.bump_config_version();
create trigger rule_instances_config_version after insert or update or delete on spamkiller.rule_instances
    for each statement execute function spamkiller.bump_config_version();
create trigger settings_config_version before update on spamkiller.settings
    for each row execute function spamkiller.settings_touch();

-- ---------------------------------------------------------------------------------------------------------------------
-- Pomocnicze
-- ---------------------------------------------------------------------------------------------------------------------

create function spamkiller.fail(p_code text, p_message text) returns void
language plpgsql set search_path = '' as $$
begin
    raise exception using errcode = p_code, message = 'SimpleSpamKiller: ' || p_message;
end
$$;

create function spamkiller.random_token(p_prefix text, p_bytes int) returns text
language sql volatile set search_path = '' as $$
    select p_prefix || rtrim(translate(encode(extensions.gen_random_bytes(p_bytes), 'base64'), '+/', '-_'), '=')
$$;

create function spamkiller.token_hash(p_token text) returns bytea
language sql immutable set search_path = '' as $$
    select sha256(convert_to(p_token, 'UTF8'))
$$;

-- Odcisk klucza publicznego (SPKI w base64) – ten sam liczy agent i strona.
create function spamkiller.key_fingerprint(p_public_key text) returns text
language sql immutable set search_path = '' as $$
    select left(encode(sha256(decode(p_public_key, 'base64')), 'hex'), 16)
$$;

-- Agent po tokenie albo błąd 28000 (Data API: 403 – agent wie, że token unieważniono).
create function spamkiller.agent_auth(p_token text) returns spamkiller.agents
language plpgsql set search_path = '' as $$
declare
    v_agent spamkiller.agents;
begin
    if p_token is null or length(p_token) > 200 then
        perform spamkiller.fail('28000', 'nieznany lub unieważniony token agenta');
    end if;
    select * into v_agent from spamkiller.agents where token_hash = spamkiller.token_hash(p_token) and revoked_at is null;
    if not found then
        perform spamkiller.fail('28000', 'nieznany lub unieważniony token agenta');
    end if;
    return v_agent;
end
$$;

-- Cała konfiguracja dla agenta (hasła tylko jako szyfrogram z odciskiem klucza, dla którego go zrobiono).
create function spamkiller.config_json() returns jsonb
language sql stable set search_path = '' as $$
    select jsonb_build_object(
        'version', s.config_version,
        'pollMinutes', s.poll_minutes,
        'lookBackDays', s.look_back_days,
        'report', case when cardinality(s.report_recipients) > 0 then jsonb_build_object(
            'time', s.report_time, 'timeZone', s.report_time_zone, 'recipients', to_jsonb(s.report_recipients)) end,
        'gmail', case when s.gmail_address is not null then jsonb_build_object(
            'address', s.gmail_address, 'passwordEnc', s.gmail_password_enc, 'passwordKey', s.gmail_password_key) end,
        'accounts', coalesce((
            select jsonb_agg(jsonb_build_object(
                'id', a.id, 'address', a.address, 'login', a.login, 'provider', a.provider, 'enabled', a.enabled,
                'intervalMinutes', a.interval_minutes, 'idle', a.use_idle, 'spamFolder', a.spam_folder,
                'passwordEnc', a.password_enc, 'passwordKey', a.password_key) order by a.sort, lower(a.address))
              from spamkiller.accounts a), '[]'::jsonb),
        'rules', coalesce((
            select jsonb_agg(jsonb_build_object(
                'id', r.id, 'definition', r.definition_id, 'name', r.name, 'mode', r.mode, 'parameters', r.parameters)
                order by r.sort, r.id)
              from spamkiller.rule_instances r), '[]'::jsonb))
      from spamkiller.settings s
     where s.id = 1
$$;

-- ---------------------------------------------------------------------------------------------------------------------
-- Funkcje agenta (rola anon)
-- ---------------------------------------------------------------------------------------------------------------------

-- Jednorazowy kod → token agenta (zwracany tylko tutaj; w bazie skrót). Rejestracja odwołuje wcześniejszych agentów:
-- skrzynki pilnuje jeden agent.
create function public.agent_enroll(p_code text, p_public_key text) returns jsonb
language plpgsql security definer set search_path = '' set timezone = 'UTC' as $$
declare
    v_code  spamkiller.enrollment_codes;
    v_token text := spamkiller.random_token('ssk_', 32);
    v_agent spamkiller.agents;
begin
    select * into v_code from spamkiller.enrollment_codes
     where code_hash = spamkiller.token_hash(coalesce(p_code, '')) for update;
    if not found or v_code.used_at is not null or v_code.expires_at <= now() then
        perform spamkiller.fail('28000', 'kod rejestracji jest nieznany, zużyty albo wygasł');
    end if;
    if p_public_key is null or length(p_public_key) not between 200 and 2000 or p_public_key !~ '^[A-Za-z0-9+/]+=*$' then
        perform spamkiller.fail('22023', 'klucz publiczny agenta ma złą postać (oczekiwano SPKI w base64)');
    end if;

    update spamkiller.enrollment_codes set used_at = now() where code_hash = v_code.code_hash;
    update spamkiller.agents set revoked_at = now(), token_hash = null where revoked_at is null;
    insert into spamkiller.agents (name, token_hash, public_key, key_fingerprint)
    values (v_code.name, spamkiller.token_hash(v_token), p_public_key, spamkiller.key_fingerprint(p_public_key))
    returning * into v_agent;

    return jsonb_build_object('agentId', v_agent.id, 'name', v_agent.name, 'token', v_token, 'keyFingerprint', v_agent.key_fingerprint);
end
$$;

-- Sprawdzenie konfiguracji (co pollMinutes): zapisuje stan agenta, zwraca numer wersji, a pełną konfigurację tylko wtedy,
-- gdy agent zna inną wersję. catalogNeeded – w bazie nie ma katalogu definicji o skrócie agenta.
create function public.agent_poll(p_token text, p_known_version bigint, p_catalog_hash text, p_agent_version text, p_status jsonb)
returns jsonb
language plpgsql security definer set search_path = '' set timezone = 'UTC' as $$
declare
    v_agent    spamkiller.agents := spamkiller.agent_auth(p_token);
    v_settings spamkiller.settings;
    v_catalog  text;
begin
    if p_status is not null and (jsonb_typeof(p_status) <> 'object' or pg_column_size(p_status) > 65536) then
        perform spamkiller.fail('22023', 'stan agenta musi być obiektem JSON do 64 KB');
    end if;
    update spamkiller.agents
       set last_seen_at = now(), agent_version = left(p_agent_version, 40), config_version_seen = p_known_version, status = p_status
     where id = v_agent.id;

    select * into v_settings from spamkiller.settings where id = 1;
    select hash into v_catalog from spamkiller.catalog where id = 1;
    return jsonb_build_object(
        'version', v_settings.config_version,
        'pollMinutes', v_settings.poll_minutes,
        'catalogNeeded', v_catalog is distinct from p_catalog_hash,
        'config', case when p_known_version is distinct from v_settings.config_version then spamkiller.config_json() end);
end
$$;

-- Katalog definicji reguł z programu agenta (zastępuje poprzedni).
create function public.agent_catalog_put(p_token text, p_hash text, p_definitions jsonb, p_agent_version text) returns boolean
language plpgsql security definer set search_path = '' set timezone = 'UTC' as $$
declare
    v_agent spamkiller.agents := spamkiller.agent_auth(p_token);
begin
    if jsonb_typeof(p_definitions) is distinct from 'array' or jsonb_array_length(p_definitions) not between 1 and 200
       or pg_column_size(p_definitions) > 262144 or p_hash is null or length(p_hash) not between 8 and 64 then
        perform spamkiller.fail('22023', 'katalog definicji ma złą postać');
    end if;
    delete from spamkiller.rule_definitions where true;
    insert into spamkiller.rule_definitions (id, name, description, action, parameters, sort)
    select d->>'id', d->>'name', d->>'description', d->>'action', d->'parameters', n::int
      from jsonb_array_elements(p_definitions) with ordinality as e(d, n);
    insert into spamkiller.catalog (id, hash, agent_version, updated_at) values (1, p_hash, left(p_agent_version, 40), now())
        on conflict (id) do update set hash = excluded.hash, agent_version = excluded.agent_version, updated_at = excluded.updated_at;
    return true;
end
$$;

-- ---------------------------------------------------------------------------------------------------------------------
-- Właściciel (strona w chmurze – etap 4; tu tylko sprawdzenie dostępu i informacja o schemacie)
-- ---------------------------------------------------------------------------------------------------------------------

-- Zalogowany właściciel z drugim składnikiem albo SQLSTATE 42501 (Data API: 403): „mfa_required” – token bez aal2,
-- „not_owner” – konto spoza listy właścicieli.
create function spamkiller.require_owner() returns uuid
language plpgsql stable set search_path = '' as $$
declare
    v_claims jsonb := coalesce(nullif(current_setting('request.jwt.claims', true), ''), '{}')::jsonb;
    v_user   uuid;
begin
    if coalesce(v_claims->>'aal', '') <> 'aal2' then
        perform spamkiller.fail('42501', 'mfa_required');
    end if;
    begin
        v_user := nullif(v_claims->>'sub', '')::uuid;
    exception when invalid_text_representation then
        v_user := null;
    end;
    if v_user is null or not exists (select 1 from spamkiller.owners where user_id = v_user) then
        perform spamkiller.fail('42501', 'not_owner');
    end if;
    return v_user;
end
$$;

create function public.owner_info() returns jsonb
language plpgsql security definer set search_path = '' set timezone = 'UTC' as $$
begin
    perform spamkiller.require_owner();
    return jsonb_build_object(
        'schemaVersion', (select max(version) from spamkiller.schema_migrations),
        'configVersion', (select config_version from spamkiller.settings where id = 1));
end
$$;

-- ---------------------------------------------------------------------------------------------------------------------
-- Administracja (połączenie z bazą, polecenia `simplespamkiller cloud …`)
-- ---------------------------------------------------------------------------------------------------------------------

-- Konto musi być w Supabase Auth (Authentication → Add user) i mieć potwierdzony TOTP (doda go strona przy pierwszym
-- logowaniu – etap 4) – inaczej ktoś z samym hasłem dodałby własny drugi składnik.
create function spamkiller.admin_owner_add(p_email text) returns jsonb
language plpgsql set search_path = '' as $$
declare
    v_user  uuid;
    v_email text;
begin
    select u.id, u.email into v_user, v_email
      from auth.users u
     where lower(u.email) = lower(trim(p_email)) and u.deleted_at is null
     order by u.created_at limit 1;
    if v_user is null then
        perform spamkiller.fail('22023', 'w Supabase Auth nie ma konta ' || coalesce(trim(p_email), '') ||
                                         ' – załóż je w panelu Supabase (Authentication → Add user)');
    end if;
    if not exists (select 1 from auth.mfa_factors f
                    where f.user_id = v_user and f.factor_type::text = 'totp' and f.status::text = 'verified') then
        perform spamkiller.fail('22023', 'konto ' || v_email || ' nie ma jeszcze TOTP – zaloguj się nim na stronie (doda TOTP), ' ||
                                         'potem nadaj właściciela');
    end if;
    insert into spamkiller.owners (user_id, email) values (v_user, v_email)
        on conflict (user_id) do update set email = excluded.email;
    return jsonb_build_object('userId', v_user, 'email', v_email);
end
$$;

-- Jednorazowy kod rejestracji agenta (zwracany tylko tutaj; w bazie skrót).
create function spamkiller.admin_enrollment_code(p_name text, p_hours int default 24) returns text
language plpgsql set search_path = '' as $$
declare
    v_code text := spamkiller.random_token('ssk-', 12);
begin
    if p_hours not between 1 and 168 then
        perform spamkiller.fail('22023', 'ważność kodu: od 1 do 168 godzin');
    end if;
    insert into spamkiller.enrollment_codes (code_hash, name, expires_at)
    values (spamkiller.token_hash(v_code), p_name, now() + make_interval(hours => p_hours));
    return v_code;
end
$$;

-- ---------------------------------------------------------------------------------------------------------------------
-- Uprawnienia
-- ---------------------------------------------------------------------------------------------------------------------

revoke all on all tables in schema spamkiller from public, anon, authenticated, service_role;
revoke all on all sequences in schema spamkiller from public, anon, authenticated, service_role;
revoke all on all functions in schema spamkiller from public, anon, authenticated, service_role;

revoke all on function public.agent_enroll(text, text) from public, anon, authenticated, service_role;
revoke all on function public.agent_poll(text, bigint, text, text, jsonb) from public, anon, authenticated, service_role;
revoke all on function public.agent_catalog_put(text, text, jsonb, text) from public, anon, authenticated, service_role;
revoke all on function public.owner_info() from public, anon, authenticated, service_role;

grant execute on function public.agent_enroll(text, text) to anon;
grant execute on function public.agent_poll(text, bigint, text, text, jsonb) to anon;
grant execute on function public.agent_catalog_put(text, text, jsonb, text) to anon;
grant execute on function public.owner_info() to authenticated;

-- Znacznik funkcji API (testy na projekcie próbnym usuwają po nim funkcje przed ponownym zastosowaniem migracji).
comment on function public.agent_enroll(text, text) is 'simplespamkiller-api';
comment on function public.agent_poll(text, bigint, text, text, jsonb) is 'simplespamkiller-api';
comment on function public.agent_catalog_put(text, text, jsonb, text) is 'simplespamkiller-api';
comment on function public.owner_info() is 'simplespamkiller-api';
