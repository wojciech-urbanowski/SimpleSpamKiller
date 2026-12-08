-- SimpleSpamKiller – panel WWW (etap 4): funkcje strony właściciela. Rola authenticated; każda funkcja zaczyna od
-- spamkiller.require_owner() (konto z listy właścicieli, token aal2 – zalogowanie z TOTP).
--
-- * Odczyt: owner_info (sprawdzenie dostępu i migracji przy wejściu na stronę), owner_config (cała konfiguracja, katalog
--   definicji i stan agenta – bez sekretów: hasło tylko jako „ustawione, dla klucza …, kiedy”).
-- * Zapis (decyzja użytkownika 2026-12-08: każda zmiana od razu): konto, reguła, tryb reguły, ustawienia – każdy z wersją
--   konfiguracji, którą strona widziała (p_version). Inna wersja w bazie = konflikt PT409 (Data API: HTTP 409 – druga
--   karta albo import zmieniły konfigurację w międzyczasie). Każdy zapis to dokładnie jedna nowa wersja; funkcja ją zwraca.
--   Kod 40001 odpada: Data API ponawia po nim transakcję w kółko (Glebosaurus, 2026-11-21).
-- * Hasła przychodzą zaszyfrowane w przeglądarce kluczem publicznym aktywnego agenta (WebCrypto RSA-OAEP SHA-256); baza
--   sprawdza postać szyfrogramu i to, że odcisk klucza to odcisk aktywnego agenta.
-- * Parametry reguł baza sprawdza względem katalogu definicji od agenta – te same zasady co RuleParameterValues w
--   programie (adresy i domeny normalizowane, teksty bez zmian: spacje na brzegach się liczą).
-- * Każde UPDATE/DELETE z WHERE (pg_safeupdate w Data API).

-- ---------------------------------------------------------------------------------------------------------------------
-- Pomocnicze
-- ---------------------------------------------------------------------------------------------------------------------

-- Zapis tylko na wersji, którą widziała strona (blokada wiersza ustawień do końca transakcji).
create function spamkiller.require_config_version(p_version bigint) returns void
language plpgsql set search_path = '' as $$
declare
    v_current bigint;
begin
    select config_version into v_current from spamkiller.settings where id = 1 for update;
    if p_version is distinct from v_current then
        perform spamkiller.fail('PT409', 'conflict: konfigurację zmieniono w międzyczasie (teraz wersja ' || v_current ||
                                         ') – odśwież stronę i wprowadź zmianę jeszcze raz');
    end if;
end
$$;

-- Wersja po zapisie. Celowo VOLATILE: funkcja STABLE widzi migawkę z początku zapytania, czyli wersję sprzed zapisu.
create function spamkiller.current_version() returns jsonb
language sql volatile set search_path = '' as $$
    select jsonb_build_object('version', config_version) from spamkiller.settings where id = 1
$$;

create function spamkiller.active_agent() returns spamkiller.agents
language sql stable set search_path = '' as $$
    select * from spamkiller.agents where revoked_at is null order by created_at desc limit 1
$$;

-- Stan hasła dla strony: null (brak) albo odcisk klucza, data i czy to klucz aktywnego agenta.
create function spamkiller.password_state(p_enc text, p_key text, p_set_at timestamptz) returns jsonb
language sql stable set search_path = '' as $$
    select case when p_enc is null then null else jsonb_build_object(
        'key', p_key, 'setAt', p_set_at,
        'current', p_key is not distinct from (select a.key_fingerprint from spamkiller.active_agent() a)) end
$$;

-- Szyfrogram ze strony: {enc, key} – base64 i odcisk aktywnego agenta.
create function spamkiller.check_ciphertext(p jsonb, p_label text) returns void
language plpgsql stable set search_path = '' as $$
declare
    v_agent spamkiller.agents := spamkiller.active_agent();
begin
    if jsonb_typeof(p) is distinct from 'object' or jsonb_typeof(p->'enc') is distinct from 'string'
       or jsonb_typeof(p->'key') is distinct from 'string' then
        perform spamkiller.fail('22023', p_label || ': hasło musi przyjść zaszyfrowane ({enc, key})');
    end if;
    if v_agent.id is null then
        perform spamkiller.fail('22023', p_label || ': nie ma zarejestrowanego agenta – hasła szyfruje się jego kluczem; ' ||
                                         'najpierw zarejestruj agenta (Ustawienia → Agent)');
    end if;
    if p->>'key' is distinct from v_agent.key_fingerprint then
        perform spamkiller.fail('PT409', 'conflict: hasło zaszyfrowano innym kluczem niż klucz agenta ' || v_agent.name ||
                                         ' – odśwież stronę i wpisz hasło jeszcze raz');
    end if;
    if length(p->>'enc') not between 100 and 2000 or (p->>'enc') !~ '^[A-Za-z0-9+/]+=*$' then
        perform spamkiller.fail('22023', p_label || ': szyfrogram hasła ma złą postać');
    end if;
