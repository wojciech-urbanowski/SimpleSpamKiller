-- SimpleSpamKiller – wersja konfiguracji rośnie najwyżej o 1 na transakcję (import albo zapis z panelu to jedna zmiana,
-- a nie tyle podbić, ile instrukcji), a agent_poll zapisuje u agenta wersję, którą agent po tej odpowiedzi zna (aktualną),
-- zamiast wersji z zapytania. Sprawdzone na projekcie próbnym 2026-12-08 (HISTORIA.md).

alter table spamkiller.settings add column version_txid bigint;

-- Zmiana kont albo reguł: wersja + 1, chyba że ta transakcja już ją podbiła.
create or replace function spamkiller.bump_config_version() returns trigger
language plpgsql set search_path = '' as $$
begin
    update spamkiller.settings
       set config_version = config_version + 1, version_txid = txid_current()
     where id = 1 and version_txid is distinct from txid_current();
    return null;
end
$$;

-- Zmiana ustawień bez jawnej zmiany wersji: wersja + 1, chyba że ta transakcja już ją podbiła.
create or replace function spamkiller.settings_touch() returns trigger
language plpgsql set search_path = '' as $$
begin
    if new.config_version = old.config_version and old.version_txid is distinct from txid_current() then
        new.config_version := old.config_version + 1;
        new.version_txid := txid_current();
    end if;
    new.updated_at := now();
    return new;
end
$$;

create or replace function public.agent_poll(p_token text, p_known_version bigint, p_catalog_hash text, p_agent_version text, p_status jsonb)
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
    select * into v_settings from spamkiller.settings where id = 1;
    select hash into v_catalog from spamkiller.catalog where id = 1;

    -- Po tej odpowiedzi agent zna aktualną wersję (inną dostaje razem z pełną konfiguracją).
    update spamkiller.agents
       set last_seen_at = now(), agent_version = left(p_agent_version, 40), config_version_seen = v_settings.config_version,
           status = p_status
     where id = v_agent.id;

    return jsonb_build_object(
        'version', v_settings.config_version,
        'pollMinutes', v_settings.poll_minutes,
        'catalogNeeded', v_catalog is distinct from p_catalog_hash,
        'config', case when p_known_version is distinct from v_settings.config_version then spamkiller.config_json() end);
end
$$;

revoke all on all functions in schema spamkiller from public, anon, authenticated, service_role;
revoke all on function public.agent_poll(text, bigint, text, text, jsonb) from public, anon, authenticated, service_role;
grant execute on function public.agent_poll(text, bigint, text, text, jsonb) to anon;
comment on function public.agent_poll(text, bigint, text, text, jsonb) is 'simplespamkiller-api';