end
$$;

-- Adres e-mail (jak w programie: jedna @, coś przed i po, bez spacji) po normalizacji: bez spacji na brzegach, małe litery.
create function spamkiller.normalize_address(p_value text, p_label text) returns text
language plpgsql immutable set search_path = '' as $$
declare
    v_address text := lower(trim(coalesce(p_value, '')));
begin
    if v_address !~ '^[^@[:space:]]+@[^@[:space:]]+$' or length(v_address) > 254 then
        perform spamkiller.fail('22023', p_label || ': „' || left(coalesce(p_value, ''), 80) || '” nie jest adresem e-mail');
    end if;
    return v_address;
end
$$;

-- Lista adresów (np. odbiorcy raportu): tablica tekstów, bez powtórzeń, najwyżej p_max.
create function spamkiller.address_list(p jsonb, p_label text, p_max int) returns text[]
language plpgsql immutable set search_path = '' as $$
declare
    v_item   jsonb;
    v_result text[] := '{}';
    v_value  text;
begin
    if jsonb_typeof(p) is distinct from 'array' then
        perform spamkiller.fail('22023', p_label || ': podaj listę adresów');
    end if;
    for v_item in select e from jsonb_array_elements(p) e loop
        if jsonb_typeof(v_item) <> 'string' then
            perform spamkiller.fail('22023', p_label || ': adresy muszą być tekstem');
        end if;
        v_value := spamkiller.normalize_address(v_item #>> '{}', p_label);
        if not v_value = any(v_result) then
            v_result := v_result || v_value;
        end if;
    end loop;
    if cardinality(v_result) > p_max then
        perform spamkiller.fail('22023', p_label || ': najwyżej ' || p_max || ' adresów');
    end if;
    return v_result;
end
$$;

-- Jedna wartość parametru reguły (tekst albo pozycja listy) według rodzaju; zwraca wartość po normalizacji (jsonb).
create function spamkiller.rule_value(p_kind text, p_label text, p jsonb) returns jsonb
language plpgsql immutable set search_path = '' as $$
declare
    v_text   text;
    v_domain text;
begin
    if jsonb_typeof(p) is distinct from 'string' then
        perform spamkiller.fail('22023', p_label || ': wartość musi być tekstem');
    end if;
    v_text := p #>> '{}';
    if trim(v_text) = '' then
        perform spamkiller.fail('22023', p_label || ': tekst jest pusty');
    end if;
    if length(v_text) > 200 then
        perform spamkiller.fail('22023', p_label || ': tekst dłuższy niż 200 znaków');
    end if;
    if p_kind in ('address', 'address-list') then
        return to_jsonb(spamkiller.normalize_address(v_text, p_label));
    end if;
    if p_kind = 'domain-list' then
        v_domain := rtrim(ltrim(lower(trim(v_text)), '@'), '>');
        if v_domain = '' or v_domain ~ '[@[:space:]]' or position('.' in v_domain) = 0 or v_domain like '.%' or v_domain like '%.' then
            perform spamkiller.fail('22023', p_label || ': „' || left(v_text, 80) || '” nie jest domeną (np. przyklad.pl)');
        end if;
        return to_jsonb(v_domain);
    end if;
    return p;   -- text, text-list: bez zmian (spacje na brzegach się liczą)
end
$$;

-- Parametry instancji względem definicji z katalogu (RuleParameterValues w programie). Zwraca parametry po normalizacji.
create function spamkiller.rule_parameters(p_definition spamkiller.rule_definitions, p jsonb) returns jsonb
language plpgsql immutable set search_path = '' as $$
declare
    v_param   jsonb;
    v_name    text;
    v_kind    text;
    v_label   text;
    v_value   jsonb;
    v_item    jsonb;
    v_items   jsonb;
    v_days    numeric;
    v_unknown text;
    v_result  jsonb := '{}';
begin
    if jsonb_typeof(p) is distinct from 'object' then
        perform spamkiller.fail('22023', 'parametry reguły muszą być obiektem');
    end if;
    select string_agg('„' || k || '”', ', ') into v_unknown from jsonb_object_keys(p) k
     where not exists (select 1 from jsonb_array_elements(p_definition.parameters) d where d->>'name' = k);
    if v_unknown is not null then
        perform spamkiller.fail('22023', 'nieznany parametr ' || v_unknown);
    end if;

    for v_param in select e from jsonb_array_elements(p_definition.parameters) e loop
        v_name := v_param->>'name';
        v_kind := v_param->>'kind';
        v_label := coalesce(v_param->>'label', v_name);
        v_value := p->v_name;
        if v_value is null or jsonb_typeof(v_value) = 'null' then
            perform spamkiller.fail('22023', v_label || ': brak wartości');
        end if;

        if v_kind in ('text', 'address') then
            v_result := v_result || jsonb_build_object(v_name, spamkiller.rule_value(v_kind, v_label, v_value));
        elsif v_kind in ('text-list', 'address-list', 'domain-list') then
            if jsonb_typeof(v_value) <> 'array' then
                perform spamkiller.fail('22023', v_label || ': wartość musi być listą');
            end if;
            v_items := '[]';
            for v_item in select e from jsonb_array_elements(v_value) e loop
                v_item := spamkiller.rule_value(v_kind, v_label, v_item);
                -- Adresy i domeny bez powtórzeń (jak w programie), teksty – wszystkie.
                if v_kind = 'text-list' or not v_items @> jsonb_build_array(v_item) then
                    v_items := v_items || jsonb_build_array(v_item);
                end if;
            end loop;
            if jsonb_array_length(v_items) = 0 then
                perform spamkiller.fail('22023', v_label || ': lista jest pusta');
            end if;
            if jsonb_array_length(v_items) > 200 then
                perform spamkiller.fail('22023', v_label || ': lista ma więcej niż 200 pozycji');
            end if;
            v_result := v_result || jsonb_build_object(v_name, v_items);
        elsif v_kind = 'days' then
            if jsonb_typeof(v_value) <> 'number' then
                perform spamkiller.fail('22023', v_label || ': liczba dni musi być od 1 do 3650');
            end if;
            v_days := (v_value #>> '{}')::numeric;
            if v_days <> trunc(v_days) or v_days not between 1 and 3650 then
                perform spamkiller.fail('22023', v_label || ': liczba dni musi być od 1 do 3650');
            end if;
            v_result := v_result || jsonb_build_object(v_name, v_days::int);
        else
            perform spamkiller.fail('22023', v_label || ': nieznany rodzaj parametru „' || coalesce(v_kind, '') || '” – nowsza wersja agenta?');
        end if;
    end loop;
    return v_result;
end
$$;

-- Opcjonalny tekst z obiektu: brak klucza albo null albo same spacje → null; inaczej bez spacji na brzegach, do p_max znaków.
create function spamkiller.optional_text(p jsonb, p_key text, p_label text, p_max int) returns text
language plpgsql immutable set search_path = '' as $$
declare
    v_value jsonb := p->p_key;
begin
    if v_value is null or jsonb_typeof(v_value) = 'null' then
        return null;
    end if;
    if jsonb_typeof(v_value) <> 'string' then
        perform spamkiller.fail('22023', p_label || ': podaj tekst');
    end if;
    if length(trim(v_value #>> '{}')) > p_max then
        perform spamkiller.fail('22023', p_label || ': najwyżej ' || p_max || ' znaków');
    end if;
    return nullif(trim(v_value #>> '{}'), '');
end
$$;

create function spamkiller.int_value(p jsonb, p_label text, p_min int, p_max int) returns int
language plpgsql immutable set search_path = '' as $$
declare
    v_number numeric;
begin
    if jsonb_typeof(p) is distinct from 'number' then
        perform spamkiller.fail('22023', p_label || ': podaj liczbę całkowitą');
    end if;
    v_number := (p #>> '{}')::numeric;
    if v_number <> trunc(v_number) or v_number not between p_min and p_max then
        perform spamkiller.fail('22023', p_label || ': liczba całkowita od ' || p_min || ' do ' || p_max);
    end if;
    return v_number::int;
end
$$;

create function spamkiller.bool_value(p jsonb, p_label text) returns boolean
language plpgsql immutable set search_path = '' as $$
begin
    if jsonb_typeof(p) is distinct from 'boolean' then
        perform spamkiller.fail('22023', p_label || ': podaj tak albo nie');
    end if;
    return (p #>> '{}')::boolean;
end
$$;

-- ---------------------------------------------------------------------------------------------------------------------
-- Odczyt
-- ---------------------------------------------------------------------------------------------------------------------

-- Wejście na stronę: kto, czas serwera (zegar strony), zastosowane migracje (strona sprawdza, czy ma swoją).
create or replace function public.owner_info() returns jsonb
language plpgsql stable security definer set search_path = '' set timezone = 'UTC' as $$
declare
    v_user uuid := spamkiller.require_owner();
begin
    return jsonb_build_object(
        'email', (select email from spamkiller.owners where user_id = v_user),
        'serverTime', now(),
        'schemaVersion', (select max(version) from spamkiller.schema_migrations),
        'migrations', coalesce((select jsonb_agg(version order by version) from spamkiller.schema_migrations), '[]'::jsonb),
        'configVersion', (select config_version from spamkiller.settings where id = 1));
end
$$;

-- Cała konfiguracja dla strony (bez sekretów), katalog definicji i aktywny agent ze stanem.
create function public.owner_config() returns jsonb
language plpgsql stable security definer set search_path = '' set timezone = 'UTC' as $$
declare
    v_settings spamkiller.settings;
    v_agent    spamkiller.agents;
begin
    perform spamkiller.require_owner();
    select * into v_settings from spamkiller.settings where id = 1;
    v_agent := spamkiller.active_agent();
    return jsonb_build_object(
        'serverTime', now(),
        'configVersion', v_settings.config_version,
        'configChangedAt', v_settings.updated_at,
        'settings', jsonb_build_object(
            'pollMinutes', v_settings.poll_minutes,
            'lookBackDays', v_settings.look_back_days,
            'reportTime', v_settings.report_time,
            'reportTimeZone', v_settings.report_time_zone,
            'reportRecipients', to_jsonb(v_settings.report_recipients),
            'gmailAddress', v_settings.gmail_address,
            'gmailPassword', spamkiller.password_state(v_settings.gmail_password_enc, v_settings.gmail_password_key,
                                                       v_settings.gmail_password_set_at)),
        'accounts', coalesce((
            select jsonb_agg(jsonb_build_object(
                'id', a.id, 'address', a.address, 'login', a.login, 'provider', a.provider, 'enabled', a.enabled,
                'intervalMinutes', a.interval_minutes, 'idle', a.use_idle, 'spamFolder', a.spam_folder, 'note', a.note,
                'password', spamkiller.password_state(a.password_enc, a.password_key, a.password_set_at),
                'createdAt', a.created_at, 'updatedAt', a.updated_at) order by a.sort, lower(a.address))
              from spamkiller.accounts a), '[]'::jsonb),
        'rules', coalesce((
            select jsonb_agg(jsonb_build_object(
                'id', r.id, 'definition', r.definition_id, 'name', r.name, 'mode', r.mode, 'parameters', r.parameters,
                'note', r.note, 'createdAt', r.created_at, 'updatedAt', r.updated_at) order by r.sort, r.id)
              from spamkiller.rule_instances r), '[]'::jsonb),
        'definitions', coalesce((
            select jsonb_agg(jsonb_build_object(
                'id', d.id, 'name', d.name, 'description', d.description, 'action', d.action, 'parameters', d.parameters)
                order by d.sort)
              from spamkiller.rule_definitions d), '[]'::jsonb),
        'catalog', (select jsonb_build_object('hash', c.hash, 'agentVersion', c.agent_version, 'updatedAt', c.updated_at)
                      from spamkiller.catalog c where c.id = 1),
        'agent', case when v_agent.id is not null then jsonb_build_object(
            'name', v_agent.name, 'createdAt', v_agent.created_at, 'lastSeenAt', v_agent.last_seen_at,
            'agentVersion', v_agent.agent_version, 'configVersionSeen', v_agent.config_version_seen,
            'publicKey', v_agent.public_key, 'keyFingerprint', v_agent.key_fingerprint, 'status', v_agent.status) end,
        'enrollmentCode', (select jsonb_build_object('name', e.name, 'expiresAt', e.expires_at)
                             from spamkiller.enrollment_codes e
                            where e.used_at is null and e.expires_at > now()
                            order by e.created_at desc limit 1));
end
$$;

-- ---------------------------------------------------------------------------------------------------------------------
-- Zapis (każdy z p_version; zwraca {version, …})
-- ---------------------------------------------------------------------------------------------------------------------

-- Konto: nowe (bez id) albo zmiana istniejącego – pełne dane formularza (login, spamFolder, note: brak albo pusty = bez
-- wartości). password: brak klucza – hasło bez zmian; {enc, key} – nowe hasło.
create function public.owner_account_save(p_version bigint, p jsonb) returns jsonb
language plpgsql security definer set search_path = '' set timezone = 'UTC' as $$
declare
    v_id       uuid;
    v_address  text;
    v_login    text;
    v_provider text;
    v_unknown  text;
    v_label    text;
begin
    perform spamkiller.require_owner();
    perform spamkiller.require_config_version(p_version);
    if jsonb_typeof(p) is distinct from 'object' then
        perform spamkiller.fail('22023', 'brak danych konta');
    end if;
    select string_agg(k, ', ') into v_unknown from jsonb_object_keys(p) k
     where k not in ('id', 'address', 'login', 'provider', 'enabled', 'intervalMinutes', 'idle', 'spamFolder', 'note', 'password');
    if v_unknown is not null then
        perform spamkiller.fail('22023', 'nieznane pola konta: ' || v_unknown);
    end if;

    v_address := spamkiller.normalize_address(p->>'address', 'Adres skrzynki');
    v_label := 'Konto ' || v_address;
    v_login := spamkiller.optional_text(p, 'login', v_label || ', login', 254);
    if v_login ~ '[[:space:]]' then
        perform spamkiller.fail('22023', v_label || ': login bez spacji');
    end if;
    v_provider := coalesce(p->>'provider', 'o2');
    if v_provider !~ '^[a-z0-9-]{1,20}$' then
        perform spamkiller.fail('22023', v_label || ': nieznany dostawca');
    end if;
    if p ? 'password' then
        perform spamkiller.check_ciphertext(p->'password', v_label);
    end if;
    if p ? 'id' and jsonb_typeof(p->'id') <> 'null' then
        begin
            v_id := (p->>'id')::uuid;
        exception when invalid_text_representation then
            perform spamkiller.fail('22023', v_label || ': zły identyfikator konta');
        end;
        if not exists (select 1 from spamkiller.accounts where id = v_id) then
            perform spamkiller.fail('22023', v_label || ': konta nie ma (usunięte w innej karcie?) – odśwież stronę');
        end if;
    end if;
    if exists (select 1 from spamkiller.accounts where lower(address) = v_address and id is distinct from v_id) then
        perform spamkiller.fail('22023', 'Konto ' || v_address || ' już jest na liście');
    end if;

    if v_id is null then
        if (select count(*) from spamkiller.accounts) >= 50 then
            perform spamkiller.fail('22023', 'najwyżej 50 kont');
        end if;
        insert into spamkiller.accounts (address, login, provider, enabled, interval_minutes, use_idle, spam_folder, note,
                                         password_enc, password_key, password_set_at, sort)
        values (v_address, v_login, v_provider,
                spamkiller.bool_value(coalesce(p->'enabled', 'true'), v_label || ', włączone'),
                spamkiller.int_value(coalesce(p->'intervalMinutes', '2'), v_label || ', odstęp sprawdzania (min)', 1, 1440),
                spamkiller.bool_value(coalesce(p->'idle', 'false'), v_label || ', IMAP IDLE'),
                spamkiller.optional_text(p, 'spamFolder', v_label || ', folder spamu', 200),
                spamkiller.optional_text(p, 'note', v_label || ', notatka', 500),
                p->'password'->>'enc', p->'password'->>'key', case when p ? 'password' then now() end,
                coalesce((select max(sort) + 1 from spamkiller.accounts), 0))
        returning id into v_id;
    else
        update spamkiller.accounts set
            address = v_address,
            login = v_login,
            provider = v_provider,
            enabled = case when p ? 'enabled' then spamkiller.bool_value(p->'enabled', v_label || ', włączone') else enabled end,
            interval_minutes = case when p ? 'intervalMinutes'
                then spamkiller.int_value(p->'intervalMinutes', v_label || ', odstęp sprawdzania (min)', 1, 1440) else interval_minutes end,
            use_idle = case when p ? 'idle' then spamkiller.bool_value(p->'idle', v_label || ', IMAP IDLE') else use_idle end,
            spam_folder = spamkiller.optional_text(p, 'spamFolder', v_label || ', folder spamu', 200),
            note = spamkiller.optional_text(p, 'note', v_label || ', notatka', 500),
            password_enc = case when p ? 'password' then p->'password'->>'enc' else password_enc end,
            password_key = case when p ? 'password' then p->'password'->>'key' else password_key end,
            password_set_at = case when p ? 'password' then now() else password_set_at end,
            updated_at = now()
         where id = v_id;
    end if;
    return spamkiller.current_version() || jsonb_build_object('id', v_id);
end
$$;

create function public.owner_account_delete(p_version bigint, p_id uuid) returns jsonb
language plpgsql security definer set search_path = '' set timezone = 'UTC' as $$
begin
    perform spamkiller.require_owner();
    perform spamkiller.require_config_version(p_version);
    delete from spamkiller.accounts where id = p_id;
    if not found then
        perform spamkiller.fail('22023', 'konta nie ma (usunięte w innej karcie?) – odśwież stronę');
    end if;
    return spamkiller.current_version();
end
$$;

-- Reguła: nowa (bez id; definicja z katalogu, tryb domyślnie próbny – decyzja 2026-12-08) albo zmiana istniejącej (tej
-- samej definicji). Parametry sprawdzone i znormalizowane względem katalogu.
create function public.owner_rule_save(p_version bigint, p jsonb) returns jsonb
language plpgsql security definer set search_path = '' set timezone = 'UTC' as $$
declare
    v_id         text;
    v_existing   spamkiller.rule_instances;
    v_definition spamkiller.rule_definitions;
    v_name       text;
    v_mode       text;
    v_unknown    text;
    v_parameters jsonb;
begin
    perform spamkiller.require_owner();
    perform spamkiller.require_config_version(p_version);
    if jsonb_typeof(p) is distinct from 'object' then
        perform spamkiller.fail('22023', 'brak danych reguły');
    end if;
    select string_agg(k, ', ') into v_unknown from jsonb_object_keys(p) k
     where k not in ('id', 'definition', 'name', 'mode', 'parameters', 'note');
    if v_unknown is not null then
        perform spamkiller.fail('22023', 'nieznane pola reguły: ' || v_unknown);
    end if;

    v_name := spamkiller.optional_text(p, 'name', 'Nazwa reguły', 100);
    if v_name is null then
        perform spamkiller.fail('22023', 'Nazwa reguły: podaj nazwę');
    end if;
    v_id := nullif(p->>'id', '');
    if v_id is not null then
        select * into v_existing from spamkiller.rule_instances where id = v_id;
        if not found then
            perform spamkiller.fail('22023', 'Reguły „' || v_name || '” nie ma (usunięta w innej karcie?) – odśwież stronę');
        end if;
        if p ? 'definition' and p->>'definition' is distinct from v_existing.definition_id then
            perform spamkiller.fail('22023', 'Reguła „' || v_name || '”: rodzaju reguły nie da się zmienić – dodaj nową');
        end if;
    end if;
    select * into v_definition from spamkiller.rule_definitions where id = coalesce(v_existing.definition_id, p->>'definition');
    if not found then
        perform spamkiller.fail('22023', 'Reguła „' || v_name || '”: rodzaju „' || coalesce(v_existing.definition_id, p->>'definition', '') ||
                                         '” nie ma w katalogu agenta');
    end if;
    v_mode := coalesce(p->>'mode', v_existing.mode, 'test');
    if v_mode not in ('active', 'test', 'off') then
        perform spamkiller.fail('22023', 'Reguła „' || v_name || '”: tryb aktywna, próbna albo wyłączona');
    end if;
    begin
        v_parameters := spamkiller.rule_parameters(v_definition, coalesce(p->'parameters', '{}'));
    exception when sqlstate '22023' then
        perform spamkiller.fail('22023', 'Reguła „' || v_name || '”: ' || replace(sqlerrm, 'SimpleSpamKiller: ', ''));
    end;

    if v_id is null then
        if (select count(*) from spamkiller.rule_instances) >= 200 then
            perform spamkiller.fail('22023', 'najwyżej 200 reguł');
        end if;
        v_id := 'r-' || encode(extensions.gen_random_bytes(5), 'hex');
        insert into spamkiller.rule_instances (id, definition_id, name, mode, parameters, note, sort)
        values (v_id, v_definition.id, v_name, v_mode, v_parameters, spamkiller.optional_text(p, 'note', 'Notatka reguły', 500),
                coalesce((select max(sort) + 1 from spamkiller.rule_instances), 0));
    else
        update spamkiller.rule_instances set
            name = v_name, mode = v_mode, parameters = v_parameters,
            note = spamkiller.optional_text(p, 'note', 'Notatka reguły', 500), updated_at = now()
         where id = v_id;
    end if;
    return spamkiller.current_version() || jsonb_build_object('id', v_id);
end
$$;

-- Sam tryb reguły (przełącznik na liście): bez ponownego sprawdzania parametrów.
create function public.owner_rule_mode(p_version bigint, p_id text, p_mode text) returns jsonb
language plpgsql security definer set search_path = '' set timezone = 'UTC' as $$
begin
    perform spamkiller.require_owner();
    perform spamkiller.require_config_version(p_version);
    if p_mode is null or p_mode not in ('active', 'test', 'off') then
        perform spamkiller.fail('22023', 'tryb reguły: aktywna, próbna albo wyłączona');
    end if;
    update spamkiller.rule_instances set mode = p_mode, updated_at = now() where id = p_id;
    if not found then
        perform spamkiller.fail('22023', 'reguły nie ma (usunięta w innej karcie?) – odśwież stronę');
    end if;
    return spamkiller.current_version();
end
$$;

create function public.owner_rule_delete(p_version bigint, p_id text) returns jsonb
language plpgsql security definer set search_path = '' set timezone = 'UTC' as $$
begin
    perform spamkiller.require_owner();
    perform spamkiller.require_config_version(p_version);
    delete from spamkiller.rule_instances where id = p_id;
    if not found then
        perform spamkiller.fail('22023', 'reguły nie ma (usunięta w innej karcie?) – odśwież stronę');
    end if;
    return spamkiller.current_version();
end
$$;

-- Ustawienia: klucz nieobecny – bez zmian. gmailAddress null/pusty – bez nadawcy (i bez hasła); zmiana adresu bez nowego
-- hasła kasuje stare (należało do innego konta Gmail). gmailPassword {enc, key} – nowe hasło aplikacji.
create function public.owner_settings_save(p_version bigint, p jsonb) returns jsonb
language plpgsql security definer set search_path = '' set timezone = 'UTC' as $$
declare
    v_settings spamkiller.settings;
    v_unknown  text;
    v_gmail    text;
    v_zone     text;
    v_time     text;
begin
    perform spamkiller.require_owner();
    perform spamkiller.require_config_version(p_version);
    if jsonb_typeof(p) is distinct from 'object' then
        perform spamkiller.fail('22023', 'brak ustawień');
    end if;
    select string_agg(k, ', ') into v_unknown from jsonb_object_keys(p) k
     where k not in ('pollMinutes', 'lookBackDays', 'reportTime', 'reportTimeZone', 'reportRecipients', 'gmailAddress', 'gmailPassword');
    if v_unknown is not null then
        perform spamkiller.fail('22023', 'nieznane ustawienia: ' || v_unknown);
    end if;
    select * into v_settings from spamkiller.settings where id = 1;

    if p ? 'pollMinutes' then
        v_settings.poll_minutes := spamkiller.int_value(p->'pollMinutes', 'Sprawdzanie konfiguracji (min)', 1, 1440);
    end if;
    if p ? 'lookBackDays' then
        v_settings.look_back_days := spamkiller.int_value(p->'lookBackDays', 'Przegląd wsteczny (dni)', 1, 365);
    end if;
    if p ? 'reportTime' then
        v_time := p->>'reportTime';
        if v_time is null or v_time !~ '^([01][0-9]|2[0-3]):[0-5][0-9]$' then
            perform spamkiller.fail('22023', 'Pora raportu: GG:MM, np. 23:55');
        end if;
        v_settings.report_time := v_time;
    end if;
    if p ? 'reportTimeZone' then
        v_zone := p->>'reportTimeZone';
        if v_zone is null or not exists (select 1 from pg_catalog.pg_timezone_names where name = v_zone) then
            perform spamkiller.fail('22023', 'Strefa czasowa: nieznana „' || left(coalesce(v_zone, ''), 64) || '” (np. Europe/Warsaw)');
        end if;
        v_settings.report_time_zone := v_zone;
    end if;
    if p ? 'reportRecipients' then
        v_settings.report_recipients := spamkiller.address_list(p->'reportRecipients', 'Odbiorcy raportu', 20);
    end if;
    if p ? 'gmailAddress' then
        v_gmail := case when nullif(trim(coalesce(p->>'gmailAddress', '')), '') is null then null
                        else spamkiller.normalize_address(p->>'gmailAddress', 'Adres Gmail nadawcy') end;
        if v_gmail is distinct from v_settings.gmail_address then
            v_settings.gmail_address := v_gmail;
            v_settings.gmail_password_enc := null;
            v_settings.gmail_password_key := null;
            v_settings.gmail_password_set_at := null;
        end if;
    end if;
    if p ? 'gmailPassword' then
        if v_settings.gmail_address is null then
            perform spamkiller.fail('22023', 'Hasło aplikacji: najpierw podaj adres Gmail nadawcy');
        end if;
        perform spamkiller.check_ciphertext(p->'gmailPassword', 'Hasło aplikacji Gmail');
        v_settings.gmail_password_enc := p->'gmailPassword'->>'enc';
        v_settings.gmail_password_key := p->'gmailPassword'->>'key';
        v_settings.gmail_password_set_at := now();
    end if;

    update spamkiller.settings set
        poll_minutes = v_settings.poll_minutes, look_back_days = v_settings.look_back_days,
        report_time = v_settings.report_time, report_time_zone = v_settings.report_time_zone,
        report_recipients = v_settings.report_recipients, gmail_address = v_settings.gmail_address,
        gmail_password_enc = v_settings.gmail_password_enc, gmail_password_key = v_settings.gmail_password_key,
        gmail_password_set_at = v_settings.gmail_password_set_at
     where id = 1;
    return spamkiller.current_version();
end
$$;

-- ---------------------------------------------------------------------------------------------------------------------
-- Agent
-- ---------------------------------------------------------------------------------------------------------------------

-- Jednorazowy kod rejestracji (enroll na Raspberry Pi) – widoczny tylko w tej odpowiedzi; w bazie skrót.
create function public.owner_agent_code(p_name text, p_hours int default 24) returns jsonb
language plpgsql security definer set search_path = '' set timezone = 'UTC' as $$
declare
    v_code text;
begin
    perform spamkiller.require_owner();
    if p_name is null or p_name !~ '^[a-z0-9][a-z0-9_-]{0,39}$' then
        perform spamkiller.fail('22023', 'Nazwa agenta: małe litery, cyfry, - i _ (do 40 znaków), np. rasp3');
    end if;
    v_code := spamkiller.admin_enrollment_code(p_name, coalesce(p_hours, 24));
    return jsonb_build_object('code', v_code, 'name', p_name, 'expiresAt', now() + make_interval(hours => coalesce(p_hours, 24)));
end
$$;

-- Odwołanie aktywnego agenta (np. zgubiony albo wymieniany Raspberry Pi): jego token przestaje działać. Hasła w chmurze
-- zostają zaszyfrowane jego kluczem – działają znowu po rejestracji tego samego Pi z tym samym kluczem.
create function public.owner_agent_revoke() returns jsonb
language plpgsql security definer set search_path = '' set timezone = 'UTC' as $$
declare
    v_count int;
begin
    perform spamkiller.require_owner();
    update spamkiller.agents set revoked_at = now(), token_hash = null where revoked_at is null;
    get diagnostics v_count = row_count;
    return jsonb_build_object('revoked', v_count);
end
$$;

-- ---------------------------------------------------------------------------------------------------------------------
-- Uprawnienia
-- ---------------------------------------------------------------------------------------------------------------------

revoke all on all functions in schema spamkiller from public, anon, authenticated, service_role;

revoke all on function public.owner_info() from public, anon, authenticated, service_role;
revoke all on function public.owner_config() from public, anon, authenticated, service_role;
revoke all on function public.owner_account_save(bigint, jsonb) from public, anon, authenticated, service_role;
revoke all on function public.owner_account_delete(bigint, uuid) from public, anon, authenticated, service_role;
revoke all on function public.owner_rule_save(bigint, jsonb) from public, anon, authenticated, service_role;
revoke all on function public.owner_rule_mode(bigint, text, text) from public, anon, authenticated, service_role;
revoke all on function public.owner_rule_delete(bigint, text) from public, anon, authenticated, service_role;
revoke all on function public.owner_settings_save(bigint, jsonb) from public, anon, authenticated, service_role;
revoke all on function public.owner_agent_code(text, int) from public, anon, authenticated, service_role;
revoke all on function public.owner_agent_revoke() from public, anon, authenticated, service_role;

grant execute on function public.owner_info() to authenticated;
grant execute on function public.owner_config() to authenticated;
grant execute on function public.owner_account_save(bigint, jsonb) to authenticated;
grant execute on function public.owner_account_delete(bigint, uuid) to authenticated;
grant execute on function public.owner_rule_save(bigint, jsonb) to authenticated;
grant execute on function public.owner_rule_mode(bigint, text, text) to authenticated;
grant execute on function public.owner_rule_delete(bigint, text) to authenticated;
grant execute on function public.owner_settings_save(bigint, jsonb) to authenticated;
grant execute on function public.owner_agent_code(text, int) to authenticated;
grant execute on function public.owner_agent_revoke() to authenticated;

comment on function public.owner_info() is 'simplespamkiller-api';
comment on function public.owner_config() is 'simplespamkiller-api';
comment on function public.owner_account_save(bigint, jsonb) is 'simplespamkiller-api';
comment on function public.owner_account_delete(bigint, uuid) is 'simplespamkiller-api';
comment on function public.owner_rule_save(bigint, jsonb) is 'simplespamkiller-api';
comment on function public.owner_rule_mode(bigint, text, text) is 'simplespamkiller-api';
comment on function public.owner_rule_delete(bigint, text) is 'simplespamkiller-api';
comment on function public.owner_settings_save(bigint, jsonb) is 'simplespamkiller-api';
comment on function public.owner_agent_code(text, int) is 'simplespamkiller-api';
comment on function public.owner_agent_revoke() is 'simplespamkiller-api';
